using NAudio.Wave;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// 离线 ReplayGain 扫描专用音频解码抽象，与实时播放热路径解耦。
/// </summary>
internal interface IReplayGainAudioDecoder
{
    ISampleProvider Open(string filePath, out IDisposable owner);
}

/// <summary>
/// 优先请求浮点输出避免有损格式超 0 dBFS 真峰值提前削波，拒绝浮点时自动回退默认解码。
/// </summary>
internal sealed class MediaFoundationReplayGainDecoder : IReplayGainAudioDecoder
{
    public ISampleProvider Open(string filePath, out IDisposable owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        MediaFoundationReader reader;
        try
        {
            reader = new MediaFoundationReader(
                filePath,
                new MediaFoundationReader.MediaFoundationReaderSettings
                {
                    RequestFloatOutput = true,
                });
        }
        catch
        {
            reader = new MediaFoundationReader(filePath);
        }

        owner = reader;
        try
        {
            return reader.ToSampleProvider();
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }
}
