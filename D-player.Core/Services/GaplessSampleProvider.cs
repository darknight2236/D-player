using NAudio.Wave;
using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// 链头无锁采样拼接器：将同规格（编码/位深/采样率/声道完全一致）的当前曲与预装载下一曲
/// 在单次 WASAPI 音频回调中零静音帧连续拼接，保持下游 EQ、FFT 与独占 DAC 时钟不断流。
///
/// 并发不变量：
///   - 音频线程 <see cref="Read(Span{float})"/> 全程零锁、零同步 COM/文件释放、稳态零逐帧堆分配；
///   - 每个槽位通过原子 <c>_pinCount</c> 保护并发的 <see cref="TryGetCurrentTime"/> / <see cref="TrySeek"/> / <see cref="Read(Span{float})"/>
///     与退役释放互斥，归零时才释放底层 <see cref="IAudioSource"/>；
///   - <c>_nextSlot</c> 通过 <see cref="Interlocked.Exchange{T}(ref T, T)"/> 独占交接，无双释、无泄漏。
/// </summary>
internal sealed class GaplessSampleProvider : ISampleProvider, IDisposable
{
    private static long s_transitionSeq;

    private readonly int _channels;
    private Action<Track>? _onTransitioned;
    private Action<Track, long, long>? _onSlotTransitioned;

    private GaplessSlot? _activeSlot;
    private GaplessSlot? _nextSlot;
    private Track _lastKnownTrack;
    private int _disposed;

    public GaplessSampleProvider(
        Track initialTrack,
        IAudioSource initialSource,
        Action<Track>? onTransitioned = null,
        long initialTransitionSeq = 0)
    {
        ArgumentNullException.ThrowIfNull(initialTrack);
        ArgumentNullException.ThrowIfNull(initialSource);

        var initialProvider = initialSource.ToSampleProvider();
        WaveFormat = initialProvider.WaveFormat;
        _channels = Math.Max(1, WaveFormat.Channels);
        _onTransitioned = onTransitioned;

        var initialSlot = new GaplessSlot(initialTrack, initialSource, initialProvider, version: 0, initialTransitionSeq);
        _activeSlot = initialSlot;
        _lastKnownTrack = initialSlot.ActualTrack;
    }

    public WaveFormat WaveFormat { get; }

    public Track ActiveTrack => Volatile.Read(ref _lastKnownTrack);

    public static bool IsFormatCompatible(WaveFormat activeFormat, WaveFormat candidateFormat)
    {
        ArgumentNullException.ThrowIfNull(activeFormat);
        ArgumentNullException.ThrowIfNull(candidateFormat);

        return activeFormat.Encoding == candidateFormat.Encoding
            && activeFormat.BitsPerSample == candidateFormat.BitsPerSample
            && activeFormat.SampleRate == candidateFormat.SampleRate
            && activeFormat.Channels == candidateFormat.Channels;
    }

    public void SetTransitionCallback(Action<Track, long, long>? onSlotTransitioned) =>
        Volatile.Write(ref _onSlotTransitioned, onSlotTransitioned);

    /// <summary>
    /// 尝试预装载同规格下一曲。返回 <c>false</c> 表示未接管所有权（已释放或规格不兼容），
    /// 由调用方负责释放 <paramref name="candidateSource"/>；返回 <c>true</c> 表示所有权已移交本拼接器。
    /// </summary>
    public bool TryArmNext(Track candidateTrack, IAudioSource candidateSource, long version = 0)
    {
        ArgumentNullException.ThrowIfNull(candidateTrack);
        ArgumentNullException.ThrowIfNull(candidateSource);

        if (Volatile.Read(ref _disposed) != 0)
            return false;

        var candidateProvider = candidateSource.ToSampleProvider();
        if (!IsFormatCompatible(WaveFormat, candidateProvider.WaveFormat))
            return false;

        var slot = new GaplessSlot(candidateTrack, candidateSource, candidateProvider, version, transitionSeq: 0);
        var replaced = Interlocked.Exchange(ref _nextSlot, slot);
        replaced?.ReleasePin();

        if (Volatile.Read(ref _disposed) != 0)
        {
            Interlocked.Exchange(ref _nextSlot, null)?.ReleasePin();
        }

        return true;
    }

    /// <summary>原子摘下尚未被消费的预备槽位但不立即释放底层资源，供调用方在锁外释放以避免 TOCTOU。</summary>
    public IDisposable? DetachNext() =>
        Interlocked.Exchange(ref _nextSlot, null);

    public void ClearNext() =>
        DetachNext()?.Dispose();

    public TimeSpan TryGetCurrentTime()
    {
        if (!TryAcquireActivePin(out var slot))
            return TimeSpan.Zero;

        try
        {
            return ClampToDuration(slot.Source.CurrentTime, slot.ActualTrack.Duration);
        }
        catch (ObjectDisposedException)
        {
            return TimeSpan.Zero;
        }
        finally
        {
            slot.ReleasePin();
        }
    }

    public (Track Track, TimeSpan Position) SnapshotActiveState()
    {
        var (track, pos, _) = SnapshotActiveStateWithSeq();
        return (track, pos);
    }

    public (Track Track, TimeSpan Position, long TransitionSeq) SnapshotActiveStateWithSeq()
    {
        if (!TryAcquireActivePin(out var slot))
            return (ActiveTrack, TimeSpan.Zero, 0);

        try
        {
            var pos = ClampToDuration(slot.Source.CurrentTime, slot.ActualTrack.Duration);
            return (slot.ActualTrack, pos, slot.TransitionSeq);
        }
        catch (ObjectDisposedException)
        {
            return (slot.ActualTrack, TimeSpan.Zero, slot.TransitionSeq);
        }
        finally
        {
            slot.ReleasePin();
        }
    }

    public TimeSpan TrySeek(TimeSpan position)
    {
        if (!TryAcquireActivePin(out var slot))
            return TimeSpan.Zero;

        try
        {
            var target = ClampToDuration(position, slot.ActualTrack.Duration);
            slot.Source.CurrentTime = target;
            return ClampToDuration(slot.Source.CurrentTime, slot.ActualTrack.Duration);
        }
        catch (ObjectDisposedException)
        {
            return TimeSpan.Zero;
        }
        finally
        {
            slot.ReleasePin();
        }
    }

    public bool IsAtNaturalEnd(TimeSpan tolerance)
    {
        if (!TryAcquireActivePin(out var slot))
            return false;

        try
        {
            return slot.ActualTrack.Duration > TimeSpan.Zero
                && (slot.ActualTrack.Duration - slot.Source.CurrentTime) <= tolerance;
        }
        catch
        {
            return false;
        }
        finally
        {
            slot.ReleasePin();
        }
    }

    public int Read(Span<float> buffer)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return 0;

        int aligned = buffer.Length - (buffer.Length % _channels);
        if (aligned <= 0)
            return 0;

        int totalRead = 0;
        while (totalRead < aligned)
        {
            if (!TryAcquireActivePin(out var active))
                break;

            int read;
            try
            {
                read = active.SampleProvider.Read(buffer.Slice(totalRead, aligned - totalRead));
            }
            finally
            {
                active.ReleasePin();
            }

            if (read > 0)
            {
                totalRead += read;
                continue;
            }

            var next = Interlocked.Exchange(ref _nextSlot, null);
            if (next is null)
                break;

            if (Volatile.Read(ref _disposed) != 0)
            {
                next.ReleasePin();
                break;
            }

            long transitionSeq = Interlocked.Increment(ref s_transitionSeq);
            next.SetTransitionSeq(transitionSeq);

            var retired = Interlocked.Exchange(ref _activeSlot, next);
            if (retired is null)
            {
                Interlocked.Exchange(ref _activeSlot, null)?.ReleasePin();
                break;
            }

            Volatile.Write(ref _lastKnownTrack, next.ActualTrack);

            // 切槽回调在音频线程同步执行，确保 _syncContext.Post 按 FIFO 严格先于后续同线程 OnPlaybackStopped；
            // 仅将可能阻塞的底层 COM 解码器释放卸载到线程池异步执行。
            Volatile.Read(ref _onTransitioned)?.Invoke(next.ActualTrack);
            Volatile.Read(ref _onSlotTransitioned)?.Invoke(next.ActualTrack, next.Version, transitionSeq);
            ThreadPool.UnsafeQueueUserWorkItem(static s => s.ReleasePin(), retired, preferLocal: false);
        }

        return totalRead;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Interlocked.Exchange(ref _nextSlot, null)?.ReleasePin();
        Interlocked.Exchange(ref _activeSlot, null)?.ReleasePin();
    }

    private bool TryAcquireActivePin(out GaplessSlot slot)
    {
        while (Volatile.Read(ref _disposed) == 0)
        {
            var current = Volatile.Read(ref _activeSlot);
            if (current is null)
                break;

            if (current.TryAcquirePin())
            {
                slot = current;
                return true;
            }
        }

        slot = null!;
        return false;
    }

    private static TimeSpan ClampToDuration(TimeSpan pos, TimeSpan total)
    {
        if (pos < TimeSpan.Zero) return TimeSpan.Zero;
        if (total > TimeSpan.Zero && pos > total) return total;
        return pos;
    }

    private sealed class GaplessSlot : IDisposable
    {
        private int _pinCount = 1;

        public GaplessSlot(
            Track track,
            IAudioSource source,
            ISampleProvider sampleProvider,
            long version,
            long transitionSeq)
        {
            ActualTrack = track with
            {
                Duration = source.TotalTime,
                SampleRate = source.WaveFormat.SampleRate
            };
            Source = source;
            SampleProvider = sampleProvider;
            Version = version;
            TransitionSeq = transitionSeq;
        }

        public Track ActualTrack { get; }
        public IAudioSource Source { get; }
        public ISampleProvider SampleProvider { get; }
        public long Version { get; }
        public long TransitionSeq { get; private set; }

        public void SetTransitionSeq(long seq) => TransitionSeq = seq;

        public bool TryAcquirePin()
        {
            while (true)
            {
                int current = Volatile.Read(ref _pinCount);
                if (current <= 0)
                    return false;

                if (Interlocked.CompareExchange(ref _pinCount, current + 1, current) == current)
                    return true;
            }
        }

        public void ReleasePin()
        {
            if (Interlocked.Decrement(ref _pinCount) == 0)
            {
                try { Source.Dispose(); } catch { }
            }
        }

        void IDisposable.Dispose() => ReleasePin();
    }
}
