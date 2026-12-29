using DPlayer.Views.MiniPlayer;

namespace DPlayer.Views;

public partial class MainWindow
{
    private MiniPlayerWindowHost? _miniPlayerHost;

    private void InitializeMiniPlayerHost()
        => _miniPlayerHost = new MiniPlayerWindowHost(this, _vm, () => HasOpenModalChild, RestoreFromTray);

    private void NotifyMiniPlayerMainWindowRestored()
        => _miniPlayerHost?.NotifyMainWindowRestored();

    private void NotifyMiniPlayerMainWindowHiddenToTray()
        => _miniPlayerHost?.NotifyMainWindowHiddenToTray();

    private void DisposeMiniPlayerHost()
    {
        _miniPlayerHost?.Dispose();
        _miniPlayerHost = null;
    }
}
