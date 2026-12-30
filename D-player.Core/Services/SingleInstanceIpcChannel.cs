using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace DPlayer.Services;

/// <summary>
/// 单实例跨进程命名管道零反射二进制帧协议（Phase 49）：
/// Frame = uint Magic ("DPLY") + ushort Version (1) + int ArgCount (0..512) + ArgCount × (int Utf8ByteLength + Utf8Bytes)。
/// 任何魔数/版本不匹配、长度越界或截断流均安全返回 false，绝不抛出未捕获异常。
/// </summary>
public static class SingleInstanceWireProtocol
{
    public const uint Magic = 0x44504C59u;
    public const ushort Version = 1;
    public const int MaxFrameBytes = 262_144;
    public const int MaxArgCount = 512;
    public const int MaxSingleArgBytes = 32_768;

    private const int HeaderBytes = sizeof(uint) + sizeof(ushort) + sizeof(int);

    internal static bool TryEncodePayload(IReadOnlyList<string>? args, out byte[] frame)
    {
        frame = [];
        int count = args?.Count ?? 0;
        if (count > MaxArgCount) return false;

        long totalBytes = HeaderBytes;
        int[]? byteLengths = count > 0 ? new int[count] : null;
        for (int i = 0; i < count; i++)
        {
            int len = Encoding.UTF8.GetByteCount(args![i] ?? string.Empty);
            if (len > MaxSingleArgBytes) return false;

            totalBytes += sizeof(int) + len;
            if (totalBytes > MaxFrameBytes) return false;
            byteLengths![i] = len;
        }

        var buffer = new byte[totalBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4, 2), Version);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(6, 4), count);

        int offset = HeaderBytes;
        for (int i = 0; i < count; i++)
        {
            int len = byteLengths![i];
            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset, sizeof(int)), len);
            offset += sizeof(int);
            if (len > 0)
            {
                Encoding.UTF8.GetBytes(args![i]!, buffer.AsSpan(offset, len));
                offset += len;
            }
        }

        frame = buffer;
        return true;
    }

    public static async Task<bool> TryWritePayloadAsync(
        Stream stream, IReadOnlyList<string>? args, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!TryEncodePayload(args, out var frame)) return false;

        try
        {
            await stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or NotSupportedException)
        {
            return false;
        }
    }

    public static async Task<(bool Success, string[] Args)> TryReadPayloadAsync(
        Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            var header = new byte[HeaderBytes];
            if (!await TryReadExactAsync(stream, header, ct).ConfigureAwait(false))
                return (false, []);

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4, 2));
            int argCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(6, 4));
            if (magic != Magic || version != Version || argCount < 0 || argCount > MaxArgCount)
                return (false, []);

            long totalBytesRead = HeaderBytes;
            if (totalBytesRead + ((long)argCount * sizeof(int)) > MaxFrameBytes)
                return (false, []);
            if (argCount == 0)
                return (true, []);

            var result = new string[argCount];
            var lenBuf = new byte[sizeof(int)];
            for (int i = 0; i < argCount; i++)
            {
                if (!await TryReadExactAsync(stream, lenBuf, ct).ConfigureAwait(false))
                    return (false, []);

                int byteLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
                if (byteLen < 0 || byteLen > MaxSingleArgBytes)
                    return (false, []);

                totalBytesRead += sizeof(int) + byteLen;
                if (totalBytesRead > MaxFrameBytes)
                    return (false, []);
                if (byteLen == 0)
                {
                    result[i] = string.Empty;
                    continue;
                }

                var rented = ArrayPool<byte>.Shared.Rent(byteLen);
                try
                {
                    if (!await TryReadExactAsync(stream, rented.AsMemory(0, byteLen), ct).ConfigureAwait(false))
                        return (false, []);
                    result[i] = Encoding.UTF8.GetString(rented, 0, byteLen);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }

            return (true, result);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or NotSupportedException)
        {
            return (false, []);
        }
    }

    private static async Task<bool> TryReadExactAsync(Stream stream, Memory<byte> destination, CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < destination.Length)
        {
            int read = await stream.ReadAsync(destination[totalRead..], ct).ConfigureAwait(false);
            if (read == 0) return false;
            totalRead += read;
        }
        return true;
    }
}

/// <summary>
/// 当前用户隔离的单实例命名管道服务端（Phase 49）：
/// 双并发监听槽防资源管理器多进程并发管忙超时；消费者挂载前缓冲冷启动与早鸟参数包，
/// AttachConsumer 时在调用线程同步按 FIFO 排空并继续投递后续实时连接。
/// </summary>
public sealed class SingleInstancePipeServer : IAsyncDisposable, IDisposable
{
    private const int AcceptLoopCount = 2;
    private const int ClientReadTimeoutMs = 1500;
    private const int SyncDisposeWaitMs = 80;

    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _consumerGate = new();
    private readonly Queue<string[]> _earlyQueue = new();
    private readonly Lock _clientTasksGate = new();
    private readonly HashSet<Task> _clientReadTasks = [];
    private readonly Task[] _acceptLoops;

    private Action<IReadOnlyList<string>>? _consumer;
    private bool _isDraining;
    private int _disposed;

    public SingleInstancePipeServer(string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;

        var initialStreams = new NamedPipeServerStream[AcceptLoopCount];
        try
        {
            for (int i = 0; i < AcceptLoopCount; i++)
                initialStreams[i] = CreateServerStream();
        }
        catch
        {
            foreach (var s in initialStreams) s?.Dispose();
            _cts.Dispose();
            throw;
        }

        _acceptLoops = new Task[AcceptLoopCount];
        for (int i = 0; i < AcceptLoopCount; i++)
        {
            var stream = initialStreams[i];
            _acceptLoops[i] = Task.Run(() => RunAcceptLoopAsync(stream));
        }
    }

    internal int BufferedEarlyCount
    {
        get { lock (_consumerGate) return _earlyQueue.Count; }
    }

    /// <summary>在消费者挂载前将冷启动非空参数包压入早鸟 FIFO 队列；空参或挂载后调用为安全空操作。</summary>
    public void EnqueueInitialArguments(IReadOnlyList<string> args)
    {
        if (args is null || args.Count == 0 || Volatile.Read(ref _disposed) != 0)
            return;

        var copy = CopyArgs(args);
        lock (_consumerGate)
        {
            if (_consumer is not null || Volatile.Read(ref _disposed) != 0)
                return;
            _earlyQueue.Enqueue(copy);
        }
    }

    /// <summary>绑定消费者，并在返回前于调用线程同步按 FIFO 排空全部早鸟缓冲包。</summary>
    public void AttachConsumer(Action<IReadOnlyList<string>> consumer)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        if (Volatile.Read(ref _disposed) != 0) return;

        bool shouldDrain = false;
        lock (_consumerGate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _consumer = consumer;
            if (!_isDraining && _earlyQueue.Count > 0)
            {
                _isDraining = true;
                shouldDrain = true;
            }
        }

        if (shouldDrain)
            DrainQueue(swallowExceptions: false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try { _cts.Cancel(); }
        catch (ObjectDisposedException) { }

        var shutdownTask = WaitAllBackgroundWorkAsync();
        if (shutdownTask.Wait(TimeSpan.FromMilliseconds(SyncDisposeWaitMs)))
            _cts.Dispose();
        else
            _ = shutdownTask.ContinueWith(
                static (_, state) => ((CancellationTokenSource)state!).Dispose(),
                _cts,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try { _cts.Cancel(); }
        catch (ObjectDisposedException) { }

        try { await WaitAllBackgroundWorkAsync().ConfigureAwait(false); }
        finally { _cts.Dispose(); }
    }

    private async Task WaitAllBackgroundWorkAsync()
    {
        try { await Task.WhenAll(_acceptLoops).ConfigureAwait(false); }
        catch { /* Accept loops already isolate expected cancellation/IO errors. */ }

        Task[] remainingClients;
        lock (_clientTasksGate)
            remainingClients = [.. _clientReadTasks];

        if (remainingClients.Length > 0)
        {
            try { await Task.WhenAll(remainingClients).ConfigureAwait(false); }
            catch { /* Client read tasks already isolate expected cancellation/IO errors. */ }
        }
    }

    private NamedPipeServerStream CreateServerStream() => new(
        _pipeName,
        PipeDirection.In,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task RunAcceptLoopAsync(NamedPipeServerStream? initialStream)
    {
        var ct = _cts.Token;
        var current = initialStream;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                current ??= CreateServerStream();
                try
                {
                    await current.WaitForConnectionAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    await DisposeStreamQuietlyAsync(current).ConfigureAwait(false);
                    current = null;
                    break;
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    await DisposeStreamQuietlyAsync(current).ConfigureAwait(false);
                    current = null;
                    continue;
                }

                var connected = current;
                current = null;

                // 在读取和关闭当前连接前先补建下一监听槽，保证并发高峰期内核管道实例不断档。
                if (!ct.IsCancellationRequested)
                {
                    try { current = CreateServerStream(); }
                    catch { current = null; }
                }

                TrackClientReadTask(HandleClientConnectionAsync(connected, ct));
            }
        }
        finally
        {
            if (current is not null)
                await DisposeStreamQuietlyAsync(current).ConfigureAwait(false);
        }
    }

    private void TrackClientReadTask(Task task)
    {
        if (task.IsCompleted) return;
        lock (_clientTasksGate) _clientReadTasks.Add(task);
        _ = RemoveClientReadTaskWhenDoneAsync(task);
    }

    private async Task RemoveClientReadTaskWhenDoneAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch { /* Handled inside HandleClientConnectionAsync. */ }
        finally { lock (_clientTasksGate) _clientReadTasks.Remove(task); }
    }

    private async Task HandleClientConnectionAsync(NamedPipeServerStream pipe, CancellationToken serverCt)
    {
        try
        {
            await using (pipe.ConfigureAwait(false))
            {
                if (serverCt.IsCancellationRequested) return;
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
                readCts.CancelAfter(ClientReadTimeoutMs);

                var (success, args) = await SingleInstanceWireProtocol
                    .TryReadPayloadAsync(pipe, readCts.Token)
                    .ConfigureAwait(false);
                if (success && !serverCt.IsCancellationRequested)
                    DeliverPayload(args);
            }
        }
        catch { /* Malformed or aborted client pipes must never tear down the server. */ }
    }

    private void DeliverPayload(string[] args)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        bool shouldDrain = false;
        lock (_consumerGate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _earlyQueue.Enqueue(args);
            if (_consumer is not null && !_isDraining)
            {
                _isDraining = true;
                shouldDrain = true;
            }
        }

        if (shouldDrain)
            DrainQueue(swallowExceptions: true);
    }

    private void DrainQueue(bool swallowExceptions)
    {
        bool exitedCleanly = false;
        try
        {
            while (true)
            {
                string[] next;
                Action<IReadOnlyList<string>> target;
                lock (_consumerGate)
                {
                    if (_earlyQueue.Count == 0 || _consumer is null || Volatile.Read(ref _disposed) != 0)
                    {
                        _isDraining = false;
                        exitedCleanly = true;
                        return;
                    }
                    next = _earlyQueue.Dequeue();
                    target = _consumer;
                }

                try { target(next); }
                catch when (swallowExceptions) { /* Background IPC isolates consumer exceptions. */ }
            }
        }
        finally
        {
            if (!exitedCleanly)
                lock (_consumerGate) _isDraining = false;
        }
    }

    private static string[] CopyArgs(IReadOnlyList<string> args)
    {
        var copy = new string[args.Count];
        for (int i = 0; i < args.Count; i++)
            copy[i] = args[i] ?? string.Empty;
        return copy;
    }

    private static async ValueTask DisposeStreamQuietlyAsync(NamedPipeServerStream stream)
    {
        try { await stream.DisposeAsync().ConfigureAwait(false); }
        catch { /* Ignore stream disposal errors during shutdown. */ }
    }
}

/// <summary>单实例命名管道客户端（Phase 49）：向当前用户主实例投递命令行参数包。</summary>
public static class SingleInstancePipeClient
{
    public static bool TrySend(string pipeName, IReadOnlyList<string>? args, int timeoutMs = 1200)
    {
        if (string.IsNullOrWhiteSpace(pipeName) || !SingleInstanceWireProtocol.TryEncodePayload(args, out var frame))
            return false;

        int clampedTimeout = Math.Max(1, timeoutMs);
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(clampedTimeout);
            client.Write(frame, 0, frame.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }
    }

    public static async Task<bool> TrySendAsync(
        string pipeName, IReadOnlyList<string>? args, int timeoutMs = 1200, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pipeName) || !SingleInstanceWireProtocol.TryEncodePayload(args, out var frame))
            return false;

        int clampedTimeout = Math.Max(1, timeoutMs);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(clampedTimeout);

            await using var client = new NamedPipeClientStream(
                ".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(clampedTimeout, timeoutCts.Token).ConfigureAwait(false);
            await client.WriteAsync(frame, timeoutCts.Token).ConfigureAwait(false);
            await client.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }
    }
}
