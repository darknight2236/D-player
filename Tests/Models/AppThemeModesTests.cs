using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class AppThemeModesTests
{
    [Theory]
    [InlineData("Dark", AppThemeMode.Dark)]
    [InlineData("dark", AppThemeMode.Dark)]
    [InlineData(" dark ", AppThemeMode.Dark)]
    [InlineData("Light", AppThemeMode.Light)]
    [InlineData("LIGHT", AppThemeMode.Light)]
    [InlineData(" light ", AppThemeMode.Light)]
    [InlineData("System", AppThemeMode.System)]
    [InlineData("system", AppThemeMode.System)]
    [InlineData(" SYSTEM ", AppThemeMode.System)]
    [InlineData(null, AppThemeMode.Dark)]
    [InlineData("", AppThemeMode.Dark)]
    [InlineData("   ", AppThemeMode.Dark)]
    [InlineData("Invalid", AppThemeMode.Dark)]
    public void Parse_MapsCaseInsensitively_AndFallsBackToDark(string? raw, AppThemeMode expected)
    {
        Assert.Equal(expected, AppThemeModes.Parse(raw));
    }

    [Theory]
    [InlineData(AppThemeMode.Dark, "Dark")]
    [InlineData(AppThemeMode.Light, "Light")]
    [InlineData(AppThemeMode.System, "System")]
    public void ToSettingValue_SupportsStaticAndExtensionCalls_AndRoundTripsWithParse(
        AppThemeMode mode, string expectedValue)
    {
        var viaExtension = mode.ToSettingValue();
        var viaStatic = AppThemeModes.ToSettingValue(mode);

        Assert.Equal(expectedValue, viaExtension);
        Assert.Equal(expectedValue, viaStatic);
        Assert.Equal(mode, AppThemeModes.Parse(viaExtension));
        Assert.Equal(mode, AppThemeModes.Parse(viaStatic));
    }

    [Fact]
    public void ToSettingValue_InvalidEnumValue_FallsBackToDark()
    {
        Assert.Equal("Dark", ((AppThemeMode)99).ToSettingValue());
        Assert.Equal("Dark", AppThemeModes.ToSettingValue((AppThemeMode)99));
    }
}
