using System.Buffers.Binary;

namespace DPlayer.Services.Audio;

/// <summary>
/// RFC 3533 Ogg container page scanner and packet assembler for a single logical bitstream.
/// </summary>
internal sealed class OggContainerReader : IDisposable
{
    private const int HeaderSize = 27;
    private const int MaxPageSize = 27 + 255 + (255 * 255); // 65,307 bytes
    private const uint PageHeaderSignature = 0x5367674Fu; // "OggS" LE

    private readonly FileStream _stream;
    private readonly uint _logicalSerial;
    private readonly Queue<OggPacket> _packetQueue = new();
    private readonly List<byte> _assembly = new();
    private readonly byte[] _headerBuf = new byte[HeaderSize];
    private readonly byte[] _lacingBuf = new byte[255];

    private long _firstAudioPageOffset;
    private long _currentPageStartOffset;
    private bool _eof;
    private bool _disposed;

    public OggContainerReader(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!TryReadInitialSerial(out _logicalSerial))
                throw new InvalidDataException($"Invalid Ogg container: missing OggS header in '{path}'.");

            FinalGranulePosition = FindFinalGranulePosition();
            _stream.Position = 0;
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    public long FinalGranulePosition { get; }

    public void MarkAudioStart()
        => _firstAudioPageOffset = _packetQueue.Count == 0 ? _stream.Position : _currentPageStartOffset;

    public bool TryReadNextPacket(out byte[] packet, out long pageGranule, out bool isEndOfStream)
    {
        while (true)
        {
            if (_packetQueue.Count > 0)
            {
                var next = _packetQueue.Dequeue();
                packet = next.Data;
                pageGranule = next.GranulePosition;
                isEndOfStream = next.IsEndOfStream;
                return true;
            }

            if (_eof || !TryReadNextLogicalPage())
            {
                packet = [];
                pageGranule = -1;
                isEndOfStream = true;
                return false;
            }
        }
    }

    /// <summary>
    /// Binary-searches audio pages for the last cleanly terminated page with granule &lt;= targetGranule,
    /// positions immediately after that page, and returns its exact granule position.
    /// </summary>
    public long SeekToGranule(long targetGranule)
    {
        _packetQueue.Clear();
        _assembly.Clear();
        _eof = false;

        if (targetGranule <= 0 || _stream.Length <= _firstAudioPageOffset)
        {
            _stream.Position = _firstAudioPageOffset;
            return 0L;
        }

        long lo = _firstAudioPageOffset;
        long hi = _stream.Length;
        long bestOffset = _firstAudioPageOffset;
        long bestGranule = 0L;

        while (hi - lo > 65536)
        {
            long oldLo = lo;
            long oldHi = hi;
            long mid = lo + (hi - lo) / 2;

            if (!TryScanFirstCleanPage(mid, _stream.Length, out var pageStart, out var pageEnd, out var pageGranule)
                || pageStart >= hi)
            {
                hi = mid;
            }
            else if (pageGranule <= targetGranule)
            {
                bestOffset = pageEnd;
                bestGranule = pageGranule;
                lo = pageEnd;
            }
            else
            {
                hi = mid;
            }

            if (lo == oldLo && hi == oldHi)
                break;
        }

        long scanPos = bestOffset;
        while (TryScanFirstCleanPage(scanPos, _stream.Length, out _, out var pageEnd, out var pageGranule))
        {
            if (pageGranule > targetGranule)
                break;

            bestOffset = pageEnd;
            bestGranule = pageGranule;
            scanPos = pageEnd;
        }

        _stream.Position = bestOffset;
        return bestGranule;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stream.Dispose();
    }

    private bool TryReadInitialSerial(out uint serial)
    {
        serial = 0;
        _stream.Position = 0;
        if (!TryReadExact(_headerBuf)) return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(_headerBuf) != PageHeaderSignature) return false;
        if (_headerBuf[4] != 0) return false;
        serial = BinaryPrimitives.ReadUInt32LittleEndian(_headerBuf.AsSpan(14, 4));
        return true;
    }

    private bool TryReadNextLogicalPage()
    {
        while (true)
        {
            _currentPageStartOffset = _stream.Position;
            if (!TryReadExact(_headerBuf))
            {
                _eof = true;
                return false;
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(_headerBuf) != PageHeaderSignature || _headerBuf[4] != 0)
            {
                _eof = true;
                return false;
            }

            byte headerType = _headerBuf[5];
            long granule = BinaryPrimitives.ReadInt64LittleEndian(_headerBuf.AsSpan(6, 8));
            uint serial = BinaryPrimitives.ReadUInt32LittleEndian(_headerBuf.AsSpan(14, 4));
            int segments = _headerBuf[26];

            if (!TryReadExact(_lacingBuf.AsSpan(0, segments)))
            {
                _eof = true;
                return false;
            }

            int payloadLength = 0;
            for (int i = 0; i < segments; i++)
                payloadLength += _lacingBuf[i];

            if (serial != _logicalSerial)
            {
                if (_stream.Position + payloadLength > _stream.Length)
                {
                    _eof = true;
                    return false;
                }
                _stream.Seek(payloadLength, SeekOrigin.Current);
                continue;
            }

            var payload = new byte[payloadLength];
            if (!TryReadExact(payload))
            {
                _eof = true;
                return false;
            }

            int lastTerminator = -1;
            for (int i = 0; i < segments; i++)
            {
                if (_lacingBuf[i] < 255)
                    lastTerminator = i;
            }

            bool isEos = (headerType & 0x04) != 0;
            int offset = 0;
            for (int i = 0; i < segments; i++)
            {
                int segLen = _lacingBuf[i];
                if (segLen > 0)
                {
                    for (int b = 0; b < segLen; b++)
                        _assembly.Add(payload[offset + b]);
                    offset += segLen;
                }

                if (segLen < 255)
                {
                    var packetBytes = _assembly.ToArray();
                    _assembly.Clear();
                    bool lastComplete = i == lastTerminator;
                    _packetQueue.Enqueue(new OggPacket(
                        packetBytes,
                        lastComplete ? granule : -1L,
                        lastComplete && isEos));
                }
            }

            return true;
        }
    }

    private long FindFinalGranulePosition()
    {
        long fileLength = _stream.Length;
        if (fileLength < HeaderSize) return 0L;

        long windowEnd = fileLength;
        var window = new byte[MaxPageSize * 2];

        while (windowEnd > 0)
        {
            long windowStart = Math.Max(0L, windowEnd - window.Length);
            int toRead = (int)(windowEnd - windowStart);
            _stream.Position = windowStart;
            if (!TryReadExact(window.AsSpan(0, toRead)))
                break;

            var span = window.AsSpan(0, toRead);
            for (int i = toRead - HeaderSize; i >= 0; i--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(span[i..]) != PageHeaderSignature)
                    continue;

                if (span[i + 4] != 0) continue;
                uint serial = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(i + 14, 4));
                if (serial != _logicalSerial) continue;

                int segments = span[i + 26];
                if (i + HeaderSize + segments > toRead) continue;

                int payloadLength = 0;
                for (int s = 0; s < segments; s++)
                    payloadLength += span[i + HeaderSize + s];

                int pageLength = HeaderSize + segments + payloadLength;
                if (i + pageLength > toRead) continue;

                if (!VerifyPageCrc(span.Slice(i, pageLength)))
                    continue;

                long granule = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(i + 6, 8));
                if (granule >= 0)
                    return granule;
            }

            if (windowStart == 0) break;
            windowEnd = Math.Min(fileLength, windowStart + MaxPageSize);
        }

        return 0L;
    }

    private bool TryScanFirstCleanPage(
        long startOffset,
        long limitOffset,
        out long pageStart,
        out long pageEnd,
        out long granule)
    {
        pageStart = 0;
        pageEnd = 0;
        granule = 0;

        long pos = Math.Max(_firstAudioPageOffset, startOffset);
        var buf = new byte[Math.Min(MaxPageSize, 65536)];

        while (pos < limitOffset - HeaderSize)
        {
            _stream.Position = pos;
            int toRead = (int)Math.Min(buf.Length, _stream.Length - pos);
            int read = _stream.Read(buf, 0, toRead);
            if (read < HeaderSize) return false;

            bool jumped = false;
            int searchLimit = Math.Min(read - HeaderSize, (int)Math.Max(0L, limitOffset - pos - HeaderSize));
            for (int i = 0; i <= searchLimit; i++)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i, 4)) != PageHeaderSignature)
                    continue;

                long candidateStart = pos + i;
                if (!TryReadAndValidatePage(candidateStart, out long candidateEnd, out uint serial, out long g, out bool clean))
                    continue;

                if (serial == _logicalSerial && g >= 0 && clean)
                {
                    pageStart = candidateStart;
                    pageEnd = candidateEnd;
                    granule = g;
                    return true;
                }

                pos = candidateEnd;
                jumped = true;
                break;
            }

            if (!jumped)
                pos += Math.Max(1, read - HeaderSize + 1);
        }

        return false;
    }

    private bool TryReadAndValidatePage(
        long pageStartOffset,
        out long pageEndOffset,
        out uint serial,
        out long granule,
        out bool endedCleanly)
    {
        pageEndOffset = 0;
        serial = 0;
        granule = -1;
        endedCleanly = false;

        if (pageStartOffset + HeaderSize > _stream.Length) return false;
        _stream.Position = pageStartOffset;
        if (!TryReadExact(_headerBuf)) return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(_headerBuf) != PageHeaderSignature || _headerBuf[4] != 0)
            return false;

        granule = BinaryPrimitives.ReadInt64LittleEndian(_headerBuf.AsSpan(6, 8));
        serial = BinaryPrimitives.ReadUInt32LittleEndian(_headerBuf.AsSpan(14, 4));
        int segments = _headerBuf[26];
        if (!TryReadExact(_lacingBuf.AsSpan(0, segments))) return false;

        int payloadLength = 0;
        for (int i = 0; i < segments; i++)
            payloadLength += _lacingBuf[i];

        int pageLength = HeaderSize + segments + payloadLength;
        if (pageStartOffset + pageLength > _stream.Length) return false;

        var fullPage = new byte[pageLength];
        _stream.Position = pageStartOffset;
        if (!TryReadExact(fullPage)) return false;
        if (!VerifyPageCrc(fullPage)) return false;

        pageEndOffset = pageStartOffset + pageLength;
        endedCleanly = segments > 0 && _lacingBuf[segments - 1] < 255;
        return true;
    }

    private bool TryReadExact(Span<byte> destination)
    {
        int total = 0;
        while (total < destination.Length)
        {
            int read = _stream.Read(destination[total..]);
            if (read <= 0) return false;
            total += read;
        }
        return true;
    }

    private static bool VerifyPageCrc(ReadOnlySpan<byte> page)
    {
        uint expected = BinaryPrimitives.ReadUInt32LittleEndian(page.Slice(22, 4));
        uint crc = 0;
        for (int i = 0; i < page.Length; i++)
        {
            byte b = i is >= 22 and < 26 ? (byte)0 : page[i];
            crc ^= (uint)b << 24;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x80000000u) != 0 ? (crc << 1) ^ 0x04C11DB7u : crc << 1;
        }
        return crc == expected;
    }

    private readonly record struct OggPacket(byte[] Data, long GranulePosition, bool IsEndOfStream);
}
