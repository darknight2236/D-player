namespace DPlayer.Views.Controls;

/// <summary>
/// 专辑详情页曲目定位与脉冲高亮扩展（Phase 48），保持主代码文件低于契约行数上限。
/// </summary>
public partial class LibraryAlbumDetailView
{
    public void ScrollAndFlashTrack(int trackIndex)
    {
        var targetRow = _albumTrackRows.FirstOrDefault(row => row.Index == trackIndex);
        if (targetRow is null)
            return;

        LocateHighlightAnimator.ScrollAndPulseListBoxItem(AlbumTracksList, targetRow);
    }
}
