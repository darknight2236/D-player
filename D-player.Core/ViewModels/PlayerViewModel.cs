using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Options;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>
/// 播放器 ViewModel —— 负责 transport 状态（播放/暂停/位置/音量）、EQ/频谱配置转发与断点落盘，
/// 并将输出设备、ReplayGain 与本地歌词状态委托给各自独立的领域控制器。
/// </summary>
public partial class PlayerViewModel : ObservableObject
{
    private static readonly TimeSpan LastPlayedSaveInterval = TimeSpan.FromSeconds(30);

    private readonly IPlaybackService _player;
    private readonly ISettingsPersistence _persistence;
    private readonly IOptions<AppSettings> _options;
    private readonly SpectrumSmoother _spectrumSmoother = new();
    private readonly PlayerOutputController _output;
    private readonly PlayerReplayGainController _replayGain;
    private readonly PlayerLyricsController _lyrics;

    private bool _isInitializing = true;
    private bool _suppressPersistence;
    private float _volumeBeforeMute;
    private DateTime _lastPlayedSaveUtc = DateTime.MinValue;

    /// <summary>拖动进度条时为 true —— 抑制 PositionChanged 回写，避免滑块被服务"拽回"。</summary>
    [ObservableProperty] private bool _isSeeking;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PositionNormalized))] private TimeSpan _position;
    [ObservableProperty] private TimeSpan _duration;
    [ObservableProperty] private PlayState _playState;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SampleRateText), nameof(CollapsedSubtitleText), nameof(HasCurrentTrack))] private Track? _currentTrack;
    /// <summary>封面原始字节数组；XAML 通过 BytesToBitmapImageConverter 转为 Frozen BitmapImage。</summary>
    [ObservableProperty] private byte[]? _albumArtBytes;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VolumePercentText))] private float _volume;
    [ObservableProperty] private bool _isMuted;
    /// <summary>点击主窗口关闭按钮时是否最小化到系统托盘。</summary>
    [ObservableProperty] private bool _closeToTray;

    // ====== 频谱与均衡器 ======
    [ObservableProperty] private float[] _spectrumData = new float[32];
    [ObservableProperty] private bool _spectrumEnabled = true;
    [ObservableProperty] private double _spectrumSensitivity = 1.0;
    [ObservableProperty] private int _spectrumColorTheme;
    [ObservableProperty] private double _spectrumSmoothing = 0.8;
    /// <summary>EQ 启用态；供 PlayerBar EQ 按钮激活态高亮（镜像 Shuffle/Repeat）。</summary>
    [ObservableProperty] private bool _equalizerEnabled;

    /// <summary>颜色主题列表（供 UI 绑定）。</summary>
    public string[] SpectrumColorThemes { get; } = ["紫色", "蓝色", "绿色", "彩虹"];

    // ====== 派生只读属性 ======
    public bool HasCurrentTrack => CurrentTrack is not null;

    public string SampleRateText => CurrentTrack?.SampleRate is { } sr
        ? IsAsioMode ? $"{sr:N0} Hz · ASIO" : IsExclusiveMode ? $"{sr:N0} Hz · 独占" : $"{sr:N0} Hz"
        : "";

    /// <summary>音量百分比展示文本（0%–100% 整数，供窄窗悬浮音量胶囊绑定）。</summary>
    public string VolumePercentText =>
        $"{(int)Math.Round(Math.Clamp(Volume, 0f, 1f) * 100f, MidpointRounding.AwayFromZero)}%";

    /// <summary>进度条用归一化 [0,1] 值；Duration 为 0 时返回 0 防止除零。</summary>
    public double PositionNormalized =>
        Duration.TotalSeconds > 0 ? Position.TotalSeconds / Duration.TotalSeconds : 0;

    /// <summary>收起封面态单行副信息：自动拼接非空的艺术家、采样率与已生效响度增益。</summary>
    public string CollapsedSubtitleText
    {
        get
        {
            var parts = new List<string>(3);
            var artist = CurrentTrack?.Artist?.Trim();
            if (!string.IsNullOrEmpty(artist))
                parts.Add(artist);

            var sampleRate = SampleRateText?.Trim();
            if (!string.IsNullOrEmpty(sampleRate))
                parts.Add(sampleRate);

            if (_replayGain.ShowReplayGainStatus)
                parts.Add(_replayGain.CollapsedTag);

            return parts.Count == 0 ? string.Empty : string.Join(" · ", parts);
        }
    }

    // ====== 输出设备与三态模式转发 ======

    public string? SelectedDeviceId { get => _output.SelectedDeviceId; set => _output.SelectedDeviceId = value; }
    public string? SelectedDeviceName { get => _output.SelectedDeviceName; set => _output.SelectedDeviceName = value; }
    public string? SelectedAsioDriver { get => _output.SelectedAsioDriver; set => _output.SelectedAsioDriver = value; }
    public AudioOutputMode OutputMode { get => _output.OutputMode; set => _output.OutputMode = value; }
    public bool IsExclusiveMode => _output.IsExclusiveMode;
    public bool IsAsioMode => _output.IsAsioMode;
    public bool HasCustomOutputDevice => _output.HasCustomOutputDevice;
    public bool HasCustomOutputSettings => _output.HasCustomOutputSettings;
    public string OutputDeviceToolTip => _output.OutputDeviceToolTip;

    /// <summary>输出设备不可用或断开错误事件，转发自播放服务。</summary>
    public event Action<string>? OutputDeviceError
    {
        add => _output.OutputDeviceError += value;
        remove => _output.OutputDeviceError -= value;
    }

    // ====== ReplayGain 状态与扫描横幅转发 ======

    public bool IsReplayGainEnabled { get => _replayGain.IsReplayGainEnabled; set => _replayGain.IsReplayGainEnabled = value; }
    public bool IsReplayGainActiveForCurrentTrack { get => _replayGain.IsReplayGainActiveForCurrentTrack; set => _replayGain.IsReplayGainActiveForCurrentTrack = value; }
    public bool ShowReplayGainStatus => _replayGain.ShowReplayGainStatus;
    public string ReplayGainStatusText => _replayGain.ReplayGainStatusText;
    public string? ReplayGainDetailToolTip => _replayGain.ReplayGainDetailToolTip;
    public bool IsReplayGainScanning => _replayGain.IsReplayGainScanning;
    public bool HasReplayGainScanBanner => _replayGain.HasReplayGainScanBanner;
    public double ReplayGainScanProgressPercent => _replayGain.ReplayGainScanProgressPercent;
    public string ReplayGainScanBannerText => _replayGain.ReplayGainScanBannerText;

    // ====== 本地歌词与右栏折叠封面转发 ======

    public IReadOnlyList<LyricLineItem> LyricItems { get => _lyrics.LyricItems; set => _lyrics.LyricItems = value; }
    public int ActiveLyricIndex { get => _lyrics.ActiveLyricIndex; set => _lyrics.ActiveLyricIndex = value; }
    public bool HasLyrics { get => _lyrics.HasLyrics; set => _lyrics.HasLyrics = value; }
    public bool IsSyncedLyrics { get => _lyrics.IsSyncedLyrics; set => _lyrics.IsSyncedLyrics = value; }
    public LyricsSource LyricsSource { get => _lyrics.LyricsSource; set => _lyrics.LyricsSource = value; }
    public bool IsCoverCollapsed { get => _lyrics.IsCoverCollapsed; set => _lyrics.IsCoverCollapsed = value; }

    public PlayerViewModel(
        IPlaybackService player,
        ISettingsPersistence persistence,
        IOptions<AppSettings> options,
        IAudioDeviceManager? deviceManager = null,
        ILyricsService? lyricsService = null,
        IReplayGainService? replayGainService = null)
    {
        _player = player;
        _persistence = persistence;
        _options = options;

        var syncContext = SynchronizationContext.Current;
        _output = new PlayerOutputController(
            player, persistence, deviceManager, syncContext, OnPropertyChanged,
            () => { OnPropertyChanged(nameof(SampleRateText)); OnPropertyChanged(nameof(CollapsedSubtitleText)); });
        _replayGain = new PlayerReplayGainController(
            replayGainService, () => CurrentTrack, syncContext, OnPropertyChanged,
            () => OnPropertyChanged(nameof(CollapsedSubtitleText)));
        _lyrics = new PlayerLyricsController(
            lyricsService, persistence, () => CurrentTrack, () => Position,
            () => _isInitializing || _suppressPersistence, syncContext, OnPropertyChanged);

        _player.PositionChanged += HandlePositionChanged;
        _player.StateChanged += HandleStateChanged;
        _player.DurationChanged += HandleDurationChanged;
        _player.TrackChanged += HandleTrackChanged;
        _player.PlaybackError += HandlePlaybackError;
        _player.SpectrumDataAvailable += HandleSpectrumData;

        Initialize();
    }

    private void Initialize()
    {
        AppSettings settings;
        try { settings = _persistence.LoadAsync().GetAwaiter().GetResult(); }
        catch { settings = _options.Value; }

        Volume = settings.DefaultVolume;
        CloseToTray = settings.CloseToTray;
        LoadSpectrumSettings(settings);
        LoadEqualizerSettings(settings);
        _output.Initialize(settings);
        _lyrics.Initialize(settings);
        _replayGain.Initialize(settings);
        _isInitializing = false;
    }

    // ====== 播放服务事件 handler ======

    private void HandleSpectrumData(float[] rawData)
    {
        if (!SpectrumEnabled) return;
        var smoothed = _spectrumSmoother.Smooth(rawData, SpectrumSensitivity, SpectrumSmoothing);
        if (smoothed.Length > 0)
            SpectrumData = smoothed;
    }

    private void HandlePositionChanged(TimeSpan position)
    {
        if (!IsSeeking)
            Position = position;
        TrySaveLastPlayedState();
    }

    private void HandleDurationChanged(TimeSpan duration) => Duration = duration;

    partial void OnPositionChanged(TimeSpan value) => _lyrics.UpdateActiveLine(value);

    private void HandleTrackChanged(Track? track)
    {
        AlbumArtBytes = track?.AlbumArt;
        CurrentTrack = track;
        _replayGain.SyncForTrack(track);
        _lyrics.OnTrackChanged(track);
        SaveLastPlayedState();
    }

    private void HandleStateChanged(PlayState state)
    {
        PlayState = state;
        if (state != PlayState.Playing)
            SaveLastPlayedState();
    }

    private void HandlePlaybackError(string error) { }

    // ====== 断点续播落盘 ======

    public void SaveLastPlayedState()
    {
        var track = _player.CurrentTrack;
        if (track is null) return;

        var position = _player.Position;
        _lastPlayedSaveUtc = DateTime.UtcNow;
        _ = _persistence.UpdateAsync(s => s with
        {
            LastPlayedPath = track.FilePath,
            LastPlayedPositionSeconds = position.TotalSeconds
        });
    }

    private void TrySaveLastPlayedState()
    {
        if (_player.State != PlayState.Playing) return;
        if (DateTime.UtcNow - _lastPlayedSaveUtc < LastPlayedSaveInterval) return;
        SaveLastPlayedState();
    }

    // ====== Transport 与控制命令 ======

    [RelayCommand]
    private void SeekStarted() => IsSeeking = true;

    [RelayCommand]
    private void SeekCompleted(double normalized)
    {
        IsSeeking = false;
        _player.Seek(TimeSpan.FromSeconds(normalized * Duration.TotalSeconds));
    }

    public void SeekTo(TimeSpan position)
    {
        if (IsSeeking || CurrentTrack is null || Duration <= TimeSpan.Zero)
            return;

        var target = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0L, Duration.Ticks));
        Position = target;
        _player.Seek(target);
    }

    public void SeekByOffset(TimeSpan delta)
    {
        if (IsSeeking || CurrentTrack is null || Duration <= TimeSpan.Zero || delta == TimeSpan.Zero)
            return;

        var rawTicks = (Int128)Position.Ticks + delta.Ticks;
        var clampedTicks = rawTicks <= 0 ? 0L : rawTicks >= Duration.Ticks ? Duration.Ticks : (long)rawTicks;
        var target = TimeSpan.FromTicks(clampedTicks);
        Position = target;
        _player.Seek(target);
    }

    [RelayCommand]
    private void PlayPause()
    {
        if (PlayState == PlayState.Playing) _player.Pause();
        else _player.Play();
    }

    [RelayCommand]
    private void ToggleMute()
    {
        if (IsMuted) { IsMuted = false; Volume = _volumeBeforeMute; }
        else { _volumeBeforeMute = Volume; IsMuted = true; Volume = 0f; }
    }

    [RelayCommand] private void ToggleSpectrum() => SpectrumEnabled = !SpectrumEnabled;
    [RelayCommand] private void CancelReplayGainScan() => _replayGain.CancelScan();
    [RelayCommand] private void ToggleCoverCollapsed() => _lyrics.ToggleCoverCollapsed();

    [RelayCommand]
    private void SeekToLyricLine(LyricLineItem? item)
    {
        if (_lyrics.IsSyncedLyrics && item?.Timestamp is { } timestamp)
            SeekTo(timestamp);
    }

    // ====== 输出设备 / ReplayGain / 歌词方法转发 ======

    public IReadOnlyList<AudioDeviceInfo> GetAvailableOutputDevices() => _output.GetAvailableOutputDevices();
    public IReadOnlyList<string> GetAvailableAsioDrivers() => _output.GetAvailableAsioDrivers();
    public Task OpenAsioControlPanelAsync(string driverName) => _output.OpenAsioControlPanelAsync(driverName);
    public Task SelectOutputDeviceAsync(string? deviceId, string? deviceName = null) => _output.SelectOutputDeviceAsync(deviceId, deviceName);
    public Task SelectAsioDriverAsync(string? driverName) => _output.SelectAsioDriverAsync(driverName);
    public Task SelectOutputModeAsync(AudioOutputMode mode) => _output.SelectOutputModeAsync(mode);

    public Task ApplyDialogOutputDeviceAsync(
        string? deviceId,
        string? deviceName = null,
        AudioOutputMode outputMode = AudioOutputMode.WasapiShared,
        string? asioDriver = null,
        bool updateAsioDriver = false)
        => _output.ApplyDialogOutputDeviceAsync(deviceId, deviceName, outputMode, asioDriver, updateAsioDriver);

    public void ApplyReplayGainSettings(ReplayGainConfig config) => _replayGain.ApplySettings(config);
    public void ReloadCurrentLyrics() => _lyrics.ReloadCurrentLyrics();

    // ====== 音量 / 频谱 / EQ 副作用与设置同步 ======

    partial void OnVolumeChanged(float value)
    {
        _player.Volume = value;
        if (_isInitializing || _suppressPersistence) return;
        if (IsMuted && value > 0f) IsMuted = false;
        _ = _persistence.UpdateAsync(s => s with { DefaultVolume = value });
    }

    public void AdjustVolumeByStep(float delta)
    {
        if (!float.IsFinite(delta) || delta == 0f) return;
        Volume = Math.Clamp(Volume + delta, 0f, 1f);
    }

    partial void OnSpectrumEnabledChanged(bool value)
    {
        _player.SpectrumConfig = _player.SpectrumConfig with { Enabled = value };
        SaveSpectrumSettings();
    }

    partial void OnSpectrumSensitivityChanged(double value) => SaveSpectrumSettings();
    partial void OnSpectrumColorThemeChanged(int value) => SaveSpectrumSettings();
    partial void OnSpectrumSmoothingChanged(double value) => SaveSpectrumSettings();

    partial void OnEqualizerEnabledChanged(bool value)
    {
        _player.EqualizerConfig = _player.EqualizerConfig with { Enabled = value };
        if (_isInitializing) return;
        _ = _persistence.UpdateAsync(s => s with { EqualizerEnabled = value });
    }

    private void SaveSpectrumSettings()
    {
        if (_isInitializing || _suppressPersistence) return;
        _ = _persistence.UpdateAsync(s => s with
        {
            SpectrumEnabled = SpectrumEnabled,
            SpectrumSensitivity = SpectrumSensitivity,
            SpectrumColorTheme = SpectrumColorTheme,
            SpectrumSmoothing = SpectrumSmoothing
        });
    }

    public void ApplyDialogSettings(
        float volume,
        bool spectrumEnabled,
        double sensitivity,
        int colorTheme,
        double smoothing,
        bool closeToTray = false)
    {
        var previous = _suppressPersistence;
        _suppressPersistence = true;
        try
        {
            Volume = volume;
            CloseToTray = closeToTray;
            SpectrumEnabled = spectrumEnabled;
            SpectrumSensitivity = sensitivity;
            SpectrumColorTheme = colorTheme;
            SpectrumSmoothing = smoothing;
        }
        finally
        {
            _suppressPersistence = previous;
        }
    }

    private void LoadSpectrumSettings(AppSettings settings)
    {
        SpectrumEnabled = settings.SpectrumEnabled;
        SpectrumSensitivity = settings.SpectrumSensitivity;
        SpectrumColorTheme = settings.SpectrumColorTheme;
        SpectrumSmoothing = settings.SpectrumSmoothing;
    }

    private void LoadEqualizerSettings(AppSettings settings)
    {
        EqualizerEnabled = settings.EqualizerEnabled;
        _player.EqualizerConfig = EqualizerConfig.Create(
            settings.EqualizerEnabled, settings.EqualizerPreamp, settings.EqualizerBands, settings.EqualizerPreset);
    }

    public async Task CleanupAsync()
    {
        _player.PositionChanged -= HandlePositionChanged;
        _player.StateChanged -= HandleStateChanged;
        _player.DurationChanged -= HandleDurationChanged;
        _player.TrackChanged -= HandleTrackChanged;
        _player.PlaybackError -= HandlePlaybackError;
        _player.SpectrumDataAvailable -= HandleSpectrumData;

        _output.Dispose();
        _lyrics.Dispose();
        _replayGain.Dispose();

        SaveLastPlayedState();
        await _persistence.UpdateAsync(s => s with { DefaultVolume = Volume });
    }
}
