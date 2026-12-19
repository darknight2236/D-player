using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DPlayer.Models;
using DPlayer.Services;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class WasapiAudioDeviceManagerTests
{
    private sealed class FakeProbe : IAudioEndpointProbe
    {
        public string? DefaultId { get; set; }
        public List<RawAudioEndpoint> Endpoints { get; } = new();
        public Exception? ThrowOnEnumerate { get; set; }
        public int ProbeCalls { get; private set; }

        public string? TryGetDefaultRenderDeviceId()
        {
            ProbeCalls++;
            if (ThrowOnEnumerate is not null) throw ThrowOnEnumerate;
            return DefaultId;
        }

        public IReadOnlyList<RawAudioEndpoint> EnumerateActiveRenderEndpoints()
        {
            ProbeCalls++;
            if (ThrowOnEnumerate is not null) throw ThrowOnEnumerate;
            return Endpoints;
        }
    }

    [Fact]
    public void Constructor_DoesNotTouchProbe()
    {
        var probe = new FakeProbe();
        _ = new WasapiAudioDeviceManager(probe);
        Assert.Equal(0, probe.ProbeCalls);
    }

    [Fact]
    public void EnumerateDevices_PlacesDefaultFirst_ThenSortsByNameThenId()
    {
        var probe = new FakeProbe { DefaultId = "dac-1" };
        probe.Endpoints.AddRange(new[]
        {
            new RawAudioEndpoint("spk-b", "Speakers"),
            new RawAudioEndpoint("amp-2", "Amp"),
            new RawAudioEndpoint("amp-1", "amp"),
            new RawAudioEndpoint("dac-1", "Zeta USB DAC"),
        });
        var mgr = new WasapiAudioDeviceManager(probe);

        var list = mgr.EnumerateDevices();

        Assert.Equal(4, list.Count);
        Assert.True(list[0].IsDefault);
        Assert.Equal("dac-1", list[0].Id);
        Assert.Equal(new[] { "amp-1", "amp-2", "spk-b" }, new[] { list[1].Id, list[2].Id, list[3].Id });
        Assert.All(list.Skip(1), d => Assert.False(d.IsDefault));
    }

    [Fact]
    public void EnumerateDevices_WhenProbeThrows_ReturnsEmptyWithoutThrowing()
    {
        var probe = new FakeProbe { ThrowOnEnumerate = new COMException("no audio service") };
        var mgr = new WasapiAudioDeviceManager(probe);

        var list = mgr.EnumerateDevices();

        Assert.Empty(list);
    }

    [Fact]
    public void SelectDevice_WhitespaceAndCaseDifference_NormalizesAndPreservesSnapshotName()
    {
        var mgr = new WasapiAudioDeviceManager(new FakeProbe());

        mgr.SelectDevice("   ", "ShouldClear");
        Assert.Null(mgr.SelectedDeviceId);
        Assert.Null(mgr.SelectedDeviceName);

        mgr.SelectDevice("dac-id", "USB DAC");
        mgr.SelectDevice("DAC-ID", null);

        Assert.Equal("DAC-ID", mgr.SelectedDeviceId);
        Assert.Equal("USB DAC", mgr.SelectedDeviceName);

        mgr.SelectDevice("speaker-id", null);
        Assert.Equal("speaker-id", mgr.SelectedDeviceId);
        Assert.Null(mgr.SelectedDeviceName);
    }

    [Fact]
    public void SelectDevice_RaisesChangedOnlyWhenIdOrNameChanges()
    {
        var mgr = new WasapiAudioDeviceManager(new FakeProbe());
        int events = 0;
        mgr.SelectedDeviceChanged += () => events++;

        mgr.SelectDevice(null, null); // 初始即 null → 不触发
        mgr.SelectDevice("dac", "DAC");
        mgr.SelectDevice("dac", "DAC"); // 重复同值 → 不触发
        mgr.SelectDevice("dac", "DAC v2"); // 名称更新 → 触发
        mgr.SelectDevice(null, "ignored"); // 切回默认 → 触发且 name 归 null

        Assert.Equal(3, events);
        Assert.Null(mgr.SelectedDeviceName);
    }

    [Fact]
    public void SelectDevice_NullClearsNameEvenWhenDeviceNamePassed()
    {
        var mgr = new WasapiAudioDeviceManager(new FakeProbe());
        mgr.SelectDevice("id", "DAC");
        mgr.SelectDevice(null, "NonNullIgnored");
        Assert.Null(mgr.SelectedDeviceId);
        Assert.Null(mgr.SelectedDeviceName);
    }

    [Fact]
    public void AudioOutputModes_ParseNormalizeAndFormat_HandleAllVariantsAndFallbacks()
    {
        Assert.Equal(AudioOutputMode.WasapiExclusive, AudioOutputModes.ParseOrDefault("WasapiExclusive"));
        Assert.Equal(AudioOutputMode.WasapiExclusive, AudioOutputModes.ParseOrDefault("  wasapiexclusive "));
        Assert.Equal(AudioOutputMode.Asio, AudioOutputModes.ParseOrDefault("Asio"));
        Assert.Equal(AudioOutputMode.Asio, AudioOutputModes.ParseOrDefault("  asio "));

        Assert.Equal(AudioOutputMode.WasapiShared, AudioOutputModes.ParseOrDefault(null));
        Assert.Equal(AudioOutputMode.WasapiShared, AudioOutputModes.ParseOrDefault(""));
        Assert.Equal(AudioOutputMode.WasapiShared, AudioOutputModes.ParseOrDefault("   "));
        Assert.Equal(AudioOutputMode.WasapiShared, AudioOutputModes.ParseOrDefault("WasapiShared"));
        Assert.Equal(AudioOutputMode.WasapiShared, AudioOutputModes.ParseOrDefault("UnknownMode"));

        Assert.Equal(AudioOutputMode.WasapiExclusive, AudioOutputModes.Normalize(AudioOutputMode.WasapiExclusive));
        Assert.Equal(AudioOutputMode.Asio, AudioOutputModes.Normalize(AudioOutputMode.Asio));
        Assert.Equal(AudioOutputMode.WasapiShared, AudioOutputModes.Normalize(AudioOutputMode.WasapiShared));
        Assert.Equal(AudioOutputMode.WasapiShared, AudioOutputModes.Normalize((AudioOutputMode)99));

        Assert.Equal(AudioOutputModes.WasapiExclusiveValue, AudioOutputMode.WasapiExclusive.ToSettingValue());
        Assert.Equal(AudioOutputModes.AsioValue, AudioOutputMode.Asio.ToSettingValue());
        Assert.Equal(AudioOutputModes.WasapiSharedValue, AudioOutputMode.WasapiShared.ToSettingValue());
        Assert.Equal(AudioOutputModes.WasapiSharedValue, ((AudioOutputMode)99).ToSettingValue());
    }

    [Fact]
    public void SelectOutputMode_NormalizesAndRaisesChangedOnlyOnActualChange()
    {
        var mgr = new WasapiAudioDeviceManager(new FakeProbe());
        Assert.Equal(AudioOutputMode.WasapiShared, mgr.OutputMode);

        int events = 0;
        mgr.SelectedDeviceChanged += () => events++;

        mgr.SelectOutputMode(AudioOutputMode.WasapiShared);
        Assert.Equal(0, events);

        mgr.SelectOutputMode(AudioOutputMode.WasapiExclusive);
        Assert.Equal(AudioOutputMode.WasapiExclusive, mgr.OutputMode);
        Assert.Equal(1, events);

        mgr.SelectOutputMode(AudioOutputMode.WasapiExclusive);
        Assert.Equal(1, events);

        mgr.SelectOutputMode((AudioOutputMode)42);
        Assert.Equal(AudioOutputMode.WasapiShared, mgr.OutputMode);
        Assert.Equal(2, events);
    }

    private sealed class FakeAsioBackend : IAsioBackend
    {
        public IReadOnlyList<string> Drivers { get; set; } = Array.Empty<string>();
        public Exception? ThrowOnEnumerate { get; set; }
        public string? LastPanelDriver { get; private set; }
        public int PanelCalls { get; private set; }

        public IReadOnlyList<string> GetDriverNames()
        {
            if (ThrowOnEnumerate is not null) throw ThrowOnEnumerate;
            return Drivers;
        }

        public IAsioSession OpenSession(string driverName) => new StubSession(driverName, () =>
        {
            LastPanelDriver = driverName;
            PanelCalls++;
        });

        private sealed class StubSession(string driverName, Action onPanel) : IAsioSession
        {
            public string DriverName { get; } = driverName;
            public int OutputChannelCount => 2;
            public NAudio.Wave.AsioDeviceState State => NAudio.Wave.AsioDeviceState.Unconfigured;
            public event EventHandler<NAudio.Wave.StoppedEventArgs>? Stopped { add { } remove { } }
            public event EventHandler? DriverResetRequest { add { } remove { } }
            public bool IsSampleRateSupported(int sampleRate) => true;
            public void ShowControlPanel() => onPanel();
            public void InitPlayback(NAudio.Wave.IWaveProvider source, int[] outputChannels, bool autoStopOnEndOfStream) { }
            public void Start() { }
            public void Stop() { }
            public void Reinitialize() { }
            public void Dispose() { }
        }
    }

    [Fact]
    public void EnumerateAsioDrivers_TrimsDeduplicatesAndSortsCaseInsensitively_AndReturnsEmptyOnException()
    {
        var backend = new FakeAsioBackend
        {
            Drivers = new[] { "  Realtek ASIO ", "", "   ", "gustard usb audio device", "Gustard USB Audio Device", "DSDTranscoder" }
        };
        using var host = new AsioStaThreadHost(backend);
        var mgr = new WasapiAudioDeviceManager(new FakeProbe(), host);

        var drivers = mgr.EnumerateAsioDrivers();
        Assert.Equal(new[] { "DSDTranscoder", "gustard usb audio device", "Realtek ASIO" }, drivers);
        Assert.False(host.IsThreadStarted);

        backend.ThrowOnEnumerate = new InvalidOperationException("registry unavailable");
        Assert.Empty(mgr.EnumerateAsioDrivers());
    }

    [Fact]
    public void SelectAsioDriver_IsOrthogonalToWasapiSelection_NormalizesWhitespace_AndRaisesChangedOnlyOnDiff()
    {
        using var host = new AsioStaThreadHost(new FakeAsioBackend());
        var mgr = new WasapiAudioDeviceManager(new FakeProbe(), host);

        mgr.SelectDevice("wasapi-1", "USB DAC");
        int events = 0;
        mgr.SelectedDeviceChanged += () => events++;

        mgr.SelectAsioDriver("   "); // 初始即 null → 不触发
        Assert.Null(mgr.SelectedAsioDriver);
        Assert.Equal(0, events);

        mgr.SelectAsioDriver("  Gustard USB Audio Device  ");
        Assert.Equal("Gustard USB Audio Device", mgr.SelectedAsioDriver);
        Assert.Equal("wasapi-1", mgr.SelectedDeviceId);
        Assert.Equal("USB DAC", mgr.SelectedDeviceName);
        Assert.Equal(1, events);

        mgr.SelectAsioDriver("Gustard USB Audio Device"); // 同值不重复触发
        Assert.Equal(1, events);

        // 变更 WASAPI 不覆盖 ASIO
        mgr.SelectDevice(null, null);
        Assert.Equal("Gustard USB Audio Device", mgr.SelectedAsioDriver);
        Assert.Equal(2, events);

        mgr.SelectAsioDriver(null);
        Assert.Null(mgr.SelectedAsioDriver);
        Assert.Equal(3, events);
    }

    [Fact]
    public async Task OpenAsioControlPanelAsync_DelegatesToHost()
    {
        var ct = TestContext.Current.CancellationToken;
        var backend = new FakeAsioBackend { Drivers = new[] { "Gustard USB Audio Device" } };
        using var host = new AsioStaThreadHost(backend);
        var mgr = new WasapiAudioDeviceManager(new FakeProbe(), host);

        await mgr.OpenAsioControlPanelAsync("Gustard USB Audio Device").WaitAsync(ct);

        Assert.Equal(1, backend.PanelCalls);
        Assert.Equal("Gustard USB Audio Device", backend.LastPanelDriver);
    }
}
