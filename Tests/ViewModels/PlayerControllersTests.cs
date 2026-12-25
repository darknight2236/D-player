using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Tests.TestSupport;
using DPlayer.ViewModels;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlayerControllersTests
{
    private static Track MakeTrack(string path, string artist = "Artist", int sampleRate = 48000)
        => new(path, "Title", artist, "Album", null, 2024, sampleRate, null, TimeSpan.FromMinutes(3), 1);

    private static LyricsDocument MakeSyncedLyrics(params (double Seconds, string Text)[] lines)
    {
        var items = new LyricLine[lines.Length];
        for (int i = 0; i < lines.Length; i++)
            items[i] = new LyricLine(TimeSpan.FromSeconds(lines[i].Seconds), lines[i].Text);
        return new LyricsDocument(LyricsKind.Synced, LyricsSource.SidecarLrc, items);
    }

    private static ReplayGainResolution MakeResolution(
        bool isEnabled = true,
        ReplayGainMode effectiveMode = ReplayGainMode.Album,
        bool usedFallback = false,
        bool hasGainData = true,
        ReplayGainDataSource source = ReplayGainDataSource.FileTag,
        double? rawGainDb = -6.2,
        double? peak = 0.85,
        double preampDb = 0.0,
        double appliedGainDb = -6.2,
        bool clippingPrevented = false)
        => new(
            IsEnabled: isEnabled,
            RequestedMode: usedFallback ? ReplayGainMode.Album : effectiveMode,
            EffectiveMode: effectiveMode,
            UsedAlbumFallbackToTrack: usedFallback,
            HasGainData: hasGainData,
            ActiveDataSource: source,
            RawGainDb: rawGainDb,
            Peak: peak,
            PreampDb: preampDb,
            AppliedGainDb: appliedGainDb,
            LinearGain: 1.0f,
            WasClippingPrevented: clippingPrevented);

    [Fact]
    public void SpectrumSmoother_AppliesSensitivityAndEmaSmoothing_AndResetsCleanly()
    {
        var smoother = new SpectrumSmoother();
        var raw = new float[32];
        Array.Fill(raw, 0.5f);

        // 首帧：sensitivity=2.0 -> scaled=1.0；smoothing=0.5 -> 0*0.5 + 1.0*0.5 = 0.5
        var first = smoother.Smooth(raw, sensitivity: 2.0, smoothing: 0.5);
        Assert.Equal(32, first.Length);
        Assert.All(first, v => Assert.Equal(0.5f, v, precision: 5));
        // 不原地篡改调用方输入缓冲
        Assert.All(raw, v => Assert.Equal(0.5f, v, precision: 5));

        // 超界灵敏度/平滑系数会被钳制至 [0.5, 2.0] 和 [0, 0.95]
        var second = smoother.Smooth(raw, sensitivity: 5.0, smoothing: 0.5);
        Assert.All(second, v => Assert.Equal(0.75f, v, precision: 5));

        // 长度不匹配返回空数组且不破坏既有状态
        Assert.Empty(smoother.Smooth(new float[16], 1.0, 0.5));

        // Reset 后状态清零
        smoother.Reset();
        var afterReset = smoother.Smooth(raw, sensitivity: 1.0, smoothing: 0.5);
        Assert.All(afterReset, v => Assert.Equal(0.25f, v, precision: 5));
    }

    [Fact]
    public void ReplayGainStatusFormatter_FormatsSignedDb_Status_CollapsedTag_AndBanner()
    {
        Assert.Equal("+2.5 dB", ReplayGainStatusFormatter.FormatSignedDb(2.5));
        Assert.Equal("-6.2 dB", ReplayGainStatusFormatter.FormatSignedDb(-6.24));
        Assert.Equal("0.0 dB", ReplayGainStatusFormatter.FormatSignedDb(-0.04));
        Assert.Equal("0.0 dB", ReplayGainStatusFormatter.FormatSignedDb(double.NaN));
        Assert.Equal("0.0 dB", ReplayGainStatusFormatter.FormatSignedDb(double.PositiveInfinity));

        var disabled = ReplayGainResolution.Disabled;
        Assert.Equal(string.Empty, ReplayGainStatusFormatter.FormatStatusText(disabled));
        Assert.Equal(string.Empty, ReplayGainStatusFormatter.FormatCollapsedTag(disabled));
        Assert.Null(ReplayGainStatusFormatter.FormatDetailToolTip(disabled));

        var album = MakeResolution(
            effectiveMode: ReplayGainMode.Album,
            source: ReplayGainDataSource.FileTag,
            rawGainDb: -6.2,
            peak: 0.85,
            preampDb: 0.0,
            appliedGainDb: -6.2,
            clippingPrevented: false);
        Assert.Equal("响度均衡 · 专辑 -6.2 dB", ReplayGainStatusFormatter.FormatStatusText(album));
        Assert.Equal("响度 -6.2 dB", ReplayGainStatusFormatter.FormatCollapsedTag(album));
        Assert.Equal(
            "响度均衡：专辑模式（生效 -6.2 dB）\n数据来源：音频文件标签\n原始增益：-6.2 dB · 真峰值：0.850（未触发防削波）",
            ReplayGainStatusFormatter.FormatDetailToolTip(album));

        var fallback = MakeResolution(
            effectiveMode: ReplayGainMode.Track,
            usedFallback: true,
            source: ReplayGainDataSource.LocalCache,
            rawGainDb: -1.5,
            peak: 0.992,
            preampDb: 2.0,
            appliedGainDb: 0.1,
            clippingPrevented: true);
        Assert.Equal("响度均衡 · 单曲 +0.1 dB", ReplayGainStatusFormatter.FormatStatusText(fallback));
        Assert.Equal(
            "响度均衡：单曲模式（缺专辑增益已回退，生效 +0.1 dB）\n数据来源：本地扫描缓存\n前置增益：+2.0 dB\n原始增益：-1.5 dB · 真峰值：0.992（已限幅防削波）",
            ReplayGainStatusFormatter.FormatDetailToolTip(fallback));

        var running = new ReplayGainScanSnapshot(ReplayGainScanPhase.Running, 3, 10, 2, 1, 0, "03.flac", 2);
        Assert.Equal("正在扫描响度 3 / 10 · 03.flac", ReplayGainStatusFormatter.FormatScanBanner(running));

        var completed = new ReplayGainScanSnapshot(ReplayGainScanPhase.Completed, 10, 10, 7, 2, 1, null, 7);
        Assert.Equal("响度扫描完成：新增 7 首，跳过 2 首，失败 1 首", ReplayGainStatusFormatter.FormatScanBanner(completed));
        Assert.Equal(string.Empty, ReplayGainStatusFormatter.FormatScanBanner(completed, showCompletedSummary: false));

        var canceled = new ReplayGainScanSnapshot(ReplayGainScanPhase.Canceled, 4, 10, 3, 0, 1, null, 3);
        Assert.Equal("已取消响度扫描（已保存 3 首，失败 1 首）", ReplayGainStatusFormatter.FormatScanBanner(canceled));
        Assert.Equal(string.Empty, ReplayGainStatusFormatter.FormatScanBanner(ReplayGainScanSnapshot.Idle()));
    }

    [Fact]
    public async Task PlayerOutputController_ConcurrentSelect_LastVersionWins_AndNotifiesCascade()
    {
        var ct = TestContext.Current.CancellationToken;
        var player = Substitute.For<IPlaybackService>();
        var persistence = Substitute.For<ISettingsPersistence>();
        var deviceManager = Substitute.For<IAudioDeviceManager>();

        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        persistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(_ => firstGate.Task, _ => secondGate.Task);

        var notified = new List<string>();
        int cascadeCount = 0;

        using var controller = new PlayerOutputController(
            player,
            persistence,
            deviceManager,
            syncContext: null,
            notifyPropertyChanged: notified.Add,
            onDisplayCascadeChanged: () => cascadeCount++);

        controller.Initialize(new AppSettings());
        notified.Clear();
        cascadeCount = 0;

        var modeTask = controller.SelectOutputModeAsync(AudioOutputMode.WasapiExclusive);
        var deviceTask = controller.SelectOutputDeviceAsync("dac-1", "USB DAC");

        Assert.Equal(AudioOutputMode.WasapiExclusive, controller.OutputMode);
        Assert.Equal("dac-1", controller.SelectedDeviceId);
        Assert.Equal("USB DAC", controller.SelectedDeviceName);
        Assert.True(cascadeCount >= 1);
        Assert.Contains(nameof(PlayerOutputController.OutputDeviceToolTip), notified);

        // 过期代际先完成时不得切流
        firstGate.SetResult();
        await modeTask.WaitAsync(ct);
        await player.DidNotReceiveWithAnyArgs().SwitchOutputAsync(default);

        // 最新代际完成时仅触发 1 次切流
        secondGate.SetResult();
        await deviceTask.WaitAsync(ct);
        await player.Received(1).SwitchOutputAsync(attachOutput: true);
    }

    [Fact]
    public async Task PlayerLyricsController_RapidTrackChange_CancelsStaleLoad_AndUpdatesActiveLine()
    {
        var ct = TestContext.Current.CancellationToken;
        var lyricsService = Substitute.For<ILyricsService>();
        var persistence = Substitute.For<ISettingsPersistence>();

        var trackA = MakeTrack(@"C:\Music\a.flac");
        var trackB = MakeTrack(@"C:\Music\b.flac");
        Track? currentTrack = null;
        TimeSpan position = TimeSpan.FromSeconds(12);

        var tcsA = new TaskCompletionSource<LyricsDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcsB = new TaskCompletionSource<LyricsDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken tokenA = default;

        lyricsService.LoadAsync(trackA.FilePath, Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                tokenA = ci.ArgAt<CancellationToken>(1);
                return tcsA.Task;
            });
        lyricsService.LoadAsync(trackB.FilePath, Arg.Any<CancellationToken>())
            .Returns(tcsB.Task);

        int activeIndexWhenHasLyricsPublished = int.MinValue;
        bool activeLineFlagWhenHasLyricsPublished = false;
        PlayerLyricsController? controller = null;
        controller = new PlayerLyricsController(
            lyricsService,
            persistence,
            getCurrentTrack: () => currentTrack,
            getPosition: () => position,
            isPersistenceSuppressed: () => false,
            syncContext: null,
            notifyPropertyChanged: prop =>
            {
                if (prop == nameof(PlayerLyricsController.HasLyrics) && controller!.HasLyrics)
                {
                    activeIndexWhenHasLyricsPublished = controller.ActiveLyricIndex;
                    activeLineFlagWhenHasLyricsPublished = controller.ActiveLyricIndex >= 0
                        && controller.ActiveLyricIndex < controller.LyricItems.Count
                        && controller.LyricItems[controller.ActiveLyricIndex].IsActive;
                }
            });
        using var controllerDisposable = controller;

        currentTrack = trackA;
        controller.OnTrackChanged(trackA);

        currentTrack = trackB;
        controller.OnTrackChanged(trackB);

        Assert.True(tokenA.IsCancellationRequested);

        tcsB.SetResult(MakeSyncedLyrics((0, "B0"), (10, "B1"), (20, "B2")));
        await WaitUntilAsync(() => controller.HasLyrics, ct);

        Assert.Equal(1, activeIndexWhenHasLyricsPublished);
        Assert.True(activeLineFlagWhenHasLyricsPublished);
        Assert.Equal("B0", controller.LyricItems[0].PrimaryText);
        Assert.Equal(1, controller.ActiveLyricIndex);
        Assert.True(controller.LyricItems[1].IsActive);

        // 过期结果返回不得覆盖 trackB
        tcsA.SetResult(MakeSyncedLyrics((0, "Stale A")));
        await Task.Delay(30, ct);
        Assert.Equal("B0", controller.LyricItems[0].PrimaryText);

        // 时间推进翻转旧行与新行
        position = TimeSpan.FromSeconds(25);
        controller.UpdateActiveLine(position);
        Assert.Equal(2, controller.ActiveLyricIndex);
        Assert.False(controller.LyricItems[1].IsActive);
        Assert.True(controller.LyricItems[2].IsActive);
    }

    [Fact]
    public async Task PlayerReplayGainController_ActiveStateChange_NotifiesHost_AndAutoHidesCompletedBanner()
    {
        var ct = TestContext.Current.CancellationToken;
        var replayGain = Substitute.For<IReplayGainService>();
        var track = MakeTrack(@"C:\Music\rg.flac");
        var enabledConfig = ReplayGainConfig.Create(ReplayGainMode.Auto, 0.0, 0.0, true);

        replayGain.Config.Returns(enabledConfig);
        replayGain.CurrentPlaybackState.Returns(ReplayGainPlaybackSnapshot.Empty);
        replayGain.ScanSnapshot.Returns(ReplayGainScanSnapshot.Idle());
        replayGain.EnsureCacheLoadedAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

        int subtitleCascadeCount = 0;
        var notified = new List<string>();

        using var controller = new PlayerReplayGainController(
            replayGain,
            getCurrentTrack: () => track,
            syncContext: null,
            notifyPropertyChanged: notified.Add,
            onCollapsedSubtitleChanged: () => subtitleCascadeCount++,
            bannerHideDelay: TimeSpan.FromMilliseconds(40));

        controller.Initialize(new AppSettings { ReplayGainMode = "Auto" });
        subtitleCascadeCount = 0;
        notified.Clear();

        var snapshot = new ReplayGainPlaybackSnapshot(
            track.FilePath,
            new ReplayGainTrackData(-4.0, 0.9, -4.0, 0.9, ReplayGainDataSource.FileTag, ReplayGainDataSource.FileTag),
            PreferAlbumGain: true,
            MakeResolution(appliedGainDb: -4.0, rawGainDb: -4.0));
        replayGain.CurrentPlaybackState.Returns(snapshot);
        replayGain.ActivePlaybackStateChanged += Raise.Event<Action<ReplayGainPlaybackSnapshot>>(ReplayGainPlaybackSnapshot.Empty);

        Assert.True(controller.ShowReplayGainStatus);
        Assert.Equal("响度 -4.0 dB", controller.CollapsedTag);
        Assert.True(subtitleCascadeCount >= 1);

        var completed = new ReplayGainScanSnapshot(ReplayGainScanPhase.Completed, 5, 5, 4, 1, 0, null, 4);
        replayGain.ScanSnapshot.Returns(completed);
        replayGain.ScanStateChanged += Raise.Event<Action<ReplayGainScanSnapshot>>(ReplayGainScanSnapshot.Idle());

        Assert.True(controller.HasReplayGainScanBanner);
        Assert.Equal("响度扫描完成：新增 4 首，跳过 1 首", controller.ReplayGainScanBannerText);

        await WaitUntilAsync(() => !controller.HasReplayGainScanBanner, ct);
        Assert.Equal(string.Empty, controller.ReplayGainScanBannerText);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Timed out waiting for controller condition.");
            await Task.Delay(10, ct);
        }
    }
}
