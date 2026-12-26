using System.Buffers;
using System.IO;
using System.Linq;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Cue;
using DPlayer.Services.PlaylistFiles;

namespace DPlayer.ViewModels;

/// <summary>
/// 歌单 I/O 编排协作者：文件/文件夹/外部拖拽入队、播放列表导入导出与断点续播封面补齐。
/// 不持有播放令牌、Shuffle 历史或 Gapless 状态。
/// </summary>
internal sealed class PlaylistTransferCoordinator
{
    private static readonly SearchValues<char> InvalidFileNameChars =
        SearchValues.Create(Path.GetInvalidFileNameChars());

    private readonly IFileDialogService _fileDialog;
    private readonly ITrackMetadataReader _metadataReader;
    private readonly IPlaylistFileService _playlistFiles;

    internal PlaylistTransferCoordinator(
        IFileDialogService fileDialog,
        ITrackMetadataReader metadataReader,
        IPlaylistFileService playlistFiles)
    {
        ArgumentNullException.ThrowIfNull(fileDialog);
        ArgumentNullException.ThrowIfNull(metadataReader);
        ArgumentNullException.ThrowIfNull(playlistFiles);
        _fileDialog = fileDialog;
        _metadataReader = metadataReader;
        _playlistFiles = playlistFiles;
    }

    /// <summary>断点续播装载前补齐封面，仅合并封面并同步替换队列中的同一项。</summary>
    internal async Task<Track> EnsureAlbumArtAsync(
        IList<Track> queue,
        Track track,
        Action<Action>? runWithSuppressedRefresh = null)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(track);

        if (track.AlbumArt is { Length: > 0 })
            return track;

        var meta = await _metadataReader.ReadAsync(track.FilePath).ConfigureAwait(true);
        var updated = GaplessTrackMetadataHelper.MergeAlbumArt(track, meta);
        if (ReferenceEquals(updated, track))
            return track;

        int index = PlaylistQueueEditor.FindTrackIndexByReference(queue, track);
        if (index < 0)
            index = queue.IndexOf(track);

        if (index >= 0)
        {
            if (runWithSuppressedRefresh is not null)
                runWithSuppressedRefresh(() => queue[index] = updated);
            else
                queue[index] = updated;
        }

        return updated;
    }

    internal async Task AddToQueueAsync(IList<Track> queue)
    {
        var files = await _fileDialog.OpenFilesAsync(
            AudioConstants.FileDialogFilter,
            multiselect: true);
        if (files.Count == 0)
            return;

        foreach (var path in ExpandManualInputPaths(files))
        {
            var track = await _metadataReader.ReadAsync(path);
            queue.Add(track);
        }
    }

    internal async Task ImportFolderToCurrentAsync(IList<Track> queue)
    {
        var folder = await _fileDialog.OpenFolderAsync();
        if (folder is null)
            return;

        string[] files;
        try { files = Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories); }
        catch { return; }

        var expanded = CueDirectoryExpander.Expand(
            files.Where(AudioConstants.IsSupportedInputFile));

        foreach (var path in expanded)
        {
            try
            {
                var track = await _metadataReader.ReadAsync(path);
                queue.Add(track);
            }
            catch { /* 跳过损坏文件 */ }
        }
    }

    /// <summary>外部拖入或播放列表导入的已过滤路径入队（不再二次过滤音频后缀，但会展开 .cue）。</summary>
    internal async Task DropExternalFilesAsync(IList<Track> queue, IReadOnlyList<string> paths)
    {
        if (paths is null || paths.Count == 0)
            return;

        foreach (var path in ExpandManualInputPaths(paths))
        {
            var track = await _metadataReader.ReadAsync(path);
            queue.Add(track);
        }
    }

    private static IEnumerable<string> ExpandManualInputPaths(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (AudioConstants.IsCueFile(path))
            {
                foreach (var expanded in CueSheetCache.Default.ExpandCueFileForManualInput(path))
                    yield return expanded;
                continue;
            }

            yield return path;
        }
    }

    internal async Task<PlaylistImportReport?> ImportPlaylistFileAsync(
        IList<Track> queue,
        string playlistName,
        string? presetPath = null)
    {
        var path = presetPath ?? (await _fileDialog.OpenFilesAsync(PlaylistFileFormats.OpenFilter)).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var sourceFile = Path.GetFileName(path);
        // ConfigureAwait(true)：Queue 必须在 UI 线程改（WPF CollectionView 要求）
        var result = await _playlistFiles.ImportAsync(path).ConfigureAwait(true);

        if (result.AcceptedPaths.Count == 0)
        {
            return new PlaylistImportReport(
                sourceFile,
                null,
                false,
                0,
                result.SkippedMissing,
                result.SkippedUnsupported,
                result.TotalEntries);
        }

        await DropExternalFilesAsync(queue, result.AcceptedPaths).ConfigureAwait(true);

        return new PlaylistImportReport(
            sourceFile,
            playlistName,
            false,
            result.AcceptedPaths.Count,
            result.SkippedMissing,
            result.SkippedUnsupported,
            result.TotalEntries);
    }

    internal async Task<string?> ExportPlaylistFileAsync(IReadOnlyList<Track> queue, string playlistName)
    {
        if (queue.Count == 0)
            return null;

        var dest = await _fileDialog.SaveFileAsync(
            PlaylistFileFormats.SaveFilter,
            SanitizeFileName(playlistName),
            ".m3u8");
        if (string.IsNullOrWhiteSpace(dest))
            return null;

        try
        {
            await _playlistFiles.ExportAsync(dest, queue.ToArray()).ConfigureAwait(true);
            return null;
        }
        catch (Exception ex)
        {
            return $"导出失败：{ex.Message}";
        }
    }

    /// <summary>歌单名 → 合法文件名（非法字符替换为 '_'）。空名退化为 "playlist"。</summary>
    internal static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "playlist";

        var chars = name.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (InvalidFileNameChars.Contains(chars[i]))
                chars[i] = '_';
        }
        return new string(chars);
    }
}
