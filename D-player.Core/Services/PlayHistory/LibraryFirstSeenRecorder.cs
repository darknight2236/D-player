using System.IO;
using DPlayer.Models;

namespace DPlayer.Services.PlayHistory;

/// <summary>
/// 计算并记录曲库曲目的首次入库时间（<see cref="PlayHistoryEntry.FirstSeenUtc"/>），
/// 支持旧库升级首轮从物理音频文件或外部 .cue 文件时间戳回填，并在非空完整快照后锁定回填标志。
/// </summary>
internal static class LibraryFirstSeenRecorder
{
    private static readonly DateTime MinValidFileTimestampUtc = new(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static PlayHistoryDocument Record(
        PlayHistoryDocument current,
        IReadOnlyList<Track> libraryTracks,
        bool completeBackfillIfPending,
        DateTime nowUtc,
        out bool changed,
        Func<string, string>? normalizeKey = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(libraryTracks);

        var normalizer = normalizeKey ?? TrackLocator.NormalizeUpperKey;
        var entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase);
        var keysWithFirstSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (current.Entries is not null)
        {
            foreach (var (rawKey, entry) in current.Entries)
            {
                if (entry is null || string.IsNullOrWhiteSpace(rawKey))
                    continue;

                var key = normalizer(rawKey);
                entries[key] = entry;
                if (entry.FirstSeenUtc is not null)
                    keysWithFirstSeen.Add(key);
            }
        }

        var probed = ProbeMissingFirstSeenTimestamps(
            libraryTracks,
            keysWithFirstSeen,
            current.BackfillCompleted,
            nowUtc,
            normalizer);

        bool backfillCompleted = current.BackfillCompleted;
        changed = ApplyProbedTimestamps(
            entries,
            ref backfillCompleted,
            libraryTracks.Count,
            probed,
            completeBackfillIfPending);

        return new PlayHistoryDocument
        {
            SchemaVersion = current.SchemaVersion,
            BackfillCompleted = backfillCompleted,
            Entries = entries,
        };
    }

    public static Dictionary<string, DateTime> ProbeMissingFirstSeenTimestamps(
        IReadOnlyList<Track> libraryTracks,
        IReadOnlySet<string> keysWithFirstSeen,
        bool backfillCompleted,
        DateTime nowUtc,
        Func<string, string>? normalizeKey = null)
    {
        ArgumentNullException.ThrowIfNull(libraryTracks);
        ArgumentNullException.ThrowIfNull(keysWithFirstSeen);

        var normalizer = normalizeKey ?? TrackLocator.NormalizeUpperKey;
        var utcNow = EnsureUtc(nowUtc);
        var resolved = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, DateTime>? physicalTimestampCache = backfillCompleted
            ? null
            : new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var track = libraryTracks[i];
            if (track is null || string.IsNullOrWhiteSpace(track.FilePath))
                continue;

            string key;
            try
            {
                key = normalizer(track.FilePath);
            }
            catch
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(key)
                || keysWithFirstSeen.Contains(key)
                || resolved.ContainsKey(key))
            {
                continue;
            }

            if (backfillCompleted)
            {
                resolved[key] = utcNow;
                continue;
            }

            var physicalPath = TrackLocator.GetPhysicalPath(track.FilePath);
            if (!physicalTimestampCache!.TryGetValue(physicalPath, out var backfilledUtc))
            {
                backfilledUtc = ResolveBackfillTimestampUtc(physicalPath, utcNow);
                physicalTimestampCache[physicalPath] = backfilledUtc;
            }

            resolved[key] = backfilledUtc;
        }

        return resolved;
    }

    public static bool ApplyProbedTimestamps(
        Dictionary<string, PlayHistoryEntry> entries,
        ref bool backfillCompleted,
        int libraryTrackCount,
        IReadOnlyDictionary<string, DateTime> probedTimestamps,
        bool completeBackfillIfPending)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(probedTimestamps);

        bool changed = false;

        foreach (var (key, firstSeenUtc) in probedTimestamps)
        {
            if (entries.TryGetValue(key, out var existing))
            {
                if (existing.FirstSeenUtc is null)
                {
                    entries[key] = existing with { FirstSeenUtc = firstSeenUtc };
                    changed = true;
                }
            }
            else
            {
                entries[key] = new PlayHistoryEntry(
                    PlayCount: 0,
                    LastPlayedUtc: null,
                    FirstSeenUtc: firstSeenUtc);
                changed = true;
            }
        }

        if (!backfillCompleted && completeBackfillIfPending && libraryTrackCount > 0)
        {
            backfillCompleted = true;
            changed = true;
        }

        return changed;
    }

    private static DateTime ResolveBackfillTimestampUtc(string physicalPath, DateTime fallbackNowUtc)
    {
        if (string.IsNullOrWhiteSpace(physicalPath))
            return fallbackNowUtc;

        try
        {
            var info = new FileInfo(physicalPath);
            if (!info.Exists)
                return fallbackNowUtc;

            var creationUtc = EnsureUtc(info.CreationTimeUtc);
            if (IsValidFileTimestamp(creationUtc))
                return creationUtc;

            var lastWriteUtc = EnsureUtc(info.LastWriteTimeUtc);
            if (IsValidFileTimestamp(lastWriteUtc))
                return lastWriteUtc;

            return fallbackNowUtc;
        }
        catch
        {
            return fallbackNowUtc;
        }
    }

    private static bool IsValidFileTimestamp(DateTime utc) =>
        utc > DateTime.UnixEpoch && utc >= MinValidFileTimestampUtc;

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
