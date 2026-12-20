using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using ATL;
using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>纯函数歌词解析器：支持 LRC / 增强 LRC / 纯文本与 ATL 内嵌 LyricsInfo。</summary>
public static partial class LyricsParser
{
    private static readonly HashSet<string> MetadataKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ti", "ar", "al", "by", "re", "ve",
        "length", "tool", "id", "hash", "sign", "total", "offset",
    };

    [GeneratedRegex(@"^\[(\d{1,3}):([0-5]\d)(?:[.:](\d{1,3}))?\]", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingTimestampRegex();

    [GeneratedRegex(@"^\s*\[offset\s*:\s*([+-]?\d+)\s*\]\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OffsetLineRegex();

    [GeneratedRegex(@"^\s*\[([a-zA-Z]+)\s*:.*\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex MetadataLineRegex();

    [GeneratedRegex(@"<\d{1,3}:\d{2}(?:[.:]\d{1,3})?>", RegexOptions.CultureInvariant)]
    private static partial Regex EnhancedWordTimestampRegex();

    public static LyricsDocument ParseLrcOrPlainText(string rawText, LyricsSource source)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return LyricsDocument.Empty;

        var normalized = rawText[0] == '\uFEFF' ? rawText[1..] : rawText;
        var lines = normalized.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);

        var timedEntries = new List<(TimeSpan Raw, string Text)>();
        var plainLines = new List<LyricLine>();
        int offsetMs = 0;

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimStart();
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var offsetMatch = OffsetLineRegex().Match(line);
            if (offsetMatch.Success)
            {
                if (int.TryParse(offsetMatch.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedOffset))
                    offsetMs = parsedOffset;
                continue;
            }

            var timestamps = new List<TimeSpan>();
            var cursor = 0;
            while (cursor < line.Length)
            {
                var match = LeadingTimestampRegex().Match(line[cursor..]);
                if (!match.Success)
                    break;

                if (TryBuildTimestamp(match, out var ts))
                {
                    timestamps.Add(ts);
                    cursor += match.Length;
                }
                else
                {
                    break;
                }
            }

            if (timestamps.Count > 0)
            {
                var cleanedText = CleanLyricText(line[cursor..]);
                if (cleanedText.Length == 0)
                    continue;

                foreach (var ts in timestamps)
                    timedEntries.Add((ts, cleanedText));
                continue;
            }

            if (IsMetadataLine(line))
                continue;

            var plainText = CleanLyricText(line);
            if (plainText.Length > 0)
                plainLines.Add(new LyricLine(null, plainText));
        }

        if (timedEntries.Count > 0)
            return BuildSyncedDocument(timedEntries, offsetMs, source);

        if (plainLines.Count > 0)
            return new LyricsDocument(LyricsKind.Unsynced, source, plainLines);

        return LyricsDocument.Empty;
    }

    public static LyricsDocument ParseEmbedded(IList<LyricsInfo>? entries)
    {
        if (entries is null || entries.Count == 0)
            return LyricsDocument.Empty;

        LyricsDocument? best = null;
        int bestRank = int.MaxValue;

        foreach (var entry in entries)
        {
            if (entry is null)
                continue;

            if (entry.ContentType is not (LyricsInfo.LyricsType.LYRICS or LyricsInfo.LyricsType.OTHER))
                continue;

            int typeScore = entry.ContentType == LyricsInfo.LyricsType.LYRICS ? 0 : 2;
            LyricsDocument candidate;

            if (entry.SynchronizedLyrics is { Count: > 0 } synced)
            {
                int offsetMs = ReadEmbeddedOffsetMs(entry.Metadata);
                var rawEntries = new List<(TimeSpan Raw, string Text)>(synced.Count);
                foreach (var phrase in synced)
                {
                    if (phrase is null || phrase.TimestampStart < 0)
                        continue;

                    var cleaned = CleanLyricText(phrase.Text ?? string.Empty);
                    if (cleaned.Length == 0)
                        continue;

                    rawEntries.Add((TimeSpan.FromMilliseconds(phrase.TimestampStart), cleaned));
                }

                candidate = BuildSyncedDocument(rawEntries, offsetMs, LyricsSource.EmbeddedTag);
            }
            else if (!string.IsNullOrWhiteSpace(entry.UnsynchronizedLyrics))
            {
                candidate = ParseLrcOrPlainText(entry.UnsynchronizedLyrics, LyricsSource.EmbeddedTag);
            }
            else
            {
                continue;
            }

            if (!candidate.HasLyrics)
                continue;

            int kindScore = candidate.Kind == LyricsKind.Synced ? 0 : 1;
            int rank = typeScore + kindScore;
            if (rank < bestRank)
            {
                best = candidate;
                bestRank = rank;
                if (bestRank == 0)
                    break;
            }
        }

        return best ?? LyricsDocument.Empty;
    }

    private static LyricsDocument BuildSyncedDocument(
        List<(TimeSpan Raw, string Text)> entries,
        int offsetMs,
        LyricsSource source)
    {
        if (entries.Count == 0)
            return LyricsDocument.Empty;

        var offset = TimeSpan.FromMilliseconds(offsetMs);
        var shifted = new List<(TimeSpan Effective, string Text)>(entries.Count);
        foreach (var (raw, text) in entries)
        {
            var effective = raw - offset;
            if (effective < TimeSpan.Zero)
                effective = TimeSpan.Zero;
            shifted.Add((effective, text));
        }

        var ordered = shifted.OrderBy(item => item.Effective).ToList();
        var merged = new List<LyricLine>();

        int i = 0;
        while (i < ordered.Count)
        {
            var ts = ordered[i].Effective;
            var groupTexts = new List<string>();
            while (i < ordered.Count && ordered[i].Effective == ts)
            {
                var candidate = ordered[i].Text;
                if (!string.Equals(candidate, "//", StringComparison.Ordinal) &&
                    !groupTexts.Contains(candidate, StringComparer.Ordinal))
                {
                    groupTexts.Add(candidate);
                }
                i++;
            }

            if (groupTexts.Count == 0)
                continue;

            var primary = groupTexts[0];
            var secondary = groupTexts.Count > 1
                ? string.Join('\n', groupTexts.Skip(1))
                : null;
            merged.Add(new LyricLine(ts, primary, secondary));
        }

        return merged.Count > 0
            ? new LyricsDocument(LyricsKind.Synced, source, merged)
            : LyricsDocument.Empty;
    }

    private static bool TryBuildTimestamp(Match match, out TimeSpan result)
    {
        result = default;
        if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
            !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        int milliseconds = 0;
        var fraction = match.Groups[3].Value;
        if (fraction.Length > 0)
        {
            if (!int.TryParse(fraction, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedFrac))
                return false;

            milliseconds = fraction.Length switch
            {
                1 => parsedFrac * 100,
                2 => parsedFrac * 10,
                _ => parsedFrac,
            };
        }

        result = TimeSpan.FromMinutes(minutes)
            + TimeSpan.FromSeconds(seconds)
            + TimeSpan.FromMilliseconds(milliseconds);
        return true;
    }

    private static bool IsMetadataLine(string line)
    {
        var match = MetadataLineRegex().Match(line);
        return match.Success && MetadataKeys.Contains(match.Groups[1].Value);
    }

    private static string CleanLyricText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        return EnhancedWordTimestampRegex().Replace(text, string.Empty).Trim();
    }

    private static int ReadEmbeddedOffsetMs(IDictionary<string, string>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
            return 0;

        foreach (var pair in metadata)
        {
            if (string.Equals(pair.Key, "offset", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(pair.Value?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        return 0;
    }
}
