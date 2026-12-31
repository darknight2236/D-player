using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;
using DPlayer.Views.Animation;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// 设置对话框协调壳。模态显示，组合音频输出、响度均衡与目录列表子区块，并统一处理原子保存与取消音量回滚。
/// 与 PromptDialog 模式一致：静态 Show() 工厂 + modal ShowDialog()。
/// </summary>
public partial class SettingsDialog : Window
{
    private readonly ISettingsPersistence _persistence;
    private readonly IPlaybackService _playbackService;
    private readonly PlayerViewModel? _playerViewModel;

    private float _initialPlaybackVolume;
    private bool _initialVolumeCaptured;
    private bool _volumeChangedSinceOpen;
    private readonly AppThemeMode _initialThemeMode;
    private readonly bool _initialEnableAcrylic;
    private DesktopLyricsDialogSnapshot? _initialDesktopLyricsSnapshot;

    private AudioOutputDeviceOption? _savedOutputSelection;
    private string? _savedAsioDriver;
    private bool _hasSavedAsioDriver;
    private AudioOutputMode? _savedOutputMode;

    private readonly RadioButton[] _tabButtons;
    private readonly FrameworkElement[] _tabPages;
    private int _activeTabIndex;

    public SettingsDialog(
        ISettingsPersistence persistence,
        IPlaybackService playbackService,
        PlayerViewModel? playerViewModel,
        IFileDialogService fileDialog,
        IReplayGainService? replayGainService = null,
        LibraryViewModel? libraryViewModel = null)
    {
        ArgumentNullException.ThrowIfNull(persistence);
        ArgumentNullException.ThrowIfNull(playbackService);
        ArgumentNullException.ThrowIfNull(fileDialog);

        _persistence = persistence;
        _playbackService = playbackService;
        _playerViewModel = playerViewModel;

        _initialPlaybackVolume = _playbackService.Volume;
        _initialVolumeCaptured = true;
        _initialThemeMode = ThemeManager.ConfiguredMode;
        _initialEnableAcrylic = ThemeManager.EnableAcrylicBackdrop;

        InitializeComponent();

        _tabButtons =
        [
            TabGeneralButton,
            TabAudioButton,
            TabLibraryButton,
            TabVisualizerButton,
            TabShortcutsButton,
        ];
        _tabPages =
        [
            PageGeneral,
            PageAudio,
            PageLibrary,
            PageVisualizer,
            PageShortcuts,
        ];
        ApplyActiveTab(0, animate: false);

        var maxHeight = Math.Max(360, SystemParameters.WorkArea.Height - 40);
        MaxHeight = maxHeight;
        Height = Math.Min(560, maxHeight);

        AppearanceSection.PreviewRequested += OnAppearancePreviewRequested;
        DesktopLyricsSection.PreviewRequested += OnDesktopLyricsPreviewRequested;
        WireMiniPlayerSettings();

        LibraryFoldersEditor.FileDialogService = fileDialog;
        LyricsFoldersEditor.FileDialogService = fileDialog;

        AudioOutputSection.Initialize(playerViewModel);
        AudioOutputSection.ControlPanelBusyChanged += OnControlPanelBusyChanged;

        ReplayGainSection.Initialize(
            replayGainService,
            libraryViewModel,
            () => LibraryFoldersEditor.HasChanges);

        SensitivitySlider.ValueChanged += (_, args) =>
            SensitivityValue.Text = args.NewValue.ToString("F1");
        SmoothingSlider.ValueChanged += (_, args) =>
            SmoothingValue.Text = args.NewValue.ToString("F2");

        NowPlayingIdleTimeoutComboBox.ItemsSource = NowPlayingIdleCatalog.All;
        NowPlayingIdleTimeoutComboBox.SelectedValue = NowPlayingIdleCatalog.DefaultIdleSeconds;

        Loaded += OnLoaded;
    }

    /// <summary>
    /// 模态显示设置对话框。owner 用于居中。
    /// 返回 true = 用户保存，false = 取消/关闭。
    /// </summary>
    public static bool Show(
        Window? owner,
        ISettingsPersistence persistence,
        IPlaybackService playbackService,
        PlayerViewModel? playerViewModel,
        IFileDialogService fileDialog,
        IReplayGainService? replayGainService = null,
        LibraryViewModel? libraryViewModel = null)
    {
        var dlg = new SettingsDialog(
            persistence, playbackService, playerViewModel, fileDialog,
            replayGainService, libraryViewModel)
        {
            Owner = owner,
        };
        var saved = dlg.ShowDialog() == true;
        if (saved && playerViewModel is not null &&
            (dlg._savedOutputSelection is not null || dlg._savedOutputMode is not null || dlg._hasSavedAsioDriver))
        {
            var selection = dlg._savedOutputSelection
                ?? new AudioOutputDeviceOption(playerViewModel.SelectedDeviceId, playerViewModel.SelectedDeviceName, "");
            var savedMode = dlg._savedOutputMode ?? playerViewModel.OutputMode;
            _ = ApplySavedOutputDeviceAsync(
                owner,
                playerViewModel,
                selection,
                savedMode,
                dlg._savedAsioDriver,
                dlg._hasSavedAsioDriver);
        }

        return saved;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.RegisterWindow(this, isDialog: true);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (AudioOutputSection.IsOpeningControlPanel)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);

        if (!e.Cancel && DialogResult != true)
        {
            if (_initialVolumeCaptured)
                _playbackService.Volume = _initialPlaybackVolume;

            ThemeManager.Apply(_initialThemeMode, _initialEnableAcrylic);

            if (_initialDesktopLyricsSnapshot is DesktopLyricsDialogSnapshot snapshot)
            {
                ResolveMainViewModel()?.DesktopLyrics.RestoreSnapshot(snapshot);
                _initialDesktopLyricsSnapshot = null;
            }
            RestoreMiniPlayerSettingsOnCancel();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        AppearanceSection.PreviewRequested -= OnAppearancePreviewRequested;
        DesktopLyricsSection.PreviewRequested -= OnDesktopLyricsPreviewRequested;
        UnwireMiniPlayerSettings();
        AudioOutputSection.ControlPanelBusyChanged -= OnControlPanelBusyChanged;
        ReplayGainSection.Cleanup();
        base.OnClosed(e);
    }

    private static async Task ApplySavedOutputDeviceAsync(
        Window? owner,
        PlayerViewModel playerViewModel,
        AudioOutputDeviceOption selection,
        AudioOutputMode savedMode,
        string? savedAsioDriver,
        bool updateAsioDriver)
    {
        try
        {
            await playerViewModel.ApplyDialogOutputDeviceAsync(
                selection.Id,
                selection.Name,
                savedMode,
                savedAsioDriver,
                updateAsioDriver);
        }
        catch (Exception ex)
        {
            if (owner is { IsLoaded: true })
                ConfirmDialog.ShowError(owner, "错误", $"切换输出设备失败：{ex.Message}");
            else if (owner is null)
                ConfirmDialog.ShowError(null, "错误", $"切换输出设备失败：{ex.Message}");
            else
                System.Diagnostics.Trace.TraceError(ex.ToString());
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_volumeChangedSinceOpen)
        {
            _initialPlaybackVolume = _playbackService.Volume;
            _initialVolumeCaptured = true;
        }

        try
        {
            var settings = await _persistence.LoadAsync().ConfigureAwait(true);
            AppearanceSection.Load(settings);
            VolumeSlider.Value = settings.DefaultVolume;
            VolumePercent.Text = $"{settings.DefaultVolume:P0}";
            CloseToTrayCheckBox.IsChecked = settings.CloseToTray;
            NowPlayingAutoOpenCheckBox.IsChecked = settings.NowPlayingAutoOpenEnabled;
            NowPlayingIdleTimeoutComboBox.SelectedValue = NowPlayingIdleCatalog.NormalizeSeconds(settings.NowPlayingAutoOpenIdleSeconds);
            _initialDesktopLyricsSnapshot = ResolveMainViewModel()?.DesktopLyrics.CaptureSnapshot();
            DesktopLyricsSection.Load(settings);
            LoadMiniPlayerSettings(settings);

            SpectrumEnabledCheckBox.IsChecked = settings.SpectrumEnabled;
            SensitivitySlider.Value = settings.SpectrumSensitivity;
            ColorThemeComboBox.SelectedIndex = settings.SpectrumColorTheme;
            SmoothingSlider.Value = settings.SpectrumSmoothing;
            SensitivityValue.Text = settings.SpectrumSensitivity.ToString("F1");
            SmoothingValue.Text = settings.SpectrumSmoothing.ToString("F2");

            LibraryFoldersEditor.Load(settings.LibraryFolders);
            LyricsFoldersEditor.Load(settings.LyricsFolders);
            ReplayGainSection.Load(settings);
            AudioOutputSection.Load(settings);
            FluentMotion.LockCrispTextSubtree(this);
        }
        catch
        {
            // settings.json missing/corrupt → slider stays at XAML default (0), acceptable
        }
    }

    private static void OnAppearancePreviewRequested(AppThemeMode mode, bool enableAcrylic)
        => ThemeManager.Apply(mode, enableAcrylic);

    private MainViewModel? ResolveMainViewModel() => Owner?.DataContext as MainViewModel;

    private void OnDesktopLyricsPreviewRequested(DesktopLyricsSettingsDraft draft)
        => ResolveMainViewModel()?.DesktopLyrics.PreviewSettings(
            draft.IsEnabled, draft.IsLocked, draft.FontSize, draft.PaletteKey, draft.ResetPosition);

    private void OnControlPanelBusyChanged(object? sender, bool busy)
    {
        DialogTitleBar.IsEnabled = !busy;
        SettingsTabBar.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy;
        CancelButton.IsEnabled = !busy;
    }

    private void SettingsTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_tabPages is null || sender is not RadioButton { Tag: string tagText } || !int.TryParse(tagText, out var index))
            return;

        ApplyActiveTab(index, animate: IsLoaded);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || (Keyboard.Modifiers & ModifierKeys.Control) == 0 || AudioOutputSection.IsOpeningControlPanel)
            return;

        var step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1;
        var next = (_activeTabIndex + step + _tabButtons.Length) % _tabButtons.Length;
        _tabButtons[next].IsChecked = true;
        e.Handled = true;
    }

    private void ApplyActiveTab(int index, bool animate = false)
    {
        if (index < 0 || index >= _tabPages.Length)
            return;

        var previousIndex = _activeTabIndex;
        _activeTabIndex = index;
        for (var i = 0; i < _tabPages.Length; i++)
            _tabPages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        SettingsContentScrollViewer?.ScrollToVerticalOffset(0);

        if (animate && IsLoaded && previousIndex != index)
        {
            var offsetX = MotionTransitionPlanner.ComputeTabOffsetX(previousIndex, index);
            FluentMotion.PlayEntrance(_tabPages[index], offsetX, 0.0, FluentMotion.TabSwitchDuration);
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _volumeChangedSinceOpen = true;
        if (VolumePercent != null)
            VolumePercent.Text = $"{e.NewValue:P0}";

        // 实时调整播放音量；若用户未保存并取消/关闭弹窗，OnClosing 会自动回滚。
        _playbackService.Volume = (float)e.NewValue;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (AudioOutputSection.IsOpeningControlPanel)
            return;

        try
        {
            var appearanceDraft = AppearanceSection.CaptureDraft();
            var desktopLyricsDraft = DesktopLyricsSection.CaptureDraft();
            var miniPlayerDraft = MiniPlayerSection.CaptureDraft();
            var outputDraft = AudioOutputSection.CaptureDraft();
            var replayGainDraft = ReplayGainSection.CaptureDraft();
            var lyricsFoldersChanged = LyricsFoldersEditor.HasChanges;

            var volume = (float)VolumeSlider.Value;
            var closeToTray = CloseToTrayCheckBox.IsChecked ?? false;
            var autoOpenEnabled = NowPlayingAutoOpenCheckBox.IsChecked == true;
            var autoOpenSeconds = NowPlayingIdleCatalog.NormalizeSeconds(
                NowPlayingIdleTimeoutComboBox.SelectedValue is int v ? v : NowPlayingIdleCatalog.DefaultIdleSeconds);
            var spectrumEnabled = SpectrumEnabledCheckBox.IsChecked ?? true;
            var spectrumSensitivity = SensitivitySlider.Value;
            var spectrumColorTheme = ColorThemeComboBox.SelectedIndex;
            var spectrumSmoothing = SmoothingSlider.Value;

            await _persistence.UpdateAsync(s => ReplayGainSettingsSection.ApplyToSettings(s with
            {
                ThemeMode = appearanceDraft.IsLoaded ? appearanceDraft.ThemeMode.ToSettingValue() : s.ThemeMode,
                EnableAcrylicBackdrop = appearanceDraft.IsLoaded ? appearanceDraft.EnableAcrylicBackdrop : s.EnableAcrylicBackdrop,

                DefaultVolume = volume,
                CloseToTray = closeToTray,
                NowPlayingAutoOpenEnabled = autoOpenEnabled,
                NowPlayingAutoOpenIdleSeconds = autoOpenSeconds,

                DesktopLyricsEnabled = desktopLyricsDraft.IsLoaded ? desktopLyricsDraft.IsEnabled : s.DesktopLyricsEnabled,
                DesktopLyricsLocked = desktopLyricsDraft.IsLoaded ? desktopLyricsDraft.IsLocked : s.DesktopLyricsLocked,
                DesktopLyricsFontSize = desktopLyricsDraft.IsLoaded ? desktopLyricsDraft.FontSize : s.DesktopLyricsFontSize,
                DesktopLyricsPalette = desktopLyricsDraft.IsLoaded ? desktopLyricsDraft.PaletteKey : s.DesktopLyricsPalette,
                DesktopLyricsLeft = desktopLyricsDraft.IsLoaded && desktopLyricsDraft.ResetPosition ? null : s.DesktopLyricsLeft,
                DesktopLyricsTop = desktopLyricsDraft.IsLoaded && desktopLyricsDraft.ResetPosition ? null : s.DesktopLyricsTop,
                DesktopLyricsWidth = desktopLyricsDraft.IsLoaded && desktopLyricsDraft.ResetPosition ? DesktopLyricsLayoutPolicy.DefaultWidth : s.DesktopLyricsWidth,

                MiniPlayerAutoOpenOnMinimize = miniPlayerDraft.IsLoaded ? miniPlayerDraft.AutoOpenOnMinimize : s.MiniPlayerAutoOpenOnMinimize,
                MiniPlayerLeft = miniPlayerDraft.IsLoaded && miniPlayerDraft.ResetPosition ? null : s.MiniPlayerLeft,
                MiniPlayerTop = miniPlayerDraft.IsLoaded && miniPlayerDraft.ResetPosition ? null : s.MiniPlayerTop,

                SpectrumEnabled = spectrumEnabled,
                SpectrumSensitivity = spectrumSensitivity,
                SpectrumColorTheme = spectrumColorTheme,
                SpectrumSmoothing = spectrumSmoothing,

                // 加载失败时草稿未标记为已加载，保护既有配置不被空列表覆盖。
                LibraryFolders = LibraryFoldersEditor.GetFoldersToSave(s.LibraryFolders),
                LyricsFolders = LyricsFoldersEditor.GetFoldersToSave(s.LyricsFolders),

                // 原子保存 WASAPI 与 ASIO 双轨输出偏好及三态输出模式。
                PreferredDeviceId = outputDraft.IsDeviceLoaded ? outputDraft.WasapiSelection.Id : s.PreferredDeviceId,
                PreferredDeviceName = outputDraft.IsDeviceLoaded
                    ? (outputDraft.WasapiSelection.Id is null ? null : outputDraft.WasapiSelection.Name)
                    : s.PreferredDeviceName,
                PreferredAsioDriver = outputDraft.IsDeviceLoaded ? outputDraft.AsioDriver : s.PreferredAsioDriver,
                OutputMode = outputDraft.IsModeLoaded ? outputDraft.OutputMode.ToSettingValue() : s.OutputMode,
            }, replayGainDraft));

            if (appearanceDraft.IsLoaded)
                ThemeManager.Apply(appearanceDraft.ThemeMode, appearanceDraft.EnableAcrylicBackdrop);

            // 同步更新 PlayerViewModel 与 MainViewModel 属性，使 UI 与自动进入设置立即反映新值；持久化已由上面的 UpdateAsync 完成。
            _playerViewModel?.ApplyDialogSettings(
                volume, spectrumEnabled, spectrumSensitivity, spectrumColorTheme, spectrumSmoothing, closeToTray);
            var mainViewModel = ResolveMainViewModel();
            mainViewModel?.ApplyNowPlayingAutoOpenSettings(autoOpenEnabled, autoOpenSeconds);
            if (desktopLyricsDraft.IsLoaded)
            {
                mainViewModel?.DesktopLyrics.ApplySavedSettings(
                    desktopLyricsDraft.IsEnabled, desktopLyricsDraft.IsLocked, desktopLyricsDraft.FontSize, desktopLyricsDraft.PaletteKey, desktopLyricsDraft.ResetPosition);
                _initialDesktopLyricsSnapshot = null;
            }
            ApplySavedMiniPlayerSettings(miniPlayerDraft);

            if (replayGainDraft is { } savedRgConfig)
                _playerViewModel?.ApplyReplayGainSettings(savedRgConfig);

            if (lyricsFoldersChanged)
                _playerViewModel?.ReloadCurrentLyrics();

            if (outputDraft.IsDeviceLoaded)
            {
                _savedOutputSelection = outputDraft.WasapiSelection;
                _savedAsioDriver = outputDraft.AsioDriver;
                _hasSavedAsioDriver = true;
            }

            if (outputDraft.IsModeLoaded)
                _savedOutputMode = outputDraft.OutputMode;

            DialogResult = true;
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowError(this, "错误", $"保存设置失败：{ex.Message}");
        }
    }
}
