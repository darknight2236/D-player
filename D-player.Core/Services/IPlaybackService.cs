using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// 核心播放服务抽象 —— VM 仅依赖此接口，便于替换底层实现（NAudio / BASS / 自研）。
///
/// 生命周期：DI 容器以 Singleton 注册；首次解析必须发生在 UI 线程，
/// 因为实现会捕获 SynchronizationContext.Current 用于事件回调封送。
/// </summary>
public interface IPlaybackService : IDisposable
{
    // —— 状态属性（只读快照） ——
    PlayState State { get; }
    Track? CurrentTrack { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }

    /// <summary>音量 0.0~1.0，超出会被 Clamp。</summary>
    float Volume { get; set; }

    /// <summary>当前链是否存在且输出缺失或已故障（用于判断是否需要重新挂载输出）。</summary>
    bool IsOutputUnavailable { get; }

    // —— 控制指令 ——

    /// <summary>
    /// 异步加载并准备一首曲目（<paramref name="attachOutput"/> 为 false 时仅打开解码源并建立无输出待命链，
    /// 不触碰音频硬件，待首次 <see cref="Play"/> 或 <see cref="SwitchOutputAsync"/> 时挂载输出）。
    /// </summary>
    Task LoadAsync(Track track, bool attachOutput = true);

    /// <summary>
    /// 用当前输出工厂重建当前曲目的音频输出链，保留播放位置、播放/暂停态、音量、EQ 与频谱设置。
    /// 当 <paramref name="attachOutput"/> 为 false 时仅拆离并释放已有音频输出、退回无输出待命链（不调用输出工厂也不触发 <see cref="OutputDeviceError"/>）；
    /// 若当前链本就无输出且未处于播放态，则原地保持不重开解码器。
    /// </summary>
    Task SwitchOutputAsync(bool attachOutput = true);

    void Play();
    void Pause();
    void Stop();

    /// <summary>
    /// 卸载当前曲目：停止播放并释放底层解码器/输出设备。
    /// 与 Stop() 区别：Stop() 仅暂停并把位置归零（下次 Play 会重播同一首），
    /// Unload() 之后调用 Play() 是 no-op，必须先 LoadAsync 一首新曲。
    /// 用于"清空队列"/"删除当前曲"等场景。
    /// </summary>
    void Unload();

    /// <summary>跳转到指定播放位置。</summary>
    void Seek(TimeSpan position);

    /// <summary>
    /// 预装载同规格下一曲以供曲尾采样级无缝衔接；传入 <c>null</c> 取消已预装槽位。
    /// 若下一曲采样率/声道不兼容或解码源打开失败，静默放弃并正常返回，绝不抛异常也不触发 <see cref="PlaybackError"/>，
    /// 当前曲自然播完后将回退到 <see cref="TrackEnded"/>。
    /// </summary>
    Task SetNextTrackAsync(Track? track);

    // —— 事件（所有事件保证在 UI 线程触发） ——
    event Action<PlayState> StateChanged;
    event Action<TimeSpan> PositionChanged;
    event Action<TimeSpan> DurationChanged;
    /// <summary>
    /// 当前曲目变化。新加载曲目时携带 Track；调用 Unload() 卸载时携带 null
    /// 通知 VM 清屏（清除标题/艺术家/专辑/封面显示）。
    /// </summary>
    event Action<Track?> TrackChanged;
    event Action<string>? PlaybackError;

    /// <summary>输出设备不可用或播放中途断开时的用户可读错误提示（与 PlaybackError 分离）。</summary>
    event Action<string>? OutputDeviceError;

    /// <summary>
    /// 曲目「自然播完」时触发（区别于用户 Stop 或异常）。
    /// 用于实现自动下一首：VM 订阅此事件计算并播放下一首。
    /// </summary>
    event Action? TrackEnded;

    /// <summary>
    /// 曲尾无缝衔接切入已预装载的下一曲时触发（已在 UI 线程），
    /// 在同批次 <c>PositionChanged(Zero) → DurationChanged → TrackChanged</c> 之后派发。
    /// </summary>
    event Action<Track>? GaplessTransitioned;

    /// <summary>
    /// 频谱数据可用事件（每帧 FFT 计算后触发，已在 UI 线程）。
    /// 载荷是每帧一份的快照：唯一订阅方 PlayerViewModel 会就地乘灵敏度后交给视图，
    /// 属于消费式使用 —— 订阅方不得缓存该数组或假定其跨帧不变。
    /// </summary>
    event Action<float[]>? SpectrumDataAvailable;

    /// <summary>
    /// 频谱配置（运行时可更新）
    /// </summary>
    SpectrumConfig SpectrumConfig { get; set; }

    /// <summary>
    /// 均衡器配置（运行时可更新；setter 实时下发到在链 EQ provider）。
    /// </summary>
    EqualizerConfig EqualizerConfig { get; set; }
}
