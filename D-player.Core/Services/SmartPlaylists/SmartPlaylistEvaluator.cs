using DPlayer.Models;

namespace DPlayer.Services.SmartPlaylists;

/// <summary>
/// Phase 43 智能歌单纯函数求值器：根据归一化规则、曲库曲目快照、播放历史快照与当前 UTC 时间筛选并稳定排序。
/// </summary>
public static class SmartPlaylistEvaluator
{
    public static IReadOnlyList<Track> Evaluate(
        SmartPlaylistRule rule,
        IReadOnlyList<Track> libraryTracks,
        IReadOnlyDictionary<string, PlayHistoryEntry> historyEntries,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(libraryTracks);
        ArgumentNullException.ThrowIfNull(historyEntries);

        var normalized = SmartPlaylistPresetCatalog.NormalizeRule(rule);
        if (libraryTracks.Count == 0)
            return Array.Empty<Track>();

        var fallbackLookup = BuildCaseInsensitiveFallbackIfNeeded(historyEntries);

        var evaluated = normalized.Preset switch
        {
            SmartPlaylistPreset.WholeLibrary => EvaluateWholeLibrary(libraryTracks),
            SmartPlaylistPreset.NeverPlayed => EvaluateNeverPlayed(libraryTracks, historyEntries, fallbackLookup),
            SmartPlaylistPreset.Played => EvaluatePlayed(libraryTracks, historyEntries, fallbackLookup, normalized.Parameter, nowUtc),
            SmartPlaylistPreset.MostPlayed => EvaluateMostPlayed(libraryTracks, historyEntries, fallbackLookup, normalized.Parameter!.Value),
            SmartPlaylistPreset.RecentlyAdded => EvaluateRecentlyAdded(libraryTracks, historyEntries, fallbackLookup, normalized.Parameter!.Value, nowUtc),
            SmartPlaylistPreset.NotPlayedFor => EvaluateNotPlayedFor(libraryTracks, historyEntries, fallbackLookup, normalized.Parameter!.Value, nowUtc),
            _ => EvaluateWholeLibrary(libraryTracks),
        };

        if (normalized.SortColumn is { } sortColumn && evaluated.Count > 1)
            return ApplyColumnSort(evaluated, sortColumn, normalized.SortDescending);

        return evaluated;
    }

    private static IReadOnlyList<Track> ApplyColumnSort(
        IReadOnlyList<Track> tracks,
        string column,
        bool descending)
    {
        return descending
            ? tracks.OrderByDescending(t => GetColumnSortKey(t, column)).ToList()
            : tracks.OrderBy(t => GetColumnSortKey(t, column)).ToList();
    }

    private static object? GetColumnSortKey(Track t, string column) => column switch
    {
        "TrackNumber" => t.TrackNumber ?? 0,
        "Title" => t.Title,
        "Artist" => t.Artist ?? "",
        "Album" => t.Album ?? "",
        "Duration" => t.Duration,
        _ => null,
    };

    private static IReadOnlyList<Track> EvaluateWholeLibrary(IReadOnlyList<Track> libraryTracks)
    {
        var result = new List<Track>(libraryTracks.Count);
        for (int i = 0; i < libraryTracks.Count; i++)
            result.Add(libraryTracks[i]);

        result.Sort(CanonicalTrackComparer.Instance);
        return result;
    }

    private static IReadOnlyList<Track> EvaluateNeverPlayed(
        IReadOnlyList<Track> libraryTracks,
        IReadOnlyDictionary<string, PlayHistoryEntry> historyEntries,
        Dictionary<string, PlayHistoryEntry>? fallbackLookup)
    {
        var result = new List<Track>();
        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var track = libraryTracks[i];
            var entry = LookupEntry(track.FilePath, historyEntries, fallbackLookup);
            if (entry is null || entry.PlayCount <= 0)
                result.Add(track);
        }

        result.Sort(CanonicalTrackComparer.Instance);
        return result;
    }

    private static IReadOnlyList<Track> EvaluatePlayed(
        IReadOnlyList<Track> libraryTracks,
        IReadOnlyDictionary<string, PlayHistoryEntry> historyEntries,
        Dictionary<string, PlayHistoryEntry>? fallbackLookup,
        int? windowDays,
        DateTime nowUtc)
    {
        DateTime? cutoffUtc = windowDays is int days ? nowUtc.AddDays(-days) : null;
        var matched = new List<(Track Track, DateTime LastPlayedKey)>();

        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var track = libraryTracks[i];
            var entry = LookupEntry(track.FilePath, historyEntries, fallbackLookup);
            if (entry is not { PlayCount: >= 1 })
                continue;

            if (cutoffUtc is DateTime cutoff)
            {
                if (entry.LastPlayedUtc is not DateTime lp || lp < cutoff)
                    continue;
            }

            matched.Add((track, entry.LastPlayedUtc ?? DateTime.MinValue));
        }

        matched.Sort(static (x, y) =>
        {
            int cmp = y.LastPlayedKey.CompareTo(x.LastPlayedKey);
            return cmp != 0 ? cmp : CanonicalTrackComparer.Instance.Compare(x.Track, y.Track);
        });

        return ExtractTracks(matched);
    }

    private static IReadOnlyList<Track> EvaluateMostPlayed(
        IReadOnlyList<Track> libraryTracks,
        IReadOnlyDictionary<string, PlayHistoryEntry> historyEntries,
        Dictionary<string, PlayHistoryEntry>? fallbackLookup,
        int limit)
    {
        var matched = new List<(Track Track, int PlayCount, DateTime LastPlayedKey)>();

        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var track = libraryTracks[i];
            var entry = LookupEntry(track.FilePath, historyEntries, fallbackLookup);
            if (entry is not { PlayCount: >= 1 })
                continue;

            matched.Add((track, entry.PlayCount, entry.LastPlayedUtc ?? DateTime.MinValue));
        }

        matched.Sort(static (x, y) =>
        {
            int cmp = y.PlayCount.CompareTo(x.PlayCount);
            if (cmp != 0) return cmp;

            cmp = y.LastPlayedKey.CompareTo(x.LastPlayedKey);
            return cmp != 0 ? cmp : CanonicalTrackComparer.Instance.Compare(x.Track, y.Track);
        });

        int take = Math.Min(limit, matched.Count);
        if (take <= 0)
            return Array.Empty<Track>();

        var result = new Track[take];
        for (int i = 0; i < take; i++)
            result[i] = matched[i].Track;
        return result;
    }

    private static IReadOnlyList<Track> EvaluateRecentlyAdded(
        IReadOnlyList<Track> libraryTracks,
        IReadOnlyDictionary<string, PlayHistoryEntry> historyEntries,
        Dictionary<string, PlayHistoryEntry>? fallbackLookup,
        int windowDays,
        DateTime nowUtc)
    {
        var cutoffUtc = nowUtc.AddDays(-windowDays);
        var matched = new List<(Track Track, DateTime FirstSeenUtc)>();

        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var track = libraryTracks[i];
            var entry = LookupEntry(track.FilePath, historyEntries, fallbackLookup);
            if (entry is { FirstSeenUtc: { } fs } && fs >= cutoffUtc)
                matched.Add((track, fs));
        }

        matched.Sort(static (x, y) =>
        {
            int cmp = y.FirstSeenUtc.CompareTo(x.FirstSeenUtc);
            return cmp != 0 ? cmp : CanonicalTrackComparer.Instance.Compare(x.Track, y.Track);
        });

        return ExtractTracks(matched);
    }

    private static IReadOnlyList<Track> EvaluateNotPlayedFor(
        IReadOnlyList<Track> libraryTracks,
        IReadOnlyDictionary<string, PlayHistoryEntry> historyEntries,
        Dictionary<string, PlayHistoryEntry>? fallbackLookup,
        int thresholdDays,
        DateTime nowUtc)
    {
        var cutoffUtc = nowUtc.AddDays(-thresholdDays);
        var matched = new List<(Track Track, DateTime LastPlayedUtc)>();

        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var track = libraryTracks[i];
            var entry = LookupEntry(track.FilePath, historyEntries, fallbackLookup);
            if (entry is { PlayCount: >= 1, LastPlayedUtc: { } lp } && lp < cutoffUtc)
                matched.Add((track, lp));
        }

        matched.Sort(static (x, y) =>
        {
            int cmp = x.LastPlayedUtc.CompareTo(y.LastPlayedUtc);
            return cmp != 0 ? cmp : CanonicalTrackComparer.Instance.Compare(x.Track, y.Track);
        });

        return ExtractTracks(matched);
    }

    private static IReadOnlyList<Track> ExtractTracks(List<(Track Track, DateTime SortKey)> items)
    {
        if (items.Count == 0)
            return Array.Empty<Track>();

        var result = new Track[items.Count];
        for (int i = 0; i < items.Count; i++)
            result[i] = items[i].Track;
        return result;
    }

    private static PlayHistoryEntry? LookupEntry(
        string filePath,
        IReadOnlyDictionary<string, PlayHistoryEntry> historyEntries,
        Dictionary<string, PlayHistoryEntry>? fallbackLookup)
    {
        if (historyEntries.Count == 0 || string.IsNullOrWhiteSpace(filePath))
            return null;

        var upperKey = TrackLocator.NormalizeUpperKey(filePath);
        if (historyEntries.TryGetValue(upperKey, out var entry))
            return entry;

        if (TrackLocator.TryNormalizeKey(filePath, out var normalizedKey)
            && historyEntries.TryGetValue(normalizedKey, out entry))
        {
            return entry;
        }

        if (historyEntries.TryGetValue(filePath, out entry))
            return entry;

        var rawUpper = filePath.ToUpperInvariant();
        if (!string.Equals(rawUpper, upperKey, StringComparison.Ordinal)
            && historyEntries.TryGetValue(rawUpper, out entry))
        {
            return entry;
        }

        if (fallbackLookup is not null)
        {
            if (fallbackLookup.TryGetValue(upperKey, out entry))
                return entry;
            if (fallbackLookup.TryGetValue(filePath, out entry))
                return entry;
        }

        return null;
    }

    private static Dictionary<string, PlayHistoryEntry>? BuildCaseInsensitiveFallbackIfNeeded(
        IReadOnlyDictionary<string, PlayHistoryEntry> historyEntries)
    {
        if (historyEntries.Count == 0)
            return null;

        if (historyEntries is Dictionary<string, PlayHistoryEntry> dict
            && dict.Comparer.Equals(StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        bool needsFallback = false;
        foreach (var key in historyEntries.Keys)
        {
            int pipeIndex = -1;
            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                if (char.IsLower(c) || c == '/')
                {
                    needsFallback = true;
                    break;
                }

                if (c == TrackLocator.Separator)
                    pipeIndex = i;
            }

            if (!needsFallback && pipeIndex >= 0 && key.Length - pipeIndex - 1 != 2)
                needsFallback = true;

            if (needsFallback)
                break;
        }

        if (!needsFallback)
            return null;

        var fallback = new Dictionary<string, PlayHistoryEntry>(historyEntries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in historyEntries)
        {
            fallback.TryAdd(TrackLocator.NormalizeUpperKey(kvp.Key), kvp.Value);
            fallback.TryAdd(kvp.Key, kvp.Value);
        }

        return fallback;
    }

    private sealed class CanonicalTrackComparer : IComparer<Track>
    {
        public static readonly CanonicalTrackComparer Instance = new();

        public int Compare(Track? x, Track? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return 1;
            if (y is null) return -1;

            int cmp = CompareOptionalText(x.Artist, y.Artist);
            if (cmp != 0) return cmp;

            cmp = CompareOptionalText(x.Album, y.Album);
            if (cmp != 0) return cmp;

            int xDisc = x.DiscNumber is > 0 ? x.DiscNumber.Value : int.MaxValue;
            int yDisc = y.DiscNumber is > 0 ? y.DiscNumber.Value : int.MaxValue;
            cmp = xDisc.CompareTo(yDisc);
            if (cmp != 0) return cmp;

            int xTrack = x.TrackNumber is > 0 ? x.TrackNumber.Value : int.MaxValue;
            int yTrack = y.TrackNumber is > 0 ? y.TrackNumber.Value : int.MaxValue;
            cmp = xTrack.CompareTo(yTrack);
            if (cmp != 0) return cmp;

            cmp = StringComparer.OrdinalIgnoreCase.Compare(
                TrackLocator.NormalizeUpperKey(x.FilePath),
                TrackLocator.NormalizeUpperKey(y.FilePath));
            return cmp != 0
                ? cmp
                : StringComparer.OrdinalIgnoreCase.Compare(x.FilePath, y.FilePath);
        }

        private static int CompareOptionalText(string? left, string? right)
        {
            var a = left?.Trim();
            var b = right?.Trim();
            bool aHas = !string.IsNullOrEmpty(a);
            bool bHas = !string.IsNullOrEmpty(b);
            if (aHas != bHas)
                return aHas ? -1 : 1;
            if (!aHas)
                return 0;

            int cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a, b);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a, b);
        }
    }
}
