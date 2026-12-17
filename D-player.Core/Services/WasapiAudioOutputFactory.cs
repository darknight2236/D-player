using System.Runtime.InteropServices;
using DPlayer.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DPlayer.Services;

/// <summary>
/// 按设备 ID 查找 WASAPI 终端的结果快照（内部传输模型，便于单测隔离 COM 查找）。
/// </summary>
internal readonly record struct DeviceLookupResult(bool Exists, bool IsActive, string? FriendlyName);

/// <summary>
/// WASAPI 独占模式同步周期回退档位（按优先级依次尝试）。
/// </summary>
internal enum ExclusiveSyncStrategy
{
    EventPreferred = 0,
    EventDevicePeriod = 1,
    PollingFallback = 2
}

/// <summary>
/// WASAPI 输出构建后端抽象（仅供 <see cref="WasapiAudioOutputFactory"/> 内部与单测使用）。
/// </summary>
internal interface IWasapiOutputBackend
{
    bool HasDefaultEndpoint();
    IWavePlayer CreateDefaultRoutingOutput();
    DeviceLookupResult TryGetDefaultDevice(out IDisposable? deviceHandle);
    DeviceLookupResult TryGetDevice(string deviceId, out IDisposable? deviceHandle);
    IWavePlayer CreateDeviceOutput(
        IDisposable deviceHandle,
        AudioOutputMode mode,
        ExclusiveSyncStrategy syncStrategy = ExclusiveSyncStrategy.EventPreferred);
    bool IsFormatSupported(IWavePlayer player, WaveFormat format);
}

/// <summary>
/// 基于 <see cref="IAudioDeviceManager"/> 所选设备与输出模式的 WASAPI 音频输出工厂。
/// 构造期不执行任何 COM / 硬件调用；仅在 <see cref="CreateOutput"/> 时按四象限创建输出：
/// 1) 默认 + 共享：Windows 自动流路由（<c>WithDefaultDeviceStreamRouting</c>）；
/// 2) 默认 + 独占：解析当前系统默认渲染终端（不写回锁死 <c>SelectedDeviceId</c>）并以独占直通打开；
/// 3) 指定设备 + 共享 / 独占：严格校验在线状态与句柄生命周期，离线或不存在时绝不回退默认设备。
/// </summary>
public sealed class WasapiAudioOutputFactory : IAudioOutputFactory
{
    private const string DefaultDisplayName = "系统默认输出";

    private readonly IAudioDeviceManager _deviceManager;
    private readonly IWasapiOutputBackend _backend;

    public WasapiAudioOutputFactory(IAudioDeviceManager deviceManager)
        : this(deviceManager, new MmDeviceWasapiOutputBackend())
    {
    }

    internal WasapiAudioOutputFactory(IAudioDeviceManager deviceManager, IWasapiOutputBackend backend)
    {
        _deviceManager = deviceManager ?? throw new ArgumentNullException(nameof(deviceManager));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public IWavePlayer CreateOutput()
    {
        var rawId = _deviceManager.SelectedDeviceId;
        var selectedDeviceId = string.IsNullOrWhiteSpace(rawId) ? null : rawId.Trim();
        var mode = AudioOutputModes.Normalize(_deviceManager.OutputMode);

        if (selectedDeviceId is null)
        {
            return mode == AudioOutputMode.WasapiExclusive
                ? CreateDefaultExclusiveOutput()
                : CreateDefaultSharedOutput();
        }

        return CreateSelectedDeviceOutput(selectedDeviceId, mode);
    }

    private IWavePlayer CreateDefaultSharedOutput()
    {
        if (!_backend.HasDefaultEndpoint())
        {
            throw new AudioOutputUnavailableException(null, "系统当前没有可用的音频输出设备。");
        }

        try
        {
            var player = _backend.CreateDefaultRoutingOutput();
            return new WasapiManagedWavePlayer(
                player,
                deviceHandle: null,
                deviceId: null,
                displayName: DefaultDisplayName,
                mode: AudioOutputMode.WasapiShared,
                backend: _backend);
        }
        catch (Exception ex) when (ex is COMException or (InvalidOperationException and not AudioOutputUnavailableException))
        {
            throw new AudioOutputUnavailableException(null, "系统当前没有可用的音频输出设备。", ex);
        }
    }

    private IWavePlayer CreateDefaultExclusiveOutput()
    {
        IDisposable? deviceHandle = null;
        DeviceLookupResult lookup;
        try
        {
            lookup = _backend.TryGetDefaultDevice(out deviceHandle);
        }
        catch (Exception ex) when (ex is COMException or (InvalidOperationException and not AudioOutputUnavailableException))
        {
            DisposeQuietly(deviceHandle);
            throw new AudioOutputUnavailableException(null, "系统当前没有可用的音频输出设备。", ex);
        }
        catch
        {
            DisposeQuietly(deviceHandle);
            throw;
        }

        if (!lookup.Exists || !lookup.IsActive || deviceHandle is null)
        {
            DisposeQuietly(deviceHandle);
            throw new AudioOutputUnavailableException(null, "系统当前没有可用的音频输出设备。");
        }

        var displayName = ResolveDisplayName(lookup.FriendlyName, DefaultDisplayName);
        try
        {
            // 绝不调用 _deviceManager.SelectDevice(...)：保持用户偏好仍为「系统默认输出」
            var player = _backend.CreateDeviceOutput(
                deviceHandle,
                AudioOutputMode.WasapiExclusive,
                ExclusiveSyncStrategy.EventPreferred);
            return new WasapiManagedWavePlayer(
                player,
                deviceHandle,
                deviceId: null,
                displayName,
                AudioOutputMode.WasapiExclusive,
                _backend);
        }
        catch (Exception ex) when (ex is COMException or (InvalidOperationException and not AudioOutputUnavailableException))
        {
            DisposeQuietly(deviceHandle);
            throw new AudioOutputUnavailableException(
                null,
                $"无法在输出设备「{displayName}」上开启 WASAPI 独占模式。\n请检查设备连接与驱动状态，或在底部播放栏切回 WASAPI 共享模式。",
                ex);
        }
        catch
        {
            DisposeQuietly(deviceHandle);
            throw;
        }
    }

    private IWavePlayer CreateSelectedDeviceOutput(string selectedDeviceId, AudioOutputMode mode)
    {
        IDisposable? deviceHandle = null;
        DeviceLookupResult lookup;
        try
        {
            lookup = _backend.TryGetDevice(selectedDeviceId, out deviceHandle);
        }
        catch (Exception ex) when (ex is COMException or (InvalidOperationException and not AudioOutputUnavailableException))
        {
            DisposeQuietly(deviceHandle);
            var fallbackName = ResolveDisplayName(null, _deviceManager.SelectedDeviceName);
            throw new AudioOutputUnavailableException(
                selectedDeviceId,
                $"输出设备「{fallbackName}」当前未连接或未开启电源。\n请开启设备电源，或在底部播放栏切换其他输出设备。",
                ex);
        }
        catch
        {
            DisposeQuietly(deviceHandle);
            throw;
        }

        var displayName = ResolveDisplayName(lookup.FriendlyName, _deviceManager.SelectedDeviceName);

        if (!lookup.Exists || !lookup.IsActive || deviceHandle is null)
        {
            DisposeQuietly(deviceHandle);
            // 严格防误外放：指定设备离线或不存在时绝不回退到系统默认设备
            throw new AudioOutputUnavailableException(
                selectedDeviceId,
                $"输出设备「{displayName}」当前未连接或未开启电源。\n请开启设备电源，或在底部播放栏切换其他输出设备。");
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(lookup.FriendlyName))
            {
                var latestName = lookup.FriendlyName.Trim();
                // 并发保护：TryGetDevice 期间若用户已切换至其他设备，绝不能用旧设备 ID 覆写新选择
                if (string.Equals(_deviceManager.SelectedDeviceId?.Trim(), selectedDeviceId, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(latestName, _deviceManager.SelectedDeviceName, StringComparison.Ordinal))
                {
                    _deviceManager.SelectDevice(selectedDeviceId, latestName);
                }
            }

            var player = _backend.CreateDeviceOutput(
                deviceHandle,
                mode,
                ExclusiveSyncStrategy.EventPreferred);
            return new WasapiManagedWavePlayer(
                player,
                deviceHandle,
                selectedDeviceId,
                displayName,
                mode,
                _backend);
        }
        catch (Exception ex) when (ex is COMException or (InvalidOperationException and not AudioOutputUnavailableException))
        {
            DisposeQuietly(deviceHandle);
            var message = mode == AudioOutputMode.WasapiExclusive
                ? $"无法在输出设备「{displayName}」上开启 WASAPI 独占模式。\n请检查设备连接与驱动状态，或在底部播放栏切回 WASAPI 共享模式。"
                : $"输出设备「{displayName}」无法打开或已断开连接。\n请检查设备电源或在底部播放栏切换其他输出设备。";
            throw new AudioOutputUnavailableException(selectedDeviceId, message, ex);
        }
        catch
        {
            DisposeQuietly(deviceHandle);
            throw;
        }
    }

    private static string ResolveDisplayName(string? lookupName, string? snapshotName)
    {
        if (!string.IsNullOrWhiteSpace(lookupName))
        {
            return lookupName.Trim();
        }

        if (!string.IsNullOrWhiteSpace(snapshotName))
        {
            return snapshotName.Trim();
        }

        return "所选输出设备";
    }

    private static void DisposeQuietly(IDisposable? handle)
    {
        if (handle is null)
        {
            return;
        }

        try
        {
            handle.Dispose();
        }
        catch
        {
            // 释放异常不应掩盖主路径的设备不可用异常
        }
    }

    private sealed class MmDeviceWasapiOutputBackend : IWasapiOutputBackend
    {
        private const string ExclusiveMmcssTask = "Pro Audio";
        private const int SharedLatencyMs = 100;
        private const int ExclusivePreferredLatencyMs = 20;
        private const int ExclusiveFallbackPeriodMs = 10;
        private const int ExclusivePollingLatencyMs = 60;

        public bool HasDefaultEndpoint()
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                return enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
            catch (COMException)
            {
                return false;
            }
        }

        public IWavePlayer CreateDefaultRoutingOutput()
        {
            var builder = new WasapiPlayerBuilder()
                .WithDefaultDeviceStreamRouting()
                .WithSharedMode()
                .WithEventSync()
                .WithLatency(SharedLatencyMs);

            // NAudio.Wasapi 3.3.0 硬约束：启用 WithDefaultDeviceStreamRouting() 时必须异步激活 BuildAsync()；
            // STA 线程上先卸载到线程池等待，避免潜在的同步上下文/COM 死锁。
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                return Task.Run(() => builder.BuildAsync()).GetAwaiter().GetResult();
            }

            return builder.BuildAsync().GetAwaiter().GetResult();
        }

        public DeviceLookupResult TryGetDefaultDevice(out IDisposable? deviceHandle)
        {
            deviceHandle = null;
            MMDevice? device = null;
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out device) ||
                    device is null)
                {
                    return new DeviceLookupResult(Exists: false, IsActive: false, FriendlyName: null);
                }

                if (device.DataFlow != DataFlow.Render)
                {
                    device.Dispose();
                    device = null;
                    return new DeviceLookupResult(Exists: false, IsActive: false, FriendlyName: null);
                }

                bool isActive = device.State == DeviceState.Active;
                string? friendlyName = TryReadFriendlyName(device);
                deviceHandle = device;
                device = null;
                return new DeviceLookupResult(Exists: true, IsActive: isActive, FriendlyName: friendlyName);
            }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                device?.Dispose();
                return new DeviceLookupResult(Exists: false, IsActive: false, FriendlyName: null);
            }
            catch
            {
                device?.Dispose();
                throw;
            }
        }

        public DeviceLookupResult TryGetDevice(string deviceId, out IDisposable? deviceHandle)
        {
            deviceHandle = null;
            MMDevice? device = null;
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                device = enumerator.GetDevice(deviceId);

                if (device.DataFlow != DataFlow.Render)
                {
                    device.Dispose();
                    device = null;
                    return new DeviceLookupResult(Exists: false, IsActive: false, FriendlyName: null);
                }

                bool isActive = device.State == DeviceState.Active;
                string? friendlyName = TryReadFriendlyName(device);
                deviceHandle = device;
                device = null;
                return new DeviceLookupResult(Exists: true, IsActive: isActive, FriendlyName: friendlyName);
            }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                device?.Dispose();
                return new DeviceLookupResult(Exists: false, IsActive: false, FriendlyName: null);
            }
            catch
            {
                device?.Dispose();
                throw;
            }
        }

        public IWavePlayer CreateDeviceOutput(
            IDisposable deviceHandle,
            AudioOutputMode mode,
            ExclusiveSyncStrategy syncStrategy = ExclusiveSyncStrategy.EventPreferred)
        {
            ArgumentNullException.ThrowIfNull(deviceHandle);
            var device = (MMDevice)deviceHandle;

            if (AudioOutputModes.Normalize(mode) != AudioOutputMode.WasapiExclusive)
            {
                return new WasapiPlayerBuilder()
                    .WithDevice(device)
                    .WithSharedMode()
                    .WithEventSync()
                    .WithLatency(SharedLatencyMs)
                    .Build();
            }

            return syncStrategy switch
            {
                ExclusiveSyncStrategy.EventDevicePeriod => new WasapiPlayerBuilder()
                    .WithDevice(device)
                    .WithExclusiveMode()
                    .WithEventSync()
                    .WithLatency(ReadDefaultDevicePeriodMs(device))
                    .WithMmcssThreadPriority(ExclusiveMmcssTask)
                    .Build(),
                ExclusiveSyncStrategy.PollingFallback => new WasapiPlayerBuilder()
                    .WithDevice(device)
                    .WithExclusiveMode()
                    .WithPollingSync()
                    .WithLatency(ExclusivePollingLatencyMs)
                    .WithMmcssThreadPriority(ExclusiveMmcssTask)
                    .Build(),
                _ => new WasapiPlayerBuilder()
                    .WithDevice(device)
                    .WithExclusiveMode()
                    .WithEventSync()
                    .WithLatency(ExclusivePreferredLatencyMs)
                    .WithMmcssThreadPriority(ExclusiveMmcssTask)
                    .Build(),
            };
        }

        public bool IsFormatSupported(IWavePlayer player, WaveFormat format) =>
            player is WasapiPlayer wasapiPlayer ? wasapiPlayer.IsFormatSupported(format) : true;

        private static string? TryReadFriendlyName(MMDevice device)
        {
            try
            {
                return device.FriendlyName;
            }
            catch (COMException)
            {
                // 离线设备部分属性可能不可读，允许保留 null 由上层回退快照名称
                return null;
            }
        }

        private static int ReadDefaultDevicePeriodMs(MMDevice device)
        {
            try
            {
                // NAudio.Wasapi 3.3.0 中 MMDevice.AudioClient 已标记 Obsolete (CS0618)，必须改用 CreateAudioClient()
                using var audioClient = device.CreateAudioClient();
                long periodHns = audioClient.DefaultDevicePeriod;
                if (periodHns > 0)
                {
                    return Math.Max(1, (int)Math.Round(periodHns / 10000.0));
                }
            }
            catch (COMException)
            {
                // 驱动不支持查询默认周期时回退 10ms 典型硬件周期
            }

            return ExclusiveFallbackPeriodMs;
        }
    }
}
