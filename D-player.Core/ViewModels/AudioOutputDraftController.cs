using DPlayer.Models;

namespace DPlayer.ViewModels;

/// <summary>
/// 音频输出设备/驱动下拉项（供设置弹窗与 PlayerBar 输出菜单共享）。
/// </summary>
public sealed record AudioOutputDeviceOption(
    string? Id,
    string? Name,
    string DisplayName,
    bool IsOfflinePlaceholder = false)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// 音频输出模式选项。
/// </summary>
public sealed record AudioOutputModeOption(
    AudioOutputMode Mode,
    string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// 某输出模式下构建完成的设备/驱动选项快照与推荐选中态。
/// </summary>
public sealed record AudioOutputDeviceList(
    IReadOnlyList<AudioOutputDeviceOption> Options,
    AudioOutputDeviceOption SelectedOption,
    bool IsEnabled);

/// <summary>
/// WASAPI/ASIO 双轨输出草稿与文案格式化控制器（100% WPF-free，供 SettingsDialog 与 PlayerBar 共享）。
/// </summary>
public sealed class AudioOutputDraftController
{
    public const string SharedModeDisplayName = "WASAPI 共享模式";
    public const string ExclusiveModeDisplayName = "WASAPI 独占模式";
    public const string AsioModeDisplayName = "ASIO 模式";

    public const string SharedModeHint =
        "WASAPI 共享模式 · 与其他应用混音输出，指定设备未连接时不会自动外放到其他设备";

    public const string ExclusiveModeHint =
        "WASAPI 独占模式 · 绕过系统混音器按原生采样率直通，播放/暂停期间其他程序无法使用该设备";

    public const string AsioModeHint =
        "ASIO 模式 · 绕过 Windows 音频栈按原生采样率直通驱动，需对应硬件已连接并开启电源";

    public const string DefaultOutputLabel = "系统默认输出";
    public const string DefaultDeviceSuffix = "（系统默认）";
    public const string OfflineDeviceSuffix = "（未连接）";
    public const string MissingAsioDriverSuffix = "（未安装）";
    public const string UnknownDeviceLabel = "已选设备";
    public const string EmptyAsioPlaceholderLabel = "未检测到已安装的 ASIO 驱动";
    public const string SelectAsioPlaceholderLabel = "请选择 ASIO 驱动…";
    public const string EmptyWasapiDevicesLabel = "未检测到可用音频输出设备";

    public static AudioOutputDeviceOption DefaultWasapiOption { get; } =
        new(null, null, DefaultOutputLabel);

    public static IReadOnlyList<AudioOutputModeOption> ModeOptions { get; } =
    [
        new(AudioOutputMode.WasapiShared, SharedModeDisplayName),
        new(AudioOutputMode.WasapiExclusive, ExclusiveModeDisplayName),
        new(AudioOutputMode.Asio, AsioModeDisplayName),
    ];

    public AudioOutputMode ActiveMode { get; private set; } = AudioOutputMode.WasapiShared;

    public IReadOnlyList<AudioOutputDeviceOption> WasapiOptions { get; private set; } = [DefaultWasapiOption];

    public AudioOutputDeviceOption WasapiSelection { get; private set; } = DefaultWasapiOption;

    public IReadOnlyList<string> InstalledAsioDrivers { get; private set; } = Array.Empty<string>();

    public string? AsioDriver { get; private set; }

    public bool IsAsioMode => ActiveMode == AudioOutputMode.Asio;

    public bool IsEmptyAsio =>
        ActiveMode == AudioOutputMode.Asio &&
        InstalledAsioDrivers.Count == 0 &&
        AsioDriver is null;

    public string ModeHint => FormatModeHint(ActiveMode);

    public static string FormatModeDisplayName(AudioOutputMode mode) => mode switch
    {
        AudioOutputMode.WasapiExclusive => ExclusiveModeDisplayName,
        AudioOutputMode.Asio => AsioModeDisplayName,
        _ => SharedModeDisplayName,
    };

    public static string FormatModeHint(AudioOutputMode mode) => mode switch
    {
        AudioOutputMode.WasapiExclusive => ExclusiveModeHint,
        AudioOutputMode.Asio => AsioModeHint,
        _ => SharedModeHint,
    };

    public static AudioOutputModeOption GetModeOption(AudioOutputMode mode)
    {
        var normalized = AudioOutputModes.Normalize(mode);
        foreach (var option in ModeOptions)
        {
            if (option.Mode == normalized)
                return option;
        }

        return ModeOptions[0];
    }

    public static string FormatWasapiDeviceLabel(string name, bool isDefault)
        => isDefault ? $"{name}{DefaultDeviceSuffix}" : name;

    public static string FormatOfflineWasapiDeviceLabel(string? name)
        => $"{NormalizeOptional(name) ?? UnknownDeviceLabel}{OfflineDeviceSuffix}";

    public static string FormatMissingAsioDriverLabel(string driverName)
        => $"{driverName}{MissingAsioDriverSuffix}";

    /// <summary>
    /// 构建 WASAPI 输出设备列表快照：首项为“系统默认输出”，在线设备按原序追加，
    /// 偏好设备未连接时追加“（未连接）”占位项并保持选中。
    /// </summary>
    public static AudioOutputDeviceList BuildWasapiOptions(
        IReadOnlyList<AudioDeviceInfo> devices,
        string? preferredDeviceId,
        string? preferredDeviceName)
    {
        ArgumentNullException.ThrowIfNull(devices);

        var options = new List<AudioOutputDeviceOption>(devices.Count + 2)
        {
            DefaultWasapiOption,
        };

        foreach (var device in devices)
        {
            options.Add(new AudioOutputDeviceOption(
                device.Id,
                device.Name,
                FormatWasapiDeviceLabel(device.Name, device.IsDefault)));
        }

        var preferredId = NormalizeOptional(preferredDeviceId);
        var preferredName = NormalizeOptional(preferredDeviceName);

        var selected = DefaultWasapiOption;
        if (preferredId is not null)
        {
            var matched = options.FirstOrDefault(
                o => o.Id is not null && string.Equals(o.Id, preferredId, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                selected = matched;
            }
            else
            {
                selected = new AudioOutputDeviceOption(
                    preferredId,
                    preferredName,
                    FormatOfflineWasapiDeviceLabel(preferredName),
                    IsOfflinePlaceholder: true);
                options.Add(selected);
            }
        }

        return new AudioOutputDeviceList(options, selected, IsEnabled: true);
    }

    /// <summary>
    /// 构建 ASIO 驱动列表快照：无已安装驱动且无偏好时返回禁用占位项；
    /// 单驱动无偏好自动选中；多驱动无偏好显示“请选择”；偏好未安装时保留“（未安装）”占位项。
    /// </summary>
    public static AudioOutputDeviceList BuildAsioOptions(
        IReadOnlyList<string> installedDrivers,
        string? preferredAsioDriver)
    {
        ArgumentNullException.ThrowIfNull(installedDrivers);

        var draftDriver = NormalizeOptional(preferredAsioDriver);
        var options = new List<AudioOutputDeviceOption>(installedDrivers.Count + 1);

        if (installedDrivers.Count == 0 && draftDriver is null)
        {
            var emptyPlaceholder = new AudioOutputDeviceOption(null, null, EmptyAsioPlaceholderLabel);
            options.Add(emptyPlaceholder);
            return new AudioOutputDeviceList(options, emptyPlaceholder, IsEnabled: false);
        }

        if (draftDriver is null && installedDrivers.Count == 1)
            draftDriver = installedDrivers[0];

        AudioOutputDeviceOption? selectPlaceholder = null;
        if (draftDriver is null && installedDrivers.Count >= 2)
        {
            selectPlaceholder = new AudioOutputDeviceOption(null, null, SelectAsioPlaceholderLabel);
            options.Add(selectPlaceholder);
        }

        AudioOutputDeviceOption? matched = null;
        foreach (var driver in installedDrivers)
        {
            var option = new AudioOutputDeviceOption(driver, driver, driver);
            options.Add(option);
            if (draftDriver is not null &&
                string.Equals(driver, draftDriver, StringComparison.OrdinalIgnoreCase))
            {
                matched = option;
                draftDriver = driver;
            }
        }

        AudioOutputDeviceOption selected;
        if (matched is not null)
        {
            selected = matched;
        }
        else if (draftDriver is not null)
        {
            selected = new AudioOutputDeviceOption(
                draftDriver,
                draftDriver,
                FormatMissingAsioDriverLabel(draftDriver),
                IsOfflinePlaceholder: true);
            options.Add(selected);
        }
        else
        {
            selected = selectPlaceholder ?? options[0];
        }

        return new AudioOutputDeviceList(options, selected, IsEnabled: true);
    }

    public void Load(
        IReadOnlyList<AudioDeviceInfo> wasapiDevices,
        string? preferredDeviceId,
        string? preferredDeviceName,
        IReadOnlyList<string> installedAsioDrivers,
        string? preferredAsioDriver,
        AudioOutputMode mode)
    {
        ArgumentNullException.ThrowIfNull(wasapiDevices);
        ArgumentNullException.ThrowIfNull(installedAsioDrivers);

        var wasapi = BuildWasapiOptions(wasapiDevices, preferredDeviceId, preferredDeviceName);
        WasapiOptions = wasapi.Options;
        WasapiSelection = wasapi.SelectedOption;

        InstalledAsioDrivers = installedAsioDrivers.ToArray();
        AsioDriver = NormalizeOptional(preferredAsioDriver);
        ActiveMode = AudioOutputModes.Normalize(mode);

        // 仅在初始模式即为 ASIO 时立即对齐单驱动自动选中与大小写规范化；
        // 停留在 WASAPI 时不提前修改 ASIO 偏好。
        if (ActiveMode == AudioOutputMode.Asio)
            _ = GetDeviceListForActiveMode();
    }

    public AudioOutputDeviceList GetDeviceListForActiveMode(bool isBusy = false)
    {
        if (ActiveMode != AudioOutputMode.Asio)
            return new AudioOutputDeviceList(WasapiOptions, WasapiSelection, IsEnabled: !isBusy);

        var list = BuildAsioOptions(InstalledAsioDrivers, AsioDriver);
        if (list.SelectedOption.Id is { } selectedDriver)
            AsioDriver = selectedDriver;

        return list with { IsEnabled = list.IsEnabled && !isBusy };
    }

    public AudioOutputDeviceList SwitchMode(AudioOutputMode nextMode, bool isBusy = false)
    {
        ActiveMode = AudioOutputModes.Normalize(nextMode);
        return GetDeviceListForActiveMode(isBusy);
    }

    public void SelectDevice(AudioOutputDeviceOption? selectedOption)
    {
        if (selectedOption is null)
            return;

        if (ActiveMode == AudioOutputMode.Asio)
            AsioDriver = NormalizeOptional(selectedOption.Id);
        else
            WasapiSelection = selectedOption;
    }

    public bool IsDeviceComboEnabled(bool isBusy = false)
        => !isBusy && !IsEmptyAsio;

    public bool CanOpenAsioControlPanel(bool isBusy = false)
        => !isBusy &&
           ActiveMode == AudioOutputMode.Asio &&
           AsioDriver is not null &&
           InstalledAsioDrivers.Contains(AsioDriver, StringComparer.OrdinalIgnoreCase);

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
