using DPlayer.Configuration;
using DPlayer.ViewModels;

namespace DPlayer.Views.Dialogs;

public partial class SettingsDialog
{
    private MiniPlayerDialogSnapshot? _initialMiniPlayerSnapshot;

    private void WireMiniPlayerSettings()
        => MiniPlayerSection.PreviewRequested += OnMiniPlayerPreviewRequested;

    private void UnwireMiniPlayerSettings()
        => MiniPlayerSection.PreviewRequested -= OnMiniPlayerPreviewRequested;

    private void LoadMiniPlayerSettings(AppSettings settings)
    {
        _initialMiniPlayerSnapshot = ResolveMainViewModel()?.MiniPlayer.CaptureSnapshot();
        MiniPlayerSection.Load(settings);
    }

    private void RestoreMiniPlayerSettingsOnCancel()
    {
        if (_initialMiniPlayerSnapshot is MiniPlayerDialogSnapshot snapshot)
        {
            ResolveMainViewModel()?.MiniPlayer.RestoreSnapshot(snapshot);
            _initialMiniPlayerSnapshot = null;
        }
    }

    private void ApplySavedMiniPlayerSettings(MiniPlayerSettingsDraft draft)
    {
        if (!draft.IsLoaded)
            return;

        ResolveMainViewModel()?.MiniPlayer.ApplySavedSettings(
            draft.AutoOpenOnMinimize,
            draft.ResetPosition);
        _initialMiniPlayerSnapshot = null;
    }

    private void OnMiniPlayerPreviewRequested(MiniPlayerSettingsDraft draft)
        => ResolveMainViewModel()?.MiniPlayer.PreviewSettings(
            draft.AutoOpenOnMinimize,
            draft.ResetPosition);
}
