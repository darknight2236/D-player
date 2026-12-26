using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using DPlayer.Models;
using DPlayer.Services.Audio;
using NAudio.Wave;

namespace DPlayer.Services.ReplayGain;

internal readonly record struct CueScanSegment(int Index, string VirtualPath, long StartCueFrames, long? EndCueFrames);

internal readonly record struct CueBatchFileItem(string Path, long FileSizeBytes, long LastWriteTimeUtcTicks, ReplayGainCacheEntry? ValidEntry);

internal sealed record CueBatchWorkItem(
    string PhysicalAudioPath,
    CueScanSegment[] Segments,
    CueBatchFileItem[]? SingleItems,
    object? AlbumBatch);

internal sealed class CueSegmentGroupBuilder
{
    private Dictionary<string, List<(CueBatchFileItem Item, CueScanSegment Segment)>>? _groups;

    public bool TryAdd(
        string virtualPath,
        long fileSizeBytes,
        long lastWriteTicks,
        ReplayGainCacheEntry? validEntry,
        int resultIndex)
    {
        if (!CompositeAudioSourceFactory.Default.TryResolveCueSlice(virtualPath, out var physPath, out var startCue, out var endCue))
            return false;

        _groups ??= new(StringComparer.OrdinalIgnoreCase);
        if (!_groups.TryGetValue(physPath, out var list))
            _groups[physPath] = list = [];

        var item = new CueBatchFileItem(virtualPath, fileSizeBytes, lastWriteTicks, validEntry);
        var segIndex = resultIndex >= 0 ? resultIndex : list.Count;
        list.Add((item, new CueScanSegment(segIndex, virtualPath, startCue, endCue)));
        return true;
    }

    public List<CueBatchWorkItem>? Build(object? albumBatch)
    {
        if (_groups is null || _groups.Count == 0)
            return null;

        var result = new List<CueBatchWorkItem>(_groups.Count);
        foreach (var (physPath, entries) in _groups)
        {
            var segments = new CueScanSegment[entries.Count];
            CueBatchFileItem[]? singleItems = albumBatch is null ? new CueBatchFileItem[entries.Count] : null;
            for (var i = 0; i < entries.Count; i++)
            {
                segments[i] = entries[i].Segment;
                if (singleItems is not null)
                    singleItems[i] = entries[i].Item;
            }

            result.Add(new CueBatchWorkItem(physPath, segments, singleItems, albumBatch));
        }

        return result;
    }
}

/// <summary>
/// 单次顺序打开、零 Seek、低优先级无 LOH 分配的 CUE 分段 EBU R 128 离线扫描器。
/// </summary>
internal static class ReplayGainCueBatchAnalyzer
{
    // Keep both float (16,384 * 4 = 64 KB) and byte (64 KB) pool buffers strictly below the 85 KB LOH threshold.
    private const int DecodeBufferLength = 16_384;
    private const int DecodeByteBufferLength = 65_536;

    public static EbuR128TrackAnalysis?[] AnalyzeSegments(
        IReplayGainAudioDecoder decoder,
        string physicalAudioPath,
        IReadOnlyList<CueScanSegment> segments,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentException.ThrowIfNullOrWhiteSpace(physicalAudioPath);
        ArgumentNullException.ThrowIfNull(segments);

        if (segments.Count == 0)
            return [];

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
                using var stream = directDecoder.OpenStream(physicalAudioPath);
                if (ReplayGainOfflineDecoder.IsDirectIeeeFloat32(stream.WaveFormat))
                    return AnalyzeFromDirectFloatStream(stream, segments, ct);

                return AnalyzeFromSampleProvider(stream.ToSampleProvider(), segments, ct);
            }

            var provider = decoder.Open(physicalAudioPath, out var owner);
            using (owner)
            {
                return AnalyzeFromSampleProvider(provider, segments, ct);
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

    private static EbuR128TrackAnalysis?[] AnalyzeFromDirectFloatStream(
        WaveStream stream,
        IReadOnlyList<CueScanSegment> segments,
        CancellationToken ct)
    {
        var format = stream.WaveFormat;
        var sampleRate = format.SampleRate;
        var channels = format.Channels;
        ValidateFormat(sampleRate, channels);

        var (states, results, hasOpenEnded, maxEndFrame) = PrepareSegments(segments, sampleRate, channels, ct);
        if (states.Length == 0 || (!hasOpenEnded && maxEndFrame <= 0))
            return results;

        var bytesPerFrame = channels * sizeof(float);
        var alignedBytes = Math.Max(bytesPerFrame, (DecodeByteBufferLength / bytesPerFrame) * bytesPerFrame);
        var maxBufferFrames = alignedBytes / bytesPerFrame;
        var buffer = ArrayPool<byte>.Shared.Rent(alignedBytes);
        var active = new List<SegmentState>(Math.Min(states.Length, 4));
        var nextToActivate = 0;
        long currentFrame = 0;

        try
        {
            var carry = 0;
            while (!ct.IsCancellationRequested)
            {
                if (nextToActivate >= states.Length && active.Count == 0)
                    break;

                var bytesToRequest = alignedBytes - carry;
                if (!hasOpenEnded)
                {
                    var remainingFrames = maxEndFrame - currentFrame;
                    if (remainingFrames <= 0)
                        break;

                    var cappedFrames = Math.Min(maxBufferFrames, remainingFrames);
                    var frameLimitedBytes = cappedFrames * bytesPerFrame - carry;
                    bytesToRequest = (int)Math.Min(bytesToRequest, frameLimitedBytes);
                    if (bytesToRequest <= 0)
                        break;
                }

                var read = stream.Read(buffer, carry, bytesToRequest);
                if (read <= 0)
                    break;

                var totalBytes = carry + read;
                var validBytes = (totalBytes / bytesPerFrame) * bytesPerFrame;
                var validFrames = validBytes / bytesPerFrame;
                if (validFrames > 0)
                {
                    var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, validBytes));
                    RouteChunk(samples, currentFrame, validFrames, sampleRate, channels, states, active, ref nextToActivate, results);
                    currentFrame += validFrames;
                }

                carry = totalBytes - validBytes;
                if (carry > 0)
                    Buffer.BlockCopy(buffer, validBytes, buffer, 0, carry);
            }

            if (!ct.IsCancellationRequested)
                FinalizeActiveSegments(active, results);

            return results;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static EbuR128TrackAnalysis?[] AnalyzeFromSampleProvider(
        ISampleProvider provider,
        IReadOnlyList<CueScanSegment> segments,
        CancellationToken ct)
    {
        var sampleRate = provider.WaveFormat.SampleRate;
        var channels = provider.WaveFormat.Channels;
        ValidateFormat(sampleRate, channels);

        var (states, results, hasOpenEnded, maxEndFrame) = PrepareSegments(segments, sampleRate, channels, ct);
        if (states.Length == 0 || (!hasOpenEnded && maxEndFrame <= 0))
            return results;

        var alignedLength = Math.Max(channels, (DecodeBufferLength / channels) * channels);
        var maxBufferFrames = alignedLength / channels;
        var buffer = ArrayPool<float>.Shared.Rent(alignedLength);
        var active = new List<SegmentState>(Math.Min(states.Length, 4));
        var nextToActivate = 0;
        long currentFrame = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (nextToActivate >= states.Length && active.Count == 0)
                    break;

                var samplesToRequest = alignedLength;
                if (!hasOpenEnded)
                {
                    var remainingFrames = maxEndFrame - currentFrame;
                    if (remainingFrames <= 0)
                        break;

                    var cappedFrames = (int)Math.Min(maxBufferFrames, remainingFrames);
                    samplesToRequest = cappedFrames * channels;
                }

                var span = buffer.AsSpan(0, samplesToRequest);
                var read = provider.Read(span);
                if (read <= 0)
                    break;

                var validFrames = read / channels;
                if (validFrames > 0)
                {
                    RouteChunk(span[..(validFrames * channels)], currentFrame, validFrames, sampleRate, channels, states, active, ref nextToActivate, results);
                    currentFrame += validFrames;
                }
            }

            if (!ct.IsCancellationRequested)
                FinalizeActiveSegments(active, results);

            return results;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(buffer);
        }
    }

    private static (SegmentState[] States, EbuR128TrackAnalysis?[] Results, bool HasOpenEnded, long MaxEndFrame) PrepareSegments(
        IReadOnlyList<CueScanSegment> segments,
        int sampleRate,
        int channels,
        CancellationToken ct)
    {
        var results = new EbuR128TrackAnalysis?[segments.Count];
        var states = new List<SegmentState>(segments.Count);
        var hasOpenEnded = false;
        long maxEndFrame = 0;

        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            var startFrame = CompositeAudioSourceFactory.CueFramesToSampleFrames(Math.Max(0L, seg.StartCueFrames), sampleRate);
            long? endFrame = seg.EndCueFrames is long endCue
                ? CompositeAudioSourceFactory.CueFramesToSampleFrames(Math.Max(0L, endCue), sampleRate)
                : null;

            if (endFrame.HasValue && endFrame.Value <= startFrame)
            {
                if (!ct.IsCancellationRequested)
                    results[i] = new EbuR128Analyzer(sampleRate, channels).Complete();
                continue;
            }

            if (endFrame.HasValue)
                maxEndFrame = Math.Max(maxEndFrame, endFrame.Value);
            else
                hasOpenEnded = true;

            states.Add(new SegmentState(i, startFrame, endFrame));
        }

        states.Sort(static (a, b) =>
        {
            var cmp = a.StartFrame.CompareTo(b.StartFrame);
            return cmp != 0 ? cmp : a.ResultSlot.CompareTo(b.ResultSlot);
        });

        return (states.ToArray(), results, hasOpenEnded, maxEndFrame);
    }

    private static void RouteChunk(
        ReadOnlySpan<float> samples,
        long chunkStartFrame,
        int validFrames,
        int sampleRate,
        int channels,
        SegmentState[] states,
        List<SegmentState> active,
        ref int nextToActivate,
        EbuR128TrackAnalysis?[] results)
    {
        var chunkEndFrame = chunkStartFrame + validFrames;

        if (active.Count == 0 && (nextToActivate >= states.Length || chunkEndFrame <= states[nextToActivate].StartFrame))
            return;

        while (nextToActivate < states.Length && states[nextToActivate].StartFrame < chunkEndFrame)
        {
            var candidate = states[nextToActivate++];
            candidate.Analyzer = new EbuR128Analyzer(sampleRate, channels);
            active.Add(candidate);
        }

        for (var i = active.Count - 1; i >= 0; i--)
        {
            var state = active[i];
            var sliceStart = Math.Max(chunkStartFrame, state.StartFrame);
            var sliceEnd = state.EndFrame.HasValue ? Math.Min(chunkEndFrame, state.EndFrame.Value) : chunkEndFrame;

            if (sliceEnd > sliceStart)
            {
                var startSample = (int)(sliceStart - chunkStartFrame) * channels;
                var sampleCount = (int)(sliceEnd - sliceStart) * channels;
                state.Analyzer!.Process(samples.Slice(startSample, sampleCount));
            }

            if (state.EndFrame.HasValue && chunkEndFrame >= state.EndFrame.Value)
            {
                results[state.ResultSlot] = state.Analyzer!.Complete();
                state.Analyzer = null;
                active.RemoveAt(i);
            }
        }
    }

    private static void FinalizeActiveSegments(List<SegmentState> active, EbuR128TrackAnalysis?[] results)
    {
        foreach (var state in active)
        {
            if (state.Analyzer is null)
                continue;

            results[state.ResultSlot] = state.Analyzer.Complete();
            state.Analyzer = null;
        }

        active.Clear();
    }

    private static void ValidateFormat(int sampleRate, int channels)
    {
        if (sampleRate <= 0 || channels <= 0)
            throw new InvalidDataException($"Invalid wave format ({sampleRate} Hz, {channels} ch).");
    }

    private sealed class SegmentState(int resultSlot, long startFrame, long? endFrame)
    {
        public int ResultSlot { get; } = resultSlot;
        public long StartFrame { get; } = startFrame;
        public long? EndFrame { get; } = endFrame;
        public EbuR128Analyzer? Analyzer { get; set; }
    }
}
