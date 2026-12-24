using DPlayer.Models;
using DPlayer.Services.ReplayGain;
using Xunit;

namespace DPlayer.Tests.Services.ReplayGain;

public sealed class ReplayGainCalculatorTests
{
    [Fact]
    public void Compute_OffMode_ReturnsDisabledBypass()
    {
        var config = ReplayGainConfig.Create(ReplayGainMode.Off, preampWithRgDb: 6.0, preampWithoutRgDb: 6.0, preventClipping: true);
        var data = new ReplayGainTrackData(-6.0, 0.95, -5.0, 0.98, ReplayGainDataSource.FileTag, ReplayGainDataSource.FileTag);

        var res = ReplayGainCalculator.Compute(config, data, preferAlbumGain: true);

        Assert.Equal(ReplayGainResolution.Disabled, res);
        Assert.False(res.IsEnabled);
        Assert.True(res.IsBypass);
        Assert.Equal(1.0f, res.LinearGain);
    }

    [Fact]
    public void Compute_AutoTrackAlbumModes_AndFallbackTruthTable()
    {
        var both = new ReplayGainTrackData(-6.0, 0.90, -4.0, 0.95, ReplayGainDataSource.FileTag, ReplayGainDataSource.LocalCache);
        var trackOnly = new ReplayGainTrackData(-6.0, 0.90, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None);
        var albumOnly = new ReplayGainTrackData(null, null, -4.0, 0.95, ReplayGainDataSource.None, ReplayGainDataSource.LocalCache);

        var autoPreferAlbum = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Auto, 0, 0, false), both, preferAlbumGain: true);
        Assert.Equal(ReplayGainMode.Album, autoPreferAlbum.EffectiveMode);
        Assert.False(autoPreferAlbum.UsedAlbumFallbackToTrack);
        Assert.Equal(-4.0, autoPreferAlbum.RawGainDb);
        Assert.Equal(ReplayGainDataSource.LocalCache, autoPreferAlbum.ActiveDataSource);

        var autoPreferTrack = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Auto, 0, 0, false), both, preferAlbumGain: false);
        Assert.Equal(ReplayGainMode.Track, autoPreferTrack.EffectiveMode);
        Assert.False(autoPreferTrack.UsedAlbumFallbackToTrack);
        Assert.Equal(-6.0, autoPreferTrack.RawGainDb);
        Assert.Equal(ReplayGainDataSource.FileTag, autoPreferTrack.ActiveDataSource);

        var albumFallbackToTrack = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Album, 0, 0, false), trackOnly, preferAlbumGain: false);
        Assert.Equal(ReplayGainMode.Track, albumFallbackToTrack.EffectiveMode);
        Assert.True(albumFallbackToTrack.UsedAlbumFallbackToTrack);
        Assert.True(albumFallbackToTrack.HasGainData);
        Assert.Equal(-6.0, albumFallbackToTrack.RawGainDb);
        Assert.Equal(ReplayGainDataSource.FileTag, albumFallbackToTrack.ActiveDataSource);

        var trackFallbackToAlbum = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Track, 0, 0, false), albumOnly, preferAlbumGain: false);
        Assert.Equal(ReplayGainMode.Album, trackFallbackToAlbum.EffectiveMode);
        Assert.False(trackFallbackToAlbum.UsedAlbumFallbackToTrack);
        Assert.True(trackFallbackToAlbum.HasGainData);
        Assert.Equal(-4.0, trackFallbackToAlbum.RawGainDb);
        Assert.Equal(ReplayGainDataSource.LocalCache, trackFallbackToAlbum.ActiveDataSource);

        var albumNone = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Album, 0, 0, false), ReplayGainTrackData.Empty, preferAlbumGain: true);
        Assert.Equal(ReplayGainMode.Album, albumNone.EffectiveMode);
        Assert.False(albumNone.HasGainData);
        Assert.False(albumNone.UsedAlbumFallbackToTrack);
        Assert.Equal(ReplayGainDataSource.None, albumNone.ActiveDataSource);
        Assert.Null(albumNone.RawGainDb);
        Assert.Null(albumNone.Peak);

        var trackNone = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Track, 0, 0, false), ReplayGainTrackData.Empty, preferAlbumGain: false);
        Assert.Equal(ReplayGainMode.Track, trackNone.EffectiveMode);
        Assert.False(trackNone.HasGainData);
        Assert.Equal(ReplayGainDataSource.None, trackNone.ActiveDataSource);
    }

    [Fact]
    public void Compute_DualPreamp_AppliesWithOrWithoutRgData()
    {
        var config = ReplayGainConfig.Create(
            ReplayGainMode.Track,
            preampWithRgDb: 3.0,
            preampWithoutRgDb: -4.0,
            preventClipping: false);

        var withData = new ReplayGainTrackData(-6.0, 0.9, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None);
        var resWith = ReplayGainCalculator.Compute(config, withData, preferAlbumGain: false);
        Assert.True(resWith.HasGainData);
        Assert.Equal(3.0, resWith.PreampDb);
        Assert.Equal(-3.0, resWith.AppliedGainDb, precision: 6);
        Assert.Equal((float)Math.Pow(10.0, -3.0 / 20.0), resWith.LinearGain, precision: 5);

        var resWithout = ReplayGainCalculator.Compute(config, ReplayGainTrackData.Empty, preferAlbumGain: false);
        Assert.False(resWithout.HasGainData);
        Assert.Equal(-4.0, resWithout.PreampDb);
        Assert.Equal(-4.0, resWithout.AppliedGainDb, precision: 6);
        Assert.Equal((float)Math.Pow(10.0, -4.0 / 20.0), resWithout.LinearGain, precision: 5);
    }

    [Fact]
    public void Compute_PreventClipping_ClampsWhenLinearTimesPeakExceedsOne()
    {
        // Case 1: 0 dB gain with peak = 1.08 must attenuate to 1 / 1.08 when PreventClipping is enabled.
        var zeroDbOverPeak = new ReplayGainTrackData(0.0, 1.08, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None);
        var prevented = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, preventClipping: true),
            zeroDbOverPeak,
            preferAlbumGain: false);

        Assert.True(prevented.WasClippingPrevented);
        Assert.Equal((float)(1.0 / 1.08), prevented.LinearGain, precision: 5);
        Assert.Equal(20.0 * Math.Log10(1.0 / 1.08), prevented.AppliedGainDb, precision: 6);

        // Case 2: With PreventClipping disabled, gain stays unattenuated.
        var unprevented = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, preventClipping: false),
            zeroDbOverPeak,
            preferAlbumGain: false);

        Assert.False(unprevented.WasClippingPrevented);
        Assert.Equal(1.0f, unprevented.LinearGain);
        Assert.Equal(0.0, unprevented.AppliedGainDb);

        // Case 3: Positive preamp pushing linear * peak > 1.0 gets attenuated to exact headroom.
        var boosted = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Track, 6.0, 0.0, preventClipping: true),
            new ReplayGainTrackData(0.0, 0.8, null, null, ReplayGainDataSource.LocalCache, ReplayGainDataSource.None),
            preferAlbumGain: false);

        Assert.True(boosted.WasClippingPrevented);
        Assert.Equal(1.25f, boosted.LinearGain, precision: 5);
        Assert.Equal(20.0 * Math.Log10(1.25), boosted.AppliedGainDb, precision: 6);
    }

    [Fact]
    public void Compute_ClampsSafetyBoundsAndSetsBypassBelow0005Db()
    {
        var configLow = ReplayGainConfig.Create(ReplayGainMode.Track, -12.0, 0.0, preventClipping: false);
        var resLow = ReplayGainCalculator.Compute(
            configLow,
            new ReplayGainTrackData(-40.0, 0.5, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None),
            preferAlbumGain: false);
        Assert.Equal(-30.0, resLow.AppliedGainDb, precision: 6);
        Assert.Equal((float)Math.Pow(10.0, -30.0 / 20.0), resLow.LinearGain, precision: 5);

        var configHigh = ReplayGainConfig.Create(ReplayGainMode.Track, 12.0, 0.0, preventClipping: false);
        var resHigh = ReplayGainCalculator.Compute(
            configHigh,
            new ReplayGainTrackData(15.0, 0.5, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None),
            preferAlbumGain: false);
        Assert.Equal(18.0, resHigh.AppliedGainDb, precision: 6);
        Assert.Equal((float)Math.Pow(10.0, 18.0 / 20.0), resHigh.LinearGain, precision: 5);

        // Extreme peak pushing clipping prevention below -30 dB must re-clamp to -30 dB.
        var resExtremePeak = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, preventClipping: true),
            new ReplayGainTrackData(0.0, 100.0, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None),
            preferAlbumGain: false);
        Assert.True(resExtremePeak.WasClippingPrevented);
        Assert.Equal(-30.0, resExtremePeak.AppliedGainDb, precision: 6);
        Assert.Equal((float)Math.Pow(10.0, -30.0 / 20.0), resExtremePeak.LinearGain, precision: 5);

        var resBypass = ReplayGainCalculator.Compute(
            ReplayGainConfig.Create(ReplayGainMode.Track, 0.0, 0.0, preventClipping: false),
            new ReplayGainTrackData(0.004, 0.5, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None),
            preferAlbumGain: false);
        Assert.Equal(0.0, resBypass.AppliedGainDb);
        Assert.Equal(1.0f, resBypass.LinearGain);
        Assert.True(resBypass.IsBypass);
    }

    [Fact]
    public void ApplyRamp_InterpolatesSmoothlyPerFrameAndReachesTarget()
    {
        // 2 channels, 6 frames (12 samples); ramp completes in 4 frames.
        float[] samples = Enumerable.Repeat(1.0f, 12).ToArray();
        var endGain = ReplayGainCalculator.ApplyRamp(samples, channels: 2, startGain: 0.0f, targetGain: 1.0f, rampFrames: 4);

        Assert.Equal(1.0f, endGain);
        float[] expected = [0.25f, 0.25f, 0.50f, 0.50f, 0.75f, 0.75f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f, 1.0f];
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], samples[i], precision: 5);

        // Partial buffer shorter than rampFrames returns intermediate ending gain.
        float[] shortSamples = Enumerable.Repeat(1.0f, 4).ToArray();
        var partialEnd = ReplayGainCalculator.ApplyRamp(shortSamples, channels: 2, startGain: 0.0f, targetGain: 1.0f, rampFrames: 4);
        Assert.Equal(0.5f, partialEnd, precision: 5);
        Assert.Equal(0.25f, shortSamples[0], precision: 5);
        Assert.Equal(0.25f, shortSamples[1], precision: 5);
        Assert.Equal(0.50f, shortSamples[2], precision: 5);
        Assert.Equal(0.50f, shortSamples[3], precision: 5);

        // Verify ApplyConstant multiplies when non-unity and leaves untouched when 1.0f.
        float[] constSamples = [0.5f, -0.5f, 1.0f];
        ReplayGainCalculator.ApplyConstant(constSamples, 1.0f);
        Assert.Equal([0.5f, -0.5f, 1.0f], constSamples);
        ReplayGainCalculator.ApplyConstant(constSamples, 0.5f);
        Assert.Equal([0.25f, -0.25f, 0.5f], constSamples);
    }
}
