using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services.Cue;
using DPlayer.Services.PlaylistFiles;

namespace DPlayer.Services;

/// <summary>
/// 纯本地歌词加载实现：同目录外部 .lrc → 自定义 <c>LyricsFolders</c>（精确同名 / 艺术家-曲名 /
/// 曲名-艺术家 / 曲名，复用 <see cref="PlaylistFileEncoding.Decode"/> 编码探测，限额 2 MB）
/// 优先于音频内嵌标签（ATL.Track.Lyrics）；全程离 UI 线程且零抛 IO/解析异常。
/// </summary>
public sealed partial class LyricsService : ILyricsService
{
    private const long MaxSidecarBytes = 2L * 1024L * 1024L;
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    private readonly ISettingsPersistence? _settingsPersistence;
    private readonly CueSheetCache _cueCache;

    [GeneratedRegex(@"[\s\u3000]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex RepeatedWhitespaceRegex();

    public LyricsService(ISettingsPersistence? settingsPersistence = null)
        : this(settingsPersistence, CueSheetCache.Default)
    {
    }

    internal LyricsService(ISettingsPersistence? settingsPersistence, CueSheetCache cueCache)
    {
        ArgumentNullException.ThrowIfNull(cueCache);
        _settingsPersistence = settingsPersistence;
        _cueCache = cueCache;
    }

    public Task<LyricsDocument> LoadAsync(string audioFilePath, CancellationToken ct = default)
        => Task.Run(() => LoadCoreAsync(audioFilePath, ct), ct);

    private async Task<LyricsDocument> LoadCoreAsync(string audioFilePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(audioFilePath))
            return LyricsDocument.Empty;

        if (TrackLocator.TryParseCueTrack(audioFilePath, out _, out _))
            return await LoadCueTrackLyricsAsync(audioFilePath, ct).ConfigureAwait(false);

        // 优先级 1：同目录精确同名 <audioStem>.lrc（快路径，无需打开 ATL 或读配置）
        var exactPath = Path.ChangeExtension(audioFilePath, ".lrc");
        var exactSidecar = TryLoadSidecarFile(exactPath, audioFilePath, ct);
        if (exactSidecar.HasLyrics)
            return exactSidecar;

        ct.ThrowIfCancellationRequested();
        if (!File.Exists(audioFilePath))
            return LyricsDocument.Empty;

        // 只打开一次 ATL.Track，同时用于候选文件名标签与末尾内嵌歌词回落
        var atlTrack = TryOpenAtlTrack(audioFilePath, ct);
        var audioDirectory = Path.GetDirectoryName(audioFilePath);
        var exactStem = Path.GetFileNameWithoutExtension(audioFilePath);

        // 优先级 2：同目录按元数据匹配（艺术家-曲名 / 曲名-艺术家 / 曲名）
        if (atlTrack is not null && !string.IsNullOrWhiteSpace(audioDirectory))
        {
            var sameDirCandidates = BuildCandidatePaths(
                audioDirectory,
                exactStem,
                atlTrack.Title,
                atlTrack.Artist,
                includeExactStem: false);
            var matched = TryLoadFirstValid(sameDirCandidates, audioFilePath, ct);
            if (matched.HasLyrics)
                return matched;
        }

        // 优先级 3：设置中配置的外部歌词目录（按顺序查精确同名 + 元数据候选）
        var extraFolders = await LoadNormalizedLyricsFoldersAsync(audioDirectory, ct).ConfigureAwait(false);
        foreach (var folder in extraFolders)
        {
            ct.ThrowIfCancellationRequested();
            var folderCandidates = BuildCandidatePaths(
                folder,
                exactStem,
                atlTrack?.Title,
                atlTrack?.Artist,
                includeExactStem: true);
            var matched = TryLoadFirstValid(folderCandidates, audioFilePath, ct);
            if (matched.HasLyrics)
                return matched;
        }

        // 优先级 4：回落到音频内嵌歌词标签
        if (atlTrack is null)
            return LyricsDocument.Empty;

        ct.ThrowIfCancellationRequested();
        try
        {
            return LyricsParser.ParseEmbedded(atlTrack.Lyrics);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to parse embedded lyrics for '{audioFilePath}': {ex.Message}");
            return LyricsDocument.Empty;
        }
    }

    private async Task<LyricsDocument> LoadCueTrackLyricsAsync(string virtualTrackPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_cueCache.TrackExists(virtualTrackPath))
            return LyricsDocument.Empty;

        if (!_cueCache.TryGetTrack(virtualTrackPath, out _, out var entry) || entry is null)
            return LyricsDocument.Empty;

        var cueDirectory = TrackLocator.GetDirectory(virtualTrackPath);
        if (!string.IsNullOrWhiteSpace(cueDirectory))
        {
            var sameDirCandidates = BuildCandidatePaths(
                cueDirectory,
                exactStem: null,
                entry.Title,
                entry.Artist,
                includeExactStem: false);
            var matched = TryLoadFirstValid(sameDirCandidates, virtualTrackPath, ct);
            if (matched.HasLyrics)
                return matched;
        }

        var extraFolders = await LoadNormalizedLyricsFoldersAsync(cueDirectory, ct).ConfigureAwait(false);
        foreach (var folder in extraFolders)
        {
            ct.ThrowIfCancellationRequested();
            var folderCandidates = BuildCandidatePaths(
                folder,
                exactStem: null,
                entry.Title,
                entry.Artist,
                includeExactStem: false);
            var matched = TryLoadFirstValid(folderCandidates, virtualTrackPath, ct);
            if (matched.HasLyrics)
                return matched;
        }

        // 整轨音频内嵌歌词通常属于整张专辑而非单个分轨，刻意跳过回落。
        return LyricsDocument.Empty;
    }

    private async Task<IReadOnlyList<string>> LoadNormalizedLyricsFoldersAsync(
        string? audioDirectory,
        CancellationToken ct)
    {
        if (_settingsPersistence is null)
            return Array.Empty<string>();

        try
        {
            ct.ThrowIfCancellationRequested();
            var settings = await _settingsPersistence.LoadAsync().ConfigureAwait(false);
            var normalized = LibraryPathNormalizer.NormalizeMany(settings?.LyricsFolders);
            if (normalized.Count == 0)
                return Array.Empty<string>();

            var normalizedAudioDir = LibraryPathNormalizer.Normalize(audioDirectory);
            var result = new List<string>(normalized.Count);
            foreach (var folder in normalized)
            {
                if (normalizedAudioDir is not null &&
                    string.Equals(folder, normalizedAudioDir, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (Directory.Exists(folder))
                    result.Add(folder);
            }

            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to read configured lyrics folders: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    private static LyricsDocument TryLoadFirstValid(
        IReadOnlyList<string> candidatePaths,
        string audioFilePath,
        CancellationToken ct)
    {
        foreach (var candidatePath in candidatePaths)
        {
            ct.ThrowIfCancellationRequested();
            var sidecar = TryLoadSidecarFile(candidatePath, audioFilePath, ct);
            if (sidecar.HasLyrics)
                return sidecar;
        }

        return LyricsDocument.Empty;
    }

    private static ATL.Track? TryOpenAtlTrack(string audioFilePath, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            return new ATL.Track(audioFilePath);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to open audio metadata for lyrics '{audioFilePath}': {ex.Message}");
            return null;
        }
    }

    private static LyricsDocument TryLoadSidecarFile(string? lrcPath, string audioFilePath, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(lrcPath))
                return LyricsDocument.Empty;

            var info = new FileInfo(lrcPath);
            if (!info.Exists)
                return LyricsDocument.Empty;

            if (info.Length > MaxSidecarBytes)
            {
                Trace.TraceWarning($"Skipping oversized sidecar lyrics ({info.Length} bytes): {lrcPath}");
                return LyricsDocument.Empty;
            }

            ct.ThrowIfCancellationRequested();
            var bytes = File.ReadAllBytes(lrcPath);
            var text = PlaylistFileEncoding.Decode(bytes);
            return LyricsParser.ParseLrcOrPlainText(text, LyricsSource.SidecarLrc);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to load sidecar lyrics '{lrcPath}' for '{audioFilePath}': {ex.Message}");
            return LyricsDocument.Empty;
        }
    }

    private static List<string> BuildCandidatePaths(
        string directory,
        string? exactStem,
        string? rawTitle,
        string? rawArtist,
        bool includeExactStem)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (includeExactStem)
        {
            var trimmedExact = exactStem?.Trim();
            if (!string.IsNullOrEmpty(trimmedExact) && IsSafeFileStem(trimmedExact) && seen.Add(trimmedExact))
                TryAddCandidatePath(result, directory, trimmedExact);
        }
        else if (!string.IsNullOrEmpty(exactStem))
        {
            seen.Add(exactStem);
        }

        var title = rawTitle?.Trim();
        var artist = rawArtist?.Trim();
        bool hasTitle = !string.IsNullOrEmpty(title);
        bool hasArtist = !string.IsNullOrEmpty(artist);
        if (!hasTitle)
            return result;

        var basePatterns = new List<string>(4);
        if (hasArtist)
        {
            basePatterns.Add($"{artist} - {title}");
            basePatterns.Add($"{artist}-{title}");
            basePatterns.Add($"{title} - {artist}");
        }
        basePatterns.Add(title!);

        foreach (var basePattern in basePatterns)
        {
            foreach (var variant in EnumerateSanitizedStems(basePattern))
            {
                if (!IsSafeFileStem(variant) || !seen.Add(variant))
                    continue;

                TryAddCandidatePath(result, directory, variant);
            }
        }

        return result;
    }

    private static void TryAddCandidatePath(List<string> result, string directory, string stem)
    {
        var fileName = stem + ".lrc";
        var fullPath = Path.Combine(directory, fileName);
        if (string.Equals(Path.GetFileName(fullPath), fileName, StringComparison.Ordinal))
            result.Add(fullPath);
    }

    private static IEnumerable<string> EnumerateSanitizedStems(string rawStem)
    {
        var modes = new[] { SanitizeMode.Underscore, SanitizeMode.Remove, SanitizeMode.FullWidth };
        foreach (var mode in modes)
        {
            var sanitized = SanitizeFileStem(rawStem, mode).Trim();
            if (sanitized.Length > 0)
                yield return sanitized;

            var collapsed = RepeatedWhitespaceRegex().Replace(sanitized, " ").Trim();
            if (collapsed.Length > 0 && !string.Equals(collapsed, sanitized, StringComparison.Ordinal))
                yield return collapsed;
        }
    }

    private static string SanitizeFileStem(string value, SanitizeMode mode)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (IsIllegalWindowsFileNameChar(ch))
            {
                switch (mode)
                {
                    case SanitizeMode.Underscore:
                        sb.Append('_');
                        break;
                    case SanitizeMode.Remove:
                        break;
                    case SanitizeMode.FullWidth:
                        AppendFullWidthReplacement(sb, ch);
                        break;
                }
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    private static bool IsIllegalWindowsFileNameChar(char ch)
        => ch < 0x20 || ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|';

    private static void AppendFullWidthReplacement(StringBuilder sb, char ch)
    {
        switch (ch)
        {
            case '\\': sb.Append('＼'); break;
            case '/': sb.Append('／'); break;
            case ':': sb.Append('：'); break;
            case '*': sb.Append('＊'); break;
            case '?': sb.Append('？'); break;
            case '"': sb.Append('＂'); break;
            case '<': sb.Append('＜'); break;
            case '>': sb.Append('＞'); break;
            case '|': sb.Append('｜'); break;
        }
    }

    private static bool IsSafeFileStem(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem) || stem is "." or "..")
            return false;

        if (stem.IndexOfAny(InvalidFileNameChars) >= 0)
            return false;

        return stem.IndexOf('\\') < 0 && stem.IndexOf('/') < 0;
    }

    private enum SanitizeMode
    {
        Underscore,
        Remove,
        FullWidth,
    }
}
