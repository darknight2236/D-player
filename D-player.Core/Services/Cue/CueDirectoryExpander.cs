using System.IO;
using DPlayer.Models;

namespace DPlayer.Services.Cue;

/// <summary>
/// 目录级枚举展开器：按 .cue 路径字典序确定性解析有效整轨 .cue，
/// 隐藏被整轨覆盖的原始物理音频文件，跳过散轨镜像 .cue 与重复冲突的次要 .cue。
/// </summary>
public static class CueDirectoryExpander
{
    public static IReadOnlyList<string> Expand(IEnumerable<string> enumeratedFiles, CueSheetCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(enumeratedFiles);
        var activeCache = cache ?? CueSheetCache.Default;

        var audioFiles = new List<string>();
        var cuePathsByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in enumeratedFiles)
        {
            if (AudioConstants.IsAudioFile(file))
            {
                audioFiles.Add(file);
            }
            else if (AudioConstants.IsCueFile(file))
            {
                try
                {
                    var key = Path.GetFullPath(file);
                    cuePathsByKey.TryAdd(key, key);
                }
                catch
                {
                    // 非法路径忽略，不拖垮整个目录展开。
                }
            }
        }

        var sortedCuePaths = cuePathsByKey.Keys.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var coveredAudioPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var virtualTracks = new List<string>();

        foreach (var cuePath in sortedCuePaths)
        {
            if (!activeCache.TryGetSheet(cuePath, out var sheet) || sheet is null) continue;
            if (sheet.IsMultiFileMirrorCue || sheet.Tracks.Count == 0 || sheet.CoveredAudioPaths.Count == 0) continue;

            if (sheet.CoveredAudioPaths.Any(coveredAudioPaths.Contains)) continue;

            foreach (var covered in sheet.CoveredAudioPaths)
                coveredAudioPaths.Add(covered);

            foreach (var track in sheet.Tracks)
                virtualTracks.Add(track.VirtualPath);
        }

        var result = new List<string>(audioFiles.Count + virtualTracks.Count);
        foreach (var audioFile in audioFiles)
        {
            string normalized;
            try { normalized = Path.GetFullPath(audioFile); }
            catch { normalized = audioFile; }

            if (!coveredAudioPaths.Contains(normalized))
                result.Add(audioFile);
        }

        result.AddRange(virtualTracks);
        return result;
    }
}
