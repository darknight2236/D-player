using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DPlayer.Models;
using Microsoft.Win32;

namespace DPlayer.Views.Theming;

/// <summary>
/// 运行时主题与材质管理器：负责色板字典原地热替换、系统暗/浅跟随、
/// 窗口 DWM 亚克力与回落底色同步，以及 ClearTypeHint 自适应切换。
/// </summary>
internal static class ThemeManager
{
    private const string PersonalizeSubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValueName = "AppsUseLightTheme";
    private const string PaletteDirectoryMarker = "Themes/Palettes/";
    private const string DarkPaletteUri = "Themes/Palettes/DarkTwilight.xaml";
    private const string LightPaletteUri = "Themes/Palettes/LightFrost.xaml";

    private static readonly List<WindowRegistration> RegisteredWindows = [];
    private static bool _systemEventsSubscribed;

    /// <summary>用户配置的主题模式（Dark / Light / System）。</summary>
    internal static AppThemeMode ConfiguredMode { get; private set; } = AppThemeMode.Dark;

    /// <summary>实际生效的主题（恒为 Dark 或 Light）。</summary>
    internal static AppThemeMode EffectiveTheme { get; private set; } = AppThemeMode.Dark;

    /// <summary>用户是否启用窗口亚克力材质。</summary>
    internal static bool EnableAcrylicBackdrop { get; private set; } = true;

    /// <summary>当前生效主题是否为深色。</summary>
    internal static bool IsDarkEffective => EffectiveTheme == AppThemeMode.Dark;

    /// <summary>实际生效主题在 Dark 与 Light 之间切换时触发。</summary>
    internal static event Action<AppThemeMode>? EffectiveThemeChanged;

    /// <summary>亚克力材质偏好变更时触发。</summary>
    internal static event Action<bool>? BackdropPreferenceChanged;

    /// <summary>启动期初始化主题、监听系统外观变更并应用目标配置。</summary>
    internal static void Initialize(AppThemeMode mode, bool enableAcrylic)
    {
        if (!_systemEventsSubscribed)
        {
            try
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                _systemEventsSubscribed = true;
            }
            catch
            {
                // 非交互或受限环境下忽略系统事件订阅失败。
            }
        }

        Apply(mode, enableAcrylic);
    }

    /// <summary>应用指定主题模式与亚克力偏好，并刷新所有已注册窗口。</summary>
    internal static void Apply(AppThemeMode mode, bool enableAcrylic)
    {
        var previousEffective = EffectiveTheme;
        var previousAcrylic = EnableAcrylicBackdrop;

        ConfiguredMode = mode;
        EnableAcrylicBackdrop = enableAcrylic;
        EffectiveTheme = ResolveEffectiveTheme(mode);

        SwapPaletteDictionary(IsDarkEffective);
        RefreshAllRegisteredWindows();

        if (previousEffective != EffectiveTheme)
            EffectiveThemeChanged?.Invoke(EffectiveTheme);

        if (previousAcrylic != enableAcrylic)
            BackdropPreferenceChanged?.Invoke(enableAcrylic);
    }

    /// <summary>
    /// 注册窗口以自动应用 DWM 亚克力/纯色回落及 <c>ShellSurfaceRoot</c> 表面分层。
    /// 使用 <see cref="WeakReference{T}"/> 并在窗口关闭时自动清理，避免内存泄漏。
    /// </summary>
    internal static void RegisterWindow(Window window, bool isDialog = false)
    {
        ArgumentNullException.ThrowIfNull(window);

        PruneDeadRegistrations();

        var existing = FindRegistration(window);
        if (existing is not null)
        {
            existing.IsDialog = isDialog;
            if (new WindowInteropHelper(window).Handle != nint.Zero)
                ApplyToWindow(window, isDialog);
            return;
        }

        var registration = new WindowRegistration(window, isDialog);
        registration.ClosedHandler = (_, _) => Unregister(registration);
        window.Closed += registration.ClosedHandler;
        RegisteredWindows.Add(registration);

        if (new WindowInteropHelper(window).Handle != nint.Zero)
        {
            ApplyToWindow(window, isDialog);
        }
        else
        {
            registration.SourceInitializedHandler = (_, _) =>
            {
                if (registration.SourceInitializedHandler is { } handler &&
                    registration.WindowRef.TryGetTarget(out var target))
                {
                    target.SourceInitialized -= handler;
                    registration.SourceInitializedHandler = null;
                    ApplyToWindow(target, registration.IsDialog);
                }
            };
            window.SourceInitialized += registration.SourceInitializedHandler;
        }
    }

    /// <summary>退出时退订系统事件并清理全部窗口注册记录。</summary>
    internal static void Shutdown()
    {
        if (_systemEventsSubscribed)
        {
            try
            {
                SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            }
            catch
            {
                // 退出路径安全兜底。
            }
            _systemEventsSubscribed = false;
        }

        foreach (var registration in RegisteredWindows)
            DetachHandlers(registration);

        RegisteredWindows.Clear();
    }

    private static AppThemeMode ResolveEffectiveTheme(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => AppThemeMode.Light,
        AppThemeMode.System => IsSystemUsingLightTheme() ? AppThemeMode.Light : AppThemeMode.Dark,
        _ => AppThemeMode.Dark,
    };

    private static bool IsSystemUsingLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKeyPath, writable: false);
            var raw = key?.GetValue(AppsUseLightThemeValueName);
            return raw is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    private static void SwapPaletteDictionary(bool isDark)
    {
        var app = Application.Current;
        if (app is null)
            return;

        var merged = app.Resources.MergedDictionaries;
        var targetUriString = isDark ? DarkPaletteUri : LightPaletteUri;

        for (var i = 0; i < merged.Count; i++)
        {
            var source = merged[i].Source?.OriginalString;
            if (source is null)
                continue;

            var normalized = source.Replace('\\', '/');
            if (!normalized.Contains(PaletteDirectoryMarker, StringComparison.OrdinalIgnoreCase))
                continue;

            if (normalized.EndsWith(targetUriString, StringComparison.OrdinalIgnoreCase))
                return;

            merged[i] = new ResourceDictionary { Source = new Uri(targetUriString, UriKind.Relative) };
            return;
        }
    }

    private static void RefreshAllRegisteredWindows()
    {
        PruneDeadRegistrations();

        for (var i = RegisteredWindows.Count - 1; i >= 0; i--)
        {
            var registration = RegisteredWindows[i];
            if (!registration.WindowRef.TryGetTarget(out var window))
            {
                RegisteredWindows.RemoveAt(i);
                continue;
            }

            if (new WindowInteropHelper(window).Handle != nint.Zero)
                ApplyToWindow(window, registration.IsDialog);
        }
    }

    private static void ApplyToWindow(Window window, bool isDialog)
    {
        var acrylicActive = WindowBackdropHelper.Apply(window, IsDarkEffective, EnableAcrylicBackdrop, isDialog);

        if (window.FindName("ShellSurfaceRoot") is Border surfaceRoot)
        {
            if (isDialog)
            {
                surfaceRoot.SetResourceReference(Border.BackgroundProperty, "SurfaceElevatedBackground");
            }
            else
            {
                var brushKey = acrylicActive ? "ShellGlassOverlayBrush" : "ShellFallbackBackground";
                surfaceRoot.SetResourceReference(Border.BackgroundProperty, brushKey);
            }

            // 选项 B：半透明亚克力表面保持 ClearTypeHint.Auto 避免彩边，纯色回落态恢复完整 ClearType。
            RenderOptions.SetClearTypeHint(surfaceRoot, acrylicActive ? ClearTypeHint.Auto : ClearTypeHint.Enabled);
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General
            or UserPreferenceCategory.Color
            or UserPreferenceCategory.VisualStyle))
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        _ = dispatcher.BeginInvoke(() =>
        {
            if (ConfiguredMode == AppThemeMode.System)
                Apply(ConfiguredMode, EnableAcrylicBackdrop);
            else
                RefreshAllRegisteredWindows();
        });
    }

    private static WindowRegistration? FindRegistration(Window window)
    {
        foreach (var registration in RegisteredWindows)
        {
            if (registration.WindowRef.TryGetTarget(out var target) && ReferenceEquals(target, window))
                return registration;
        }

        return null;
    }

    private static void Unregister(WindowRegistration registration)
    {
        DetachHandlers(registration);
        RegisteredWindows.Remove(registration);
    }

    private static void PruneDeadRegistrations()
    {
        for (var i = RegisteredWindows.Count - 1; i >= 0; i--)
        {
            if (!RegisteredWindows[i].WindowRef.TryGetTarget(out _))
                RegisteredWindows.RemoveAt(i);
        }
    }

    private static void DetachHandlers(WindowRegistration registration)
    {
        if (!registration.WindowRef.TryGetTarget(out var window))
            return;

        if (registration.SourceInitializedHandler is { } srcHandler)
        {
            window.SourceInitialized -= srcHandler;
            registration.SourceInitializedHandler = null;
        }

        if (registration.ClosedHandler is { } closedHandler)
        {
            window.Closed -= closedHandler;
            registration.ClosedHandler = null;
        }
    }

    private sealed class WindowRegistration(Window window, bool isDialog)
    {
        public WeakReference<Window> WindowRef { get; } = new(window);
        public bool IsDialog { get; set; } = isDialog;
        public EventHandler? SourceInitializedHandler { get; set; }
        public EventHandler? ClosedHandler { get; set; }
    }
}
