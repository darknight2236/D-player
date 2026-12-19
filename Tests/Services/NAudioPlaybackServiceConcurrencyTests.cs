using System;
using System.IO;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using Xunit;

namespace DPlayer.Tests.Services;

/// <summary>
/// 播放链生命周期的并发回归测试。
///
/// 背景：<see cref="NAudioPlaybackService.LoadAsync"/> 在线程池上重建整条播放链，
/// 而 Unload/Dispose/传输命令可能来自 UI 线程。两者没有串行化时，后一次重建的
/// DisposePlayback 会拆掉前一次"正在构建或正在使用"的链 —— reader / provider /
/// wavePlayer 三个共享链字段被交错读写，异常从链内部抛出并一路冒到 async void 事件处理器，
/// 表现为"播完一首歌后进程崩溃"。
///
/// 归因落在我们自己的共享字段上，与输出类内部是否防护无关：服务里的 `_chainGate`
/// 串行化的正是我们的链生命周期（重建/拆除/传输命令），它管不到也无需管输出类自己的对象。
///
/// 这些用例需要真实音频设备（WASAPI）与 naudio 解码链，属集成级测试；
/// 修复（链生命周期闸门）之后它们必须稳定通过。
/// </summary>
[Trait("Category", "AudioDevice")]
[Collection("AudioDevice")]
public sealed class NAudioPlaybackServiceConcurrencyTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _wav;

    public NAudioPlaybackServiceConcurrencyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"DPlayerAudioRace_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _wav = Path.Combine(_tempDir, "tone.wav");
        TestAudio.WriteWav(_wav, seconds: 1);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    private Track TrackFor(string path) =>
        new(path, Path.GetFileName(path), null, null, null, null, null, null, TimeSpan.Zero, null);

    [Fact]
    public async Task LoadAsync_TwoOverlappingCalls_DoNotThrow()
    {
        foreach (var staggerMs in new[] { 1, 2, 3, 5 })
        {
            var service = new NAudioPlaybackService();

            var ex = await Record.ExceptionAsync(async () =>
            {
                var first = service.LoadAsync(TrackFor(_wav));
                await Task.Delay(staggerMs, TestContext.Current.CancellationToken);   // 让第二次的 DisposePlayback 落进第一次的 Init 窗口
                var second = service.LoadAsync(TrackFor(_wav));
                await Task.WhenAll(first, second);
            });

            Assert.Null(ex);
        }
    }

    [Fact]
    public async Task Unload_DuringLoadAsync_DoesNotThrow()
    {
        foreach (var staggerMs in new[] { 1, 2, 3, 5 })
        {
            var service = new NAudioPlaybackService();

            var ex = await Record.ExceptionAsync(async () =>
            {
                var load = service.LoadAsync(TrackFor(_wav));
                await Task.Delay(staggerMs, TestContext.Current.CancellationToken);
                service.Unload();                      // UI 线程路径：直接 DisposePlayback
                await load;
            });

            Assert.Null(ex);
        }
    }

    /// <summary>
    /// 用户报告的复现路径：一首播到自然结束（触发 TrackEnded 自动推进），
    /// 随即加载下一首。用静音样本，测试运行时不会发声。
    /// </summary>
    [Fact]
    public async Task PlayToNaturalEnd_ThenAdvance_DoesNotThrow()
    {
        var silent = Path.Combine(_tempDir, "silent.wav");
        TestAudio.WriteWav(silent, seconds: 1, amplitude: 0);

        var service = new NAudioPlaybackService();
        var ended = new TaskCompletionSource();
        service.TrackEnded += () => ended.TrySetResult();

        try
        {
            var ex = await Record.ExceptionAsync(async () =>
            {
                await service.LoadAsync(TrackFor(silent));
                service.Play();

                var finished = await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
                Assert.Same(ended.Task, finished);   // 必须真的播到自然结束，否则本用例无意义

                await service.LoadAsync(TrackFor(silent));   // ← 崩溃复现点：结束后推进下一首
                service.Play();
            });

            Assert.Null(ex);
        }
        finally
        {
            service.Dispose();
        }
    }

    /// <summary>
    /// 真实 WASAPI 独占模式曲尾自然播完回归：
    /// NAudio.Wasapi 3.3.0 在 Exclusive + EventSync 曲尾调用 ReleaseBuffer(0, Silent) 会抛 0x88890016；
    /// 必须正常触发 TrackEnded、不误报 OutputDeviceError，且随后能顺利切到下一首继续独占推进。
    /// </summary>
    [Fact]
    public async Task PlayToNaturalEnd_ExclusiveMode_RaisesTrackEndedWithoutOutputDeviceError_AndAdvances()
    {
        var silent48k = Path.Combine(_tempDir, "silent-48k-stereo.wav");
        TestAudio.WriteWav(silent48k, seconds: 1, amplitude: 0, sampleRate: 48000, channels: 2);

        var deviceManager = new WasapiAudioDeviceManager();
        deviceManager.SelectOutputMode(AudioOutputMode.WasapiExclusive);
        var service = new NAudioPlaybackService(new WasapiAudioOutputFactory(deviceManager));

        try
        {
            await service.LoadAsync(TrackFor(silent48k));
            if (service.IsOutputUnavailable)
            {
                // 若系统默认设备恰好正被其他应用占用，依次尝试其他在线终端寻找空闲独占端点
                foreach (var dev in deviceManager.EnumerateDevices())
                {
                    deviceManager.SelectDevice(dev.Id, dev.Name);
                    await service.LoadAsync(TrackFor(silent48k));
                    if (!service.IsOutputUnavailable)
                    {
                        break;
                    }
                }
            }

            Assert.False(service.IsOutputUnavailable, "需要至少一台可独占打开的在线 WASAPI 输出设备");

            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.TrackEnded += () => ended.TrySetResult();
            service.OutputDeviceError += msg =>
                ended.TrySetException(new InvalidOperationException($"Unexpected OutputDeviceError at natural end: {msg}"));

            service.Play();

            var finished = await Task.WhenAny(
                ended.Task,
                Task.Delay(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
            Assert.Same(ended.Task, finished);
            await ended.Task;

            string? nextError = null;
            service.OutputDeviceError += msg => nextError = msg;

            await service.LoadAsync(TrackFor(silent48k));
            Assert.False(service.IsOutputUnavailable);
            service.Play();

            var advanceDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (service.Position <= TimeSpan.Zero)
            {
                Assert.True(DateTime.UtcNow < advanceDeadline, "独占模式下推进下一首后播放头未推进");
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }

            Assert.Null(nextError);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task GaplessTransition_SharedMode_TwoSameFormatWavs_AdvancesWithoutOutputErrorAndEndsOnSecondTrack()
    {
        var wav1 = Path.Combine(_tempDir, "gapless-shared-1.wav");
        var wav2 = Path.Combine(_tempDir, "gapless-shared-2.wav");
        TestAudio.WriteWav(wav1, seconds: 1, amplitude: 0, sampleRate: 48000, channels: 2);
        TestAudio.WriteWav(wav2, seconds: 1, amplitude: 0, sampleRate: 48000, channels: 2);

        using var service = new NAudioPlaybackService();
        var transitioned = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? outputError = null;

        service.GaplessTransitioned += track => transitioned.TrySetResult(track);
        service.TrackEnded += () => ended.TrySetResult();
        service.OutputDeviceError += msg =>
        {
            outputError = msg;
            transitioned.TrySetException(new InvalidOperationException($"Unexpected OutputDeviceError: {msg}"));
            ended.TrySetException(new InvalidOperationException($"Unexpected OutputDeviceError: {msg}"));
        };

        await service.LoadAsync(TrackFor(wav1));
        service.Play();
        await service.SetNextTrackAsync(TrackFor(wav2));

        var transitionFinished = await Task.WhenAny(
            transitioned.Task,
            Task.Delay(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        Assert.Same(transitioned.Task, transitionFinished);
        var activeAfterTransition = await transitioned.Task;
        Assert.Equal(wav2, activeAfterTransition.FilePath);

        var endFinished = await Task.WhenAny(
            ended.Task,
            Task.Delay(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        Assert.Same(ended.Task, endFinished);
        await ended.Task;
        Assert.Null(outputError);
    }

    [Fact]
    public async Task GaplessTransition_ExclusiveMode_TwoSameFormatWavs_AdvancesWithoutOutputErrorAndEndsOnSecondTrack()
    {
        var wav1 = Path.Combine(_tempDir, "gapless-exclusive-1.wav");
        var wav2 = Path.Combine(_tempDir, "gapless-exclusive-2.wav");
        TestAudio.WriteWav(wav1, seconds: 1, amplitude: 0, sampleRate: 48000, channels: 2);
        TestAudio.WriteWav(wav2, seconds: 1, amplitude: 0, sampleRate: 48000, channels: 2);

        var deviceManager = new WasapiAudioDeviceManager();
        deviceManager.SelectOutputMode(AudioOutputMode.WasapiExclusive);
        using var service = new NAudioPlaybackService(new WasapiAudioOutputFactory(deviceManager));

        await service.LoadAsync(TrackFor(wav1));
        if (service.IsOutputUnavailable)
        {
            foreach (var dev in deviceManager.EnumerateDevices())
            {
                deviceManager.SelectDevice(dev.Id, dev.Name);
                await service.LoadAsync(TrackFor(wav1));
                if (!service.IsOutputUnavailable)
                {
                    break;
                }
            }
        }

        Assert.False(service.IsOutputUnavailable, "需要至少一台可独占打开的在线 WASAPI 输出设备");

        var transitioned = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? outputError = null;

        service.GaplessTransitioned += track => transitioned.TrySetResult(track);
        service.TrackEnded += () => ended.TrySetResult();
        service.OutputDeviceError += msg =>
        {
            outputError = msg;
            transitioned.TrySetException(new InvalidOperationException($"Unexpected OutputDeviceError: {msg}"));
            ended.TrySetException(new InvalidOperationException($"Unexpected OutputDeviceError: {msg}"));
        };

        service.Play();
        await service.SetNextTrackAsync(TrackFor(wav2));

        var transitionFinished = await Task.WhenAny(
            transitioned.Task,
            Task.Delay(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        Assert.Same(transitioned.Task, transitionFinished);
        var activeAfterTransition = await transitioned.Task;
        Assert.Equal(wav2, activeAfterTransition.FilePath);

        var endFinished = await Task.WhenAny(
            ended.Task,
            Task.Delay(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        Assert.Same(ended.Task, endFinished);
        await ended.Task;
        Assert.Null(outputError);
    }

    [Fact]
    [Trait("Category", "AudioDevice")]
    public async Task AsioOutput_RealDriverEnumerationAndFailClosedContract()
    {
        var wav = Path.Combine(_tempDir, "asio-failclosed.wav");
        TestAudio.WriteWav(wav, seconds: 1, amplitude: 0, sampleRate: 44100, channels: 2);

        using var host = new AsioStaThreadHost();
        var deviceManager = new WasapiAudioDeviceManager(host);
        var installed = deviceManager.EnumerateAsioDrivers();
        Assert.NotNull(installed);
        Assert.False(host.IsThreadStarted);

        deviceManager.SelectOutputMode(AudioOutputMode.Asio);
        deviceManager.SelectAsioDriver("__NonExistent_ASIO_Test_Driver__");

        using var service = new NAudioPlaybackService(new RoutingAudioOutputFactory(deviceManager, host));
        var errorTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.OutputDeviceError += msg => errorTcs.TrySetResult(msg);

        await service.LoadAsync(TrackFor(wav));
        Assert.True(service.IsOutputUnavailable);

        await service.SwitchOutputAsync();
        var outputError = await errorTcs.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(service.IsOutputUnavailable);
        Assert.Contains("__NonExistent_ASIO_Test_Driver__", outputError);
        Assert.NotEqual(PlayState.Playing, service.State);
        Assert.False(host.IsThreadStarted);
    }
}
