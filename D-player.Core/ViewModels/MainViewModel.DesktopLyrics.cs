using CommunityToolkit.Mvvm.Input;

namespace DPlayer.ViewModels;

public sealed partial class MainViewModel
{
    public DesktopLyricsSessionController DesktopLyrics { get; }

    public bool IsDesktopLyricsEnabled => DesktopLyrics.IsEnabled;

    public bool IsDesktopLyricsLocked => DesktopLyrics.IsLocked;

    public bool IsDesktopLyricsEffectiveVisible => DesktopLyrics.IsEffectiveVisible;

    [RelayCommand]
    public void ToggleDesktopLyrics() => DesktopLyrics.ToggleEnabled();

    [RelayCommand]
    public void ToggleDesktopLyricsLock() => DesktopLyrics.ToggleLocked();

    public void SetDesktopLyricsEnabled(bool enabled) => DesktopLyrics.SetEnabled(enabled);

    private void OnDesktopLyricsStateChanged()
    {
        OnPropertyChanged(nameof(IsDesktopLyricsEnabled));
        OnPropertyChanged(nameof(IsDesktopLyricsLocked));
        OnPropertyChanged(nameof(IsDesktopLyricsEffectiveVisible));
    }
}
