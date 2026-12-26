using System.IO;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlayHistory;
using DPlayer.Tests.TestSupport;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class LibraryFirstSeenRecorderTests : IDisposable
{
    private static readonly DateTime NowUtc = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), $"dplayer-first-seen-{Guid.NewGuid():N}");

    public LibraryFirstSeenRecorderTests()
    {
        Directory.CreateDirectory(_dir);
    }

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
    public async Task EmptyLibrarySnapshot_EvenWithCompleteBackfillTrue_KeepsBackfillCompletedFalse()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1. Direct unit check on LibraryFirstSeenRecorder
        var initial = new PlayHistoryDocument { BackfillCompleted = false };
        var updated = LibraryFirstSeenRecorder.Record(
            initial,
            Array.Empty<Track>(),
            completeBackfillIfPending: true,
            NowUtc,
            out bool changed);

        Assert.False(changed);
        Assert.False(updated.BackfillCompleted);
        Assert.Empty(updated.Entries);

        // 2. End-to-end check on PlayHistoryService
        var paths = new DPlayerDataPaths { Root = Path.Combine(_dir, "appdata-empty") };
        using var store = new JsonPlayHistoryStore(paths);
        using var service = new PlayHistoryService(store, new InertPlaybackService());

        int historyChangedCount = 0;
        service.HistoryChanged += () => historyChangedCount++;

        bool serviceChanged = await service.RecordLibrarySnapshotAsync(
            Array.Empty<Track>(),
            completeBackfillIfPending: true,
            ct);

        Assert.False(serviceChanged);
        Assert.Equal(0, historyChangedCount);
        Assert.False(service.GetSnapshot().BackfillCompleted);
    }

    [Fact]
    public void BackfillPending_ResolvesCreationTime_FallsBackToLastWriteTime_ThenNowUtc_ForPhysicalAndCueTracks()
    {
        // Physical track 1: valid CreationTimeUtc & LastWriteTimeUtc -> uses CreationTimeUtc
        var created2021 = new DateTime(2021, 4, 10, 8, 30, 0, DateTimeKind.Utc);
        var modified2023 = new DateTime(2023, 1, 5, 10, 0, 0, DateTimeKind.Utc);
        var physicalValid = CreateFileWithTimestamps("track_valid.flac", created2021, modified2023);

        // Physical track 2: invalid CreationTimeUtc (UnixEpoch 1970) -> falls back to valid LastWriteTimeUtc
        var modified2022 = new DateTime(2022, 9, 15, 14, 20, 0, DateTimeKind.Utc);
        var physicalFallbackWrite = CreateFileWithTimestamps("track_fallback_write.flac", DateTime.UnixEpoch, modified2022);

        // Physical track 3: both CreationTimeUtc and LastWriteTimeUtc invalid (1970) -> falls back to NowUtc
        var physicalBothInvalid = CreateFileWithTimestamps("track_both_invalid.flac", DateTime.UnixEpoch, DateTime.UnixEpoch);

        // Physical track 4: missing on disk -> falls back to NowUtc
        var physicalMissing = Path.Combine(_dir, "does_not_exist.flac");

        // CUE virtual tracks 1 & 2: valid .cue file CreationTimeUtc -> uses .cue CreationTimeUtc
        var cueCreated2020 = new DateTime(2020, 11, 20, 6, 0, 0, DateTimeKind.Utc);
        var cueModified2024 = new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var cueFileValid = CreateFileWithTimestamps("AlbumValid.cue", cueCreated2020, cueModified2024);

        // CUE virtual track 3: invalid .cue CreationTimeUtc -> falls back to .cue LastWriteTimeUtc
        var cueWriteFallbackTime = new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        var cueFileFallback = CreateFileWithTimestamps("AlbumFallback.cue", DateTime.UnixEpoch, cueWriteFallbackTime);

        // CUE virtual track 4: missing .cue file -> falls back to NowUtc
        var cueFileMissing = Path.Combine(_dir, "MissingAlbum.cue");

        var tracks = new[]
        {
            MakeTrack(physicalValid),
            MakeTrack(physicalFallbackWrite),
            MakeTrack(physicalBothInvalid),
            MakeTrack(physicalMissing),
            MakeTrack(cueFileValid + "|1"),
            MakeTrack(cueFileValid + "|02"),
            MakeTrack(cueFileFallback + "|3"),
            MakeTrack(cueFileMissing + "|1"),
        };

        var result = LibraryFirstSeenRecorder.Record(
            new PlayHistoryDocument { BackfillCompleted = false },
            tracks,
            completeBackfillIfPending: true,
            NowUtc,
            out bool changed);

        Assert.True(changed);
        Assert.True(result.BackfillCompleted);
        Assert.Equal(8, result.Entries.Count);

        Assert.Equal(created2021, result.Entries[TrackLocator.NormalizeUpperKey(physicalValid)].FirstSeenUtc);
        Assert.Equal(modified2022, result.Entries[TrackLocator.NormalizeUpperKey(physicalFallbackWrite)].FirstSeenUtc);
        Assert.Equal(NowUtc, result.Entries[TrackLocator.NormalizeUpperKey(physicalBothInvalid)].FirstSeenUtc);
        Assert.Equal(NowUtc, result.Entries[TrackLocator.NormalizeUpperKey(physicalMissing)].FirstSeenUtc);

        Assert.Equal(cueCreated2020, result.Entries[TrackLocator.NormalizeUpperKey(cueFileValid + "|01")].FirstSeenUtc);
        Assert.Equal(cueCreated2020, result.Entries[TrackLocator.NormalizeUpperKey(cueFileValid + "|02")].FirstSeenUtc);
        Assert.Equal(cueWriteFallbackTime, result.Entries[TrackLocator.NormalizeUpperKey(cueFileFallback + "|03")].FirstSeenUtc);
        Assert.Equal(NowUtc, result.Entries[TrackLocator.NormalizeUpperKey(cueFileMissing + "|01")].FirstSeenUtc);
    }

    [Fact]
    public void ProgressiveScanBatches_BackfillWhilePending_FlipFlagOnlyOnComplete_AndUseNowUtcThereafter()
    {
        var t2019 = new DateTime(2019, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2020 = new DateTime(2020, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        var t2018CopiedLater = new DateTime(2018, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var file1 = CreateFileWithTimestamps("batch1.flac", t2019, t2019);
        var file2 = CreateFileWithTimestamps("batch2.flac", t2020, t2020);
        var file3AddedAfterBackfill = CreateFileWithTimestamps("later_added.flac", t2018CopiedLater, t2018CopiedLater);

        // Progressive batch 1 (completeBackfillIfPending: false): backfills file1, keeps BackfillCompleted == false
        var doc1 = LibraryFirstSeenRecorder.Record(
            new PlayHistoryDocument { BackfillCompleted = false },
            new[] { MakeTrack(file1) },
            completeBackfillIfPending: false,
            NowUtc,
            out bool changed1);

        Assert.True(changed1);
        Assert.False(doc1.BackfillCompleted);
        Assert.Equal(t2019, doc1.Entries[TrackLocator.NormalizeUpperKey(file1)].FirstSeenUtc);

        // Progressive batch 2 (completeBackfillIfPending: false): backfills file2, still keeps BackfillCompleted == false
        var doc2 = LibraryFirstSeenRecorder.Record(
            doc1,
            new[] { MakeTrack(file1), MakeTrack(file2) },
            completeBackfillIfPending: false,
            NowUtc,
            out bool changed2);

        Assert.True(changed2);
        Assert.False(doc2.BackfillCompleted);
        Assert.Equal(t2020, doc2.Entries[TrackLocator.NormalizeUpperKey(file2)].FirstSeenUtc);

        // Final startup snapshot (completeBackfillIfPending: true) with same 2 already-backfilled tracks:
        // flips BackfillCompleted false -> true and reports changed == true!
        var doc3 = LibraryFirstSeenRecorder.Record(
            doc2,
            new[] { MakeTrack(file1), MakeTrack(file2) },
            completeBackfillIfPending: true,
            NowUtc,
            out bool changed3);

        Assert.True(changed3);
        Assert.True(doc3.BackfillCompleted);

        // Idempotent re-scan with no new tracks -> changed == false
        var doc4 = LibraryFirstSeenRecorder.Record(
            doc3,
            new[] { MakeTrack(file1), MakeTrack(file2) },
            completeBackfillIfPending: true,
            NowUtc,
            out bool changed4);

        Assert.False(changed4);
        Assert.True(doc4.BackfillCompleted);

        // Newly added track AFTER BackfillCompleted == true gets NowUtc (NOT its 2018 file CreationTimeUtc!)
        var laterNowUtc = NowUtc.AddDays(3);
        var doc5 = LibraryFirstSeenRecorder.Record(
            doc4,
            new[] { MakeTrack(file1), MakeTrack(file2), MakeTrack(file3AddedAfterBackfill) },
            completeBackfillIfPending: true,
            laterNowUtc,
            out bool changed5);

        Assert.True(changed5);
        Assert.Equal(laterNowUtc, doc5.Entries[TrackLocator.NormalizeUpperKey(file3AddedAfterBackfill)].FirstSeenUtc);
        Assert.Equal(t2019, doc5.Entries[TrackLocator.NormalizeUpperKey(file1)].FirstSeenUtc);
        Assert.Equal(t2020, doc5.Entries[TrackLocator.NormalizeUpperKey(file2)].FirstSeenUtc);
    }

    [Fact]
    public void Record_PreservesPlayCountAndLastPlayed_PopulatesNullFirstSeen_AndRetainsRemovedLibraryEntries()
    {
        var t2021 = new DateTime(2021, 8, 8, 0, 0, 0, DateTimeKind.Utc);
        var existingFirstSeen = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var lastPlayed = new DateTime(2026, 12, 24, 20, 0, 0, DateTimeKind.Utc);

        var fileAlreadyComplete = CreateFileWithTimestamps("complete.flac", t2021, t2021);
        var filePlayedButMissingFirstSeen = CreateFileWithTimestamps("missing_fs.flac", t2021, t2021);
        var keyComplete = TrackLocator.NormalizeUpperKey(fileAlreadyComplete);
        var keyMissingFs = TrackLocator.NormalizeUpperKey(filePlayedButMissingFirstSeen);
        const string removedKey = @"D:\REMOVED_FOLDER\OLD_FAVORITE.FLAC";

        var current = new PlayHistoryDocument
        {
            SchemaVersion = 1,
            BackfillCompleted = false,
            Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [keyComplete] = new(PlayCount: 9, LastPlayedUtc: lastPlayed, FirstSeenUtc: existingFirstSeen),
                [keyMissingFs] = new(PlayCount: 4, LastPlayedUtc: lastPlayed, FirstSeenUtc: null),
                [removedKey] = new(PlayCount: 15, LastPlayedUtc: lastPlayed, FirstSeenUtc: existingFirstSeen),
            },
        };

        var updated = LibraryFirstSeenRecorder.Record(
            current,
            new[] { MakeTrack(fileAlreadyComplete), MakeTrack(filePlayedButMissingFirstSeen) },
            completeBackfillIfPending: true,
            NowUtc,
            out bool changed);

        Assert.True(changed);
        Assert.True(updated.BackfillCompleted);
        Assert.Equal(3, updated.Entries.Count);

        // Existing non-null FirstSeenUtc is NOT overwritten
        Assert.Equal(new PlayHistoryEntry(9, lastPlayed, existingFirstSeen), updated.Entries[keyComplete]);
        // Null FirstSeenUtc is backfilled while preserving PlayCount and LastPlayedUtc
        Assert.Equal(new PlayHistoryEntry(4, lastPlayed, t2021), updated.Entries[keyMissingFs]);
        // Removed track entry is preserved untouched
        Assert.Equal(new PlayHistoryEntry(15, lastPlayed, existingFirstSeen), updated.Entries[removedKey]);
    }

    [Fact]
    public async Task PlayHistoryService_RecordLibrarySnapshotAsync_PersistsBackfillAndSubsequentAdditionsAcrossReload()
    {
        var ct = TestContext.Current.CancellationToken;
        var t2022 = new DateTime(2022, 3, 15, 9, 0, 0, DateTimeKind.Utc);
        var t2017 = new DateTime(2017, 5, 20, 0, 0, 0, DateTimeKind.Utc);

        var oldLibraryFile = CreateFileWithTimestamps("old_lib.flac", t2022, t2022);
        var copiedAfterUpgradeFile = CreateFileWithTimestamps("copied_later.flac", t2017, t2017);

        var paths = new DPlayerDataPaths { Root = Path.Combine(_dir, "appdata-e2e") };
        var clock = new ManualTimeProvider();
        clock.Advance(TimeSpan.FromDays(20_813)); // ~2026-12-25

        using (var store1 = new JsonPlayHistoryStore(paths))
        using (var service1 = new PlayHistoryService(store1, new InertPlaybackService(), clock: clock))
        {
            bool changed = await service1.RecordLibrarySnapshotAsync(
                new[] { MakeTrack(oldLibraryFile) },
                completeBackfillIfPending: true,
                ct);
            Assert.True(changed);
            await service1.FlushAsync(ct);
        }

        clock.Advance(TimeSpan.FromDays(2));
        var addTimeUtc = clock.GetUtcNow().UtcDateTime;

        using (var store2 = new JsonPlayHistoryStore(paths))
        using (var service2 = new PlayHistoryService(store2, new InertPlaybackService(), clock: clock))
        {
            await service2.EnsureInitializedAsync(ct);
            var reloaded = service2.GetSnapshot();
            Assert.True(reloaded.BackfillCompleted);
            Assert.Equal(t2022, reloaded.Entries[TrackLocator.NormalizeUpperKey(oldLibraryFile)].FirstSeenUtc);

            bool changed = await service2.RecordLibrarySnapshotAsync(
                new[] { MakeTrack(oldLibraryFile), MakeTrack(copiedAfterUpgradeFile) },
                completeBackfillIfPending: true,
                ct);
            Assert.True(changed);

            var afterAdd = service2.GetSnapshot();
            Assert.Equal(t2022, afterAdd.Entries[TrackLocator.NormalizeUpperKey(oldLibraryFile)].FirstSeenUtc);
            Assert.Equal(addTimeUtc, afterAdd.Entries[TrackLocator.NormalizeUpperKey(copiedAfterUpgradeFile)].FirstSeenUtc);
        }
    }

    private string CreateFileWithTimestamps(string fileName, DateTime creationUtc, DateTime lastWriteUtc)
    {
        var path = Path.Combine(_dir, fileName);
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        File.SetCreationTimeUtc(path, creationUtc);
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    private static Track MakeTrack(string filePath) =>
        new(
            FilePath: filePath,
            Title: filePath,
            Artist: "Artist",
            Album: "Album",
            Genre: null,
            Year: 2026,
            SampleRate: 44100,
            AlbumArt: null,
            Duration: TimeSpan.FromMinutes(3),
            TrackNumber: 1,
            DiscNumber: 1);

    private sealed class InertPlaybackService : IPlaybackService
    {
        public PlayState State => PlayState.Stopped;
        public Track? CurrentTrack => null;
        public TimeSpan Position => TimeSpan.Zero;
        public TimeSpan Duration => TimeSpan.Zero;
        public float Volume { get; set; } = 1f;
        public bool IsOutputUnavailable => false;
        public SpectrumConfig SpectrumConfig { get; set; } = new();
        public EqualizerConfig EqualizerConfig { get; set; } = new();

        event Action<PlayState>? IPlaybackService.StateChanged { add { } remove { } }
        event Action<TimeSpan>? IPlaybackService.PositionChanged { add { } remove { } }
        event Action<TimeSpan>? IPlaybackService.DurationChanged { add { } remove { } }
        event Action<Track?>? IPlaybackService.TrackChanged { add { } remove { } }
        event Action<string>? IPlaybackService.PlaybackError { add { } remove { } }
        event Action<string>? IPlaybackService.OutputDeviceError { add { } remove { } }
        event Action? IPlaybackService.TrackEnded { add { } remove { } }
        event Action<Track>? IPlaybackService.GaplessTransitioned { add { } remove { } }
        event Action<float[]>? IPlaybackService.SpectrumDataAvailable { add { } remove { } }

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
