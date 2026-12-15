using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DPlayer.Services;

/// <summary>
/// 按设备 ID 查找 WASAPI 终端的结果快照（内部传输模型，便于单测隔离 COM 查找）。
/// </summary>
internal readonly record struct DeviceLookupResult(bool Exists, bool IsActive, string? FriendlyName);

/// <summary>
/// WASAPI 输出构建后端抽象（仅供 <see cref="WasapiAudioOutputFactory"/> 内部与单测使用）。
/// </summary>
internal interface IWasapiOutputBackend
{
    bool HasDefaultEndpoint();
    IWavePlayer CreateDefaultRoutingOutput();
    DeviceLookupResult TryGetDevice(string deviceId, out IDisposable? deviceHandle);
    IWavePlayer CreateDeviceOutput(IDisposable deviceHandle);
}

/// <summary>
/// 基于 <see cref="IAudioDeviceManager"/> 所选设备的 WASAPI 音频输出工厂。
/// 构造期不执行任何 COM / 硬件调用；仅在 <see cref="CreateOutput"/> 时按当前选择创建输出：
/// 默认输出走 Windows 自动流路由（<c>WithDefaultDeviceStreamRouting</c>），
/// 指定设备严格校验在线状态与句柄生命周期，离线或不存在时绝不回退默认设备。
/// </summary>
public sealed class WasapiAudioOutputFactory : IAudioOutputFactory
{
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

        if (selectedDeviceId is null)
        {
            return CreateDefaultOutput();
        }

        return CreateSelectedDeviceOutput(selectedDeviceId);
    }

    private IWavePlayer CreateDefaultOutput()
    {
        if (!_backend.HasDefaultEndpoint())
        {
            throw new AudioOutputUnavailableException(null, "系统当前没有可用的音频输出设备。");
        }

        try
        {
            return _backend.CreateDefaultRoutingOutput();
        }
        catch (Exception ex) when (ex is COMException or (InvalidOperationException and not AudioOutputUnavailableException))
        {
            throw new AudioOutputUnavailableException(null, "系统当前没有可用的音频输出设备。", ex);
        }
    }

    private IWavePlayer CreateSelectedDeviceOutput(string selectedDeviceId)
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

            var player = _backend.CreateDeviceOutput(deviceHandle);
            return new DisposingDeviceWavePlayer(player, deviceHandle);
        }
        catch (Exception ex) when (ex is COMException or (InvalidOperationException and not AudioOutputUnavailableException))
        {
            DisposeQuietly(deviceHandle);
            throw new AudioOutputUnavailableException(
                selectedDeviceId,
                $"输出设备「{displayName}」无法打开或已断开连接。\n请检查设备电源或在底部播放栏切换其他输出设备。",
                ex);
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

    /// <summary>
    /// NAudio.Wasapi 3.3.0 的 WasapiPlayer.Dispose() 不会释放外部传入的 MMDevice，
    /// 由本包装器在 Dispose 时先停止并释放播放器，再同步释放 MMDevice COM 包装器。
    /// </summary>
    private sealed class DisposingDeviceWavePlayer : IWavePlayer
    {
        private readonly IWavePlayer _inner;
        private readonly IDisposable _deviceHandle;
        private int _disposed;

        public DisposingDeviceWavePlayer(IWavePlayer inner, IDisposable deviceHandle)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _deviceHandle = deviceHandle ?? throw new ArgumentNullException(nameof(deviceHandle));
        }

        public PlaybackState PlaybackState => _inner.PlaybackState;

        public float Volume
        {
            get => _inner.Volume;
            set => _inner.Volume = value;
        }

        public WaveFormat OutputWaveFormat => _inner.OutputWaveFormat;

        public event EventHandler<StoppedEventArgs>? PlaybackStopped
        {
            add => _inner.PlaybackStopped += value;
            remove => _inner.PlaybackStopped -= value;
        }

        public void Init(IWaveProvider waveProvider) => _inner.Init(waveProvider);

        public void Play() => _inner.Play();

        public void Pause() => _inner.Pause();

        public void Stop() => _inner.Stop();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                _inner.Dispose();
            }
            finally
            {
                _deviceHandle.Dispose();
            }
        }
    }

    private sealed class MmDeviceWasapiOutputBackend : IWasapiOutputBackend
    {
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
                .WithLatency(100);

            // NAudio.Wasapi 3.3.0 硬约束：启用 WithDefaultDeviceStreamRouting() 时必须异步激活 BuildAsync()；
            // STA 线程上先卸载到线程池等待，避免潜在的同步上下文/COM 死锁。
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                return Task.Run(() => builder.BuildAsync()).GetAwaiter().GetResult();
            }

            return builder.BuildAsync().GetAwaiter().GetResult();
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
                string? friendlyName = null;
                try
                {
                    friendlyName = device.FriendlyName;
                }
                catch (COMException)
                {
                    // 离线设备部分属性可能不可读，允许保留 null 由上层回退快照名称
                }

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

        public IWavePlayer CreateDeviceOutput(IDisposable deviceHandle)
        {
            ArgumentNullException.ThrowIfNull(deviceHandle);
            return new WasapiPlayerBuilder()
                .WithDevice((MMDevice)deviceHandle)
                .WithSharedMode()
                .WithEventSync()
                .WithLatency(100)
                .Build();
        }
    }
}
