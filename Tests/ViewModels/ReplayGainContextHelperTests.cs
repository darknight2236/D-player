using DPlayer.Models;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class ReplayGainContextHelperTests
{
    private static Track MakeTrack(string path, string? album, string title = "Song")
        => new(path, title, "Artist", album, null, 2024, 44100, null, TimeSpan.FromMinutes(3), 1);

    [Fact]
    public void ShouldPreferAlbumGain_CoversShuffleUpNextEmptyAlbumNeighborAndSingleLibraryAlbum()
    {
        var a1 = MakeTrack(@"C:\Music\AlbumA\01.flac", "Album A");
        var a2 = MakeTrack(@"C:\Music\AlbumA\02.flac", "Album A");
        var b1 = MakeTrack(@"C:\Music\AlbumB\01.flac", "Album B");
        var blank = MakeTrack(@"C:\Music\AlbumA\03.flac", "   ");
        var otherDirSameName = MakeTrack(@"C:\Music\OtherDir\01.flac", "Album A");

        var queue = new[] { a1, a2, b1, blank, otherDirSameName };

        // Shuffle / UpNext 永远回退单曲增益
        Assert.False(ReplayGainContextHelper.ShouldPreferAlbumGain(queue, 0, shuffleEnabled: true, isUpNext: false, isLibraryPlayback: false));
        Assert.False(ReplayGainContextHelper.ShouldPreferAlbumGain(queue, 0, shuffleEnabled: false, isUpNext: true, isLibraryPlayback: true));

        // 越界
        Assert.False(ReplayGainContextHelper.ShouldPreferAlbumGain(queue, -1, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: true));
        Assert.False(ReplayGainContextHelper.ShouldPreferAlbumGain(queue, queue.Length, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: true));

        // 相邻同目录同名专辑 → true
        Assert.True(ReplayGainContextHelper.ShouldPreferAlbumGain(queue, 0, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: false));
        Assert.True(ReplayGainContextHelper.ShouldPreferAlbumGain(queue, 1, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: false));

        // 孤立专辑、空专辑、不同目录同名专辑 → false
        Assert.False(ReplayGainContextHelper.ShouldPreferAlbumGain(queue, 2, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: false));
        Assert.False(ReplayGainContextHelper.ShouldPreferAlbumGain(queue, 3, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: false));
        Assert.False(ReplayGainContextHelper.ShouldPreferAlbumGain(queue, 4, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: false));

        // 单曲队列：库播放且具名专辑 → true；普通歌单单曲 → false；空专辑单曲 → false
        Assert.True(ReplayGainContextHelper.ShouldPreferAlbumGain([a1], 0, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: true));
        Assert.False(ReplayGainContextHelper.ShouldPreferAlbumGain([a1], 0, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: false));
        Assert.False(ReplayGainContextHelper.ShouldPreferAlbumGain([blank], 0, shuffleEnabled: false, isUpNext: false, isLibraryPlayback: true));
    }

    [Fact]
    public void BuildForAlbums_UnknownAlbumUsesTrackOnly_NamedSingleAndMultiTrackComputeAlbum()
    {
        var unknown1 = MakeTrack(@"C:\Music\Unknown\01.mp3", null);
        var unknown2 = MakeTrack(@"C:\Music\Unknown\02.mp3", "");
        var single = MakeTrack(@"C:\Music\Single\01.flac", "My Single");
        var multi1 = MakeTrack(@"C:\Music\LP\01.flac", "LP");
        var multi2 = MakeTrack(@"C:\Music\LP\02.flac", "LP");

        var unknownAlbum = new LibraryAlbum("未知专辑", "未知艺术家", isUnknown: true, year: null, [unknown1, unknown2]);
        var emptyAlbum = new LibraryAlbum("Empty", "Artist", isUnknown: false, year: 2024, []);
        var singleAlbum = new LibraryAlbum("My Single", "Artist", isUnknown: false, year: 2024, [single]);
        var multiAlbum = new LibraryAlbum("LP", "Artist", isUnknown: false, year: 2024, [multi1, multi2]);

        var request = ReplayGainContextHelper.BuildForAlbums([unknownAlbum, emptyAlbum, singleAlbum, multiAlbum]);

        Assert.Equal(3, request.Groups.Count);

        var unknownGroup = request.Groups[0];
        Assert.False(unknownGroup.ComputeAlbumGain);
        Assert.False(unknownGroup.ForceRetryFailed);
        Assert.Equal(new[] { unknown1.FilePath, unknown2.FilePath }, unknownGroup.FilePaths);

        var singleGroup = request.Groups[1];
        Assert.Equal("My Single", singleGroup.AlbumKey);
        Assert.True(singleGroup.ComputeAlbumGain);
        Assert.False(singleGroup.ForceRetryFailed);
        Assert.Equal(new[] { single.FilePath }, singleGroup.FilePaths);

        var multiGroup = request.Groups[2];
        Assert.Equal("LP", multiGroup.AlbumKey);
        Assert.True(multiGroup.ComputeAlbumGain);
        Assert.False(multiGroup.ForceRetryFailed);
        Assert.Equal(new[] { multi1.FilePath, multi2.FilePath }, multiGroup.FilePaths);

        var singleTrackReq = ReplayGainContextHelper.BuildForSingleTrack(single);
        var retryGroup = Assert.Single(singleTrackReq.Groups);
        Assert.Null(retryGroup.AlbumKey);
        Assert.False(retryGroup.ComputeAlbumGain);
        Assert.True(retryGroup.ForceRetryFailed);
        Assert.Equal(new[] { single.FilePath }, retryGroup.FilePaths);
    }

    [Fact]
    public void BuildForTracks_GroupsNamedAlbumsWithAtLeastTwoTracks_KeepsSingleSelectionTrackOnly()
    {
        var disc1 = MakeTrack(@"C:\Music\Box\Disc 1\01.flac", "Box Set (Disc 1)");
        var disc2 = MakeTrack(@"C:\Music\Box\Disc 2\02.flac", "Box Set (Disc 2)");
        var soloNamed = MakeTrack(@"C:\Music\Solo\01.flac", "Solo Album");
        var blank = MakeTrack(@"C:\Music\Loose\01.mp3", " ");
        var duplicateDisc1 = MakeTrack(@"C:\Music\Box\Disc 1\01.flac", "Box Set (Disc 1)");
        var soloDup = MakeTrack(@"C:\Music\Solo\01.flac", "Solo Album");

        var request = ReplayGainContextHelper.BuildForTracks(
            [disc1, soloNamed, blank, disc2, duplicateDisc1, soloDup]);

        var albumGroup = Assert.Single(request.Groups, g => g.ComputeAlbumGain);
        Assert.Equal("Box Set", albumGroup.AlbumKey);
        Assert.False(albumGroup.ForceRetryFailed);
        Assert.Equal(new[] { disc1.FilePath, disc2.FilePath }, albumGroup.FilePaths);

        var trackOnlyGroup = Assert.Single(request.Groups, g => !g.ComputeAlbumGain);
        Assert.Null(trackOnlyGroup.AlbumKey);
        Assert.False(trackOnlyGroup.ForceRetryFailed);
        Assert.Equal(new[] { blank.FilePath, soloNamed.FilePath }, trackOnlyGroup.FilePaths);
    }

    [Fact]
    public void BuildForAlbumSelection_FullNamedAlbumComputesAlbumGain_SubsetAndUnknownStayTrackOnly()
    {
        var d1 = MakeTrack(@"C:\Music\Box\Disc 1\01.flac", "Box Set (Disc 1)", "T1");
        var d2 = MakeTrack(@"C:\Music\Box\Disc 1\02.flac", "Box Set (Disc 1)", "T2");
        var d3 = MakeTrack(@"C:\Music\Box\Disc 2\01.flac", "Box Set (Disc 2)", "T3");
        var album = new LibraryAlbum("Box Set", "Artist", isUnknown: false, year: 2024, [d1, d2, d3]);

        // 1) 选中部分多首曲目 → 仅计算单曲增益（保留 ForceRetryFailed=true，避免用部分曲目污染专辑增益）
        Assert.False(ReplayGainContextHelper.IsFullNamedAlbumSelection(album, [d1, d2]));
        Assert.False(ReplayGainContextHelper.IsFullAlbumTrackSelection(album, [d1, d2]));
        var subsetReq = ReplayGainContextHelper.BuildForAlbumSelection(album, [d1, d2]);
        var subsetGroup = Assert.Single(subsetReq.Groups);
        Assert.Null(subsetGroup.AlbumKey);
        Assert.False(subsetGroup.ComputeAlbumGain);
        Assert.True(subsetGroup.ForceRetryFailed);
        Assert.Equal(new[] { d1.FilePath, d2.FilePath }, subsetGroup.FilePaths);

        // 2) 选中整张具名多碟专辑的全部曲目（哪怕选择顺序乱序）→ 按完整专辑顺序计算单曲+专辑增益
        Assert.True(ReplayGainContextHelper.IsFullNamedAlbumSelection(album, [d3, d1, d2]));
        Assert.True(ReplayGainContextHelper.IsFullAlbumTrackSelection(album, [d3, d1, d2]));
        var fullReq = ReplayGainContextHelper.BuildForAlbumSelection(album, [d3, d1, d2]);
        var fullGroup = Assert.Single(fullReq.Groups);
        Assert.Equal("Box Set", fullGroup.AlbumKey);
        Assert.True(fullGroup.ComputeAlbumGain);
        Assert.True(fullGroup.ForceRetryFailed);
        Assert.Equal(new[] { d1.FilePath, d2.FilePath, d3.FilePath }, fullGroup.FilePaths);

        // 3) 未知专辑即使全选所有曲目 → 依然只计算单曲增益，不合并为专辑增益
        var u1 = MakeTrack(@"C:\Music\Loose\01.mp3", null, "U1");
        var u2 = MakeTrack(@"C:\Music\Loose\02.mp3", "", "U2");
        var unknownAlbum = new LibraryAlbum("未知专辑", "未知艺术家", isUnknown: true, year: null, [u1, u2]);
        Assert.False(ReplayGainContextHelper.IsFullNamedAlbumSelection(unknownAlbum, [u1, u2]));
        Assert.True(ReplayGainContextHelper.IsFullAlbumTrackSelection(unknownAlbum, [u1, u2]));
        var unknownReq = ReplayGainContextHelper.BuildForAlbumSelection(unknownAlbum, [u1, u2]);
        var unknownGroup = Assert.Single(unknownReq.Groups);
        Assert.Null(unknownGroup.AlbumKey);
        Assert.False(unknownGroup.ComputeAlbumGain);
        Assert.True(unknownGroup.ForceRetryFailed);
        Assert.Equal(new[] { u1.FilePath, u2.FilePath }, unknownGroup.FilePaths);

        // 4) 单曲具名专辑仅选该曲目 → IsFullNamedAlbumSelection=false，走单曲扫描
        var singleTrack = MakeTrack(@"C:\Music\Single\01.flac", "My Single", "S1");
        var singleAlbum = new LibraryAlbum("My Single", "Artist", isUnknown: false, year: 2024, [singleTrack]);
        Assert.False(ReplayGainContextHelper.IsFullNamedAlbumSelection(singleAlbum, [singleTrack]));
        Assert.True(ReplayGainContextHelper.IsFullAlbumTrackSelection(singleAlbum, [singleTrack]));
        var singleReq = ReplayGainContextHelper.BuildForAlbumSelection(singleAlbum, [singleTrack]);
        var singleGroup = Assert.Single(singleReq.Groups);
        Assert.False(singleGroup.ComputeAlbumGain);
        Assert.True(singleGroup.ForceRetryFailed);
        Assert.Equal(new[] { singleTrack.FilePath }, singleGroup.FilePaths);

        // 5) 空选择 → 返回空请求
        var emptyReq = ReplayGainContextHelper.BuildForAlbumSelection(album, []);
        Assert.Empty(emptyReq.Groups);
    }
}
