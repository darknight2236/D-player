using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;
using DPlayer.Views.Controls;
using DPlayer.Views.DesktopLyrics;
using DPlayer.Views.Dialogs;
using DPlayer.Views.Theming;

namespace DPlayer.Views;

/// <summary>
/// 主窗口 —— 承载内容区与 PlayerBar，管理窗口几何、快捷键路由、Windows SMTC 桥接、
/// 系统托盘宿主以及关闭/退出生命周期。
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly ISettingsPersistence _persistence;
    private readonly uint _activateMessageId;

    private WindowsSmtcBridge? _smtcBridge;
    private SystemTrayHost? _trayHost;
    private WindowFullscreenController? _fullscreenController;
    private ForegroundIdleMonitor? _idleMonitor;
    private DesktopLyricsWindowHost? _desktopLyricsHost;
    private Rect _lastNormalBounds;
    private bool _hasValidNormalBounds;
    private WindowState _lastNonMinimizedState = WindowState.Normal;
    private bool _sessionEndingSubscribed;
    private bool _exitRequested;
    private bool _isClosing;
    private bool _cleanupCompleted;
    private bool _isShowingOutputError;
    private bool _outputErrorSubscribed;
    private bool _vmPropertySubscribed;
    private bool _playerPropertySubscribed;

    public MainWindow(MainViewModel vm, ISettingsPersistence persistence, uint activateMessageId = 0, SingleInstancePipeServer? ipcServer = null)
    {
        InitializeComponent();
        _vm = vm;
        _persistence = persistence;
        _activateMessageId = activateMessageId;
        // 须先于 DataContext 赋值订阅，确保关闭抽屉时能在 XAML 绑定折叠 Visibility 前捕获焦点归还主窗口
        _vm.PropertyChanged += OnMainViewModelPropertyChanged;
        _vmPropertySubscribed = true;
        _vm.Player.PropertyChanged += OnPlayerPropertyChanged;
        _playerPropertySubscribed = true;
        DataContext = _vm;
        _fullscreenController = new WindowFullscreenController(this, WindowTitleBar, () => _lastNormalBounds);
        _idleMonitor = new ForegroundIdleMonitor(this, _vm.NowPlayingSession, GetIdleHostState);
        _desktopLyricsHost = new DesktopLyricsWindowHost(_vm);
        InitializeMiniPlayerHost();
        InitializeLocateBridge();
        InitializeExternalOpenBridge(ipcServer);
        InitializeMainContentMotion();
        PreviewKeyDown += MainWindow_PreviewKeyDown;

        // 同步加载窗口几何 —— 文件极小，启动期阻塞可忽略
        try
        {
            var settings = _persistence.LoadAsync().GetAwaiter().GetResult();
            Left = settings.WindowLeft;
            Top = settings.WindowTop;
            Width = settings.WindowWidth;
            Height = settings.WindowHeight < 500 ? 650 : settings.WindowHeight;
            EnsureVisible();

            if (IsValidBounds(Left, Top, Width, Height))
            {
                _lastNormalBounds = new Rect(Left, Top, Width, Height);
                _hasValidNormalBounds = true;
            }
        }
        catch
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        LocationChanged += (_, _) => UpdateLastNormalBounds();
        SizeChanged += (_, _) => UpdateLastNormalBounds();
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized)
                _lastNonMinimizedState = WindowState;
            UpdateLastNormalBounds();
        };

        if (Application.Current is not null)
        {
            Application.Current.SessionEnding += OnSessionEnding;
            _sessionEndingSubscribed = true;
        }

        Loaded += MainWindow_Loaded;
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsPlayQueueOpen):
                if (_vm.IsPlayQueueOpen)
                {
                    MainPlayerBar.CloseTransientPopups();
                    if (!PlayQueueDrawerOverlay.IsKeyboardFocusWithin)
                        Keyboard.Focus(this);
                }
                else if (PlayQueueDrawerOverlay.IsKeyboardFocusWithin || Keyboard.FocusedElement is null)
                {
                    Keyboard.Focus(this);
                }
                _idleMonitor?.RefreshEligibility();
                break;

            case nameof(MainViewModel.IsNowPlayingFullscreen):
                _fullscreenController?.SetFullscreen(_vm.IsNowPlayingFullscreen);
                break;

            case nameof(MainViewModel.IsNowPlayingOpen):
                if (_vm.IsNowPlayingOpen)
                {
                    MainPlayerBar.CloseTransientPopups();
                    if (!_vm.IsPlayQueueOpen)
                        Keyboard.Focus(this);
                }
                _idleMonitor?.RefreshEligibility();
                break;
        }
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.PlayState) or nameof(PlayerViewModel.CurrentTrack))
            _idleMonitor?.RefreshEligibility();
    }

    private (bool HasModalOrPopupBlocking, bool IsPlayQueueOpen, bool IsPlayingWithTrack) GetIdleHostState()
        => (HasOpenModalChild || MainPlayerBar.HasOpenTransientPopup || IsAnyMenuOpen(),
            _vm.IsPlayQueueOpen,
            _vm.Player.PlayState == PlayState.Playing && _vm.Player.CurrentTrack is not null);

    private bool IsAnyMenuOpen()
        => VisualTreeHelpers.FindAncestor<MenuBase>(Keyboard.FocusedElement as DependencyObject) is not null
           || VisualTreeHelpers.FindAncestor<MenuBase>(Mouse.Captured as DependencyObject) is not null;

    internal bool HasOpenModalChild =>
        !IsEnabled || OwnedWindows.OfType<Window>().Any(w => w.IsVisible);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.RegisterWindow(this);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == nint.Zero) return;

        _smtcBridge = new WindowsSmtcBridge(hwnd, _vm, Dispatcher);
        _trayHost = new SystemTrayHost(
            this,
            hwnd,
            _vm,
            _activateMessageId,
            () => HasOpenModalChild,
            RestoreFromTray,
            RequestExit);
    }

    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e)
        => _exitRequested = true;

    private static bool IsValidBounds(double left, double top, double width, double height)
        => double.IsFinite(left) && double.IsFinite(top)
           && double.IsFinite(width) && double.IsFinite(height)
           && left > -10000 && top > -10000
           && width >= 600 && height >= 500;

    private void UpdateLastNormalBounds()
    {
        if (_fullscreenController is { IsBoundsTrackingFrozen: true } || WindowState != WindowState.Normal || !IsVisible)
            return;

        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        if (IsValidBounds(Left, Top, width, height))
        {
            _lastNormalBounds = new Rect(Left, Top, width, height);
            _hasValidNormalBounds = true;
        }
    }

    internal void RestoreFromTray()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(RestoreFromTray);
            return;
        }

        if (_isClosing) return;

        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = _lastNonMinimizedState;
        NotifyMiniPlayerMainWindowRestored();

        var activeModal = OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible);
        var target = activeModal ?? this;
        var wasTopmost = target.Topmost;
        if (!wasTopmost)
        {
            target.Topmost = true;
            target.Topmost = false;
        }
        target.Activate();
        target.Focus();
    }

    internal void RequestExit()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(RequestExit);
            return;
        }

        if (_isClosing) return;
        if (HasOpenModalChild)
        {
            RestoreFromTray();
            return;
        }

        _exitRequested = true;
        Close();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateLastNormalBounds();

        if (!_outputErrorSubscribed)
        {
            _vm.Player.OutputDeviceError += HandleOutputDeviceError;
            _outputErrorSubscribed = true;
        }

        try
        {
            var restoreWarning = await _vm.InitializeAsync();
            if (_isClosing) return;

            _idleMonitor?.RefreshEligibility();
            await _vm.Library.StartMonitoringAsync();
            if (restoreWarning is not null)
                ConfirmDialog.ShowInfo(this, "恢复播放位置", restoreWarning);
        }
        catch
        {
            // 一道额外护栏: 服务保证不抛, 这里只防御未来回归。
        }
    }

    /// <summary>
    /// 关闭时：若启用了 CloseToTray 且并非显式退出/系统关机，则保存断点并隐藏到托盘；
    /// 真实退出走 cancel-and-close，立即销毁托盘与 SMTC，写入有效几何坐标并 flush 队列。
    /// </summary>
    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_cleanupCompleted) return;

        if (!_exitRequested && !_isClosing && _vm.Player.CloseToTray)
        {
            e.Cancel = true;
            _vm.CloseNowPlaying();
            UpdateLastNormalBounds();
            _vm.Player.SaveLastPlayedState();
            NotifyMiniPlayerMainWindowHiddenToTray();
            Hide();
            return;
        }

        e.Cancel = true;
        if (_isClosing) return;
        _isClosing = true;

        PreviewKeyDown -= MainWindow_PreviewKeyDown;
        _idleMonitor?.Dispose();
        _idleMonitor = null;

        if (_sessionEndingSubscribed && Application.Current is not null)
        {
            Application.Current.SessionEnding -= OnSessionEnding;
            _sessionEndingSubscribed = false;
        }

        if (_outputErrorSubscribed)
        {
            _vm.Player.OutputDeviceError -= HandleOutputDeviceError;
            _outputErrorSubscribed = false;
        }

        if (_playerPropertySubscribed)
        {
            _vm.Player.PropertyChanged -= OnPlayerPropertyChanged;
            _playerPropertySubscribed = false;
        }

        if (_vmPropertySubscribed)
        {
            _vm.PropertyChanged -= OnMainViewModelPropertyChanged;
            _vmPropertySubscribed = false;
        }

        DisposeMiniPlayerHost();
        DisposeLocateBridge();
        DisposeExternalOpenBridge();
        DisposeMainContentMotion();
        _desktopLyricsHost?.Dispose();
        _desktopLyricsHost = null;
        _trayHost?.Dispose();
        _trayHost = null;
        _smtcBridge?.Dispose();
        _smtcBridge = null;

        UpdateLastNormalBounds();
        var bounds = ResolveBoundsToPersist();

        Exception? cleanupError = null;
        try
        {
            if (bounds is { } b)
            {
                try
                {
                    await _persistence.UpdateAsync(s => s with
                    {
                        WindowLeft = b.Left,
                        WindowTop = b.Top,
                        WindowWidth = b.Width,
                        WindowHeight = b.Height,
                    });
                }
                catch { /* 关闭流程不打扰用户 */ }
            }

            await _vm.CleanupAsync();
        }
        catch (Exception ex)
        {
            cleanupError = ex;
        }
        finally
        {
            _cleanupCompleted = true;
            if (cleanupError is not null)
                System.Diagnostics.Trace.TraceError(cleanupError.ToString());
            Close();
        }
    }

    private Rect? ResolveBoundsToPersist()
    {
        if (_hasValidNormalBounds)
            return _lastNormalBounds;

        if (IsValidBounds(RestoreBounds.Left, RestoreBounds.Top, RestoreBounds.Width, RestoreBounds.Height))
            return RestoreBounds;

        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        return IsValidBounds(Left, Top, width, height) ? new Rect(Left, Top, width, height) : null;
    }

    /// <summary>单实例展示输出设备不可用或断开提示；隐藏在托盘时先自动唤出主窗，防止隐藏 owner 锁死模态循环。</summary>
    private void HandleOutputDeviceError(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => HandleOutputDeviceError(message));
            return;
        }

        if (_isClosing || _isShowingOutputError || !IsLoaded)
            return;

        _isShowingOutputError = true;
        try
        {
            if (_vm.NowPlayingOpenMode == NowPlayingOpenMode.AutoIdle)
                _vm.CloseNowPlaying();
            _idleMonitor?.RefreshEligibility();
            if (!IsVisible || WindowState == WindowState.Minimized)
                RestoreFromTray();
            ConfirmDialog.ShowInfo(this, "音频输出", message);
        }
        finally
        {
            _isShowingOutputError = false;
        }
    }

    private void EnsureVisible()
    {
        var centerX = Left + Width / 2;
        var centerY = Top + Height / 2;
        if (centerX < SystemParameters.VirtualScreenLeft ||
            centerX > SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth ||
            centerY < SystemParameters.VirtualScreenTop ||
            centerY > SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
        {
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
            Top = (SystemParameters.PrimaryScreenHeight - Height) / 2;
        }
    }

    private void SidebarSplitter_DragDelta(object sender, DragDeltaEventArgs e)
    {
        var max = ContentGrid.ActualWidth / 2;
        if (SidebarCol.Width.Value >= max && e.HorizontalChange > 0)
        {
            SidebarCol.Width = new GridLength(max);
            e.Handled = true;
        }
    }

    private void TrackInfoSplitter_DragDelta(object sender, DragDeltaEventArgs e)
    {
        var max = ContentGrid.ActualWidth / 2;
        if (TrackInfoCol.Width.Value >= max && e.HorizontalChange < 0)
        {
            TrackInfoCol.Width = new GridLength(max);
            e.Handled = true;
        }
    }

    private void ContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var max = ContentGrid.ActualWidth / 2;
        if (SidebarCol.Width.Value > max)
            SidebarCol.Width = new GridLength(max);
        if (TrackInfoCol.Width.Value > max)
            TrackInfoCol.Width = new GridLength(max);
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var effectiveKey = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_vm.NowPlayingOpenMode == NowPlayingOpenMode.AutoIdle || effectiveKey == Key.ImeProcessed) return;

        var rawModifiers = Keyboard.Modifiers;
        if ((rawModifiers & ModifierKeys.Windows) != 0)
            return;

        if (effectiveKey == Key.Escape && MainPlayerBar.IsVolumePopupOpen)
            return;

        var shortcutKey = MapKey(effectiveKey);
        if (shortcutKey == ShortcutKey.Other)
            return;

        var modifiers = ShortcutModifiers.None;
        if ((rawModifiers & ModifierKeys.Control) != 0) modifiers |= ShortcutModifiers.Control;
        if ((rawModifiers & ModifierKeys.Alt) != 0) modifiers |= ShortcutModifiers.Alt;
        if ((rawModifiers & ModifierKeys.Shift) != 0) modifiers |= ShortcutModifiers.Shift;

        var focused = Keyboard.FocusedElement as DependencyObject;
        var isMenuOpen = IsAnyMenuOpen();
        var isTextInput = VisualTreeHelpers.FindAncestor<TextBoxBase>(focused) is not null
                          || VisualTreeHelpers.FindAncestor<PasswordBox>(focused) is not null
                          || VisualTreeHelpers.FindAncestor<ComboBox>(focused) is { IsEditable: true };
        var isSlider = VisualTreeHelpers.FindAncestor<Slider>(focused) is not null;
        var isSpaceConsumer = VisualTreeHelpers.FindAncestor<ButtonBase>(focused) is not null
                              || VisualTreeHelpers.FindAncestor<ComboBox>(focused) is not null
                              || VisualTreeHelpers.FindAncestor<MenuItem>(focused) is not null;

        var context = new ShortcutFocusContext(
            IsBlockedByModalOrMenu: HasOpenModalChild || _isClosing || isMenuOpen,
            IsTextInputFocused: isTextInput,
            IsSliderFocused: isSlider,
            IsSpaceConsumerFocused: isSpaceConsumer,
            IsLibraryViewActive: _vm.IsLibraryViewActive,
            IsRepeat: e.IsRepeat,
            IsPlayQueueOpen: _vm.IsPlayQueueOpen,
            IsNowPlayingOpen: _vm.IsNowPlayingOpen,
            IsPlaylistFilterExpanded: _vm.Playlists.ViewedPlaylist?.IsFilterBoxExpanded == true);

        var action = WindowShortcutResolver.Resolve(shortcutKey, modifiers, context);
        if (action == WindowShortcutAction.None)
            return;

        DispatchShortcut(action);
        e.Handled = true;
    }

    private static ShortcutKey MapKey(Key key) => key switch
    {
        Key.Space => ShortcutKey.Space,
        Key.Left => ShortcutKey.Left,
        Key.Right => ShortcutKey.Right,
        Key.Up => ShortcutKey.Up,
        Key.Down => ShortcutKey.Down,
        Key.M => ShortcutKey.M,
        Key.F => ShortcutKey.F,
        Key.J => ShortcutKey.J,
        Key.D => ShortcutKey.D,
        Key.L => ShortcutKey.L,
        Key.I => ShortcutKey.I,
        Key.F11 => ShortcutKey.F11,
        Key.OemComma => ShortcutKey.Comma,
        Key.Escape => ShortcutKey.Escape,
        Key.Return => ShortcutKey.Enter,
        _ => ShortcutKey.Other,
    };

    private void DispatchShortcut(WindowShortcutAction action)
    {
        switch (action)
        {
            case WindowShortcutAction.TogglePlayPause: _vm.TogglePlayPause(); break;
            case WindowShortcutAction.SeekBackward: _vm.Player.SeekByOffset(-MainViewModel.ShortcutSeekStep); break;
            case WindowShortcutAction.SeekForward: _vm.Player.SeekByOffset(MainViewModel.ShortcutSeekStep); break;
            case WindowShortcutAction.PreviousTrack: _vm.PreviousTrack(); break;
            case WindowShortcutAction.NextTrack: _vm.NextTrack(); break;
            case WindowShortcutAction.VolumeUp: _vm.Player.AdjustVolumeByStep(MainViewModel.ShortcutVolumeStep); break;
            case WindowShortcutAction.VolumeDown: _vm.Player.AdjustVolumeByStep(-MainViewModel.ShortcutVolumeStep); break;
            case WindowShortcutAction.ToggleMute: _vm.Player.ToggleMuteCommand.Execute(null); break;
            case WindowShortcutAction.FocusLibrarySearch: LibraryPanel.FocusSearch(); break;
            case WindowShortcutAction.FocusPlaylistFilter: PlaylistPanel.FocusFilter(); break;
            case WindowShortcutAction.ClearOrClosePlaylistFilter: PlaylistPanel.ClearOrCloseFilterFromShortcut(); break;
            case WindowShortcutAction.LocateCurrentTrack: _vm.LocateCurrentTrack(); break;
            case WindowShortcutAction.OpenSettings: OpenSettingsDialog(); break;
            case WindowShortcutAction.TogglePlayQueue: _vm.TogglePlayQueueCommand.Execute(null); break;
            case WindowShortcutAction.ClosePlayQueue: _vm.ClosePlayQueue(); break;
            case WindowShortcutAction.ToggleDesktopLyrics: _vm.ToggleDesktopLyrics(); break;
            case WindowShortcutAction.EnterMiniPlayer: _vm.EnterMiniPlayer(); break;
            case WindowShortcutAction.ToggleNowPlaying: _vm.ToggleNowPlaying(); break;
            case WindowShortcutAction.ToggleNowPlayingFullscreen: _vm.ToggleNowPlayingFullscreen(); break;
            case WindowShortcutAction.CloseNowPlaying: _vm.CloseNowPlaying(); break;
            case WindowShortcutAction.OpenTrackProperties: OpenTrackPropertiesFromShortcut(); break;
        }
    }

    private void OpenSettingsDialog()
        => SettingsDialogLauncher.Show(this);
}
