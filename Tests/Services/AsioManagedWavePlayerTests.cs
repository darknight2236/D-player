using System.Buffers.Binary;
using System.IO;
using DPlayer.Services;
using NAudio.Wave;
using NAudio.Wave.Asio;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class AsioManagedWavePlayerTests
{
    private sealed class FakeAsioBackend : IAsioBackend
    {
        public Func<string, IAsioSession> SessionFactory { get; set; } = name => new FakeAsioSession(name);
        public List<FakeAsioSession> Sessions { get; } = new();

        public IReadOnlyList<string> GetDriverNames() => new[] { "Gustard USB Audio Device" };

        public IAsioSession OpenSession(string driverName)
        {
            var session = SessionFactory(driverName);
            if (session is FakeAsioSession fake)
            {
                fake.OpenThreadId = Environment.CurrentManagedThreadId;
                fake.OpenApartment = Thread.CurrentThread.GetApartmentState();
                Sessions.Add(fake);
            }

            return session;
        }
    }

    private sealed class FakeAsioSession(string driverName) : IAsioSession
    {
        public string DriverName { get; } = driverName;
        public int OutputChannelCount { get; set; } = 2;
        public AsioDeviceState State { get; private set; } = AsioDeviceState.Unconfigured;
        public Func<int, bool> SampleRatePredicate { get; set; } = _ => true;
        public Action<IWaveProvider, int[], bool>? OnInitPlayback { get; set; }
        public Action? OnReinitialize { get; set; }

        public int OpenThreadId { get; set; }
        public ApartmentState OpenApartment { get; set; }
        public int InitThreadId { get; private set; }
        public int StartThreadId { get; private set; }
        public int LastStopThreadId { get; private set; }
        public int ReinitThreadId { get; private set; }
        public int StopCount { get; private set; }
        public int ReinitCount { get; private set; }
        public int StartCount { get; private set; }
        public int DisposeCount { get; private set; }
        public int[]? CapturedOutputChannels { get; private set; }
        public bool? CapturedAutoStop { get; private set; }
        public IWaveProvider? CapturedSource { get; private set; }
        public List<string> CallLog { get; } = new();

        public event EventHandler<StoppedEventArgs>? Stopped;
        public event EventHandler? DriverResetRequest;

        public bool IsSampleRateSupported(int sampleRate) => SampleRatePredicate(sampleRate);
        public void ShowControlPanel() { }

        public void InitPlayback(IWaveProvider source, int[] outputChannels, bool autoStopOnEndOfStream)
        {
            InitThreadId = Environment.CurrentManagedThreadId;
            CapturedSource = source;
            CapturedOutputChannels = outputChannels.ToArray();
            CapturedAutoStop = autoStopOnEndOfStream;
            OnInitPlayback?.Invoke(source, outputChannels, autoStopOnEndOfStream);
            State = AsioDeviceState.Configured;
            CallLog.Add("InitPlayback");
        }

        public void Start()
        {
            StartThreadId = Environment.CurrentManagedThreadId;
            StartCount++;
            State = AsioDeviceState.Running;
            CallLog.Add("Start");
        }

        public void Stop()
        {
            LastStopThreadId = Environment.CurrentManagedThreadId;
            StopCount++;
            State = AsioDeviceState.Stopped;
            CallLog.Add("Stop");
            // 匹配 NAudio.Asio 3.4.0 AsioDevice.RaiseStopped 真实行为：经捕获的 SynchronizationContext.Post 异步派发
            var ctx = SynchronizationContext.Current;
            if (ctx is not null)
                ctx.Post(_ => Stopped?.Invoke(this, new StoppedEventArgs()), null);
            else
                Stopped?.Invoke(this, new StoppedEventArgs());
        }

        public void Reinitialize()
        {
            ReinitThreadId = Environment.CurrentManagedThreadId;
            ReinitCount++;
            CallLog.Add("Reinitialize");
            OnReinitialize?.Invoke();
            State = AsioDeviceState.Configured;
        }

        public void RaiseDriverResetRequest() => DriverResetRequest?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            DisposeCount++;
            State = AsioDeviceState.Disposed;
            CallLog.Add("Dispose");
        }
    }

    private sealed class ScriptedFloatWaveProvider : IWaveProvider
    {
        private readonly float _value;
        private int _blocksRemaining;

        public ScriptedFloatWaveProvider(int sampleRate, int channels, float sampleValue = 0.5f, int blocks = int.MaxValue)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _value = sampleValue;
            _blocksRemaining = blocks;
        }

        public WaveFormat WaveFormat { get; }
        public int ReadCalls { get; private set; }
        public Exception? ThrowOnRead { get; set; }

        public int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<byte> buffer)
        {
            ReadCalls++;
            if (ThrowOnRead is not null)
                throw ThrowOnRead;

            if (_blocksRemaining <= 0)
                return 0;

            if (_blocksRemaining != int.MaxValue)
                _blocksRemaining--;

            int floats = buffer.Length / 4;
            for (int i = 0; i < floats; i++)
                BinaryPrimitives.WriteSingleLittleEndian(buffer.Slice(i * 4, 4), _value);

            return floats * 4;
        }
    }

    private static Exception CreateAsioErrorException(AsioError error, string message)
    {
        var ex = new Exception(message);
        ex.Data["ASIOError"] = error;
        return ex;
    }

    [Fact]
    public void InitAndPlay_StereoSource_RoutesChannelsZeroAndOne_OnStaThread()
    {
        var backend = new FakeAsioBackend();
        using var host = new AsioStaThreadHost(backend);
        using var player = new AsioManagedWavePlayer("Gustard USB Audio Device", host);

        var source = new ScriptedFloatWaveProvider(48000, channels: 2);
        player.Init(source);
        player.Play();

        var session = Assert.Single(backend.Sessions);
        Assert.Equal(ApartmentState.STA, session.OpenApartment);
        Assert.Equal(session.OpenThreadId, session.InitThreadId);
        Assert.Equal(session.OpenThreadId, session.StartThreadId);
        Assert.Equal(new[] { 0, 1 }, session.CapturedOutputChannels);
        Assert.False(session.CapturedAutoStop);
        Assert.Equal(PlaybackState.Playing, player.PlaybackState);
    }

    [Fact]
    public void Init_MonoSourceOnStereoDriver_MirrorsToBothChannels_AndSingleChannelDriverAcceptsMonoRejectsStereo()
    {
        var stereoBackend = new FakeAsioBackend { SessionFactory = name => new FakeAsioSession(name) { OutputChannelCount = 2 } };
        using (var host = new AsioStaThreadHost(stereoBackend))
        using (var player = new AsioManagedWavePlayer("Gustard USB Audio Device", host))
        {
            var monoSource = new ScriptedFloatWaveProvider(44100, channels: 1, sampleValue: 0.25f);
            player.Init(monoSource);
            var session = Assert.Single(stereoBackend.Sessions);
            Assert.Equal(new[] { 0, 1 }, session.CapturedOutputChannels);
            Assert.Equal(2, session.CapturedSource!.WaveFormat.Channels);

            var buf = new byte[32];
            int read = session.CapturedSource.Read(buf.AsSpan());
            Assert.Equal(32, read);
            for (int i = 0; i < 8; i += 2)
            {
                float left = BinaryPrimitives.ReadSingleLittleEndian(buf.AsSpan(i * 4, 4));
                float right = BinaryPrimitives.ReadSingleLittleEndian(buf.AsSpan((i + 1) * 4, 4));
                Assert.Equal(0.25f, left, 4);
                Assert.Equal(0.25f, right, 4);
            }
        }

        var monoDriverBackend = new FakeAsioBackend { SessionFactory = name => new FakeAsioSession(name) { OutputChannelCount = 1 } };
        using (var host = new AsioStaThreadHost(monoDriverBackend))
        {
            using (var monoPlayer = new AsioManagedWavePlayer("Mono DAC", host))
            {
                monoPlayer.Init(new ScriptedFloatWaveProvider(44100, channels: 1));
                Assert.Equal(new[] { 0 }, monoDriverBackend.Sessions[0].CapturedOutputChannels);
            }

            using var stereoPlayer = new AsioManagedWavePlayer("Mono DAC", host);
            var ex = Assert.Throws<AudioOutputUnavailableException>(
                () => stereoPlayer.Init(new ScriptedFloatWaveProvider(44100, channels: 2)));
            Assert.Contains("立体声", ex.Message);
            Assert.Equal(1, monoDriverBackend.Sessions[1].DisposeCount);
        }
    }

    [Fact]
    public void Init_MultiChannelSourceAboveTwoChannels_ThrowsChineseAudioOutputUnavailableExceptionAndDisposesSession()
    {
        var backend = new FakeAsioBackend();
        using var host = new AsioStaThreadHost(backend);
        using var player = new AsioManagedWavePlayer("Gustard USB Audio Device", host);

        var ex = Assert.Throws<AudioOutputUnavailableException>(
            () => player.Init(new ScriptedFloatWaveProvider(48000, channels: 6)));

        Assert.Contains("声道", ex.Message);
        Assert.Contains("立体声", ex.Message);
        var session = Assert.Single(backend.Sessions);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public void Init_WhenOutputChannelCountIsZeroOrDriverNotPresent_ThrowsHardwareDisconnectedExceptionBeforeSampleRateCheck()
    {
        // 子场景 1：OutputChannelCount == 0 且 IsSampleRateSupported 返回 false，仍优先报硬件未连接/未通电
        var zeroChBackend = new FakeAsioBackend
        {
            SessionFactory = name => new FakeAsioSession(name)
            {
                OutputChannelCount = 0,
                SampleRatePredicate = _ => false
            }
        };
        using (var host = new AsioStaThreadHost(zeroChBackend))
        using (var player = new AsioManagedWavePlayer("Topping USB Audio Device", host))
        {
            var ex = Assert.Throws<AudioOutputUnavailableException>(
                () => player.Init(new ScriptedFloatWaveProvider(44100, channels: 2)));
            Assert.Contains("未连接或未开启电源", ex.Message);
            Assert.DoesNotContain("采样率", ex.Message);
            Assert.Equal(1, Assert.Single(zeroChBackend.Sessions).DisposeCount);
        }

        // 子场景 2：OpenSession 抛带 ASE_NotPresent 的异常
        var notPresentBackend = new FakeAsioBackend
        {
            SessionFactory = _ => throw CreateAsioErrorException(AsioError.ASE_NotPresent, "ASE_NotPresent")
        };
        using (var host = new AsioStaThreadHost(notPresentBackend))
        using (var player = new AsioManagedWavePlayer("Topping USB Audio Device", host))
        {
            var ex = Assert.Throws<AudioOutputUnavailableException>(
                () => player.Init(new ScriptedFloatWaveProvider(44100, channels: 2)));
            Assert.Contains("未连接或未开启电源", ex.Message);
            Assert.Empty(notPresentBackend.Sessions);
        }
    }

    [Fact]
    public void Init_UnsupportedSampleRateOrUnsupportedNativeSampleType_TranslatesToDistinctChineseExceptions()
    {
        var rateBackend = new FakeAsioBackend
        {
            SessionFactory = name => new FakeAsioSession(name)
            {
                SampleRatePredicate = sr => sr != 192000
            }
        };
        using (var host = new AsioStaThreadHost(rateBackend))
        using (var player = new AsioManagedWavePlayer("Gustard USB Audio Device", host))
        {
            var ex = Assert.Throws<AudioOutputUnavailableException>(
                () => player.Init(new ScriptedFloatWaveProvider(192000, channels: 2)));
            Assert.Contains("192,000 Hz", ex.Message);
            Assert.Contains("采样率", ex.Message);
            Assert.Equal(1, Assert.Single(rateBackend.Sessions).DisposeCount);
        }

        var fmtBackend = new FakeAsioBackend
        {
            SessionFactory = name => new FakeAsioSession(name)
            {
                OnInitPlayback = (_, _, _) => throw new ArgumentException("ASIO Buffer Type Int32LSB24 is not yet supported.")
            }
        };
        using (var host = new AsioStaThreadHost(fmtBackend))
        using (var player = new AsioManagedWavePlayer("Legacy DAC", host))
        {
            var ex = Assert.Throws<AudioOutputUnavailableException>(
                () => player.Init(new ScriptedFloatWaveProvider(44100, channels: 2)));
            Assert.Contains("原生采样编码格式", ex.Message);
            Assert.Equal(1, Assert.Single(fmtBackend.Sessions).DisposeCount);
        }
    }

    [Fact]
    public void PauseAndResume_UsesSoftwareSilenceGateWithoutStoppingAsioSession()
    {
        var backend = new FakeAsioBackend();
        using var host = new AsioStaThreadHost(backend);
        using var player = new AsioManagedWavePlayer("Gustard USB Audio Device", host);
        var source = new ScriptedFloatWaveProvider(44100, channels: 2, sampleValue: 0.75f);

        player.Init(source);
        player.Play();
        var session = Assert.Single(backend.Sessions);

        player.Pause();
        Assert.Equal(PlaybackState.Paused, player.PlaybackState);
        Assert.Equal(0, session.StopCount);

        var buf = new byte[64];
        Array.Fill(buf, (byte)0xAB);
        int pausedRead = session.CapturedSource!.Read(buf.AsSpan());
        Assert.Equal(64, pausedRead);
        Assert.All(buf, b => Assert.Equal(0, b));
        Assert.Equal(0, source.ReadCalls);

        player.Play();
        Assert.Equal(PlaybackState.Playing, player.PlaybackState);
        int resumedRead = session.CapturedSource.Read(buf.AsSpan());
        Assert.Equal(64, resumedRead);
        Assert.Equal(1, source.ReadCalls);
        Assert.Equal(0.75f, BinaryPrimitives.ReadSingleLittleEndian(buf.AsSpan(0, 4)), 4);
        Assert.Equal(0, session.StopCount);
    }

    [Fact]
    public async Task StreamEofAndReadFault_WithAutoStopDisabled_ZeroFillsCallbackAndStopsStrictlyOnStaThread()
    {
        var ct = TestContext.Current.CancellationToken;

        // 子场景 A：自然 EOF（1 块数据 → 1 块静音排空帧 → 下一块填零返回 count 并在 STA 串行停机）
        var eofBackend = new FakeAsioBackend();
        using (var host = new AsioStaThreadHost(eofBackend))
        using (var player = new AsioManagedWavePlayer("Gustard USB Audio Device", host))
        {
            var stoppedTcs = new TaskCompletionSource<StoppedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackStopped += (_, e) => stoppedTcs.TrySetResult(e);

            player.Init(new ScriptedFloatWaveProvider(44100, channels: 2, sampleValue: 0.4f, blocks: 1));
            player.Play();
            var session = Assert.Single(eofBackend.Sessions);
            Assert.False(session.CapturedAutoStop);

            var buf = new byte[64];
            // 第 1 块真实音频
            Assert.Equal(64, session.CapturedSource!.Read(buf.AsSpan()));
            Assert.Equal(0, session.StopCount);
            // 第 2 块：ExclusiveSilenceGateWaveProvider 输出的 1 块静音排空帧，尚未停机
            Array.Fill(buf, (byte)0xFF);
            Assert.Equal(64, session.CapturedSource.Read(buf.AsSpan()));
            Assert.All(buf, b => Assert.Equal(0, b));
            Assert.Equal(0, session.StopCount);

            // 第 3 块（模拟非 STA 驱动实时音频回调线程）：返回全零满块并投递 STA 停机
            Array.Fill(buf, (byte)0xEE);
            int thirdRead = await Task.Run(() => session.CapturedSource.Read(buf.AsSpan()), ct);
            Assert.Equal(64, thirdRead);
            Assert.All(buf, b => Assert.Equal(0, b));

            var args = await stoppedTcs.Task.WaitAsync(ct);
            Assert.Null(args.Exception);
            Assert.Equal(1, session.StopCount);
            Assert.Equal(session.OpenThreadId, session.LastStopThreadId);
            Assert.Equal(PlaybackState.Stopped, player.PlaybackState);
        }

        // 子场景 B：上游 Read 抛 IOException
        var faultBackend = new FakeAsioBackend();
        using (var host = new AsioStaThreadHost(faultBackend))
        using (var player = new AsioManagedWavePlayer("Gustard USB Audio Device", host))
        {
            var stoppedTcs = new TaskCompletionSource<StoppedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackStopped += (_, e) => stoppedTcs.TrySetResult(e);

            var source = new ScriptedFloatWaveProvider(44100, channels: 2)
            {
                ThrowOnRead = new IOException("Disk read failure")
            };
            player.Init(source);
            player.Play();
            var session = Assert.Single(faultBackend.Sessions);

            var buf = new byte[64];
            Array.Fill(buf, (byte)0xCC);
            int faultRead = await Task.Run(() => session.CapturedSource!.Read(buf.AsSpan()), ct);
            Assert.Equal(64, faultRead);
            Assert.All(buf, b => Assert.Equal(0, b));

            var args = await stoppedTcs.Task.WaitAsync(ct);
            Assert.IsType<AudioOutputUnavailableException>(args.Exception);
            Assert.Equal(1, session.StopCount);
            Assert.Equal(session.OpenThreadId, session.LastStopThreadId);
        }
    }

    [Fact]
    public void DriverResetRequest_PerformsStopReinitializeStartWithoutSpuriousPlaybackStopped_AndSurfacesFaultIfResetFails()
    {
        var backend = new FakeAsioBackend();
        using var host = new AsioStaThreadHost(backend);
        using var player = new AsioManagedWavePlayer("Gustard USB Audio Device", host);

        var stoppedEvents = new List<StoppedEventArgs>();
        player.PlaybackStopped += (_, e) => stoppedEvents.Add(e);

        var source = new ScriptedFloatWaveProvider(48000, channels: 2, sampleValue: 0.6f);
        player.Init(source);
        player.Play();
        player.Pause(); // 在静音门控暂停态触发热重置，恢复后应继续保持静音门控暂停

        var session = Assert.Single(backend.Sessions);
        session.CallLog.Clear();

        host.Invoke(() => session.RaiseDriverResetRequest());

        Assert.Equal(new[] { "Stop", "Reinitialize", "Start" }, session.CallLog);
        Assert.Equal(session.OpenThreadId, session.ReinitThreadId);
        Assert.Empty(stoppedEvents);
        Assert.Equal(PlaybackState.Paused, player.PlaybackState);

        // 确认暂停静音门控依然生效
        var buf = new byte[32];
        Array.Fill(buf, (byte)0x77);
        Assert.Equal(32, session.CapturedSource!.Read(buf.AsSpan()));
        Assert.All(buf, b => Assert.Equal(0, b));

        // 模拟 Reinitialize 失败（如面板打开期间拔掉 USB）→ 向上冒泡翻译后的异常
        session.OnReinitialize = () => throw CreateAsioErrorException(AsioError.ASE_HWMalfunction, "USB unplugged");
        host.Invoke(() => session.RaiseDriverResetRequest());

        var faultEvent = Assert.Single(stoppedEvents);
        Assert.IsType<AudioOutputUnavailableException>(faultEvent.Exception);
        Assert.Equal(PlaybackState.Stopped, player.PlaybackState);
    }

    [Fact]
    public void AsyncPostedStopped_DuringDriverResetAndExplicitStop_DoesNotBreakPausedGateOrEmitDuplicatePlaybackStopped()
    {
        var backend = new FakeAsioBackend();
        using var host = new AsioStaThreadHost(backend);
        using var player = new AsioManagedWavePlayer("Gustard USB Audio Device", host);

        var stoppedEvents = new List<StoppedEventArgs>();
        player.PlaybackStopped += (_, e) => stoppedEvents.Add(e);

        var source = new ScriptedFloatWaveProvider(48000, channels: 2, sampleValue: 0.6f);
        player.Init(source);
        player.Play();
        player.Pause();

        var session = Assert.Single(backend.Sessions);
        host.Invoke(() => session.RaiseDriverResetRequest());
        // 排空 STA 消息泵：模拟 AsioDevice.StopInternal 经 SynchronizationContext.Post 投递的过期 Stopped 到达
        host.Invoke(() => { });

        Assert.Empty(stoppedEvents);
        Assert.Equal(PlaybackState.Paused, player.PlaybackState);
        var buf = new byte[32];
        Array.Fill(buf, (byte)0x55);
        Assert.Equal(32, session.CapturedSource!.Read(buf.AsSpan()));
        Assert.All(buf, b => Assert.Equal(0, b));

        // 显式 Stop 后再排空 STA 消息泵：PlaybackStopped 只应触发 1 次（绝不双发）
        player.Stop();
        host.Invoke(() => { });
        Assert.Single(stoppedEvents);
    }

    [Fact]
    public void Init_WhenDriverThrowsNoDeviceConnectedMessageWithoutAsioErrorData_TranslatesToHardwareDisconnectedMessage()
    {
        var backend = new FakeAsioBackend
        {
            SessionFactory = _ => throw new InvalidOperationException("No device is connected to the PC.")
        };
        using var host = new AsioStaThreadHost(backend);
        using var player = new AsioManagedWavePlayer("Topping USB Audio Device", host);

        var ex = Assert.Throws<AudioOutputUnavailableException>(
            () => player.Init(new ScriptedFloatWaveProvider(48000, channels: 2)));

        Assert.Contains("Topping USB Audio Device", ex.Message);
        Assert.Contains("未连接或未开启电源", ex.Message);
        Assert.DoesNotContain("No device is connected", ex.Message);
    }
}
