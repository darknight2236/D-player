using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using DPlayer.Services;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;

namespace DPlayer.Views;

/// <summary>
/// 主窗口 —— 仅作为 PlayerBar 的容器。
/// 负责窗口尺寸/位置的恢复与保存，以及关闭时触发 VM 清理。
///
/// 为什么不让 DI 解析窗口？
///   因为窗口的构造需要 persistence 提前同步读取设置（拿到位置），
///   而 DI 容器无法表达"先读盘再 new"，由 App.OnStartup 显式编排更清晰。
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly ISettingsPersistence _persistence;

    public MainWindow(MainViewModel vm, ISettingsPersistence persistence)
    {
        InitializeComponent();
        _vm = vm;
        _persistence = persistence;
        DataContext = _vm;

        // 同步加载窗口几何 —— 文件极小，启动期阻塞可忽略
        try
        {
            var settings = _persistence.LoadAsync().GetAwaiter().GetResult();
            Left = settings.WindowLeft;
            Top = settings.WindowTop;
            Width = settings.WindowWidth;

            // Phase 2 一次性迁移: Phase 1 持久化的高度可能 < 500 (PlaylistView 不可见)
            // 检测并提升到 650, 让用户首次看到完整 UI。
            Height = settings.WindowHeight < 500 ? 650 : settings.WindowHeight;

            EnsureVisible();
        }
        catch
        {
            // 读盘失败 → 让 WPF 自己居中
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_outputErrorSubscribed)
        {
            _vm.Player.OutputDeviceError += HandleOutputDeviceError;
            _outputErrorSubscribed = true;
        }

        // 异步水化多歌单容器(读 queue.json + 可能的 v1→v2 迁移)。
        // 失败 → JsonPlaylistService 内部已回 seed; UI 仍能用。
        try
        {
            var restoreWarning = await _vm.InitializeAsync();
            if (_isClosing) return;

            await _vm.Library.StartMonitoringAsync();
            if (restoreWarning is not null)
                ConfirmDialog.ShowInfo(this, "恢复播放位置", restoreWarning);
        }
        catch
        {
            // 一道额外护栏: 服务保证不抛, 这里只防御未来回归。
        }
    }

    private bool _isClosing;
    private bool _cleanupCompleted;
    private bool _isShowingOutputError;
    private bool _outputErrorSubscribed;

    /// <summary>
    /// 关闭时：合并最新窗口几何到设置文件，再让 VM 清理播放器资源，最后写队列快照。
    ///
    /// 关键纪律（cancel-and-close 模式）：本方法是 async void，多次 await 会让 WPF
    /// 在第一个 await yield 后立即继续关闭流程 —— ShutdownMode.OnLastWindowClose 会
    /// 触发 Application.Shutdown → Dispatcher.InvokeShutdown，把后续 await 的
    /// 续延扔进死消息循环。Phase 3 时仅有 2 个 await，settings 写盘抢在 dispatcher
    /// 关停前完成；Phase 4 加入 queue.json 写盘后 await 链变深，必须把首次 Closing
    /// 取消、做完异步工作再 Close()。Phase 6 把 queue.json 写盘下沉到 MainViewModel.CleanupAsync,
    /// 此处 await 链变成 settings UpdateAsync + CleanupAsync 两段, cancel-and-close 模式继续保护。
    /// </summary>
    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        // 清理已完成：放行第二次 Closing。
        if (_cleanupCompleted) return;

        // 首次进入：拦下关闭，跑完所有异步写盘。
        e.Cancel = true;
        if (_isClosing) return;
        _isClosing = true;

        if (_outputErrorSubscribed)
        {
            _vm.Player.OutputDeviceError -= HandleOutputDeviceError;
            _outputErrorSubscribed = false;
        }

        // 提前在 UI 线程读出 WPF DependencyProperty —— UpdateAsync 内部
        // ConfigureAwait(false) 后 mutator 会在 thread-pool 上执行，
        // 那里读 Left/Top/Width/ActualHeight 会抛 InvalidOperationException
        var left = Left;
        var top = Top;
        var width = Width;
        var height = ActualHeight;

        Exception? cleanupError = null;
        try
        {
            // 锁内 read-modify-write：仅改窗口几何，DefaultVolume 等其他字段保留磁盘最新值
            try
            {
                await _persistence.UpdateAsync(s => s with
                {
                    WindowLeft = left, WindowTop = top,
                    WindowWidth = width, WindowHeight = height
                });
            }
            catch { /* 关闭流程不打扰用户 */ }

            await _vm.CleanupAsync();
        }
        catch (Exception ex)
        {
            cleanupError = ex;
        }
        finally
        {
            // 即使清理异常也必须放行关闭，并留下可观察记录，避免窗口永久卡死。
            _cleanupCompleted = true;
            if (cleanupError is not null)
                System.Diagnostics.Trace.TraceError(cleanupError.ToString());
            Close();
        }
    }

    /// <summary>单实例展示输出设备不可用或断开提示；关闭中或已有弹窗在显示时不堆叠。</summary>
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
            ConfirmDialog.ShowInfo(this, "音频输出", message);
        }
        finally
        {
            _isShowingOutputError = false;
        }
    }

    /// <summary>
    /// 防外接屏拔掉后窗口"飘到屏外"：
    /// 检查窗口中心是否在虚拟屏（所有显示器合集）内，不在则回落到主屏居中。
    /// </summary>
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

    /// <summary>侧边栏拖拽中实时限制列宽，到达上限时锁死。</summary>
    private void SidebarSplitter_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        var max = ContentGrid.ActualWidth / 2;
        if (SidebarCol.Width.Value >= max && e.HorizontalChange > 0)
        {
            SidebarCol.Width = new GridLength(max);
            e.Handled = true;
        }
    }

    /// <summary>曲目信息拖拽中实时限制列宽，到达上限时锁死。</summary>
    private void TrackInfoSplitter_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        var max = ContentGrid.ActualWidth / 2;
        // 右侧 splitter 向左拖时 HorizontalChange < 0（列变宽）
        if (TrackInfoCol.Width.Value >= max && e.HorizontalChange < 0)
        {
            TrackInfoCol.Width = new GridLength(max);
            e.Handled = true;
        }
    }

    /// <summary>窗口大小变化时也限制列宽。</summary>
    private void ContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var max = ContentGrid.ActualWidth / 2;
        if (SidebarCol.Width.Value > max)
            SidebarCol.Width = new GridLength(max);
        if (TrackInfoCol.Width.Value > max)
            TrackInfoCol.Width = new GridLength(max);
    }

    /// <summary>Ctrl+F 聚焦搜索框；Ctrl+, 打开设置对话框。</summary>
    private void MainWindow_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control &&
            _vm.IsLibraryViewActive && IsEnabled)
        {
            LibraryPanel.FocusSearch();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
        {
            var playbackService = App.GetService<IPlaybackService>();
            var fileDialog = App.GetService<IFileDialogService>();
            if (SettingsDialog.Show(
                    this, _persistence, playbackService, _vm.Player, fileDialog))
            {
                // 只有库根目录真的变了才重扫；频谱/音量保存不应触发整库刷新
                _ = _vm.Library.RefreshIfRootsChangedAsync();
            }
            e.Handled = true;
        }
    }
}
