using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using NSubstitute;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class MainViewModelTransportTests : IDisposable
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly ISettingsPersistence _settings = Substitute.For<ISettingsPersistence>();
    private readonly IPlaylistService _playlistService = Substitute.For<IPlaylistService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly ILibraryWatcher _watcher = Substitute.For<ILibraryWatcher>();
    private readonly DPlayer.Tests.TestSupport.ManualTimeProvider _clock = new();

    private readonly string _track1 = Path.Combine(Path.GetTempPath(), $"dplayer-tr1-{Guid.NewGuid():N}.mp3");
    private readonly string _track2 = Path.Combine(Path.GetTempPath(), $"dplayer-tr2-{Guid.NewGuid():N}.mp3");

    public MainViewModelTransportTests()
    {
        File.WriteAllBytes(_track1, new byte[] { 0 });
        File.WriteAllBytes(_track2, new byte[] { 0 });

        _settings.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => new Track(ci.ArgAt<string>(0), Path.GetFileName(ci.ArgAt<string>(0)),
                "Artist", "Album", null, 2024, 44100, null, TimeSpan.FromMinutes(3), 1));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(new Track(ci.ArgAt<string>(0), Path.GetFileName(ci.ArgAt<string>(0)),
                "Artist", "Album", null, 2024, 44100, null, TimeSpan.FromMinutes(3), 1)));
        _rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(ci => Task.FromResult(new LibraryRootSnapshot(
                ci.ArgAt<string>(0), Array.Empty<LibraryCacheEntry>(),
                IsUnavailable: true, CacheWriteFailed: false,
                Array.Empty<string>(), Array.Empty<string>())));
        _watcher.ReplaceRootsAsync(Arg.Any<long>(),
                Arg.Any<IReadOnlyList<string>>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));
    }

    public void Dispose()
    {
        if (File.Exists(_track1)) File.Delete(_track1);
        if (File.Exists(_track2)) File.Delete(_track2);
    }

    private MainViewModel CreateMainVm()
    {
        var playerVm = new PlayerViewModel(_player, _settings, Options.Create(new AppSettings()));
        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, Substitute.For<ILibraryScannerService>(),
            Substitute.For<ILibraryCache>(), Substitute.For<ITrackMetadataReader>(),
            _playlistFiles, Substitute.For<ILibraryRootScanner>());
        var library = new LibraryViewModel(
            _settings, _rootScanner, _cache, _metadataReader, playlists,
            _watcher, _clock);
        return new MainViewModel(playerVm, playlists, library, _player, _playlistService, _settings);
    }

    private static Track TrackFor(string path)
        => new(path, Path.GetFileName(path), "Artist", "Album", null, 2024, 44100, null, TimeSpan.FromMinutes(3), 1);

    [Fact]
    public async Task TogglePlayPause_ControlsLoadedTrack_OrFallsBackToViewedPlaylist()
    {
        var vm = CreateMainVm();
        Assert.Equal(TimeSpan.FromSeconds(5), MainViewModel.ShortcutSeekStep);
        Assert.Equal(0.05f, MainViewModel.ShortcutVolumeStep);

        // 1. 已加载曲目 Playing -> Pause；Paused -> Play
        var loaded = TrackFor(_track1);
        _player.CurrentTrack.Returns(loaded);
        _player.TrackChanged += Raise.Event<Action<Track?>>(loaded);
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Playing);

        vm.TogglePlayPause();
        _player.Received(1).Pause();

        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Paused);
        vm.TogglePlayPause();
        _player.Received(1).Play();

        // 2. 无 CurrentTrack，但 ViewedPlaylist 有曲目且 CurrentIndex = 1 -> 加载并播放索引 1
        _player.ClearReceivedCalls();
        _player.CurrentTrack.Returns((Track?)null);
        _player.TrackChanged += Raise.Event<Action<Track?>>((Track?)null);
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Stopped);

        vm.Playlists.Hydrate(new QueueState
        {
            SchemaVersion = 3,
            Playlists = new[] { new Playlist("p1", "P1", new[] { _track1, _track2 }, 1, false, RepeatMode.Off) },
            CurrentPlaylistId = "p1",
        });

        Assert.True(vm.CanPlayOrPause);
        vm.TogglePlayPause();
        await Task.Yield();

        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == _track2), attachOutput: true);
        _player.Received(1).Play();
    }

    [Fact]
    public async Task DirectionalTransportAndFallbackPlay_AreIdempotentAndCoverLibraryViewAndNegativeIndex()
    {
        var vm = CreateMainVm();

        // 1. 全空队列时全部安全 no-op
        Assert.False(vm.CanPlayOrPause);
        vm.TogglePlayPause();
        vm.PlayFromTransport();
        vm.PauseFromTransport();
        vm.StopFromTransport();
        _player.DidNotReceive().Play();
        _player.DidNotReceive().Pause();
        _player.DidNotReceive().Stop();

        // 2. 已加载且 Playing 时，PlayFromTransport 不得误暂停；PauseFromTransport 仅在 Playing 时调用 Pause
        var loaded = TrackFor(_track1);
        _player.CurrentTrack.Returns(loaded);
        _player.TrackChanged += Raise.Event<Action<Track?>>(loaded);
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Playing);

        vm.PlayFromTransport();
        _player.DidNotReceive().Pause();
        _player.DidNotReceive().Play();

        vm.PauseFromTransport();
        _player.Received(1).Pause();

        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Paused);
        vm.PauseFromTransport();
        _player.Received(1).Pause(); // 幂等：未重复调用

        vm.PlayFromTransport();
        _player.Received(1).Play();

        vm.StopFromTransport();
        _player.Received(1).Stop();

        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Stopped);
        vm.StopFromTransport();
        _player.Received(1).Stop(); // 已 Stopped 幂等 no-op

        // 3. 音乐库视图下 ViewedPlaylist == null，但 CurrentPlaylist 有曲且 CurrentIndex == -1 -> 回落从索引 0 起播
        _player.ClearReceivedCalls();
        _player.CurrentTrack.Returns((Track?)null);
        _player.TrackChanged += Raise.Event<Action<Track?>>((Track?)null);

        vm.Playlists.Hydrate(new QueueState
        {
            SchemaVersion = 3,
            Playlists = new[] { new Playlist("p1", "P1", new[] { _track1, _track2 }, -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "p1",
        });
        vm.Playlists.CurrentPlaylist!.CurrentIndex = -1;
        vm.ShowLibrary(LibraryPage.Albums);

        Assert.Null(vm.Playlists.ViewedPlaylist);
        Assert.NotNull(vm.Playlists.CurrentPlaylist);
        Assert.Equal(-1, vm.Playlists.CurrentPlaylist!.CurrentIndex);
        Assert.True(vm.CanPlayOrPause);

        vm.PlayFromTransport();
        await Task.Yield();

        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == _track1), attachOutput: true);
        _player.Received(1).Play();
    }

    [Fact]
    public async Task PreviousTrack_AndNextTrack_DelegateToCurrentPlaylistOnlyWhenCanExecute()
    {
        var vm = CreateMainVm();

        // 空队列 / 无当前曲时不可用且调用无异常
        Assert.False(vm.CanPreviousTrack);
        Assert.False(vm.CanNextTrack);
        vm.PreviousTrack();
        vm.NextTrack();
        await _player.DidNotReceive().LoadAsync(Arg.Any<Track>(), Arg.Any<bool>());

        vm.Playlists.Hydrate(new QueueState
        {
            SchemaVersion = 3,
            Playlists = new[] { new Playlist("p1", "P1", new[] { _track1, _track2 }, 0, false, RepeatMode.Off) },
            CurrentPlaylistId = "p1",
        });

        Assert.True(vm.CanNextTrack);
        Assert.True(vm.CanPreviousTrack);

        vm.NextTrack();
        await Task.Yield();
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == _track2), attachOutput: true);

        vm.PreviousTrack();
        await Task.Yield();
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == _track1), attachOutput: true);
    }

    [Fact]
    public void TogglePlayQueue_And_ClosePlayQueue_ManageDrawerState()
    {
        var vm = CreateMainVm();
        Assert.False(vm.IsPlayQueueOpen);

        vm.TogglePlayQueueCommand.Execute(null);
        Assert.True(vm.IsPlayQueueOpen);

        vm.TogglePlayQueueCommand.Execute(null);
        Assert.False(vm.IsPlayQueueOpen);

        vm.TogglePlayQueueCommand.Execute(null);
        Assert.True(vm.IsPlayQueueOpen);
        vm.ClosePlayQueue();
        Assert.False(vm.IsPlayQueueOpen);
    }

    [Fact]
    public async Task FallbackPlayAndTransport_OperateOnUpNextWhenPlaylistsEmptyOrIsolated()
    {
        var vm = CreateMainVm();
        vm.Playlists.Hydrate(new QueueState
        {
            SchemaVersion = 3,
            Playlists = new[] { new Playlist("p1", "默认歌单", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "p1",
        });

        Assert.False(vm.CanPlayOrPause);
        Assert.False(vm.CanNextTrack);

        vm.Playlists.EnqueueLast(new[] { TrackFor(_track1), TrackFor(_track2) });
        Assert.True(vm.CanPlayOrPause);
        Assert.True(vm.CanNextTrack);

        // TogglePlayPauseCommand 兜底播放 UpNext[0]
        vm.TogglePlayPauseCommand.Execute(null);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(vm.Playlists.IsPlayingUpNext);
        Assert.Equal(_track1, vm.Playlists.ActiveUpNextTrack?.FilePath);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == _track1), Arg.Any<bool>());

        // NextTrack 切到 UpNext[1]
        vm.NextTrack();
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal(_track2, vm.Playlists.ActiveUpNextTrack?.FilePath);
        Assert.True(vm.CanPreviousTrack);
        Assert.False(vm.CanNextTrack);
    }
}
