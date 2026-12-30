using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class ExplorerRevealPlannerTests
{
    [Fact]
    public void PlanForTrack_NormalFile_HandlesExistingMissingFileAndMissingDirectoryFallbacks()
    {
        const string file = @"D:\Music\Yorushika\01 - 晴る.flac";
        const string dir = @"D:\Music\Yorushika";

        var existingPlan = ExplorerRevealPlanner.PlanForTrack(
            file,
            fileExists: p => string.Equals(p, file, StringComparison.OrdinalIgnoreCase),
            directoryExists: d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, existingPlan.Kind);
        Assert.Equal(dir, existingPlan.FolderPath);
        Assert.Equal([file], existingPlan.SelectedItemPaths);
        Assert.Null(existingPlan.ErrorMessage);

        var missingFilePlan = ExplorerRevealPlanner.PlanForTrack(
            file,
            fileExists: _ => false,
            directoryExists: d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(ExplorerRevealKind.OpenFolder, missingFilePlan.Kind);
        Assert.Equal(dir, missingFilePlan.FolderPath);
        Assert.Empty(missingFilePlan.SelectedItemPaths);
        Assert.Null(missingFilePlan.ErrorMessage);

        var bothMissingPlan = ExplorerRevealPlanner.PlanForTrack(
            file,
            fileExists: _ => false,
            directoryExists: _ => false);

        Assert.Equal(ExplorerRevealKind.Unavailable, bothMissingPlan.Kind);
        Assert.Null(bothMissingPlan.FolderPath);
        Assert.Empty(bothMissingPlan.SelectedItemPaths);
        Assert.False(string.IsNullOrWhiteSpace(bothMissingPlan.ErrorMessage));
    }

    [Fact]
    public void PlanForTrack_CueVirtualTrack_SelectsCueAndAudioTogetherOrFallsBackToExistingSide()
    {
        const string virtualTrack = @"D:\Music\Album\CDImage.cue|03";
        const string cuePath = @"D:\Music\Album\CDImage.cue";
        const string sameDirAudio = @"D:\Music\Album\CDImage.flac";
        const string otherDirAudio = @"D:\Music\RawAudio\CDImage.flac";

        // 1. Both .cue and CDImage.flac exist in D:\Music\Album -> select [cue, flac]
        // Verify resolver keyed by virtual track path (CueSheetCache style) AND keyed by physical .cue path
        var bothExist = ExplorerRevealPlanner.PlanForTrack(
            virtualTrack,
            resolveCueAudioPath: key => string.Equals(key, virtualTrack, StringComparison.OrdinalIgnoreCase) ? sameDirAudio : null,
            fileExists: p => string.Equals(p, cuePath, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(p, sameDirAudio, StringComparison.OrdinalIgnoreCase),
            directoryExists: d => string.Equals(d, @"D:\Music\Album", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, bothExist.Kind);
        Assert.Equal(@"D:\Music\Album", bothExist.FolderPath);
        Assert.Equal([cuePath, sameDirAudio], bothExist.SelectedItemPaths);

        var bothExistByCueKey = ExplorerRevealPlanner.PlanForTrack(
            virtualTrack,
            resolveCueAudioPath: key => string.Equals(key, cuePath, StringComparison.OrdinalIgnoreCase) ? sameDirAudio : null,
            fileExists: p => string.Equals(p, cuePath, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(p, sameDirAudio, StringComparison.OrdinalIgnoreCase),
            directoryExists: d => string.Equals(d, @"D:\Music\Album", StringComparison.OrdinalIgnoreCase));

        Assert.Equal([cuePath, sameDirAudio], bothExistByCueKey.SelectedItemPaths);

        // 2. Audio in another folder while .cue exists -> selects [cuePath]
        var audioInOtherFolder = ExplorerRevealPlanner.PlanForTrack(
            virtualTrack,
            resolveCueAudioPath: _ => otherDirAudio,
            fileExists: p => string.Equals(p, cuePath, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(p, otherDirAudio, StringComparison.OrdinalIgnoreCase),
            directoryExists: _ => true);

        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, audioInOtherFolder.Kind);
        Assert.Equal(@"D:\Music\Album", audioInOtherFolder.FolderPath);
        Assert.Equal([cuePath], audioInOtherFolder.SelectedItemPaths);

        // 3. Audio missing while .cue exists -> selects [cuePath]
        var audioMissing = ExplorerRevealPlanner.PlanForTrack(
            virtualTrack,
            resolveCueAudioPath: _ => sameDirAudio,
            fileExists: p => string.Equals(p, cuePath, StringComparison.OrdinalIgnoreCase),
            directoryExists: _ => true);

        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, audioMissing.Kind);
        Assert.Equal(@"D:\Music\Album", audioMissing.FolderPath);
        Assert.Equal([cuePath], audioMissing.SelectedItemPaths);

        // 4. .cue missing while audio exists -> selects [audioPath]
        var cueMissing = ExplorerRevealPlanner.PlanForTrack(
            virtualTrack,
            resolveCueAudioPath: _ => otherDirAudio,
            fileExists: p => string.Equals(p, otherDirAudio, StringComparison.OrdinalIgnoreCase),
            directoryExists: _ => true);

        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, cueMissing.Kind);
        Assert.Equal(@"D:\Music\RawAudio", cueMissing.FolderPath);
        Assert.Equal([otherDirAudio], cueMissing.SelectedItemPaths);
    }

    [Fact]
    public void PlanForTrackSelection_SameFolderAndSameCueTracks_ProducesSingleDeduplicatedPlan()
    {
        const string cuePath = @"D:\Music\Album\CDImage.cue";
        const string cueAudio = @"D:\Music\Album\CDImage.flac";
        const string bonusTrack = @"D:\Music\Album\99 - Bonus.flac";

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            cuePath,
            cueAudio,
            bonusTrack,
        };

        var plan = ExplorerRevealPlanner.PlanForTrackSelection(
            [
                @"D:\Music\Album\CDImage.cue|01",
                @"D:\Music\Album\CDImage.cue|03",
                bonusTrack,
            ],
            resolveCueAudioPath: _ => cueAudio,
            fileExists: files.Contains,
            directoryExists: d => string.Equals(d, @"D:\Music\Album", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, plan.Kind);
        Assert.Equal(@"D:\Music\Album", plan.FolderPath);
        Assert.Equal([cuePath, cueAudio, bonusTrack], plan.SelectedItemPaths);
    }

    [Fact]
    public void PlanForTrackSelection_CrossFolderWithAnchorTrack_ConvergesToAnchorFolderItems()
    {
        const string trackA = @"D:\Music\A\01.flac";
        const string trackB = @"D:\Music\B\02.flac";

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { trackA, trackB };

        var plan = ExplorerRevealPlanner.PlanForTrackSelection(
            [trackA, trackB],
            anchorTrackPath: trackB,
            fileExists: files.Contains,
            directoryExists: d => d is @"D:\Music\A" or @"D:\Music\B");

        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, plan.Kind);
        Assert.Equal(@"D:\Music\B", plan.FolderPath);
        Assert.Equal([trackB], plan.SelectedItemPaths);
    }

    [Fact]
    public void PlanForAlbum_MultiDiscSubfolders_SelectsDiscDirectoriesInCommonAlbumRoot()
    {
        const string disc1Track1 = @"D:\Music\幻燈\Disc 1\01.flac";
        const string disc1Track2 = @"D:\Music\幻燈\Disc 1\02.flac";
        const string disc2Track1 = @"D:\Music\幻燈\Disc 2\01.flac";

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            disc1Track1,
            disc1Track2,
            disc2Track1,
        };
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\Music\幻燈",
            @"D:\Music\幻燈\Disc 1",
            @"D:\Music\幻燈\Disc 2",
        };

        var plan = ExplorerRevealPlanner.PlanForAlbum(
            [disc1Track1, disc1Track2, disc2Track1],
            fileExists: files.Contains,
            directoryExists: dirs.Contains);

        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, plan.Kind);
        Assert.Equal(@"D:\Music\幻燈", plan.FolderPath);
        Assert.Equal([@"D:\Music\幻燈\Disc 1", @"D:\Music\幻燈\Disc 2"], plan.SelectedItemPaths);
    }

    [Fact]
    public void PlanForFolder_And_PlanForDirectFile_HandleExistingAndMissingTargets()
    {
        const string folder = @"D:\Music\Library";
        const string directFile = @"D:\Music\Library\cover.jpg";

        var openFolder = ExplorerRevealPlanner.PlanForFolder(
            folder,
            directoryExists: d => string.Equals(d, folder, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ExplorerRevealKind.OpenFolder, openFolder.Kind);
        Assert.Equal(folder, openFolder.FolderPath);

        var missingFolder = ExplorerRevealPlanner.PlanForFolder(
            folder,
            directoryExists: _ => false);
        Assert.Equal(ExplorerRevealKind.Unavailable, missingFolder.Kind);
        Assert.False(string.IsNullOrWhiteSpace(missingFolder.ErrorMessage));

        var selectDirect = ExplorerRevealPlanner.PlanForDirectFile(
            directFile,
            fileExists: f => string.Equals(f, directFile, StringComparison.OrdinalIgnoreCase),
            directoryExists: d => string.Equals(d, folder, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, selectDirect.Kind);
        Assert.Equal(folder, selectDirect.FolderPath);
        Assert.Equal([directFile], selectDirect.SelectedItemPaths);

        var fallbackDirect = ExplorerRevealPlanner.PlanForDirectFile(
            directFile,
            fileExists: _ => false,
            directoryExists: d => string.Equals(d, folder, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ExplorerRevealKind.OpenFolder, fallbackDirect.Kind);
        Assert.Equal(folder, fallbackDirect.FolderPath);

        var missingDirect = ExplorerRevealPlanner.PlanForDirectFile(
            directFile,
            fileExists: _ => false,
            directoryExists: _ => false);
        Assert.Equal(ExplorerRevealKind.Unavailable, missingDirect.Kind);
        Assert.False(string.IsNullOrWhiteSpace(missingDirect.ErrorMessage));
    }

    [Fact]
    public void PlanForDirectFile_DirectoryPathAndDriveRoot_OpenDirectoryDirectlyInsteadOfParent()
    {
        const string albumDir = @"D:\Music\Album";
        const string parentDir = @"D:\Music";
        const string driveRoot = @"D:\";

        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            albumDir,
            parentDir,
            driveRoot,
        };

        var albumPlan = ExplorerRevealPlanner.PlanForDirectFile(
            albumDir,
            fileExists: _ => false,
            directoryExists: dirs.Contains);

        Assert.Equal(ExplorerRevealKind.OpenFolder, albumPlan.Kind);
        Assert.Equal(albumDir, albumPlan.FolderPath);
        Assert.Empty(albumPlan.SelectedItemPaths);

        var trailingSlashPlan = ExplorerRevealPlanner.PlanForDirectFile(
            albumDir + @"\",
            fileExists: _ => false,
            directoryExists: dirs.Contains);

        Assert.Equal(ExplorerRevealKind.OpenFolder, trailingSlashPlan.Kind);
        Assert.Equal(albumDir, trailingSlashPlan.FolderPath);

        var driveRootPlan = ExplorerRevealPlanner.PlanForDirectFile(
            driveRoot,
            fileExists: _ => false,
            directoryExists: dirs.Contains);

        Assert.Equal(ExplorerRevealKind.OpenFolder, driveRootPlan.Kind);
        Assert.Equal(driveRoot, driveRootPlan.FolderPath);
        Assert.Empty(driveRootPlan.SelectedItemPaths);
    }

    [Fact]
    public void PlanForTrackSelection_CrossFolderWithDeletedAnchorInExistingAnchorDir_ReturnsAnchorOpenFolderInsteadOfUnrelatedFolder()
    {
        const string trackA = @"D:\Music\A\01.flac";
        const string trackC = @"D:\Music\C\03.flac";
        const string deletedAnchorB = @"D:\Music\B\02.flac";
        const string siblingB = @"D:\Music\B\01.flac";

        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\Music\A",
            @"D:\Music\B",
            @"D:\Music\C",
        };

        // 2-folder cross-select: anchor B/02.flac missing but dir B exists -> OpenFolder(B), never jump to A
        var twoFolderPlan = ExplorerRevealPlanner.PlanForTrackSelection(
            [trackA, deletedAnchorB],
            anchorTrackPath: deletedAnchorB,
            fileExists: f => string.Equals(f, trackA, StringComparison.OrdinalIgnoreCase),
            directoryExists: dirs.Contains);

        Assert.Equal(ExplorerRevealKind.OpenFolder, twoFolderPlan.Kind);
        Assert.Equal(@"D:\Music\B", twoFolderPlan.FolderPath);
        Assert.Empty(twoFolderPlan.SelectedItemPaths);

        // 3-folder cross-select: existing files in A and C, deleted anchor in existing B -> OpenFolder(B)
        var threeFolderPlan = ExplorerRevealPlanner.PlanForTrackSelection(
            [trackA, trackC, deletedAnchorB],
            anchorTrackPath: deletedAnchorB,
            fileExists: f => string.Equals(f, trackA, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(f, trackC, StringComparison.OrdinalIgnoreCase),
            directoryExists: dirs.Contains);

        Assert.Equal(ExplorerRevealKind.OpenFolder, threeFolderPlan.Kind);
        Assert.Equal(@"D:\Music\B", threeFolderPlan.FolderPath);
        Assert.Empty(threeFolderPlan.SelectedItemPaths);

        // When another selected sibling in anchor folder B still exists -> SelectItemsInFolder(B, [siblingB])
        var siblingInAnchorFolderPlan = ExplorerRevealPlanner.PlanForTrackSelection(
            [trackA, siblingB, deletedAnchorB],
            anchorTrackPath: deletedAnchorB,
            fileExists: f => string.Equals(f, trackA, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(f, siblingB, StringComparison.OrdinalIgnoreCase),
            directoryExists: dirs.Contains);

        Assert.Equal(ExplorerRevealKind.SelectItemsInFolder, siblingInAnchorFolderPlan.Kind);
        Assert.Equal(@"D:\Music\B", siblingInAnchorFolderPlan.FolderPath);
        Assert.Equal([siblingB], siblingInAnchorFolderPlan.SelectedItemPaths);
    }
}
