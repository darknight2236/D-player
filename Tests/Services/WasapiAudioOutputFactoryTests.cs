using System;
using System.Runtime.InteropServices;
using DPlayer.Services;
using DPlayer.Tests.TestSupport;
using NAudio.Wave;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class WasapiAudioOutputFactoryTests
{
    private sealed class DisposableDeviceHandle : IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    private sealed class FakeBackend : IWasapiOutputBackend
    {
        public bool HasDefault { get; set; } = true;
        public Func<IWavePlayer>? DefaultOutputFactory { get; set; }
        public DeviceLookupResult LookupResult { get; set; } = new(false, false, null);
        public IDisposable? HandleToReturn { get; set; }
        public Func<IDisposable, IWavePlayer>? DeviceOutputFactory { get; set; }
        public Action<string>? OnTryGetDevice { get; set; }
        public Exception? TryGetDeviceException { get; set; }
        public int HasDefaultCalls { get; private set; }
        public int DefaultRoutingCalls { get; private set; }
        public int TryGetDeviceCalls { get; private set; }
        public int DeviceOutputCalls { get; private set; }

        public bool HasDefaultEndpoint()
        {
            HasDefaultCalls++;
            return HasDefault;
        }

        public IWavePlayer CreateDefaultRoutingOutput()
        {
            DefaultRoutingCalls++;
            return DefaultOutputFactory?.Invoke() ?? new FakeWavePlayer();
        }

        public DeviceLookupResult TryGetDevice(string deviceId, out IDisposable? deviceHandle)
        {
            TryGetDeviceCalls++;
            OnTryGetDevice?.Invoke(deviceId);
            if (TryGetDeviceException is not null)
            {
                deviceHandle = null;
                throw TryGetDeviceException;
            }

            deviceHandle = LookupResult.Exists ? HandleToReturn : null;
            return LookupResult;
        }

        public IWavePlayer CreateDeviceOutput(IDisposable deviceHandle)
        {
            DeviceOutputCalls++;
            return DeviceOutputFactory?.Invoke(deviceHandle) ?? new FakeWavePlayer();
        }
    }

    private static IAudioDeviceManager CreateManager(string? id, string? name)
    {
        var mgr = Substitute.For<IAudioDeviceManager>();
        mgr.SelectedDeviceId.Returns(id);
        mgr.SelectedDeviceName.Returns(name);
        return mgr;
    }

    [Fact]
    public void Constructor_DoesNotTouchBackend_AndRejectsNulls()
    {
        var mgr = CreateManager(null, null);
        var backend = new FakeBackend();

        _ = new WasapiAudioOutputFactory(mgr, backend);

        Assert.Equal(0, backend.HasDefaultCalls);
        Assert.Equal(0, backend.DefaultRoutingCalls);
        Assert.Equal(0, backend.TryGetDeviceCalls);
        Assert.Equal(0, backend.DeviceOutputCalls);

        Assert.Throws<ArgumentNullException>(() => new WasapiAudioOutputFactory(null!));
        Assert.Throws<ArgumentNullException>(() => new WasapiAudioOutputFactory(null!, backend));
        Assert.Throws<ArgumentNullException>(() => new WasapiAudioOutputFactory(mgr, null!));
    }

    [Fact]
    public void CreateOutput_DefaultSelection_UsesDefaultRouting()
    {
        var mgr = CreateManager(null, null);
        var backend = new FakeBackend { HasDefault = true };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        using var output = factory.CreateOutput();

        Assert.NotNull(output);
        Assert.Equal(1, backend.DefaultRoutingCalls);
        Assert.Equal(0, backend.DeviceOutputCalls);
    }

    [Fact]
    public void CreateOutput_DefaultSelection_WhenNoDefaultEndpoint_ThrowsUnavailable()
    {
        var mgr = CreateManager(null, null);
        var backend = new FakeBackend { HasDefault = false };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        var ex = Assert.Throws<AudioOutputUnavailableException>(() => factory.CreateOutput());
        Assert.Null(ex.DeviceId);
    }

    [Fact]
    public void CreateOutput_DefaultSelection_WhenBuildThrowsComException_ThrowsUnavailable()
    {
        var mgr = CreateManager(null, null);
        var backend = new FakeBackend
        {
            HasDefault = true,
            DefaultOutputFactory = () => throw new COMException("endpoint vanished", unchecked((int)0x88890004)),
        };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        var ex = Assert.Throws<AudioOutputUnavailableException>(() => factory.CreateOutput());
        Assert.Null(ex.DeviceId);
        Assert.IsType<COMException>(ex.InnerException);
    }

    [Fact]
    public void CreateOutput_SpecificDeviceOffline_ThrowsWithSnapshotNameAndNeverFallsBackToDefault()
    {
        var handle = new DisposableDeviceHandle();
        var mgr = CreateManager("dac-1", "外置解码器");
        var backend = new FakeBackend
        {
            HasDefault = true,
            LookupResult = new DeviceLookupResult(Exists: true, IsActive: false, FriendlyName: null),
            HandleToReturn = handle,
        };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        var ex = Assert.Throws<AudioOutputUnavailableException>(() => factory.CreateOutput());

        Assert.Equal("dac-1", ex.DeviceId);
        Assert.Contains("外置解码器", ex.Message);
        Assert.Equal(0, backend.DefaultRoutingCalls);
        Assert.Equal(0, backend.DeviceOutputCalls);
        Assert.Equal(1, handle.DisposeCount); // 离线查找句柄必须释放
    }

    [Fact]
    public void CreateOutput_SpecificDeviceNotFound_ThrowsWithFallbackMessage()
    {
        var mgr = CreateManager("dac-missing", null);
        var backend = new FakeBackend { HasDefault = true, LookupResult = new DeviceLookupResult(false, false, null) };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        var ex = Assert.Throws<AudioOutputUnavailableException>(() => factory.CreateOutput());

        Assert.Equal("dac-missing", ex.DeviceId);
        Assert.Contains("所选输出设备", ex.Message);
        Assert.Equal(0, backend.DefaultRoutingCalls);
    }

    [Fact]
    public void CreateOutput_SpecificDeviceActive_RefreshesNameAndDisposesDeviceHandleWithPlayer()
    {
        var handle = new DisposableDeviceHandle();
        var innerPlayer = new FakeWavePlayer();
        var mgr = Substitute.For<IAudioDeviceManager>();
        mgr.SelectedDeviceId.Returns("dac-1");
        mgr.SelectedDeviceName.Returns("旧名称");
        var backend = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(Exists: true, IsActive: true, FriendlyName: "新解码器名称"),
            HandleToReturn = handle,
            DeviceOutputFactory = _ => innerPlayer,
        };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        var output = factory.CreateOutput();
        mgr.Received(1).SelectDevice("dac-1", "新解码器名称");
        Assert.Equal(0, handle.DisposeCount);

        output.Dispose();
        output.Dispose();

        Assert.Single(innerPlayer.Log, entry => entry == "Dispose");
        Assert.Equal(1, handle.DisposeCount);
    }

    [Fact]
    public void CreateOutput_SpecificDeviceBuildFails_DisposesHandleAndNeverFallsBackToDefault()
    {
        var handle = new DisposableDeviceHandle();
        var mgr = CreateManager("dac-1", "旧名称");
        var backend = new FakeBackend
        {
            HasDefault = true,
            LookupResult = new DeviceLookupResult(Exists: true, IsActive: true, FriendlyName: "USB DAC"),
            HandleToReturn = handle,
            DeviceOutputFactory = _ => throw new COMException("device invalidated", unchecked((int)0x88890004)),
        };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        var ex = Assert.Throws<AudioOutputUnavailableException>(() => factory.CreateOutput());

        Assert.Equal("dac-1", ex.DeviceId);
        Assert.Contains("USB DAC", ex.Message);
        Assert.IsType<COMException>(ex.InnerException);
        Assert.Equal(0, backend.DefaultRoutingCalls);
        Assert.Equal(1, handle.DisposeCount);
    }

    [Fact]
    public void CreateOutput_SpecificDeviceActive_WhenSelectionChangesDuringLookup_DoesNotOverwriteNewSelection()
    {
        string? currentId = "dac-1";
        string? currentName = "旧名称";
        var mgr = Substitute.For<IAudioDeviceManager>();
        mgr.SelectedDeviceId.Returns(_ => currentId);
        mgr.SelectedDeviceName.Returns(_ => currentName);
        mgr.When(x => x.SelectDevice(Arg.Any<string?>(), Arg.Any<string?>()))
            .Do(call =>
            {
                currentId = call.ArgAt<string?>(0);
                currentName = call.ArgAt<string?>(1);
            });

        var handle = new DisposableDeviceHandle();
        var backend = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(Exists: true, IsActive: true, FriendlyName: "新解码器名称"),
            HandleToReturn = handle,
            OnTryGetDevice = _ => mgr.SelectDevice("spk-2", "音响"),
        };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        using var output = factory.CreateOutput();

        mgr.DidNotReceive().SelectDevice("dac-1", Arg.Any<string?>());
        Assert.Equal("spk-2", mgr.SelectedDeviceId);
        Assert.Equal("音响", mgr.SelectedDeviceName);
    }

    [Fact]
    public void CreateOutput_SpecificDeviceActive_WrapperForwardsWavePlayerMembersAndEvents()
    {
        var handle = new DisposableDeviceHandle();
        var innerPlayer = new FakeWavePlayer();
        var mgr = CreateManager("dac-1", "USB DAC");
        var backend = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(Exists: true, IsActive: true, FriendlyName: "USB DAC"),
            HandleToReturn = handle,
            DeviceOutputFactory = _ => innerPlayer,
        };
        var factory = new WasapiAudioOutputFactory(mgr, backend);
        var source = Substitute.For<IWaveProvider>();

        using var output = factory.CreateOutput();

        Assert.Same(innerPlayer.OutputWaveFormat, output.OutputWaveFormat);
        Assert.Equal(PlaybackState.Stopped, output.PlaybackState);

        output.Volume = 0.42f;
        Assert.Equal(0.42f, innerPlayer.Volume);
        Assert.Equal(0.42f, output.Volume);

        int stoppedCount = 0;
        EventHandler<StoppedEventArgs> onStopped = (_, _) => stoppedCount++;
        output.PlaybackStopped += onStopped;

        output.Init(source);
        output.Play();
        Assert.Equal(PlaybackState.Playing, output.PlaybackState);

        output.Pause();
        Assert.Equal(PlaybackState.Paused, output.PlaybackState);

        output.Stop();
        Assert.Equal(PlaybackState.Stopped, output.PlaybackState);

        innerPlayer.RaiseStopped();
        Assert.Equal(1, stoppedCount);

        output.PlaybackStopped -= onStopped;
        innerPlayer.RaiseStopped();
        Assert.Equal(1, stoppedCount);

        Assert.Equal(
            new[] { "Subscribe", "Init", "Play", "Pause", "Stop", "Unsubscribe" },
            innerPlayer.Log);
    }

    [Fact]
    public void CreateOutput_WhitespaceDeviceId_NormalizesToDefaultRouting()
    {
        var mgr = CreateManager("   \t ", "遗留名称");
        var backend = new FakeBackend { HasDefault = true };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        using var output = factory.CreateOutput();

        Assert.NotNull(output);
        Assert.Equal(1, backend.DefaultRoutingCalls);
        Assert.Equal(0, backend.TryGetDeviceCalls);
        Assert.Equal(0, backend.DeviceOutputCalls);
    }

    [Fact]
    public void CreateOutput_TryGetDeviceThrowsComException_ThrowsUnavailableWithoutFallback()
    {
        var mgr = CreateManager("dac-1", "外置解码器");
        var backend = new FakeBackend
        {
            HasDefault = true,
            TryGetDeviceException = new COMException("enumeration failure", unchecked((int)0x80070005)),
        };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        var ex = Assert.Throws<AudioOutputUnavailableException>(() => factory.CreateOutput());

        Assert.Equal("dac-1", ex.DeviceId);
        Assert.Contains("外置解码器", ex.Message);
        Assert.IsType<COMException>(ex.InnerException);
        Assert.Equal(0, backend.DefaultRoutingCalls);
        Assert.Equal(0, backend.DeviceOutputCalls);
    }
}
