using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.Tests.TestSupport;
using DPlayer.ViewModels;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests;

/// <summary>
/// Phase 42 Task 5 tests: CUE expansion in PlaylistTransferCoordinator,
/// restart persistence across ViewModels/coordinators, FolderPlaylistSyncCoordinator diffing,
/// and .m3u8 round-trip serialization &amp; classification.
/// </summary>
public sealed class CuePlaylistAndPersistenceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly IPlaylistService _playlistService = Substitute.For<IPlaylistService>();
    private readonly ISettingsPersistence _settings = Substitute.For<ISettingsPersistence>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly ILibraryWatcher _watcher = Substitute.For<ILibraryWatcher>();

    public CuePlaylistAndPersistenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"DPlayerCueT5_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => MakeTrack(ci.ArgAt<string>(0), TrackLocator.GetDisplayFileName(ci.ArgAt<string>(0))));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0), TrackLocator.GetDisplayFileName(ci.ArgAt<string>(0)))));
        _settings.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        _rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(ci => Task.FromResult(new LibraryRootSnapshot(
                ci.ArgAt<string>(0), Array.Empty<LibraryCacheEntry>(),
                IsUnavailable: true, CacheWriteFailed: false,
                Array.Empty<string>(), Array.Empty<string>())));
        _watcher.ReplaceRootsAsync(Arg.Any<long>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    private static Track MakeTrack(string path, string title = "T", string? artist = null,
        TimeSpan? duration = null, byte[]? art = null, int? trackNumber = null) =>
        new(path, title, artist, null, null, null, null, art, duration ?? TimeSpan.Zero, trackNumber);

    private string CreateFile(string relativePath, string content = "")
    {
        var full = Path.Combine(_tempDir, relativePath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(full, content, new UTF8Encoding(false));
        return full;
    }

    private (string CuePath, string AudioPath, string[] VirtualTracks) CreateSingleFileCueAlbum(
        string folder = "Single", string cueName = "Album.cue", string audioName = "Album.wav")
    {
        var audio = CreateFile(Path.Combine(folder, audioName));
        var cue = CreateFile(Path.Combine(folder, cueName), $"""
            PERFORMER "Album Artist"
            TITLE "Test Album"
            FILE "{audioName}" WAVE
              TRACK 01 AUDIO
                TITLE "Track One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Track Two"
                INDEX 01 00:10:00
              TRACK 03 AUDIO
                TITLE "Track Three"
                INDEX 01 00:20:00
            """);
        var virtuals = new[]
        {
            TrackLocator.FormatCueTrack(cue, 1),
            TrackLocator.FormatCueTrack(cue, 2),
            TrackLocator.FormatCueTrack(cue, 3),
        };
        return (cue, audio, virtuals);
    }

    private (string CuePath, string[] AudioPaths) CreateMirrorCueAlbum(string folder = "Mirror")
    {
        var a1 = CreateFile(Path.Combine(folder, "01.flac"));
        var a2 = CreateFile(Path.Combine(folder, "02.flac"));
        var cue = CreateFile(Path.Combine(folder, "Mirror.cue"), """
            PERFORMER "Mirror Artist"
            TITLE "Mirror Album"
            FILE "01.flac" WAVE
              TRACK 01 AUDIO
                TITLE "First"
                INDEX 01 00:00:00
            FILE "02.flac" WAVE
              TRACK 02 AUDIO
                TITLE "Second"
                INDEX 01 00:00:00
            """);
        return (cue, new[] { a1, a2 });
    }

    private PlaylistViewModel CreatePlaylistVm(Playlist seed) =>
        new(seed, _player, _fileDialog, _metadataReader, _playlistFiles);

    // —— PlaylistTransferCoordinator ——

    [Fact]
    public async Task AddToQueueAsync_ExpandsSingleFileAndMirrorCueFiles()
    {
        var (singleCue, _, singleVirtuals) = CreateSingleFileCueAlbum();
        var (mirrorCue, mirrorAudios) = CreateMirrorCueAlbum();
        var plain = CreateFile("loose.mp3");
        _fileDialog.OpenFilesAsync(AudioConstants.FileDialogFilter, true)
            .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { plain, singleCue, mirrorCue }));

        var coordinator = new PlaylistTransferCoordinator(_fileDialog, _metadataReader, _playlistFiles);
        var queue = new List<Track>();

        await coordinator.AddToQueueAsync(queue);

        var expected = new[] { plain }
            .Concat(singleVirtuals)
            .Concat(mirrorAudios)
            .ToArray();
        Assert.Equal(expected, queue.Select(t => t.FilePath).ToArray());
    }

    [Fact]
    public async Task DropExternalFilesAsync_ExpandsMixedAudioAndCue_AndKeepsVirtualTrack()
    {
        var (singleCue, _, singleVirtuals) = CreateSingleFileCueAlbum();
        var (mirrorCue, mirrorAudios) = CreateMirrorCueAlbum();
        var plain = CreateFile("mixed.mp3");
        var alreadyVirtual = singleVirtuals[1];

        var coordinator = new PlaylistTransferCoordinator(_fileDialog, _metadataReader, _playlistFiles);
        var queue = new List<Track>();

        await coordinator.DropExternalFilesAsync(queue, new[] { plain, singleCue, mirrorCue, alreadyVirtual });

        var expected = new[] { plain }
            .Concat(singleVirtuals)
            .Concat(mirrorAudios)
            .Concat(new[] { alreadyVirtual })
            .ToArray();
        Assert.Equal(expected, queue.Select(t => t.FilePath).ToArray());
    }

    [Fact]
    public async Task ImportFolderToCurrentAsync_SingleFileCueAlbum_AddsOnlyVirtualTracksWithoutDuplicatingWav()
    {
        var (_, audio, singleVirtuals) = CreateSingleFileCueAlbum("ImportSingle");
        var folder = Path.GetDirectoryName(audio)!;
        _fileDialog.OpenFolderAsync().Returns(Task.FromResult<string?>(folder));

        var coordinator = new PlaylistTransferCoordinator(_fileDialog, _metadataReader, _playlistFiles);
        var queue = new List<Track>();

        await coordinator.ImportFolderToCurrentAsync(queue);

        var actual = queue.Select(t => t.FilePath).ToArray();
        Assert.Equal(singleVirtuals, actual);
        Assert.DoesNotContain(audio, actual, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ImportFolderToCurrentAsync_MirrorCueAlbum_AddsOnlyPhysicalAudioFiles()
    {
        var (mirrorCue, mirrorAudios) = CreateMirrorCueAlbum("ImportMirror");
        var folder = Path.GetDirectoryName(mirrorCue)!;
        _fileDialog.OpenFolderAsync().Returns(Task.FromResult<string?>(folder));

        var coordinator = new PlaylistTransferCoordinator(_fileDialog, _metadataReader, _playlistFiles);
        var queue = new List<Track>();

        await coordinator.ImportFolderToCurrentAsync(queue);

        Assert.Equal(mirrorAudios, queue.Select(t => t.FilePath).ToArray());
    }

    // —— Restart Persistence ——

    [Fact]
    public void PlaylistViewModel_RetainsValidCueTracks_DropsInvalid_AndMapsCurrentIndex()
    {
        var (cue, _, virtuals) = CreateSingleFileCueAlbum("Persist");
        var missingCueTrack = TrackLocator.FormatCueTrack(Path.Combine(_tempDir, "Missing.cue"), 1);
        var outOfRangeTrack = TrackLocator.FormatCueTrack(cue, 9);
        var seedItems = new[] { virtuals[0], missingCueTrack, virtuals[1], outOfRangeTrack, virtuals[2] };

        var vmRetained = CreatePlaylistVm(new Playlist("p1", "P1", seedItems, 2, false, RepeatMode.Off));
        Assert.Equal(virtuals, vmRetained.Queue.Select(t => t.FilePath).ToArray());
        Assert.Equal(1, vmRetained.CurrentIndex);

        var vmDroppedCurrent = CreatePlaylistVm(new Playlist("p2", "P2", seedItems, 1, false, RepeatMode.Off));
        Assert.Equal(1, vmDroppedCurrent.CurrentIndex);
        Assert.Equal(virtuals[1], vmDroppedCurrent.Queue[vmDroppedCurrent.CurrentIndex].FilePath);

        int directMapped = PlaylistQueueEditor.MapCurrentIndexAfterFilter(seedItems, virtuals, 4);
        Assert.Equal(2, directMapped);
    }

    private sealed class FakeUpNextHost : IUpNextPlaybackHost, IIsolatedGaplessHost
    {
        public PlaylistViewModel? CurrentPlaylist { get; set; }
        public RepeatMode RepeatMode { get; set; } = RepeatMode.Off;
        public bool IsHydrating { get; set; }
        public bool IsPlayingUpNext { get; set; }
        public Track? ActiveUpNextTrack { get; set; }
        public IReadOnlyList<Track> UpNextTracks { get; set; } = Array.Empty<Track>();
        public void RaiseStateChanged() { }
        public void OnActiveUpNextTrackChanged() { }
        public void OnUpNextCollectionDerivedChanged() { }
        public void RefreshCommandStates() { }
        public Track? PopUpNextAtQuietly(int index) => null;
    }

    [Fact]
    public void UpNextPlaybackCoordinator_HydrateUpNext_RestoresValidCueVirtualPathsAndDropsInvalid()
    {
        var (cue, _, virtuals) = CreateSingleFileCueAlbum("UpNext");
        var invalidTrack = TrackLocator.FormatCueTrack(cue, 9);
        var missingCueTrack = TrackLocator.FormatCueTrack(Path.Combine(_tempDir, "Gone.cue"), 1);

        var host = new FakeUpNextHost();
        var isolatedGapless = new IsolatedGaplessCoordinator(
            host, _player, _metadataReader, replayGainService: null);
        var coordinator = new UpNextPlaybackCoordinator(
            host, isolatedGapless, _player, _metadataReader, replayGainService: null);

        var snapshot = new QueueState
        {
            ActiveUpNextPath = virtuals[0],
            UpNextItems = new[] { virtuals[1], invalidTrack, missingCueTrack, virtuals[2] },
        };

        coordinator.HydrateUpNext(snapshot);

        Assert.Equal(virtuals[0], coordinator.PendingActiveUpNextPath);
        Assert.Equal(new[] { virtuals[1], virtuals[2] }, coordinator.UpNextTracks.Select(t => t.FilePath).ToArray());

        coordinator.HydrateUpNext(new QueueState { ActiveUpNextPath = invalidTrack });
        Assert.Null(coordinator.PendingActiveUpNextPath);
    }

    [Fact]
    public async Task MainViewModel_InitializeAsync_RestoresCueVirtualLastPlayedWithoutWarning()
    {
        var (_, _, virtuals) = CreateSingleFileCueAlbum("Resume");
        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            SchemaVersion = 3,
            Playlists = new[] { new Playlist("p1", "P1", virtuals, 1, false, RepeatMode.Off) },
            CurrentPlaylistId = "p1",
        }));
        _settings.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            LastPlayedPath = virtuals[1],
            LastPlayedPositionSeconds = 15,
        }));

        var containerReader = Substitute.For<ITrackMetadataReader>();
        var playlists = new PlaylistsViewModel(
            CreatePlaylistVm,
            _player, _fileDialog, Substitute.For<ILibraryScannerService>(),
            Substitute.For<ILibraryCache>(), containerReader,
            _playlistFiles, Substitute.For<ILibraryRootScanner>());
        var library = new LibraryViewModel(
            _settings, _rootScanner, _cache, _metadataReader, playlists,
            _watcher, new ManualTimeProvider());
        var playerVm = new PlayerViewModel(
            _player, _settings, Options.Create(new AppSettings { DefaultVolume = 0.5f }));
        var mainVm = new MainViewModel(
            playerVm, playlists, library, _player, _playlistService, _settings);

        var warning = await mainVm.InitializeAsync();

        Assert.Null(warning);
        await _player.Received(1).LoadAsync(
            Arg.Is<Track>(t => t.FilePath == virtuals[1]), attachOutput: false);
        _player.Received(1).Seek(TimeSpan.FromSeconds(15));
        _player.DidNotReceive().Play();
        await mainVm.CleanupAsync();
    }

    [Fact]
    public void FolderPlaylistSyncCoordinator_ApplySnapshot_UpdatesAddsRemovesCueVirtualTracks()
    {
        var (cue, _, virtuals) = CreateSingleFileCueAlbum("Sync");
        var folder = Path.GetDirectoryName(cue)!;
        var artBytes = new byte[] { 1, 2, 3 };
        var seed = new Playlist("f1", "Folder", virtuals, 1, false, RepeatMode.Off, folder);
        var vm = CreatePlaylistVm(seed);
        vm.ReplaceQueue(new[]
        {
            MakeTrack(virtuals[0], "Old 1", art: artBytes, trackNumber: 1),
            MakeTrack(virtuals[1], "Old 2", trackNumber: 2),
            MakeTrack(virtuals[2], "Old 3", trackNumber: 3),
        });

        var nonNormalizedTrack0 = Path.Combine(folder, "..", "Sync", "Album.cue") + "|01";
        var track4 = TrackLocator.FormatCueTrack(cue, 4);
        var snapshot = new LibraryRootSnapshot(
            folder,
            new[]
            {
                new LibraryCacheEntry(nonNormalizedTrack0, "New 1", "A1", "Alb", null, 2026, TimeSpan.FromSeconds(10), 44100, 1),
                new LibraryCacheEntry(virtuals[2], "Old 3", null, null, null, null, TimeSpan.Zero, null, 3),
                new LibraryCacheEntry(track4, "Track 4", "A4", "Alb", null, 2026, TimeSpan.FromSeconds(12), 44100, 4),
            },
            IsUnavailable: false,
            CacheWriteFailed: false,
            Array.Empty<string>(),
            Array.Empty<string>());

        FolderPlaylistSyncCoordinator.ApplySnapshot(vm, snapshot, CancellationToken.None);

        Assert.Equal(new[] { virtuals[0], virtuals[2], track4 }, vm.Queue.Select(t => t.FilePath).ToArray());
        Assert.Equal("New 1", vm.Queue[0].Title);
        Assert.Equal(artBytes, vm.Queue[0].AlbumArt);
        Assert.Equal(-1, vm.CurrentIndex);
    }

    // —— Review Focus #5: .m3u8 Round-Trip & Classification ——

    [Fact]
    public void M3u8Writer_CueTrack_WritesVerbatimPathAndDisplayNameWhenTitleBlank()
    {
        var cueTrack = @"D:\Music\Album.cue|01";
        var output = M3u8Writer.Write(new[]
        {
            MakeTrack(cueTrack, "  ", "Composer", TimeSpan.FromSeconds(125)),
        });

        Assert.Equal(
            "#EXTM3U\r\n#EXTINF:125,Composer - Album - Track 01\r\nD:\\Music\\Album.cue|01\r\n",
            output);
    }

    [Fact]
    public async Task PlaylistFileService_M3u8RoundTripAndCueClassification()
    {
        var (singleCue, _, singleVirtuals) = CreateSingleFileCueAlbum("M3uSingle");
        var (mirrorCue, mirrorAudios) = CreateMirrorCueAlbum("M3uMirror");
        var service = new PlaylistFileService();

        var exportPath = Path.Combine(_tempDir, "cue-roundtrip.m3u8");
        await service.ExportAsync(exportPath, new[]
        {
            MakeTrack(singleVirtuals[0], "", "Artist", TimeSpan.FromSeconds(10)),
            MakeTrack(singleVirtuals[1], "Second", "Artist", TimeSpan.FromSeconds(10)),
        });

        var exportedText = await File.ReadAllTextAsync(exportPath, M3u8Writer.Encoding, TestContext.Current.CancellationToken);
        Assert.Contains("#EXTINF:10,Artist - Album - Track 01\r\n", exportedText, StringComparison.Ordinal);
        Assert.Contains(singleVirtuals[0] + "\r\n", exportedText, StringComparison.Ordinal);
        Assert.Contains(singleVirtuals[1] + "\r\n", exportedText, StringComparison.Ordinal);

        var roundTrip = await service.ImportAsync(exportPath);
        Assert.Equal(new[] { singleVirtuals[0], singleVirtuals[1] }, roundTrip.AcceptedPaths.ToArray());
        Assert.Equal(2, roundTrip.TotalEntries);
        Assert.Equal(0, roundTrip.SkippedMissing);
        Assert.Equal(0, roundTrip.SkippedUnsupported);

        var missingCue = Path.Combine(_tempDir, "DoesNotExist.cue");
        var missingCueVirtual = TrackLocator.FormatCueTrack(missingCue, 1);
        var missingTrackNumber = TrackLocator.FormatCueTrack(singleCue, 9);
        var corruptCue = CreateFile("Corrupt.cue", "NOT A CUE SHEET\nINVALID");
        CreateFile("Unsupported.ape");
        var unsupportedCue = CreateFile("Unsupported.cue", """
            FILE "Unsupported.ape" WAVE
              TRACK 01 AUDIO
                TITLE "Bad Format"
                INDEX 01 00:00:00
            """);

        var listDir = Path.Combine(_tempDir, "Lists");
        Directory.CreateDirectory(listDir);
        var mixedList = Path.Combine(listDir, "mixed.m3u8");
        var lines = new[]
        {
            @"..\M3uSingle\Album.cue|03",
            @"..\M3uSingle\Album.cue",
            mirrorCue,
            missingCue,
            missingCueVirtual,
            missingTrackNumber,
            corruptCue,
            unsupportedCue,
        };
        await File.WriteAllTextAsync(mixedList, "#EXTM3U\r\n" + string.Join("\r\n", lines) + "\r\n", M3u8Writer.Encoding, TestContext.Current.CancellationToken);

        var result = await service.ImportAsync(mixedList);

        var expectedAccepted = new[] { singleVirtuals[2] }
            .Concat(singleVirtuals)
            .Concat(mirrorAudios)
            .ToArray();
        Assert.Equal(expectedAccepted, result.AcceptedPaths.ToArray());
        Assert.Equal(lines.Length, result.TotalEntries);
        Assert.Equal(3, result.SkippedMissing);
        Assert.Equal(2, result.SkippedUnsupported);
    }
}
