using System.Buffers;
using System.IO;
using DPlayer.Models;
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

/// <summary>
/// 低优先级离线解码与 EBU R 128 扫描纯辅助函数。
/// </summary>
internal static class ReplayGainOfflineDecoder
{
    private const int DecodeBufferLength = 65_536;

    public static EbuR128TrackAnalysis? DecodeAndAnalyze(
        IReplayGainAudioDecoder decoder,
        string filePath,
        CancellationToken ct)
    {
        var previousPriority = Thread.CurrentThread.Priority;
        var priorityChanged = false;
        try
        {
            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; priorityChanged = true; }
            catch { /* Ignore hosts that disallow lowering worker priority. */ }

            var provider = decoder.Open(filePath, out var owner);
            using (owner)
            {
                var sampleRate = provider.WaveFormat.SampleRate;
                var channels = provider.WaveFormat.Channels;
                if (sampleRate <= 0 || channels <= 0)
                    throw new InvalidDataException($"Invalid wave format ({sampleRate} Hz, {channels} ch).");

                var analyzer = new EbuR128Analyzer(sampleRate, channels);
                int alignedLength = Math.Max(channels, (DecodeBufferLength / channels) * channels);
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

    public static bool TryGetFileStamp(string filePath, out long fileSizeBytes, out long lastWriteTimeUtcTicks)
    {
        fileSizeBytes = 0;
        lastWriteTimeUtcTicks = 0;
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists) return false;
            fileSizeBytes = info.Length;
            lastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks;
            return true;
        }
        catch { return false; }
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
