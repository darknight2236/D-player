using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class NowPlayingIdleCatalogTests
{
    [Fact]
    public void All_ContainsExactFiveOptionsAndLabels()
    {
        var expected = new NowPlayingIdleOption[]
        {
            new(30, "30 秒"),
            new(60, "1 分钟"),
            new(180, "3 分钟"),
            new(300, "5 分钟"),
            new(600, "10 分钟"),
        };

        Assert.Equal(expected, NowPlayingIdleCatalog.All);
        Assert.Equal(180, NowPlayingIdleCatalog.DefaultIdleSeconds);
        Assert.Equal(2.0, NowPlayingIdleCatalog.ActivityJitterThresholdDip);
        Assert.Equal(12.0, NowPlayingIdleCatalog.AutoIdleWakeMoveThresholdDip);
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(60, 60)]
    [InlineData(180, 180)]
    [InlineData(300, 300)]
    [InlineData(600, 600)]
    [InlineData(0, 180)]
    [InlineData(-10, 180)]
    [InlineData(-30, 180)]
    [InlineData(45, 180)]
    [InlineData(999, 180)]
    [InlineData(9999, 180)]
    public void NormalizeSeconds_ValidTiersPassThrough_InvalidFallbackToDefault180(int input, int expected)
    {
        Assert.Equal(expected, NowPlayingIdleCatalog.NormalizeSeconds(input));
    }
}
