using System;
using System.Collections.Generic;

namespace DPlayer.Models;

/// <summary>歌词文档类型。</summary>
public enum LyricsKind
{
    None,
    Synced,
    Unsynced,
}

/// <summary>歌词来源。</summary>
public enum LyricsSource
{
    None,
    SidecarLrc,
    EmbeddedTag,
}

/// <summary>单条不可变歌词行（可选时间戳与双语副行译文）。</summary>
public sealed record LyricLine(
    TimeSpan? Timestamp,
    string PrimaryText,
    string? SecondaryText = null)
{
    public bool HasSecondaryText => !string.IsNullOrEmpty(SecondaryText);
}

/// <summary>不可变歌词文档模型。</summary>
public sealed record LyricsDocument(
    LyricsKind Kind,
    LyricsSource Source,
    IReadOnlyList<LyricLine> Lines)
{
    public static LyricsDocument Empty { get; } =
        new(LyricsKind.None, LyricsSource.None, Array.Empty<LyricLine>());

    public bool HasLyrics => Kind != LyricsKind.None && Lines.Count > 0;

    /// <summary>
    /// 返回最后一个 Timestamp &lt;= position 的行索引；
    /// 非同步、空歌词或 position 早于首句时返回 -1。
    /// </summary>
    public int FindActiveLineIndex(TimeSpan position)
    {
        if (Kind != LyricsKind.Synced || Lines.Count == 0)
            return -1;

        int low = 0;
        int high = Lines.Count - 1;
        int result = -1;

        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            if (Lines[mid].Timestamp is { } ts && ts <= position)
            {
                result = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return result;
    }
}
