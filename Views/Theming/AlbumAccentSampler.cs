using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DPlayer.Models;

namespace DPlayer.Views.Theming;

/// <summary>
/// 从专辑封面缩略字节提取低扰动氛围光渐变画刷（24px 解码 + 32 项 LRU 缓存）。
/// 解码失败、无封面或主色不明确时安全回落当前主题的 <c>DefaultAmbientGlowBrush</c>。
/// </summary>
internal static class AlbumAccentSampler
{
    private const int DecodePixelWidth = 24;
    private const int MaxDecodedPixels = 65536;
    private const int MaxCacheEntries = 32;
    private const int SampleWindowBytes = 32;

    private static readonly object CacheLock = new();
    private static readonly Dictionary<CacheKey, LinkedListNode<CacheEntry>> CacheMap = new(MaxCacheEntries);
    private static readonly LinkedList<CacheEntry> CacheLru = new();

    /// <summary>
    /// 获取与当前封面及主题匹配的冻结 <see cref="RadialGradientBrush"/>；无有效主色时返回默认氛围画刷。
    /// </summary>
    internal static Brush GetAmbientGlowBrush(byte[]? albumArtBytes, bool isDarkTheme)
    {
        if (albumArtBytes is null || albumArtBytes.Length == 0)
            return GetFallbackBrush();

        var key = new CacheKey(albumArtBytes.Length, ComputeQuickHash(albumArtBytes), isDarkTheme);

        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(key, out var existingNode))
            {
                MoveToFront(existingNode);
                return existingNode.Value.Brush ?? GetFallbackBrush();
            }
        }

        var computed = TryCreateAmbientGlowBrush(albumArtBytes, isDarkTheme);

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

        return computed ?? GetFallbackBrush();
    }

    private static Brush? TryCreateAmbientGlowBrush(byte[] albumArtBytes, bool isDarkTheme)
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

            var stride = width * 4;
            var pixels = new byte[stride * height];
            bgra.CopyPixels(pixels, stride, 0);

            if (AlbumAccentColorCalculator.Calculate(pixels, width, height, isDarkTheme) is not { } accent)
                return null;

            var startColor = Color.FromArgb(accent.A, accent.R, accent.G, accent.B);
            var endColor = Color.FromArgb(0, accent.R, accent.G, accent.B);
            var brush = new RadialGradientBrush(startColor, endColor)
            {
                Center = new Point(0.5, 0.12),
                GradientOrigin = new Point(0.5, 0.12),
                RadiusX = 0.95,
                RadiusY = 0.55,
            };
            brush.Freeze();
            return brush;
        }
        catch
        {
            return null;
        }
    }

    private static Brush GetFallbackBrush() =>
        Application.Current?.TryFindResource("DefaultAmbientGlowBrush") as Brush ?? Brushes.Transparent;

    private static int ComputeQuickHash(byte[] data)
    {
        var hash = new HashCode();
        var length = data.Length;
        hash.Add(length);

        if (length <= SampleWindowBytes * 5)
        {
            hash.AddBytes(data);
            return hash.ToHashCode();
        }

        // 采样首、1/4、中、3/4、尾五段各 32 字节，避免对大封面做全量哈希。
        var maxOffset = length - SampleWindowBytes;
        hash.AddBytes(data.AsSpan(0, SampleWindowBytes));
        hash.AddBytes(data.AsSpan(maxOffset / 4, SampleWindowBytes));
        hash.AddBytes(data.AsSpan(maxOffset / 2, SampleWindowBytes));
        hash.AddBytes(data.AsSpan((maxOffset * 3) / 4, SampleWindowBytes));
        hash.AddBytes(data.AsSpan(maxOffset, SampleWindowBytes));
        return hash.ToHashCode();
    }

    private static void MoveToFront(LinkedListNode<CacheEntry> node)
    {
        if (node.List == CacheLru && CacheLru.First != node)
        {
            CacheLru.Remove(node);
            CacheLru.AddFirst(node);
        }
    }

    private readonly record struct CacheKey(int Length, int QuickHash, bool IsDarkTheme);

    private readonly record struct CacheEntry(CacheKey Key, Brush? Brush);
}
