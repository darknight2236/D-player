using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DPlayer.Models;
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

    private sealed class CapturingWavePlayer : IWavePlayer
    {
        private EventHandler<StoppedEventArgs>? _playbackStopped;

        public PlaybackState PlaybackState { get; private set; } = PlaybackState.Stopped;
        public float Volume { get; set; } = 1f;
        public WaveFormat OutputWaveFormat { get; private set; } = WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2);
        public List<string> Log { get; } = new();
        public Exception? InitException { get; set; }
        public Action? OnStop { get; set; }
        public Action? OnDispose { get; set; }
        public IWaveProvider? CapturedProvider { get; private set; }
        public int DisposeCount { get; private set; }

        public event EventHandler<StoppedEventArgs>? PlaybackStopped
        {
            add
            {
                Log.Add("Subscribe");
                _playbackStopped += value;
            }
            remove
            {
                Log.Add("Unsubscribe");
                _playbackStopped -= value;
            }
        }

        public void Init(IWaveProvider waveProvider)
        {
            Log.Add("Init");
            CapturedProvider = waveProvider;
            OutputWaveFormat = waveProvider.WaveFormat;
            if (InitException is not null)
            {
                throw InitException;
            }
        }

        public void Play()
        {
            Log.Add("Play");
            PlaybackState = PlaybackState.Playing;
        }

        public void Pause()
        {
            Log.Add("Pause");
            PlaybackState = PlaybackState.Paused;
        }

        public void Stop()
        {
            Log.Add("Stop");
            OnStop?.Invoke();
            PlaybackState = PlaybackState.Stopped;
        }

        public void RaiseStopped(Exception? exception = null)
        {
            PlaybackState = PlaybackState.Stopped;
            _playbackStopped?.Invoke(this, new StoppedEventArgs(exception!));
        }

        public void Dispose()
        {
            OnDispose?.Invoke();
            DisposeCount++;
            Log.Add("Dispose");
        }
    }

    private sealed class ConstantFloatWaveProvider : IWaveProvider
    {
        private readonly float _sample;

        public ConstantFloatWaveProvider(int sampleRate, int channels, float sample = 0.5f)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _sample = sample;
        }

        public WaveFormat WaveFormat { get; }
        public int ReadCalls { get; private set; }

        public int Read(Span<byte> buffer)
        {
            ReadCalls++;
            int samples = buffer.Length / 4;
            for (int i = 0; i < samples; i++)
            {
                BitConverter.TryWriteBytes(buffer.Slice(i * 4, 4), _sample);
            }

            return samples * 4;
        }
    }

    private sealed class FiniteFloatWaveProvider : IWaveProvider
    {
        private readonly float _sample;
        private int _remainingFrames;

        public FiniteFloatWaveProvider(int sampleRate, int channels, int remainingFrames, float sample = 0.5f)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _remainingFrames = remainingFrames;
            _sample = sample;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(Span<byte> buffer)
        {
            if (_remainingFrames <= 0)
            {
                return 0;
            }

            int framesRequested = buffer.Length / WaveFormat.BlockAlign;
            int framesToWrite = Math.Min(framesRequested, _remainingFrames);
            int samples = framesToWrite * WaveFormat.Channels;
            for (int i = 0; i < samples; i++)
            {
                BitConverter.TryWriteBytes(buffer.Slice(i * 4, 4), _sample);
            }

            _remainingFrames -= framesToWrite;
            return framesToWrite * WaveFormat.BlockAlign;
        }
    }

    private sealed class FakeBackend : IWasapiOutputBackend
    {
        public bool HasDefault { get; set; } = true;
        public Func<IWavePlayer>? DefaultOutputFactory { get; set; }
        public DeviceLookupResult DefaultDeviceLookupResult { get; set; } = new(true, true, "系统默认设备");
        public IDisposable? DefaultDeviceHandleToReturn { get; set; }
        public Exception? TryGetDefaultDeviceException { get; set; }
        public DeviceLookupResult LookupResult { get; set; } = new(false, false, null);
        public IDisposable? HandleToReturn { get; set; }
        public Func<IDisposable, IWavePlayer>? DeviceOutputFactory { get; set; }
        public Func<IDisposable, AudioOutputMode, ExclusiveSyncStrategy, IWavePlayer>? DeviceOutputWithStrategyFactory { get; set; }
        public Func<IWavePlayer, WaveFormat, bool>? FormatSupportedPredicate { get; set; }
        public Action<string>? OnTryGetDevice { get; set; }
        public Exception? TryGetDeviceException { get; set; }
        public int HasDefaultCalls { get; private set; }
        public int DefaultRoutingCalls { get; private set; }
        public int TryGetDefaultDeviceCalls { get; private set; }
        public int TryGetDeviceCalls { get; private set; }
        public int DeviceOutputCalls { get; private set; }
        public List<(AudioOutputMode Mode, ExclusiveSyncStrategy Strategy)> RequestedOutputs { get; } = new();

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

        public DeviceLookupResult TryGetDefaultDevice(out IDisposable? deviceHandle)
        {
            TryGetDefaultDeviceCalls++;
            if (TryGetDefaultDeviceException is not null)
            {
                deviceHandle = null;
                throw TryGetDefaultDeviceException;
            }

            deviceHandle = DefaultDeviceLookupResult.Exists ? DefaultDeviceHandleToReturn : null;
            return DefaultDeviceLookupResult;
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

        public IWavePlayer CreateDeviceOutput(
            IDisposable deviceHandle,
            AudioOutputMode mode,
            ExclusiveSyncStrategy syncStrategy = ExclusiveSyncStrategy.EventPreferred)
        {
            DeviceOutputCalls++;
            RequestedOutputs.Add((mode, syncStrategy));
            if (DeviceOutputWithStrategyFactory is not null)
            {
                return DeviceOutputWithStrategyFactory(deviceHandle, mode, syncStrategy);
            }

            return DeviceOutputFactory?.Invoke(deviceHandle) ?? new FakeWavePlayer();
        }

        public bool IsFormatSupported(IWavePlayer player, WaveFormat format) =>
            FormatSupportedPredicate?.Invoke(player, format) ?? true;
    }

    private static IAudioDeviceManager CreateManager(
        string? id,
        string? name,
        AudioOutputMode mode = AudioOutputMode.WasapiShared)
    {
        var mgr = Substitute.For<IAudioDeviceManager>();
        mgr.SelectedDeviceId.Returns(id);
        mgr.SelectedDeviceName.Returns(name);
        mgr.OutputMode.Returns(mode);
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

    [Fact]
    public void CreateOutput_DefaultSelectionExclusive_UsesDefaultDeviceWithoutPinningSelectedDeviceId()
    {
        var handle = new DisposableDeviceHandle();
        var inner = new CapturingWavePlayer();
        var mgr = CreateManager(null, null, AudioOutputMode.WasapiExclusive);
        var backend = new FakeBackend
        {
            DefaultDeviceLookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            DefaultDeviceHandleToReturn = handle,
            DeviceOutputWithStrategyFactory = (_, _, _) => inner,
        };
        var factory = new WasapiAudioOutputFactory(mgr, backend);

        var output = factory.CreateOutput();

        Assert.Equal(1, backend.TryGetDefaultDeviceCalls);
        Assert.Equal(0, backend.DefaultRoutingCalls);
        Assert.Single(backend.RequestedOutputs);
        Assert.Equal((AudioOutputMode.WasapiExclusive, ExclusiveSyncStrategy.EventPreferred), backend.RequestedOutputs[0]);
        mgr.DidNotReceive().SelectDevice(Arg.Any<string?>(), Arg.Any<string?>());
        Assert.Equal(0, handle.DisposeCount);

        output.Dispose();
        output.Dispose();

        Assert.Equal(1, inner.DisposeCount);
        Assert.Equal(1, handle.DisposeCount);
    }

    [Fact]
    public void CreateOutput_DefaultSelectionExclusive_WhenNoDefaultDevice_ThrowsUnavailable()
    {
        var mgr = CreateManager(null, null, AudioOutputMode.WasapiExclusive);

        // 场景 1：不存在默认设备
        var bMissing = new FakeBackend
        {
            DefaultDeviceLookupResult = new DeviceLookupResult(false, false, null),
        };
        var ex1 = Assert.Throws<AudioOutputUnavailableException>(() =>
            new WasapiAudioOutputFactory(mgr, bMissing).CreateOutput());
        Assert.Null(ex1.DeviceId);

        // 场景 2：默认设备非 Active（释放句柄）
        var inactiveHandle = new DisposableDeviceHandle();
        var bInactive = new FakeBackend
        {
            DefaultDeviceLookupResult = new DeviceLookupResult(true, false, "Disabled DAC"),
            DefaultDeviceHandleToReturn = inactiveHandle,
        };
        var ex2 = Assert.Throws<AudioOutputUnavailableException>(() =>
            new WasapiAudioOutputFactory(mgr, bInactive).CreateOutput());
        Assert.Null(ex2.DeviceId);
        Assert.Equal(1, inactiveHandle.DisposeCount);

        // 场景 3：TryGetDefaultDevice 抛 COMException
        var bError = new FakeBackend
        {
            TryGetDefaultDeviceException = new COMException("audio service down", unchecked((int)0x88890004)),
        };
        var ex3 = Assert.Throws<AudioOutputUnavailableException>(() =>
            new WasapiAudioOutputFactory(mgr, bError).CreateOutput());
        Assert.Null(ex3.DeviceId);
        Assert.IsType<COMException>(ex3.InnerException);
    }

    [Fact]
    public void CreateOutput_SpecificDeviceExclusive_PassesExclusiveModeAndNeverFallsBackWhenOffline()
    {
        // 在线透传 WasapiExclusive
        var onlineHandle = new DisposableDeviceHandle();
        var mgrOnline = CreateManager("dac-1", "USB DAC", AudioOutputMode.WasapiExclusive);
        var backendOnline = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = onlineHandle,
        };
        using (var output = new WasapiAudioOutputFactory(mgrOnline, backendOnline).CreateOutput())
        {
            Assert.Single(backendOnline.RequestedOutputs);
            Assert.Equal((AudioOutputMode.WasapiExclusive, ExclusiveSyncStrategy.EventPreferred), backendOnline.RequestedOutputs[0]);
            Assert.Equal(0, backendOnline.TryGetDefaultDeviceCalls);
            Assert.Equal(0, backendOnline.DefaultRoutingCalls);
        }

        // 离线不回退默认设备
        var offlineHandle = new DisposableDeviceHandle();
        var mgrOffline = CreateManager("dac-2", "台式耳放", AudioOutputMode.WasapiExclusive);
        var backendOffline = new FakeBackend
        {
            HasDefault = true,
            DefaultDeviceLookupResult = new DeviceLookupResult(true, true, "板载声卡"),
            DefaultDeviceHandleToReturn = new DisposableDeviceHandle(),
            LookupResult = new DeviceLookupResult(true, false, null),
            HandleToReturn = offlineHandle,
        };
        var ex = Assert.Throws<AudioOutputUnavailableException>(() =>
            new WasapiAudioOutputFactory(mgrOffline, backendOffline).CreateOutput());
        Assert.Equal("dac-2", ex.DeviceId);
        Assert.Contains("台式耳放", ex.Message);
        Assert.Equal(0, backendOffline.TryGetDefaultDeviceCalls);
        Assert.Equal(0, backendOffline.DefaultRoutingCalls);
        Assert.Equal(1, offlineHandle.DisposeCount);
    }

    [Fact]
    public void ExclusiveMode_PauseAndResume_UsesSilenceGateWithoutPausingInnerPlayer()
    {
        var handle = new DisposableDeviceHandle();
        var inner = new CapturingWavePlayer();
        var mgr = CreateManager("dac-1", "USB DAC", AudioOutputMode.WasapiExclusive);
        var backend = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = handle,
            DeviceOutputWithStrategyFactory = (_, _, _) => inner,
        };
        var upstream = new ConstantFloatWaveProvider(48_000, 2, 0.5f);
        using var output = new WasapiAudioOutputFactory(mgr, backend).CreateOutput();

        output.Init(upstream);
        output.Play();
        Assert.Equal(PlaybackState.Playing, output.PlaybackState);
        Assert.NotNull(inner.CapturedProvider);

        var buf = new byte[inner.CapturedProvider!.WaveFormat.BlockAlign * 4];
        int playRead = inner.CapturedProvider.Read(buf);
        Assert.Equal(buf.Length, playRead);
        Assert.Contains(buf, b => b != 0);
        int readsAfterPlay = upstream.ReadCalls;
        Assert.True(readsAfterPlay > 0);

        // 独占暂停：不调用内层 Pause()，对外报 Paused，底层读到全 0x00 且不再拉取上游
        output.Pause();
        Assert.DoesNotContain("Pause", inner.Log);
        Assert.Equal(PlaybackState.Paused, output.PlaybackState);
        Array.Fill(buf, (byte)0xFF);
        int pauseRead = inner.CapturedProvider.Read(buf);
        Assert.Equal(buf.Length, pauseRead);
        Assert.All(buf, b => Assert.Equal((byte)0x00, b));
        Assert.Equal(readsAfterPlay, upstream.ReadCalls);

        // 续播：立即恢复拉取非零上游数据
        output.Play();
        Assert.Equal(PlaybackState.Playing, output.PlaybackState);
        Array.Clear(buf);
        int resumeRead = inner.CapturedProvider.Read(buf);
        Assert.Equal(buf.Length, resumeRead);
        Assert.Contains(buf, b => b != 0);
        Assert.True(upstream.ReadCalls > readsAfterPlay);
    }

    [Fact]
    public void ExclusiveMode_PauseSilenceGate_ResetsOnStopAndFaultedPlaybackStopped()
    {
        var mgr = CreateManager("dac-1", "USB DAC", AudioOutputMode.WasapiExclusive);

        // 子场景 A：门控暂停态调用 Stop() 后再 Play()，必须立刻输出非零样本
        var innerA = new CapturingWavePlayer();
        var backendA = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = new DisposableDeviceHandle(),
            DeviceOutputWithStrategyFactory = (_, _, _) => innerA,
        };
        using (var outputA = new WasapiAudioOutputFactory(mgr, backendA).CreateOutput())
        {
            outputA.Init(new ConstantFloatWaveProvider(48_000, 2, 0.5f));
            outputA.Play();
            outputA.Pause();
            Assert.Equal(PlaybackState.Paused, outputA.PlaybackState);

            outputA.Stop();
            Assert.Equal(PlaybackState.Stopped, outputA.PlaybackState);

            outputA.Play();
            Assert.Equal(PlaybackState.Playing, outputA.PlaybackState);
            var buf = new byte[innerA.CapturedProvider!.WaveFormat.BlockAlign * 2];
            Assert.Equal(buf.Length, innerA.CapturedProvider.Read(buf));
            Assert.Contains(buf, b => b != 0);
        }

        // 子场景 B：门控暂停态内层触发异常 PlaybackStopped → 外层收到回调、归 Stopped、门控复位
        var innerB = new CapturingWavePlayer();
        var backendB = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = new DisposableDeviceHandle(),
            DeviceOutputWithStrategyFactory = (_, _, _) => innerB,
        };
        using (var outputB = new WasapiAudioOutputFactory(mgr, backendB).CreateOutput())
        {
            Exception? receivedError = null;
            outputB.PlaybackStopped += (_, e) => receivedError = e.Exception;

            outputB.Init(new ConstantFloatWaveProvider(48_000, 2, 0.5f));
            outputB.Play();
            outputB.Pause();
            Assert.Equal(PlaybackState.Paused, outputB.PlaybackState);

            var unplugEx = new COMException("unplugged", unchecked((int)0x88890004));
            innerB.RaiseStopped(unplugEx);

            Assert.Same(unplugEx, receivedError);
            Assert.Equal(PlaybackState.Stopped, outputB.PlaybackState);
            var buf = new byte[innerB.CapturedProvider!.WaveFormat.BlockAlign * 2];
            Assert.Equal(buf.Length, innerB.CapturedProvider.Read(buf));
            Assert.Contains(buf, b => b != 0);
        }
    }

    [Fact]
    public void ExclusiveMode_PauseSilenceGate_StaysMutedDuringInnerStopAndDispose_AndResetsAfterStop()
    {
        var mgr = CreateManager("dac-1", "USB DAC", AudioOutputMode.WasapiExclusive);

        // 子场景 A：门控暂停态调用 Stop()，内层 Stop() 期间门控仍需输出全零且不拉上游，返回后复位
        var innerA = new CapturingWavePlayer();
        var upstreamA = new ConstantFloatWaveProvider(48_000, 2, 0.5f);
        var backendA = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = new DisposableDeviceHandle(),
            DeviceOutputWithStrategyFactory = (_, _, _) => innerA,
        };
        using (var outputA = new WasapiAudioOutputFactory(mgr, backendA).CreateOutput())
        {
            outputA.Init(upstreamA);
            outputA.Play();
            outputA.Pause();
            int readsWhilePaused = upstreamA.ReadCalls;

            var inFlightStopBuf = new byte[innerA.CapturedProvider!.WaveFormat.BlockAlign * 2];
            Array.Fill(inFlightStopBuf, (byte)0xFF);
            int readsDuringStop = -1;
            int stopReadCount = -1;
            innerA.OnStop = () =>
            {
                stopReadCount = innerA.CapturedProvider!.Read(inFlightStopBuf);
                readsDuringStop = upstreamA.ReadCalls;
            };

            outputA.Stop();

            Assert.Equal(inFlightStopBuf.Length, stopReadCount);
            Assert.All(inFlightStopBuf, b => Assert.Equal((byte)0x00, b));
            Assert.Equal(readsWhilePaused, readsDuringStop);
            Assert.Equal(PlaybackState.Stopped, outputA.PlaybackState);

            var afterStopBuf = new byte[innerA.CapturedProvider!.WaveFormat.BlockAlign * 2];
            Assert.Equal(afterStopBuf.Length, innerA.CapturedProvider.Read(afterStopBuf));
            Assert.Contains(afterStopBuf, b => b != 0);
            Assert.True(upstreamA.ReadCalls > readsWhilePaused);
        }

        // 子场景 B：门控暂停态调用 Dispose()，内层 Dispose() 期间门控全程输出全零且不拉上游
        var innerB = new CapturingWavePlayer();
        var upstreamB = new ConstantFloatWaveProvider(48_000, 2, 0.5f);
        var backendB = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = new DisposableDeviceHandle(),
            DeviceOutputWithStrategyFactory = (_, _, _) => innerB,
        };
        var outputB = new WasapiAudioOutputFactory(mgr, backendB).CreateOutput();
        outputB.Init(upstreamB);
        outputB.Play();
        outputB.Pause();
        int readsWhilePausedB = upstreamB.ReadCalls;

        var inFlightDisposeBuf = new byte[innerB.CapturedProvider!.WaveFormat.BlockAlign * 2];
        Array.Fill(inFlightDisposeBuf, (byte)0xFF);
        int readsDuringDispose = -1;
        int disposeReadCount = -1;
        innerB.OnDispose = () =>
        {
            disposeReadCount = innerB.CapturedProvider!.Read(inFlightDisposeBuf);
            readsDuringDispose = upstreamB.ReadCalls;
        };

        outputB.Dispose();

        Assert.Equal(inFlightDisposeBuf.Length, disposeReadCount);
        Assert.All(inFlightDisposeBuf, b => Assert.Equal((byte)0x00, b));
        Assert.Equal(readsWhilePausedB, readsDuringDispose);
    }

    [Fact]
    public void ExclusiveMode_SyncPeriodFallback_MigratesSubscriptionAndPreservesDeviceHandleUntilDispose()
    {
        var mgr = CreateManager("dac-1", "USB DAC", AudioOutputMode.WasapiExclusive);

        // 场景 1：第 1 档 0x88890020 → 第 2 档 0x88890016 → 第 3 档 PollingFallback 成功
        var handle = new DisposableDeviceHandle();
        var p1 = new CapturingWavePlayer { InitException = new COMException("invalid period", unchecked((int)0x88890020)) };
        var p2 = new CapturingWavePlayer { InitException = new COMException("buffer size", unchecked((int)0x88890016)) };
        var p3 = new CapturingWavePlayer();
        var queue = new Queue<CapturingWavePlayer>(new[] { p1, p2, p3 });
        var backend = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = handle,
            DeviceOutputWithStrategyFactory = (_, _, _) => queue.Dequeue(),
        };

        var output = new WasapiAudioOutputFactory(mgr, backend).CreateOutput();
        int stoppedEvents = 0;
        output.PlaybackStopped += (_, _) => stoppedEvents++;

        output.Init(new ConstantFloatWaveProvider(192_000, 2));

        Assert.Equal(
            new[]
            {
                (AudioOutputMode.WasapiExclusive, ExclusiveSyncStrategy.EventPreferred),
                (AudioOutputMode.WasapiExclusive, ExclusiveSyncStrategy.EventDevicePeriod),
                (AudioOutputMode.WasapiExclusive, ExclusiveSyncStrategy.PollingFallback),
            },
            backend.RequestedOutputs);
        Assert.Equal(1, p1.DisposeCount);
        Assert.Equal(1, p2.DisposeCount);
        Assert.Equal(0, p3.DisposeCount);
        Assert.Equal(0, handle.DisposeCount);

        p3.RaiseStopped();
        Assert.Equal(1, stoppedEvents);

        output.Dispose();
        Assert.Equal(1, p3.DisposeCount);
        Assert.Equal(1, handle.DisposeCount);

        // 场景 2：三档全部失败（含 0x88890011）→ 抛 AudioOutputUnavailableException 且全部内层与句柄正确清理
        var handleFail = new DisposableDeviceHandle();
        var f1 = new CapturingWavePlayer { InitException = new COMException("period", unchecked((int)0x88890020)) };
        var f2 = new CapturingWavePlayer { InitException = new COMException("event handle", unchecked((int)0x88890011)) };
        var f3 = new CapturingWavePlayer { InitException = new COMException("buffer error", unchecked((int)0x88890016)) };
        var failQueue = new Queue<CapturingWavePlayer>(new[] { f1, f2, f3 });
        var failBackend = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = handleFail,
            DeviceOutputWithStrategyFactory = (_, _, _) => failQueue.Dequeue(),
        };

        var failingOutput = new WasapiAudioOutputFactory(mgr, failBackend).CreateOutput();
        var ex = Assert.Throws<AudioOutputUnavailableException>(() =>
            failingOutput.Init(new ConstantFloatWaveProvider(192_000, 2)));
        Assert.Contains("USB DAC", ex.Message);
        Assert.Contains("WASAPI 独占模式", ex.Message);
        Assert.Equal(1, f1.DisposeCount);
        Assert.Equal(1, f2.DisposeCount);
        failingOutput.Dispose();
        Assert.Equal(1, f3.DisposeCount);
        Assert.Equal(1, handleFail.DisposeCount);
    }

    [Fact]
    public void ExclusiveMode_InitFailureDiagnostics_MapsOccupiedDisallowedSampleRateMultichannelAndDisconnected()
    {
        AudioOutputUnavailableException RunInitFailure(
            AudioOutputMode mode,
            int sampleRate,
            int channels,
            Exception? initException,
            bool formatSupported = true)
        {
            var mgr = CreateManager("dac-1", "MOONDROP MM3A", mode);
            var inner = new CapturingWavePlayer { InitException = initException };
            var backend = new FakeBackend
            {
                LookupResult = new DeviceLookupResult(true, true, "MOONDROP MM3A"),
                HandleToReturn = new DisposableDeviceHandle(),
                DeviceOutputWithStrategyFactory = (_, _, _) => inner,
                FormatSupportedPredicate = (_, _) => formatSupported,
            };
            using var output = new WasapiAudioOutputFactory(mgr, backend).CreateOutput();
            return Assert.Throws<AudioOutputUnavailableException>(() =>
                output.Init(new ConstantFloatWaveProvider(sampleRate, channels)));
        }

        // 1. 被占用 0x8889000A
        var exOccupied = RunInitFailure(
            AudioOutputMode.WasapiExclusive, 44_100, 2,
            new COMException("in use", unchecked((int)0x8889000A)));
        Assert.Contains("MOONDROP MM3A", exOccupied.Message);
        Assert.Contains("正被其他程序占用", exOccupied.Message);

        // 2. 系统未允许独占 0x8889000E
        var exDisallowed = RunInitFailure(
            AudioOutputMode.WasapiExclusive, 44_100, 2,
            new COMException("not allowed", unchecked((int)0x8889000E)));
        Assert.Contains("MOONDROP MM3A", exDisallowed.Message);
        Assert.Contains("未允许独占控制", exDisallowed.Message);
        Assert.Contains("允许应用程序独占控制该设备", exDisallowed.Message);

        // 3a. 2ch / 192,000 Hz 格式协商失败（NotSupportedException）
        var exRateNegotiate = RunInitFailure(
            AudioOutputMode.WasapiExclusive, 192_000, 2,
            initException: null,
            formatSupported: false);
        Assert.Contains("192,000 Hz", exRateNegotiate.Message);
        Assert.Contains("不支持当前曲目的采样率", exRateNegotiate.Message);

        // 3b. 2ch / 192,000 Hz 底层抛 0x88890008
        var exRateHResult = RunInitFailure(
            AudioOutputMode.WasapiExclusive, 192_000, 2,
            new COMException("unsupported format", unchecked((int)0x88890008)));
        Assert.Contains("192,000 Hz", exRateHResult.Message);
        Assert.Contains("不支持当前曲目的采样率", exRateHResult.Message);

        // 4. 6ch / 48,000 Hz 不支持 → 报采样率 + 声道规格
        var exMultichannel = RunInitFailure(
            AudioOutputMode.WasapiExclusive, 48_000, 6,
            initException: null,
            formatSupported: false);
        Assert.Contains("48,000 Hz / 6 声道", exMultichannel.Message);
        Assert.Contains("不支持当前曲目的音频规格", exMultichannel.Message);

        // 5. 断连 0x88890004
        var exDisconnected = RunInitFailure(
            AudioOutputMode.WasapiExclusive, 44_100, 2,
            new COMException("invalidated", unchecked((int)0x88890004)));
        Assert.Contains("已断开连接或不可用", exDisconnected.Message);

        // 6. 共享模式保持 Phase 31 文案
        var exShared = RunInitFailure(
            AudioOutputMode.WasapiShared, 48_000, 2,
            new COMException("shared failed", unchecked((int)0x88890004)));
        Assert.Contains("无法打开或已断开连接", exShared.Message);
    }

    [Fact]
    public void ExclusiveMode_PlaybackStopped_SuppressesAudclntBufferSizeErrorOnlyAfterEndOfStream()
    {
        var mgr = CreateManager("dac-1", "USB DAC", AudioOutputMode.WasapiExclusive);

        // 子场景 A：独占流自然读到 EOF 后底层抛出 NAudio 3.3.0 的 0x88890016 → 归一化为无异常自然停止
        var innerA = new CapturingWavePlayer();
        var backendA = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = new DisposableDeviceHandle(),
            DeviceOutputWithStrategyFactory = (_, _, _) => innerA,
        };
        using (var outputA = new WasapiAudioOutputFactory(mgr, backendA).CreateOutput())
        {
            int stoppedEvents = 0;
            Exception? receivedError = new InvalidOperationException("sentinel");
            outputA.PlaybackStopped += (_, e) =>
            {
                stoppedEvents++;
                receivedError = e.Exception;
            };

            outputA.Init(new FiniteFloatWaveProvider(48_000, 2, remainingFrames: 2));
            outputA.Play();

            var buf = new byte[innerA.CapturedProvider!.WaveFormat.BlockAlign * 2];
            Assert.Equal(buf.Length, innerA.CapturedProvider.Read(buf)); // 真实样本
            Assert.Contains(buf, b => b != 0);

            Array.Fill(buf, (byte)0xFF);
            Assert.Equal(buf.Length, innerA.CapturedProvider.Read(buf)); // 1 块排空静音
            Assert.All(buf, b => Assert.Equal((byte)0x00, b));

            Assert.Equal(0, innerA.CapturedProvider.Read(buf)); // 正式返回 0 触发 NAudio EOF 路径

            innerA.RaiseStopped(new COMException("A buffer size error occurred.", unchecked((int)0x88890016)));

            Assert.Equal(1, stoppedEvents);
            Assert.Null(receivedError);
        }

        // 子场景 B：曲中（尚未 EOF）抛 0x88890016 → 绝不吞异常，原样透传给上层报错
        var innerB = new CapturingWavePlayer();
        var backendB = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = new DisposableDeviceHandle(),
            DeviceOutputWithStrategyFactory = (_, _, _) => innerB,
        };
        using (var outputB = new WasapiAudioOutputFactory(mgr, backendB).CreateOutput())
        {
            Exception? receivedError = null;
            outputB.PlaybackStopped += (_, e) => receivedError = e.Exception;

            outputB.Init(new ConstantFloatWaveProvider(48_000, 2, 0.5f));
            outputB.Play();
            var buf = new byte[innerB.CapturedProvider!.WaveFormat.BlockAlign * 2];
            Assert.Equal(buf.Length, innerB.CapturedProvider.Read(buf));

            var midStreamEx = new COMException("mid-stream buffer error", unchecked((int)0x88890016));
            innerB.RaiseStopped(midStreamEx);

            Assert.Same(midStreamEx, receivedError);
        }

        // 子场景 C：即使已到达 EOF，若底层抛的是真实设备断连 0x88890004 → 仍原样透传
        var innerC = new CapturingWavePlayer();
        var backendC = new FakeBackend
        {
            LookupResult = new DeviceLookupResult(true, true, "USB DAC"),
            HandleToReturn = new DisposableDeviceHandle(),
            DeviceOutputWithStrategyFactory = (_, _, _) => innerC,
        };
        using (var outputC = new WasapiAudioOutputFactory(mgr, backendC).CreateOutput())
        {
            Exception? receivedError = null;
            outputC.PlaybackStopped += (_, e) => receivedError = e.Exception;

            outputC.Init(new FiniteFloatWaveProvider(48_000, 2, remainingFrames: 2));
            outputC.Play();
            var buf = new byte[innerC.CapturedProvider!.WaveFormat.BlockAlign * 2];
            _ = innerC.CapturedProvider.Read(buf);
            _ = innerC.CapturedProvider.Read(buf);
            _ = innerC.CapturedProvider.Read(buf);

            var unplugEx = new COMException("device invalidated", unchecked((int)0x88890004));
            innerC.RaiseStopped(unplugEx);

            Assert.Same(unplugEx, receivedError);
        }
    }
}
