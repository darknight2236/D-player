using DPlayer.Models;
using DPlayer.Services;
using NAudio.Wave;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class RoutingAudioOutputFactoryTests
{
    private sealed class FakeAsioBackend(IReadOnlyList<string> drivers) : IAsioBackend
    {
        public List<string> OpenedDrivers { get; } = new();
        public IReadOnlyList<string> GetDriverNames() => drivers;
        public IAsioSession OpenSession(string driverName)
        {
            OpenedDrivers.Add(driverName);
            return new DummySession(driverName);
        }

        private sealed class DummySession(string driverName) : IAsioSession
        {
            public string DriverName { get; } = driverName;
            public int OutputChannelCount => 2;
            public AsioDeviceState State => AsioDeviceState.Unconfigured;
            public event EventHandler<StoppedEventArgs>? Stopped { add { } remove { } }
            public event EventHandler? DriverResetRequest { add { } remove { } }
            public bool IsSampleRateSupported(int sampleRate) => true;
            public void ShowControlPanel() { }
            public void InitPlayback(IWaveProvider source, int[] outputChannels, bool autoStopOnEndOfStream) { }
            public void Start() { }
            public void Stop() { }
            public void Reinitialize() { }
            public void Dispose() { }
        }
    }

    [Theory]
    [InlineData(AudioOutputMode.WasapiShared)]
    [InlineData(AudioOutputMode.WasapiExclusive)]
    public void CreateOutput_InWasapiModes_DelegatesToWasapiFactoryWithoutStartingAsioHost(AudioOutputMode mode)
    {
        var manager = Substitute.For<IAudioDeviceManager>();
        manager.OutputMode.Returns(mode);
        var wasapiFactory = Substitute.For<IAudioOutputFactory>();
        var expected = Substitute.For<IWavePlayer>();
        wasapiFactory.CreateOutput().Returns(expected);

        using var host = new AsioStaThreadHost(new FakeAsioBackend(Array.Empty<string>()));
        var factory = new RoutingAudioOutputFactory(manager, wasapiFactory, host);

        var player = factory.CreateOutput();

        Assert.Same(expected, player);
        wasapiFactory.Received(1).CreateOutput();
        Assert.False(host.IsThreadStarted);
    }

    [Fact]
    public void CreateOutput_InAsioMode_WhenNoDriverSelected_ThrowsDistinctMessagesForZeroVsInstalledDrivers()
    {
        var manager = Substitute.For<IAudioDeviceManager>();
        manager.OutputMode.Returns(AudioOutputMode.Asio);
        manager.SelectedAsioDriver.Returns((string?)null);
        var wasapiFactory = Substitute.For<IAudioOutputFactory>();
        using var host = new AsioStaThreadHost(new FakeAsioBackend(Array.Empty<string>()));
        var factory = new RoutingAudioOutputFactory(manager, wasapiFactory, host);

        manager.EnumerateAsioDrivers().Returns(Array.Empty<string>());
        var noDriverEx = Assert.Throws<AudioOutputUnavailableException>(() => factory.CreateOutput());
        Assert.Contains("未检测到", noDriverEx.Message);
        Assert.Contains("64 位 ASIO 驱动", noDriverEx.Message);

        manager.EnumerateAsioDrivers().Returns(new[] { "Gustard USB Audio Device", "Realtek ASIO" });
        var unselectedEx = Assert.Throws<AudioOutputUnavailableException>(() => factory.CreateOutput());
        Assert.Contains("尚未选择 ASIO 输出驱动", unselectedEx.Message);

        wasapiFactory.DidNotReceive().CreateOutput();
        Assert.False(host.IsThreadStarted);
    }

    [Fact]
    public void CreateOutput_InAsioMode_WhenSelectedDriverNotInstalled_ThrowsUninstalledChineseException()
    {
        var manager = Substitute.For<IAudioDeviceManager>();
        manager.OutputMode.Returns(AudioOutputMode.Asio);
        manager.SelectedAsioDriver.Returns("Old Removed DAC");
        manager.EnumerateAsioDrivers().Returns(new[] { "Gustard USB Audio Device" });
        var wasapiFactory = Substitute.For<IAudioOutputFactory>();
        using var host = new AsioStaThreadHost(new FakeAsioBackend(new[] { "Gustard USB Audio Device" }));
        var factory = new RoutingAudioOutputFactory(manager, wasapiFactory, host);

        var ex = Assert.Throws<AudioOutputUnavailableException>(() => factory.CreateOutput());
        Assert.Contains("Old Removed DAC", ex.Message);
        Assert.Contains("未安装或已被卸载", ex.Message);
        wasapiFactory.DidNotReceive().CreateOutput();
    }

    [Fact]
    public void CreateOutput_InAsioMode_WhenDriverInstalled_ReturnsAsioManagedWavePlayerWithCanonicalDriverName()
    {
        var backend = new FakeAsioBackend(new[] { "Gustard USB Audio Device" });
        var manager = Substitute.For<IAudioDeviceManager>();
        manager.OutputMode.Returns(AudioOutputMode.Asio);
        manager.SelectedAsioDriver.Returns("  gustard usb audio device  ");
        manager.EnumerateAsioDrivers().Returns(new[] { "Gustard USB Audio Device" });
        var wasapiFactory = Substitute.For<IAudioOutputFactory>();
        using var host = new AsioStaThreadHost(backend);
        var factory = new RoutingAudioOutputFactory(manager, wasapiFactory, host);

        using var player = factory.CreateOutput();
        Assert.IsType<AsioManagedWavePlayer>(player);
        wasapiFactory.DidNotReceive().CreateOutput();
        Assert.False(host.IsThreadStarted); // 构造期不触碰硬件

        // Init 时传给后端的驱动名应为已安装列表中的规范大小写名称
        player.Init(new SilenceProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)));
        Assert.Equal(new[] { "Gustard USB Audio Device" }, backend.OpenedDrivers);
    }
}
