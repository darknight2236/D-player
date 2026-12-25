using System.Runtime.InteropServices;
using DPlayer.Models;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DPlayer.Services;

internal readonly record struct ChainBuildConfig(
    float Volume,
    EqualizerConfig EqConfig,
    SpectrumConfig SpectrumConfig,
    ReplayGainConfigSnapshot ReplayGainSnapshot);

internal readonly record struct AttachBuildResult(
    PlaybackChain? Chain,
    AudioOutputUnavailableException? OutputError,
    Exception? SourceError)
{
    public static AttachBuildResult FromChain(PlaybackChain chain) => new(chain, null, null);
    public static AttachBuildResult FromOutputError(AudioOutputUnavailableException ex) => new(null, ex, null);
    public static AttachBuildResult FromSourceError(Exception ex) => new(null, null, ex);
}

/// <summary>
/// 无状态、零锁的播放链构建器：负责打开解码源、串联 Gapless/EQ/频谱/音量管线、
/// 按需创建与初始化输出设备，并在异常路径可靠释放半成品资源。
/// </summary>
internal sealed class PlaybackChainFactory
{
    internal const string DeviceOpenFailedMessage =
        "当前音频输出设备无法打开或已断开连接。\n请检查设备电源或在底部播放栏切换其他输出设备。";

    private readonly IAudioSourceFactory _sourceFactory;
    private readonly IAudioOutputFactory _outputFactory;
    private readonly Action<PlaybackChain, Track, long, long> _onGaplessTransitioned;
    private readonly Action<PlaybackChain, float[]> _onSpectrumDataReady;
    private readonly Action<PlaybackChain, StoppedEventArgs> _onPlaybackStopped;

    public PlaybackChainFactory(
        IAudioSourceFactory sourceFactory,
        IAudioOutputFactory outputFactory,
        Action<PlaybackChain, Track, long, long> onGaplessTransitioned,
        Action<PlaybackChain, float[]> onSpectrumDataReady,
        Action<PlaybackChain, StoppedEventArgs> onPlaybackStopped)
    {
        _sourceFactory = sourceFactory ?? throw new ArgumentNullException(nameof(sourceFactory));
        _outputFactory = outputFactory ?? throw new ArgumentNullException(nameof(outputFactory));
        _onGaplessTransitioned = onGaplessTransitioned ?? throw new ArgumentNullException(nameof(onGaplessTransitioned));
        _onSpectrumDataReady = onSpectrumDataReady ?? throw new ArgumentNullException(nameof(onSpectrumDataReady));
        _onPlaybackStopped = onPlaybackStopped ?? throw new ArgumentNullException(nameof(onPlaybackStopped));
    }

    /// <summary>
    /// 在线程池上构建一条播放链（Source → Equalizer → Aggregator → Volume → Output）。
    /// 音源创建失败始终原样重抛；仅当允许无输出待命且失败发生在输出创建/Init 阶段时，
    /// 才回落为 <c>Output = null</c> 的无输出待命链。
    /// </summary>
    public PlaybackChain BuildChain(
        Track track,
        TimeSpan? initialPosition,
        bool attachOutput,
        bool allowHeadlessOnOutputUnavailable,
        ChainBuildConfig config,
        out AudioOutputUnavailableException? outputUnavailable,
        long initialTransitionSeq = 0,
        ReplayGainTrackData? initialReplayGainData = null,
        bool initialPreferAlbumGain = false)
    {
        outputUnavailable = null;
        GaplessSampleProvider? gapless = null;
        SampleAggregator? aggregator = null;
        IWavePlayer? output = null;
        PlaybackChain? chain = null;

        try
        {
            (gapless, var equalizer, aggregator, var volumeProvider) =
                OpenSourceAndPipeline(
                    track, initialPosition, config, initialTransitionSeq, initialReplayGainData, initialPreferAlbumGain);

            if (attachOutput)
            {
                try
                {
                    output = _outputFactory.CreateOutput();
                    output.Init(volumeProvider);
                }
                catch (Exception ex) when (allowHeadlessOnOutputUnavailable && IsOutputSetupException(ex))
                {
                    try { output?.Dispose(); } catch { }
                    output = null;
                    outputUnavailable = ToOutputUnavailableException(ex);
                }
            }

            chain = FinalizeChain(gapless, equalizer, aggregator, volumeProvider, output);
            return chain;
        }
        catch
        {
            if (chain != null)
                chain.Dispose();
            else
                DisposePartialResources(output, aggregator, gapless);
            throw;
        }
    }

    public AttachBuildResult TryBuildAttachedChain(
        Track track,
        TimeSpan resumePos,
        ChainBuildConfig config,
        long initialTransitionSeq = 0,
        ReplayGainTrackData? initialReplayGainData = null,
        bool initialPreferAlbumGain = false)
    {
        IWavePlayer? output = null;
        GaplessSampleProvider? gapless = null;
        SampleAggregator? aggregator = null;

        try
        {
            // 先试探输出设备，仍离线时无需重开解码源
            try
            {
                output = _outputFactory.CreateOutput();
            }
            catch (Exception ex) when (IsOutputSetupException(ex))
            {
                return AttachBuildResult.FromOutputError(ToOutputUnavailableException(ex));
            }

            (gapless, var equalizer, aggregator, var volumeProvider) =
                OpenSourceAndPipeline(
                    track, resumePos, config, initialTransitionSeq, initialReplayGainData, initialPreferAlbumGain);

            try
            {
                output.Init(volumeProvider);
            }
            catch (Exception ex) when (IsOutputSetupException(ex))
            {
                DisposePartialResources(output, aggregator, gapless);
                return AttachBuildResult.FromOutputError(ToOutputUnavailableException(ex));
            }

            var chain = FinalizeChain(gapless, equalizer, aggregator, volumeProvider, output);
            return AttachBuildResult.FromChain(chain);
        }
        catch (Exception ex)
        {
            DisposePartialResources(output, aggregator, gapless);
            return AttachBuildResult.FromSourceError(ex);
        }
    }

    internal (GaplessSampleProvider Gapless, EqualizerSampleProvider Equalizer, SampleAggregator Aggregator, VolumeSampleProvider Volume)
        OpenSourceAndPipeline(
            Track track,
            TimeSpan? initialPosition,
            ChainBuildConfig config,
            long initialTransitionSeq,
            ReplayGainTrackData? initialReplayGainData,
            bool initialPreferAlbumGain)
    {
        var source = _sourceFactory.Create(track.FilePath);
        GaplessSampleProvider? gapless = null;
        SampleAggregator? aggregator = null;
        try
        {
            if (initialPosition is { } pos && pos > TimeSpan.Zero)
                source.CurrentTime = ClampToDuration(pos, source.TotalTime);

            // Phase 34: GaplessSampleProvider → EqualizerSampleProvider → SampleAggregator → VolumeSampleProvider
            gapless = new GaplessSampleProvider(
                track, source, initialTransitionSeq: initialTransitionSeq,
                initialReplayGainConfig: config.ReplayGainSnapshot.Config,
                initialTrackData: initialReplayGainData, initialPreferAlbumGain: initialPreferAlbumGain,
                initialReplayGainConfigVersion: config.ReplayGainSnapshot.Version);
            var equalizer = new EqualizerSampleProvider(gapless, config.EqConfig);
            aggregator = new SampleAggregator(equalizer, config.SpectrumConfig);
            var volumeProvider = new VolumeSampleProvider(aggregator) { Volume = config.Volume };
            return (gapless, equalizer, aggregator, volumeProvider);
        }
        catch
        {
            DisposePartialResources(null, aggregator, (IDisposable?)gapless ?? source);
            throw;
        }
    }

    internal PlaybackChain FinalizeChain(
        GaplessSampleProvider gapless,
        EqualizerSampleProvider equalizer,
        SampleAggregator aggregator,
        VolumeSampleProvider volumeProvider,
        IWavePlayer? output)
    {
        var chain = new PlaybackChain
        {
            Gapless = gapless,
            Equalizer = equalizer,
            Aggregator = aggregator,
            Volume = volumeProvider,
            Output = output
        };

        gapless.SetTransitionCallback((nextTrack, ver, seq) => _onGaplessTransitioned(chain, nextTrack, ver, seq));

        chain.SpectrumHandler = data => _onSpectrumDataReady(chain, data);
        aggregator.SpectrumDataReady += chain.SpectrumHandler;

        if (output != null)
        {
            chain.StoppedHandler = (_, e) => _onPlaybackStopped(chain, e);
            output.PlaybackStopped += chain.StoppedHandler;
        }

        return chain;
    }

    internal static bool IsOutputSetupException(Exception ex) =>
        ex is AudioOutputUnavailableException
            or COMException
            or InvalidOperationException
            or NotSupportedException
            or ArgumentException;

    internal static AudioOutputUnavailableException ToOutputUnavailableException(Exception ex) =>
        ex as AudioOutputUnavailableException
        ?? new AudioOutputUnavailableException(null, DeviceOpenFailedMessage, ex);

    internal static void DisposePartialResources(
        IWavePlayer? output, SampleAggregator? aggregator, IDisposable? headResource)
    {
        try { output?.Dispose(); } catch { }
        try { aggregator?.Dispose(); } catch { }
        try { headResource?.Dispose(); } catch { }
    }

    /// <summary>把位置截断到 [0, TotalTime]，防止解码器尾部浮点越界（如 245.012s 上报到时长 245.000s 的曲）。</summary>
    private static TimeSpan ClampToDuration(TimeSpan pos, TimeSpan total)
    {
        if (pos < TimeSpan.Zero) return TimeSpan.Zero;
        if (total > TimeSpan.Zero && pos > total) return total;
        return pos;
    }
}
