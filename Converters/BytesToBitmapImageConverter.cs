using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace DPlayer.Converters;

/// <summary>
/// byte[] → 已 Freeze 的 BitmapImage。
/// 支持 ConverterParameter 传入目标逻辑宽度（按 ×2 并向上对齐至 4px 分档设置 DecodePixelWidth），
/// 并以 ConditionalWeakTable 按 byte[] 引用 + 分档宽度缓存已冻结结果，源 byte[] 回收时自动释放。
/// CacheOption.OnLoad 让 BitmapImage 在 EndInit 前完全读完字节流。
/// 仅 OneWay; ConvertBack 抛 NotSupportedException。
/// </summary>
public sealed class BytesToBitmapImageConverter : IValueConverter
{
    private static readonly ConditionalWeakTable<byte[], ConcurrentDictionary<int, BitmapImage>> Cache = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] bytes || bytes.Length == 0)
            return null;

        int decodeWidth = ResolveDecodePixelWidth(parameter);
        var byWidth = Cache.GetValue(bytes, static _ => new ConcurrentDictionary<int, BitmapImage>());
        if (byWidth.TryGetValue(decodeWidth, out var cached))
            return cached;

        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0)
                bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return byWidth.GetOrAdd(decodeWidth, bmp);
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("BytesToBitmapImageConverter is OneWay.");

    internal static int ResolveDecodePixelWidth(object? parameter)
    {
        double logicalWidth = parameter switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 0,
        };

        if (!(logicalWidth > 0) || !double.IsFinite(logicalWidth))
            return 0;

        int scaled = (int)Math.Ceiling(logicalWidth * 2.0);
        return Math.Max(4, ((scaled + 3) / 4) * 4);
    }
}
