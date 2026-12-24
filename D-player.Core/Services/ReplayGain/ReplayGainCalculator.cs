using DPlayer.Models;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// 纯数学计算 ReplayGain 最终线性增益，并提供恒定增益与帧级斜坡应用辅助。
/// </summary>
public static class ReplayGainCalculator
{
    private const double MinAppliedGainDb = -30.0;
    private const double MaxAppliedGainDb = 18.0;
    private const double BypassThresholdDb = 0.005;

    public static ReplayGainResolution Compute(
        ReplayGainConfig config,
        ReplayGainTrackData data,
        bool preferAlbumGain)
    {
        if (config is null || !config.IsEnabled)
            return ReplayGainResolution.Disabled;

        var targetAlbum = config.Mode switch
        {
            ReplayGainMode.Album => true,
            ReplayGainMode.Track => false,
            ReplayGainMode.Auto => preferAlbumGain,
            _ => false,
        };

        ReplayGainMode effectiveMode;
        bool usedAlbumFallbackToTrack;
        bool hasGainData;
        ReplayGainDataSource activeSource;
        double? rawGainDb;
        double? peak;

        if (targetAlbum)
        {
            if (data.HasAlbumGain)
            {
                effectiveMode = ReplayGainMode.Album;
                usedAlbumFallbackToTrack = false;
                hasGainData = true;
                activeSource = data.AlbumSource;
                rawGainDb = data.AlbumGainDb;
                peak = data.AlbumPeak;
            }
            else if (data.HasTrackGain)
            {
                effectiveMode = ReplayGainMode.Track;
                usedAlbumFallbackToTrack = true;
                hasGainData = true;
                activeSource = data.TrackSource;
                rawGainDb = data.TrackGainDb;
                peak = data.TrackPeak;
            }
            else
            {
                effectiveMode = ReplayGainMode.Album;
                usedAlbumFallbackToTrack = false;
                hasGainData = false;
                activeSource = ReplayGainDataSource.None;
                rawGainDb = null;
                peak = null;
            }
        }
        else
        {
            if (data.HasTrackGain)
            {
                effectiveMode = ReplayGainMode.Track;
                usedAlbumFallbackToTrack = false;
                hasGainData = true;
                activeSource = data.TrackSource;
                rawGainDb = data.TrackGainDb;
                peak = data.TrackPeak;
            }
            else if (data.HasAlbumGain)
            {
                effectiveMode = ReplayGainMode.Album;
                usedAlbumFallbackToTrack = false;
                hasGainData = true;
                activeSource = data.AlbumSource;
                rawGainDb = data.AlbumGainDb;
                peak = data.AlbumPeak;
            }
            else
            {
                effectiveMode = ReplayGainMode.Track;
                usedAlbumFallbackToTrack = false;
                hasGainData = false;
                activeSource = ReplayGainDataSource.None;
                rawGainDb = null;
                peak = null;
            }
        }

        var preampDb = hasGainData ? config.PreampWithRgDb : config.PreampWithoutRgDb;
        var targetDb = Math.Clamp((rawGainDb ?? 0.0) + preampDb, MinAppliedGainDb, MaxAppliedGainDb);
        var linear = Math.Pow(10.0, targetDb / 20.0);
        var appliedDb = targetDb;
        var wasClippingPrevented = false;

        if (config.PreventClipping && peak is > 0.0 && double.IsFinite(peak.Value) && linear * peak.Value > 1.0)
        {
            linear = 1.0 / peak.Value;
            appliedDb = 20.0 * Math.Log10(linear);
            wasClippingPrevented = true;
        }

        if (appliedDb < MinAppliedGainDb)
        {
            appliedDb = MinAppliedGainDb;
            linear = Math.Pow(10.0, appliedDb / 20.0);
        }
        else if (appliedDb > MaxAppliedGainDb)
        {
            appliedDb = MaxAppliedGainDb;
            linear = Math.Pow(10.0, appliedDb / 20.0);
        }

        if (Math.Abs(appliedDb) < BypassThresholdDb)
        {
            appliedDb = 0.0;
            linear = 1.0;
        }

        return new ReplayGainResolution(
            IsEnabled: true,
            RequestedMode: config.Mode,
            EffectiveMode: effectiveMode,
            UsedAlbumFallbackToTrack: usedAlbumFallbackToTrack,
            HasGainData: hasGainData,
            ActiveDataSource: activeSource,
            RawGainDb: rawGainDb,
            Peak: peak,
            PreampDb: preampDb,
            AppliedGainDb: appliedDb,
            LinearGain: (float)linear,
            WasClippingPrevented: wasClippingPrevented);
    }

    public static void ApplyConstant(Span<float> samples, float linearGain)
    {
        if (linearGain == 1.0f)
            return;

        for (var i = 0; i < samples.Length; i++)
            samples[i] *= linearGain;
    }

    public static float ApplyRamp(
        Span<float> samples,
        int channels,
        float startGain,
        float targetGain,
        int rampFrames)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);

        if (samples.IsEmpty)
            return startGain;

        if (startGain == targetGain)
        {
            ApplyConstant(samples, targetGain);
            return targetGain;
        }

        var totalFrames = samples.Length / channels;
        if (totalFrames == 0)
            return startGain;

        var totalSteps = Math.Max(1, rampFrames);
        var delta = (double)targetGain - startGain;
        var currentGain = startGain;

        for (var frame = 0; frame < totalFrames; frame++)
        {
            currentGain = frame + 1 >= totalSteps
                ? targetGain
                : (float)(startGain + delta * ((frame + 1) / (double)totalSteps));

            var offset = frame * channels;
            for (var ch = 0; ch < channels; ch++)
                samples[offset + ch] *= currentGain;
        }

        for (var i = totalFrames * channels; i < samples.Length; i++)
            samples[i] *= currentGain;

        return currentGain;
    }
}
