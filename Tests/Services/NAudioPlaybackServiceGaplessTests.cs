using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Tests.TestSupport;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class NAudioPlaybackServiceGaplessTests
{
    private static Track TrackFor(string path) =>
        new(path, Path.GetFileName(path), "Artist", "Album", null, null, null, null, TimeSpan.Zero, null);

    private static void DrainQueued(QueuedSynchronizationContext sync)
    {
        while (sync.TryRunNext()) { }
    }

    private static int PullFloats(FakeWavePlayer player, int floatCount)
    {
        Assert.NotNull(player.WaveProvider);
        var bytes = new byte[floatCount * sizeof(float)];
        return player.WaveProvider!.Read(bytes) / sizeof(float);
    }

    [Fact]
    public async Task GaplessTransition_CompatibleNextTrack_StreamsWithoutStoppingOutputOrTrackEnded_AndFiresOrderedEvents()
    {
        var trackA = TrackFor(@"C:\music\a.flac");
        var trackB = TrackFor(@"C:\music\b.flac");
        var sourceA = new FakeAudioSource(TimeSpan.FromSeconds(3), [1f, 2f, 3f, 4f, 5f, 6f]);
        var sourceB = new FakeAudioSource(TimeSpan.FromSeconds(5), [10f, 20f, 30f, 40f, 50f, 60f]);
        var output = new FakeWavePlayer();

        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(path => path == trackA.FilePath ? sourceA : sourceB),
            new FakeAudioOutputFactory(() => output),
            sync);

        await service.LoadAsync(trackA);
        DrainQueued(sync);

        var events = new List<string>();
        int trackEndedCount = 0;
        service.PositionChanged += pos => events.Add($"Position:{pos.TotalSeconds:0}");
        service.DurationChanged += dur => events.Add($"Duration:{dur.TotalSeconds:0}");
        service.TrackChanged += t => events.Add($"Track:{t?.FilePath}");
        service.GaplessTransitioned += t => events.Add($"Gapless:{t.FilePath}");
        service.TrackEnded += () => trackEndedCount++;

        service.Play();
        await service.SetNextTrackAsync(trackB);
        DrainQueued(sync);
        events.Clear();

        int pulled = PullFloats(output, 8);
        Assert.Equal(8, pulled);

        DrainQueued(sync);

        Assert.Equal(1, output.Log.Count(e => e == "Init"));
        Assert.Equal(1, output.Log.Count(e => e == "Play"));
        Assert.DoesNotContain("Stop", output.Log);
        Assert.Equal(0, trackEndedCount);
        Assert.Equal(
            [
                "Position:0",
                "Duration:5",
                $"Track:{trackB.FilePath}",
                $"Gapless:{trackB.FilePath}"
            ],
            events);
        Assert.Equal(trackB.FilePath, service.CurrentTrack?.FilePath);
        Assert.Equal(TimeSpan.FromSeconds(5), service.Duration);
        Assert.True(sourceA.DisposedSignal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(1, sourceA.DisposeCount);
        Assert.Equal(0, sourceB.DisposeCount);
    }

    [Fact]
    public async Task SetNextTrackAsync_FormatMismatchOrCorruptNextFile_DisarmsQuietlyAndFallsBackToTrackEnded()
    {
        var trackA = TrackFor(@"C:\music\48k.flac");
        var track96k = TrackFor(@"C:\music\96k.flac");
        var trackCorrupt = TrackFor(@"C:\music\corrupt.flac");

        // 子用例 1：异规格（96 kHz）静默放弃，不触发 PlaybackError，EOF 后回退 TrackEnded
        {
            var sourceA = new FakeAudioSource(TimeSpan.FromSeconds(2), [1f, 2f, 3f, 4f], sampleRate: 48000, channels: 2);
            var source96k = new FakeAudioSource(TimeSpan.FromSeconds(2), [9f, 9f], sampleRate: 96000, channels: 2);
            var output = new FakeWavePlayer();

            using var sync = new QueuedSynchronizationContext();
            using var service = new NAudioPlaybackService(
                new FakeAudioSourceFactory(path => path == trackA.FilePath ? sourceA : source96k),
                new FakeAudioOutputFactory(() => output),
                sync);

            int playbackErrors = 0;
            int trackEndedCount = 0;
            service.PlaybackError += _ => playbackErrors++;
            service.TrackEnded += () => trackEndedCount++;

            await service.LoadAsync(trackA);
            service.Play();
            await service.SetNextTrackAsync(track96k);
            DrainQueued(sync);

            Assert.Equal(0, playbackErrors);
            Assert.Equal(1, source96k.DisposeCount);

            Assert.Equal(4, PullFloats(output, 8));
            Assert.Equal(0, PullFloats(output, 4));
            output.RaiseStopped();
            DrainQueued(sync);

            Assert.Equal(1, trackEndedCount);
            Assert.Equal(0, playbackErrors);
        }

        // 子用例 2：下一曲打开抛异常（损坏文件）静默放弃，不触发 PlaybackError，EOF 后回退 TrackEnded
        {
            var sourceA = new FakeAudioSource(TimeSpan.FromSeconds(2), [1f, 2f, 3f, 4f], sampleRate: 48000, channels: 2);
            var output = new FakeWavePlayer();

            using var sync = new QueuedSynchronizationContext();
            using var service = new NAudioPlaybackService(
                new FakeAudioSourceFactory(path =>
                    path == trackA.FilePath
                        ? sourceA
                        : throw new InvalidDataException("corrupt header")),
                new FakeAudioOutputFactory(() => output),
                sync);

            int playbackErrors = 0;
            int trackEndedCount = 0;
            service.PlaybackError += _ => playbackErrors++;
            service.TrackEnded += () => trackEndedCount++;

            await service.LoadAsync(trackA);
            service.Play();

            var ex = await Record.ExceptionAsync(() => service.SetNextTrackAsync(trackCorrupt));
            DrainQueued(sync);

            Assert.Null(ex);
            Assert.Equal(0, playbackErrors);

            Assert.Equal(4, PullFloats(output, 8));
            Assert.Equal(0, PullFloats(output, 4));
            output.RaiseStopped();
            DrainQueued(sync);

            Assert.Equal(1, trackEndedCount);
            Assert.Equal(0, playbackErrors);
        }
    }

    [Fact]
    public async Task SwitchOutputAsync_AndHeadlessPlayAttach_ReArmDesiredNextTrackAndTransitionGaplessly()
    {
        var trackA = TrackFor(@"C:\music\a.flac");
        var trackB = TrackFor(@"C:\music\b.flac");

        // 场景 1：无输出待命 LoadAsync(A, attachOutput: false) → SetNextTrackAsync(B) → Play() 补挂后自动重装 B
        {
            var output = new FakeWavePlayer();
            using var sync = new QueuedSynchronizationContext();
            using var service = new NAudioPlaybackService(
                new FakeAudioSourceFactory(path =>
                    path == trackA.FilePath
                        ? new FakeAudioSource(TimeSpan.FromSeconds(2), [1f, 2f, 3f, 4f])
                        : new FakeAudioSource(TimeSpan.FromSeconds(3), [10f, 20f, 30f, 40f])),
                new FakeAudioOutputFactory(() => output),
                sync);

            Track? transitioned = null;
            int trackEndedCount = 0;
            service.GaplessTransitioned += t => transitioned = t;
            service.TrackEnded += () => trackEndedCount++;

            await service.LoadAsync(trackA, attachOutput: false);
            await service.SetNextTrackAsync(trackB);

            service.Play();
            await service.PendingAttachTask;
            await service.PendingNextTrackTask;
            DrainQueued(sync);

            Assert.Equal(6, PullFloats(output, 6));
            DrainQueued(sync);

            Assert.NotNull(transitioned);
            Assert.Equal(trackB.FilePath, transitioned!.FilePath);
            Assert.Equal(0, trackEndedCount);
        }

        // 场景 2：播放 A 且已预装 B 后热切输出 SwitchOutputAsync() → 新链自动重装 B 并无缝切入
        {
            var outputs = new Queue<FakeWavePlayer>([new FakeWavePlayer(), new FakeWavePlayer()]);
            FakeWavePlayer? currentOutput = null;
            using var sync = new QueuedSynchronizationContext();
            using var service = new NAudioPlaybackService(
                new FakeAudioSourceFactory(path =>
                    path == trackA.FilePath
                        ? new FakeAudioSource(TimeSpan.FromSeconds(4), [1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f])
                        : new FakeAudioSource(TimeSpan.FromSeconds(3), [10f, 20f, 30f, 40f])),
                new FakeAudioOutputFactory(() => currentOutput = outputs.Dequeue()),
                sync);

            Track? transitioned = null;
            int trackEndedCount = 0;
            service.GaplessTransitioned += t => transitioned = t;
            service.TrackEnded += () => trackEndedCount++;

            await service.LoadAsync(trackA);
            var output1 = currentOutput!;
            service.Play();
            await service.SetNextTrackAsync(trackB);
            DrainQueued(sync);

            // 在 A 播放到一半时热切输出设备
            Assert.Equal(4, PullFloats(output1, 4));
            Assert.Null(transitioned);

            await service.SwitchOutputAsync();
            var output2 = currentOutput!;
            Assert.NotSame(output1, output2);
            await service.PendingNextTrackTask;
            DrainQueued(sync);

            // 从新输出链继续拉取剩余 A + B 开头样本
            Assert.Equal(6, PullFloats(output2, 6));
            DrainQueued(sync);

            Assert.NotNull(transitioned);
            Assert.Equal(trackB.FilePath, transitioned!.FilePath);
            Assert.Equal(0, trackEndedCount);
        }
    }

    [Fact]
    public async Task Stop_AfterAudioThreadSlotHandoffBeforeUiDrain_StillPublishesTransitionedTrackAtZeroPosition()
    {
        var trackA = TrackFor(@"C:\music\a.flac");
        var trackB = TrackFor(@"C:\music\b.flac");
        var sourceA = new FakeAudioSource(TimeSpan.FromSeconds(2), [1f, 2f, 3f, 4f]);
        var sourceB = new FakeAudioSource(TimeSpan.FromSeconds(4), [10f, 20f, 30f, 40f]);
        var output = new FakeWavePlayer();

        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(path => path == trackA.FilePath ? sourceA : sourceB),
            new FakeAudioOutputFactory(() => output),
            sync);

        await service.LoadAsync(trackA);
        service.Play();
        await service.SetNextTrackAsync(trackB);
        DrainQueued(sync);

        Track? lastTrackChanged = null;
        Track? lastGapless = null;
        service.TrackChanged += t => lastTrackChanged = t;
        service.GaplessTransitioned += t => lastGapless = t;

        // 音频线程完成 A → B 切槽，但刻意尚未排空 UI 同步上下文
        Assert.Equal(6, PullFloats(output, 6));

        // UI 尚未消费切槽回调前用户调用 Stop()
        service.Stop();
        DrainQueued(sync);

        Assert.Equal(trackB.FilePath, lastTrackChanged?.FilePath);
        Assert.Equal(trackB.FilePath, lastGapless?.FilePath);
        Assert.Equal(trackB.FilePath, service.CurrentTrack?.FilePath);
        Assert.Equal(TimeSpan.Zero, service.Position);
        Assert.Equal(PlayState.Stopped, service.State);
    }

    [Fact]
    public async Task RapidSetNextTrackAndLoadAsync_CancelsAndDisposesSupersededPreloadsWithoutLeak()
    {
        var trackA = TrackFor(@"C:\music\a.flac");
        var trackB1 = TrackFor(@"C:\music\b1.flac");
        var trackB2 = TrackFor(@"C:\music\b2.flac");
        var trackC = TrackFor(@"C:\music\c.flac");

        var sourceA = new FakeAudioSource(TimeSpan.FromSeconds(2), [1f, 2f, 3f, 4f]);
        var sourceB1 = new FakeAudioSource(TimeSpan.FromSeconds(2), [10f, 20f, 30f, 40f]);
        var sourceB2 = new FakeAudioSource(TimeSpan.FromSeconds(2), [100f, 200f, 300f, 400f]);
        var sourceC = new FakeAudioSource(TimeSpan.FromSeconds(3), [5f, 6f, 7f, 8f]);

        using var b1Entered = new ManualResetEventSlim(false);
        using var b1Release = new ManualResetEventSlim(false);
        using var b2Entered = new ManualResetEventSlim(false);
        using var b2Release = new ManualResetEventSlim(false);

        var outputs = new Queue<FakeWavePlayer>([new FakeWavePlayer(), new FakeWavePlayer()]);
        FakeWavePlayer? lastOutput = null;

        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(path =>
            {
                if (path == trackA.FilePath) return sourceA;
                if (path == trackB1.FilePath)
                {
                    b1Entered.Set();
                    b1Release.Wait(TimeSpan.FromSeconds(5));
                    return sourceB1;
                }
                if (path == trackB2.FilePath)
                {
                    b2Entered.Set();
                    b2Release.Wait(TimeSpan.FromSeconds(5));
                    return sourceB2;
                }
                return sourceC;
            }),
            new FakeAudioOutputFactory(() => lastOutput = outputs.Dequeue()),
            sync);

        await service.LoadAsync(trackA);
        var output1 = lastOutput!;
        service.Play();

        // 1) B1 卡在打开中，立即被 B2 顶替
        var armB1 = service.SetNextTrackAsync(trackB1);
        Assert.True(b1Entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        var armB2 = service.SetNextTrackAsync(trackB2);
        Assert.True(b2Entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        b1Release.Set();
        await armB1;
        Assert.Equal(1, sourceB1.DisposeCount);

        // 2) B2 仍在途时用户调用 LoadAsync(C)，随后放行 B2，B2 不得污染新链 C 且精确释放 1 次
        var loadC = service.LoadAsync(trackC);
        await loadC;
        b2Release.Set();
        await armB2;
        DrainQueued(sync);

        Assert.Equal(1, sourceB2.DisposeCount);
        Assert.Equal(trackC.FilePath, service.CurrentTrack?.FilePath);
        Assert.Equal(4, PullFloats(lastOutput!, 8));
        Assert.Equal(0, PullFloats(lastOutput!, 4));
        Assert.Equal(trackC.FilePath, service.CurrentTrack?.FilePath);
        Assert.NotSame(output1, lastOutput);
    }

    [Fact]
    public async Task SwitchOutputAsync_AfterAudioThreadSlotHandoffBeforeUiDrain_StillPublishesTransitionedTrackOnce()
    {
        var trackA = TrackFor(@"C:\music\a.flac");
        var trackB = TrackFor(@"C:\music\b.flac");
        var outputs = new Queue<FakeWavePlayer>([new FakeWavePlayer(), new FakeWavePlayer()]);
        FakeWavePlayer? currentOutput = null;

        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(path =>
                path == trackA.FilePath
                    ? new FakeAudioSource(TimeSpan.FromSeconds(2), [1f, 2f, 3f, 4f])
                    : new FakeAudioSource(TimeSpan.FromSeconds(5), [10f, 20f, 30f, 40f, 50f, 60f, 70f, 80f])),
            new FakeAudioOutputFactory(() => currentOutput = outputs.Dequeue()),
            sync);

        await service.LoadAsync(trackA);
        var output1 = currentOutput!;
        service.Play();
        await service.SetNextTrackAsync(trackB);
        DrainQueued(sync);

        var trackEvents = new List<Track?>();
        var gaplessEvents = new List<Track>();
        var durationEvents = new List<TimeSpan>();
        service.TrackChanged += t => trackEvents.Add(t);
        service.GaplessTransitioned += t => gaplessEvents.Add(t);
        service.DurationChanged += d => durationEvents.Add(d);

        // 音频线程在 output1 上完成 A → B 切槽，刻意尚未排空 UI 同步上下文
        Assert.Equal(6, PullFloats(output1, 6));

        // 切槽后、UI 排空前立刻热切输出设备
        await service.SwitchOutputAsync();
        var output2 = currentOutput!;
        Assert.NotSame(output1, output2);
        await service.PendingNextTrackTask;
        DrainQueued(sync);

        // B 的切槽通知必须精确发布 1 次（不能因换链被静默丢弃），且 B 不能把自己重装成下一曲
        var publishedGapless = Assert.Single(gaplessEvents);
        Assert.Equal(trackB.FilePath, publishedGapless.FilePath);
        Assert.Contains(trackEvents, t => t?.FilePath == trackB.FilePath);
        Assert.Contains(TimeSpan.FromSeconds(5), durationEvents);
        Assert.Equal(trackB.FilePath, service.CurrentTrack?.FilePath);

        // 将新链上的 B 播到 EOF，应正常结束（不循环重播 B）
        while (PullFloats(output2, 8) > 0) { }
        DrainQueued(sync);
        Assert.Single(gaplessEvents);
    }

    [Fact]
    public async Task Play_AfterStopAndQueuedSetNextTrack_ReArmsDesiredNextTrackAndTransitionsGaplessly()
    {
        var trackA = TrackFor(@"C:\music\a.flac");
        var trackB = TrackFor(@"C:\music\b.flac");
        var sourceA = new FakeAudioSource(TimeSpan.FromSeconds(2), [1f, 2f, 3f, 4f]);
        var sourceB = new FakeAudioSource(TimeSpan.FromSeconds(3), [10f, 20f, 30f, 40f]);
        var output = new FakeWavePlayer();

        using var sync = new QueuedSynchronizationContext();
        using var service = new NAudioPlaybackService(
            new FakeAudioSourceFactory(path => path == trackA.FilePath ? sourceA : sourceB),
            new FakeAudioOutputFactory(() => output),
            sync);

        await service.LoadAsync(trackA);
        service.Play();
        service.Stop();
        DrainQueued(sync);

        // 停机态下调用 SetNextTrackAsync(B)，随后再次直接 Play()（复用已有输出）
        await service.SetNextTrackAsync(trackB);

        Track? transitioned = null;
        int trackEndedCount = 0;
        service.GaplessTransitioned += t => transitioned = t;
        service.TrackEnded += () => trackEndedCount++;

        service.Play();
        await service.PendingNextTrackTask;
        DrainQueued(sync);

        Assert.Equal(6, PullFloats(output, 6));
        DrainQueued(sync);

        Assert.NotNull(transitioned);
        Assert.Equal(trackB.FilePath, transitioned!.FilePath);
        Assert.Equal(0, trackEndedCount);
    }
}
