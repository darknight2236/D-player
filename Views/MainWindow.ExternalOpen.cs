using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.Views;

/// <summary>
/// 主窗口单实例外部打开 IPC 消费与窗口唤醒桥接（Phase 49）。
/// </summary>
public partial class MainWindow
{
    private bool _externalOpenBridgeSubscribed;

    private void InitializeExternalOpenBridge(SingleInstancePipeServer? ipcServer)
    {
        if (!_externalOpenBridgeSubscribed)
        {
            _vm.ExternalLaunchWakeRequested += OnExternalLaunchWakeRequested;
            _externalOpenBridgeSubscribed = true;
        }

        ipcServer?.AttachConsumer(args =>
        {
            if (_isClosing)
                return;

            if (Dispatcher.CheckAccess())
                _vm.SubmitExternalLaunchArguments(args);
            else
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!_isClosing)
                        _vm.SubmitExternalLaunchArguments(args);
                });
        });
    }

    private void DisposeExternalOpenBridge()
    {
        if (!_externalOpenBridgeSubscribed)
            return;

        _vm.ExternalLaunchWakeRequested -= OnExternalLaunchWakeRequested;
        _externalOpenBridgeSubscribed = false;
    }

    private void OnExternalLaunchWakeRequested(ExternalLaunchWakeAction action)
    {
        if (_isClosing)
            return;

        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => OnExternalLaunchWakeRequested(action));
            return;
        }

        if (_isClosing)
            return;

        switch (action)
        {
            case ExternalLaunchWakeAction.RestoreMainWindow:
                RestoreFromTray();
                break;

            case ExternalLaunchWakeAction.KeepMiniPlayer:
                break;

            case ExternalLaunchWakeAction.None:
                break;
        }
    }
}
