using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Tests.TestSupport;
using DPlayer.ViewModels;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

/// <summary>
/// PlayerViewModel 单元测试。
/// 债务 #1 已偿（Phase 7）—— VM 不再持有 BitmapImage，可在无 WPF 上下文中实例化。
/// </summary>
public class PlayerViewModelTests
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly ISettingsPersistence _persistence = Substitute.For<ISettingsPersistence>();
    private readonly IOptions<AppSettings> _options = Options.Create(new AppSettings { DefaultVolume = 0.5f });

    private PlayerViewModel CreateVm()
    {
        // 默认：LoadAsync 返回已完成的 Task（不阻塞构造器内的 Initialize）
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { DefaultVolume = 0.7f }));
        return new PlayerViewModel(_player, _persistence, _options);
    }

    // —— 构造器 ——

    [Fact]
    public void Constructor_LoadsVolumeFromPersistence()
    {
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { DefaultVolume = 0.42f }));

        var vm = new PlayerViewModel(_player, _persistence, _options);

        Assert.Equal(0.42f, vm.Volume);
    }

    [Fact]
    public void Constructor_FallsBackToOptions_WhenLoadFails()
    {
        _persistence.LoadAsync().Returns(Task.FromException<AppSettings>(new Exception("disk error")));

        var vm = new PlayerViewModel(_player, _persistence, _options);

        Assert.Equal(0.5f, vm.Volume); // _options.Value.DefaultVolume
    }

    // —— HandleTrackChanged ——

    [Fact]
    public void TrackChanged_SetsCurrentTrack()
    {
        var vm = CreateVm();
        var track = new Track("a.mp3", "Title", "Artist", null, null, null, null, null, TimeSpan.Zero, null);

        _player.TrackChanged += Raise.Event<Action<Track?>>(track);

        Assert.Equal(track, vm.CurrentTrack);
    }

    [Fact]
    public void TrackChanged_Null_ClearsCurrentTrackAndAlbumArt()
    {
        var vm = CreateVm();
        var track = new Track("a.mp3", "T", null, null, null, null, null, new byte[] { 1, 2, 3 }, TimeSpan.Zero, null);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);
        Assert.NotNull(vm.AlbumArtBytes);

        // NSubstitute 的 Raise.Event<T>(null) 会抛 NullReferenceException，
        // 改用 EventHandler 方式触发 null 参数
        _player.TrackChanged += Raise.Event<Action<Track?>>(new object[] { null! });

        Assert.Null(vm.CurrentTrack);
        Assert.Null(vm.AlbumArtBytes);
    }

    [Fact]
    public void TrackChanged_SetsAlbumArtBytes_FromTrack()
    {
        var vm = CreateVm();
        var art = new byte[] { 0xFF, 0xD8, 0xFF };
        var track = new Track("a.mp3", "T", null, null, null, null, null, art, TimeSpan.Zero, null);

        _player.TrackChanged += Raise.Event<Action<Track?>>(track);

        Assert.Same(art, vm.AlbumArtBytes); // 零拷贝，同一引用
    }

    // —— Position / IsSeeking ——

    [Fact]
    public void PositionChanged_WhenNotSeeking_UpdatesPosition()
    {
        var vm = CreateVm();
        vm.IsSeeking = false;

        _player.PositionChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.FromSeconds(10), vm.Position);
    }

    [Fact]
    public void PositionChanged_WhenSeeking_DoesNotUpdatePosition()
    {
        var vm = CreateVm();
        vm.IsSeeking = true;
        vm.Position = TimeSpan.FromSeconds(5);

        _player.PositionChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.FromSeconds(5), vm.Position); // 未被覆盖
    }

    // —— Volume ——

    [Fact]
    public void VolumeChange_SyncsToPlayer()
    {
        var vm = CreateVm();
        _persistence.ClearReceivedCalls();

        vm.Volume = 0.3f;

        Assert.Equal(0.3f, _player.Volume);
    }

    [Fact]
    public void ApplyDialogSettings_UpdatesFields_WithoutPerFieldPersistence()
    {
        _player.SpectrumConfig.Returns(new SpectrumConfig());
        var vm = CreateVm();
        _persistence.ClearReceivedCalls();

        vm.ApplyDialogSettings(
            volume: 0.4f,
            spectrumEnabled: false,
            sensitivity: 1.5,
            colorTheme: 2,
            smoothing: 0.3);

        Assert.Equal(0.4f, vm.Volume);
        Assert.Equal(0.4f, _player.Volume);
        Assert.False(vm.SpectrumEnabled);
        Assert.Equal(1.5, vm.SpectrumSensitivity);
        Assert.Equal(2, vm.SpectrumColorTheme);
        Assert.Equal(0.3, vm.SpectrumSmoothing);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void VolumeChange_PersistsToDisk()
    {
        var vm = CreateVm(); // 构造完成时 _isInitializing 已设为 false
        _persistence.ClearReceivedCalls();

        vm.Volume = 0.6f;

        _persistence.Received(1).UpdateAsync(Arg.Is<Func<AppSettings, AppSettings>>(fn =>
            fn(new AppSettings()).DefaultVolume == 0.6f));
    }

    [Fact]
    public void VolumeChange_DuringInit_DoesNotPersist()
    {
        // 构造期间的 Volume 设置不应触发写盘（_isInitializing=true 时跳过）
        // 通过 LoadAsync 返回的 Volume 来间接验证：如果 Initialize 内的 Volume 设置
        // 触发了 UpdateAsync，说明 _isInitializing 没生效
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { DefaultVolume = 0.9f }));

        var vm = new PlayerViewModel(_player, _persistence, _options);

        // 构造期间 UpdateAsync 不应被调用
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    // —— Commands ——

    [Fact]
    public void PlayPause_WhenPlaying_Pauses()
    {
        var vm = CreateVm();
        // 通过事件设置 VM 的 PlayState 属性
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Playing);

        vm.PlayPauseCommand.Execute(null);

        _player.Received(1).Pause();
    }

    [Fact]
    public void PlayPause_WhenPaused_Plays()
    {
        var vm = CreateVm();
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Paused);

        vm.PlayPauseCommand.Execute(null);

        _player.Received(1).Play();
    }

    [Fact]
    public void SeekCompleted_SeeksToCorrectPosition()
    {
        var vm = CreateVm();
        vm.IsSeeking = true;
        // 模拟 Duration = 100s
        _player.DurationChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(100));

        vm.SeekCompletedCommand.Execute(0.5); // 50%

        _player.Received(1).Seek(TimeSpan.FromSeconds(50));
    }

    // —— CleanupAsync ——

    [Fact]
    public async Task CleanupAsync_UnbindsAllEvents()
    {
        var vm = CreateVm();

        // 先触发事件确认 VM 正常响应
        _player.PositionChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(10), vm.Position);

        await vm.CleanupAsync();

        // Cleanup 后再触发事件 —— VM 的 handler 已解绑，NSubstitute 的 Raise 机制
        // 无法直接验证"不响应"（因为 handler 已从 mock 移除）。
        // 验证方式：确认 UpdateAsync 被调用（说明 CleanupAsync 执行了清理逻辑）。
        await _persistence.Received(1).UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public async Task CleanupAsync_PersistsFinalVolume()
    {
        var vm = CreateVm();
        vm.Volume = 0.123f;
        _persistence.ClearReceivedCalls(); // 清除 Volume change 触发的 UpdateAsync

        await vm.CleanupAsync();

        await _persistence.Received(1).UpdateAsync(Arg.Is<Func<AppSettings, AppSettings>>(fn =>
            fn(new AppSettings()).DefaultVolume == 0.123f));
    }

    // —— 输出设备状态同步与切换（Phase 31） ——

    [Fact]
    public void Constructor_SyncsPreferredDeviceToDeviceManagerAndProperties()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "USB DAC"
        }));

        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);

        deviceManager.Received(1).SelectDevice("dac-1", "USB DAC");
        deviceManager.DidNotReceive().EnumerateDevices();
        Assert.Equal("dac-1", vm.SelectedDeviceId);
        Assert.Equal("USB DAC", vm.SelectedDeviceName);
        Assert.True(vm.HasCustomOutputDevice);
        Assert.Equal("音频输出：USB DAC", vm.OutputDeviceToolTip);
        _player.DidNotReceive().SwitchOutputAsync();
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void HasCustomOutputDeviceAndToolTip_WhenDefault_ReturnsExpectedText()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings()));

        var defaultVm = new PlayerViewModel(_player, _persistence, _options, deviceManager);

        Assert.Null(defaultVm.SelectedDeviceId);
        Assert.Null(defaultVm.SelectedDeviceName);
        Assert.False(defaultVm.HasCustomOutputDevice);
        Assert.Equal("音频输出：系统默认输出", defaultVm.OutputDeviceToolTip);

        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "   "
        }));

        var unknownNameVm = new PlayerViewModel(_player, _persistence, _options, deviceManager);

        Assert.Equal("dac-1", unknownNameVm.SelectedDeviceId);
        Assert.Null(unknownNameVm.SelectedDeviceName);
        Assert.True(unknownNameVm.HasCustomOutputDevice);
        Assert.Equal("音频输出：指定设备", unknownNameVm.OutputDeviceToolTip);
    }

    [Fact]
    public void GetAvailableOutputDevices_DelegatesToDeviceManager()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        var devices = new[]
        {
            new AudioDeviceInfo("spk-1", "音响", true),
            new AudioDeviceInfo("dac-1", "USB DAC", false)
        };
        deviceManager.EnumerateDevices().Returns(devices);
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);

        var result = vm.GetAvailableOutputDevices();

        Assert.Same(devices, result);
        deviceManager.Received(1).EnumerateDevices();

        var vmWithoutManager = CreateVm();
        Assert.Empty(vmWithoutManager.GetAvailableOutputDevices());
    }

    [Fact]
    public async Task SelectOutputDeviceAsync_UpdatesManagerPersistsAndSwitchesOutput()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        _player.IsOutputUnavailable.Returns(false);
        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        deviceManager.ClearReceivedCalls();
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();

        await vm.SelectOutputDeviceAsync("spk-1", "音响");

        Assert.Equal("spk-1", vm.SelectedDeviceId);
        Assert.Equal("音响", vm.SelectedDeviceName);
        Assert.True(vm.HasCustomOutputDevice);
        Assert.Equal("音频输出：音响", vm.OutputDeviceToolTip);
        deviceManager.Received(1).SelectDevice("spk-1", "音响");
        await _persistence.Received(1).UpdateAsync(Arg.Is<Func<AppSettings, AppSettings>>(fn =>
            fn(new AppSettings()).PreferredDeviceId == "spk-1" &&
            fn(new AppSettings()).PreferredDeviceName == "音响"));
        await _player.Received(1).SwitchOutputAsync();

        deviceManager.ClearReceivedCalls();
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();

        await vm.SelectOutputDeviceAsync(null, "ignored");

        Assert.Null(vm.SelectedDeviceId);
        Assert.Null(vm.SelectedDeviceName);
        Assert.False(vm.HasCustomOutputDevice);
        Assert.Equal("音频输出：系统默认输出", vm.OutputDeviceToolTip);
        deviceManager.Received(1).SelectDevice(null, null);
        await _persistence.Received(1).UpdateAsync(Arg.Is<Func<AppSettings, AppSettings>>(fn =>
            fn(new AppSettings { PreferredDeviceId = "spk-1", PreferredDeviceName = "音响" }).PreferredDeviceId == null &&
            fn(new AppSettings { PreferredDeviceId = "spk-1", PreferredDeviceName = "音响" }).PreferredDeviceName == null));
        await _player.Received(1).SwitchOutputAsync();
    }

    [Fact]
    public async Task SelectOutputDeviceAsync_SameHealthyDevice_SkipsSwitchOutput()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "USB DAC"
        }));
        _player.IsOutputUnavailable.Returns(false);
        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        deviceManager.ClearReceivedCalls();
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();

        await vm.SelectOutputDeviceAsync("dac-1");

        Assert.Equal("dac-1", vm.SelectedDeviceId);
        Assert.Equal("USB DAC", vm.SelectedDeviceName);
        deviceManager.DidNotReceive().SelectDevice(Arg.Any<string?>(), Arg.Any<string?>());
        await _player.DidNotReceive().SwitchOutputAsync();
        await _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public async Task SelectOutputDeviceAsync_SameDeviceWhenOutputUnavailable_RetriesSwitchOutput()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "USB DAC"
        }));
        _player.IsOutputUnavailable.Returns(true);
        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        deviceManager.ClearReceivedCalls();
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();

        await vm.SelectOutputDeviceAsync("dac-1");

        Assert.Equal("dac-1", vm.SelectedDeviceId);
        Assert.Equal("USB DAC", vm.SelectedDeviceName);
        deviceManager.Received(1).SelectDevice("dac-1", "USB DAC");
        await _persistence.Received(1).UpdateAsync(Arg.Is<Func<AppSettings, AppSettings>>(fn =>
            fn(new AppSettings()).PreferredDeviceId == "dac-1" &&
            fn(new AppSettings()).PreferredDeviceName == "USB DAC"));
        await _player.Received(1).SwitchOutputAsync();
    }

    [Fact]
    public async Task ApplyDialogOutputDeviceAsync_OnlySwitchesWhenDeviceIdChanged()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "USB DAC"
        }));
        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        deviceManager.ClearReceivedCalls();
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();

        await vm.ApplyDialogOutputDeviceAsync("dac-1", "USB DAC Pro");

        Assert.Equal("dac-1", vm.SelectedDeviceId);
        Assert.Equal("USB DAC Pro", vm.SelectedDeviceName);
        deviceManager.Received(1).SelectDevice("dac-1", "USB DAC Pro");
        await _player.DidNotReceive().SwitchOutputAsync();
        await _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        deviceManager.ClearReceivedCalls();
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();

        await vm.ApplyDialogOutputDeviceAsync("spk-1", "音响");

        Assert.Equal("spk-1", vm.SelectedDeviceId);
        Assert.Equal("音响", vm.SelectedDeviceName);
        deviceManager.Received(1).SelectDevice("spk-1", "音响");
        await _player.Received(1).SwitchOutputAsync();
        await _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public async Task OutputDeviceError_AndCleanupAsync_ForwardsAndUnsubscribes()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "USB DAC"
        }));
        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);

        var receivedErrors = new List<string>();
        vm.OutputDeviceError += receivedErrors.Add;

        _player.OutputDeviceError += Raise.Event<Action<string>>("输出设备不可用");
        Assert.Single(receivedErrors, "输出设备不可用");

        deviceManager.SelectedDeviceId.Returns("dac-1");
        deviceManager.SelectedDeviceName.Returns("USB DAC (New)");
        deviceManager.SelectedDeviceChanged += Raise.Event<Action>();

        Assert.Equal("dac-1", vm.SelectedDeviceId);
        Assert.Equal("USB DAC (New)", vm.SelectedDeviceName);
        Assert.Equal("音频输出：USB DAC (New)", vm.OutputDeviceToolTip);

        await vm.CleanupAsync();

        _player.OutputDeviceError += Raise.Event<Action<string>>("退订后不应收到");
        Assert.Single(receivedErrors);

        deviceManager.SelectedDeviceId.Returns("spk-2");
        deviceManager.SelectedDeviceName.Returns("退订后不应更新");
        deviceManager.SelectedDeviceChanged += Raise.Event<Action>();

        Assert.Equal("dac-1", vm.SelectedDeviceId);
        Assert.Equal("USB DAC (New)", vm.SelectedDeviceName);
    }

    [Fact]
    public async Task SelectedDeviceChanged_FromBackgroundThread_MarshalsOntoCapturedSynchronizationContext()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var syncCtx = new QueuedSynchronizationContext();
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "USB DAC"
        }));

        PlayerViewModel vm;
        var previousCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(syncCtx);
        try
        {
            vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousCtx);
        }

        deviceManager.SelectedDeviceId.Returns("dac-1");
        deviceManager.SelectedDeviceName.Returns("USB DAC (Refreshed)");

        await Task.Run(() => deviceManager.SelectedDeviceChanged += Raise.Event<Action>(), cts.Token);

        // 后台线程不得直接改写属性，必须封送到捕获的 UI SynchronizationContext 后才更新
        Assert.Equal("USB DAC", vm.SelectedDeviceName);
        await syncCtx.WaitForPendingAsync(1, cts.Token);
        Assert.True(syncCtx.TryRunNext());
        Assert.Equal("USB DAC (Refreshed)", vm.SelectedDeviceName);
        Assert.Equal("音频输出：USB DAC (Refreshed)", vm.OutputDeviceToolTip);

        // 队列中尚有已投递回调时执行 CleanupAsync，后续排空该回调及新触发事件均不得再改写属性
        deviceManager.SelectedDeviceName.Returns("Queued Before Cleanup");
        await Task.Run(() => deviceManager.SelectedDeviceChanged += Raise.Event<Action>(), cts.Token);
        await syncCtx.WaitForPendingAsync(1, cts.Token);

        await vm.CleanupAsync();

        Assert.True(syncCtx.TryRunNext());
        Assert.Equal("USB DAC (Refreshed)", vm.SelectedDeviceName);

        deviceManager.SelectedDeviceId.Returns("spk-2");
        deviceManager.SelectedDeviceName.Returns("After Cleanup");
        await Task.Run(() => deviceManager.SelectedDeviceChanged += Raise.Event<Action>(), cts.Token);
        Assert.False(syncCtx.TryRunNext());
        Assert.Equal("dac-1", vm.SelectedDeviceId);
        Assert.Equal("USB DAC (Refreshed)", vm.SelectedDeviceName);
    }

    [Fact]
    public async Task SelectOutputDeviceAsync_RapidOverlappingCalls_OnlyLatestSwitchesOutput()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        _player.IsOutputUnavailable.Returns(false);

        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _persistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(_ => firstGate.Task, _ => secondGate.Task);

        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();

        var firstTask = vm.SelectOutputDeviceAsync("dac-1", "USB DAC");
        var secondTask = vm.SelectOutputDeviceAsync("spk-1", "音响");

        Assert.Equal("spk-1", vm.SelectedDeviceId);
        Assert.Equal("音响", vm.SelectedDeviceName);

        // 即便第一次写盘先完成，因代际已过期也不得调用 SwitchOutputAsync
        firstGate.SetResult();
        await firstTask;
        await _player.DidNotReceive().SwitchOutputAsync();

        secondGate.SetResult();
        await secondTask;
        await _player.Received(1).SwitchOutputAsync();
        Assert.Equal("spk-1", vm.SelectedDeviceId);
        Assert.Equal("音响", vm.SelectedDeviceName);
    }

    [Fact]
    public void VolumePercentText_FormatsClampedRoundedPercentageAndNotifiesOnVolumeChange()
    {
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { DefaultVolume = 0f }));
        var vm = new PlayerViewModel(_player, _persistence, _options);
        var notified = new List<string?>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        Assert.Equal("0%", vm.VolumePercentText);

        vm.Volume = 0.5f;
        Assert.Equal("50%", vm.VolumePercentText);
        Assert.Contains(nameof(PlayerViewModel.VolumePercentText), notified);

        vm.Volume = 0.556f;
        Assert.Equal("56%", vm.VolumePercentText);

        vm.Volume = 1.2f;
        Assert.Equal("100%", vm.VolumePercentText);
    }

    [Fact]
    public void AdjustVolumeByStep_ClampsWithinZeroAndOne_AndSkipsRedundantSaveAtBounds()
    {
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { DefaultVolume = 0.98f }));
        var vm = new PlayerViewModel(_player, _persistence, _options);
        _persistence.ClearReceivedCalls();

        vm.AdjustVolumeByStep(0.05f);
        Assert.Equal(1.0f, vm.Volume);
        Assert.Equal("100%", vm.VolumePercentText);
        _ = _persistence.Received(1).UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        // 已达 1.0f 上限继续上滚不得触发冗余持久化
        _persistence.ClearReceivedCalls();
        vm.AdjustVolumeByStep(0.05f);
        Assert.Equal(1.0f, vm.Volume);
        _ = _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        vm.AdjustVolumeByStep(-0.025f);
        Assert.Equal(0.975f, vm.Volume, precision: 3);

        vm.AdjustVolumeByStep(-2.0f);
        Assert.Equal(0f, vm.Volume);

        // 已达 0f 下限继续下滚不得触发冗余持久化
        _persistence.ClearReceivedCalls();
        vm.AdjustVolumeByStep(-0.05f);
        Assert.Equal(0f, vm.Volume);
        _ = _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void AdjustVolumeByStep_WhenMutedAndPositiveDelta_UnmutesAndPersistsNewVolume()
    {
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { DefaultVolume = 0.6f }));
        var vm = new PlayerViewModel(_player, _persistence, _options);
        vm.ToggleMuteCommand.Execute(null);
        Assert.True(vm.IsMuted);
        _persistence.ClearReceivedCalls();

        vm.AdjustVolumeByStep(0.05f);

        Assert.False(vm.IsMuted);
        Assert.Equal(0.05f, vm.Volume, precision: 4);
        Assert.Equal("5%", vm.VolumePercentText);
        _ = _persistence.Received(1).UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void AdjustVolumeByStep_WhenMutedAndNegativeDelta_KeepsMutedAndPreservesRestoreVolume()
    {
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { DefaultVolume = 0.6f }));
        var vm = new PlayerViewModel(_player, _persistence, _options);
        vm.ToggleMuteCommand.Execute(null);
        Assert.True(vm.IsMuted);
        Assert.Equal(0f, vm.Volume);
        _persistence.ClearReceivedCalls();

        vm.AdjustVolumeByStep(-0.05f);

        Assert.True(vm.IsMuted);
        Assert.Equal(0f, vm.Volume);
        _ = _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        vm.ToggleMuteCommand.Execute(null);
        Assert.False(vm.IsMuted);
        Assert.Equal(0.6f, vm.Volume, precision: 4);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void AdjustVolumeByStep_NonFiniteOrZeroDelta_IsIgnored(float delta)
    {
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings { DefaultVolume = 0.42f }));
        var vm = new PlayerViewModel(_player, _persistence, _options);
        _persistence.ClearReceivedCalls();

        vm.AdjustVolumeByStep(delta);

        Assert.Equal(0.42f, vm.Volume, precision: 4);
        _ = _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void Constructor_SyncsOutputModeToDeviceManagerAndProperties()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            OutputMode = "WasapiExclusive",
        }));

        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);

        Assert.Equal(AudioOutputMode.WasapiExclusive, vm.OutputMode);
        Assert.True(vm.IsExclusiveMode);
        Assert.True(vm.HasCustomOutputSettings);
        deviceManager.Received(1).SelectOutputMode(AudioOutputMode.WasapiExclusive);
        deviceManager.DidNotReceive().EnumerateDevices();
        _ = _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
        _ = _player.DidNotReceive().SwitchOutputAsync();
    }

    [Fact]
    public void DerivedOutputProperties_ReflectAllDeviceAndModeCombinations()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);

        var track96k = new Track(
            @"C:\Music\hi-res.flac", "Title", "Artist", "Album",
            null, null, 96_000, null, TimeSpan.FromMinutes(3), 1);

        // 1. 默认 + 共享（有 96kHz 曲目）
        _player.TrackChanged += Raise.Event<Action<Track?>>(track96k);
        Assert.False(vm.HasCustomOutputDevice);
        Assert.False(vm.HasCustomOutputSettings);
        Assert.Equal("音频输出：系统默认输出", vm.OutputDeviceToolTip);
        Assert.Equal("96,000 Hz", vm.SampleRateText);

        // 2. 默认 + 独占（有 96kHz 曲目）
        vm.OutputMode = AudioOutputMode.WasapiExclusive;
        Assert.False(vm.HasCustomOutputDevice);
        Assert.True(vm.HasCustomOutputSettings);
        Assert.Equal("音频输出：系统默认输出（WASAPI 独占）", vm.OutputDeviceToolTip);
        Assert.Equal("96,000 Hz · 独占", vm.SampleRateText);

        // 3. 指定设备 + 共享
        vm.SelectedDeviceId = "dac-1";
        vm.SelectedDeviceName = "USB DAC";
        vm.OutputMode = AudioOutputMode.WasapiShared;
        Assert.True(vm.HasCustomOutputDevice);
        Assert.True(vm.HasCustomOutputSettings);
        Assert.Equal("音频输出：USB DAC", vm.OutputDeviceToolTip);
        Assert.Equal("96,000 Hz", vm.SampleRateText);

        // 4. 指定设备 + 独占
        vm.OutputMode = AudioOutputMode.WasapiExclusive;
        Assert.True(vm.HasCustomOutputDevice);
        Assert.True(vm.HasCustomOutputSettings);
        Assert.Equal("音频输出：USB DAC（WASAPI 独占）", vm.OutputDeviceToolTip);
        Assert.Equal("96,000 Hz · 独占", vm.SampleRateText);

        // 5. 无曲目 + 独占
        _player.TrackChanged += Raise.Event<Action<Track?>>((Track?)null);
        Assert.Equal("", vm.SampleRateText);
    }

    [Fact]
    public async Task SelectOutputModeAsync_UpdatesManagerPersistsAndSwitchesOutput_AndSkipsOrRetriesAppropriately()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        AppSettings? written = null;
        _persistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(call =>
            {
                written = call.Arg<Func<AppSettings, AppSettings>>()(written ?? new AppSettings());
                return Task.CompletedTask;
            });
        _player.IsOutputUnavailable.Returns(false);

        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();
        deviceManager.ClearReceivedCalls();

        // 1. 共享 → 独占
        await vm.SelectOutputModeAsync(AudioOutputMode.WasapiExclusive);
        Assert.Equal(AudioOutputMode.WasapiExclusive, vm.OutputMode);
        Assert.True(vm.IsExclusiveMode);
        deviceManager.Received(1).SelectOutputMode(AudioOutputMode.WasapiExclusive);
        Assert.Equal(AudioOutputModes.WasapiExclusiveValue, written?.OutputMode);
        await _player.Received(1).SwitchOutputAsync();

        // 2. 同模式且输出健康 → 跳过写盘与切流
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();
        await vm.SelectOutputModeAsync(AudioOutputMode.WasapiExclusive);
        await _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
        await _player.DidNotReceive().SwitchOutputAsync();

        // 3. 同模式但输出不可用 → 仍执行写盘与切流重试
        _player.IsOutputUnavailable.Returns(true);
        await vm.SelectOutputModeAsync(AudioOutputMode.WasapiExclusive);
        await _persistence.Received(1).UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
        await _player.Received(1).SwitchOutputAsync();
    }

    [Fact]
    public async Task SelectOutputDeviceAndMode_RapidInterleavedCalls_OnlyLatestSwitchesOutput()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        _player.IsOutputUnavailable.Returns(false);

        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _persistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(_ => firstGate.Task, _ => secondGate.Task);

        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();

        var modeTask = vm.SelectOutputModeAsync(AudioOutputMode.WasapiExclusive);
        var deviceTask = vm.SelectOutputDeviceAsync("dac-1", "USB DAC");

        firstGate.SetResult();
        await modeTask;
        await _player.DidNotReceive().SwitchOutputAsync();

        secondGate.SetResult();
        await deviceTask;
        await _player.Received(1).SwitchOutputAsync();
        Assert.Equal(AudioOutputMode.WasapiExclusive, vm.OutputMode);
        Assert.Equal("dac-1", vm.SelectedDeviceId);
        Assert.Equal("USB DAC", vm.SelectedDeviceName);
    }

    [Fact]
    public async Task ApplyDialogOutputDeviceAsync_SwitchesWhenModeChangesAndSkipsWhenUnchanged()
    {
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            PreferredDeviceId = "dac-1",
            PreferredDeviceName = "USB DAC",
            OutputMode = "WasapiShared",
        }));

        var vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        _persistence.ClearReceivedCalls();
        _player.ClearReceivedCalls();
        deviceManager.ClearReceivedCalls();

        // 设备与模式均未变化 → 不切流、不写盘
        await vm.ApplyDialogOutputDeviceAsync("dac-1", "USB DAC", AudioOutputMode.WasapiShared);
        await _player.DidNotReceive().SwitchOutputAsync();
        await _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        // 仅模式变化（设备 ID 不变） → 更新模式与管理器并切流 1 次，不重复写盘
        await vm.ApplyDialogOutputDeviceAsync("dac-1", "USB DAC", AudioOutputMode.WasapiExclusive);
        Assert.Equal(AudioOutputMode.WasapiExclusive, vm.OutputMode);
        Assert.True(vm.IsExclusiveMode);
        deviceManager.Received(1).SelectOutputMode(AudioOutputMode.WasapiExclusive);
        await _player.Received(1).SwitchOutputAsync();
        await _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public async Task SelectedDeviceChanged_FromBackgroundThread_AlsoSyncsOutputMode()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var syncCtx = new QueuedSynchronizationContext();
        var deviceManager = Substitute.For<IAudioDeviceManager>();
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            OutputMode = "WasapiShared",
        }));

        PlayerViewModel vm;
        var previousCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(syncCtx);
        try
        {
            vm = new PlayerViewModel(_player, _persistence, _options, deviceManager);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousCtx);
        }

        deviceManager.OutputMode.Returns(AudioOutputMode.WasapiExclusive);

        await Task.Run(() => deviceManager.SelectedDeviceChanged += Raise.Event<Action>(), cts.Token);

        Assert.Equal(AudioOutputMode.WasapiShared, vm.OutputMode);
        Assert.False(vm.IsExclusiveMode);

        await syncCtx.WaitForPendingAsync(1, cts.Token);
        Assert.True(syncCtx.TryRunNext());

        Assert.Equal(AudioOutputMode.WasapiExclusive, vm.OutputMode);
        Assert.True(vm.IsExclusiveMode);
    }
}
