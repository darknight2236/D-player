using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using DPlayer.Services;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class SingleInstanceIpcChannelTests
{
    // ---- SingleInstanceWireProtocol ----

    [Fact]
    public async Task WireProtocol_RoundTripsEmptyArgs()
    {
        var ct = TestContext.Current.CancellationToken;
        using var stream = new MemoryStream();

        var written = await SingleInstanceWireProtocol.TryWritePayloadAsync(stream, [], ct);
        Assert.True(written);

        stream.Position = 0;
        var (ok, args) = await SingleInstanceWireProtocol.TryReadPayloadAsync(stream, ct);
        Assert.True(ok);
        Assert.Empty(args);
    }

    [Fact]
    public async Task WireProtocol_RoundTripsUnicodeCjkAndSpacedPaths()
    {
        var ct = TestContext.Current.CancellationToken;
        string[] expected =
        [
            @"D:\音乐库\周杰伦\2003 叶惠美\01 晴天 (Live).flac",
            @"C:\Users\Alice Smith\Music\Track #2 🎵.mp3",
            string.Empty,
            @"\\NAS\Media\日本語\アルバム.cue",
        ];

        using var stream = new MemoryStream();
        var written = await SingleInstanceWireProtocol.TryWritePayloadAsync(stream, expected, ct);
        Assert.True(written);

        stream.Position = 0;
        var (ok, actual) = await SingleInstanceWireProtocol.TryReadPayloadAsync(stream, ct);
        Assert.True(ok);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task WireProtocol_RejectsTruncatedStream()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1. Truncated header (5 bytes instead of 10)
        using (var shortHeader = new MemoryStream([0x59, 0x4C, 0x50, 0x44, 0x01]))
        {
            var (ok, args) = await SingleInstanceWireProtocol.TryReadPayloadAsync(shortHeader, ct);
            Assert.False(ok);
            Assert.Empty(args);
        }

        // 2. Valid payload truncated mid-string
        using var full = new MemoryStream();
        Assert.True(await SingleInstanceWireProtocol.TryWritePayloadAsync(full, [@"D:\Music\long-song-name.flac"], ct));
        var raw = full.ToArray();
        using (var truncated = new MemoryStream(raw, 0, raw.Length - 5))
        {
            var (ok, args) = await SingleInstanceWireProtocol.TryReadPayloadAsync(truncated, ct);
            Assert.False(ok);
            Assert.Empty(args);
        }
    }

    [Fact]
    public async Task WireProtocol_RejectsWrongMagicOrVersion()
    {
        var ct = TestContext.Current.CancellationToken;

        // Wrong magic
        var badMagic = new byte[10];
        BinaryPrimitives.WriteUInt32LittleEndian(badMagic.AsSpan(0, 4), 0x12345678u);
        BinaryPrimitives.WriteUInt16LittleEndian(badMagic.AsSpan(4, 2), SingleInstanceWireProtocol.Version);
        BinaryPrimitives.WriteInt32LittleEndian(badMagic.AsSpan(6, 4), 0);
        using (var ms = new MemoryStream(badMagic))
        {
            var (ok, _) = await SingleInstanceWireProtocol.TryReadPayloadAsync(ms, ct);
            Assert.False(ok);
        }

        // Wrong version
        var badVersion = new byte[10];
        BinaryPrimitives.WriteUInt32LittleEndian(badVersion.AsSpan(0, 4), SingleInstanceWireProtocol.Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(badVersion.AsSpan(4, 2), 99);
        BinaryPrimitives.WriteInt32LittleEndian(badVersion.AsSpan(6, 4), 0);
        using (var ms = new MemoryStream(badVersion))
        {
            var (ok, _) = await SingleInstanceWireProtocol.TryReadPayloadAsync(ms, ct);
            Assert.False(ok);
        }
    }

    [Fact]
    public async Task WireProtocol_RejectsOverLimitArgCountSingleArgOrTotalFrameBytes()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1. > 512 args
        var tooManyArgs = Enumerable.Range(0, SingleInstanceWireProtocol.MaxArgCount + 1)
            .Select(i => $"a{i}")
            .ToArray();
        using (var ms = new MemoryStream())
        {
            Assert.False(await SingleInstanceWireProtocol.TryWritePayloadAsync(ms, tooManyArgs, ct));
            Assert.Equal(0, ms.Length);
        }

        // Forged header claiming 513 args
        var forgedCount = new byte[10];
        BinaryPrimitives.WriteUInt32LittleEndian(forgedCount.AsSpan(0, 4), SingleInstanceWireProtocol.Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(forgedCount.AsSpan(4, 2), SingleInstanceWireProtocol.Version);
        BinaryPrimitives.WriteInt32LittleEndian(forgedCount.AsSpan(6, 4), SingleInstanceWireProtocol.MaxArgCount + 1);
        using (var ms = new MemoryStream(forgedCount))
        {
            var (ok, _) = await SingleInstanceWireProtocol.TryReadPayloadAsync(ms, ct);
            Assert.False(ok);
        }

        // 2. Single arg > 32,768 bytes
        var oversizedArg = new string('x', SingleInstanceWireProtocol.MaxSingleArgBytes + 1);
        using (var ms = new MemoryStream())
        {
            Assert.False(await SingleInstanceWireProtocol.TryWritePayloadAsync(ms, [oversizedArg], ct));
        }

        // Forged single arg length > 32,768 bytes
        var forgedArgLen = new byte[14];
        BinaryPrimitives.WriteUInt32LittleEndian(forgedArgLen.AsSpan(0, 4), SingleInstanceWireProtocol.Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(forgedArgLen.AsSpan(4, 2), SingleInstanceWireProtocol.Version);
        BinaryPrimitives.WriteInt32LittleEndian(forgedArgLen.AsSpan(6, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(forgedArgLen.AsSpan(10, 4), SingleInstanceWireProtocol.MaxSingleArgBytes + 1);
        using (var ms = new MemoryStream(forgedArgLen))
        {
            var (ok, _) = await SingleInstanceWireProtocol.TryReadPayloadAsync(ms, ct);
            Assert.False(ok);
        }

        // 3. Total frame > 262,144 bytes (10 args * 30,000 bytes = 300,050 bytes)
        var chunk = new string('a', 30_000);
        var oversizedFrameArgs = Enumerable.Repeat(chunk, 10).ToArray();
        using (var ms = new MemoryStream())
        {
            Assert.False(await SingleInstanceWireProtocol.TryWritePayloadAsync(ms, oversizedFrameArgs, ct));
        }

        // Forged stream exceeding 262,144 cumulative bytes
        using (var ms = new MemoryStream())
        {
            var header = new byte[10];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), SingleInstanceWireProtocol.Magic);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), SingleInstanceWireProtocol.Version);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(6, 4), 10);
            ms.Write(header);

            var payloadBytes = Encoding.UTF8.GetBytes(chunk);
            var lenBuf = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(lenBuf, payloadBytes.Length);
            for (int i = 0; i < 10; i++)
            {
                ms.Write(lenBuf);
                ms.Write(payloadBytes);
            }

            ms.Position = 0;
            var (ok, _) = await SingleInstanceWireProtocol.TryReadPayloadAsync(ms, ct);
            Assert.False(ok);
        }
    }

    // ---- SingleInstancePipeServer & SingleInstancePipeClient ----

    [Fact]
    public async Task PipeServer_BuffersEarlyBirdPayloadsAndDrainsSynchronouslyInFifoOrderOnAttachConsumer()
    {
        var ct = TestContext.Current.CancellationToken;
        var pipeName = $"DPlayer.Test.EarlyBird.{Guid.NewGuid():N}";
        using var server = new SingleInstancePipeServer(pipeName);

        // Empty initial args must not enqueue a spurious wake payload.
        server.EnqueueInitialArguments([]);
        // Non-empty cold-start payload is enqueued at head of early-bird queue.
        server.EnqueueInitialArguments([@"D:\Music\00-cold-start.flac"]);

        for (int i = 1; i <= 4; i++)
        {
            var sent = await SingleInstancePipeClient.TrySendAsync(pipeName, [$"D:\\Music\\0{i}-early.mp3"], timeoutMs: 2000, ct: ct);
            Assert.True(sent);

            // Wait for each payload to enter the early-bird buffer before sending the next so concurrent accept loops cannot reorder enqueueing.
            var waitStart = Stopwatch.StartNew();
            while (server.BufferedEarlyCount < 1 + i && waitStart.ElapsedMilliseconds < 2000)
                await Task.Delay(5, ct);
            Assert.Equal(1 + i, server.BufferedEarlyCount);
        }

        var received = new List<string[]>();
        server.AttachConsumer(args => received.Add(args.ToArray()));

        // Contract: AttachConsumer MUST drain all buffered items synchronously on the calling thread before returning.
        Assert.Equal(5, received.Count);
        Assert.Equal(
            [
                @"D:\Music\00-cold-start.flac",
                @"D:\Music\01-early.mp3",
                @"D:\Music\02-early.mp3",
                @"D:\Music\03-early.mp3",
                @"D:\Music\04-early.mp3",
            ],
            received.Select(x => x.Single()).ToArray());

        // Subsequent live payload after AttachConsumer also arrives.
        var liveReceived = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.AttachConsumer(args => liveReceived.TrySetResult(args.ToArray()));
        server.EnqueueInitialArguments([@"D:\Music\ignored-after-attach.mp3"]);

        Assert.True(SingleInstancePipeClient.TrySend(pipeName, [@"D:\Music\05-live.flac"], timeoutMs: 2000));
        var live = await liveReceived.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.Equal([@"D:\Music\05-live.flac"], live);
    }

    [Fact]
    public async Task PipeServer_HandlesEightConcurrentClientSendsWithoutDrops()
    {
        var ct = TestContext.Current.CancellationToken;
        var pipeName = $"DPlayer.Test.Concurrent.{Guid.NewGuid():N}";
        using var server = new SingleInstancePipeServer(pipeName);

        var receivedGate = new object();
        var received = new List<string>();
        var allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        server.AttachConsumer(args =>
        {
            lock (receivedGate)
            {
                received.AddRange(args);
                if (received.Count == 8)
                    allArrived.TrySetResult();
            }
        });

        var sendTasks = Enumerable.Range(0, 8)
            .Select(i => SingleInstancePipeClient.TrySendAsync(pipeName, [$"track-{i}.flac"], timeoutMs: 2500, ct: ct))
            .ToArray();

        var results = await Task.WhenAll(sendTasks);
        Assert.All(results, Assert.True);

        await allArrived.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);

        lock (receivedGate)
        {
            Assert.Equal(8, received.Count);
            Assert.Equal(
                Enumerable.Range(0, 8).Select(i => $"track-{i}.flac").OrderBy(s => s).ToArray(),
                received.OrderBy(s => s).ToArray());
        }
    }

    [Fact]
    public void PipeServer_DisposeTerminatesListenerLoopsCleanlyWithin100Ms()
    {
        // Warm up pipe server type & CancellationToken cancellation path before measuring Dispose latency.
        using (var warmup = new SingleInstancePipeServer($"DPlayer.Test.Warmup.{Guid.NewGuid():N}"))
        {
            warmup.Dispose();
        }

        var pipeName = $"DPlayer.Test.Dispose.{Guid.NewGuid():N}";
        var server = new SingleInstancePipeServer(pipeName);

        var sw = Stopwatch.StartNew();
        server.Dispose();
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds <= 100, $"Expected Dispose() <= 100ms, actual: {sw.ElapsedMilliseconds}ms");

        // Idempotent second Dispose must not throw, and client sends must fail cleanly after shutdown.
        server.Dispose();
        Assert.False(SingleInstancePipeClient.TrySend(pipeName, ["after-dispose.mp3"], timeoutMs: 80));
    }

    [Fact]
    public async Task PipeServer_IgnoresMalformedClientFramesAndContinuesServingValidClients()
    {
        var ct = TestContext.Current.CancellationToken;
        var pipeName = $"DPlayer.Test.Malformed.{Guid.NewGuid():N}";
        await using var server = new SingleInstancePipeServer(pipeName);

        var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.AttachConsumer(args => received.TrySetResult(args.ToArray()));

        // Send a garbage frame directly over the raw pipe.
        await using (var rawClient = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await rawClient.ConnectAsync(2000, ct);
            await rawClient.WriteAsync(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x00 }, ct);
            await rawClient.FlushAsync(ct);
        }

        // Subsequent valid client payload must still arrive cleanly.
        Assert.True(await SingleInstancePipeClient.TrySendAsync(pipeName, [@"D:\Music\valid-after-bad.flac"], timeoutMs: 2000, ct: ct));
        var args = await received.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.Equal([@"D:\Music\valid-after-bad.flac"], args);
    }
}
