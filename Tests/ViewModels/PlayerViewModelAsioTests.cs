using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlayerViewModelAsioTests
{
    private static (PlayerViewModel Vm, IPlaybackService Player, ISettingsPersistence Persistence, IAudioDeviceManager DeviceManager)
        CreateFixture(AppSettings? initialSettings = null)
    {
        var player = Substitute.For<IPlaybackService>();
        var persistence = Substitute.For<ISettingsPersistence>();
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        var settings = initialSettings ?? new AppSettings();

        persistence.LoadAsync().Returns(Task.FromResult(settings));
        persistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(ci =>
            {
                var updater = ci.Arg<Func<AppSettings, AppSettings>>();
                settings = updater(settings);
                return Task.CompletedTask;
            });

        var vm = new PlayerViewModel(player, persistence, Options.Create(settings), deviceManager);
        return (vm, player, persistence, deviceManager);
    }

    [Fact]
    public void Initialize_RestoresAsioModeAndPreferredDriver_AndFormatsToolTipAndSampleRateBadge()
    {
        var initial = new AppSettings
        {
            OutputMode = AudioOutputModes.AsioValue,
            PreferredAsioDriver = "Gustard USB Audio Device"
        };
        var (vm, player, _, deviceManager) = CreateFixture(initial);
        Assert.Equal(AudioOutputMode.Asio, vm.OutputMode);
        Assert.True(vm.IsAsioMode);
        Assert.False(vm.IsExclusiveMode);
        Assert.True(vm.HasCustomOutputSettings);
        Assert.Equal("Gustard USB Audio Device", vm.SelectedAsioDriver);
        Assert.Equal("音频输出：Gustard USB Audio Device（ASIO）", vm.OutputDeviceToolTip);
        deviceManager.DidNotReceive().EnumerateDevices();
        deviceManager.DidNotReceive().EnumerateAsioDrivers();

        player.TrackChanged += Raise.Event<Action<Track?>>(new Track(
            @"D:\Music\hi-res.flac",
            "HiRes",
            "Artist",
            "Album",
            null,
            null,
            96000,
            null,
            TimeSpan.FromMinutes(3),
            1));
        Assert.Equal("96,000 Hz · ASIO", vm.SampleRateText);
    }

    [Fact]
    public async Task SelectOutputModeAsync_FirstSwitchToAsio_AutoSelectsOnlyWhenSingleDriverInstalled_AndNeverBlindPicksAmongMultipleDrivers()
    {
        // 1) 多驱动：绝不盲选首项 DSDTranscoder
        var multiState = new AppSettings();
        var (multiVm, multiPlayer, multiPersistence, multiMgr) = CreateFixture(multiState);
        multiPersistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(ci =>
            {
                multiState = ci.Arg<Func<AppSettings, AppSettings>>()(multiState);
                return Task.CompletedTask;
            });
        multiMgr.EnumerateAsioDrivers().Returns(new[] { "DSDTranscoder", "Gustard USB Audio Device" });

        await multiVm.SelectOutputModeAsync(AudioOutputMode.Asio);

        Assert.Equal(AudioOutputMode.Asio, multiVm.OutputMode);
        Assert.Null(multiVm.SelectedAsioDriver);
        Assert.Equal(AudioOutputModes.AsioValue, multiState.OutputMode);
        Assert.Null(multiState.PreferredAsioDriver);
        await multiPlayer.Received(1).SwitchOutputAsync(attachOutput: false);
        await multiPlayer.DidNotReceive().SwitchOutputAsync(attachOutput: true);

        // 1b) 已在 ASIO 模式且多驱动仍未选定驱动时重复点击“ASIO 模式” → 静默 no-op，不重写盘、不切流
        multiPlayer.IsOutputUnavailable.Returns(true);
        multiPersistence.ClearReceivedCalls();
        multiPlayer.ClearReceivedCalls();
        await multiVm.SelectOutputModeAsync(AudioOutputMode.Asio);
        await multiPersistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
        await multiPlayer.DidNotReceiveWithAnyArgs().SwitchOutputAsync(default);

        // 2) 单驱动：自动选中并同步持久化，按正常 attachOutput: true 切流
        var singleState = new AppSettings();
        var (singleVm, singlePlayer, singlePersistence, singleMgr) = CreateFixture(singleState);
        singlePersistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(ci =>
            {
                singleState = ci.Arg<Func<AppSettings, AppSettings>>()(singleState);
                return Task.CompletedTask;
            });
        singleMgr.EnumerateAsioDrivers().Returns(new[] { "Gustard USB Audio Device" });

        await singleVm.SelectOutputModeAsync(AudioOutputMode.Asio);

        Assert.Equal(AudioOutputMode.Asio, singleVm.OutputMode);
        Assert.Equal("Gustard USB Audio Device", singleVm.SelectedAsioDriver);
        Assert.Equal(AudioOutputModes.AsioValue, singleState.OutputMode);
        Assert.Equal("Gustard USB Audio Device", singleState.PreferredAsioDriver);
        singleMgr.Received(1).SelectAsioDriver("Gustard USB Audio Device");
        await singlePlayer.Received(1).SwitchOutputAsync(attachOutput: true);

        // 3) 零驱动：整机未安装任何 ASIO 驱动时保持 attachOutput: true，便于立即向用户提示未安装驱动
        var zeroState = new AppSettings();
        var (zeroVm, zeroPlayer, zeroPersistence, zeroMgr) = CreateFixture(zeroState);
        zeroPersistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(ci =>
            {
                zeroState = ci.Arg<Func<AppSettings, AppSettings>>()(zeroState);
                return Task.CompletedTask;
            });
        zeroMgr.EnumerateAsioDrivers().Returns(Array.Empty<string>());

        await zeroVm.SelectOutputModeAsync(AudioOutputMode.Asio);

        Assert.Equal(AudioOutputMode.Asio, zeroVm.OutputMode);
        Assert.Null(zeroVm.SelectedAsioDriver);
        await zeroPlayer.Received(1).SwitchOutputAsync(attachOutput: true);
    }

    [Fact]
    public async Task SelectAsioDriverAsync_UpdatesPreferenceOrthogonallyFromWasapi_AndSharesGenerationGuardWithModeSwitch()
    {
        var ct = TestContext.Current.CancellationToken;
        var initial = new AppSettings
        {
            OutputMode = AudioOutputModes.AsioValue,
            PreferredDeviceId = "wasapi-dac-1",
            PreferredDeviceName = "USB DAC"
        };
        var (vm, player, persistence, _) = CreateFixture(initial);

        var firstPersistGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPersistGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int persistCalls = 0;

        persistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(_ =>
            {
                int call = Interlocked.Increment(ref persistCalls);
                return call == 1 ? firstPersistGate.Task : secondPersistGate.Task;
            });

        var t1 = vm.SelectAsioDriverAsync("Topping USB Audio Device");
        var t2 = vm.SelectAsioDriverAsync("Gustard USB Audio Device");

        // 旧调用先落盘返回 → 因代际已被新调用递增，不得触发过期 SwitchOutputAsync
        firstPersistGate.TrySetResult();
        await t1.WaitAsync(ct);
        await player.DidNotReceive().SwitchOutputAsync();

        // 最新调用落盘返回 → 仅触发 1 次切流，且 WASAPI 设备偏好完整保留
        secondPersistGate.TrySetResult();
        await t2.WaitAsync(ct);

        Assert.Equal("Gustard USB Audio Device", vm.SelectedAsioDriver);
        Assert.Equal("wasapi-dac-1", vm.SelectedDeviceId);
        Assert.Equal("USB DAC", vm.SelectedDeviceName);
        await player.Received(1).SwitchOutputAsync();
    }

    [Fact]
    public async Task SwitchingBetweenWasapiAndAsio_PreservesBothDeviceAndDriverPreferencesIndependently()
    {
        var initial = new AppSettings
        {
            OutputMode = AudioOutputModes.AsioValue,
            PreferredAsioDriver = "Gustard USB Audio Device",
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "Gustard WASAPI"
        };
        var (vm, _, _, _) = CreateFixture(initial);

        await vm.SelectOutputModeAsync(AudioOutputMode.WasapiShared);
        Assert.Equal(AudioOutputMode.WasapiShared, vm.OutputMode);
        Assert.Equal("dac-1", vm.SelectedDeviceId);
        Assert.Equal("Gustard WASAPI", vm.SelectedDeviceName);
        Assert.Equal("Gustard USB Audio Device", vm.SelectedAsioDriver);

        await vm.SelectOutputModeAsync(AudioOutputMode.Asio);
        Assert.Equal(AudioOutputMode.Asio, vm.OutputMode);
        Assert.Equal("Gustard USB Audio Device", vm.SelectedAsioDriver);
        Assert.Equal("dac-1", vm.SelectedDeviceId);
    }

    [Fact]
    public async Task ApplyDialogOutputDeviceAsync_PreservesStartupHeadlessStandby_AndSkipsSwitchWhenOnlyInactiveModeDraftChanged()
    {
        var initial = new AppSettings
        {
            OutputMode = AudioOutputModes.WasapiSharedValue,
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "DAC"
        };
        var (vm, player, _, deviceManager) = CreateFixture(initial);
        deviceManager.EnumerateAsioDrivers().Returns(new[] { "DSDTranscoder", "Gustard USB Audio Device" });
        // 模拟启动断点续播 attachOutput: false 无输出待命态
        player.IsOutputUnavailable.Returns(true);

        await vm.ApplyDialogOutputDeviceAsync(
            "dac-1", "DAC", AudioOutputMode.WasapiShared, "Gustard USB Audio Device", updateAsioDriver: true);

        Assert.Equal("Gustard USB Audio Device", vm.SelectedAsioDriver);
        await player.DidNotReceiveWithAnyArgs().SwitchOutputAsync(default);

        // 切入 ASIO 模式但保持驱动未选定（多驱动占位项）→ 延迟挂载（attachOutput: false）
        await vm.ApplyDialogOutputDeviceAsync(
            "dac-1", "DAC", AudioOutputMode.Asio, asioDriver: null, updateAsioDriver: true);

        Assert.Equal(AudioOutputMode.Asio, vm.OutputMode);
        Assert.Null(vm.SelectedAsioDriver);
        await player.Received(1).SwitchOutputAsync(attachOutput: false);

        // 选定具体 ASIO 驱动后 → 按 attachOutput: true 切流 1 次
        await vm.ApplyDialogOutputDeviceAsync(
            "dac-1", "DAC", AudioOutputMode.Asio, "Gustard USB Audio Device", updateAsioDriver: true);

        Assert.Equal(AudioOutputMode.Asio, vm.OutputMode);
        Assert.Equal("Gustard USB Audio Device", vm.SelectedAsioDriver);
        await player.Received(1).SwitchOutputAsync(attachOutput: true);
    }

    [Fact]
    public async Task OpenAsioControlPanelAsync_DelegatesToDeviceManager_AndPropagatesTranslatedException()
    {
        var ct = TestContext.Current.CancellationToken;
        var (vm, _, _, deviceManager) = CreateFixture();
        deviceManager.OpenAsioControlPanelAsync("Gustard USB Audio Device").Returns(Task.CompletedTask);
        deviceManager.OpenAsioControlPanelAsync("Topping USB Audio Device")
            .Returns(Task.FromException(new AudioOutputUnavailableException("Topping USB Audio Device", "硬件未连接")));

        await vm.OpenAsioControlPanelAsync("Gustard USB Audio Device").WaitAsync(ct);
        await deviceManager.Received(1).OpenAsioControlPanelAsync("Gustard USB Audio Device");

        var ex = await Assert.ThrowsAsync<AudioOutputUnavailableException>(
            () => vm.OpenAsioControlPanelAsync("Topping USB Audio Device").WaitAsync(ct));
        Assert.Contains("硬件未连接", ex.Message);
    }

    [Fact]
    public async Task RapidModeSwitchFollowedByDeviceOrDriverSelection_UpdatesPropertiesSynchronouslyBeforeAwait_AndCoalescesToSingleFinalSwitch()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1) ASIO → WASAPI 共享模式，紧接着在落盘完成前选定具体 WASAPI 设备：
        //    切模式必须在首个 await 前同步刷新 OutputMode/IsAsioMode，并被后续选设备代际合并为单次最终切流。
        var (vm1, player1, persistence1, _) = CreateFixture(new AppSettings
        {
            OutputMode = AudioOutputModes.AsioValue,
            PreferredAsioDriver = "Gustard USB Audio Device"
        });
        var modeGate1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deviceGate1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int persistCalls1 = 0;
        persistence1.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(_ => Interlocked.Increment(ref persistCalls1) == 1 ? modeGate1.Task : deviceGate1.Task);

        var modeTask1 = vm1.SelectOutputModeAsync(AudioOutputMode.WasapiShared);
        Assert.Equal(AudioOutputMode.WasapiShared, vm1.OutputMode);
        Assert.False(vm1.IsAsioMode);

        var deviceTask1 = vm1.SelectOutputDeviceAsync("dac-2", "Headphones");
        Assert.Equal("dac-2", vm1.SelectedDeviceId);
        Assert.Equal("Headphones", vm1.SelectedDeviceName);

        modeGate1.TrySetResult();
        await modeTask1.WaitAsync(ct);
        await player1.DidNotReceiveWithAnyArgs().SwitchOutputAsync(default);

        deviceGate1.TrySetResult();
        await deviceTask1.WaitAsync(ct);
        await player1.Received(1).SwitchOutputAsync(attachOutput: true);

        // 2) WASAPI 独占 → ASIO（多驱动未选定），紧接着在落盘完成前选定具体 ASIO 驱动：
        //    必须同步刷新 IsAsioMode，并让选驱动代际顶替前序的延迟挂载 SwitchOutputAsync(false)，最终仅切流 1 次。
        var (vm2, player2, persistence2, mgr2) = CreateFixture(new AppSettings
        {
            OutputMode = AudioOutputModes.WasapiExclusiveValue,
            PreferredAsioDriver = null
        });
        mgr2.EnumerateAsioDrivers().Returns(new[] { "DSDTranscoder", "Gustard USB Audio Device" });
        var modeGate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driverGate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int persistCalls2 = 0;
        persistence2.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(_ => Interlocked.Increment(ref persistCalls2) == 1 ? modeGate2.Task : driverGate2.Task);

        var modeTask2 = vm2.SelectOutputModeAsync(AudioOutputMode.Asio);
        Assert.Equal(AudioOutputMode.Asio, vm2.OutputMode);
        Assert.True(vm2.IsAsioMode);
        Assert.Null(vm2.SelectedAsioDriver);

        var driverTask2 = vm2.SelectAsioDriverAsync("Gustard USB Audio Device");
        Assert.Equal("Gustard USB Audio Device", vm2.SelectedAsioDriver);

        modeGate2.TrySetResult();
        await modeTask2.WaitAsync(ct);
        await player2.DidNotReceiveWithAnyArgs().SwitchOutputAsync(default);

        driverGate2.TrySetResult();
        await driverTask2.WaitAsync(ct);
        await player2.Received(1).SwitchOutputAsync(attachOutput: true);
        await player2.DidNotReceive().SwitchOutputAsync(attachOutput: false);
    }
}
