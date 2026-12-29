using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace DPlayer.Models;

/// <summary>属性检视窗口顶部摘要胶囊标签。</summary>
public sealed record TrackHeroPill(string Text, bool IsAccent);

/// <summary>属性检视窗口单行键值条目（支持等宽展示、独立复制文本与文件定位目标）。</summary>
public sealed record TrackPropertyRow(
    string Label,
    string Value,
    bool UseMonospace = false,
    string? CopyText = null,
    string? RevealTargetPath = null);

/// <summary>属性检视窗口分组卡片。</summary>
public sealed record TrackPropertySection(
    string Title,
    IReadOnlyList<TrackPropertyRow> Rows);

/// <summary>单曲完整属性与技术参数报告。</summary>
public sealed record TrackPropertiesReport(
    string DialogTitle,
    string TrackPath,
    bool IsCueTrack,
    int? CueTrackNumber,
    string HeroTitle,
    string HeroSubtitle,
    byte[]? CoverArtBytes,
    IReadOnlyList<TrackHeroPill> HeroPills,
    IReadOnlyList<TrackPropertySection> AudioAndFileSections,
    IReadOnlyList<TrackPropertySection> MetadataTagSections);

/// <summary>多曲批量汇总属性报告。</summary>
public sealed record TrackBatchPropertiesReport(
    string DialogTitle,
    int TrackCount,
    IReadOnlyList<string> TrackPaths,
    string HeroTitle,
    string HeroSubtitle,
    byte[]? CoverArtBytes,
    IReadOnlyList<TrackHeroPill> HeroPills,
    TimeSpan TotalDuration,
    int DistinctPhysicalFileCount,
    long TotalPhysicalSizeBytes,
    int ReplayGainCoveredCount,
    string? CommonDirectoryPath,
    IReadOnlyList<TrackPropertySection> SummarySections);

/// <summary>单曲与批量属性检视结果的统一判别联合载体。</summary>
public sealed record TrackInspectionResult(
    bool IsBatch,
    TrackPropertiesReport? Single,
    TrackBatchPropertiesReport? Batch)
{
    public static TrackInspectionResult FromSingle(TrackPropertiesReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new TrackInspectionResult(IsBatch: false, Single: report, Batch: null);
    }

    public static TrackInspectionResult FromBatch(TrackBatchPropertiesReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new TrackInspectionResult(IsBatch: true, Single: null, Batch: report);
    }
}

/// <summary>纯二进制图片头部解析结果（格式名称与像素宽高）。</summary>
public readonly record struct ImageProbeInfo(string FormatName, int? Width, int? Height);

/// <summary>
/// 零 UI / 零 GDI+ 依赖的纯二进制图像头尺寸嗅探器。
/// 支持 PNG、JPEG、WebP（VP8 / VP8L / VP8X）、GIF、BMP；遇到未知或截断输入返回 null，绝不抛异常。
/// </summary>
public static class ImageHeaderProbe
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static ImageProbeInfo? TryProbe(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10)
            return null;

        if (data.StartsWith(PngSignature))
            return TryProbePng(data);

        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return TryProbeJpeg(data);

        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
            return TryProbeWebP(data);

        if (data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8))
            return TryProbeGif(data);

        if (data[0] == (byte)'B' && data[1] == (byte)'M')
            return TryProbeBmp(data);

        return null;
    }

    private static ImageProbeInfo? TryProbePng(ReadOnlySpan<byte> data)
    {
        if (data.Length < 24)
            return null;

        uint chunkLength = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(8, 4));
        if (chunkLength < 8 || !data.Slice(12, 4).SequenceEqual("IHDR"u8))
            return null;

        uint width = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
            return null;

        return new ImageProbeInfo("PNG", (int)width, (int)height);
    }

    private static ImageProbeInfo? TryProbeJpeg(ReadOnlySpan<byte> data)
    {
        int offset = 2;
        while (offset < data.Length)
        {
            if (data[offset] != 0xFF)
                return null;

            // JPEG 允许任意数量 0xFF 填充字节紧邻段标记前
            while (offset < data.Length && data[offset] == 0xFF)
                offset++;

            if (offset >= data.Length)
                return null;

            byte marker = data[offset++];

            // EOI / SOS / 非法零填充：不再继续向熵编码流内扫描
            if (marker is 0x00 or 0xD9 or 0xDA)
                return null;

            // 无长度字段的独立标记（SOI、TEM、RST0..RST7）
            if (marker == 0xD8 || marker == 0x01 || marker is >= 0xD0 and <= 0xD7)
                continue;

            if (offset + 2 > data.Length)
                return null;

            ushort segmentLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
            if (segmentLength < 2)
                return null;

            if (IsJpegSofMarker(marker))
            {
                if (segmentLength < 7 || offset + 7 > data.Length)
                    return null;

                ushort height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 3, 2));
                ushort width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 5, 2));
                if (width == 0 || height == 0)
                    return null;

                return new ImageProbeInfo("JPEG", width, height);
            }

            if (offset + segmentLength > data.Length)
                return null;

            offset += segmentLength;
        }

        return null;
    }

    private static bool IsJpegSofMarker(byte marker)
        => marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);

    private static ImageProbeInfo? TryProbeWebP(ReadOnlySpan<byte> data)
    {
        if (data.Length < 25)
            return null;

        var chunkType = data.Slice(12, 4);
        uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4));

        if (chunkType.SequenceEqual("VP8 "u8))
        {
            if (data.Length < 30 || chunkSize < 10)
                return null;

            // VP8 关键帧 bit 0 == 0 且紧跟 3 字节起始码 9D 01 2A
            if ((data[20] & 0x01) != 0 || data[23] != 0x9D || data[24] != 0x01 || data[25] != 0x2A)
                return null;

            int width = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(26, 2)) & 0x3FFF;
            int height = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(28, 2)) & 0x3FFF;
            if (width <= 0 || height <= 0)
                return null;

            return new ImageProbeInfo("WebP", width, height);
        }

        if (chunkType.SequenceEqual("VP8L"u8))
        {
            if (data.Length < 25 || chunkSize < 5 || data[20] != 0x2F)
                return null;

            uint packed = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(21, 4));
            int width = (int)(packed & 0x3FFF) + 1;
            int height = (int)((packed >> 14) & 0x3FFF) + 1;
            return new ImageProbeInfo("WebP", width, height);
        }

        if (chunkType.SequenceEqual("VP8X"u8))
        {
            if (data.Length < 30 || chunkSize < 10)
                return null;

            int width = (data[24] | (data[25] << 8) | (data[26] << 16)) + 1;
            int height = (data[27] | (data[28] << 8) | (data[29] << 16)) + 1;
            return new ImageProbeInfo("WebP", width, height);
        }

        return null;
    }

    private static ImageProbeInfo? TryProbeGif(ReadOnlySpan<byte> data)
    {
        ushort width = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(6, 2));
        ushort height = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(8, 2));
        if (width == 0 || height == 0)
            return null;

        return new ImageProbeInfo("GIF", width, height);
    }

    private static ImageProbeInfo? TryProbeBmp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 22)
            return null;

        uint dibHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(14, 4));
        if (dibHeaderSize == 12)
        {
            ushort coreWidth = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(18, 2));
            ushort coreHeight = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(20, 2));
            if (coreWidth == 0 || coreHeight == 0)
                return null;

            return new ImageProbeInfo("BMP", coreWidth, coreHeight);
        }

        if (dibHeaderSize < 40 || data.Length < 26)
            return null;

        int width = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(18, 4));
        int rawHeight = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(22, 4));
        if (width <= 0 || rawHeight == 0 || rawHeight == int.MinValue)
            return null;

        int height = rawHeight < 0 ? -rawHeight : rawHeight;
        return new ImageProbeInfo("BMP", width, height);
    }
}

/// <summary>曲目属性摘要纯文本导出与字节大小统一格式化器。</summary>
public static class TrackPropertiesSummaryFormatter
{
    private const double OneKiB = 1024d;
    private const double OneMiB = 1024d * 1024d;
    private const double OneGiB = 1024d * 1024d * 1024d;
    private const string EmptyPlaceholder = "—";

    public static string Format(TrackInspectionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var sb = new StringBuilder();
        if (result.IsBatch)
        {
            if (result.Batch is null)
                return string.Empty;

            AppendHeroHeader(sb, result.Batch.HeroTitle, result.Batch.HeroSubtitle, result.Batch.HeroPills);
            AppendSections(sb, result.Batch.SummarySections, skipPlaceholderRows: false);
        }
        else
        {
            if (result.Single is null)
                return string.Empty;

            AppendHeroHeader(sb, result.Single.HeroTitle, result.Single.HeroSubtitle, result.Single.HeroPills);
            AppendSections(sb, result.Single.AudioAndFileSections, skipPlaceholderRows: false);
            AppendSections(sb, result.Single.MetadataTagSections, skipPlaceholderRows: true);
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatFileSize(long bytes, bool includeExactBytes = true)
    {
        long safeBytes = Math.Max(0L, bytes);
        string exact = safeBytes.ToString("N0", CultureInfo.InvariantCulture);

        string primary = safeBytes switch
        {
            >= 1024L * 1024L * 1024L => $"{(safeBytes / OneGiB).ToString("F2", CultureInfo.InvariantCulture)} GB",
            >= 1024L * 1024L => $"{(safeBytes / OneMiB).ToString("F2", CultureInfo.InvariantCulture)} MB",
            >= 1024L => $"{(safeBytes / OneKiB).ToString("F2", CultureInfo.InvariantCulture)} KB",
            _ => $"{exact} B",
        };

        return includeExactBytes ? $"{primary} ({exact} 字节)" : primary;
    }

    private static void AppendHeroHeader(
        StringBuilder sb,
        string heroTitle,
        string heroSubtitle,
        IReadOnlyList<TrackHeroPill> heroPills)
    {
        if (!string.IsNullOrWhiteSpace(heroTitle))
            sb.AppendLine(heroTitle.Trim());

        if (!string.IsNullOrWhiteSpace(heroSubtitle))
            sb.AppendLine(heroSubtitle.Trim());

        if (heroPills is { Count: > 0 })
        {
            var joinedPills = string.Join(
                " · ",
                heroPills.Where(p => !string.IsNullOrWhiteSpace(p.Text)).Select(p => p.Text.Trim()));
            if (!string.IsNullOrEmpty(joinedPills))
                sb.AppendLine(joinedPills);
        }
    }

    private static void AppendSections(
        StringBuilder sb,
        IReadOnlyList<TrackPropertySection> sections,
        bool skipPlaceholderRows)
    {
        if (sections is not { Count: > 0 })
            return;

        foreach (var section in sections)
        {
            if (section.Rows is not { Count: > 0 })
                continue;

            var rowsToRender = skipPlaceholderRows
                ? section.Rows.Where(r => !IsPlaceholderValue(r.Value)).ToArray()
                : section.Rows;

            if (rowsToRender.Count == 0)
                continue;

            if (sb.Length > 0)
                sb.AppendLine();

            sb.Append('[').Append(section.Title).AppendLine("]");
            foreach (var row in rowsToRender)
            {
                sb.Append(row.Label).Append(": ").AppendLine(row.Value);
            }
        }
    }

    private static bool IsPlaceholderValue(string? value)
        => string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), EmptyPlaceholder, StringComparison.Ordinal);
}
