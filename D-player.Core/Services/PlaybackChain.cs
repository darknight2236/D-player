using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DPlayer.Services;

/// <summary>
/// 一条播放链的完整快照。对象一旦安装即为只读（配置通过各自的 provider 实时下发），
/// 拆除时按"解订阅 → 停止输出 → 释放聚合器（join FFT 线程）→ 释放解码器"的顺序执行。
/// 输出类的 Stop/Dispose 可能阻塞等待播放线程退出，因此绝不能在 _chainGate 内调用 Dispose。
/// </summary>
internal sealed class PlaybackChain : IDisposable
{
    private int _disposed;

    public required GaplessSampleProvider Gapless { get; init; }
    public required EqualizerSampleProvider Equalizer { get; init; }
    public required SampleAggregator Aggregator { get; init; }
    public required VolumeSampleProvider Volume { get; init; }
    public required IWavePlayer? Output { get; init; }
    public volatile bool StopRequested;
    public volatile bool OutputFaulted;
    public Action<float[]>? SpectrumHandler;
    public EventHandler<StoppedEventArgs>? StoppedHandler;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // 先解订阅：输出类 Stop() 会让仍订阅的回调看到"流结束"，
        // 拆链意图必须已由持有者置位（StopRequested）且回调侧按当前链判定。
        if (SpectrumHandler != null) Aggregator.SpectrumDataReady -= SpectrumHandler;
        if (Output != null)
        {
            if (StoppedHandler != null) Output.PlaybackStopped -= StoppedHandler;
            try { Output.Stop(); } catch { }
            try { Output.Dispose(); } catch { }
        }
        try { Aggregator.Dispose(); } catch { }
        try { Gapless.Dispose(); } catch { }
    }
}
