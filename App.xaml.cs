using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using DPlayer.Configuration;
using DPlayer.Extensions;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;

namespace DPlayer;

/// <summary>
/// 应用入口(替代默认 StartupUri 启动方式, 便于注入 DI 容器)。
///
/// Phase 6 新增 GetService&lt;T&gt; 静态入口 —— 给 View 层 code-behind 在事件
/// 处理(双击播放等)中按需取 PlaylistsViewModel, 避免 PlaylistView 与
/// PlaylistsViewModel 之间硬绑 DataContext 通道。
/// Phase 36 新增按数据目录隔离的单实例守卫与跨进程唤醒。
/// </summary>
public partial class App : Application
{
    private const int AsfwAny = -1;
    private static readonly nint HwndBroadcast = (nint)0xFFFF;

    private static ServiceProvider? _services;
    private Mutex? _singleInstanceMutex;
    private SingleInstancePipeServer? _ipcServer;

    /// <summary>
    /// 取一个 DI 单例/瞬态。仅供 View 层 code-behind 在事件处理中使用 ——
    /// VM 之间永远走构造函数注入, 不要调用本方法。
    /// </summary>
    public static T GetService<T>() where T : notnull
    {
        if (_services is null)
            throw new InvalidOperationException("ServiceProvider not initialized; called before App.OnStartup.");
        return _services.GetRequiredService<T>();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // WPF 壳的数据目录 = %LocalAppData%\D-player（与更名前落盘位置一致，老用户数据不搬家）。
        // 同一个实例同时喂给单实例分桶、迁移与 DI，避免两处字面量各改一半。
        var dataPaths = new DPlayerDataPaths { FolderName = "D-player" };

        var (mutexName, activateMsgName) = dataPaths.GetSingleInstanceIdentifiers();
        var pipeName = dataPaths.GetSingleInstancePipeName();
        var activateMsg = RegisterWindowMessageW(activateMsgName);
        _singleInstanceMutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
        if (!createdNew)
        {
            // 将前台激活权限移交给已有实例，通过当前用户命名管道投递命令行参数并立即退出（不碰迁移、JSON 或音频设备）
            AllowSetForegroundWindow(AsfwAny);
            var sent = SingleInstancePipeClient.TrySend(pipeName, e.Args);
            if (!sent && e.Args.Length == 0 && activateMsg != 0)
                PostMessageW(HwndBroadcast, activateMsg, nint.Zero, nint.Zero);
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        // 抢占单实例互斥锁后立刻启动命名管道监听，并将冷启动参数压入早鸟 FIFO 队列首项，
        // 避免外壳注册/迁移/DI 构建期间的资源管理器并发短进程丢件或乱序。
        try
        {
            _ipcServer = new SingleInstancePipeServer(pipeName);
            if (e.Args.Length > 0)
                _ipcServer.EnqueueInitialArguments(e.Args);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"[SingleInstanceIpc] Failed to start pipe server '{pipeName}': {ex.Message}");
            _ipcServer = null;
        }

        // 绑定显式 AUMID 并幂等维护 HKCU DisplayName 与开始菜单 D-player.lnk（必须在窗口与 SMTC 创建之前，且位于单实例守卫之后避免双开竞态）
        Views.WindowsShellIdentity.EnsureProcessAndShellRegistration();

        // 更名 UmaPlayer → D-player：在持久化服务被 DI 构造前，先把旧数据目录迁移到新目录
        LegacyDataMigration.MigrateIfNeeded(dataPaths);

        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .Build();

        var services = new ServiceCollection();
        services.AddDPlayerCore(configuration, dataPaths);
        services.AddSingleton<IFileDialogService, Win32FileDialogService>();
        _services = services.BuildServiceProvider();

        // 注意:MainWindow 需要 settings persistence 用于恢复/保存窗口位置,
        // 因此这里显式解析后通过构造函数传入(而非让 DI 解析窗口)。
        // queue 持久化已下沉到 MainViewModel.InitializeAsync/CleanupAsync, 不再在此显式拉取。
        var vm = _services.GetRequiredService<MainViewModel>();
        if (_ipcServer is null && e.Args.Length > 0)
            vm.SubmitExternalLaunchArguments(e.Args);
        var persistence = _services.GetRequiredService<ISettingsPersistence>();

        // 避免在 UI DispatcherSynchronizationContext 上直接阻塞 LoadAsync 引发死锁
        var themeMode = AppThemeMode.Dark;
        var enableAcrylic = true;
        try
        {
            var settings = Task.Run(() => persistence.LoadAsync()).GetAwaiter().GetResult();
            themeMode = AppThemeModes.Parse(settings.ThemeMode);
            enableAcrylic = settings.EnableAcrylicBackdrop;
        }
        catch
        {
            // 设置读取失败时回落默认深色 + 亚克力材质，不阻塞启动
        }

        Views.Theming.ThemeManager.Initialize(themeMode, enableAcrylic);

        var mainWindow = new Views.MainWindow(vm, persistence, activateMsg, _ipcServer);
        MainWindow = mainWindow;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _ipcServer?.Dispose();
        _ipcServer = null;

        Views.Theming.ThemeManager.Shutdown();

        // 触发 Singleton 服务的 Dispose(NAudioPlaybackService 借此释放音频设备)
        (_services as IDisposable)?.Dispose();
        _services = null;

        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); }
            catch (ApplicationException) { /* 异常退出路径或线程切换时安全兜底 */ }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);
}
