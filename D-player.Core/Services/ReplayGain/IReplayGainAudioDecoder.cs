using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using DPlayer.Models;
using DPlayer.Services.Audio;
using DPlayer.Services.Cue;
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
/// 内部直读流能力：用于 .wav 绕过 MediaFoundation 以及 32 位浮点流跳过 ToSampleProvider 包装。
/// </summary>
internal interface IReplayGainDirectDecoder
{
    WaveStream OpenStream(string filePath);
}

/// <summary>
/// .wav 优先走 WaveFileReader 直读（异常或不支持格式回退 MediaFoundationReader）；
/// 非 WAV 优先请求浮点输出避免有损格式超 0 dBFS 真峰值提前削波。
/// </summary>
internal sealed class MediaFoundationReplayGainDecoder : IReplayGainAudioDecoder, IReplayGainDirectDecoder
{
    public ISampleProvider Open(string filePath, out IDisposable owner)
    {
        var stream = OpenStream(filePath);
        owner = stream;
        try
        {
            return stream.ToSampleProvider();
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public WaveStream OpenStream(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (filePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var wav = new WaveFileReader(filePath);
                if (wav.WaveFormat.SampleRate > 0
                    && wav.WaveFormat.Channels > 0
                    && (ReplayGainOfflineDecoder.IsDirectIeeeFloat32(wav.WaveFormat) || CanConvertToSampleProvider(wav)))
                {
                    return wav;
                }

                wav.Dispose();
            }
            catch
            {
                // Fall back to MediaFoundationReader for non-standard or unsupported WAV files.
            }
        }

        try
        {
            return new MediaFoundationReader(
                filePath,
                new MediaFoundationReader.MediaFoundationReaderSettings
                {
                    RequestFloatOutput = true,
                });
        }
        catch
        {
            return new MediaFoundationReader(filePath);
        }
    }

    private static bool CanConvertToSampleProvider(WaveStream stream)
    {
        try
        {
            _ = stream.ToSampleProvider();
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// 多格式与 CUE 虚拟分轨离线解码器：.wav/.aiff/.aif 原生直读（异常回退 MF），
/// .ogg/.opus 经 CompositeAudioSourceFactory 魔数探测并直出 32 位浮点，避免超 0 dBFS 真峰值削波。
/// </summary>
internal sealed class CompositeReplayGainAudioDecoder : IReplayGainAudioDecoder, IReplayGainDirectDecoder
{
    public ISampleProvider Open(string filePath, out IDisposable owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (TryCreateAudioSource(filePath, out var source))
        {
            owner = source!;
            try
            {
                return source!.ToSampleProvider();
            }
            catch
            {
                source!.Dispose();
                throw;
            }
        }

        var stream = OpenStream(filePath);
        owner = stream;
        try
        {
            return stream.ToSampleProvider();
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public WaveStream OpenStream(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (TryCreateAudioSource(filePath, out var source))
            return new SampleProviderWaveStream(source!);

        var ext = Path.GetExtension(filePath);
        if (string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase))
        {
            if (TryOpenNativeWaveStream(() => new WaveFileReader(filePath), out var wav))
                return wav!;
        }
        else if (string.Equals(ext, ".aiff", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".aif", StringComparison.OrdinalIgnoreCase))
        {
            if (TryOpenNativeWaveStream(() => new AiffFileReader(filePath), out var aiff))
                return aiff!;
        }

        return CreateMediaFoundationReader(filePath);
    }

    private static bool TryCreateAudioSource(string filePath, out IAudioSource? source)
    {
        if (TrackLocator.IsCueTrack(filePath))
        {
            source = CompositeAudioSourceFactory.Default.Create(filePath);
            return true;
        }

        var ext = Path.GetExtension(filePath);
        if (string.Equals(ext, ".ogg", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".opus", StringComparison.OrdinalIgnoreCase))
        {
            source = CompositeAudioSourceFactory.Default.CreatePhysical(filePath, requestFloatOutput: true);
            return true;
        }

        source = null;
        return false;
    }

    private static bool TryOpenNativeWaveStream(Func<WaveStream> factory, out WaveStream? stream)
    {
        WaveStream? candidate = null;
        try
        {
            candidate = factory();
            if (candidate.WaveFormat.SampleRate > 0
                && candidate.WaveFormat.Channels > 0
                && (ReplayGainOfflineDecoder.IsDirectIeeeFloat32(candidate.WaveFormat) || CanConvertToSampleProvider(candidate)))
            {
                stream = candidate;
                return true;
            }

            candidate.Dispose();
        }
        catch
        {
            candidate?.Dispose();
        }

        stream = null;
        return false;
    }

    private static MediaFoundationReader CreateMediaFoundationReader(string filePath)
    {
        try
        {
            return new MediaFoundationReader(
                filePath,
                new MediaFoundationReader.MediaFoundationReaderSettings
                {
                    RequestFloatOutput = true,
                });
        }
        catch
        {
            return new MediaFoundationReader(filePath);
        }
    }

    private static bool CanConvertToSampleProvider(WaveStream stream)
    {
        try
        {
            _ = stream.ToSampleProvider();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed class SampleProviderWaveStream : WaveStream
    {
        private readonly IAudioSource _source;
        private readonly ISampleProvider _provider;
        private readonly WaveFormat _waveFormat;
        private readonly int _channels;
        private readonly int _bytesPerFrame;
        private long _position;

        public SampleProviderWaveStream(IAudioSource source)
        {
            _source = source;
            try
            {
                _provider = source.ToSampleProvider();
                _channels = Math.Max(1, _provider.WaveFormat.Channels);
                _bytesPerFrame = _channels * sizeof(float);
                _waveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_provider.WaveFormat.SampleRate, _channels);
            }
            catch
            {
                source.Dispose();
                throw;
            }
        }

        public override WaveFormat WaveFormat => _waveFormat;
        public override long Length => _source is ISampleFrameSeekable seekable
            ? seekable.TotalSampleFrames * _bytesPerFrame
            : 0L;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException("Offline ReplayGain stream does not support seeking.");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var maxFloats = (count / _bytesPerFrame) * _channels;
            if (maxFloats <= 0)
                return 0;

            var floatSpan = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, maxFloats * sizeof(float)));
            var readFloats = _provider.Read(floatSpan);
            if (readFloats <= 0)
                return 0;

            var readBytes = readFloats * sizeof(float);
            _position += readBytes;
            return readBytes;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _source.Dispose();
            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// 低优先级无 LOH 分配的离线解码与 EBU R 128 扫描辅助函数。
/// </summary>
internal static class ReplayGainOfflineDecoder
{
    // Keep both float (16,384 * 4 = 64 KB) and byte (64 KB) pool buffers strictly below the 85 KB LOH threshold.
    private const int DecodeBufferLength = 16_384;
    private const int DecodeByteBufferLength = 65_536;

    public static EbuR128TrackAnalysis? DecodeAndAnalyze(
        IReplayGainAudioDecoder decoder,
        string filePath,
        CancellationToken ct)
    {
        var previousPriority = Thread.CurrentThread.Priority;
        var priorityChanged = false;
        try
        {
            if (previousPriority != ThreadPriority.BelowNormal)
            {
                try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; priorityChanged = true; }
                catch { /* Ignore hosts that disallow lowering worker priority. */ }
            }

            if (decoder is IReplayGainDirectDecoder directDecoder)
            {
                using var stream = directDecoder.OpenStream(filePath);
                return AnalyzeWaveStream(stream, ct);
            }

            var provider = decoder.Open(filePath, out var owner);
            using (owner)
            {
                return AnalyzeSampleProvider(provider, ct);
            }
        }
        finally
        {
            if (priorityChanged)
            {
                try { Thread.CurrentThread.Priority = previousPriority; }
                catch { /* Best-effort priority restore. */ }
            }
        }
    }

    public static bool IsDirectIeeeFloat32(WaveFormat format) =>
        format.Encoding == WaveFormatEncoding.IeeeFloat
        && format.BitsPerSample == 32
        && format.Channels > 0
        && format.BlockAlign == format.Channels * sizeof(float)
        && format.BlockAlign <= DecodeByteBufferLength;

    private static EbuR128TrackAnalysis? AnalyzeWaveStream(WaveStream stream, CancellationToken ct)
    {
        var format = stream.WaveFormat;
        if (format.SampleRate <= 0 || format.Channels <= 0)
            throw new InvalidDataException($"Invalid wave format ({format.SampleRate} Hz, {format.Channels} ch).");

        if (!IsDirectIeeeFloat32(format))
            return AnalyzeSampleProvider(stream.ToSampleProvider(), ct);

        var channels = format.Channels;
        var bytesPerFrame = channels * sizeof(float);
        var alignedBytes = Math.Max(bytesPerFrame, (DecodeByteBufferLength / bytesPerFrame) * bytesPerFrame);
        var analyzer = new EbuR128Analyzer(format.SampleRate, channels);
        var buffer = ArrayPool<byte>.Shared.Rent(alignedBytes);
        try
        {
            var carry = 0;
            while (!ct.IsCancellationRequested)
            {
                var read = stream.Read(buffer, carry, alignedBytes - carry);
                if (read <= 0) break;

                var totalBytes = carry + read;
                var validBytes = (totalBytes / bytesPerFrame) * bytesPerFrame;
                if (validBytes > 0)
                    analyzer.Process(MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, validBytes)));

                carry = totalBytes - validBytes;
                if (carry > 0)
                    Buffer.BlockCopy(buffer, validBytes, buffer, 0, carry);
            }

            return ct.IsCancellationRequested ? null : analyzer.Complete();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static EbuR128TrackAnalysis? AnalyzeSampleProvider(ISampleProvider provider, CancellationToken ct)
    {
        var sampleRate = provider.WaveFormat.SampleRate;
        var channels = provider.WaveFormat.Channels;
        if (sampleRate <= 0 || channels <= 0)
            throw new InvalidDataException($"Invalid wave format ({sampleRate} Hz, {channels} ch).");

        var analyzer = new EbuR128Analyzer(sampleRate, channels);
        var alignedLength = Math.Max(channels, (DecodeBufferLength / channels) * channels);
        var buffer = ArrayPool<float>.Shared.Rent(alignedLength);
        try
        {
            var span = buffer.AsSpan(0, alignedLength);
            while (!ct.IsCancellationRequested)
            {
                var read = provider.Read(span);
                if (read <= 0) break;
                analyzer.Process(span[..read]);
            }

            return ct.IsCancellationRequested ? null : analyzer.Complete();
        }
        finally
        {
            ArrayPool<float>.Shared.Return(buffer);
        }
    }

    public static bool TryGetFileStamp(string filePath, out long fileSizeBytes, out long lastWriteTimeUtcTicks)
    {
        fileSizeBytes = 0;
        lastWriteTimeUtcTicks = 0;
        try
        {
            if (TrackLocator.TryParseCueTrack(filePath, out var cueFilePath, out _))
            {
                if (!CueSheetCache.Default.TryGetTrack(filePath, out _, out var entry) || entry is null)
                    return false;

                var cueInfo = new FileInfo(cueFilePath);
                var audioInfo = new FileInfo(entry.AudioFilePath);
                if (!cueInfo.Exists || !audioInfo.Exists)
                    return false;

                fileSizeBytes = CombineStamp(cueInfo.Length, audioInfo.Length);
                lastWriteTimeUtcTicks = CombineStamp(cueInfo.LastWriteTimeUtc.Ticks, audioInfo.LastWriteTimeUtc.Ticks);
                return true;
            }

            var info = new FileInfo(filePath);
            if (!info.Exists) return false;
            fileSizeBytes = info.Length;
            lastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks;
            return true;
        }
        catch { return false; }
    }

    private static long CombineStamp(long cueValue, long audioValue)
    {
        unchecked
        {
            var h = (ulong)cueValue * 0x9E3779B97F4A7C15UL;
            h = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9UL;
            h ^= (ulong)audioValue + 0x517CC1B727220A95UL + (h << 6) + (h >> 2);
            h = (h ^ (h >> 27)) * 0x94D049BB133111EBUL;
            return (long)(h ^ (h >> 31));
        }
    }

    public static List<ReplayGainScanGroup> NormalizeGroups(
        IReadOnlyList<ReplayGainScanGroup> groups,
        Func<string, string> normalizeKeyOrFallback)
    {
        var result = new List<ReplayGainScanGroup>(groups.Count);
        foreach (var group in groups)
        {
            if (group?.FilePaths is null || group.FilePaths.Count == 0) continue;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var uniquePaths = new List<string>(group.FilePaths.Count);
            foreach (var rawPath in group.FilePaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath)) continue;
                if (seen.Add(normalizeKeyOrFallback(rawPath))) uniquePaths.Add(rawPath);
            }

            if (uniquePaths.Count > 0)
                result.Add(new ReplayGainScanGroup(group.AlbumKey, group.ComputeAlbumGain, group.ForceRetryFailed, uniquePaths));
        }

        return result;
    }

    public static ReplayGainTrackData SafeReadTags(Func<string, ReplayGainTrackData> reader, string filePath)
    {
        try { return reader(filePath) ?? ReplayGainTrackData.Empty; }
        catch { return ReplayGainTrackData.Empty; }
    }

    public static ReplayGainCacheEntry CreateFailedSentinel(long fileSizeBytes, long lastWriteTicks) =>
        new(fileSizeBytes, lastWriteTicks, null, null, null, null, IsScanFailed: true);

    public static (double? AlbumGainDb, double? AlbumPeak) ExtractPreservedAlbumLevel(ReplayGainCacheEntry? entry) =>
        entry is { IsScanFailed: false } && HasValidGain(entry.AlbumGainDb, isFailed: false)
            ? (entry.AlbumGainDb, entry.AlbumPeak)
            : (null, null);

    public static bool HasValidGain(double? gain, bool isFailed) =>
        !isFailed && gain is double value && double.IsFinite(value);

    public static double SanitizeGain(double? gain) =>
        gain is double value && double.IsFinite(value) ? value : 0.0;

    public static double SanitizePeak(double peak) =>
        double.IsFinite(peak) && peak >= 0.0 ? peak : 0.0;
}
