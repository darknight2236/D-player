using System.Collections.Frozen;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using DPlayer.Models;

namespace DPlayer.Services.Cue;

/// <summary>
/// 外部 .cue 索引表语法解析器（Spec §5.3.3）。
/// 严格将 FILE 指令限制在 .cue 同目录内，禁止路径穿越；支持同主文件名唯一音频容错回退、
/// Pre-gap 归入前轨（Append gap to previous track）、超长 MM>=100 时间戳以及散轨镜像 CUE 识别。
/// </summary>
public static partial class CueSheetParser
{
    private const double FramesPerSecond = 75.0;

    [GeneratedRegex(@"\b((?:19|2[0-9])\d{2})\b", RegexOptions.CultureInvariant)]
    private static partial Regex YearRegex();

    public static CueSheet Parse(string cueFilePath, string content, long lastWriteTimeUtcTicks, long fileSizeBytes)
    {
        var normalizedCuePath = Path.GetFullPath(cueFilePath);
        var cueDir = Path.GetDirectoryName(normalizedCuePath) ?? string.Empty;
        var dirAudioFiles = LoadDirectoryAudioFiles(cueDir);

        string? albumTitle = null, albumPerformer = null, albumGenre = null;
        int? albumYear = null, albumDiscNumber = null;
        var rawSections = new List<MutableFileSection>();
        MutableFileSection? currentSection = null;
        MutableTrack? currentTrack = null;

        foreach (var rawLine in (content ?? string.Empty).AsSpan().EnumerateLines())
        {
            var line = rawLine.Trim();
            if (line.IsEmpty) continue;

            if (TryReadCommand(line, "FILE", out var fileArgs))
            {
                currentTrack = null;
                currentSection = TryParseFileName(fileArgs, out var declaredName)
                    ? new MutableFileSection(declaredName, ResolveAudioFile(cueDir, declaredName, dirAudioFiles))
                    : null;
                if (currentSection is not null) rawSections.Add(currentSection);
            }
            else if (TryReadCommand(line, "TRACK", out var trackArgs))
            {
                currentTrack = currentSection is not null && TryParseAudioTrackHeader(trackArgs, out var trackNumber)
                    ? new MutableTrack(trackNumber)
                    : null;
                if (currentTrack is not null) currentSection!.Tracks.Add(currentTrack);
            }
            else if (TryReadCommand(line, "INDEX", out var indexArgs))
            {
                if (currentTrack is not null && TryParseIndex(indexArgs, out var indexNum, out var frames))
                {
                    if (indexNum == 1) currentTrack.Index01Frames ??= frames;
                    else if (indexNum == 0) currentTrack.Index00Frames ??= frames;
                }
            }
            else if (TryReadCommand(line, "TITLE", out var titleArgs))
            {
                var value = Unquote(titleArgs);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    if (currentTrack is not null) currentTrack.Title = value;
                    else if (currentSection is null) albumTitle = value;
                }
            }
            else if (TryReadCommand(line, "PERFORMER", out var performerArgs))
            {
                var value = Unquote(performerArgs);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    if (currentTrack is not null) currentTrack.Performer = value;
                    else if (currentSection is null) albumPerformer = value;
                }
            }
            else if (TryReadCommand(line, "REM", out var remArgs))
            {
                ApplyRemDirective(remArgs, currentTrack, currentSection is null && currentTrack is null,
                    ref albumGenre, ref albumYear, ref albumDiscNumber);
            }
        }

        return BuildSheet(normalizedCuePath, lastWriteTimeUtcTicks, fileSizeBytes,
            albumTitle, albumPerformer, albumGenre, albumYear, albumDiscNumber, rawSections);
    }

    private static CueSheet BuildSheet(
        string normalizedCuePath, long lastWriteTimeUtcTicks, long fileSizeBytes,
        string? albumTitle, string? albumPerformer, string? albumGenre,
        int? albumYear, int? albumDiscNumber, List<MutableFileSection> rawSections)
    {
        var sections = new List<CueFileSection>(rawSections.Count);
        var validSections = new List<CueFileSection>();

        foreach (var raw in rawSections)
        {
            if (raw.ResolvedAudioPath is null)
            {
                sections.Add(new CueFileSection(raw.DeclaredFileName, null, []));
                continue;
            }

            var usable = raw.Tracks.Where(t => t.Index01Frames.HasValue || t.Index00Frames.HasValue).ToList();
            var builtTracks = new List<CueTrackEntry>(usable.Count);
            for (int i = 0; i < usable.Count; i++)
            {
                var t = usable[i];
                long startFrames = t.Index01Frames ?? t.Index00Frames!.Value;
                long? endFrames = i + 1 < usable.Count
                    ? (usable[i + 1].Index01Frames ?? usable[i + 1].Index00Frames!.Value)
                    : null;
                if (endFrames.HasValue && endFrames.Value < startFrames) endFrames = startFrames;

                builtTracks.Add(new CueTrackEntry(
                    t.TrackNumber,
                    TrackLocator.FormatCueTrack(normalizedCuePath, t.TrackNumber),
                    raw.ResolvedAudioPath,
                    t.Title ?? $"Track {t.TrackNumber.ToString("D2", CultureInfo.InvariantCulture)}",
                    t.Performer ?? albumPerformer,
                    albumTitle,
                    t.Genre ?? albumGenre,
                    t.Year ?? albumYear,
                    albumDiscNumber,
                    startFrames,
                    endFrames,
                    TimeSpan.FromSeconds(startFrames / FramesPerSecond),
                    endFrames.HasValue ? TimeSpan.FromSeconds(endFrames.Value / FramesPerSecond) : null));
            }

            var section = new CueFileSection(raw.DeclaredFileName, raw.ResolvedAudioPath, builtTracks);
            sections.Add(section);
            if (builtTracks.Count > 0) validSections.Add(section);
        }

        bool isMultiFileMirrorCue = validSections.Count > 0
            && validSections.All(s => s.Tracks.Count == 1 && s.Tracks[0].StartCueFrames == 0);

        var finalTracks = new List<CueTrackEntry>();
        IReadOnlySet<string> coveredAudioPaths;
        if (isMultiFileMirrorCue)
        {
            foreach (var section in validSections) finalTracks.AddRange(section.Tracks);
            coveredAudioPaths = FrozenSet<string>.Empty;
        }
        else
        {
            var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var section in validSections)
            {
                bool qualifies = section.Tracks.Count >= 2
                    || (section.Tracks.Count == 1 && section.Tracks[0].StartCueFrames > 0);
                if (!qualifies) continue;
                covered.Add(section.ResolvedAudioFilePath!);
                finalTracks.AddRange(section.Tracks);
            }
            coveredAudioPaths = covered.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        }

        return new CueSheet(normalizedCuePath, lastWriteTimeUtcTicks, fileSizeBytes,
            albumTitle, albumPerformer, albumGenre, albumYear, albumDiscNumber,
            sections, finalTracks, isMultiFileMirrorCue, coveredAudioPaths);
    }

    private static void ApplyRemDirective(
        ReadOnlySpan<char> remArgs, MutableTrack? currentTrack, bool inHeader,
        ref string? albumGenre, ref int? albumYear, ref int? albumDiscNumber)
    {
        if (TryReadCommand(remArgs, "GENRE", out var genreArgs))
        {
            var genre = Unquote(genreArgs);
            if (string.IsNullOrWhiteSpace(genre)) return;
            if (currentTrack is not null) currentTrack.Genre = genre;
            else if (inHeader) albumGenre = genre;
        }
        else if (TryReadCommand(remArgs, "DATE", out var dateArgs))
        {
            var year = ParseYear(Unquote(dateArgs));
            if (!year.HasValue) return;
            if (currentTrack is not null) currentTrack.Year = year;
            else if (inHeader) albumYear = year;
        }
        else if (inHeader && TryReadCommand(remArgs, "DISCNUMBER", out var discArgs))
        {
            if (int.TryParse(Unquote(discArgs), NumberStyles.None, CultureInfo.InvariantCulture, out var disc) && disc > 0)
                albumDiscNumber = disc;
        }
    }

    private static List<string> LoadDirectoryAudioFiles(string cueDir)
    {
        if (string.IsNullOrEmpty(cueDir) || !Directory.Exists(cueDir)) return [];
        var fullCueDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cueDir));
        try { return Directory.EnumerateFiles(fullCueDir).Where(AudioConstants.IsAudioFile).Select(Path.GetFullPath).ToList(); }
        catch { return []; }
    }

    internal static string? ResolveAudioFile(string cueDir, string declaredFileName, IReadOnlyList<string> dirAudioFiles)
    {
        if (string.IsNullOrEmpty(cueDir) || dirAudioFiles.Count == 0) return null;
        var fileName = Path.GetFileName(declaredFileName);
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        var fullCueDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cueDir));
        var exactCandidate = Path.GetFullPath(Path.Combine(fullCueDir, fileName));
        var candidateDir = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(exactCandidate) ?? string.Empty);
        if (!string.Equals(candidateDir, fullCueDir, StringComparison.OrdinalIgnoreCase)) return null;

        if (AudioConstants.IsAudioFile(exactCandidate))
        {
            foreach (var file in dirAudioFiles)
            {
                if (string.Equals(file, exactCandidate, StringComparison.OrdinalIgnoreCase))
                    return file;
            }
            if (File.Exists(exactCandidate)) return exactCandidate;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrEmpty(stem)) return null;

        string? uniqueMatch = null;
        foreach (var file in dirAudioFiles)
        {
            if (!string.Equals(Path.GetFileNameWithoutExtension(file), stem, StringComparison.OrdinalIgnoreCase)) continue;
            if (uniqueMatch is not null) return null;
            uniqueMatch = file;
        }
        return uniqueMatch;
    }

    private static bool TryReadCommand(ReadOnlySpan<char> line, string keyword, out ReadOnlySpan<char> args)
    {
        args = default;
        if (line.Length < keyword.Length || !line[..keyword.Length].Equals(keyword.AsSpan(), StringComparison.OrdinalIgnoreCase))
            return false;
        if (line.Length == keyword.Length) return true;
        if (!char.IsWhiteSpace(line[keyword.Length])) return false;
        args = line[(keyword.Length + 1)..].Trim();
        return true;
    }

    private static bool TryParseFileName(ReadOnlySpan<char> args, out string fileName)
    {
        fileName = string.Empty;
        if (args.IsEmpty) return false;
        if (args[0] == '"')
        {
            var closeIdx = args[1..].IndexOf('"');
            if (closeIdx < 0) return false;
            fileName = args.Slice(1, closeIdx).ToString();
            return !string.IsNullOrWhiteSpace(fileName);
        }
        var spaceIdx = FindWhitespace(args);
        fileName = (spaceIdx < 0 ? args : args[..spaceIdx]).ToString();
        return !string.IsNullOrWhiteSpace(fileName);
    }

    private static bool TryParseAudioTrackHeader(ReadOnlySpan<char> args, out int trackNumber)
    {
        trackNumber = 0;
        var firstSpace = FindWhitespace(args);
        if (firstSpace <= 0) return false;
        if (!int.TryParse(args[..firstSpace], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            || parsed is < 1 or > 99) return false;

        var modeSpan = args[(firstSpace + 1)..].Trim();
        var secondSpace = FindWhitespace(modeSpan);
        if (secondSpace >= 0) modeSpan = modeSpan[..secondSpace];
        if (!modeSpan.Equals("AUDIO".AsSpan(), StringComparison.OrdinalIgnoreCase)) return false;
        trackNumber = parsed;
        return true;
    }

    private static bool TryParseIndex(ReadOnlySpan<char> args, out int indexNumber, out long frames)
    {
        indexNumber = 0;
        frames = 0;
        var firstSpace = FindWhitespace(args);
        if (firstSpace <= 0 || !int.TryParse(args[..firstSpace], NumberStyles.None, CultureInfo.InvariantCulture, out indexNumber))
            return false;

        var timeSpan = args[(firstSpace + 1)..].Trim();
        var secondSpace = FindWhitespace(timeSpan);
        if (secondSpace >= 0) timeSpan = timeSpan[..secondSpace];

        var firstColon = timeSpan.IndexOf(':');
        if (firstColon <= 0) return false;
        var rest = timeSpan[(firstColon + 1)..];
        var secondColon = rest.IndexOf(':');
        if (secondColon <= 0 || secondColon >= rest.Length - 1) return false;

        if (!long.TryParse(timeSpan[..firstColon], NumberStyles.None, CultureInfo.InvariantCulture, out var mm) || mm < 0) return false;
        if (!int.TryParse(rest[..secondColon], NumberStyles.None, CultureInfo.InvariantCulture, out var ss) || ss is < 0 or > 59) return false;
        if (!int.TryParse(rest[(secondColon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var ff) || ff is < 0 or > 74) return false;
        frames = (mm * 60L + ss) * 75L + ff;
        return true;
    }

    private static int FindWhitespace(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
            if (char.IsWhiteSpace(span[i])) return i;
        return -1;
    }

    private static string Unquote(ReadOnlySpan<char> value)
    {
        value = value.Trim();
        return value.Length >= 2 && value[0] == '"' && value[^1] == '"'
            ? value[1..^1].Trim().ToString()
            : value.ToString();
    }

    private static int? ParseYear(string raw)
    {
        var match = YearRegex().Match(raw);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            ? year
            : null;
    }

    private sealed class MutableFileSection(string declaredFileName, string? resolvedAudioPath)
    {
        public string DeclaredFileName { get; } = declaredFileName;
        public string? ResolvedAudioPath { get; } = resolvedAudioPath;
        public List<MutableTrack> Tracks { get; } = [];
    }

    private sealed class MutableTrack(int trackNumber)
    {
        public int TrackNumber { get; } = trackNumber;
        public string? Title { get; set; }
        public string? Performer { get; set; }
        public string? Genre { get; set; }
        public int? Year { get; set; }
        public long? Index00Frames { get; set; }
        public long? Index01Frames { get; set; }
    }
}
