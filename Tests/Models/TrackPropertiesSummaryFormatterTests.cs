using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class TrackPropertiesSummaryFormatterTests
{
    [Fact]
    public void Format_SingleTrackReport_RendersHeroSectionsAndSkipsPlaceholderTagRows()
    {
        var single = new TrackPropertiesReport(
            DialogTitle: "曲目属性 — 晴る",
            TrackPath: @"D:\Music\晴る.flac",
            IsCueTrack: false,
            CueTrackNumber: null,
            HeroTitle: "晴る",
            HeroSubtitle: "ヨルシカ · 晴る - Single",
            CoverArtBytes: null,
            HeroPills:
            [
                new TrackHeroPill("FLAC", IsAccent: true),
                new TrackHeroPill("96.0 kHz / 24-bit", IsAccent: false),
                new TrackHeroPill("立体声", IsAccent: false),
            ],
            AudioAndFileSections:
            [
                new TrackPropertySection(
                    "音频流与编码",
                    [
                        new TrackPropertyRow("编码格式", "FLAC"),
                        new TrackPropertyRow("时长", "04:31"),
                    ]),
                new TrackPropertySection(
                    "文件与定位",
                    [
                        new TrackPropertyRow("文件路径", @"D:\Music\晴る.flac", UseMonospace: true),
                    ]),
            ],
            MetadataTagSections:
            [
                new TrackPropertySection(
                    "核心标签",
                    [
                        new TrackPropertyRow("标题", "晴る"),
                        new TrackPropertyRow("艺术家", "ヨルシカ"),
                        new TrackPropertyRow("备注", "—"),
                    ]),
                new TrackPropertySection(
                    "创作与制作",
                    [
                        new TrackPropertyRow("作曲", "—"),
                        new TrackPropertyRow("作词", "—"),
                    ]),
            ]);

        var formatted = TrackPropertiesSummaryFormatter.Format(TrackInspectionResult.FromSingle(single));

        Assert.Contains("晴る", formatted, StringComparison.Ordinal);
        Assert.Contains("ヨルシカ · 晴る - Single", formatted, StringComparison.Ordinal);
        Assert.Contains("FLAC · 96.0 kHz / 24-bit · 立体声", formatted, StringComparison.Ordinal);
        Assert.Contains("[音频流与编码]", formatted, StringComparison.Ordinal);
        Assert.Contains("编码格式: FLAC", formatted, StringComparison.Ordinal);
        Assert.Contains("[文件与定位]", formatted, StringComparison.Ordinal);
        Assert.Contains("[核心标签]", formatted, StringComparison.Ordinal);
        Assert.Contains("标题: 晴る", formatted, StringComparison.Ordinal);
        Assert.Contains("艺术家: ヨルシカ", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("备注:", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("作曲:", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("[创作与制作]", formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_BatchReport_RendersHeroPillsAndSummarySectionsCleanly()
    {
        var batch = new TrackBatchPropertiesReport(
            DialogTitle: "已选 3 首曲目属性",
            TrackCount: 3,
            TrackPaths: [@"D:\Music\01.flac", @"D:\Music\02.flac", @"D:\Music\03.flac"],
            HeroTitle: "已选 3 首曲目",
            HeroSubtitle: "ヨルシカ · 幻燈",
            CoverArtBytes: null,
            HeroPills:
            [
                new TrackHeroPill("3 首曲目", IsAccent: true),
                new TrackHeroPill("总时长 12:45", IsAccent: false),
            ],
            TotalDuration: TimeSpan.FromSeconds(765),
            DistinctPhysicalFileCount: 3,
            TotalPhysicalSizeBytes: 36_175_872,
            ReplayGainCoveredCount: 3,
            CommonDirectoryPath: @"D:\Music",
            SummarySections:
            [
                new TrackPropertySection(
                    "批量汇总",
                    [
                        new TrackPropertyRow("选中曲目", "3 首"),
                        new TrackPropertyRow("总大小", TrackPropertiesSummaryFormatter.FormatFileSize(36_175_872)),
                    ]),
            ]);

        var formatted = TrackPropertiesSummaryFormatter.Format(TrackInspectionResult.FromBatch(batch));

        Assert.Contains("已选 3 首曲目", formatted, StringComparison.Ordinal);
        Assert.Contains("3 首曲目 · 总时长 12:45", formatted, StringComparison.Ordinal);
        Assert.Contains("[批量汇总]", formatted, StringComparison.Ordinal);
        Assert.Contains("选中曲目: 3 首", formatted, StringComparison.Ordinal);
        Assert.Contains("34.50 MB (36,175,872 字节)", formatted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(512L, true, "512 B (512 字节)")]
    [InlineData(512L, false, "512 B")]
    [InlineData(1024L, true, "1.00 KB (1,024 字节)")]
    [InlineData(256_000L, false, "250.00 KB")]
    [InlineData(36_175_872L, true, "34.50 MB (36,175,872 字节)")]
    [InlineData(1_610_612_736L, true, "1.50 GB (1,610,612,736 字节)")]
    [InlineData(1_610_612_736L, false, "1.50 GB")]
    public void FormatFileSize_FormatsBase1024UnitsWithInvariantCulture(
        long bytes,
        bool includeExactBytes,
        string expected)
    {
        var actual = TrackPropertiesSummaryFormatter.FormatFileSize(bytes, includeExactBytes);
        Assert.Equal(expected, actual);
    }
}
