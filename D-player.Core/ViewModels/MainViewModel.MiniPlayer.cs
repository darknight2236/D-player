using CommunityToolkit.Mvvm.Input;

namespace DPlayer.ViewModels;

public sealed partial class MainViewModel
{
    public MiniPlayerSessionController MiniPlayer { get; }

    public bool IsMiniPlayerOpen => MiniPlayer.IsOpen;

    public bool IsMiniPlayerAutoOpenOnMinimize => MiniPlayer.AutoOpenOnMinimize;

    public bool IsMainWindowBackgrounded { get; private set; }

    public void SetMainWindowBackgrounded(bool backgrounded)
    {
        if (IsMainWindowBackgrounded != backgrounded)
        {
            IsMainWindowBackgrounded = backgrounded;
            OnPropertyChanged(nameof(IsMainWindowBackgrounded));
        }

        SyncDesktopLyricsSuppression();
    }

    [RelayCommand]
    public void EnterMiniPlayer() => MiniPlayer.EnterMiniMode();

    [RelayCommand]
    public void ToggleMiniPlayer() => MiniPlayer.ToggleMiniMode();

    [RelayCommand]
    public void ExitMiniPlayerAndRestore() => MiniPlayer.ExitMiniModeAndRestoreMainWindow();

    [RelayCommand]
    public void DismissMiniPlayer() => MiniPlayer.DismissMiniWindow();

    private void OnMiniPlayerStateChanged()
    {
        OnPropertyChanged(nameof(IsMiniPlayerOpen));
        OnPropertyChanged(nameof(IsMiniPlayerAutoOpenOnMinimize));
        SyncDesktopLyricsSuppression();
    }

    private void SyncDesktopLyricsSuppression()
        => DesktopLyrics.SetSuppressedByNowPlaying(
            NowPlayingSession.IsOpen && !IsMainWindowBackgrounded && !MiniPlayer.IsOpen);
}
