using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlayHistory;
using DPlayer.Tests.TestSupport;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class PlayCompletionTrackerTests
{
    [Fact]
    public void Constructor_SubscribesToFivePlaybackEventsOnce_AndDisposeUnsubscribesIdempotently()
    {
        var player = new FakePlaybackService();
        var completions = new List<(string Path, DateTime Utc)>();

        var tracker = new PlayCompletionTracker(player, (path, utc) => completions.Add((path, utc)));

        Assert.Equal(1, player.PositionChangedSubscribers);
        Assert.Equal(1, player.DurationChangedSubscribers);
        Assert.Equal(1, player.TrackChangedSubscribers);
        Assert.Equal(1, player.TrackEndedSubscribers);
        Assert.Equal(1, player.GaplessTransitionedSubscribers);

        tracker.Dispose();
        tracker.Dispose();

        Assert.Equal(0, player.PositionChangedSubscribers);
        Assert.Equal(0, player.DurationChangedSubscribers);
        Assert.Equal(0, player.TrackChangedSubscribers);
        Assert.Equal(0, player.TrackEndedSubscribers);
        Assert.Equal(0, player.GaplessTransitionedSubscribers);

        var track = MakeTrack(@"D:\Music\AfterDispose.flac", TimeSpan.FromSeconds(10));
        player.EmitChainLoaded(track);
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(0.5));
        player.EmitTrackEnded();

        Assert.Empty(completions);
    }

    [Fact]
    public void TrackEnded_CountsOnceWhenListenedPlusTailReaches90Percent_AndIgnoresDuplicateTrackEnded()
    {
        var player = new FakePlaybackService();
        var clock = new ManualTimeProvider();
        clock.Advance(TimeSpan.FromDays(20_813));
        var expectedTime = clock.GetUtcNow().UtcDateTime;
        var completions = new List<(string Path, DateTime Utc)>();

        using var tracker = new PlayCompletionTracker(player, (path, utc) => completions.Add((path, utc)), clock);

        // Seek to 10.0s (not credited because delta 10s > 1.5s), then play continuously 10.0s -> 99.7s
        // Listened = 89.7s, MaxPosition = 99.7s, tail = 0.3s <= 0.5s -> effectiveListened = 90.0s (exact 90%)
        var track = MakeTrack(@"D:\Music\Boundary90.flac", TimeSpan.FromSeconds(100));
        player.EmitChainLoaded(track);
        player.EmitPosition(TimeSpan.FromSeconds(10.0));
        player.EmitContinuousPolls(TimeSpan.FromSeconds(10.0), TimeSpan.FromSeconds(99.7), TimeSpan.FromMilliseconds(300));

        player.EmitTrackEnded();
        player.EmitTrackEnded(); // duplicate TrackEnded on same session must not double-count

        var single = Assert.Single(completions);
        Assert.Equal(track.FilePath, single.Path);
        Assert.Equal(expectedTime, single.Utc);
    }

    [Fact]
    public void TrackEnded_DoesNotCountWhenBelow90Percent_OrWhenUserSeeksToEnd()
    {
        var player = new FakePlaybackService();
        var completions = new List<string>();
        using var tracker = new PlayCompletionTracker(player, (path, _) => completions.Add(path));

        // Case 1: Seek cheat — play 0..10s, jump to 95s, play 95..99.8s -> 15.0s effective < 90s
        var seekTrack = MakeTrack(@"D:\Music\SeekCheat.flac", TimeSpan.FromSeconds(100));
        player.EmitChainLoaded(seekTrack);
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(0.5));
        player.EmitPosition(TimeSpan.FromSeconds(95));
        player.EmitContinuousPolls(TimeSpan.FromSeconds(95), TimeSpan.FromSeconds(99.8), TimeSpan.FromMilliseconds(400));
        player.EmitTrackEnded();
        Assert.Empty(completions);

        // Case 2: Borderline miss even with tail compensation — seek to 10.5s, play 10.5..99.7s
        // Listened = 89.2s + 0.3s tail = 89.5s < 90.0s
        var missTrack = MakeTrack(@"D:\Music\BorderlineMiss.flac", TimeSpan.FromSeconds(100));
        player.EmitChainLoaded(missTrack);
        player.EmitPosition(TimeSpan.FromSeconds(10.5));
        player.EmitContinuousPolls(TimeSpan.FromSeconds(10.5), TimeSpan.FromSeconds(99.7), TimeSpan.FromMilliseconds(400));
        player.EmitTrackEnded();
        Assert.Empty(completions);

        // Case 3: Stopped at 89.4s without reaching tail (tail = 10.6s > 0.5s)
        var earlyStopTrack = MakeTrack(@"D:\Music\EarlyEnd.flac", TimeSpan.FromSeconds(100));
        player.EmitChainLoaded(earlyStopTrack);
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(89.4), TimeSpan.FromMilliseconds(600));
        player.EmitTrackEnded();
        Assert.Empty(completions);
    }

    [Fact]
    public void StartupMidpointResume_DoesNotCreditInitialJump_WhileFirst33msPollFromZeroIsCredited()
    {
        var player = new FakePlaybackService();
        var completions = new List<string>();
        using var tracker = new PlayCompletionTracker(player, (path, _) => completions.Add(path));

        // Startup resume at 50.0s on 100s track -> plays remaining 50s -> 50% < 90% -> NOT counted
        var resumedMidpoint = MakeTrack(@"D:\Music\ResumeMid.flac", TimeSpan.FromSeconds(100));
        player.EmitChainLoaded(resumedMidpoint);
        player.EmitPosition(TimeSpan.FromSeconds(50.0));
        player.EmitContinuousPolls(TimeSpan.FromSeconds(50.0), TimeSpan.FromSeconds(99.8), TimeSpan.FromMilliseconds(400));
        player.EmitTrackEnded();
        Assert.Empty(completions);

        // Normal start where first poll lands at 0.033s, plays up to 90.0s, then jumps to 99.95s (tail 0.05s)
        // If 0 -> 0.033s were NOT credited, listened would be 89.967 + 0.05 = 90.017s; test exact 89.95s stop + jump to 99.95s:
        // 0 -> 0.033s credited => Listened = 89.95s, then jump to 99.95s (delta 10s ignored, tail = 0.05s) => effective = 90.00s!
        var normalStart = MakeTrack(@"D:\Music\NormalStart.flac", TimeSpan.FromSeconds(100));
        player.EmitChainLoaded(normalStart);
        player.EmitPosition(TimeSpan.FromMilliseconds(33));
        player.EmitContinuousPolls(TimeSpan.FromMilliseconds(33), TimeSpan.FromSeconds(89.95), TimeSpan.FromMilliseconds(500));
        player.EmitPosition(TimeSpan.FromSeconds(99.95));
        player.EmitTrackEnded();
        Assert.Equal(new[] { normalStart.FilePath }, completions);
    }

    [Fact]
    public void BackwardSeekAndReplay_AccumulatesGenuineListeningAcrossRewoundSegment()
    {
        var player = new FakePlaybackService();
        var completions = new List<string>();
        using var tracker = new PlayCompletionTracker(player, (path, _) => completions.Add(path));

        var track = MakeTrack(@"D:\Music\RewindListener.flac", TimeSpan.FromSeconds(100));
        player.EmitChainLoaded(track);

        // Listen 0 -> 50s (50s), rewind to 10s (negative delta ignored), listen 10 -> 52s (+42s = 92s), jump to 99.9s, end
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(0.5));
        player.EmitPosition(TimeSpan.FromSeconds(10));
        player.EmitContinuousPolls(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(52), TimeSpan.FromSeconds(0.5));
        player.EmitPosition(TimeSpan.FromSeconds(99.9));
        player.EmitTrackEnded();

        Assert.Equal(new[] { track.FilePath }, completions);
    }

    [Fact]
    public void GaplessTransition_ExactPublisherOrder_CountsPreviousTrackEvenWhenNextTrackIsMuchLonger()
    {
        // Review Focus #1:
        // GaplessTransitionPublisher fires:
        //   PositionChanged(0) -> DurationChanged(next.Duration) -> TrackChanged(next) -> GaplessTransitioned(next)
        // If DurationChanged(300s) overwrote active Track A's 100s duration before TrackChanged(Track B),
        // Track A (99.8s / 300s = 33.3%) would wrongly fail the 90% check!
        var player = new FakePlaybackService();
        var clock = new ManualTimeProvider();
        clock.Advance(TimeSpan.FromDays(20_813));
        var completions = new List<(string Path, DateTime Utc)>();

        using var tracker = new PlayCompletionTracker(player, (path, utc) => completions.Add((path, utc)), clock);

        // Also test Track A constructed with Duration == Zero, receiving duration via DurationChanged(100s)
        var trackAWithZeroField = MakeTrack(@"D:\Music\GaplessA.flac", TimeSpan.Zero);
        var trackB = MakeTrack(@"D:\Music\GaplessB_Long.flac", TimeSpan.FromSeconds(300));

        player.Duration = TimeSpan.FromSeconds(100);
        player.EmitPosition(TimeSpan.Zero);
        player.EmitDuration(TimeSpan.FromSeconds(100));
        player.EmitTrackChanged(trackAWithZeroField);

        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(99.8), TimeSpan.FromSeconds(0.5));

        var tA = clock.GetUtcNow().UtcDateTime;
        player.EmitGaplessTransitionExactOrder(trackB, TimeSpan.FromSeconds(300));

        var first = Assert.Single(completions);
        Assert.Equal(trackAWithZeroField.FilePath, first.Path);
        Assert.Equal(tA, first.Utc);

        // Now play Track B (300s) to completion and finish via TrackEnded
        clock.Advance(TimeSpan.FromMinutes(5));
        var tB = clock.GetUtcNow().UtcDateTime;
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(299.7), TimeSpan.FromSeconds(0.5));
        player.EmitTrackEnded();

        Assert.Equal(2, completions.Count);
        Assert.Equal((trackB.FilePath, tB), completions[1]);
    }

    [Fact]
    public void GaplessTransition_WhenPreviousTrackWasSeeked_DoesNotCountEvenWhenNextTrackIsMuchShorter()
    {
        // Symmetric Review Focus #1 check: Track A is 200s (listened only 55s via seek),
        // next Track B is 60s. DurationChanged(60s) must NOT shrink Track A's duration to 60s (55/60 = 91.6%)!
        var player = new FakePlaybackService();
        var completions = new List<string>();
        using var tracker = new PlayCompletionTracker(player, (path, _) => completions.Add(path));

        var trackA = MakeTrack(@"D:\Music\LongA.flac", TimeSpan.FromSeconds(200));
        var trackB = MakeTrack(@"D:\Music\ShortB.flac", TimeSpan.FromSeconds(60));

        player.EmitChainLoaded(trackA);
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(0.5));
        player.EmitPosition(TimeSpan.FromSeconds(195));
        player.EmitContinuousPolls(TimeSpan.FromSeconds(195), TimeSpan.FromSeconds(199.9), TimeSpan.FromSeconds(0.5));

        player.EmitGaplessTransitionExactOrder(trackB, TimeSpan.FromSeconds(60));

        Assert.Empty(completions);
    }

    [Fact]
    public void ManualTrackSwitchWithoutEndOrGapless_DoesNotCount_AndDoesNotLeakToSubsequentGapless()
    {
        var player = new FakePlaybackService();
        var completions = new List<string>();
        using var tracker = new PlayCompletionTracker(player, (path, _) => completions.Add(path));

        var trackA = MakeTrack(@"D:\Music\ManualSkipA.flac", TimeSpan.FromSeconds(100));
        var trackB = MakeTrack(@"D:\Music\ShortListenB.flac", TimeSpan.FromSeconds(100));
        var trackC = MakeTrack(@"D:\Music\NextC.flac", TimeSpan.FromSeconds(100));

        // Listen to 96% of Track A, then user manually loads Track B (no TrackEnded, no GaplessTransitioned)
        player.EmitChainLoaded(trackA);
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(96), TimeSpan.FromSeconds(0.5));

        player.EmitChainLoaded(trackB);
        Assert.Empty(completions);

        // Listen to only 10% of Track B, seek to 99.8s, and gaplessly transition to Track C
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(0.5));
        player.EmitPosition(TimeSpan.FromSeconds(99.8));
        player.EmitGaplessTransitionExactOrder(trackC, TimeSpan.FromSeconds(100));

        Assert.Empty(completions);
    }

    [Fact]
    public void RepeatOne_CountsEveryCompletedLoopAcrossGaplessAndReloadedSessions()
    {
        var player = new FakePlaybackService();
        var completions = new List<string>();
        using var tracker = new PlayCompletionTracker(player, (path, _) => completions.Add(path));

        var loopTrack = MakeTrack(@"D:\Music\RepeatOne.cue|03", TimeSpan.FromSeconds(60));

        // Loop 1 -> Loop 2 via gapless transition
        player.EmitChainLoaded(loopTrack);
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(59.8), TimeSpan.FromSeconds(0.5));
        player.EmitGaplessTransitionExactOrder(loopTrack, TimeSpan.FromSeconds(60));
        Assert.Single(completions);

        // Loop 2 -> Loop 3 via gapless transition
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(59.9), TimeSpan.FromSeconds(0.5));
        player.EmitGaplessTransitionExactOrder(loopTrack, TimeSpan.FromSeconds(60));
        Assert.Equal(2, completions.Count);

        // Loop 3 ends via TrackEnded, then non-gapless Repeat-One reloads same track for Loop 4
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(59.8), TimeSpan.FromSeconds(0.5));
        player.EmitTrackEnded();
        Assert.Equal(3, completions.Count);

        player.EmitChainLoaded(loopTrack);
        player.EmitContinuousPolls(TimeSpan.Zero, TimeSpan.FromSeconds(59.8), TimeSpan.FromSeconds(0.5));
        player.EmitTrackEnded();
        Assert.Equal(4, completions.Count);
        Assert.All(completions, p => Assert.Equal(@"D:\Music\RepeatOne.cue|03", p));
    }

    [Fact]
    public void UnloadAndZeroDurationTracks_NeverThrowOrCount()
    {
        var player = new FakePlaybackService();
        var completions = new List<string>();
        using var tracker = new PlayCompletionTracker(player, (path, _) => completions.Add(path));

        var zeroDurTrack = MakeTrack(@"D:\Music\Zero.flac", TimeSpan.Zero);
        player.Duration = TimeSpan.Zero;
        player.EmitTrackChanged(zeroDurTrack);
        player.EmitPosition(TimeSpan.FromSeconds(1));
        player.EmitTrackEnded();

        player.EmitTrackChanged(null);
        player.EmitPosition(TimeSpan.FromSeconds(1));
        player.EmitTrackEnded();

        Assert.Empty(completions);
    }

    private static Track MakeTrack(string filePath, TimeSpan duration) =>
        new(
            FilePath: filePath,
            Title: filePath,
            Artist: "Artist",
            Album: "Album",
            Genre: null,
            Year: 2026,
            SampleRate: 44100,
            AlbumArt: null,
            Duration: duration,
            TrackNumber: 1,
            DiscNumber: 1);

    private sealed class FakePlaybackService : IPlaybackService
    {
        private Action<TimeSpan>? _positionChanged;
        private Action<TimeSpan>? _durationChanged;
        private Action<Track?>? _trackChanged;
        private Action? _trackEnded;
        private Action<Track>? _gaplessTransitioned;

        public int PositionChangedSubscribers => _positionChanged?.GetInvocationList().Length ?? 0;
        public int DurationChangedSubscribers => _durationChanged?.GetInvocationList().Length ?? 0;
        public int TrackChangedSubscribers => _trackChanged?.GetInvocationList().Length ?? 0;
        public int TrackEndedSubscribers => _trackEnded?.GetInvocationList().Length ?? 0;
        public int GaplessTransitionedSubscribers => _gaplessTransitioned?.GetInvocationList().Length ?? 0;

        public PlayState State => PlayState.Playing;
        public Track? CurrentTrack { get; set; }
        public TimeSpan Position { get; set; }
        public TimeSpan Duration { get; set; }
        public float Volume { get; set; } = 1f;
        public bool IsOutputUnavailable => false;
        public SpectrumConfig SpectrumConfig { get; set; } = new();
        public EqualizerConfig EqualizerConfig { get; set; } = new();

        event Action<PlayState>? IPlaybackService.StateChanged { add { } remove { } }
        public event Action<TimeSpan> PositionChanged
        {
            add => _positionChanged += value;
            remove => _positionChanged -= value;
        }
        public event Action<TimeSpan> DurationChanged
        {
            add => _durationChanged += value;
            remove => _durationChanged -= value;
        }
        public event Action<Track?> TrackChanged
        {
            add => _trackChanged += value;
            remove => _trackChanged -= value;
        }
        event Action<string>? IPlaybackService.PlaybackError { add { } remove { } }
        event Action<string>? IPlaybackService.OutputDeviceError { add { } remove { } }
        public event Action? TrackEnded
        {
            add => _trackEnded += value;
            remove => _trackEnded -= value;
        }
        public event Action<Track>? GaplessTransitioned
        {
            add => _gaplessTransitioned += value;
            remove => _gaplessTransitioned -= value;
        }
        event Action<float[]>? IPlaybackService.SpectrumDataAvailable { add { } remove { } }

        public void EmitChainLoaded(Track track)
        {
            CurrentTrack = track;
            Duration = track.Duration;
            Position = TimeSpan.Zero;
            _positionChanged?.Invoke(TimeSpan.Zero);
            _durationChanged?.Invoke(track.Duration);
            _trackChanged?.Invoke(track);
        }

        public void EmitGaplessTransitionExactOrder(Track nextTrack, TimeSpan nextDuration)
        {
            CurrentTrack = nextTrack;
            Duration = nextDuration;
            Position = TimeSpan.Zero;
            _positionChanged?.Invoke(TimeSpan.Zero);
            _durationChanged?.Invoke(nextDuration);
            _trackChanged?.Invoke(nextTrack);
            _gaplessTransitioned?.Invoke(nextTrack);
        }

        public void EmitContinuousPolls(TimeSpan startExclusive, TimeSpan endInclusive, TimeSpan step)
        {
            var current = startExclusive + step;
            while (current < endInclusive)
            {
                EmitPosition(current);
                current += step;
            }
            EmitPosition(endInclusive);
        }

        public void EmitPosition(TimeSpan pos)
        {
            Position = pos;
            _positionChanged?.Invoke(pos);
        }

        public void EmitDuration(TimeSpan dur)
        {
            Duration = dur;
            _durationChanged?.Invoke(dur);
        }

        public void EmitTrackChanged(Track? track)
        {
            CurrentTrack = track;
            _trackChanged?.Invoke(track);
        }

        public void EmitTrackEnded() => _trackEnded?.Invoke();

        public Task LoadAsync(Track track, bool attachOutput = true) => Task.CompletedTask;
        public Task SwitchOutputAsync(bool attachOutput = true) => Task.CompletedTask;
        public void Play() { }
        public void Pause() { }
        public void Stop() { }
        public void Unload() { }
        public void Seek(TimeSpan position) { }
        public Task SetNextTrackAsync(Track? track) => Task.CompletedTask;
        public void Dispose() { }
    }
}
