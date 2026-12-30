using System.IO;
using DPlayer.Models;
using DPlayer.Services.Cue;

namespace DPlayer.Services;

/// <summary>
/// 外部启动与单实例投递路径解析器（Phase 49）：
/// 将清洗后的参数按磁盘存在性分流为可播曲目键（实体音频 / 外部 .cue 分轨 / 文件夹递归展开）与播放列表文件，
/// 自动过滤同批次被所选 .cue 覆盖的整轨音频并保持用户输入顺序与去重。
/// </summary>
public sealed class ExternalOpenPathResolver(CueSheetCache? cueCache = null)
{
    private enum TargetKind
    {
        AudioFile,
        CueFile,
        PlaylistFile,
        Directory,
    }

    private static readonly EnumerationOptions RecursiveDirectoryOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
    };

    private readonly CueSheetCache _cueCache = cueCache ?? CueSheetCache.Default;

    public ExternalOpenResolvedBatch Resolve(IEnumerable<string?>? rawArgs)
    {
        var normalizedArgs = ExternalOpenArgumentNormalizer.NormalizeArguments(rawArgs);
        if (normalizedArgs.Count == 0)
            return ExternalOpenResolvedBatch.Empty;

        var coveredDirectAudioPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var classified = new List<(string Path, TargetKind Kind)>(normalizedArgs.Count);

        foreach (var path in normalizedArgs)
        {
            if (File.Exists(path))
            {
                if (AudioConstants.IsPlaylistFile(path))
                {
                    classified.Add((path, TargetKind.PlaylistFile));
                }
                else if (AudioConstants.IsCueFile(path))
                {
                    classified.Add((path, TargetKind.CueFile));
                    if (_cueCache.TryGetSheet(path, out var sheet)
                        && sheet is not null
                        && !sheet.IsMultiFileMirrorCue
                        && sheet.Tracks.Count > 0)
                    {
                        foreach (var covered in sheet.CoveredAudioPaths)
                            coveredDirectAudioPaths.Add(covered);
                    }
                }
                else if (AudioConstants.IsAudioFile(path))
                {
                    classified.Add((path, TargetKind.AudioFile));
                }
            }
            else if (Directory.Exists(path))
            {
                classified.Add((path, TargetKind.Directory));
            }
        }

        if (classified.Count == 0)
            return ExternalOpenResolvedBatch.Empty;

        var playableTrackKeys = new List<string>();
        var seenTrackKeys = new HashSet<string>(StringComparer.Ordinal);
        var playlistFilePaths = new List<string>();
        var seenPlaylistPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (path, kind) in classified)
        {
            switch (kind)
            {
                case TargetKind.AudioFile:
                    if (!coveredDirectAudioPaths.Contains(path))
                        AddPlayableTrackKey(path, playableTrackKeys, seenTrackKeys);
                    break;

                case TargetKind.CueFile:
                    foreach (var expanded in _cueCache.ExpandCueFileForManualInput(path))
                        AddPlayableTrackKey(expanded, playableTrackKeys, seenTrackKeys);
                    break;

                case TargetKind.Directory:
                    foreach (var expanded in ExpandDirectory(path))
                        AddPlayableTrackKey(expanded, playableTrackKeys, seenTrackKeys);
                    break;

                case TargetKind.PlaylistFile:
                    if (seenPlaylistPaths.Add(path))
                        playlistFilePaths.Add(path);
                    break;
            }
        }

        return new ExternalOpenResolvedBatch(playableTrackKeys, playlistFilePaths);
    }

    public bool ContainsAnyResolvableTarget(IEnumerable<string?>? rawArgs)
    {
        var normalizedArgs = ExternalOpenArgumentNormalizer.NormalizeArguments(rawArgs);
        foreach (var path in normalizedArgs)
        {
            if (File.Exists(path))
            {
                if (AudioConstants.IsPlaylistFile(path) || AudioConstants.IsAudioFile(path))
                    return true;

                if (AudioConstants.IsCueFile(path)
                    && _cueCache.ExpandCueFileForManualInput(path).Count > 0)
                {
                    return true;
                }
            }
            else if (Directory.Exists(path) && DirectoryHasAnyResolvableTarget(path))
            {
                return true;
            }
        }

        return false;
    }

    private IReadOnlyList<string> ExpandDirectory(string directoryPath)
    {
        var discovered = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(directoryPath, "*", RecursiveDirectoryOptions))
            {
                if (AudioConstants.IsSupportedInputFile(file))
                    discovered.Add(Path.GetFullPath(file));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }

        if (discovered.Count == 0)
            return [];

        discovered.Sort(CompareNaturalPath);
        var expanded = CueDirectoryExpander.Expand(discovered, _cueCache);
        if (expanded.Count <= 1)
            return expanded;

        var ordered = new List<string>(expanded);
        ordered.Sort(CompareNaturalPath);
        return ordered;
    }

    private bool DirectoryHasAnyResolvableTarget(string directoryPath)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directoryPath, "*", RecursiveDirectoryOptions))
            {
                if (AudioConstants.IsAudioFile(file))
                    return true;

                if (AudioConstants.IsCueFile(file)
                    && _cueCache.TryGetSheet(file, out var sheet)
                    && sheet is { IsMultiFileMirrorCue: false, Tracks.Count: > 0, CoveredAudioPaths.Count: > 0 })
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }

        return false;
    }

    private static void AddPlayableTrackKey(
        string trackKey,
        List<string> destination,
        HashSet<string> seenUpperKeys)
    {
        if (string.IsNullOrWhiteSpace(trackKey))
            return;

        var upperKey = TrackLocator.NormalizeUpperKey(trackKey);
        if (seenUpperKeys.Add(upperKey))
            destination.Add(TrackLocator.NormalizeKey(trackKey));
    }

    private static int CompareNaturalPath(string a, string b)
    {
        int i = 0;
        int j = 0;
        int leadingZeroTieBreaker = 0;

        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int startA = i;
                while (i < a.Length && a[i] == '0') i++;
                int sigStartA = i;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;

                int startB = j;
                while (j < b.Length && b[j] == '0') j++;
                int sigStartB = j;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;

                int sigLenA = i - sigStartA;
                int sigLenB = j - sigStartB;
                if (sigLenA != sigLenB)
                    return sigLenA.CompareTo(sigLenB);

                for (int k = 0; k < sigLenA; k++)
                {
                    int cmp = a[sigStartA + k].CompareTo(b[sigStartB + k]);
                    if (cmp != 0)
                        return cmp;
                }

                if (leadingZeroTieBreaker == 0)
                {
                    int zerosA = sigStartA - startA;
                    int zerosB = sigStartB - startB;
                    if (zerosA != zerosB)
                        leadingZeroTieBreaker = zerosA.CompareTo(zerosB);
                }

                continue;
            }

            char ca = char.ToUpperInvariant(a[i]);
            char cb = char.ToUpperInvariant(b[j]);
            if (ca != cb)
                return ca.CompareTo(cb);

            i++;
            j++;
        }

        if (i < a.Length || j < b.Length)
            return (a.Length - i).CompareTo(b.Length - j);

        if (leadingZeroTieBreaker != 0)
            return leadingZeroTieBreaker;

        var ci = StringComparer.OrdinalIgnoreCase.Compare(a, b);
        return ci != 0 ? ci : StringComparer.Ordinal.Compare(a, b);
    }
}
