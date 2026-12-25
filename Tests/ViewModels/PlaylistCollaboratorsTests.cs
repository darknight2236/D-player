using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlaylistCollaboratorsTests
{
    private static Track MakeTrack(
        string path,
        string title = "Song",
        string? artist = "Artist",
        string? album = "Album",
        string? genre = null,
        int? year = 2024,
        int? sampleRate = 48000,
        byte[]? art = null,
        TimeSpan? duration = null,
        int? trackNumber = 1,
        int? discNumber = 1) => new(
        FilePath: path,
        Title: title,
        Artist: artist,
        Album: album,
        Genre: genre,
        Year: year,
        SampleRate: sampleRate,
        AlbumArt: art,
        Duration: duration ?? TimeSpan.FromSeconds(180),
        TrackNumber: trackNumber,
        DiscNumber: discNumber);

    private sealed class FakeGaplessHost : IPlaylistGaplessHost
    {
        public bool IsActivePlaylist { get; set; } = true;
        public List<Track> Queue { get; } = new();
        IList<Track> IPlaylistGaplessHost.Queue => Queue;
        public int CurrentIndex { get; set; } = -1;
        public bool HasCurrentTrack => CurrentIndex >= 0 && CurrentIndex < Queue.Count;
        public bool ShuffleEnabled { get; set; }
        public RepeatMode RepeatMode { get; set; } = RepeatMode.Off;
        public bool IsPlayingUpNext { get; set; }
        public Track? ActiveUpNextTrack { get; set; }
        public IReadOnlyList<Track>? UpNextTracks { get; set; }

        public void ClearActiveUpNextTrack()
        {
            ActiveUpNextTrack = null;
            IsPlayingUpNext = false;
        }

        public void ConsumeArmedUpNextTrack(Track armedTrack, Track actualTrack)
        {
            ActiveUpNextTrack = actualTrack;
            IsPlayingUpNext = true;
        }

        public void UpdateActiveUpNextMetadata(Track actualTrack)
        {
            ActiveUpNextTrack = actualTrack;
        }

        public bool ComputePreferAlbumGainForIndex(int index) => false;
    }

    [Fact]
    public void PlaylistPlaybackOrder_ShufflePeekAndConsume_RemainsConsistentAndAvoidsImmediateRepeat()
    {
        var queue = new[]
        {
            MakeTrack(@"C:\t0.flac", "T0"),
            MakeTrack(@"C:\t1.flac", "T1"),
            MakeTrack(@"C:\t2.flac", "T2"),
            MakeTrack(@"C:\t3.flac", "T3"),
        };

        var order = new PlaylistPlaybackOrder(new Random(42));
        order.RecordVisited(0);

        int firstPeek = order.PeekNextIndex(queue, 0, hasCurrentTrack: true, isPlayingUpNext: false, shuffleEnabled: true, RepeatMode.List);
        int secondPeek = order.PeekNextIndex(queue, 0, hasCurrentTrack: true, isPlayingUpNext: false, shuffleEnabled: true, RepeatMode.List);

        Assert.InRange(firstPeek, 1, 3);
        Assert.Equal(firstPeek, secondPeek);
        Assert.False(order.ContainsInHistory(firstPeek));

        int consumed = order.TryConsumePlannedShuffleTrack(queue, RepeatMode.List, failedIndex: null);
        Assert.Equal(firstPeek, consumed);
        Assert.Equal(-1, order.TryConsumePlannedShuffleTrack(queue, RepeatMode.List, failedIndex: null));

        // 全部曲目已访问后，RepeatMode.List 预抽签不得立刻重复当前曲，且不会提前清空历史
        order.RecordVisited(1);
        order.RecordVisited(2);
        order.RecordVisited(3);

        int currentIndex = 2;
        int wrappedPeek = order.PeekNextIndex(queue, currentIndex, hasCurrentTrack: true, isPlayingUpNext: false, shuffleEnabled: true, RepeatMode.List);
        Assert.NotEqual(currentIndex, wrappedPeek);
        Assert.InRange(wrappedPeek, 0, 3);
        Assert.True(order.ContainsInHistory(0));
        Assert.True(order.ContainsInHistory(3));

        int wrappedConsumed = order.CalculateNextIndex(queue, currentIndex, shuffleEnabled: true, RepeatMode.List);
        Assert.Equal(wrappedPeek, wrappedConsumed);

        // RepeatMode.Off 在历史已满时返回 -1
        order.ClearHistory();
        for (int i = 0; i < queue.Length; i++)
            order.RecordVisited(i);
        Assert.Equal(-1, order.CalculateNextIndex(queue, 0, shuffleEnabled: true, RepeatMode.Off));

        // 上一首边界检查
        Assert.Equal(0, order.CalculatePrevIndex(queue.Length, 0, shuffleEnabled: true, RepeatMode.List));
        Assert.Equal(1, order.CalculatePrevIndex(queue.Length, 2, shuffleEnabled: true, RepeatMode.List));
        Assert.Equal(-1, order.CalculatePrevIndex(queue.Length, 0, shuffleEnabled: false, RepeatMode.Off));
        Assert.Equal(3, order.CalculatePrevIndex(queue.Length, 0, shuffleEnabled: false, RepeatMode.List));
    }

    [Fact]
    public void PlaylistQueueEditor_MoveTracks_WithDuplicateTrackRecords_TracksCurrentIndexAndShuffleHistoryByReferenceIdentity()
    {
        var dup0 = MakeTrack(@"C:\dup.flac", "Dup");
        var dup1 = dup0 with { }; // 结构完全相等但引用不同
        var dup2 = dup0 with { };
        var other = MakeTrack(@"C:\other.flac", "Other");

        Assert.Equal(dup0, dup1);
        Assert.Equal(dup1, dup2);
        Assert.False(ReferenceEquals(dup0, dup1));
        Assert.False(ReferenceEquals(dup1, dup2));

        var queue = new List<Track> { dup0, dup1, dup2, other };
        var order = new PlaylistPlaybackOrder();
        order.RecordVisited(1); // dup1
        order.RecordVisited(2); // dup2

        // 将索引 2 (dup2) 移到开头 -> [dup2, dup0, dup1, other]
        int currentIndex = PlaylistQueueEditor.MoveTracksByReference(
            queue, new MoveTracksArgs([2], 0), currentIndex: 2, order);

        Assert.Equal(0, currentIndex);
        Assert.True(ReferenceEquals(queue[0], dup2));
        Assert.True(ReferenceEquals(queue[1], dup0));
        Assert.True(ReferenceEquals(queue[2], dup1));
        Assert.True(ReferenceEquals(queue[3], other));

        Assert.True(order.ContainsInHistory(0));
        Assert.False(order.ContainsInHistory(1));
        Assert.True(order.ContainsInHistory(2));
        Assert.False(order.ContainsInHistory(3));

        // 多源移动 [1, 2] (dup0, dup1) 到末尾 -> [dup2, other, dup0, dup1]
        currentIndex = PlaylistQueueEditor.MoveTracksByReference(
            queue, new MoveTracksArgs([1, 2], 4), currentIndex, order);

        Assert.Equal(0, currentIndex);
        Assert.True(ReferenceEquals(queue[0], dup2));
        Assert.True(ReferenceEquals(queue[1], other));
        Assert.True(ReferenceEquals(queue[2], dup0));
        Assert.True(ReferenceEquals(queue[3], dup1));

        Assert.True(order.ContainsInHistory(0));
        Assert.False(order.ContainsInHistory(1));
        Assert.False(order.ContainsInHistory(2));
        Assert.True(order.ContainsInHistory(3));
    }

    [Fact]
    public async Task PlaylistTransferCoordinator_SanitizesFileName_AndEnsuresAlbumArt()
    {
        Assert.Equal("playlist", PlaylistTransferCoordinator.SanitizeFileName(""));
        Assert.Equal("playlist", PlaylistTransferCoordinator.SanitizeFileName("   "));
        Assert.Equal("My_List_1_", PlaylistTransferCoordinator.SanitizeFileName(@"My/List:1*"));
        Assert.Equal("Favorites", PlaylistTransferCoordinator.SanitizeFileName("Favorites"));

        var fileDialog = Substitute.For<IFileDialogService>();
        var metadataReader = Substitute.For<ITrackMetadataReader>();
        var playlistFiles = Substitute.For<IPlaylistFileService>();
        var coordinator = new PlaylistTransferCoordinator(fileDialog, metadataReader, playlistFiles);

        var withArt = MakeTrack(@"C:\has-art.flac", "HasArt", art: [1, 2, 3]);
        var queue = new List<Track> { withArt };
        var unchanged = await coordinator.EnsureAlbumArtAsync(queue, withArt);
        Assert.True(ReferenceEquals(withArt, unchanged));
        await metadataReader.DidNotReceive().ReadAsync(withArt.FilePath);

        var withoutArt = MakeTrack(@"C:\no-art.flac", "NoArt", art: null);
        var loadedArt = new byte[] { 9, 8, 7 };
        metadataReader.ReadAsync(withoutArt.FilePath)
            .Returns(Task.FromResult(withoutArt with { Title = "Ignored Title", AlbumArt = loadedArt }));
        queue.Add(withoutArt);

        bool suppressed = false;
        var updated = await coordinator.EnsureAlbumArtAsync(queue, withoutArt, action =>
        {
            suppressed = true;
            action();
        });

        Assert.True(suppressed);
        Assert.Equal(loadedArt, updated.AlbumArt);
        Assert.Equal("NoArt", updated.Title);
        Assert.Equal(loadedArt, queue[1].AlbumArt);

        var stillMissing = MakeTrack(@"C:\empty-meta.flac", "Empty", art: null);
        metadataReader.ReadAsync(stillMissing.FilePath)
            .Returns(Task.FromResult(stillMissing));
        queue.Add(stillMissing);

        var noArtResult = await coordinator.EnsureAlbumArtAsync(queue, stillMissing);
        Assert.True(ReferenceEquals(stillMissing, noArtResult));
    }

    [Fact]
    public async Task PlaylistGaplessCoordinator_StoppedState_PreservesArmedTrackAndSetsNeedsRearmOnPlay()
    {
        var player = Substitute.For<IPlaybackService>();
        var metadataReader = Substitute.For<ITrackMetadataReader>();
        var setNextCalls = new List<Track?>();
        player.State.Returns(PlayState.Playing);
        player.SetNextTrackAsync(Arg.Any<Track?>())
            .Returns(ci =>
            {
                setNextCalls.Add(ci.ArgAt<Track?>(0));
                return Task.CompletedTask;
            });

        var trackA = MakeTrack(@"C:\a.flac", "A");
        var trackB = MakeTrack(@"C:\b.flac", "B");
        var trackC = MakeTrack(@"C:\c.flac", "C");
        metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0))));

        var host = new FakeGaplessHost();
        host.Queue.AddRange([trackA, trackB, trackC]);
        host.CurrentIndex = 0;
        var order = new PlaylistPlaybackOrder();
        order.RecordVisited(0);

        var coordinator = new PlaylistGaplessCoordinator(host, player, metadataReader, order, replayGainService: null);

        coordinator.RefreshNextTrack();
        await coordinator.PendingPreloadTask;
        Assert.True(ReferenceEquals(trackB, coordinator.ArmedQueueTrack));
        Assert.False(coordinator.NeedsRearmOnPlay);
        Assert.Equal(trackB.FilePath, Assert.Single(setNextCalls)?.FilePath);

        // Stop 后必须保留 _armedQueueTrack 并标记 _needsRearmOnPlay
        setNextCalls.Clear();
        player.State.Returns(PlayState.Stopped);
        coordinator.HandlePlayerStateChanged(PlayState.Stopped);

        Assert.True(ReferenceEquals(trackB, coordinator.ArmedQueueTrack));
        Assert.True(coordinator.NeedsRearmOnPlay);

        // Stop 抢占窗口内晚到的 GaplessTransitioned 仍能推进索引，且停机态不误预装下一曲
        coordinator.HandleGaplessTransitioned(trackB);
        await coordinator.PendingPreloadTask;

        Assert.Equal(1, host.CurrentIndex);
        Assert.Empty(setNextCalls);

        // 再次进入 Playing 后应重新预装 trackC
        player.State.Returns(PlayState.Playing);
        coordinator.HandlePlayerStateChanged(PlayState.Playing);
        await coordinator.PendingPreloadTask;

        Assert.False(coordinator.NeedsRearmOnPlay);
        Assert.Equal(trackC.FilePath, Assert.Single(setNextCalls)?.FilePath);
    }

    [Fact]
    public void GaplessTrackMetadataHelper_EnrichesMissingFieldsWithoutClobberingExistingData()
    {
        var existing = new Track(
            FilePath: @"C:\music\track01.flac",
            Title: "Existing Title",
            Artist: "Existing Artist",
            Album: null,
            Genre: " ",
            Year: null,
            SampleRate: 48000,
            AlbumArt: null,
            Duration: TimeSpan.Zero,
            TrackNumber: null,
            DiscNumber: 0);

        var incomingArt = new byte[] { 1, 2, 3, 4 };
        var incoming = new Track(
            FilePath: @"C:\music\track01.flac",
            Title: "Incoming Title",
            Artist: "Incoming Artist",
            Album: "Incoming Album",
            Genre: "Jazz",
            Year: 2025,
            SampleRate: 44100,
            AlbumArt: incomingArt,
            Duration: TimeSpan.FromSeconds(245),
            TrackNumber: 3,
            DiscNumber: 2);

        var merged = GaplessTrackMetadataHelper.MergeMissingFields(existing, incoming);

        Assert.Equal("Existing Title", merged.Title);
        Assert.Equal("Existing Artist", merged.Artist);
        Assert.Equal(48000, merged.SampleRate);
        Assert.Equal("Incoming Album", merged.Album);
        Assert.Equal("Jazz", merged.Genre);
        Assert.Equal(2025, merged.Year);
        Assert.Equal(incomingArt, merged.AlbumArt);
        Assert.Equal(TimeSpan.FromSeconds(245), merged.Duration);
        Assert.Equal(3, merged.TrackNumber);
        Assert.Equal(2, merged.DiscNumber);

        // 已有封面时绝不能被 incoming 覆盖
        var originalArt = new byte[] { 9, 9 };
        var withExistingArt = existing with { AlbumArt = originalArt };
        var keepArt = GaplessTrackMetadataHelper.MergeMissingFields(withExistingArt, incoming);
        Assert.Same(originalArt, keepArt.AlbumArt);

        // 占位文件名标题应允许升级为真实标签标题
        var fallback = new Track(
            FilePath: @"C:\music\track01.flac",
            Title: "track01",
            Artist: null,
            Album: null,
            Genre: null,
            Year: null,
            SampleRate: null,
            AlbumArt: null,
            Duration: TimeSpan.Zero,
            TrackNumber: null,
            DiscNumber: null);
        var upgraded = GaplessTrackMetadataHelper.MergeMissingFields(fallback, incoming);
        Assert.Equal("Incoming Title", upgraded.Title);

        // MergeAlbumArt 只补齐封面不改其他字段
        var artOnly = GaplessTrackMetadataHelper.MergeAlbumArt(existing, incoming);
        Assert.Same(incomingArt, artOnly.AlbumArt);
        Assert.Null(artOnly.Album);
        Assert.Equal(TimeSpan.Zero, artOnly.Duration);
    }
}
