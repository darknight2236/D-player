using System.IO;

namespace DPlayer.Models;

/// <summary>资源管理器定位意图类别。</summary>
public enum ExplorerRevealKind
{
    SelectItemsInFolder = 0,
    OpenFolder = 1,
    Unavailable = 2,
}

/// <summary>纯函数资源管理器定位计划（无任何 Win32 / UI 副作用）。</summary>
public sealed record ExplorerRevealPlan(
    ExplorerRevealKind Kind,
    string? FolderPath,
    IReadOnlyList<string> SelectedItemPaths,
    string? ErrorMessage)
{
    public static ExplorerRevealPlan SelectItems(string folderPath, IReadOnlyList<string> selectedItemPaths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        ArgumentNullException.ThrowIfNull(selectedItemPaths);
        return new ExplorerRevealPlan(ExplorerRevealKind.SelectItemsInFolder, folderPath, selectedItemPaths, null);
    }

    public static ExplorerRevealPlan OpenDirectory(string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        return new ExplorerRevealPlan(ExplorerRevealKind.OpenFolder, folderPath, [], null);
    }

    public static ExplorerRevealPlan Fail(string errorMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);
        return new ExplorerRevealPlan(ExplorerRevealKind.Unavailable, null, [], errorMessage);
    }
}

/// <summary>
/// 资源管理器定位纯函数决策器：
/// 处理普通音频文件、外部 .cue 虚拟分轨双文件联合选中、多选跨目录锚点收敛、多碟专辑子目录定位与缺文件降级。
/// </summary>
public static class ExplorerRevealPlanner
{
    public static ExplorerRevealPlan PlanForTrack(
        string? trackPath,
        Func<string, string?>? resolveCueAudioPath = null,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        if (string.IsNullOrWhiteSpace(trackPath))
            return ExplorerRevealPlan.Fail("曲目路径为空或无效。");

        fileExists ??= File.Exists;
        directoryExists ??= Directory.Exists;

        if (TrackLocator.TryParseCueTrack(trackPath, out var rawCuePath, out var trackNumber))
            return PlanForCueVirtualTrack(rawCuePath, trackNumber, resolveCueAudioPath, fileExists, directoryExists);

        return PlanForDirectFile(trackPath, fileExists, directoryExists);
    }

    public static ExplorerRevealPlan PlanForTrackSelection(
        IReadOnlyList<string> trackPaths,
        string? anchorTrackPath = null,
        Func<string, string?>? resolveCueAudioPath = null,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        fileExists ??= File.Exists;
        directoryExists ??= Directory.Exists;

        if (trackPaths is null || trackPaths.Count == 0)
        {
            return !string.IsNullOrWhiteSpace(anchorTrackPath)
                ? PlanForTrack(anchorTrackPath, resolveCueAudioPath, fileExists, directoryExists)
                : ExplorerRevealPlan.Fail("未选择任何可定位的曲目。");
        }

        if (trackPaths.Count == 1 && string.IsNullOrWhiteSpace(anchorTrackPath))
            return PlanForTrack(trackPaths[0], resolveCueAudioPath, fileExists, directoryExists);

        var trackPlans = new List<ExplorerRevealPlan>(trackPaths.Count);
        foreach (var path in trackPaths)
        {
            if (!string.IsNullOrWhiteSpace(path))
                trackPlans.Add(PlanForTrack(path, resolveCueAudioPath, fileExists, directoryExists));
        }

        ExplorerRevealPlan? anchorPlan = !string.IsNullOrWhiteSpace(anchorTrackPath)
            ? PlanForTrack(anchorTrackPath, resolveCueAudioPath, fileExists, directoryExists)
            : null;

        string? targetFolder = null;
        if (anchorPlan is { Kind: ExplorerRevealKind.SelectItemsInFolder, FolderPath: not null })
        {
            targetFolder = anchorPlan.FolderPath;
        }
        else if (anchorPlan is { Kind: ExplorerRevealKind.OpenFolder, FolderPath: not null })
        {
            bool hasExistingInAnchorFolder = trackPlans.Any(p =>
                p.Kind == ExplorerRevealKind.SelectItemsInFolder
                && string.Equals(p.FolderPath, anchorPlan.FolderPath, StringComparison.OrdinalIgnoreCase));

            if (hasExistingInAnchorFolder)
                targetFolder = anchorPlan.FolderPath;
            else
                return ExplorerRevealPlan.OpenDirectory(anchorPlan.FolderPath);
        }
        else
        {
            targetFolder = trackPlans
                .FirstOrDefault(p => p is { Kind: ExplorerRevealKind.SelectItemsInFolder, FolderPath: not null })
                ?.FolderPath;
        }

        if (!string.IsNullOrWhiteSpace(targetFolder))
        {
            var selected = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var plan in trackPlans)
            {
                if (plan.Kind != ExplorerRevealKind.SelectItemsInFolder
                    || !string.Equals(plan.FolderPath, targetFolder, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var item in plan.SelectedItemPaths)
                {
                    if (seen.Add(item))
                        selected.Add(item);
                }
            }

            if (anchorPlan is { Kind: ExplorerRevealKind.SelectItemsInFolder }
                && string.Equals(anchorPlan.FolderPath, targetFolder, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var item in anchorPlan.SelectedItemPaths)
                {
                    if (seen.Add(item))
                        selected.Add(item);
                }
            }

            if (selected.Count > 0)
                return ExplorerRevealPlan.SelectItems(targetFolder, selected);
        }

        if (anchorPlan is { Kind: ExplorerRevealKind.OpenFolder, FolderPath: not null })
            return ExplorerRevealPlan.OpenDirectory(anchorPlan.FolderPath);

        var firstOpenFolder = trackPlans.FirstOrDefault(p => p is { Kind: ExplorerRevealKind.OpenFolder, FolderPath: not null });
        if (firstOpenFolder?.FolderPath is not null)
            return ExplorerRevealPlan.OpenDirectory(firstOpenFolder.FolderPath);

        return ExplorerRevealPlan.Fail("所选曲目文件及其所在文件夹均不存在。");
    }

    public static ExplorerRevealPlan PlanForAlbum(
        IReadOnlyList<string> albumTrackPaths,
        Func<string, string?>? resolveCueAudioPath = null,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        if (albumTrackPaths is null || albumTrackPaths.Count == 0)
            return ExplorerRevealPlan.Fail("专辑不包含任何可定位的曲目。");

        fileExists ??= File.Exists;
        directoryExists ??= Directory.Exists;

        var trackEntries = new List<(ExplorerRevealPlan Plan, string? NominalDir)>(albumTrackPaths.Count);
        var distinctDirs = new List<string>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawTrackPath in albumTrackPaths)
        {
            if (string.IsNullOrWhiteSpace(rawTrackPath))
                continue;

            var plan = PlanForTrack(rawTrackPath, resolveCueAudioPath, fileExists, directoryExists);
            string? nominalDir = plan.FolderPath ?? TryGetNominalTrackDirectory(rawTrackPath);
            trackEntries.Add((plan, nominalDir));

            if (!string.IsNullOrWhiteSpace(nominalDir) && seenDirs.Add(nominalDir))
                distinctDirs.Add(nominalDir);
        }

        if (distinctDirs.Count == 0)
            return ExplorerRevealPlan.Fail("专辑曲目路径无效。");

        // 单目录专辑：直接委托多曲同目录去重选中逻辑
        if (distinctDirs.Count == 1)
            return PlanForTrackSelection(albumTrackPaths, anchorTrackPath: null, resolveCueAudioPath, fileExists, directoryExists);

        // 多目录（如多碟 Disc 1 / Disc 2）专辑：定位至最近公共祖先目录并选中各碟子文件夹或直属文件
        var commonDir = FindCommonAncestorDirectory(distinctDirs);
        if (string.IsNullOrWhiteSpace(commonDir))
            return PlanForTrackSelection(albumTrackPaths, anchorTrackPath: null, resolveCueAudioPath, fileExists, directoryExists);

        var selectedChildren = new List<string>();
        var seenChildren = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (plan, nominalDir) in trackEntries)
        {
            if (string.Equals(nominalDir, commonDir, StringComparison.OrdinalIgnoreCase))
            {
                if (plan.Kind == ExplorerRevealKind.SelectItemsInFolder)
                {
                    foreach (var item in plan.SelectedItemPaths)
                    {
                        if (seenChildren.Add(item))
                            selectedChildren.Add(item);
                    }
                }
                continue;
            }

            if (string.IsNullOrWhiteSpace(nominalDir))
                continue;

            var directChildDir = TryGetDirectChildPathUnderAncestor(nominalDir, commonDir);
            if (!string.IsNullOrWhiteSpace(directChildDir)
                && (plan.Kind is ExplorerRevealKind.SelectItemsInFolder or ExplorerRevealKind.OpenFolder
                    || directoryExists(directChildDir))
                && seenChildren.Add(directChildDir))
            {
                selectedChildren.Add(directChildDir);
            }
        }

        if (selectedChildren.Count > 0)
            return ExplorerRevealPlan.SelectItems(commonDir, selectedChildren);

        if (directoryExists(commonDir))
            return ExplorerRevealPlan.OpenDirectory(commonDir);

        return ExplorerRevealPlan.Fail("专辑文件及其所在文件夹均不存在。");
    }

    public static ExplorerRevealPlan PlanForFolder(
        string? folderPath,
        Func<string, bool>? directoryExists = null)
    {
        if (!TryNormalizeFullPath(folderPath, out var normalizedFolder))
            return ExplorerRevealPlan.Fail("文件夹路径为空或无效。");

        directoryExists ??= Directory.Exists;
        normalizedFolder = NormalizeDirectoryPath(normalizedFolder);

        return directoryExists(normalizedFolder)
            ? ExplorerRevealPlan.OpenDirectory(normalizedFolder)
            : ExplorerRevealPlan.Fail("目标文件夹不存在。");
    }

    public static ExplorerRevealPlan PlanForDirectFile(
        string? filePath,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        if (!TryNormalizeFullPath(filePath, out var normalizedFile))
            return ExplorerRevealPlan.Fail("文件路径为空或无效。");

        fileExists ??= File.Exists;
        directoryExists ??= Directory.Exists;

        var parentDir = TryGetNormalizedParentDirectory(normalizedFile);
        if (fileExists(normalizedFile) && !string.IsNullOrWhiteSpace(parentDir))
            return ExplorerRevealPlan.SelectItems(parentDir, [normalizedFile]);

        var normalizedDir = NormalizeDirectoryPath(normalizedFile);
        if (directoryExists(normalizedDir)
            || (!string.Equals(normalizedDir, normalizedFile, StringComparison.Ordinal) && directoryExists(normalizedFile)))
        {
            return ExplorerRevealPlan.OpenDirectory(normalizedDir);
        }

        if (!string.IsNullOrWhiteSpace(parentDir) && directoryExists(parentDir))
            return ExplorerRevealPlan.OpenDirectory(parentDir);

        return ExplorerRevealPlan.Fail("目标文件及其所在文件夹均不存在。");
    }

    private static ExplorerRevealPlan PlanForCueVirtualTrack(
        string rawCuePath,
        int trackNumber,
        Func<string, string?>? resolveCueAudioPath,
        Func<string, bool> fileExists,
        Func<string, bool> directoryExists)
    {
        if (!TryNormalizeFullPath(rawCuePath, out var cuePath))
            return ExplorerRevealPlan.Fail("CUE 曲目路径无效。");

        var cueDir = TryGetNormalizedParentDirectory(cuePath);
        bool cueExists = fileExists(cuePath);

        string normalizedVirtualPath = TrackLocator.FormatCueTrack(cuePath, trackNumber);
        string? rawAudioPath = null;
        if (resolveCueAudioPath is not null)
        {
            rawAudioPath = NullIfWhiteSpace(resolveCueAudioPath(normalizedVirtualPath))
                        ?? NullIfWhiteSpace(resolveCueAudioPath(cuePath));
        }

        string? audioPath = TryNormalizeFullPath(rawAudioPath, out var resolvedAudio) ? resolvedAudio : null;
        string? audioDir = audioPath is not null ? TryGetNormalizedParentDirectory(audioPath) : null;
        bool audioExists = audioPath is not null && fileExists(audioPath);

        if (cueExists && !string.IsNullOrWhiteSpace(cueDir))
        {
            if (audioExists
                && audioPath is not null
                && string.Equals(cueDir, audioDir, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(cuePath, audioPath, StringComparison.OrdinalIgnoreCase))
            {
                return ExplorerRevealPlan.SelectItems(cueDir, [cuePath, audioPath]);
            }

            return ExplorerRevealPlan.SelectItems(cueDir, [cuePath]);
        }

        if (audioExists && audioPath is not null && !string.IsNullOrWhiteSpace(audioDir))
            return ExplorerRevealPlan.SelectItems(audioDir, [audioPath]);

        if (!string.IsNullOrWhiteSpace(cueDir) && directoryExists(cueDir))
            return ExplorerRevealPlan.OpenDirectory(cueDir);

        if (!string.IsNullOrWhiteSpace(audioDir) && directoryExists(audioDir))
            return ExplorerRevealPlan.OpenDirectory(audioDir);

        return ExplorerRevealPlan.Fail("CUE 分轨关联文件及其所在文件夹均不存在。");
    }

    private static string? TryGetNominalTrackDirectory(string rawTrackPath)
    {
        var physical = TrackLocator.GetPhysicalPath(rawTrackPath);
        return TryNormalizeFullPath(physical, out var normalized)
            ? TryGetNormalizedParentDirectory(normalized)
            : null;
    }

    private static string? FindCommonAncestorDirectory(IReadOnlyList<string> directories)
    {
        if (directories.Count == 0)
            return null;

        var firstChain = BuildDirectoryChain(directories[0]);
        int commonDepth = firstChain.Count;

        for (int i = 1; i < directories.Count && commonDepth > 0; i++)
        {
            var chain = BuildDirectoryChain(directories[i]);
            int max = Math.Min(commonDepth, chain.Count);
            int matched = 0;
            while (matched < max && string.Equals(firstChain[matched], chain[matched], StringComparison.OrdinalIgnoreCase))
                matched++;

            commonDepth = matched;
        }

        return commonDepth > 0 ? firstChain[commonDepth - 1] : null;
    }

    private static List<string> BuildDirectoryChain(string directoryPath)
    {
        var stack = new Stack<string>();
        string? current = NormalizeDirectoryPath(directoryPath);
        while (!string.IsNullOrWhiteSpace(current))
        {
            stack.Push(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;

            current = NormalizeDirectoryPath(parent);
        }

        return [.. stack];
    }

    private static string? TryGetDirectChildPathUnderAncestor(string descendantDir, string ancestorDir)
    {
        string prefix = Path.EndsInDirectorySeparator(ancestorDir)
            ? ancestorDir
            : ancestorDir + Path.DirectorySeparatorChar;

        if (!descendantDir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || descendantDir.Length <= prefix.Length)
        {
            return null;
        }

        var remainder = descendantDir.AsSpan(prefix.Length);
        int nextSep = remainder.IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var childName = nextSep >= 0 ? remainder[..nextSep] : remainder;
        return childName.IsEmpty ? null : Path.Combine(ancestorDir, childName.ToString());
    }

    private static bool TryNormalizeFullPath(string? rawPath, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains(TrackLocator.Separator))
            return false;

        try
        {
            normalizedPath = Path.GetFullPath(rawPath.Trim());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? TryGetNormalizedParentDirectory(string fullPath)
    {
        var parent = Path.GetDirectoryName(fullPath);
        return string.IsNullOrWhiteSpace(parent) ? null : NormalizeDirectoryPath(parent);
    }

    private static string NormalizeDirectoryPath(string directoryPath)
        => Path.TrimEndingDirectorySeparator(directoryPath);

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;
}
