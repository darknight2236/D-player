using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using DPlayer.ViewModels;

namespace DPlayer.Views.Controls;

/// <summary>
/// 自绘标题栏（Phase 17 / Phase 41 / Phase 46 升级）。依赖属性 Title / ShowMaximize / ShowMiniMode。
/// 动作经 SystemCommands 作用于父 Window；SingleBorderWindow 最大化时仅补偿 DWM 隐藏 resize frame 溢出，
/// WindowStyle.None 保留原有 WorkArea 差值逻辑；Maximized 时切换 Maximize/Restore 图标。
/// </summary>
public partial class TitleBar : UserControl
{
    private const int SmCxSizeFrame = 32;
    private const int SmCySizeFrame = 33;
    private const int SmCxPaddedBorder = 92;

    public static readonly DependencyProperty IsTrueFullscreenProperty =
        DependencyProperty.RegisterAttached(
            "IsTrueFullscreen",
            typeof(bool),
            typeof(TitleBar),
            new PropertyMetadata(false));

    public static bool GetIsTrueFullscreen(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return (bool)window.GetValue(IsTrueFullscreenProperty);
    }

    public static void SetIsTrueFullscreen(Window window, bool value)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.SetValue(IsTrueFullscreenProperty, value);
    }

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(TitleBar), new PropertyMetadata(string.Empty));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public static readonly DependencyProperty ShowMaximizeProperty =
        DependencyProperty.Register(nameof(ShowMaximize), typeof(bool), typeof(TitleBar),
            new PropertyMetadata(true, OnShowMaximizeChanged));

    public bool ShowMaximize
    {
        get => (bool)GetValue(ShowMaximizeProperty);
        set => SetValue(ShowMaximizeProperty, value);
    }

    public static readonly DependencyProperty ShowMiniModeProperty =
        DependencyProperty.Register(nameof(ShowMiniMode), typeof(bool), typeof(TitleBar),
            new PropertyMetadata(false, OnShowMiniModeChanged));

    public bool ShowMiniMode
    {
        get => (bool)GetValue(ShowMiniModeProperty);
        set => SetValue(ShowMiniModeProperty, value);
    }

    private Window? _window;

    public TitleBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null)
            _window.StateChanged -= OnWindowStateChanged;

        _window = Window.GetWindow(this);
        ApplyShowMiniMode();
        if (_window is null) return;
        _window.StateChanged += OnWindowStateChanged;
        ApplyShowMaximize();
        ApplyWindowState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null)
        {
            _window.StateChanged -= OnWindowStateChanged;
            _window = null;
        }
    }

    private static void OnShowMaximizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((TitleBar)d).ApplyShowMaximize();

    private void ApplyShowMaximize()
    {
        var vis = ShowMaximize ? Visibility.Visible : Visibility.Collapsed;
        MinButton.Visibility = vis;
        MaxRestoreButton.Visibility = vis;
    }

    private static void OnShowMiniModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((TitleBar)d).ApplyShowMiniMode();

    private void ApplyShowMiniMode()
    {
        MiniModeButton.Visibility = ShowMiniMode ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void RefreshWindowState() => ApplyWindowState();

    private void OnWindowStateChanged(object? sender, EventArgs e) => ApplyWindowState();

    private void ApplyWindowState()
    {
        if (_window is null) return;
        var maximized = _window.WindowState == WindowState.Maximized;
        MaxIcon.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreIcon.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;

        if (_window.Content is FrameworkElement root)
        {
            if (GetIsTrueFullscreen(_window))
            {
                root.Margin = new Thickness(0);
                return;
            }

            if (!maximized)
            {
                root.Margin = new Thickness(0);
                return;
            }

            if (_window.WindowStyle == WindowStyle.None)
            {
                // 旧版无边框窗最大化会铺满整显示器（四周含隐藏 resize 边框）并被 DWM 裁到工作区。
                // 用「工作区偏移 + 隐藏边框厚度」的常量式边距，使内容恰好填满工作区。
                var rb = SystemParameters.WindowResizeBorderThickness;
                var wa = SystemParameters.WorkArea;
                root.Margin = new Thickness(
                    wa.Left + rb.Left,
                    wa.Top + rb.Top,
                    SystemParameters.PrimaryScreenWidth - wa.Right + rb.Right,
                    SystemParameters.PrimaryScreenHeight - wa.Bottom + rb.Bottom);
                return;
            }

            // SingleBorderWindow + WindowChrome：DWM 已自动把最大化窗口对齐到当前显示器工作区，
            // 只需补偿被裁掉的隐藏 resize frame 溢出厚度，避免底部出现任务栏高度空隙。
            var dpi = VisualTreeHelper.GetDpi(_window);
            var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            var dpiX = (uint)Math.Max(96, Math.Round(dpi.PixelsPerInchX));
            var dpiY = (uint)Math.Max(96, Math.Round(dpi.PixelsPerInchY));
            var frameDipX = (GetSystemMetricsForDpi(SmCxSizeFrame, dpiX) + GetSystemMetricsForDpi(SmCxPaddedBorder, dpiX)) / scaleX;
            var frameDipY = (GetSystemMetricsForDpi(SmCySizeFrame, dpiY) + GetSystemMetricsForDpi(SmCxPaddedBorder, dpiY)) / scaleY;
            root.Margin = new Thickness(frameDipX, frameDipY, frameDipX, frameDipY);
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    private void MiniMode_Click(object sender, RoutedEventArgs e)
    {
        (_window?.DataContext as MainViewModel)?.EnterMiniPlayer();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        if (_window is not null) SystemCommands.MinimizeWindow(_window);
    }

    private void MaxRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_window is null) return;
        if (_window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(_window);
        else SystemCommands.MaximizeWindow(_window);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_window is not null) SystemCommands.CloseWindow(_window);
    }
}
