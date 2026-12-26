using System.IO;
using DPlayer.Configuration;
using DPlayer.Extensions;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlayHistory;
using DPlayer.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class JsonPlayHistoryStoreTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), $"dplayer-play-history-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }

    [Fact]
    public void NormalizeKey_NormalizesPhysicalAndCueVirtualPaths_AndRejectsBlankInput()
    {
        using var store = new JsonPlayHistoryStore(new DPlayerDataPaths { Root = _dir });

        var unnormalizedPhysical = Path.Combine(_dir, "sub", "..", "Album", "01.flac");
        var expectedPhysical = Path.GetFullPath(unnormalizedPhysical).ToUpperInvariant();
        Assert.Equal(expectedPhysical, store.NormalizeKey(unnormalizedPhysical));

        var slashPhysical = @"c:/music/album/track.mp3";
        Assert.Equal(@"C:\MUSIC\ALBUM\TRACK.MP3", store.NormalizeKey(slashPhysical));

        var singleDigitCue = @"d:\music\Live.cue|3";
        Assert.Equal(@"D:\MUSIC\LIVE.CUE|03", store.NormalizeKey(singleDigitCue));

        var twoDigitCue = @"d:\music\Live.cue|12";
        Assert.Equal(@"D:\MUSIC\LIVE.CUE|12", store.NormalizeKey(twoDigitCue));

        Assert.Throws<ArgumentNullException>(() => store.NormalizeKey(null!));
        Assert.Throws<ArgumentException>(() => store.NormalizeKey(string.Empty));
        Assert.Throws<ArgumentException>(() => store.NormalizeKey("   "));
    }

    [Fact]
    public async Task SaveAndLoad_RoundTripsEntriesAndBackfillFlag_WithCompactAtomicJson()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new DPlayerDataPaths { Root = _dir };
        using var store = new JsonPlayHistoryStore(paths);

        var unnormalizedPhysical = Path.Combine(_dir, "sub", "..", "TrackA.flac");
        var expectedPhysicalKey = Path.GetFullPath(unnormalizedPhysical).ToUpperInvariant();
        var unnormalizedCue = Path.Combine(_dir, "Disc.cue") + "|7";
        var expectedCueKey = Path.GetFullPath(Path.Combine(_dir, "Disc.cue")).ToUpperInvariant() + "|07";

        var t1 = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 12, 25, 18, 30, 0, DateTimeKind.Utc);

        var physicalEntry = new PlayHistoryEntry(PlayCount: 4, LastPlayedUtc: t2, FirstSeenUtc: t1);
        var cueEntry = new PlayHistoryEntry(PlayCount: 1, LastPlayedUtc: t2, FirstSeenUtc: t1);

        var doc = new PlayHistoryDocument
        {
            SchemaVersion = 1,
            BackfillCompleted = true,
            Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [unnormalizedPhysical] = physicalEntry,
                [unnormalizedCue] = cueEntry,
            },
        };

        await store.SaveAsync(doc, ct);

        var historyPath = Path.Combine(paths.Directory, "play-history.json");
        Assert.True(File.Exists(historyPath));
        Assert.False(File.Exists(historyPath + ".tmp"));

        var rawJson = await File.ReadAllTextAsync(historyPath, ct);
        Assert.DoesNotContain("\n", rawJson);

        var loaded = await store.LoadAsync(ct);
        Assert.Equal(1, loaded.SchemaVersion);
        Assert.True(loaded.BackfillCompleted);
        Assert.Equal(2, loaded.Entries.Count);
        Assert.Contains(expectedPhysicalKey, loaded.Entries.Keys);
        Assert.Contains(expectedCueKey, loaded.Entries.Keys);
        Assert.Equal(physicalEntry, loaded.Entries[expectedPhysicalKey.ToLowerInvariant()]);
        Assert.Equal(cueEntry, loaded.Entries[expectedCueKey.ToLowerInvariant()]);

        // Re-save already-normalized document (exercises fast-path for physical + |NN CUE keys)
        await store.SaveAsync(loaded, ct);
        var reloaded = await store.LoadAsync(ct);
        Assert.True(reloaded.BackfillCompleted);
        Assert.Equal(2, reloaded.Entries.Count);
        Assert.Equal(physicalEntry, reloaded.Entries[expectedPhysicalKey]);
        Assert.Equal(cueEntry, reloaded.Entries[expectedCueKey]);
    }

    [Fact]
    public async Task LoadAsync_MissingCorruptOrUnsupportedSchema_ReturnsFreshDefaultAndLeavesFileUntouched()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new DPlayerDataPaths { Root = _dir };
        var historyPath = Path.Combine(paths.Directory, "play-history.json");
        using var store = new JsonPlayHistoryStore(paths);

        var missing = await store.LoadAsync(ct);
        Assert.Equal(1, missing.SchemaVersion);
        Assert.False(missing.BackfillCompleted);
        Assert.Empty(missing.Entries);
        Assert.False(File.Exists(historyPath));

        const string corruptJson = "{ malformed-json ";
        await File.WriteAllTextAsync(historyPath, corruptJson, ct);
        var corrupt = await store.LoadAsync(ct);
        Assert.Equal(1, corrupt.SchemaVersion);
        Assert.False(corrupt.BackfillCompleted);
        Assert.Empty(corrupt.Entries);
        Assert.Equal(corruptJson, await File.ReadAllTextAsync(historyPath, ct));

        const string wrongSchemaJson = """
            {
              "SchemaVersion": 2,
              "BackfillCompleted": true,
              "Entries": {
                "C:\\MUSIC\\A.FLAC": {
                  "PlayCount": 10,
                  "LastPlayedUtc": "2026-12-26T00:00:00Z",
                  "FirstSeenUtc": "2026-01-01T00:00:00Z"
                }
              }
            }
            """;
        await File.WriteAllTextAsync(historyPath, wrongSchemaJson, ct);
        var wrongSchema = await store.LoadAsync(ct);
        Assert.Equal(1, wrongSchema.SchemaVersion);
        Assert.False(wrongSchema.BackfillCompleted);
        Assert.Empty(wrongSchema.Entries);
        Assert.Equal(wrongSchemaJson, await File.ReadAllTextAsync(historyPath, ct));
    }

    [Fact]
    public async Task LoadAsync_NormalizesValidKeys_AndSkipsNullOrUnparseableKeysWithoutTouchingDisk()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new DPlayerDataPaths { Root = _dir };
        var historyPath = Path.Combine(paths.Directory, "play-history.json");
        using var store = new JsonPlayHistoryStore(paths);

        const string mixedJson = """
            {
              "SchemaVersion": 1,
              "BackfillCompleted": true,
              "Entries": {
                "c:/music/valid.flac": {
                  "PlayCount": 2,
                  "LastPlayedUtc": "2026-12-26T01:00:00Z",
                  "FirstSeenUtc": "2026-12-01T00:00:00Z"
                },
                "d:\\music\\album.cue|4": {
                  "PlayCount": 1,
                  "LastPlayedUtc": "2026-12-26T02:00:00Z",
                  "FirstSeenUtc": null
                },
                "   ": {
                  "PlayCount": 5,
                  "LastPlayedUtc": null,
                  "FirstSeenUtc": null
                },
                "C:\\Music\\album.cue|00": {
                  "PlayCount": 5,
                  "LastPlayedUtc": null,
                  "FirstSeenUtc": null
                },
                "C:\\Music\\bad|pipe.flac": {
                  "PlayCount": 5,
                  "LastPlayedUtc": null,
                  "FirstSeenUtc": null
                },
                "C:\\Music\\null-entry.flac": null
              }
            }
            """;

        await File.WriteAllTextAsync(historyPath, mixedJson, ct);

        var loaded = await store.LoadAsync(ct);
        Assert.True(loaded.BackfillCompleted);
        Assert.Equal(2, loaded.Entries.Count);
        Assert.Equal(2, loaded.Entries[@"C:\MUSIC\VALID.FLAC"].PlayCount);
        Assert.Equal(1, loaded.Entries[@"D:\MUSIC\ALBUM.CUE|04"].PlayCount);
        Assert.Equal(mixedJson, await File.ReadAllTextAsync(historyPath, ct));
    }

    [Fact]
    public void Dispose_IsIdempotent_AndAddDPlayerCore_RegistersPlayHistorySingletons()
    {
        var paths = new DPlayerDataPaths { Root = _dir };
        var directStore = new JsonPlayHistoryStore(paths);
        directStore.Dispose();
        directStore.Dispose();

        var services = new ServiceCollection();
        services.AddDPlayerCore(new ConfigurationBuilder().Build(), paths);
        using var provider = services.BuildServiceProvider();

        var store1 = provider.GetRequiredService<IPlayHistoryStore>();
        var store2 = provider.GetRequiredService<IPlayHistoryStore>();
        Assert.IsType<JsonPlayHistoryStore>(store1);
        Assert.Same(store1, store2);

        var service1 = provider.GetRequiredService<IPlayHistoryService>();
        var service2 = provider.GetRequiredService<IPlayHistoryService>();
        Assert.IsType<PlayHistoryService>(service1);
        Assert.Same(service1, service2);
    }

    [Fact]
    public async Task PlayHistoryService_DebouncesRapidUpdates_IsolatesSnapshots_AndFlushesAndCleansUp()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new DPlayerDataPaths { Root = _dir };
        using var innerStore = new JsonPlayHistoryStore(paths);
        using var spyStore = new SpyPlayHistoryStore(innerStore);
        var fakePlayer = new MinimalPlaybackServiceStub();
        var clock = new ManualTimeProvider();
        clock.Advance(TimeSpan.FromDays(20_800));

        using var service = new PlayHistoryService(
            spyStore,
            fakePlayer,
            clock: clock,
            saveDebounce: TimeSpan.FromSeconds(2));

        await service.EnsureInitializedAsync(ct);

        int changedCount = 0;
        service.HistoryChanged += () => changedCount++;

        var t1 = clock.GetUtcNow().UtcDateTime;
        service.RecordCompletedPlay(@"d:\music\song1.flac", t1);

        clock.Advance(TimeSpan.FromSeconds(1));
        var t2 = clock.GetUtcNow().UtcDateTime;
        service.RecordCompletedPlay(@"D:\MUSIC\SONG1.FLAC", t2);

        clock.Advance(TimeSpan.FromMilliseconds(500));
        var t3 = clock.GetUtcNow().UtcDateTime;
        service.RecordCompletedPlay(@"d:\music\disc.cue|2", t3);

        Assert.Equal(3, changedCount);
        Assert.Equal(0, spyStore.SaveCallCount);

        // Snapshot reflects all 3 updates immediately and is isolated from external mutation
        var snap = service.GetSnapshot();
        Assert.Equal(2, snap.Entries[@"D:\MUSIC\SONG1.FLAC"].PlayCount);
        Assert.Equal(t2, snap.Entries[@"D:\MUSIC\SONG1.FLAC"].LastPlayedUtc);
        Assert.Equal(1, snap.Entries[@"D:\MUSIC\DISC.CUE|02"].PlayCount);
        snap.Entries.Clear();
        Assert.Equal(2, service.GetSnapshot().Entries.Count);

        // 1.5s after last mutation: still not saved
        clock.Advance(TimeSpan.FromMilliseconds(1500));
        Assert.Equal(0, spyStore.SaveCallCount);

        // Reach 2.0s after last mutation: coalesced into 1 save
        clock.Advance(TimeSpan.FromMilliseconds(500));
        await service.PendingSaveTask;
        Assert.Equal(1, spyStore.SaveCallCount);

        // Another play followed by explicit FlushAsync saves immediately and cancels debounce timer
        clock.Advance(TimeSpan.FromSeconds(1));
        var t4 = clock.GetUtcNow().UtcDateTime;
        service.RecordCompletedPlay(@"d:\music\song1.flac", t4);
        Assert.Equal(1, spyStore.SaveCallCount);

        await service.FlushAsync(ct);
        Assert.Equal(2, spyStore.SaveCallCount);

        // Advancing past original 2s debounce window must NOT double-save
        clock.Advance(TimeSpan.FromSeconds(5));
        await service.PendingSaveTask;
        Assert.Equal(2, spyStore.SaveCallCount);

        // CleanupAsync flushes dirty play and unsubscribes PlayCompletionTracker
        var track = new Track(
            @"d:\music\song2.flac", "Song 2", null, null, null, null, 44100, null,
            TimeSpan.FromSeconds(10), 1);
        fakePlayer.SimulateFullPlay(track, TimeSpan.FromSeconds(10));
        Assert.Equal(1, service.GetSnapshot().Entries[@"D:\MUSIC\SONG2.FLAC"].PlayCount);

        await service.CleanupAsync();
        Assert.Equal(3, spyStore.SaveCallCount);

        // Subsequent playback completions after CleanupAsync do not mutate state
        fakePlayer.SimulateFullPlay(track, TimeSpan.FromSeconds(10));
        Assert.Equal(1, service.GetSnapshot().Entries[@"D:\MUSIC\SONG2.FLAC"].PlayCount);

        var persisted = await innerStore.LoadAsync(ct);
        Assert.Equal(3, persisted.Entries[@"D:\MUSIC\SONG1.FLAC"].PlayCount);
        Assert.Equal(1, persisted.Entries[@"D:\MUSIC\DISC.CUE|02"].PlayCount);
        Assert.Equal(1, persisted.Entries[@"D:\MUSIC\SONG2.FLAC"].PlayCount);
    }

    [Fact]
    public async Task PlayHistoryService_PlayCompletedBeforeEnsureInitialized_MergesWithoutLosingDiskHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new DPlayerDataPaths { Root = _dir };
        using var store = new JsonPlayHistoryStore(paths);

        var existingFirstSeen = new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var existingLastPlayed = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        await store.SaveAsync(new PlayHistoryDocument
        {
            SchemaVersion = 1,
            BackfillCompleted = true,
            Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [@"D:\MUSIC\A.FLAC"] = new(4, existingLastPlayed, existingFirstSeen),
                [@"D:\MUSIC\B.FLAC"] = new(2, existingLastPlayed, existingFirstSeen),
            },
        }, ct);

        var fakePlayer = new MinimalPlaybackServiceStub();
        var clock = new ManualTimeProvider();
        clock.Advance(TimeSpan.FromDays(20_813));
        var newPlayTime = clock.GetUtcNow().UtcDateTime;

        using var service = new PlayHistoryService(
            store,
            fakePlayer,
            clock: clock,
            saveDebounce: TimeSpan.FromSeconds(10));

        // Record play BEFORE EnsureInitializedAsync is called!
        var trackA = new Track(
            @"d:\music\a.flac", "A", null, null, null, null, 44100, null,
            TimeSpan.FromSeconds(10), 1);
        fakePlayer.SimulateFullPlay(trackA, TimeSpan.FromSeconds(10));

        await service.EnsureInitializedAsync(ct);
        await service.FlushAsync(ct);

        var snap = service.GetSnapshot();
        Assert.True(snap.BackfillCompleted);
        Assert.Equal(5, snap.Entries[@"D:\MUSIC\A.FLAC"].PlayCount);
        Assert.Equal(newPlayTime, snap.Entries[@"D:\MUSIC\A.FLAC"].LastPlayedUtc);
        Assert.Equal(existingFirstSeen, snap.Entries[@"D:\MUSIC\A.FLAC"].FirstSeenUtc);
        Assert.Equal(2, snap.Entries[@"D:\MUSIC\B.FLAC"].PlayCount);

        var onDisk = await store.LoadAsync(ct);
        Assert.Equal(5, onDisk.Entries[@"D:\MUSIC\A.FLAC"].PlayCount);
        Assert.Equal(existingFirstSeen, onDisk.Entries[@"D:\MUSIC\A.FLAC"].FirstSeenUtc);
        Assert.Equal(2, onDisk.Entries[@"D:\MUSIC\B.FLAC"].PlayCount);
    }

    private sealed class SpyPlayHistoryStore(IPlayHistoryStore inner) : IPlayHistoryStore
    {
        private int _saveCallCount;
        public int SaveCallCount => Volatile.Read(ref _saveCallCount);

        public string NormalizeKey(string filePath) => inner.NormalizeKey(filePath);

        public Task<PlayHistoryDocument> LoadAsync(CancellationToken ct = default) => inner.LoadAsync(ct);

        public Task SaveAsync(PlayHistoryDocument document, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _saveCallCount);
            return inner.SaveAsync(document, ct);
        }

        public void Dispose() { }
    }

    private sealed class MinimalPlaybackServiceStub : IPlaybackService
    {
        public PlayState State => PlayState.Stopped;
        public Track? CurrentTrack { get; private set; }
        public TimeSpan Position { get; private set; }
        public TimeSpan Duration { get; private set; }
        public float Volume { get; set; } = 1f;
        public bool IsOutputUnavailable => false;
        public SpectrumConfig SpectrumConfig { get; set; } = new();
        public EqualizerConfig EqualizerConfig { get; set; } = new();

        event Action<PlayState>? IPlaybackService.StateChanged { add { } remove { } }
        public event Action<TimeSpan>? PositionChanged;
        public event Action<TimeSpan>? DurationChanged;
        public event Action<Track?>? TrackChanged;
        event Action<string>? IPlaybackService.PlaybackError { add { } remove { } }
        event Action<string>? IPlaybackService.OutputDeviceError { add { } remove { } }
        public event Action? TrackEnded;
        public event Action<Track>? GaplessTransitioned;
        event Action<float[]>? IPlaybackService.SpectrumDataAvailable { add { } remove { } }

        public void SimulateFullPlay(Track track, TimeSpan duration)
        {
            CurrentTrack = track;
            Duration = duration;
            Position = TimeSpan.Zero;
            PositionChanged?.Invoke(TimeSpan.Zero);
            DurationChanged?.Invoke(duration);
            TrackChanged?.Invoke(track);

            for (double sec = 1.0; sec <= duration.TotalSeconds; sec += 1.0)
            {
                Position = TimeSpan.FromSeconds(sec);
                PositionChanged?.Invoke(Position);
            }

            TrackEnded?.Invoke();
        }

        public void SuppressUnusedWarning() => _ = GaplessTransitioned;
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
