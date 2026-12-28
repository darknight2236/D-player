using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DPlayer.Models;

namespace DPlayer.Views.Theming;

/// <summary>
/// 沉浸播放页柔和封面背景缓存（48px 缩略解码 + 两遍 BGRA32 盒式模糊 + 16 项 LRU 缓存）。
/// </summary>
internal static class SoftenedCoverBackdropCache
{
    private const int DecodePixelWidth = 48;
    private const int BlurRadius = 4;
    private const int BlurPasses = 2;
    private const int MaxDecodedPixels = 65536;
    private const int MaxCacheEntries = 16;
    private const int SampleWindowBytes = 32;
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    private static readonly object CacheLock = new();
    private static readonly Dictionary<CacheKey, LinkedListNode<CacheEntry>> CacheMap = new(MaxCacheEntries);
    private static readonly LinkedList<CacheEntry> CacheLru = new();

    internal static ImageSource? GetSoftenedBackdrop(byte[]? albumArtBytes)
    {
        if (albumArtBytes is null || albumArtBytes.Length == 0)
            return null;

        var key = new CacheKey(albumArtBytes.Length, ComputeFnv1aQuickHash(albumArtBytes));

        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(key, out var existingNode))
            {
                MoveToFront(existingNode);
                return existingNode.Value.Image;
            }
        }

        var computed = TryCreateSoftenedBackdrop(albumArtBytes);

        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(key, out var existingNode))
            {
                existingNode.Value = new CacheEntry(key, computed);
                MoveToFront(existingNode);
            }
            else
            {
                var node = CacheLru.AddFirst(new CacheEntry(key, computed));
                CacheMap[key] = node;

                while (CacheLru.Count > MaxCacheEntries && CacheLru.Last is { } evicted)
                {
                    CacheLru.RemoveLast();
                    CacheMap.Remove(evicted.Value.Key);
                }
            }
        }

        return computed;
    }

    private static ImageSource? TryCreateSoftenedBackdrop(byte[] albumArtBytes)
    {
        try
        {
            using var stream = new MemoryStream(albumArtBytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = DecodePixelWidth;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();

            var bgra = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            bgra.Freeze();

            var width = bgra.PixelWidth;
            var height = bgra.PixelHeight;
            if (width <= 0 || height <= 0 || (long)width * height > MaxDecodedPixels)
                return null;

            var stride = checked(width * 4);
            var byteCount = checked(stride * height);
            var src = new byte[byteCount];
            var dst = new byte[byteCount];
            bgra.CopyPixels(src, stride, 0);

            if (!CoverBoxBlurCalculator.TryBlurBgra32(src, width, height, radius: BlurRadius, passes: BlurPasses, dst))
                return null;

            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, dst, stride);
            result.Freeze();
            return result;
        }
        catch
        {
            return null;
        }
    }

    private static ulong ComputeFnv1aQuickHash(byte[] data)
    {
        var hash = FnvOffsetBasis;
        var length = data.Length;

        for (var shift = 0; shift < 32; shift += 8)
            hash = HashByte(hash, (byte)(length >> shift));

        if (length <= SampleWindowBytes * 5)
            return HashSpan(hash, data);

        // 采样首、1/4、中、3/4、尾五段各 32 字节，避免对大封面做全量哈希。
        var maxOffset = length - SampleWindowBytes;
        hash = HashSpan(hash, data.AsSpan(0, SampleWindowBytes));
        hash = HashSpan(hash, data.AsSpan(maxOffset / 4, SampleWindowBytes));
        hash = HashSpan(hash, data.AsSpan(maxOffset / 2, SampleWindowBytes));
        hash = HashSpan(hash, data.AsSpan(maxOffset - maxOffset / 4, SampleWindowBytes));
        return HashSpan(hash, data.AsSpan(maxOffset, SampleWindowBytes));
    }

    private static ulong HashSpan(ulong hash, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
            hash = HashByte(hash, b);
        return hash;
    }

    private static ulong HashByte(ulong hash, byte value) => (hash ^ value) * FnvPrime;

    private static void MoveToFront(LinkedListNode<CacheEntry> node)
    {
        if (node.List == CacheLru && CacheLru.First != node)
        {
            CacheLru.Remove(node);
            CacheLru.AddFirst(node);
        }
    }

    private readonly record struct CacheKey(int Length, ulong QuickHash);

    private readonly record struct CacheEntry(CacheKey Key, ImageSource? Image);
}
