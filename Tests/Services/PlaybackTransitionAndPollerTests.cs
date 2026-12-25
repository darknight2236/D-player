using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Tests.TestSupport;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class PlaybackTransitionAndPollerTests
{
    private static Track TrackFor(string path, double seconds = 0) =>
        new(path, Path.GetFileName(path), "Artist", "Album", null, null, null, null, TimeSpan.FromSeconds(seconds), null);

    private static PlaybackChain BuildChain(Track track, TimeSpan duration)
    {
        var factory = new PlaybackChainFactory(
            new FakeAudioSourceFactory(_ => new FakeAudioSource(duration)),
            new FakeAudioOutputFactory(() => new FakeWavePlayer()),
            (_, _, _, _) => { },
            (_, _) => { },
            (_, _) => { });
        var config = new ChainBuildConfig(
            0.5f,
            new EqualizerConfig(),
            new SpectrumConfig { Enabled = false },
            new ReplayGainConfigSnapshot(1, ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true)));
        return factory.BuildChain(
            track,
            initialPosition: null,
            attachOutput: false,
            allowHeadlessOnOutputUnavailable: true,
            config,
            out _);
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public List<int> PostedThreadIds { get; } = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            PostedThreadIds.Add(Environment.CurrentManagedThreadId);
            _queue.Enqueue((d, state));
        }

        public override void Send(SendOrPostCallback d, object? state)
            => throw new NotSupportedException("Tests drive posted work explicitly.");

        public void DrainAll()
        {
            while (_queue.Count > 0)
            {
                var (callback, state) = _queue.Dequeue();
                callback(state);
            }
        }
    }

    [Fact]
    public void GaplessTransitionPublisher_DeduplicatesTransitionSeqAcrossHotSwitch_AndPostsPositionOnlyOnResume()
    {
        var trackA = TrackFor(@"C:\music\a.flac", 3);
        var trackB = TrackFor(@"C:\music\b.flac", 5);
        using var chain1 = BuildChain(trackA, TimeSpan.FromSeconds(3));
        using var chain2 = BuildChain(trackB, TimeSpan.FromSeconds(5));
        using var sync = new QueuedSynchronizationContext();

        PlaybackChain? currentChain = chain1;
        var events = new List<string>();
        var publisher = new GaplessTransitionPublisher(
            sync,
            () => Volatile.Read(ref currentChain),
            () => false,
            () => 1,
            c => events.Add(ReferenceEquals(c, chain1) ? "ReportRG:chain1" : "ReportRG:chain2"),
            () => events.Add("ClearRG"),
            pos => events.Add($"Position:{pos.TotalSeconds:0}"),
            dur => events.Add($"Duration:{dur.TotalSeconds:0}"),
            t => events.Add($"Track:{t?.FilePath ?? "null"}"),
            t => events.Add($"Gapless:{t.FilePath}"),
            err => events.Add($"Error:{err}"));

        publisher.PostGaplessTransition(chain1, trackB, transitionSeq: 10);
        while (sync.TryRunNext()) { }
        Assert.Equal(
            [
                "ReportRG:chain1",
                "Position:0",
                "Duration:5",
                $"Track:{trackB.FilePath}",
                $"Gapless:{trackB.FilePath}"
            ],
            events);

        events.Clear();
        Volatile.Write(ref currentChain, chain2);

        // 热切后沿用同一 transitionSeq：仅补发活跃 RG 状态和恢复位置，不重复触发 Track/Duration/Gapless
        publisher.PostChainResumed(chain2, activeTransitionSeq: 10, TimeSpan.FromSeconds(2));
        while (sync.TryRunNext()) { }
        Assert.Equal(["ReportRG:chain2", "Position:2"], events);

        // 同一 transitionSeq 再次以 PostGaplessTransition 到达时完全丢弃
        events.Clear();
        publisher.PostGaplessTransition(chain2, trackB, transitionSeq: 10);
        while (sync.TryRunNext()) { }
        Assert.Empty(events);

        // transitionSeq <= 0 的 PostGaplessTransition 不得发射任何切槽事件
        events.Clear();
        publisher.PostGaplessTransition(chain2, trackB, transitionSeq: 0);
        publisher.PostGaplessTransition(chain2, trackB, transitionSeq: -1);
        while (sync.TryRunNext()) { }
        Assert.Empty(events);

        // 更高 transitionSeq 必须完整发布一次
        publisher.PostChainResumed(chain2, activeTransitionSeq: 11, TimeSpan.FromSeconds(1));
        while (sync.TryRunNext()) { }
        Assert.Equal(
            [
                "ReportRG:chain2",
                "Position:1",
                "Duration:5",
                $"Track:{trackB.FilePath}",
                $"Gapless:{trackB.FilePath}"
            ],
            events);

        // activeTransitionSeq <= 0 仅上报活跃 RG 和位置
        events.Clear();
        publisher.PostChainResumed(chain2, activeTransitionSeq: 0, TimeSpan.FromSeconds(3));
        while (sync.TryRunNext()) { }
        Assert.Equal(["ReportRG:chain2", "Position:3"], events);
    }

    [Fact]
    public void GaplessTransitionPublisher_DropsStaleChainOrDisposedCallbacks_AndPublishesClearedErrorOnlyForMatchingCancelVersion()
    {
        var trackA = TrackFor(@"C:\music\a.flac", 3);
        var trackB = TrackFor(@"C:\music\b.flac", 5);
        using var chain1 = BuildChain(trackA, TimeSpan.FromSeconds(3));
        using var chain2 = BuildChain(trackB, TimeSpan.FromSeconds(5));
        using var sync = new QueuedSynchronizationContext();

        PlaybackChain? currentChain = chain2;
        bool disposed = false;
        long cancelVersion = 3;
        var events = new List<string>();
        var publisher = new GaplessTransitionPublisher(
            sync,
            () => Volatile.Read(ref currentChain),
            () => Volatile.Read(ref disposed),
            () => Volatile.Read(ref cancelVersion),
            c => events.Add(ReferenceEquals(c, chain1) ? "ReportRG:chain1" : "ReportRG:chain2"),
            () => events.Add("ClearRG"),
            pos => events.Add($"Position:{pos.TotalSeconds:0}"),
            dur => events.Add($"Duration:{dur.TotalSeconds:0}"),
            t => events.Add($"Track:{t?.FilePath ?? "null"}"),
            t => events.Add($"Gapless:{t.FilePath}"),
            err => events.Add($"Error:{err}"));

        // 旧链回调全部丢弃，且不推进 _publishedTransitionSeq
        publisher.PostChainLoaded(chain1);
        publisher.PostPositionOnCurrentChain(chain1, TimeSpan.FromSeconds(1));
        publisher.PostGaplessTransition(chain1, trackB, transitionSeq: 5);
        publisher.PostChainResumed(chain1, activeTransitionSeq: 6, TimeSpan.FromSeconds(2));
        while (sync.TryRunNext()) { }
        Assert.Empty(events);

        // 当前链 Load 成功回调顺序完整，且 seq=5 未被旧链吞掉
        publisher.PostChainLoaded(chain2);
        while (sync.TryRunNext()) { }
        Assert.Equal(
            [
                "ReportRG:chain2",
                "Position:0",
                "Duration:5",
                $"Track:{trackB.FilePath}"
            ],
            events);

        events.Clear();
        publisher.PostGaplessTransition(chain2, trackB, transitionSeq: 5);
        while (sync.TryRunNext()) { }
        Assert.Equal(
            [
                "ReportRG:chain2",
                "Position:0",
                "Duration:5",
                $"Track:{trackB.FilePath}",
                $"Gapless:{trackB.FilePath}"
            ],
            events);

        // cancelVersion 不匹配时丢弃清空错误；匹配时按序发布
        events.Clear();
        publisher.PostTrackClearedWithError(cancelVersion: 2, "stale");
        while (sync.TryRunNext()) { }
        Assert.Empty(events);

        publisher.PostTrackClearedWithError(cancelVersion: 3, "boom");
        while (sync.TryRunNext()) { }
        Assert.Equal(
            [
                "ClearRG",
                "Track:null",
                "Duration:0",
                "Position:0",
                "Error:boom"
            ],
            events);

        // disposed=true 时丢弃所有回调（即使链身份与 cancelVersion 均匹配）
        events.Clear();
        Volatile.Write(ref disposed, true);
        publisher.PostChainLoaded(chain2);
        publisher.PostPositionOnCurrentChain(chain2, TimeSpan.FromSeconds(2));
        publisher.PostGaplessTransition(chain2, trackB, transitionSeq: 9);
        publisher.PostChainResumed(chain2, activeTransitionSeq: 10, TimeSpan.FromSeconds(4));
        publisher.PostTrackClearedWithError(cancelVersion: 3, "after-dispose");
        while (sync.TryRunNext()) { }
        Assert.Empty(events);
    }

    [Fact]
    public void GaplessTransitionPublisher_PreservesDirectSyncContextFifoOrderWithoutAsyncHop()
    {
        var trackA = TrackFor(@"C:\music\a.flac", 3);
        var trackB = TrackFor(@"C:\music\b.flac", 5);
        using var chain = BuildChain(trackA, TimeSpan.FromSeconds(3));
        var sync = new RecordingSynchronizationContext();
        var events = new List<string>();

        var publisher = new GaplessTransitionPublisher(
            sync,
            () => chain,
            () => false,
            () => 0,
            _ => events.Add("ReportRG"),
            () => events.Add("ClearRG"),
            pos => events.Add($"Position:{pos.TotalSeconds:0}"),
            dur => events.Add($"Duration:{dur.TotalSeconds:0}"),
            t => events.Add($"Track:{t?.FilePath ?? "null"}"),
            t => events.Add($"Gapless:{t.FilePath}"),
            err => events.Add($"Error:{err}"));

        int callerThreadId = Environment.CurrentManagedThreadId;
        publisher.PostGaplessTransition(chain, trackB, transitionSeq: 7);
        sync.Post(_ => events.Add("After:Stopped"), null);

        Assert.Equal([callerThreadId, callerThreadId], sync.PostedThreadIds);

        sync.DrainAll();
        Assert.Equal(
            [
                "ReportRG",
                "Position:0",
                "Duration:5",
                $"Track:{trackB.FilePath}",
                $"Gapless:{trackB.FilePath}",
                "After:Stopped"
            ],
            events);
    }

    [Fact]
    public async Task PlaybackPositionPoller_SupersedesOldSession_AndStopsWhenNotPlayingOrChainCleared()
    {
        var ct = TestContext.Current.CancellationToken;
        var track = TrackFor(@"C:\music\poll.flac", 10);
        using var chain = BuildChain(track, TimeSpan.FromSeconds(10));

        PlaybackChain? currentChain = chain;
        bool isPlaying = true;
        int activeSessionIndex = 0;
        int[] ticksPerSession = new int[3];
        TaskCompletionSource<TimeSpan>[] sessionTicks =
        [
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously)
        ];

        var poller = new PlaybackPositionPoller(
            () => Volatile.Read(ref currentChain),
            () => Volatile.Read(ref isPlaying),
            pos =>
            {
                var idx = Volatile.Read(ref activeSessionIndex);
                Interlocked.Increment(ref ticksPerSession[idx]);
                sessionTicks[idx].TrySetResult(pos);
            },
            pollInterval: TimeSpan.FromMilliseconds(5));

        var session1 = poller.NextSession();
        var task1 = poller.PollAsync(session1);
        await sessionTicks[0].Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // 新会话接管后，旧轮询必须自行退出
        var session2 = poller.NextSession();
        Assert.True(session2 > session1);
        await task1.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // 停止播放后，当前会话必须自行退出
        Volatile.Write(ref activeSessionIndex, 1);
        var task2 = poller.PollAsync(session2);
        await sessionTicks[1].Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Volatile.Write(ref isPlaying, false);
        await task2.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // 链清空后，新会话也必须自行退出
        Volatile.Write(ref isPlaying, true);
        Volatile.Write(ref activeSessionIndex, 2);
        var session3 = poller.NextSession();
        Assert.True(session3 > session2);
        var task3 = poller.PollAsync(session3);
        await sessionTicks[2].Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Volatile.Write(ref currentChain, null);
        await task3.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.All(ticksPerSession, count => Assert.True(count >= 1));
    }
}
