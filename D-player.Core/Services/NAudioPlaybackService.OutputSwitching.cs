using System.Runtime.InteropServices;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using DPlayer.Models;

namespace DPlayer.Services;

public sealed partial class NAudioPlaybackService
{
    private const string DeviceOpenFailedMessage =
        "当前音频输出设备无法打开或已断开连接。\n请检查设备电源或在底部播放栏切换其他输出设备。";

    /// <summary>
    /// 用当前输出工厂热切换播放链：保留曲目、播放位置、播放/暂停态、音量、EQ 与频谱设置。
    /// 先在锁内摘下旧链（避免拆除触发曲尾误判），再在线程池拆除旧设备并建新链，最后回到锁内安装。
    /// </summary>
    public async Task SwitchOutputAsync(bool attachOutput = true)
    {
        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            PlaybackChain? old;
            bool wasPlaying;
            Track track;
            TimeSpan resumePos;
            long activeTransitionSeq;
            ReplayGainTrackData rgData;
            bool preferAlbumGain;
            PlayState priorNonPlayingState;
            long cancelVersion;
            ChainBuildConfig config;

            lock (_chainGate)
            {
                _playIntentVersion++;
                old = _current;
                if (_disposed || old == null) return;
                if (!attachOutput && old.Output == null && _state != PlayState.Playing) return;

                wasPlaying = _state == PlayState.Playing;
                (_, track, resumePos, activeTransitionSeq, rgData, preferAlbumGain, _) =
                    old.Gapless.SnapshotActiveStateWithReplayGain();
                priorNonPlayingState = (_state == PlayState.Stopped && resumePos == TimeSpan.Zero)
                    ? PlayState.Stopped
                    : PlayState.Paused;
                cancelVersion = _loadCancelVersion;
                config = SnapshotBuildConfigLocked();

                _current = null;
                old.StopRequested = true;
            }

            PlaybackChain? newChain = null;
            AudioOutputUnavailableException? outputUnavailable = null;
            Exception? sourceError = null;

            await Task.Run(() =>
            {
                old.Dispose();
                try
                {
                    newChain = BuildChain(
                        track,
                        resumePos,
                        attachOutput: attachOutput,
                        allowHeadlessOnOutputUnavailable: true,
                        config,
                        out outputUnavailable,
                        initialTransitionSeq: activeTransitionSeq,
                        initialReplayGainData: rgData,
                        initialPreferAlbumGain: preferAlbumGain);
                }
                catch (Exception ex)
                {
                    sourceError = ex;
                }
            }).ConfigureAwait(false);

            if (sourceError != null)
            {
                bool notifyFailure;
                lock (_chainGate)
                {
                    notifyFailure = !_disposed && cancelVersion == _loadCancelVersion;
                    if (notifyFailure)
                        SetState(PlayState.Stopped);
                }

                if (notifyFailure)
                    PostTrackClearedWithError(cancelVersion, sourceError.Message);
                return;
            }

            bool install;
            long session = 0;
            bool startPolling = false;
            (Track Track, bool PreferAlbumGain, long Version)? pendingReArm = null;
            lock (_chainGate)
            {
                install = !_disposed && cancelVersion == _loadCancelVersion && newChain != null;
                if (install)
                {
                    _current = newChain!;
                    ApplyLiveConfigsLocked(newChain!);

                    if (newChain!.Output != null)
                    {
                        if (wasPlaying)
                        {
                            if (TryStartOutputLocked(newChain, out session, out var playEx))
                                startPolling = true;
                            else
                            {
                                SetState(PlayState.Paused);
                                outputUnavailable ??= ToOutputUnavailableException(playEx!);
                            }
                        }
                        else
                        {
                            SetState(priorNonPlayingState);
                        }
                    }
                    else
                    {
                        SetState(wasPlaying || resumePos > TimeSpan.Zero ? PlayState.Paused : PlayState.Stopped);
                    }

                    pendingReArm = ScheduleReArmNextTrackLocked(newChain);
                }
            }

            if (!install)
            {
                newChain?.Dispose();
                return;
            }

            StartScheduledReArm(newChain!, pendingReArm);

            if (startPolling)
                _ = PollPositionAsync(session);

            PostChainResumedOnUiThread(newChain!, activeTransitionSeq, resumePos);

            if (outputUnavailable != null)
                RaiseOnUIThread(OutputDeviceError, outputUnavailable.Message);
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>
    /// 对无输出待命链或故障链执行后台按需补挂并起播。
    /// 保持原链在位直到新链成功就绪；若期间发生 Pause/Stop/Unload/Dispose/Load，则废弃新链不动原链。
    /// </summary>
    private async Task AttachOutputAndPlayAsync(PlaybackChain targetChain, long intentVersion)
    {
        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Track track;
            TimeSpan resumePos;
            long activeTransitionSeq;
            ReplayGainTrackData rgData;
            bool preferAlbumGain;
            ChainBuildConfig config;

            lock (_chainGate)
            {
                if (_disposed || !ReferenceEquals(_current, targetChain) || intentVersion != _playIntentVersion)
                    return;

                (_, track, resumePos, activeTransitionSeq, rgData, preferAlbumGain, _) =
                    targetChain.Gapless.SnapshotActiveStateWithReplayGain();
                config = SnapshotBuildConfigLocked();
            }

            var buildResult = await Task.Run(
                () => TryBuildAttachedChain(track, resumePos, config, activeTransitionSeq, rgData, preferAlbumGain))
                .ConfigureAwait(false);

            if (buildResult.OutputError != null)
            {
                bool notifyDeviceError = false;
                lock (_chainGate)
                {
                    if (!_disposed && ReferenceEquals(_current, targetChain) && intentVersion == _playIntentVersion)
                    {
                        var currentPos = TryGetPosition(targetChain);
                        SetState(currentPos > TimeSpan.Zero ? PlayState.Paused : PlayState.Stopped);
                        notifyDeviceError = true;
                    }
                }

                if (notifyDeviceError)
                    RaiseOnUIThread(OutputDeviceError, buildResult.OutputError.Message);
                return;
            }

            if (buildResult.SourceError != null)
            {
                PlaybackChain? toDispose = null;
                long cancelVersion = 0;
                lock (_chainGate)
                {
                    if (!_disposed && ReferenceEquals(_current, targetChain) && intentVersion == _playIntentVersion)
                    {
                        toDispose = _current;
                        _current = null;
                        targetChain.StopRequested = true;
                        cancelVersion = _loadCancelVersion;
                        SetState(PlayState.Stopped);
                    }
                }

                toDispose?.Dispose();
                if (toDispose != null)
                    PostTrackClearedWithError(cancelVersion, buildResult.SourceError.Message);
                return;
            }

            var newChain = buildResult.Chain!;
            bool install;
            long session = 0;
            TimeSpan finalResumePos = resumePos;
            AudioOutputUnavailableException? playFailed = null;
            (Track Track, bool PreferAlbumGain, long Version)? pendingReArm = null;

            lock (_chainGate)
            {
                install = !_disposed && ReferenceEquals(_current, targetChain) && intentVersion == _playIntentVersion;
                if (install)
                {
                    // 补挂阻塞于 Init 期间用户可能拖过进度条：安装前同步一次最新位置
                    finalResumePos = TryGetPosition(targetChain);
                    if (finalResumePos != resumePos)
                        newChain.Gapless.TrySeek(finalResumePos);

                    targetChain.StopRequested = true;
                    _current = newChain;
                    ApplyLiveConfigsLocked(newChain);

                    if (!TryStartOutputLocked(newChain, out session, out var playEx))
                    {
                        SetState(finalResumePos > TimeSpan.Zero ? PlayState.Paused : PlayState.Stopped);
                        playFailed = ToOutputUnavailableException(playEx!);
                    }

                    pendingReArm = ScheduleReArmNextTrackLocked(newChain);
                }
            }

            if (!install)
            {
                newChain.Dispose();
                return;
            }

            targetChain.Dispose();
            StartScheduledReArm(newChain, pendingReArm);

            if (playFailed != null)
            {
                RaiseOnUIThread(OutputDeviceError, playFailed.Message);
                return;
            }

            _ = PollPositionAsync(session);
            PostChainResumedOnUiThread(newChain, activeTransitionSeq, finalResumePos);
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>
    /// 在线程池上构建一条播放链（Source → Equalizer → Aggregator → Volume → Output）。
    /// 音源创建失败始终原样重抛；仅当允许无输出待命且失败发生在输出创建/Init 阶段时，
    /// 才回落为 <c>Output = null</c> 的无输出待命链。
    /// </summary>
    private PlaybackChain BuildChain(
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

    private AttachBuildResult TryBuildAttachedChain(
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

    private (GaplessSampleProvider Gapless, EqualizerSampleProvider Equalizer, SampleAggregator Aggregator, VolumeSampleProvider Volume)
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

    private ChainBuildConfig SnapshotBuildConfigLocked() =>
        new(_volume, _equalizerConfig, _spectrumConfig, EnsureLatestReplayGainConfigSnapshot());

    private readonly record struct ChainBuildConfig(
        float Volume, EqualizerConfig EqConfig, SpectrumConfig SpectrumConfig, ReplayGainConfigSnapshot ReplayGainSnapshot);

    private PlaybackChain FinalizeChain(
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

        gapless.SetTransitionCallback((nextTrack, ver, seq) => OnChainGaplessTransitioned(chain, nextTrack, ver, seq));

        chain.SpectrumHandler = data =>
        {
            if (ReferenceEquals(Volatile.Read(ref _current), chain))
                RaiseOnUIThread(SpectrumDataAvailable, data);
        };
        aggregator.SpectrumDataReady += chain.SpectrumHandler;

        if (output != null)
        {
            chain.StoppedHandler = (_, e) => OnPlaybackStopped(chain, e);
            output.PlaybackStopped += chain.StoppedHandler;
        }

        return chain;
    }

    /// <summary>装载/热切/补挂窗口内配置 setter 仅写了字段；安装瞬间在 _chainGate 内重放一次最新配置。</summary>
    private void ApplyLiveConfigsLocked(PlaybackChain chain)
    {
        chain.Volume.Volume = _volume;
        chain.Aggregator.Enabled = _spectrumConfig.Enabled;
        chain.Equalizer.Update(_equalizerConfig);
        ApplyLiveReplayGainConfigLocked(chain);
    }

    private bool TryStartOutputLocked(PlaybackChain chain, out long session, out Exception? failure)
    {
        chain.StopRequested = false; // 新的播放会话开始：此后的曲尾停止才是"自然播完"
        try
        {
            chain.Output!.Play();
            session = ++_playSession;
            SetState(PlayState.Playing);
            failure = null;
            return true;
        }
        catch (Exception ex) when (IsOutputSetupException(ex))
        {
            chain.OutputFaulted = true;
            session = 0;
            failure = ex;
            return false;
        }
    }

    private static void TryControlOutput(PlaybackChain chain, Action<IWavePlayer> action)
    {
        if (chain.Output == null) return;
        try { action(chain.Output); }
        catch (Exception ex) when (IsOutputSetupException(ex) || ex is ObjectDisposedException)
        {
            chain.OutputFaulted = true;
        }
    }

    private void PostPositionOnCurrentChain(PlaybackChain chain, TimeSpan position)
    {
        _syncContext.Post(_ =>
        {
            if (ReferenceEquals(Volatile.Read(ref _current), chain))
            {
                ReportChainActiveReplayGainState(chain);
                PositionChanged?.Invoke(position);
            }
        }, null);
    }

    private void PostTrackClearedWithError(long cancelVersion, string errorMessage)
    {
        _syncContext.Post(_ =>
        {
            if (_disposed || cancelVersion != Volatile.Read(ref _loadCancelVersion)) return;
            ClearActiveReplayGainStateIfNoCurrentChain();
            TrackChanged?.Invoke(null);
            DurationChanged?.Invoke(TimeSpan.Zero);
            PositionChanged?.Invoke(TimeSpan.Zero);
            PlaybackError?.Invoke(errorMessage);
        }, null);
    }

    private static TimeSpan TryGetPosition(PlaybackChain chain) =>
        chain.Gapless.TryGetCurrentTime();

    private static bool IsOutputSetupException(Exception ex) =>
        ex is AudioOutputUnavailableException
            or COMException
            or InvalidOperationException
            or NotSupportedException
            or ArgumentException;

    private static AudioOutputUnavailableException ToOutputUnavailableException(Exception ex) =>
        ex as AudioOutputUnavailableException
        ?? new AudioOutputUnavailableException(null, DeviceOpenFailedMessage, ex);

    private static void DisposePartialResources(
        IWavePlayer? output, SampleAggregator? aggregator, IDisposable? headResource)
    {
        try { output?.Dispose(); } catch { }
        try { aggregator?.Dispose(); } catch { }
        try { headResource?.Dispose(); } catch { }
    }

    private readonly record struct AttachBuildResult(
        PlaybackChain? Chain,
        AudioOutputUnavailableException? OutputError,
        Exception? SourceError)
    {
        public static AttachBuildResult FromChain(PlaybackChain chain) => new(chain, null, null);
        public static AttachBuildResult FromOutputError(AudioOutputUnavailableException ex) => new(null, ex, null);
        public static AttachBuildResult FromSourceError(Exception ex) => new(null, null, ex);
    }

    /// <summary>
    /// 一条播放链的完整快照。对象一旦安装即为只读（配置通过各自的 provider 实时下发），
    /// 拆除时按"解订阅 → 停止输出 → 释放聚合器（join FFT 线程）→ 释放解码器"的顺序执行。
    /// 输出类的 Stop/Dispose 可能阻塞等待播放线程退出，因此绝不能在 _chainGate 内调用 Dispose。
    /// </summary>
    private sealed class PlaybackChain : IDisposable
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
}
