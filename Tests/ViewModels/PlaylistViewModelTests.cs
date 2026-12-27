using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NSubstitute;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

/// <summary>
/// PlaylistViewModel 单元测试。
/// 覆盖：队列操作、Shuffle/Repeat 推进算法、RemoveTrack 索引修正。
///
/// 注意：PlaylistViewModel 构造器会用 File.Exists 过滤 seed.Items，
/// 所以测试中不传真实路径（会被过滤掉），而是构造空 VM 后手动 AddToQueue。
/// </summary>
public class PlaylistViewModelTests
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();

    private PlaylistViewModel CreateVm(string id = "test-id", string name = "Test")
    {
        var seed = new Playlist(
            Id: id,
            Name: name,
            Items: Array.Empty<string>(),
            CurrentIndex: -1,
            ShuffleEnabled: false,
            RepeatMode: RepeatMode.Off);

        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => new Track(ci.ArgAt<string>(0), ci.ArgAt<string>(0), null, null, null, null, null, null, TimeSpan.Zero, null));

        return new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles);
    }

    /// <summary>手动往 Queue 里加 N 个占位 Track（绕过 File.Exists 过滤）。</summary>
    private void AddTracks(PlaylistViewModel vm, int count)
    {
        for (int i = 0; i < count; i++)
            vm.Queue.Add(_metadataReader.CreateFallback($"track{i}.mp3"));
    }

    // —— 基本属性 ——

    [Fact]
    public void Queue_AddTracksManually()
    {
        var vm = CreateVm();
        AddTracks(vm, 3);
        Assert.Equal(3, vm.Queue.Count);
    }

    [Fact]
    public void Constructor_DefaultCurrentIndex_IsMinusOne()
    {
        var vm = CreateVm();
        AddTracks(vm, 3);
        Assert.Equal(-1, vm.CurrentIndex);
    }

    // —— RemoveTrack ——

    [Fact]
    public void RemoveTrack_BeforeCurrentIndex_DecrementsCurrentIndex()
    {
        var vm = CreateVm();
        AddTracks(vm, 5);
        vm.CurrentIndex = 3;

        vm.RemoveTrackCommand.Execute(1); // 删 index=1

        Assert.Equal(2, vm.CurrentIndex); // 3→2
        Assert.Equal(4, vm.Queue.Count);
    }

    [Fact]
    public void RemoveTrack_AfterCurrentIndex_DoesNotChangeCurrentIndex()
    {
        var vm = CreateVm();
        AddTracks(vm, 5);
        vm.CurrentIndex = 1;

        vm.RemoveTrackCommand.Execute(3); // 删 index=3

        Assert.Equal(1, vm.CurrentIndex);
    }

    [Fact]
    public void RemoveTrack_AtCurrentIndex_ResetsCurrentIndexToMinusOne()
    {
        var vm = CreateVm();
        AddTracks(vm, 3);
        vm.CurrentIndex = 1;

        vm.RemoveTrackCommand.Execute(1);

        Assert.Equal(-1, vm.CurrentIndex);
    }

    [Fact]
    public void RemoveTrack_OutOfRange_IsNoOp()
    {
        var vm = CreateVm();
        AddTracks(vm, 3);
        vm.CurrentIndex = 1;

        vm.RemoveTrackCommand.Execute(99);

        Assert.Equal(1, vm.CurrentIndex);
        Assert.Equal(3, vm.Queue.Count);
    }

    // —— ClearQueue ——

    [Fact]
    public void ClearQueue_EmptiesQueueAndResetsIndex()
    {
        var vm = CreateVm();
        AddTracks(vm, 3);
        vm.CurrentIndex = 1;

        vm.ClearQueueCommand.Execute(null);

        Assert.Empty(vm.Queue);
        Assert.Equal(-1, vm.CurrentIndex);
    }

    // —— ToRecord ——

    [Fact]
    public void Constructor_AndToRecord_PreserveIdNameAndQueuePaths()
    {
        var vm = CreateVm(id: "xyz", name: "My List");
        AddTracks(vm, 2);

        Assert.Equal("xyz", vm.Id);
        Assert.Equal("My List", vm.Name);

        var record = vm.ToRecord();
        Assert.Equal("xyz", record.Id);
        Assert.Equal("My List", record.Name);
        Assert.Equal(2, record.Items.Count);
        Assert.Equal("track0.mp3", record.Items[0]);
        Assert.Equal("track1.mp3", record.Items[1]);
    }


    // —— IsActivePlaylist ——

    [Fact]
    public void IsActivePlaylist_DefaultIsFalse()
    {
        var vm = CreateVm();
        Assert.False(vm.IsActivePlaylist);
    }

    // —— HasCurrentTrack ——

    [Fact]
    public void HasCurrentTrack_FalseWhenIndexIsMinusOne()
    {
        var vm = CreateVm();
        AddTracks(vm, 3);
        Assert.False(vm.HasCurrentTrack);
    }

    [Fact]
    public void HasCurrentTrack_TrueWhenIndexIsValid()
    {
        var vm = CreateVm();
        AddTracks(vm, 3);
        vm.CurrentIndex = 0;
        Assert.True(vm.HasCurrentTrack);
    }

    // —— TrackEnded 归属守卫（Phase 22 冒烟发现的抢播竞态） ——

    /// <summary>
    /// 共享播放器一次自然播完会调用**所有**歌单 VM 的 TrackEnded 订阅者。
    /// 只有 IsActivePlaylist 的 VM 有权推进；否则非播放歌单会改自己的 CurrentIndex
    /// 并调用全局 LoadAsync/Play 抢走播放。
    /// </summary>
    [Fact]
    public async Task TrackEnded_WhenPlaylistIsInactive_DoesNotAdvanceOrPlay()
    {
        var active = CreateVm(id: "active");
        var inactive = CreateVm(id: "inactive");
        active.Queue.Add(new Track("active0.mp3", "A0", null, null, null, null, null, null, TimeSpan.Zero, null));
        active.Queue.Add(new Track("active1.mp3", "A1", null, null, null, null, null, null, TimeSpan.Zero, null));
        inactive.Queue.Add(new Track("inactive0.mp3", "B0", null, null, null, null, null, null, TimeSpan.Zero, null));
        inactive.Queue.Add(new Track("inactive1.mp3", "B1", null, null, null, null, null, null, TimeSpan.Zero, null));
        active.CurrentIndex = 0;
        inactive.CurrentIndex = 0;
        active.IsActivePlaylist = true;

        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => new Track(ci.ArgAt<string>(0), "T", null, null, null, null, null, null, TimeSpan.Zero, null));

        _player.TrackEnded += Raise.Event<Action>();

        Assert.Equal(1, active.CurrentIndex);
        Assert.Equal(0, inactive.CurrentIndex);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == "active1.mp3"));
        await _player.DidNotReceive().LoadAsync(Arg.Is<Track>(t => t.FilePath == "inactive1.mp3"));
        _player.Received(1).Play();
    }

    // —— SortBy（表头点击排序：PlaylistView.xaml.cs Header_Click → vm.SortBy(column)）——

    /// <summary>
    /// 入队 count 个时长**严格递减**的 Track（track0 最长 = count 秒，trackN-1 最短 = 1 秒）。
    /// 故意让初始顺序 = "按 Duration 降序"，这样"升序"结果必然与初始顺序相反：
    /// 断言的排列不是恒等排列，SortBy 若不再真正重排 Queue，下面的断言立刻失败。
    /// </summary>
    private static void AddTracksByDescendingDuration(PlaylistViewModel vm, int count)
    {
        for (int i = 0; i < count; i++)
        {
            vm.Queue.Add(new Track(
                $"track{i}.mp3", $"Title {i}", null, null, null, null, null, null,
                TimeSpan.FromSeconds(count - i), null));
        }
    }

    /// <summary>Queue 的**物理**顺序（按下标串成一行，失败时可直接比对整条序列）。</summary>
    private static string QueueOrder(PlaylistViewModel vm)
        => string.Join(" > ", vm.Queue.Select(t => t.FilePath));

    [Fact]
    public void SortBy_Duration_ReordersQueuePhysically_AndSecondClickFlipsDirection()
    {
        var vm = CreateVm();
        AddTracksByDescendingDuration(vm, 5);
        var before = QueueOrder(vm); // track0(5s) > track1(4s) > ... > track4(1s)

        vm.SortBy("Duration"); // 第一次点击「时长」表头 → 升序
        Assert.Equal("track4.mp3 > track3.mp3 > track2.mp3 > track1.mp3 > track0.mp3", QueueOrder(vm));

        vm.SortBy("Duration"); // 再次点击同列 → 降序，回到初始物理顺序
        Assert.Equal(before, QueueOrder(vm));
        Assert.Equal(5, vm.Queue.Count); // 重排只改顺序，不丢曲目
    }

    [Fact]
    public void SortBy_Duration_MovesCurrentIndexTogetherWithTheCurrentTrack()
    {
        var vm = CreateVm();
        AddTracksByDescendingDuration(vm, 5);
        vm.CurrentIndex = 1;                 // 队列中段：track1.mp3（4 秒）
        var current = vm.Queue[1];

        vm.SortBy("Duration");               // 升序后 4 秒的曲落到 index 3

        Assert.Equal(3, vm.Queue.IndexOf(current));
        Assert.Equal(3, vm.CurrentIndex);
        Assert.Equal(current, vm.Queue[vm.CurrentIndex]); // ▶ 标记跟着曲子走
        Assert.NotEqual(current, vm.Queue[1]);            // 旧索引已被别的曲子占据
        Assert.True(vm.HasCurrentTrack);
    }

    [Fact]
    public void SortBy_Album_OrdersMultiDiscTracksByDiscThenTrackNumber_AcrossTagFolderAndSuffix()
    {
        var vm = CreateVm();
        // 故意按 1,1,2,2 混排入队，覆盖内嵌 DiscNumber、Disk 子目录、专辑名 [Disc N] 后缀与空专辑四种情形
        vm.Queue.Add(new Track(@"D:\Music\AlbumC\16.flac", "C-D2T1", "ArtistC", "Album C", null, 2023, 44100, null, TimeSpan.FromMinutes(4), 1, DiscNumber: 2));
        vm.Queue.Add(new Track(@"D:\Music\AlbumC\01.flac", "C-D1T1", "ArtistC", "Album C", null, 2023, 44100, null, TimeSpan.FromMinutes(5), 1, DiscNumber: 1));
        vm.Queue.Add(new Track(@"D:\Music\AlbumC\17.flac", "C-D2T2", "ArtistC", "Album C", null, 2023, 44100, null, TimeSpan.FromMinutes(4), 2, DiscNumber: 2));
        vm.Queue.Add(new Track(@"D:\Music\AlbumC\02.flac", "C-D1T2", "ArtistC", "Album C", null, 2023, 44100, null, TimeSpan.FromMinutes(4), 2, DiscNumber: 1));
        vm.Queue.Add(new Track(@"D:\Music\NoAlbum\01.flac", "NoAlbum", "ArtistZ", null, null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: null));
        vm.Queue.Add(new Track(@"D:\Music\AlbumA\Disk 2\01.flac", "A-D2T1", "ArtistA", "Album A", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: null));
        vm.Queue.Add(new Track(@"D:\Music\AlbumA\Disk 1\02.flac", "A-D1T2", "ArtistA", "Album A", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 2, DiscNumber: null));
        vm.Queue.Add(new Track(@"D:\Music\AlbumA\Disk 1\01.flac", "A-D1T1", "ArtistA", "Album A", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: null));
        vm.Queue.Add(new Track(@"D:\Music\AlbumB\02.flac", "B-D2T1", "ArtistB", "Album B [Disc 2]", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: null));
        vm.Queue.Add(new Track(@"D:\Music\AlbumB\01.flac", "B-D1T1", "ArtistB", "Album B [Disc 1]", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: null));

        vm.SortBy("Album"); // 升序：专辑 A -> B -> C -> 空专辑置底；每张专辑内严格 Disc 1 -> Disc 2、Track 1 -> 2
        Assert.Equal(
            new[] { "A-D1T1", "A-D1T2", "A-D2T1", "B-D1T1", "B-D2T1", "C-D1T1", "C-D1T2", "C-D2T1", "C-D2T2", "NoAlbum" },
            vm.Queue.Select(t => t.Title));

        vm.SortBy("Album"); // 降序：专辑 C -> B -> A -> 空专辑仍置底；每张专辑内部仍维持 Disc 1 -> Disc 2 自然播放序
        Assert.Equal(
            new[] { "C-D1T1", "C-D1T2", "C-D2T1", "C-D2T2", "B-D1T1", "B-D2T1", "A-D1T1", "A-D1T2", "A-D2T1", "NoAlbum" },
            vm.Queue.Select(t => t.Title));
    }

    [Fact]
    public void SortBy_Artist_OrdersWithinArtistByAlbumThenDiscThenTrackNumber()
    {
        var vm = CreateVm();
        vm.Queue.Add(new Track(@"D:\Music\A\Alb2\d2t1.flac", "A-Alb2-D2T1", "Artist A", "Album 2", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: 2));
        vm.Queue.Add(new Track(@"D:\Music\A\Alb2\d1t2.flac", "A-Alb2-D1T2", "Artist A", "Album 2", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 2, DiscNumber: 1));
        vm.Queue.Add(new Track(@"D:\Music\A\Alb2\d1t1.flac", "A-Alb2-D1T1", "Artist A", "Album 2", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: 1));
        vm.Queue.Add(new Track(@"D:\Music\A\Alb1\d1t1.flac", "A-Alb1-D1T1", "Artist A", "Album 1", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: 1));
        vm.Queue.Add(new Track(@"D:\Music\B\Alb1\d1t1.flac", "B-Alb1-D1T1", "Artist B", "Album 1", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: 1));
        vm.Queue.Add(new Track(@"D:\Music\NoArtist\01.flac", "NoArtist", null, "Album 0", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: 1));

        vm.SortBy("Artist");
        Assert.Equal(
            new[] { "A-Alb1-D1T1", "A-Alb2-D1T1", "A-Alb2-D1T2", "A-Alb2-D2T1", "B-Alb1-D1T1", "NoArtist" },
            vm.Queue.Select(t => t.Title));

        vm.SortBy("Artist");
        Assert.Equal(
            new[] { "B-Alb1-D1T1", "A-Alb1-D1T1", "A-Alb2-D1T1", "A-Alb2-D1T2", "A-Alb2-D2T1", "NoArtist" },
            vm.Queue.Select(t => t.Title));
    }

    [Fact]
    public void SortBy_TrackNumber_BreaksTiesByDiscOrderAndKeepsMissingTrackNumberLast()
    {
        var vm = CreateVm();
        vm.Queue.Add(new Track(@"D:\Music\Alb\no_num.flac", "NoNum", "Artist", "Album", null, 2023, 44100, null, TimeSpan.FromMinutes(3), null, DiscNumber: 1));
        vm.Queue.Add(new Track(@"D:\Music\Alb\d2t1.flac", "D2T1", "Artist", "Album", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: 2));
        vm.Queue.Add(new Track(@"D:\Music\Alb\d1t2.flac", "D1T2", "Artist", "Album", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 2, DiscNumber: 1));
        vm.Queue.Add(new Track(@"D:\Music\Alb\d1t1.flac", "D1T1", "Artist", "Album", null, 2023, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: 1));

        vm.SortBy("TrackNumber");
        Assert.Equal(new[] { "D1T1", "D2T1", "D1T2", "NoNum" }, vm.Queue.Select(t => t.Title));

        vm.SortBy("TrackNumber");
        Assert.Equal(new[] { "D1T2", "D1T1", "D2T1", "NoNum" }, vm.Queue.Select(t => t.Title));
    }

    // —— Phase 18: 播放列表文件导入/导出 ——

    private static PlaylistImportResult ImportResult(
        string name, string[] accepted, int missing = 0, int unsupported = 0)
        => new(name, accepted, accepted.Length + missing + unsupported, missing, unsupported);

    [Fact]
    public async Task ImportPlaylistFileAsync_UserCancelsDialog_ReturnsNull()
    {
        _fileDialog.OpenFilesAsync(Arg.Any<string>(), Arg.Any<bool>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));
        var vm = CreateVm();

        var report = await vm.ImportPlaylistFileAsync();

        Assert.Null(report);
        await _playlistFiles.DidNotReceive().ImportAsync(Arg.Any<string>());
        Assert.Empty(vm.Queue);
    }

    [Fact]
    public async Task ImportPlaylistFileAsync_AppendsAcceptedPathsInOrder()
    {
        _fileDialog.OpenFilesAsync(Arg.Any<string>(), Arg.Any<bool>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { @"D:\lists\rock.m3u8" }));
        _playlistFiles.ImportAsync(@"D:\lists\rock.m3u8")
            .Returns(ImportResult("rock", new[] { @"D:\m\a.mp3", @"D:\m\b.flac" }));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => new Track(ci.ArgAt<string>(0), System.IO.Path.GetFileName(ci.ArgAt<string>(0)),
                null, null, null, null, null, null, TimeSpan.Zero, null));
        var vm = CreateVm();

        var report = await vm.ImportPlaylistFileAsync();

        Assert.NotNull(report);
        Assert.Equal(2, report!.Imported);
        Assert.False(report.CreatedNewPlaylist);
        Assert.Equal("Test", report.PlaylistName);
        Assert.Equal("rock.m3u8", report.SourceFile);
        Assert.Equal(2, vm.Queue.Count);
        Assert.Equal(@"D:\m\a.mp3", vm.Queue[0].FilePath);
        Assert.Equal(@"D:\m\b.flac", vm.Queue[1].FilePath);
    }

    [Fact]
    public async Task ImportPlaylistFileAsync_AllEntriesSkipped_LeavesQueueUntouched()
    {
        _fileDialog.OpenFilesAsync(Arg.Any<string>(), Arg.Any<bool>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { @"D:\lists\old.pls" }));
        _playlistFiles.ImportAsync(@"D:\lists\old.pls")
            .Returns(ImportResult("old", Array.Empty<string>(), missing: 3, unsupported: 2));
        var vm = CreateVm();

        var report = await vm.ImportPlaylistFileAsync();

        Assert.NotNull(report);
        Assert.Equal(0, report!.Imported);
        Assert.Null(report.PlaylistName);
        Assert.Equal(3, report.SkippedMissing);
        Assert.Equal(2, report.SkippedUnsupported);
        Assert.Equal(5, report.Skipped);
        Assert.Empty(vm.Queue);
    }

    [Fact]
    public async Task ImportPlaylistFileAsync_PresetPath_SkipsFileDialog()
    {
        _playlistFiles.ImportAsync(@"D:\drop\x.m3u")
            .Returns(ImportResult("x", new[] { @"D:\m\a.mp3" }));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => new Track(ci.ArgAt<string>(0), "a", null, null, null, null, null, null, TimeSpan.Zero, null));
        var vm = CreateVm();

        var report = await vm.ImportPlaylistFileAsync(@"D:\drop\x.m3u");

        Assert.Equal(1, report!.Imported);
        await _fileDialog.DidNotReceive().OpenFilesAsync(Arg.Any<string>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task ExportPlaylistFileAsync_EmptyQueue_ReturnsNullWithoutDialog()
    {
        var vm = CreateVm();

        var error = await vm.ExportPlaylistFileAsync();

        Assert.Null(error);
        await _fileDialog.DidNotReceive().SaveFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task ExportPlaylistFileAsync_SanitizesPlaylistNameForDefaultFileName()
    {
        var vm = CreateVm(name: @"My/List:1*");
        vm.Queue.Add(new Track(@"D:\m\a.mp3", "A", null, null, null, null, null, null, TimeSpan.Zero, null));
        _fileDialog.SaveFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.FromResult<string?>(null));

        await vm.ExportPlaylistFileAsync();

        await _fileDialog.Received(1).SaveFileAsync(PlaylistFileFormats.SaveFilter, "My_List_1_", ".m3u8");
    }

    [Fact]
    public async Task ExportPlaylistFileAsync_UserCancels_DoesNotCallService()
    {
        var vm = CreateVm();
        vm.Queue.Add(new Track(@"D:\m\a.mp3", "A", null, null, null, null, null, null, TimeSpan.Zero, null));
        _fileDialog.SaveFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.FromResult<string?>(null));

        var error = await vm.ExportPlaylistFileAsync();

        Assert.Null(error);
        await _playlistFiles.DidNotReceive().ExportAsync(Arg.Any<string>(), Arg.Any<System.Collections.Generic.IReadOnlyList<Track>>());
    }

    [Fact]
    public async Task ExportPlaylistFileAsync_ServiceThrows_ReturnsErrorText()
    {
        var vm = CreateVm();
        vm.Queue.Add(new Track(@"D:\m\a.mp3", "A", null, null, null, null, null, null, TimeSpan.Zero, null));
        _fileDialog.SaveFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.FromResult<string?>(@"D:\out\a.m3u8"));
        _playlistFiles.ExportAsync(@"D:\out\a.m3u8", Arg.Any<System.Collections.Generic.IReadOnlyList<Track>>())
            .Returns(Task.FromException(new System.IO.IOException("被占用")));

        var error = await vm.ExportPlaylistFileAsync();

        Assert.NotNull(error);
        Assert.Contains("被占用", error);
        Assert.StartsWith("导出失败：", error);
    }
}
