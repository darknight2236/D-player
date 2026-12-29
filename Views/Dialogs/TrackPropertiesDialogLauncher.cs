using System.Windows;
using System.Windows.Interop;
using DPlayer;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Views.Shell;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// 统一协调曲目属性弹窗与资源管理器文件定位动作。
/// 置于 <c>DPlayer.Views.Dialogs</c> 命名空间（零 <c>DPlayer.Views</c> / <c>DPlayer.Views.Controls</c> 引用），保持 <c>M2 = 0</c>。
/// </summary>
public static class TrackPropertiesDialogLauncher
{
    public static void ShowForTracks(Window? owner, IReadOnlyList<Track> tracks)
    {
        if (tracks is null || tracks.Count == 0)
            return;

        var validTracks = tracks
            .Where(static t => t is not null && !string.IsNullOrWhiteSpace(t.FilePath))
            .ToArray();
        if (validTracks.Length == 0)
            return;

        var safeOwner = ResolveSafeOwner(owner);
        var dialog = new TrackPropertiesDialog(validTracks, TryResolveInspectorService())
        {
            Owner = safeOwner,
            WindowStartupLocation = safeOwner is not null
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen,
        };
        dialog.ShowDialog();
    }

    public static void ShowForSingleTrack(Window? owner, Track? track)
    {
        if (track is null || string.IsNullOrWhiteSpace(track.FilePath))
            return;

        ShowForTracks(owner, [track]);
    }

    public static void RevealTracks(Window? owner, IReadOnlyList<Track> tracks, Track? anchorTrack = null)
    {
        var safeTracks = tracks ?? [];
        var inspector = TryResolveInspectorService();
        ExplorerRevealPlan plan;
        if (inspector is not null)
        {
            plan = inspector.PlanRevealForTracks(safeTracks, anchorTrack);
        }
        else
        {
            var trackPaths = safeTracks
                .Where(static t => t is not null && !string.IsNullOrWhiteSpace(t.FilePath))
                .Select(static t => t.FilePath)
                .ToArray();
            plan = ExplorerRevealPlanner.PlanForTrackSelection(trackPaths, anchorTrack?.FilePath);
        }

        ExecuteRevealPlan(owner, plan);
    }

    public static void RevealAlbum(Window? owner, IReadOnlyList<Track> albumTracks)
    {
        var safeAlbumTracks = albumTracks ?? [];
        var inspector = TryResolveInspectorService();
        ExplorerRevealPlan plan;
        if (inspector is not null)
        {
            plan = inspector.PlanRevealForAlbum(safeAlbumTracks);
        }
        else
        {
            var albumPaths = safeAlbumTracks
                .Where(static t => t is not null && !string.IsNullOrWhiteSpace(t.FilePath))
                .Select(static t => t.FilePath)
                .ToArray();
            plan = ExplorerRevealPlanner.PlanForAlbum(albumPaths);
        }

        ExecuteRevealPlan(owner, plan);
    }

    public static void RevealFolder(Window? owner, string? folderPath)
    {
        var plan = ExplorerRevealPlanner.PlanForFolder(folderPath);
        ExecuteRevealPlan(owner, plan);
    }

    public static void RevealDirectFile(Window? owner, string? filePath)
    {
        var plan = ExplorerRevealPlanner.PlanForDirectFile(filePath);
        ExecuteRevealPlan(owner, plan);
    }

    private static void ExecuteRevealPlan(Window? owner, ExplorerRevealPlan plan)
    {
        if (!WindowsExplorerLauncher.TryExecute(plan, out var errorMessage))
        {
            owner = ResolveSafeOwner(owner);
            ConfirmDialog.ShowInfo(owner, "定位文件", errorMessage ?? "无法打开文件所在位置。");
        }
    }

    private static ITrackInspectorService? TryResolveInspectorService()
    {
        try
        {
            return App.GetService<ITrackInspectorService>();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static Window? ResolveSafeOwner(Window? owner)
    {
        if (owner is null || !owner.IsVisible)
            return null;

        return new WindowInteropHelper(owner).Handle != nint.Zero ? owner : null;
    }
}
