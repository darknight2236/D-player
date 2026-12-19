using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class AudioOutputModeTests
{
    [Theory]
    [InlineData("Asio", AudioOutputMode.Asio)]
    [InlineData(" asio ", AudioOutputMode.Asio)]
    [InlineData("ASIO", AudioOutputMode.Asio)]
    [InlineData("WasapiExclusive", AudioOutputMode.WasapiExclusive)]
    [InlineData("wasapiexclusive", AudioOutputMode.WasapiExclusive)]
    [InlineData("WasapiShared", AudioOutputMode.WasapiShared)]
    [InlineData(null, AudioOutputMode.WasapiShared)]
    [InlineData("", AudioOutputMode.WasapiShared)]
    [InlineData("   ", AudioOutputMode.WasapiShared)]
    [InlineData("Unknown", AudioOutputMode.WasapiShared)]
    public void ParseOrDefault_RecognizesAllThreeModesCaseInsensitively_AndFallsBackToShared(
        string? raw, AudioOutputMode expected)
    {
        Assert.Equal(expected, AudioOutputModes.ParseOrDefault(raw));
    }

    [Fact]
    public void Normalize_AndToSettingValue_RoundTripsAllValidModes_AndClampsInvalidEnum()
    {
        Assert.Equal(AudioOutputMode.WasapiShared, AudioOutputModes.Normalize(AudioOutputMode.WasapiShared));
        Assert.Equal(AudioOutputMode.WasapiExclusive, AudioOutputModes.Normalize(AudioOutputMode.WasapiExclusive));
        Assert.Equal(AudioOutputMode.Asio, AudioOutputModes.Normalize(AudioOutputMode.Asio));
        Assert.Equal(AudioOutputMode.WasapiShared, AudioOutputModes.Normalize((AudioOutputMode)99));

        Assert.Equal(AudioOutputModes.WasapiSharedValue, AudioOutputMode.WasapiShared.ToSettingValue());
        Assert.Equal(AudioOutputModes.WasapiExclusiveValue, AudioOutputMode.WasapiExclusive.ToSettingValue());
        Assert.Equal(AudioOutputModes.AsioValue, AudioOutputMode.Asio.ToSettingValue());
        Assert.Equal(AudioOutputModes.WasapiSharedValue, ((AudioOutputMode)99).ToSettingValue());
    }
}
