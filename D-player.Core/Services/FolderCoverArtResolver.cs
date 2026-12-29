using System.IO;

namespace DPlayer.Services;

/// <summary>外部目录封面命中结果（归一化完整路径与原始图片字节）。</summary>
internal readonly record struct ExternalCoverMatch(string FilePath, byte[] Bytes);

/// <summary>
/// 目录级外部封面回落加载器（仅扫描音频所在当前目录，绝不向上遍历父目录）。
/// 按文件名优先级（可选 CUE 同名优先，其次常见封面名）与后缀优先级查找首个 &lt;= 10 MB 的图片。
/// </summary>
internal static class FolderCoverArtResolver
{
    private const long MaxCoverArtBytes = 10L * 1024 * 1024;

    private static readonly string[] BaseStems =
    [
        "cover",
        "folder",
        "front",
        "album",
        "albumart",
        "albumartsmall",
    ];

    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp"];

    private static readonly HashSet<string> ExtensionSet =
        new(Extensions, StringComparer.OrdinalIgnoreCase);

    public static byte[]? TryLoad(string audioFilePath, string? cueFilePath = null)
        => TryResolveMatch(audioFilePath, cueFilePath)?.Bytes;

    internal static ExternalCoverMatch? TryResolveMatch(string audioFilePath, string? cueFilePath = null)
    {
        if (string.IsNullOrWhiteSpace(audioFilePath))
            return null;

        try
        {
            var fullAudioPath = Path.GetFullPath(audioFilePath);
            var directory = Path.GetDirectoryName(fullAudioPath);
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return null;

            var filesByName = IndexCandidateImages(directory);
            if (filesByName.Count == 0)
                return null;

            foreach (var stem in BuildCandidateStems(cueFilePath))
            {
                foreach (var ext in Extensions)
                {
                    if (!filesByName.TryGetValue(stem + ext, out var imagePath))
                        continue;

                    var bytes = TryReadImageFile(imagePath);
                    if (bytes is not null)
                        return new ExternalCoverMatch(Path.GetFullPath(imagePath), bytes);
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string> IndexCandidateImages(string directory)
    {
        var filesByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            var ext = Path.GetExtension(file);
            if (string.IsNullOrEmpty(ext) || !ExtensionSet.Contains(ext))
                continue;

            var fileName = Path.GetFileName(file);
            if (!string.IsNullOrEmpty(fileName))
                filesByName.TryAdd(fileName, file);
        }

        return filesByName;
    }

    private static List<string> BuildCandidateStems(string? cueFilePath)
    {
        var stems = new List<string>(BaseStems.Length + 1);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(cueFilePath))
        {
            var cueStem = Path.GetFileNameWithoutExtension(cueFilePath);
            if (!string.IsNullOrWhiteSpace(cueStem) && seen.Add(cueStem))
                stems.Add(cueStem);
        }

        foreach (var stem in BaseStems)
        {
            if (seen.Add(stem))
                stems.Add(stem);
        }

        return stems;
    }

    private static byte[]? TryReadImageFile(string imagePath)
    {
        try
        {
            var info = new FileInfo(imagePath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxCoverArtBytes)
                return null;

            var bytes = File.ReadAllBytes(imagePath);
            return bytes.Length > 0 && bytes.LongLength <= MaxCoverArtBytes
                ? bytes
                : null;
        }
        catch
        {
            return null;
        }
    }
}
