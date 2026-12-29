using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using DPlayer.Configuration;
using DPlayer.Services;
using DPlayer.Services.PlayHistory;
using DPlayer.Services.PlaylistFiles;
using DPlayer.Services.ReplayGain;
using DPlayer.ViewModels;

namespace DPlayer.Extensions;

/// <summary>
/// DI 容器注册中心 —— 集中维护共享服务的生命周期与实现绑定，
/// 让 App.OnStartup 只需一行 `services.AddDPlayerCore(configuration, dataPaths)`。
/// UI 相关服务（文件对话框等）由各壳自行注册；用户数据目录（<see cref="DPlayerDataPaths"/>）
/// 由各壳传入，两个壳各写各的目录。
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddDPlayerCore(
        this IServiceCollection services,
        IConfiguration configuration,
        DPlayerDataPaths dataPaths)
    {
        // 用户数据目录 —— 三个持久化服务都依赖它，先注册再谈其他
        services.AddSingleton(dataPaths);

        // 配置 —— 仅绑定 "Player" 子节，避免与其他节冲突
        services.Configure<AppSettings>(configuration.GetSection("Player"));

        // 业务服务（Singleton —— 持有音频设备/文件句柄等长期资源）
        services.AddSingleton<IPlaybackService, NAudioPlaybackService>();
        services.AddSingleton<ISettingsPersistence, JsonSettingsPersistence>();

        // Phase 6: 多歌单持久化 (替换 IQueuePersistence)
        services.AddSingleton<IPlaylistService, JsonPlaylistService>();

        // ASIO 惰性 STA 消息泵宿主（具体单例注册，构造期零线程/硬件开销，退出时随容器 Dispose）
        services.AddSingleton<AsioStaThreadHost>();

        // 音频输出设备管理（Singleton —— 构造期零硬件调用，按需枚举 WASAPI 设备与 ASIO 驱动）
        services.AddSingleton<IAudioDeviceManager>(sp =>
            new WasapiAudioDeviceManager(sp.GetRequiredService<AsioStaThreadHost>()));

        // 三态路由输出工厂（Transient —— WASAPI 原样委托 WasapiAudioOutputFactory，ASIO 走 AsioManagedWavePlayer）
        services.AddTransient<IAudioOutputFactory>(sp =>
            new RoutingAudioOutputFactory(
                sp.GetRequiredService<IAudioDeviceManager>(),
                sp.GetRequiredService<AsioStaThreadHost>()));

        // 元数据读取（Singleton —— 无状态、纯函数式接口）
        services.AddSingleton<ITrackMetadataReader, AtlMetadataReader>();

        // Phase 37: 纯本地歌词惰性加载服务（无状态、按需读盘）
        services.AddSingleton<ILyricsService, LyricsService>();

        // Phase 39: ReplayGain 响度缓存与运行时/扫描服务
        services.AddSingleton<IReplayGainCache, JsonReplayGainCache>();
        services.AddSingleton<IReplayGainService, ReplayGainService>();

        // Phase 43: 播放历史持久化与完成度/首次入库追踪服务
        services.AddSingleton<IPlayHistoryStore, JsonPlayHistoryStore>();
        services.AddSingleton<IPlayHistoryService, PlayHistoryService>();

        // Phase 47: 按需只读曲目属性检视与资源管理器文件定位规划服务
        services.AddSingleton<ITrackInspectorService, TrackInspectorService>();

        // Phase 10: 库扫描 + 元数据缓存
        services.AddSingleton<ILibraryScannerService, LibraryScannerService>();
        services.AddSingleton<ILibraryCache, JsonLibraryCache>();

        // Phase 25: 共享根扫描事务（同根枚举、差分与缓存保存串行化）
        services.AddSingleton<ILibraryRootScanner, LibraryRootScanner>();

        // Phase 25: 惰性文件系统监听；构造/解析不启动 watcher
        services.AddSingleton<ILibraryWatcher, FileSystemLibraryWatcher>();
        services.AddSingleton<TimeProvider>(TimeProvider.System);

        // Phase 18: 播放列表文件导入导出（无状态、纯文件 IO → Singleton）
        services.AddSingleton<IPlaylistFileService, PlaylistFileService>();

        // ViewModel
        services.AddTransient<PlayerViewModel>();
        // PlaylistViewModel 由 PlaylistsViewModel 通过工厂创建; 工厂封装依赖, seed 是动态参数。
        services.AddTransient<Func<Models.Playlist, PlaylistViewModel>>(sp => seed =>
            new PlaylistViewModel(
                seed,
                sp.GetRequiredService<IPlaybackService>(),
                sp.GetRequiredService<IFileDialogService>(),
                sp.GetRequiredService<ITrackMetadataReader>(),
                sp.GetRequiredService<IPlaylistFileService>(),
                sp.GetRequiredService<IReplayGainService>()));
        services.AddSingleton<PlaylistsViewModel>();
        services.AddSingleton<LibraryViewModel>();
        services.AddTransient<MainViewModel>();

        return services;
    }
}
