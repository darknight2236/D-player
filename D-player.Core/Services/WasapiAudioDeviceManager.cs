using DPlayer.Models;
using NAudio.CoreAudioApi;

namespace DPlayer.Services;

/// <summary>
/// 底层枚举到的原始音频输出终端快照（内部传输模型，便于单测隔离 COM 探针）。
/// </summary>
internal readonly record struct RawAudioEndpoint(string Id, string Name);

/// <summary>
/// 音频输出终端探针抽象（仅供 <see cref="WasapiAudioDeviceManager"/> 内部与单测使用）。
/// </summary>
internal interface IAudioEndpointProbe
{
    string? TryGetDefaultRenderDeviceId();
    IReadOnlyList<RawAudioEndpoint> EnumerateActiveRenderEndpoints();
}

/// <summary>
/// 基于 Windows Core Audio (WASAPI) 的音频输出设备管理器。
/// 构造期不执行任何 COM / 硬件调用；仅在调用 <see cref="EnumerateDevices"/> 时按需探针枚举并及时释放所有 COM 包装器。
/// </summary>
public sealed class WasapiAudioDeviceManager : IAudioDeviceManager
{
    private readonly IAudioEndpointProbe _probe;
    private readonly AsioStaThreadHost _asioHost;
    private readonly Lock _gate = new();
    private string? _selectedDeviceId;
    private string? _selectedDeviceName;
    private string? _selectedAsioDriver;
    private AudioOutputMode _outputMode = AudioOutputMode.WasapiShared;

    public WasapiAudioDeviceManager()
        : this(new MmDeviceEndpointProbe(), null)
    {
    }

    internal WasapiAudioDeviceManager(AsioStaThreadHost asioHost)
        : this(new MmDeviceEndpointProbe(), asioHost ?? throw new ArgumentNullException(nameof(asioHost)))
    {
    }

    internal WasapiAudioDeviceManager(IAudioEndpointProbe probe, AsioStaThreadHost? asioHost = null)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _asioHost = asioHost ?? new AsioStaThreadHost();
    }

    public string? SelectedDeviceId
    {
        get
        {
            lock (_gate)
            {
                return _selectedDeviceId;
            }
        }
    }

    public string? SelectedDeviceName
    {
        get
        {
            lock (_gate)
            {
                return _selectedDeviceName;
            }
        }
    }

    public AudioOutputMode OutputMode
    {
        get
        {
            lock (_gate)
            {
                return _outputMode;
            }
        }
    }

    public string? SelectedAsioDriver
    {
        get
        {
            lock (_gate)
            {
                return _selectedAsioDriver;
            }
        }
    }

    public event Action? SelectedDeviceChanged;

    public IReadOnlyList<AudioDeviceInfo> EnumerateDevices()
    {
        try
        {
            var defaultId = _probe.TryGetDefaultRenderDeviceId();
            var endpoints = _probe.EnumerateActiveRenderEndpoints();
            if (endpoints.Count == 0)
            {
                return Array.Empty<AudioDeviceInfo>();
            }

            return endpoints
                .Select(ep => new AudioDeviceInfo(
                    ep.Id,
                    ep.Name,
                    !string.IsNullOrWhiteSpace(defaultId) &&
                    string.Equals(ep.Id, defaultId, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(d => d.IsDefault)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(d => d.Id, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception)
        {
            // 本机无声卡或音频服务异常时安全降级为空列表，不向 UI 抛异常
            return Array.Empty<AudioDeviceInfo>();
        }
    }

    public void SelectDevice(string? deviceId, string? deviceName = null)
    {
        bool changed;
        lock (_gate)
        {
            string? nextId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
            string? nextName;

            if (nextId is null)
            {
                nextName = null;
            }
            else
            {
                string? candidateName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;
                if (candidateName is not null)
                {
                    nextName = candidateName;
                }
                else if (_selectedDeviceId is not null &&
                         string.Equals(_selectedDeviceId, nextId, StringComparison.OrdinalIgnoreCase))
                {
                    nextName = _selectedDeviceName;
                }
                else
                {
                    nextName = null;
                }
            }

            changed = !string.Equals(_selectedDeviceId, nextId, StringComparison.Ordinal) ||
                      !string.Equals(_selectedDeviceName, nextName, StringComparison.Ordinal);

            _selectedDeviceId = nextId;
            _selectedDeviceName = nextName;
        }

        if (changed)
        {
            SelectedDeviceChanged?.Invoke();
        }
    }

    public void SelectOutputMode(AudioOutputMode mode)
    {
        var normalized = AudioOutputModes.Normalize(mode);
        bool changed;
        lock (_gate)
        {
            changed = _outputMode != normalized;
            _outputMode = normalized;
        }

        if (changed)
        {
            SelectedDeviceChanged?.Invoke();
        }
    }

    public IReadOnlyList<string> EnumerateAsioDrivers()
    {
        try
        {
            var raw = _asioHost.GetDriverNames();
            if (raw.Count == 0)
            {
                return Array.Empty<string>();
            }

            return raw
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    public void SelectAsioDriver(string? driverName)
    {
        var next = string.IsNullOrWhiteSpace(driverName) ? null : driverName.Trim();
        bool changed;
        lock (_gate)
        {
            changed = !string.Equals(_selectedAsioDriver, next, StringComparison.Ordinal);
            _selectedAsioDriver = next;
        }

        if (changed)
        {
            SelectedDeviceChanged?.Invoke();
        }
    }

    public Task OpenAsioControlPanelAsync(string driverName) =>
        _asioHost.OpenControlPanelAsync(driverName);

    private sealed class MmDeviceEndpointProbe : IAudioEndpointProbe
    {
        public string? TryGetDefaultRenderDeviceId()
        {
            using var enumerator = new MMDeviceEnumerator();
            if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var dev))
            {
                return null;
            }

            using (dev)
            {
                return dev?.ID;
            }
        }

        public IReadOnlyList<RawAudioEndpoint> EnumerateActiveRenderEndpoints()
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            var list = new List<RawAudioEndpoint>(endpoints.Count);
            foreach (var dev in endpoints)
            {
                using (dev)
                {
                    list.Add(new RawAudioEndpoint(dev.ID, dev.FriendlyName));
                }
            }

            return list;
        }
    }
}
