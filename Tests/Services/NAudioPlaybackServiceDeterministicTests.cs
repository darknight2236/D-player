using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Tests.TestSupport;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class NAudioPlaybackServiceDeterministicTests
{
    private static Track TrackFor(string path) =>
        new(path, Path.GetFileName(path), null, null, null, null, null, null, TimeSpan.Zero, null);

    private static void DrainQueued(QueuedSynchronizationContext sync)
    {
        while (sync.TryRunNext()) { }
    }

    private static async Task DrainUntilAsync(
        QueuedSynchronizationContext sync, Task target, CancellationToken ct)
    {
        while (!target.IsCompleted)
        {
            if (!sync.TryRunNext())
                await sync.WaitForPendingAsync(1, ct);
        }
    }

    [Fact]
    public async Task LoadAsync_WithFakes_PublishesTrackAndDuration()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new FakeAudioSource(TimeSpan.FromSeconds(3));
        var output = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);

        Track? published = null;
        service.TrackChanged += track => published = track;

        await service.LoadAsync(TrackFor("fake.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        while (sync.TryRunNext()) { }

        Assert.NotNull(published);
        Assert.Equal(TimeSpan.FromSeconds(3), service.Duration);
        Assert.Contains("Init", output.Log);
    }

    [Fact]
    public async Task TwoOverlappingLoads_Serialized_LastChainWins()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var firstSource = new FakeAudioSource(TimeSpan.FromSeconds(1));
        var secondSource = new FakeAudioSource(TimeSpan.FromSeconds(2));
        int created = 0;
        var outputs = new Queue<FakeWavePlayer>(new[]
        {
            new FakeWavePlayer(release, entered),
            new FakeWavePlayer()
        });
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => Interlocked.Increment(ref created) == 1 ? firstSource : secondSource),
            new FakeAudioOutputFactory(() => outputs.Dequeue()),
            sync);

        var load1 = service.LoadAsync(TrackFor("one.wav"));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2), ct.Token));
        var load2 = service.LoadAsync(TrackFor("two.wav"));
        Assert.False(load2.IsCompleted);

        release.Set();
        await load1.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        await load2.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);

        Assert.Equal(2, service.Duration.TotalSeconds, 3);
        Assert.Equal(1, firstSource.DisposeCount);
        Assert.Equal(0, secondSource.DisposeCount);
    }

    [Fact]
    public async Task Stop_RaisesPlaybackStoppedSynchronously_DoesNotDeadlock()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new FakeAudioSource(TimeSpan.FromSeconds(2));
        var output = new FakeWavePlayer { RaiseStoppedSynchronouslyOnStop = true };
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);
        int ended = 0;
        service.TrackEnded += () => Interlocked.Increment(ref ended);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();

        await Task.Run(() => service.Stop(), ct.Token).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Equal(0, ended);
    }

    [Fact]
    public async Task Stop_WhenPlayheadAtEnd_DoesNotRaiseTrackEnded()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new FakeAudioSource(TimeSpan.FromSeconds(1)) { CurrentTime = TimeSpan.FromMilliseconds(950) };
        var output = new FakeWavePlayer { RaiseStoppedSynchronouslyOnStop = true };
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);
        int ended = 0;
        service.TrackEnded += () => Interlocked.Increment(ref ended);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();
        service.Stop();
        DrainQueued(sync);

        Assert.Equal(0, ended);
    }

    [Fact]
    public async Task NaturalEnd_RaisesTrackEndedOnce()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new FakeAudioSource(TimeSpan.FromSeconds(1));
        var output = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);
        int ended = 0;
        service.TrackEnded += () => Interlocked.Increment(ref ended);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();
        source.CurrentTime = source.TotalTime;
        output.RaiseStopped();
        DrainQueued(sync);

        Assert.Equal(1, ended);
    }

    [Fact]
    public async Task ReplacedChain_LatePlaybackStopped_IsIgnored()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sources = new Queue<FakeAudioSource>(new[]
        {
            new FakeAudioSource(TimeSpan.FromSeconds(1)),
            new FakeAudioSource(TimeSpan.FromSeconds(2))
        });
        var outputs = new Queue<FakeWavePlayer>(new[] { new FakeWavePlayer(), new FakeWavePlayer() });
        var firstOutput = outputs.Peek();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() => outputs.Dequeue()),
            sync);
        int ended = 0;
        var errors = new List<string>();
        service.TrackEnded += () => Interlocked.Increment(ref ended);
        service.PlaybackError += message => errors.Add(message);

        await service.LoadAsync(TrackFor("one.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();
        await service.LoadAsync(TrackFor("two.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);

        // 旧输出在切链时已被解订阅；RaiseStopped() 走的是当前订阅表，等于什么都没发生。
        // 真实 WASAPI 下播放线程上可能仍有一次在途回调，故向"最后已知 handler"投递异常，
        // 只有当前链身份判定能挡住它（去掉判定即会多报一条 PlaybackError）。
        firstOutput.RaiseStoppedToLastKnownHandler(new InvalidOperationException("stale chain"));
        DrainQueued(sync);

        Assert.Empty(errors);
        Assert.Equal(0, ended);
        Assert.Equal(2, service.Duration.TotalSeconds, 3);
    }

    [Fact]
    public async Task ChainDispose_UnsubscribesBeforeStop()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new FakeAudioSource(TimeSpan.FromSeconds(1));
        var output = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Unload();

        int unsubscribe = output.Log.IndexOf("Unsubscribe");
        int stop = output.Log.IndexOf("Stop");
        Assert.True(unsubscribe >= 0 && stop >= 0 && unsubscribe < stop);
    }

    [Fact]
    public async Task Events_ArePostedToCapturedSynchronizationContext()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new FakeAudioSource(TimeSpan.FromSeconds(2));
        var output = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);
        Track? published = null;
        service.TrackChanged += track => published = track;

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        Assert.Null(published);

        DrainQueued(sync);
        Assert.NotNull(published);
    }

    [Fact]
    public async Task Unload_DuringLoad_NewChainNotInstalled()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var source = new FakeAudioSource(TimeSpan.FromSeconds(2));
        var output = new FakeWavePlayer(release, entered);
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);

        var load = service.LoadAsync(TrackFor("a.wav"));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2), ct.Token));
        var unload = Task.Run(() => service.Unload(), ct.Token);
        release.Set();
        await load.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        await unload.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);

        Assert.Null(service.CurrentTrack);
        Assert.Equal(1, source.DisposeCount);
    }

    [Fact]
    public async Task Dispose_DuringLoad_DisposesNewChain()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var source = new FakeAudioSource(TimeSpan.FromSeconds(2));
        var output = new FakeWavePlayer(release, entered);
        using var sync = new QueuedSynchronizationContext();
        var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);

        var load = service.LoadAsync(TrackFor("a.wav"));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2), ct.Token));
        var dispose = Task.Run(() => service.Dispose(), ct.Token);
        release.Set();
        await load.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        await dispose.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);

        Assert.Equal(1, source.DisposeCount);
        Assert.Contains("Dispose", output.Log);
    }

    [Fact]
    public async Task Load_DuringLoad_PlayIsNoOp()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var source = new FakeAudioSource(TimeSpan.FromSeconds(2));
        var output = new FakeWavePlayer(release, entered);
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);

        var load = service.LoadAsync(TrackFor("a.wav"));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2), ct.Token));

        // 断言 Play 在装载阻塞于 Init 时仍即时返回：超时即视为失败
        // （Task.WaitAsync 取代 Task.Wait 以通过 xUnit1031 分析器；语义等价）。
        var play = Task.Run(() => service.Play(), ct.Token);
        await play.WaitAsync(TimeSpan.FromMilliseconds(200), ct.Token);
        Assert.Equal(PlayState.Stopped, service.State);

        release.Set();
        await load.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        Assert.Equal(PlayState.Stopped, service.State);
    }

    [Fact]
    public async Task Load_BlocksInInit_UnloadCancelsInstall()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var source = new FakeAudioSource(TimeSpan.FromSeconds(2));
        var output = new FakeWavePlayer(release, entered);
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);

        var load = service.LoadAsync(TrackFor("a.wav"));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2), ct.Token));

        // Unload 在装载阻塞于 Init 时也必须即时返回（超时即失败）。
        var unload = Task.Run(() => service.Unload(), ct.Token);
        await unload.WaitAsync(TimeSpan.FromMilliseconds(200), ct.Token);

        release.Set();
        await load.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        Assert.Null(service.CurrentTrack);
        Assert.Equal(1, source.DisposeCount);
    }

    [Fact]
    public async Task Load_WhileOldChainPlaying_OldIsDetachedBeforeBuild()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sources = new Queue<FakeAudioSource>(new[]
        {
            new FakeAudioSource(TimeSpan.FromSeconds(1)),
            new FakeAudioSource(TimeSpan.FromSeconds(2))
        });
        var firstOutput = new FakeWavePlayer();
        var secondOutput = new FakeWavePlayer();
        var outputs = new Queue<FakeWavePlayer>(new[] { firstOutput, secondOutput });
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() => outputs.Dequeue()),
            sync);

        await service.LoadAsync(TrackFor("one.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();
        await service.LoadAsync(TrackFor("two.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);

        Assert.Contains("Stop", firstOutput.Log);
        Assert.Contains("Dispose", firstOutput.Log);
        Assert.Contains("Init", secondOutput.Log);
        Assert.Equal(2, service.Duration.TotalSeconds, 3);
    }

    /// <summary>
    /// 轮询 smoke（行为钉，不是竞态证据）：以装载事件结算后的位置计数为基线，
    /// Play 后必须出现新的位置事件（证明确实启动了轮询），Pause 后必须停止增长。
    /// 固定等待 100–150 ms 只是给轮询循环 3–4 个 33 ms tick 的观察窗口，允许 ±1 tick 调度抖动。
    /// </summary>
    [Fact]
    public async Task Play_PostsPositions_AndPauseStopsPolling()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new FakeAudioSource(TimeSpan.FromSeconds(10)) { CurrentTime = TimeSpan.FromSeconds(1) };
        var output = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => output),
            sync);
        int positions = 0;
        service.PositionChanged += _ => Interlocked.Increment(ref positions);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);

        // 装载自己会 Post 一次 PositionChanged(Zero)：先把已排队事件结算成基线，
        // 否则"Play 之前就有 1 次位置事件"会让下面的断言恒真（轮询没启动也能过）。
        DrainQueued(sync);
        int baseline = Volatile.Read(ref positions);

        service.Play();
        await Task.Delay(150, ct.Token);
        DrainQueued(sync);
        Assert.True(Volatile.Read(ref positions) > baseline);

        service.Pause();
        await Task.Delay(100, ct.Token);
        DrainQueued(sync);
        int afterPause = Volatile.Read(ref positions);
        await Task.Delay(150, ct.Token);
        DrainQueued(sync);
        Assert.Equal(afterPause, Volatile.Read(ref positions));
    }

    [Fact]
    public async Task LoadAsync_WhenOutputUnavailable_InstallsHeadlessChainAndAllowsSeek()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new FakeAudioSource(TimeSpan.FromSeconds(10));
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => throw new AudioOutputUnavailableException("dev-1", "输出设备「USB DAC」当前未连接或未开启电源。")),
            sync);

        var deviceErrors = new List<string>();
        var playbackErrors = new List<string>();
        service.OutputDeviceError += message => deviceErrors.Add(message);
        service.PlaybackError += message => playbackErrors.Add(message);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Empty(deviceErrors);
        Assert.Empty(playbackErrors);
        Assert.Equal(TimeSpan.FromSeconds(10), service.Duration);
        Assert.True(service.IsOutputUnavailable);

        service.Seek(TimeSpan.FromSeconds(4));
        DrainQueued(sync);
        Assert.Equal(TimeSpan.FromSeconds(4), service.Position);
    }

    [Fact]
    public async Task LoadAsync_WhenSourceCreationThrows_PropagatesAndRaisesPlaybackError()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => throw new FileNotFoundException("missing.wav")),
            new FakeAudioOutputFactory(() => new FakeWavePlayer()),
            sync);

        var deviceErrors = new List<string>();
        var playbackErrors = new List<string>();
        service.OutputDeviceError += message => deviceErrors.Add(message);
        service.PlaybackError += message => playbackErrors.Add(message);

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => service.LoadAsync(TrackFor("missing.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token));
        DrainQueued(sync);

        Assert.Single(playbackErrors);
        Assert.Empty(deviceErrors);
    }

    [Fact]
    public async Task Play_WhenHeadlessAndDeviceRecovers_AttachesOutputAndResumesFromPosition()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sources = new Queue<FakeAudioSource>(new[]
        {
            new FakeAudioSource(TimeSpan.FromSeconds(10)),
            new FakeAudioSource(TimeSpan.FromSeconds(10))
        });
        var secondSource = sources.ToArray()[1];
        var recoveredOutput = new FakeWavePlayer();
        bool deviceOnline = false;
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() => deviceOnline
                ? recoveredOutput
                : throw new AudioOutputUnavailableException("dev-1", "输出设备「USB DAC」当前未连接或未开启电源。")),
            sync);

        int trackChangedCount = 0;
        service.TrackChanged += _ => Interlocked.Increment(ref trackChangedCount);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        service.Seek(TimeSpan.FromSeconds(4));
        DrainQueued(sync);

        deviceOnline = true;
        service.Play();
        await service.PendingAttachTask.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Equal(TimeSpan.FromSeconds(4), secondSource.CurrentTime);
        Assert.Contains("Init", recoveredOutput.Log);
        Assert.Contains("Play", recoveredOutput.Log);
        Assert.Equal(PlayState.Playing, service.State);
        Assert.False(service.IsOutputUnavailable);
        Assert.Equal(1, Volatile.Read(ref trackChangedCount));
    }

    [Fact]
    public async Task Play_WhenHeadlessAndDeviceStillOffline_RaisesOutputDeviceErrorAndKeepsPosition()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new FakeAudioSource(TimeSpan.FromSeconds(10));
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => source),
            new FakeAudioOutputFactory(() => throw new AudioOutputUnavailableException("dev-1", "输出设备「USB DAC」当前未连接或未开启电源。")),
            sync);

        var deviceErrors = new List<string>();
        int ended = 0;
        service.OutputDeviceError += message => deviceErrors.Add(message);
        service.TrackEnded += () => Interlocked.Increment(ref ended);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        service.Seek(TimeSpan.FromSeconds(4));
        DrainQueued(sync);

        service.Play();
        await service.PendingAttachTask.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.NotEqual(PlayState.Playing, service.State);
        Assert.Equal(TimeSpan.FromSeconds(4), service.Position);
        Assert.True(service.IsOutputUnavailable);
        Assert.Single(deviceErrors);
        Assert.Equal(0, ended);
    }

    [Fact]
    public async Task Play_HeadlessAttachInFlight_PauseCancelsAutoPlay()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var initEntered = new ManualResetEventSlim();
        using var initGate = new ManualResetEventSlim();
        var sources = new Queue<FakeAudioSource>(new[]
        {
            new FakeAudioSource(TimeSpan.FromSeconds(10)),
            new FakeAudioSource(TimeSpan.FromSeconds(10))
        });
        var recoveredOutput = new FakeWavePlayer(initGate, initEntered);
        bool deviceOnline = false;
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() => deviceOnline
                ? recoveredOutput
                : throw new AudioOutputUnavailableException("dev-1", "输出设备「USB DAC」当前未连接或未开启电源。")),
            sync);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        service.Seek(TimeSpan.FromSeconds(4));
        DrainQueued(sync);

        deviceOnline = true;
        service.Play();
        Assert.True(initEntered.Wait(TimeSpan.FromSeconds(2), ct.Token));

        try
        {
            service.Pause();
        }
        finally
        {
            initGate.Set();
        }

        await service.PendingAttachTask.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Contains("Dispose", recoveredOutput.Log);
        Assert.DoesNotContain("Play", recoveredOutput.Log);
        Assert.Equal(PlayState.Paused, service.State);
    }

    [Fact]
    public async Task SwitchOutputAsync_WhilePlaying_DisposesOldAndPlaysNewFromSamePosition()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var firstSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var secondSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var sources = new Queue<FakeAudioSource>(new[] { firstSource, secondSource });
        var oldOutput = new FakeWavePlayer();
        var newOutput = new FakeWavePlayer();
        var outputs = new Queue<FakeWavePlayer>(new[] { oldOutput, newOutput });
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() => outputs.Dequeue()),
            sync);

        int ended = 0;
        int trackChangedCount = 0;
        service.TrackEnded += () => Interlocked.Increment(ref ended);
        service.TrackChanged += _ => Interlocked.Increment(ref trackChangedCount);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);
        service.Play();
        firstSource.CurrentTime = TimeSpan.FromSeconds(5);

        await service.SwitchOutputAsync().WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Contains("Stop", oldOutput.Log);
        Assert.Contains("Dispose", oldOutput.Log);
        Assert.Equal(0, ended);
        Assert.Equal(TimeSpan.FromSeconds(5), secondSource.CurrentTime);
        Assert.Contains("Play", newOutput.Log);
        Assert.Equal(PlayState.Playing, service.State);
        Assert.Equal(1, Volatile.Read(ref trackChangedCount));
    }

    [Fact]
    public async Task SwitchOutputAsync_WhilePaused_KeepsPausedAtSamePosition()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var firstSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var secondSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var sources = new Queue<FakeAudioSource>(new[] { firstSource, secondSource });
        var oldOutput = new FakeWavePlayer();
        var newOutput = new FakeWavePlayer();
        var outputs = new Queue<FakeWavePlayer>(new[] { oldOutput, newOutput });
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() => outputs.Dequeue()),
            sync);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();
        firstSource.CurrentTime = TimeSpan.FromSeconds(6);
        service.Pause();

        await service.SwitchOutputAsync().WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Contains("Init", newOutput.Log);
        Assert.DoesNotContain("Play", newOutput.Log);
        Assert.Equal(TimeSpan.FromSeconds(6), secondSource.CurrentTime);
        Assert.Equal(PlayState.Paused, service.State);
    }

    [Fact]
    public async Task SwitchOutputAsync_WhenNewDeviceUnavailable_InstallsHeadlessPausedAndRaisesError()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var firstSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var secondSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var sources = new Queue<FakeAudioSource>(new[] { firstSource, secondSource });
        var oldOutput = new FakeWavePlayer();
        bool nextOffline = false;
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() => nextOffline
                ? throw new AudioOutputUnavailableException("dev-2", "输出设备「HDMI」当前未连接或未开启电源。")
                : oldOutput),
            sync);

        var deviceErrors = new List<string>();
        int ended = 0;
        service.OutputDeviceError += message => deviceErrors.Add(message);
        service.TrackEnded += () => Interlocked.Increment(ref ended);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();
        firstSource.CurrentTime = TimeSpan.FromSeconds(5);
        nextOffline = true;

        await service.SwitchOutputAsync().WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Equal(PlayState.Paused, service.State);
        Assert.Equal(TimeSpan.FromSeconds(5), service.Position);
        Assert.True(service.IsOutputUnavailable);
        Assert.Single(deviceErrors);
        Assert.Equal(0, ended);
        Assert.Contains("Dispose", oldOutput.Log);
    }

    [Fact]
    public async Task SwitchOutputAsync_WithAttachOutputFalse_DetachesActiveOutputWithoutError_AndDefersPromptUntilPlay()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var startupSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var activeSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var detachedSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var sources = new Queue<FakeAudioSource>(new[] { startupSource, activeSource, detachedSource });
        var oldOutput = new FakeWavePlayer();
        int outputCreateCalls = 0;
        bool rejectUnselectedAsio = true;
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() =>
            {
                Interlocked.Increment(ref outputCreateCalls);
                if (rejectUnselectedAsio)
                {
                    throw new AudioOutputUnavailableException(
                        null,
                        "尚未选择 ASIO 输出驱动，请在底部输出菜单或设置中选择要使用的 ASIO 驱动。");
                }

                return oldOutput;
            }),
            sync);

        var deviceErrors = new List<string>();
        service.OutputDeviceError += message => deviceErrors.Add(message);

        // 1) 启动无输出待命态下调用 SwitchOutputAsync(attachOutput: false) → 原地保持，不触碰工厂也不弹错
        await service.LoadAsync(TrackFor("a.wav"), attachOutput: false).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Seek(TimeSpan.FromSeconds(2));
        DrainQueued(sync);

        await service.SwitchOutputAsync(attachOutput: false).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Equal(0, Volatile.Read(ref outputCreateCalls));
        Assert.Equal(PlayState.Stopped, service.State);
        Assert.Equal(TimeSpan.FromSeconds(2), service.Position);
        Assert.True(service.IsOutputUnavailable);
        Assert.Empty(deviceErrors);

        // 2) 活动播放中调用 SwitchOutputAsync(attachOutput: false) → 释放旧输出并退回无输出暂停态，不弹错
        rejectUnselectedAsio = false;
        await service.LoadAsync(TrackFor("b.wav"), attachOutput: true).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();
        activeSource.CurrentTime = TimeSpan.FromSeconds(5);
        DrainQueued(sync);
        Assert.Equal(1, Volatile.Read(ref outputCreateCalls));

        rejectUnselectedAsio = true;
        await service.SwitchOutputAsync(attachOutput: false).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Contains("Stop", oldOutput.Log);
        Assert.Contains("Dispose", oldOutput.Log);
        Assert.Equal(1, Volatile.Read(ref outputCreateCalls));
        Assert.Equal(PlayState.Paused, service.State);
        Assert.Equal(TimeSpan.FromSeconds(5), service.Position);
        Assert.True(service.IsOutputUnavailable);
        Assert.Empty(deviceErrors);

        // 3) 若用户仍未选定驱动就直接按 Play → 延迟到此时才触发“尚未选择 ASIO 输出驱动”提示
        service.Play();
        await service.PendingAttachTask.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Equal(2, Volatile.Read(ref outputCreateCalls));
        var error = Assert.Single(deviceErrors);
        Assert.Contains("尚未选择 ASIO 输出驱动", error);
        Assert.Equal(PlayState.Paused, service.State);
    }

    [Fact]
    public async Task SwitchOutputAsync_WhenPlayheadNearTrackEnd_DoesNotRaiseTrackEnded()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var firstSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var secondSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var sources = new Queue<FakeAudioSource>(new[] { firstSource, secondSource });
        var oldOutput = new FakeWavePlayer { RaiseStoppedSynchronouslyOnStop = true };
        var newOutput = new FakeWavePlayer();
        var outputs = new Queue<FakeWavePlayer>(new[] { oldOutput, newOutput });
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() => outputs.Dequeue()),
            sync);

        int ended = 0;
        service.TrackEnded += () => Interlocked.Increment(ref ended);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();
        firstSource.CurrentTime = firstSource.TotalTime - TimeSpan.FromMilliseconds(50);

        await service.SwitchOutputAsync().WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Equal(0, ended);
    }

    [Fact]
    public async Task PlaybackStoppedWithException_MidPlayback_PausesAtCurrentPositionAndCanResume()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var firstSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var secondSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var sources = new Queue<FakeAudioSource>(new[] { firstSource, secondSource });
        var firstOutput = new FakeWavePlayer();
        var secondOutput = new FakeWavePlayer();
        var outputs = new Queue<FakeWavePlayer>(new[] { firstOutput, secondOutput });
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() => outputs.Dequeue()),
            sync);

        var deviceErrors = new List<string>();
        var playbackErrors = new List<string>();
        service.OutputDeviceError += message => deviceErrors.Add(message);
        service.PlaybackError += message => playbackErrors.Add(message);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        service.Play();
        firstSource.CurrentTime = TimeSpan.FromSeconds(7);

        firstOutput.RaiseStopped(new COMException("device unplugged"));
        DrainQueued(sync);

        Assert.Equal(PlayState.Paused, service.State);
        Assert.Equal(TimeSpan.FromSeconds(7), service.Position);
        Assert.True(service.IsOutputUnavailable);
        Assert.Single(deviceErrors);
        Assert.Contains("断开", deviceErrors[0]);
        Assert.DoesNotContain("device unplugged", deviceErrors[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0x", deviceErrors[0], StringComparison.OrdinalIgnoreCase);
        Assert.Empty(playbackErrors);

        service.Play();
        await service.PendingAttachTask.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Equal(TimeSpan.FromSeconds(7), secondSource.CurrentTime);
        Assert.Contains("Play", secondOutput.Log);
        Assert.Equal(PlayState.Playing, service.State);
        Assert.False(service.IsOutputUnavailable);
    }

    [Fact]
    public async Task LoadAsync_WithAttachOutputFalse_StagesHeadlessWithoutTouchingOutputFactory_AndAttachesOnPlay()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var firstSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var secondSource = new FakeAudioSource(TimeSpan.FromSeconds(10));
        var sources = new Queue<FakeAudioSource>(new[] { firstSource, secondSource });
        int factoryCreateCalls = 0;
        var attachedOutput = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => sources.Dequeue()),
            new FakeAudioOutputFactory(() =>
            {
                Interlocked.Increment(ref factoryCreateCalls);
                return attachedOutput;
            }),
            sync);

        await service.LoadAsync(TrackFor("a.wav"), attachOutput: false).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Equal(0, Volatile.Read(ref factoryCreateCalls));
        Assert.True(service.IsOutputUnavailable);
        Assert.Equal(firstSource.TotalTime, service.Duration);

        service.Seek(TimeSpan.FromSeconds(1.5));
        DrainQueued(sync);
        Assert.Equal(TimeSpan.FromSeconds(1.5), service.Position);

        service.Play();
        await service.PendingAttachTask.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Equal(1, Volatile.Read(ref factoryCreateCalls));
        Assert.Contains("Play", attachedOutput.Log);
        Assert.Equal(TimeSpan.FromSeconds(1.5), secondSource.CurrentTime);
        Assert.Equal(PlayState.Playing, service.State);
        Assert.False(service.IsOutputUnavailable);
    }

    [Fact]
    public async Task Pause_ThenPlay_ReusesExistingOutputWithoutDisposing()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int factoryCreateCalls = 0;
        var output = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => new FakeAudioSource(TimeSpan.FromSeconds(10))),
            new FakeAudioOutputFactory(() =>
            {
                Interlocked.Increment(ref factoryCreateCalls);
                return output;
            }),
            sync);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        service.Play();
        service.Pause();
        Assert.Equal(PlayState.Paused, service.State);
        Assert.DoesNotContain("Dispose", output.Log);

        service.Play();
        Assert.Equal(PlayState.Playing, service.State);
        Assert.Equal(1, Volatile.Read(ref factoryCreateCalls));
        Assert.DoesNotContain("Dispose", output.Log);
        Assert.Equal(2, output.Log.Count(entry => entry == "Play"));
    }

    [Fact]
    public async Task LoadAsync_NextTrack_DisposesOldOutputBeforeCreatingNewOutput()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var timeline = new List<string>();
        int createIndex = 0;
        var firstOutput = new FakeWavePlayer { OnDispose = () => timeline.Add("OldOutput.Dispose") };
        var secondOutput = new FakeWavePlayer();
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => new FakeAudioSource(TimeSpan.FromSeconds(10))),
            new FakeAudioOutputFactory(() =>
            {
                int n = Interlocked.Increment(ref createIndex);
                timeline.Add($"Factory.CreateOutput#{n}");
                return n == 1 ? firstOutput : secondOutput;
            }),
            sync);

        await service.LoadAsync(TrackFor("a.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        await service.LoadAsync(TrackFor("b.wav")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        int disposeIdx = timeline.IndexOf("OldOutput.Dispose");
        int create2Idx = timeline.IndexOf("Factory.CreateOutput#2");
        Assert.True(disposeIdx >= 0, "Expected old output to be disposed.");
        Assert.True(create2Idx >= 0, "Expected second output to be created.");
        Assert.True(disposeIdx < create2Idx, $"Expected OldOutput.Dispose before Factory.CreateOutput#2, got [{string.Join(", ", timeline)}].");
    }

    [Fact]
    public async Task LoadAsync_AndPlay_WhenOutputInitThrowsNotSupportedException_StagesHeadlessAndRaisesOutputDeviceError()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(_ => new FakeAudioSource(TimeSpan.FromSeconds(10))),
            new FakeAudioOutputFactory(() => new FakeWavePlayer
            {
                InitException = new NotSupportedException("rate unsupported"),
            }),
            sync);

        var playbackErrors = new List<string>();
        var deviceErrors = new List<string>();
        service.PlaybackError += message => playbackErrors.Add(message);
        service.OutputDeviceError += message => deviceErrors.Add(message);

        await service.LoadAsync(TrackFor("hi-res.flac")).WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.Empty(playbackErrors);
        Assert.True(service.IsOutputUnavailable);

        service.Play();
        await service.PendingAttachTask.WaitAsync(TimeSpan.FromSeconds(2), ct.Token);
        DrainQueued(sync);

        Assert.NotEqual(PlayState.Playing, service.State);
        Assert.Single(deviceErrors);
        Assert.Empty(playbackErrors);
    }
}
