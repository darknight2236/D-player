using System.Windows;
using DPlayer;
using DPlayer.Services;
using DPlayer.ViewModels;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// 统一打开设置对话框并在保存后按需触发音乐库根目录变更刷新。
/// 置于 DPlayer.Views.Dialogs 命名空间以保持 M2 = 0 循环依赖。
/// </summary>
public static class SettingsDialogLauncher
{
    public static bool Show(Window? owner)
    {
        var persistence = App.GetService<ISettingsPersistence>();
        var playbackService = App.GetService<IPlaybackService>();
        var fileDialog = App.GetService<IFileDialogService>();
        var replayGainService = App.GetService<IReplayGainService>();
        var main = owner?.DataContext as MainViewModel;
        // PlayerViewModel 为 Transient，不回退到 DI 新建游离实例。
        var playerViewModel = main?.Player;
        var libraryViewModel = main?.Library ?? App.GetService<LibraryViewModel>();

        var saved = SettingsDialog.Show(
            owner,
            persistence,
            playbackService,
            playerViewModel,
            fileDialog,
            replayGainService,
            libraryViewModel);

        if (saved)
        {
            // 只有库根目录真的变了才重扫；频谱/音量保存不应触发整库刷新
            _ = libraryViewModel.RefreshIfRootsChangedAsync();
        }

        return saved;
    }
}
