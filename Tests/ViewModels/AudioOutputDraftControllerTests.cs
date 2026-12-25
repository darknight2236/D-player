using DPlayer.Models;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class AudioOutputDraftControllerTests
{
    [Fact]
    public void BuildWasapiOptions_IncludesDefaultOnlineDevices_AndPreservesOfflinePreferredDevice()
    {
        var devices = new[]
        {
            new AudioDeviceInfo("dev-1", "扬声器 (Realtek)", IsDefault: true),
            new AudioDeviceInfo("dev-2", "耳机 (USB DAC)", IsDefault: false),
        };

        // 离线偏好设备：保留占位项并设为当前选中
        var offline = AudioOutputDraftController.BuildWasapiOptions(
            devices,
            preferredDeviceId: "  dev-offline  ",
            preferredDeviceName: "  蓝牙音箱  ");

        Assert.True(offline.IsEnabled);
        Assert.Equal(4, offline.Options.Count);
        Assert.Equal(AudioOutputDraftController.DefaultWasapiOption, offline.Options[0]);
        Assert.Equal("系统默认输出", offline.Options[0].DisplayName);
        Assert.Equal("扬声器 (Realtek)（系统默认）", offline.Options[1].DisplayName);
        Assert.False(offline.Options[1].IsOfflinePlaceholder);
        Assert.Equal("耳机 (USB DAC)", offline.Options[2].DisplayName);
        Assert.Equal("dev-offline", offline.SelectedOption.Id);
        Assert.Equal("蓝牙音箱", offline.SelectedOption.Name);
        Assert.Equal("蓝牙音箱（未连接）", offline.SelectedOption.DisplayName);
        Assert.True(offline.SelectedOption.IsOfflinePlaceholder);
        Assert.Same(offline.SelectedOption, offline.Options[3]);

        // 离线偏好无名称时回退默认名称
        var offlineNoName = AudioOutputDraftController.BuildWasapiOptions(
            devices,
            preferredDeviceId: "dev-missing",
            preferredDeviceName: "   ");
        Assert.Equal("已选设备（未连接）", offlineNoName.SelectedOption.DisplayName);
        Assert.Null(offlineNoName.SelectedOption.Name);

        // 大小写不敏感命中在线设备：不追加离线占位项，沿用在线展示名
        var matched = AudioOutputDraftController.BuildWasapiOptions(
            devices,
            preferredDeviceId: "DEV-1",
            preferredDeviceName: "旧名称");
        Assert.Equal(3, matched.Options.Count);
        Assert.Equal("dev-1", matched.SelectedOption.Id);
        Assert.Equal("扬声器 (Realtek)（系统默认）", matched.SelectedOption.DisplayName);
        Assert.False(matched.SelectedOption.IsOfflinePlaceholder);

        // 空偏好回落系统默认输出
        var empty = AudioOutputDraftController.BuildWasapiOptions(devices, "  ", null);
        Assert.Equal(AudioOutputDraftController.DefaultWasapiOption, empty.SelectedOption);
    }

    [Fact]
    public void BuildAsioOptions_HandlesEmptyInstalledList_AndPreservesUninstalledPreferredDriver()
    {
        // 空已安装列表且无偏好：禁用下拉并显示占位提示
        var empty = AudioOutputDraftController.BuildAsioOptions(Array.Empty<string>(), preferredAsioDriver: null);
        Assert.False(empty.IsEnabled);
        var onlyOption = Assert.Single(empty.Options);
        Assert.Null(onlyOption.Id);
        Assert.Equal("未检测到已安装的 ASIO 驱动", onlyOption.DisplayName);
        Assert.Same(onlyOption, empty.SelectedOption);

        // 仅安装 1 个驱动且无偏好：自动选中该驱动
        var single = AudioOutputDraftController.BuildAsioOptions(["Focusrite USB ASIO"], preferredAsioDriver: "  ");
        Assert.True(single.IsEnabled);
        Assert.Single(single.Options);
        Assert.Equal("Focusrite USB ASIO", single.SelectedOption.Id);
        Assert.Equal("Focusrite USB ASIO", single.SelectedOption.DisplayName);
        Assert.False(single.SelectedOption.IsOfflinePlaceholder);

        // 安装 ≥2 个驱动且无偏好：添加“请选择”占位项并默认选中
        var multi = AudioOutputDraftController.BuildAsioOptions(
            ["Driver A", "Driver B"],
            preferredAsioDriver: null);
        Assert.True(multi.IsEnabled);
        Assert.Equal(3, multi.Options.Count);
        Assert.Null(multi.Options[0].Id);
        Assert.Equal("请选择 ASIO 驱动…", multi.Options[0].DisplayName);
        Assert.Same(multi.Options[0], multi.SelectedOption);

        // 未安装偏好驱动：保留“（未安装）”占位项并保持启用以便切换
        var uninstalled = AudioOutputDraftController.BuildAsioOptions(
            ["Driver A"],
            preferredAsioDriver: "  Old DAC ASIO  ");
        Assert.True(uninstalled.IsEnabled);
        Assert.Equal(2, uninstalled.Options.Count);
        Assert.Equal("Old DAC ASIO", uninstalled.SelectedOption.Id);
        Assert.Equal("Old DAC ASIO（未安装）", uninstalled.SelectedOption.DisplayName);
        Assert.True(uninstalled.SelectedOption.IsOfflinePlaceholder);
        Assert.Same(uninstalled.SelectedOption, uninstalled.Options[1]);

        // 空已安装列表但存在未安装偏好驱动：仍保留偏好占位项且不禁用
        var emptyWithPreferred = AudioOutputDraftController.BuildAsioOptions(
            Array.Empty<string>(),
            preferredAsioDriver: "Missing ASIO");
        Assert.True(emptyWithPreferred.IsEnabled);
        Assert.Single(emptyWithPreferred.Options);
        Assert.Equal("Missing ASIO（未安装）", emptyWithPreferred.SelectedOption.DisplayName);
        Assert.True(emptyWithPreferred.SelectedOption.IsOfflinePlaceholder);

        // 大小写不敏感匹配已安装驱动并规范化为已安装名称
        var matched = AudioOutputDraftController.BuildAsioOptions(
            ["Driver A", "Driver B"],
            preferredAsioDriver: "driver b");
        Assert.Equal(2, matched.Options.Count);
        Assert.Equal("Driver B", matched.SelectedOption.Id);
        Assert.False(matched.SelectedOption.IsOfflinePlaceholder);
    }

    [Fact]
    public void SwitchDraftMode_PreservesIndependentWasapiAndAsioSelections()
    {
        var controller = new AudioOutputDraftController();
        var wasapiDevices = new[]
        {
            new AudioDeviceInfo("spk-1", "桌面音箱", IsDefault: true),
            new AudioDeviceInfo("hp-1", "桌面耳机", IsDefault: false),
        };
        var asioDrivers = new[] { "DAC ASIO", "Studio ASIO" };

        controller.Load(
            wasapiDevices,
            preferredDeviceId: "hp-1",
            preferredDeviceName: "桌面耳机",
            asioDrivers,
            preferredAsioDriver: "DAC ASIO",
            mode: AudioOutputMode.WasapiShared);

        Assert.Equal(AudioOutputMode.WasapiShared, controller.ActiveMode);
        Assert.Equal("hp-1", controller.WasapiSelection.Id);
        Assert.Equal("DAC ASIO", controller.AsioDriver);
        Assert.Contains("WASAPI 共享模式", controller.ModeHint);

        // 切到独占模式：保留 WASAPI 与 ASIO 双轨草稿
        var exclusiveList = controller.SwitchMode(AudioOutputMode.WasapiExclusive);
        Assert.Equal(AudioOutputMode.WasapiExclusive, controller.ActiveMode);
        Assert.Equal("hp-1", exclusiveList.SelectedOption.Id);
        Assert.Contains("WASAPI 独占模式", controller.ModeHint);

        // 在独占模式下改选另一个 WASAPI 设备，不影响 ASIO 草稿
        controller.SelectDevice(exclusiveList.Options[1]);
        Assert.Equal("spk-1", controller.WasapiSelection.Id);
        Assert.Equal("DAC ASIO", controller.AsioDriver);

        // 切到 ASIO 模式并改选另一个驱动，不影响 WASAPI 草稿
        var asioList = controller.SwitchMode(AudioOutputMode.Asio);
        Assert.Equal(AudioOutputMode.Asio, controller.ActiveMode);
        Assert.Equal("DAC ASIO", asioList.SelectedOption.Id);
        Assert.Contains("ASIO 模式", controller.ModeHint);

        controller.SelectDevice(asioList.Options[1]);
        Assert.Equal("Studio ASIO", controller.AsioDriver);
        Assert.Equal("spk-1", controller.WasapiSelection.Id);

        // 切回共享模式：双轨选择各自独立保持不变
        var backToShared = controller.SwitchMode(AudioOutputMode.WasapiShared);
        Assert.Equal("spk-1", backToShared.SelectedOption.Id);
        Assert.Equal("Studio ASIO", controller.AsioDriver);

        // 单 ASIO 驱动且初始为空：停留在 WASAPI 时不自动改动 AsioDriver，切入 ASIO 后自动选中
        var autoSelectController = new AudioOutputDraftController();
        autoSelectController.Load(
            wasapiDevices,
            preferredDeviceId: null,
            preferredDeviceName: null,
            installedAsioDrivers: ["Only One ASIO"],
            preferredAsioDriver: null,
            mode: AudioOutputMode.WasapiShared);
        Assert.Null(autoSelectController.AsioDriver);
        var autoAsioList = autoSelectController.SwitchMode(AudioOutputMode.Asio);
        Assert.Equal("Only One ASIO", autoAsioList.SelectedOption.Id);
        Assert.Equal("Only One ASIO", autoSelectController.AsioDriver);
    }

    [Fact]
    public void CanOpenAsioControlPanel_TrueOnlyForInstalledSelectedAsioDriverWhenNotBusy()
    {
        var controller = new AudioOutputDraftController();
        controller.Load(
            wasapiDevices: Array.Empty<AudioDeviceInfo>(),
            preferredDeviceId: null,
            preferredDeviceName: null,
            installedAsioDrivers: ["Driver A", "Driver B"],
            preferredAsioDriver: "driver a",
            mode: AudioOutputMode.WasapiShared);

        // 非 ASIO 模式：始终 false
        Assert.False(controller.CanOpenAsioControlPanel(isBusy: false));
        Assert.False(controller.CanOpenAsioControlPanel(isBusy: true));

        // 切入 ASIO 且选中已安装驱动（大小写不敏感匹配）：空闲时 true，忙碌时 false
        controller.SwitchMode(AudioOutputMode.Asio);
        Assert.True(controller.CanOpenAsioControlPanel(isBusy: false));
        Assert.False(controller.CanOpenAsioControlPanel(isBusy: true));

        // 切到未安装占位驱动：即使不忙碌也为 false
        controller.Load(
            wasapiDevices: Array.Empty<AudioDeviceInfo>(),
            preferredDeviceId: null,
            preferredDeviceName: null,
            installedAsioDrivers: ["Driver A"],
            preferredAsioDriver: "Missing ASIO",
            mode: AudioOutputMode.Asio);
        Assert.False(controller.CanOpenAsioControlPanel(isBusy: false));

        // 多驱动未选中（占位项）：false
        controller.Load(
            wasapiDevices: Array.Empty<AudioDeviceInfo>(),
            preferredDeviceId: null,
            preferredDeviceName: null,
            installedAsioDrivers: ["Driver A", "Driver B"],
            preferredAsioDriver: null,
            mode: AudioOutputMode.Asio);
        Assert.False(controller.CanOpenAsioControlPanel(isBusy: false));
        Assert.False(controller.IsEmptyAsio);

        // 空已安装列表且无偏好：false 且 IsEmptyAsio == true
        controller.Load(
            wasapiDevices: Array.Empty<AudioDeviceInfo>(),
            preferredDeviceId: null,
            preferredDeviceName: null,
            installedAsioDrivers: Array.Empty<string>(),
            preferredAsioDriver: null,
            mode: AudioOutputMode.Asio);
        Assert.False(controller.CanOpenAsioControlPanel(isBusy: false));
        Assert.True(controller.IsEmptyAsio);
        Assert.False(controller.IsDeviceComboEnabled(isBusy: false));
    }
}
