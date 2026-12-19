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
}
