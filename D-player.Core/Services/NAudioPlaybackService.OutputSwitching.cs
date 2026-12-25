using NAudio.Wave;
using DPlayer.Models;

namespace DPlayer.Services;

public sealed partial class NAudioPlaybackService
{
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
                    newChain = _chainFactory.BuildChain(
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
                                outputUnavailable ??= PlaybackChainFactory.ToOutputUnavailableException(playEx!);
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
                () => _chainFactory.TryBuildAttachedChain(track, resumePos, config, activeTransitionSeq, rgData, preferAlbumGain))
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
                        playFailed = PlaybackChainFactory.ToOutputUnavailableException(playEx!);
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

    private ChainBuildConfig SnapshotBuildConfigLocked() =>
        new(_volume, _equalizerConfig, _spectrumConfig, EnsureLatestReplayGainConfigSnapshot());

    /// <summary>装载/热切/补挂窗口内配置 setter 仅写了字段；安装瞬间在 _chainGate 内重放一次最新配置。</summary>
    private void ApplyLiveConfigsLocked(PlaybackChain chain)
    {
        chain.Volume.Volume = _volume;
        chain.Aggregator.Enabled = _spectrumConfig.Enabled;
        chain.Equalizer.Update(_equalizerConfig);
        _replayGainBridge.ApplyLiveConfigLocked(chain);
    }

    private ReplayGainTrackData ResolveReplayGainData(string filePath) =>
        _replayGainBridge.ResolveTrackData(filePath);

    private ReplayGainConfigSnapshot EnsureLatestReplayGainConfigSnapshot() =>
        _replayGainBridge.EnsureLatestConfigSnapshot();

    private void ReportChainActiveReplayGainState(PlaybackChain chain) =>
        _replayGainBridge.ReportActiveState(chain);

    private PlaybackChain? UpdateDesiredNextReplayGainContext(string filePath, bool preferAlbumGain)
    {
        lock (_chainGate)
        {
            if (_desiredNextTrack is { } desired
                && GaplessSampleProvider.PathsEqual(desired.FilePath, filePath))
            {
                _desiredNextPreferAlbumGain = preferAlbumGain;
            }

            return _current;
        }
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
        catch (Exception ex) when (PlaybackChainFactory.IsOutputSetupException(ex))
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
        catch (Exception ex) when (PlaybackChainFactory.IsOutputSetupException(ex) || ex is ObjectDisposedException)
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
            _replayGainBridge.ClearActiveStateIfNoCurrentChain();
            TrackChanged?.Invoke(null);
            DurationChanged?.Invoke(TimeSpan.Zero);
            PositionChanged?.Invoke(TimeSpan.Zero);
            PlaybackError?.Invoke(errorMessage);
        }, null);
    }

    private static TimeSpan TryGetPosition(PlaybackChain chain) =>
        chain.Gapless.TryGetCurrentTime();
}
