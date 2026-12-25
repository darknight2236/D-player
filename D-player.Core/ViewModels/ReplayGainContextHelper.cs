using DPlayer.Models;

namespace DPlayer.ViewModels;

/// <summary>
/// ReplayGain 专辑上下文判定与手动扫描请求分组构建辅助。
/// </summary>
public static class ReplayGainContextHelper
{
    /// <summary>
    /// 判定队列中指定索引曲目是否应优先使用专辑增益（AlbumGain）。
    /// 随机播放或临时插队一律回退为单曲增益。
    /// </summary>
    public static bool ShouldPreferAlbumGain(
        IReadOnlyList<Track> queue,
        int index,
        bool shuffleEnabled,
        bool isUpNext,
        bool isLibraryPlayback)
    {
        if (shuffleEnabled || isUpNext)
            return false;

        if (queue is null || index < 0 || index >= queue.Count)
            return false;

        var track = queue[index];
        if (string.IsNullOrWhiteSpace(track.Album))
            return false;

        if (queue.Count == 1)
            return isLibraryPlayback;

        var targetAlbum = LibraryIdentity.AlbumOf(track);

        if (index > 0 && IsSameNamedAlbum(targetAlbum, queue[index - 1]))
            return true;

        if (index + 1 < queue.Count && IsSameNamedAlbum(targetAlbum, queue[index + 1]))
            return true;

        return false;
    }

    /// <summary>
    /// 按音乐库专辑构建扫描请求：未知专辑仅计算单曲增益，具名专辑（含单曲专辑）计算专辑增益。
    /// </summary>
    public static ReplayGainScanRequest BuildForAlbums(IEnumerable<LibraryAlbum> albums)
    {
        ArgumentNullException.ThrowIfNull(albums);

        var groups = new List<ReplayGainScanGroup>();
        foreach (var album in albums)
        {
            if (album is null || album.Tracks.Count == 0)
                continue;

            var paths = CollectDistinctPaths(album.Tracks);
            if (paths.Count == 0)
                continue;

            if (album.IsUnknown)
            {
                groups.Add(new ReplayGainScanGroup(
                    AlbumKey: null,
                    ComputeAlbumGain: false,
                    ForceRetryFailed: false,
                    FilePaths: paths));
            }
            else
            {
                groups.Add(new ReplayGainScanGroup(
                    AlbumKey: album.Title,
                    ComputeAlbumGain: true,
                    ForceRetryFailed: false,
                    FilePaths: paths));
            }
        }

        return new ReplayGainScanRequest(groups);
    }

    /// <summary>
    /// 判定在专辑详情页中所选曲目是否覆盖了一张多曲具名专辑的全部有效曲目。
    /// 未知专辑或单曲专辑返回 false，避免错误合并或覆盖单曲扫描语义。
    /// </summary>
    public static bool IsFullNamedAlbumSelection(
        LibraryAlbum? album,
        IReadOnlyList<Track> selectedTracks)
    {
        ArgumentNullException.ThrowIfNull(selectedTracks);

        if (album is null || album.IsUnknown || album.Tracks.Count < 2)
            return false;

        var albumPaths = CollectDistinctPaths(album.Tracks);
        if (albumPaths.Count < 2)
            return false;

        var selectedPaths = CollectDistinctPaths(selectedTracks);
        return CoversAllPaths(selectedPaths, albumPaths);
    }

    /// <summary>
    /// 判定在专辑详情页中所选曲目是否已覆盖当前专辑页面的全部有效曲目（不区分具名或未知专辑）。
    /// </summary>
    public static bool IsFullAlbumTrackSelection(
        LibraryAlbum? album,
        IReadOnlyList<Track> selectedTracks)
    {
        ArgumentNullException.ThrowIfNull(selectedTracks);

        if (album is null || album.Tracks.Count == 0)
            return false;

        var albumPaths = CollectDistinctPaths(album.Tracks);
        if (albumPaths.Count == 0)
            return false;

        var selectedPaths = CollectDistinctPaths(selectedTracks);
        return CoversAllPaths(selectedPaths, albumPaths);
    }

    /// <summary>
    /// 为专辑详情页中的单选/多选/全选曲目构建手动扫描请求：
    /// - 选中具名多曲专辑的全部曲目时，按完整专辑计算单曲与专辑增益；
    /// - 选中单曲、专辑子集或未知专辑曲目时，仅计算所选曲目的单曲增益（不写入不完整的专辑增益）。
    /// 用户显式点选的曲目始终允许重试历史失败项（ForceRetryFailed = true）。
    /// </summary>
    public static ReplayGainScanRequest BuildForAlbumSelection(
        LibraryAlbum album,
        IReadOnlyList<Track> selectedTracks)
    {
        ArgumentNullException.ThrowIfNull(album);
        ArgumentNullException.ThrowIfNull(selectedTracks);

        var selectedPaths = CollectDistinctPaths(selectedTracks);
        if (selectedPaths.Count == 0)
            return new ReplayGainScanRequest(Array.Empty<ReplayGainScanGroup>());

        var albumPaths = CollectDistinctPaths(album.Tracks);
        if (!album.IsUnknown && albumPaths.Count >= 2 && CoversAllPaths(selectedPaths, albumPaths))
        {
            return new ReplayGainScanRequest(
            [
                new ReplayGainScanGroup(
                    AlbumKey: album.Title,
                    ComputeAlbumGain: true,
                    ForceRetryFailed: true,
                    FilePaths: albumPaths)
            ]);
        }

        return new ReplayGainScanRequest(
        [
            new ReplayGainScanGroup(
                AlbumKey: null,
                ComputeAlbumGain: false,
                ForceRetryFailed: true,
                FilePaths: selectedPaths)
        ]);
    }

    /// <summary>
    /// 为单曲构建强制重扫请求（仅计算单曲增益，允许重试历史失败项）。
    /// </summary>
    public static ReplayGainScanRequest BuildForSingleTrack(Track track)
    {
        ArgumentNullException.ThrowIfNull(track);

        if (string.IsNullOrWhiteSpace(track.FilePath))
            return new ReplayGainScanRequest(Array.Empty<ReplayGainScanGroup>());

        return new ReplayGainScanRequest(
        [
            new ReplayGainScanGroup(
                AlbumKey: null,
                ComputeAlbumGain: false,
                ForceRetryFailed: true,
                FilePaths: [track.FilePath])
        ]);
    }

    /// <summary>
    /// 为任意曲目集合构建扫描请求：仅当同目录同名具名专辑曲目数至少 2 首时计算专辑增益，
    /// 其余单曲与空专辑曲目归入非专辑单曲扫描组。
    /// </summary>
    public static ReplayGainScanRequest BuildForTracks(IReadOnlyList<Track> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);

        var namedGroups = new Dictionary<LibraryAlbumKey, (List<string> Paths, HashSet<string> Seen)>(
            LibraryIdentity.AlbumComparer);
        var standalonePaths = new List<string>();
        var standaloneSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var track in tracks)
        {
            if (track is null || string.IsNullOrWhiteSpace(track.FilePath))
                continue;

            if (string.IsNullOrWhiteSpace(track.Album))
            {
                if (standaloneSeen.Add(track.FilePath))
                    standalonePaths.Add(track.FilePath);
                continue;
            }

            var key = LibraryIdentity.AlbumOf(track);
            if (!namedGroups.TryGetValue(key, out var bucket))
            {
                bucket = (new List<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                namedGroups[key] = bucket;
            }

            if (bucket.Seen.Add(track.FilePath))
                bucket.Paths.Add(track.FilePath);
        }

        var groups = new List<ReplayGainScanGroup>();
        foreach (var (key, bucket) in namedGroups)
        {
            if (bucket.Paths.Count >= 2)
            {
                groups.Add(new ReplayGainScanGroup(
                    AlbumKey: key.Album,
                    ComputeAlbumGain: true,
                    ForceRetryFailed: false,
                    FilePaths: bucket.Paths));
            }
            else if (bucket.Paths.Count == 1)
            {
                var path = bucket.Paths[0];
                if (standaloneSeen.Add(path))
                    standalonePaths.Add(path);
            }
        }

        if (standalonePaths.Count > 0)
        {
            groups.Add(new ReplayGainScanGroup(
                AlbumKey: null,
                ComputeAlbumGain: false,
                ForceRetryFailed: false,
                FilePaths: standalonePaths));
        }

        return new ReplayGainScanRequest(groups);
    }

    private static bool IsSameNamedAlbum(LibraryAlbumKey targetAlbum, Track neighbor)
    {
        if (string.IsNullOrWhiteSpace(neighbor.Album))
            return false;

        return LibraryIdentity.AlbumComparer.Equals(targetAlbum, LibraryIdentity.AlbumOf(neighbor));
    }

    private static bool CoversAllPaths(List<string> selectedPaths, List<string> albumPaths)
    {
        if (selectedPaths.Count < albumPaths.Count)
            return false;

        var selectedSet = new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase);
        foreach (var path in albumPaths)
        {
            if (!selectedSet.Contains(path))
                return false;
        }

        return true;
    }

    private static List<string> CollectDistinctPaths(IReadOnlyList<Track> tracks)
    {
        var paths = new List<string>(tracks.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var track in tracks)
        {
            if (track is null || string.IsNullOrWhiteSpace(track.FilePath))
                continue;

            if (seen.Add(track.FilePath))
                paths.Add(track.FilePath);
        }

        return paths;
    }
}
