using System.IO;
using DPlayer.Models;

namespace DPlayer.Services.Cue;

/// <summary>
/// 进程内有界线程安全 CUE 解析与底层音频轻量头信息缓存（最多 512 条，按路径 + 大小 + 修改时间失效）。
/// </summary>
public sealed class CueSheetCache
{
    public const long MaxCueFileSizeBytes = 2L * 1024 * 1024;
    private const int MaxEntries = 512;

    public static CueSheetCache Default { get; } = new();

    private readonly Lock _gate = new();
    private readonly Dictionary<string, CachedEntry<CueSheet>> _sheets = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _sheetOrder = new();
    private readonly Dictionary<string, CachedEntry<AudioFileHeaderInfo>> _headers = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _headerOrder = new();

    public bool TryGetSheet(string cueFilePath, out CueSheet? sheet)
    {
        sheet = null;
        if (!AudioConstants.IsCueFile(cueFilePath)) return false;

        string normalized;
        FileInfo info;
        try
        {
            normalized = Path.GetFullPath(cueFilePath);
            info = new FileInfo(normalized);
        }
        catch
        {
            return false;
        }

        if (!info.Exists || info.Length <= 0 || info.Length > MaxCueFileSizeBytes)
        {
            RemoveSheet(normalized);
            return false;
        }

        var ticks = info.LastWriteTimeUtc.Ticks;
        var length = info.Length;

        lock (_gate)
        {
            if (_sheets.TryGetValue(normalized, out var cached)
                && cached.FileLength == length
                && cached.LastWriteTimeUtcTicks == ticks)
            {
                MoveToTail(_sheetOrder, cached.OrderNode);
                sheet = cached.Value;
                return true;
            }
        }

        CueSheet parsed;
        try
        {
            var bytes = File.ReadAllBytes(normalized);
            if (bytes.LongLength > MaxCueFileSizeBytes) return false;
            var content = CueEncodingDetector.Decode(bytes);
            parsed = CueSheetParser.Parse(normalized, content, ticks, length);
        }
        catch
        {
            return false;
        }

        lock (_gate)
        {
            PutEntry(_sheets, _sheetOrder, normalized, length, ticks, parsed);
        }

        sheet = parsed;
        return true;
    }

    public bool TryGetTrack(string virtualPath, out CueSheet? sheet, out CueTrackEntry? entry)
    {
        sheet = null;
        entry = null;

        if (!TrackLocator.TryParseCueTrack(virtualPath, out var cuePath, out var trackNumber))
            return false;

        if (!TryGetSheet(cuePath, out sheet) || sheet is null)
            return false;

        foreach (var candidate in sheet.Tracks)
        {
            if (candidate.TrackNumber == trackNumber)
            {
                entry = candidate;
                return true;
            }
        }

        return false;
    }

    public bool TrackExists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        if (TrackLocator.IsCueTrack(path))
        {
            return TryGetTrack(path, out _, out var entry)
                && entry is not null
                && AudioConstants.IsAudioFile(entry.AudioFilePath)
                && File.Exists(entry.AudioFilePath);
        }

        if (path.Contains(TrackLocator.Separator)) return false;
        return File.Exists(path);
    }

    public static bool Exists(string? path) => Default.TrackExists(path);

    public IReadOnlyList<string> ExpandCueFileForManualInput(string cueFilePath)
    {
        if (!TryGetSheet(cueFilePath, out var sheet) || sheet is null || sheet.Tracks.Count == 0)
            return [];

        if (sheet.IsMultiFileMirrorCue)
            return sheet.Tracks.Select(t => t.AudioFilePath).ToArray();

        return sheet.Tracks.Select(t => t.VirtualPath).ToArray();
    }

    public AudioFileHeaderInfo? TryGetAudioHeader(string audioFilePath, Func<string, AudioFileHeaderInfo?> loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        if (string.IsNullOrWhiteSpace(audioFilePath)) return null;

        string normalized;
        FileInfo info;
        try
        {
            normalized = Path.GetFullPath(audioFilePath);
            info = new FileInfo(normalized);
        }
        catch
        {
            return null;
        }

        if (!info.Exists) return null;

        var ticks = info.LastWriteTimeUtc.Ticks;
        var length = info.Length;

        lock (_gate)
        {
            if (_headers.TryGetValue(normalized, out var cached)
                && cached.FileLength == length
                && cached.LastWriteTimeUtcTicks == ticks)
            {
                MoveToTail(_headerOrder, cached.OrderNode);
                return cached.Value;
            }
        }

        var loaded = loader(normalized);
        if (loaded is null) return null;

        lock (_gate)
        {
            PutEntry(_headers, _headerOrder, normalized, length, ticks, loaded);
        }

        return loaded;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _sheets.Clear();
            _sheetOrder.Clear();
            _headers.Clear();
            _headerOrder.Clear();
        }
    }

    private void RemoveSheet(string normalized)
    {
        lock (_gate)
        {
            if (_sheets.Remove(normalized, out var removed))
                _sheetOrder.Remove(removed.OrderNode);
        }
    }

    private static void PutEntry<T>(
        Dictionary<string, CachedEntry<T>> map,
        LinkedList<string> order,
        string key,
        long fileLength,
        long lastWriteTicks,
        T value)
    {
        if (map.TryGetValue(key, out var existing))
        {
            order.Remove(existing.OrderNode);
            map.Remove(key);
        }

        while (map.Count >= MaxEntries && order.First is not null)
        {
            var oldestKey = order.First.Value;
            order.RemoveFirst();
            map.Remove(oldestKey);
        }

        var node = order.AddLast(key);
        map[key] = new CachedEntry<T>(fileLength, lastWriteTicks, value, node);
    }

    private static void MoveToTail(LinkedList<string> order, LinkedListNode<string> node)
    {
        if (order.Last == node) return;
        order.Remove(node);
        order.AddLast(node);
    }

    private sealed record CachedEntry<T>(
        long FileLength,
        long LastWriteTimeUtcTicks,
        T Value,
        LinkedListNode<string> OrderNode);
}
