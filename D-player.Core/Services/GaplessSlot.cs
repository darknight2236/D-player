using DPlayer.Models;
using DPlayer.Services.Audio;
using DPlayer.Services.ReplayGain;
using NAudio.Wave;

namespace DPlayer.Services;

internal sealed record VersionedReplayGainConfig(long Version, ReplayGainConfig Config);

internal sealed record SlotReplayGainState(
    ReplayGainTrackData Data,
    bool PreferAlbumGain,
    ReplayGainResolution Resolution,
    float TargetLinearGain,
    long ConfigVersion);

internal sealed record ContiguousSliceHandoff(
    SharedAudioSourceHandle ExpectedHandle,
    long NextStartFrame,
    long? NextEndFrame);

internal sealed class GaplessReplayGainTracker
{
    private static readonly ReplayGainConfig DisabledConfig =
        ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);

    private readonly int _sampleRate;
    private readonly int _channels;
    private VersionedReplayGainConfig _latestConfig;
    private float _currentLinearGain;
    private float _rampTargetGain;
    private int _rampFramesRemaining;

    public GaplessReplayGainTracker(
        int sampleRate,
        int channels,
        ReplayGainConfig? initialConfig,
        long initialConfigVersion,
        float initialLinearGain)
    {
        _sampleRate = sampleRate;
        _channels = channels;
        _latestConfig = new VersionedReplayGainConfig(initialConfigVersion, initialConfig ?? DisabledConfig);
        _currentLinearGain = initialLinearGain;
        _rampTargetGain = initialLinearGain;
    }

    public static ReplayGainConfig DefaultDisabledConfig => DisabledConfig;

    public VersionedReplayGainConfig? Advance(ReplayGainConfig config, long configVersion)
    {
        while (true)
        {
            var current = Volatile.Read(ref _latestConfig);
            if (configVersion > 0 && configVersion < current.Version) return null;
            if (configVersion > 0 && configVersion == current.Version) return current;
            var next = new VersionedReplayGainConfig(configVersion > 0 ? configVersion : current.Version + 1, config);
            if (ReferenceEquals(Interlocked.CompareExchange(ref _latestConfig, next, current), current)) return next;
        }
    }

    public VersionedReplayGainConfig ResolveForSlot(ReplayGainConfig? config, long configVersion)
    {
        var latest = Volatile.Read(ref _latestConfig);
        if (configVersion > 0)
            return Advance(config ?? DisabledConfig, configVersion) ?? Volatile.Read(ref _latestConfig);
        return latest.Version > 0 || config is null ? latest : new VersionedReplayGainConfig(0, config);
    }

    public VersionedReplayGainConfig ResolveForMetadata(ReplayGainConfig config)
    {
        var latest = Volatile.Read(ref _latestConfig);
        return latest.Version > 0 ? latest : new VersionedReplayGainConfig(0, config);
    }

    public SlotReplayGainState Reconcile(GaplessSlot slot)
    {
        var state = slot.GainState;
        var latest = Volatile.Read(ref _latestConfig);
        return state.ConfigVersion >= latest.Version ? state : ApplyConfig(slot, latest);
    }

    public static SlotReplayGainState ApplyConfig(GaplessSlot slot, VersionedReplayGainConfig latest) =>
        slot.UpdateGainState(s => s.ConfigVersion >= latest.Version
            ? s : GaplessSlot.CreateGainState(latest.Config, s.Data, s.PreferAlbumGain, latest.Version));

    public void ResetForTransition(float nextGain)
    {
        _currentLinearGain = nextGain;
        _rampTargetGain = nextGain;
        _rampFramesRemaining = 0;
    }

    public void ApplyToSlice(Span<float> slice, float target)
    {
        if (target != _rampTargetGain)
        {
            _rampTargetGain = target;
            _rampFramesRemaining = _currentLinearGain == target ? 0 : Math.Max(1, _sampleRate / 100);
        }

        if (_currentLinearGain == 1.0f && target == 1.0f)
            return;

        if (_rampFramesRemaining <= 0 || _currentLinearGain == target)
        {
            _currentLinearGain = target;
            _rampFramesRemaining = 0;
            ReplayGainCalculator.ApplyConstant(slice, target);
            return;
        }

        var readFrames = slice.Length / _channels;
        _currentLinearGain = ReplayGainCalculator.ApplyRamp(slice, _channels, _currentLinearGain, target, _rampFramesRemaining);
        if (readFrames >= _rampFramesRemaining)
        {
            _rampFramesRemaining = 0;
            _currentLinearGain = target;
        }
        else
        {
            _rampFramesRemaining -= readFrames;
        }
    }
}

internal sealed class GaplessSlot : IDisposable
{
    private const int SealedState = -1;
    private const int CountMask = 0x3FFF_FFFF;
    private const int AbortedBit = 0x4000_0000;

    private readonly Track _sourceTrack;
    private int _pinCount = 1;
    private int _seekOrHandoffState;
    private SlotReplayGainState _gainState;

    public GaplessSlot(
        Track track,
        IAudioSource source,
        ISampleProvider sampleProvider,
        long version,
        long transitionSeq,
        SlotReplayGainState gainState)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sampleProvider);

        _sourceTrack = track;
        ActualTrack = track with
        {
            Duration = source.TotalTime,
            SampleRate = source.WaveFormat.SampleRate
        };
        Source = source;
        SampleProvider = sampleProvider;
        Version = version;
        TransitionSeq = transitionSeq;
        _gainState = gainState;
    }

    private GaplessSlot(
        Track candidateTrack,
        ContiguousSliceHandoff handoff,
        long version,
        SlotReplayGainState gainState)
    {
        _sourceTrack = candidateTrack;
        ActualTrack = candidateTrack;
        ContiguousHandoff = handoff;
        Version = version;
        _gainState = gainState;
    }

    public Track ActualTrack { get; }
    public IAudioSource? Source { get; }
    public ISampleProvider? SampleProvider { get; }
    public ContiguousSliceHandoff? ContiguousHandoff { get; }
    public bool IsContiguousHandoff => ContiguousHandoff is not null;
    public bool IsSealedForContiguousHandoff => Volatile.Read(ref _seekOrHandoffState) == SealedState;
    public long Version { get; }
    public long TransitionSeq { get; private set; }
    public SlotReplayGainState GainState => Volatile.Read(ref _gainState);

    public static GaplessSlot CreateContiguousHandoff(
        Track candidateTrack,
        SharedAudioSourceHandle expectedHandle,
        long nextStartFrame,
        long? nextEndFrame,
        long version,
        SlotReplayGainState gainState)
    {
        ArgumentNullException.ThrowIfNull(candidateTrack);
        ArgumentNullException.ThrowIfNull(expectedHandle);

        return new GaplessSlot(
            candidateTrack,
            new ContiguousSliceHandoff(expectedHandle, nextStartFrame, nextEndFrame),
            version,
            gainState);
    }

    public static SlotReplayGainState CreateGainState(
        ReplayGainConfig? config,
        ReplayGainTrackData? data,
        bool preferAlbumGain,
        long configVersion)
    {
        var safeData = data ?? ReplayGainTrackData.Empty;
        var resolution = config is null
            ? ReplayGainResolution.Disabled
            : ReplayGainCalculator.Compute(config, safeData, preferAlbumGain);
        return new SlotReplayGainState(safeData, preferAlbumGain, resolution, resolution.LinearGain, configVersion);
    }

    public bool TryBeginSeek()
    {
        while (true)
        {
            int current = Volatile.Read(ref _seekOrHandoffState);
            if (current < 0)
                return false;

            if (Interlocked.CompareExchange(ref _seekOrHandoffState, current + 1, current) == current)
                return true;
        }
    }

    public bool EndSeek()
    {
        while (true)
        {
            int current = Volatile.Read(ref _seekOrHandoffState);
            int nextCount = Math.Max(0, (current & CountMask) - 1);
            bool aborted = (current & AbortedBit) != 0;
            if (Interlocked.CompareExchange(ref _seekOrHandoffState, nextCount, current) == current)
                return aborted;
        }
    }

    public bool TrySealForContiguousHandoff()
    {
        while (true)
        {
            int current = Volatile.Read(ref _seekOrHandoffState);
            if (current == 0)
            {
                if (Interlocked.CompareExchange(ref _seekOrHandoffState, SealedState, 0) == 0)
                    return true;
                continue;
            }

            if (current < 0 || (current & AbortedBit) != 0)
                return false;

            if (Interlocked.CompareExchange(ref _seekOrHandoffState, current | AbortedBit, current) == current)
                return false;
        }
    }

    public void UnsealContiguousHandoff() =>
        Interlocked.CompareExchange(ref _seekOrHandoffState, 0, SealedState);

    public GaplessSlot? TryPromoteContiguous(GaplessSlot active, bool isActiveCurrent)
    {
        var h = ContiguousHandoff;
        if (h is null
            || !isActiveCurrent
            || active.Source is not SlicedAudioSource activeSlice
            || !ReferenceEquals(activeSlice.SharedHandle, h.ExpectedHandle)
            || !active.TrySealForContiguousHandoff())
        {
            ReleasePin();
            return null;
        }

        if (!activeSlice.IsAtSliceEnd
            || !activeSlice.SliceMetadata.EndFrame.HasValue
            || h.NextStartFrame != activeSlice.SliceMetadata.EndFrame.Value)
        {
            active.UnsealContiguousHandoff();
            ReleasePin();
            return null;
        }

        var continuation = activeSlice.TryCreateContiguousContinuation(h.NextStartFrame, h.NextEndFrame);
        if (continuation is null)
        {
            active.UnsealContiguousHandoff();
            ReleasePin();
            return null;
        }

        var promoted = new GaplessSlot(
            _sourceTrack,
            continuation,
            continuation.ToSampleProvider(),
            Version,
            transitionSeq: 0,
            GainState);
        ReleasePin();
        return promoted;
    }

    public void SetTransitionSeq(long seq) => TransitionSeq = seq;

    public SlotReplayGainState UpdateGainState(Func<SlotReplayGainState, SlotReplayGainState> updater)
    {
        while (true)
        {
            var current = Volatile.Read(ref _gainState);
            var next = updater(current);
            if (ReferenceEquals(current, next)
                || ReferenceEquals(Interlocked.CompareExchange(ref _gainState, next, current), current))
            {
                return next;
            }
        }
    }

    public bool TryAcquirePin()
    {
        while (true)
        {
            int current = Volatile.Read(ref _pinCount);
            if (current <= 0)
                return false;

            if (Interlocked.CompareExchange(ref _pinCount, current + 1, current) == current)
                return true;
        }
    }

    public void ReleasePin()
    {
        if (Interlocked.Decrement(ref _pinCount) == 0 && Source is not null)
        {
            try { Source.Dispose(); } catch { }
        }
    }

    void IDisposable.Dispose() => ReleasePin();
}
