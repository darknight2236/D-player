using DPlayer.Models;
using NAudio.Wave;

namespace DPlayer.Services;

/// <summary>
/// 三态音频输出路由工厂：
/// <list type="bullet">
///   <item><see cref="AudioOutputMode.WasapiShared"/> / <see cref="AudioOutputMode.WasapiExclusive"/> 原样委托至 <see cref="WasapiAudioOutputFactory"/>；</item>
///   <item><see cref="AudioOutputMode.Asio"/> 严格校验已选 ASIO 驱动并创建 <see cref="AsioManagedWavePlayer"/>，绝不静默回退系统默认扬声器。</item>
/// </list>
/// </summary>
public sealed class RoutingAudioOutputFactory : IAudioOutputFactory
{
    private readonly IAudioDeviceManager _deviceManager;
    private readonly IAudioOutputFactory _wasapiFactory;
    private readonly AsioStaThreadHost _asioHost;

    public RoutingAudioOutputFactory(IAudioDeviceManager deviceManager)
        : this(deviceManager, new WasapiAudioOutputFactory(deviceManager), new AsioStaThreadHost())
    {
    }

    internal RoutingAudioOutputFactory(IAudioDeviceManager deviceManager, AsioStaThreadHost asioHost)
        : this(deviceManager, new WasapiAudioOutputFactory(deviceManager), asioHost)
    {
    }

    internal RoutingAudioOutputFactory(
        IAudioDeviceManager deviceManager,
        IAudioOutputFactory wasapiFactory,
        AsioStaThreadHost asioHost)
    {
        _deviceManager = deviceManager ?? throw new ArgumentNullException(nameof(deviceManager));
        _wasapiFactory = wasapiFactory ?? throw new ArgumentNullException(nameof(wasapiFactory));
        _asioHost = asioHost ?? throw new ArgumentNullException(nameof(asioHost));
    }

    public IWavePlayer CreateOutput()
    {
        if (AudioOutputModes.Normalize(_deviceManager.OutputMode) != AudioOutputMode.Asio)
            return _wasapiFactory.CreateOutput();

        var installedDrivers = _deviceManager.EnumerateAsioDrivers();
        var selectedDriver = string.IsNullOrWhiteSpace(_deviceManager.SelectedAsioDriver)
            ? null
            : _deviceManager.SelectedAsioDriver.Trim();

        if (selectedDriver is null)
        {
            if (installedDrivers.Count == 0)
            {
                throw new AudioOutputUnavailableException(
                    null,
                    "系统未检测到已安装的 64 位 ASIO 驱动，请先安装解码器官方 ASIO 驱动，或在底部输出菜单切换至 WASAPI 模式。");
            }

            throw new AudioOutputUnavailableException(
                null,
                "尚未选择 ASIO 输出驱动，请在底部输出菜单或设置中选择要使用的 ASIO 驱动。");
        }

        string? canonicalDriver = null;
        foreach (var candidate in installedDrivers)
        {
            if (string.Equals(candidate, selectedDriver, StringComparison.OrdinalIgnoreCase))
            {
                canonicalDriver = candidate;
                break;
            }
        }

        if (canonicalDriver is null)
        {
            throw new AudioOutputUnavailableException(
                selectedDriver,
                $"ASIO 驱动「{selectedDriver}」未安装或已被卸载，请重新安装驱动或在底部输出菜单切换其他输出设备。");
        }

        return new AsioManagedWavePlayer(canonicalDriver, _asioHost);
    }
}
