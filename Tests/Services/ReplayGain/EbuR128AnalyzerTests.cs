using DPlayer.Services.ReplayGain;
using Xunit;

namespace DPlayer.Tests.Services.ReplayGain;

public class EbuR128AnalyzerTests
{
    private static float[] GenerateInterleavedSine(
        int sampleRate,
        int channels,
        double durationSeconds,
        double frequencyHz,
        double amplitude,
        double phaseOffsetRadians = 0.0,
        int[]? activeChannels = null)
    {
        int frames = (int)Math.Round(sampleRate * durationSeconds);
        float[] buffer = new float[frames * channels];
        for (int n = 0; n < frames; n++)
        {
            float sample = (float)(amplitude * Math.Sin(2.0 * Math.PI * frequencyHz * n / sampleRate + phaseOffsetRadians));
            int frameOffset = n * channels;
            if (activeChannels is null)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    buffer[frameOffset + ch] = sample;
                }
            }
            else
            {
                foreach (int ch in activeChannels)
                {
                    buffer[frameOffset + ch] = sample;
                }
            }
        }

        return buffer;
    }

    private static EbuR128TrackAnalysis AnalyzeBuffer(int sampleRate, int channels, float[] samples)
    {
        var analyzer = new EbuR128Analyzer(sampleRate, channels);
        analyzer.Process(samples);
        return analyzer.Complete();
    }

    [Fact]
    public void Stereo997HzAtMinus20Dbfs_48kHz_MatchesEbuTech3341Within005Lu()
    {
        float[] stereoSamples = GenerateInterleavedSine(
            sampleRate: 48_000,
            channels: 2,
            durationSeconds: 4.0,
            frequencyHz: 997.0,
            amplitude: 0.1);
        EbuR128TrackAnalysis stereo = AnalyzeBuffer(48_000, 2, stereoSamples);

        Assert.NotNull(stereo.IntegratedLufs);
        Assert.NotNull(stereo.ReplayGain2Db);
        Assert.InRange(stereo.IntegratedLufs.Value, -20.05, -19.95);
        Assert.InRange(stereo.ReplayGain2Db.Value, 1.95, 2.05);

        // Unaligned arbitrary chunking must produce identical results.
        var chunkedAnalyzer = new EbuR128Analyzer(48_000, 2);
        int offset = 0;
        int[] chunkSizes = [1, 7, 13, 511, 4099, 2048];
        int chunkIndex = 0;
        while (offset < stereoSamples.Length)
        {
            int count = Math.Min(chunkSizes[chunkIndex++ % chunkSizes.Length], stereoSamples.Length - offset);
            chunkedAnalyzer.Process(stereoSamples.AsSpan(offset, count));
            offset += count;
        }
        EbuR128TrackAnalysis chunked = chunkedAnalyzer.Complete();
        Assert.NotNull(chunked.IntegratedLufs);
        Assert.Equal(stereo.IntegratedLufs.Value, chunked.IntegratedLufs.Value, precision: 12);
        Assert.Equal(stereo.TruePeak, chunked.TruePeak, precision: 12);

        float[] monoFullScale = GenerateInterleavedSine(
            sampleRate: 48_000,
            channels: 1,
            durationSeconds: 4.0,
            frequencyHz: 1000.0,
            amplitude: 1.0);
        EbuR128TrackAnalysis mono = AnalyzeBuffer(48_000, 1, monoFullScale);

        Assert.NotNull(mono.IntegratedLufs);
        Assert.InRange(mono.IntegratedLufs.Value, -3.06, -2.96);
    }

    [Fact]
    public void MultiSampleRates_44100To192000_ProduceConsistentLoudnessWithin005Lu()
    {
        double amp = Math.Pow(10.0, -18.0 / 20.0);
        int[] sampleRates = [44_100, 48_000, 88_200, 96_000, 192_000];
        var results = new Dictionary<int, double>();

        foreach (int sr in sampleRates)
        {
            float[] samples = GenerateInterleavedSine(sr, 2, 2.0, 1000.0, amp);
            EbuR128TrackAnalysis analysis = AnalyzeBuffer(sr, 2, samples);
            Assert.NotNull(analysis.IntegratedLufs);
            results[sr] = analysis.IntegratedLufs.Value;
        }

        double baseline48k = results[48_000];
        foreach (int sr in sampleRates)
        {
            Assert.InRange(results[sr], baseline48k - 0.05, baseline48k + 0.05);
        }
    }

    [Fact]
    public void DoubleGating_LeadingSilenceDoesNotBiasLoudness()
    {
        const int sampleRate = 48_000;
        const int channels = 2;
        float[] signal2s = GenerateInterleavedSine(sampleRate, channels, 2.0, 1000.0, 0.1);
        float[] silence2sThenSignal2s = new float[signal2s.Length * 2];
        signal2s.CopyTo(silence2sThenSignal2s.AsSpan(signal2s.Length));
        float[] silence6sThenSignal2s = new float[signal2s.Length * 4];
        signal2s.CopyTo(silence6sThenSignal2s.AsSpan(signal2s.Length * 3));

        EbuR128TrackAnalysis result2s = AnalyzeBuffer(sampleRate, channels, signal2s);
        EbuR128TrackAnalysis resultSilence2s = AnalyzeBuffer(sampleRate, channels, silence2sThenSignal2s);
        EbuR128TrackAnalysis resultSilence6s = AnalyzeBuffer(sampleRate, channels, silence6sThenSignal2s);

        Assert.NotNull(result2s.IntegratedLufs);
        Assert.NotNull(resultSilence2s.IntegratedLufs);
        Assert.NotNull(resultSilence6s.IntegratedLufs);

        // Additional leading silence is rejected completely by the -70 LKFS absolute gate.
        Assert.Equal(resultSilence2s.IntegratedLufs.Value, resultSilence6s.IntegratedLufs.Value, precision: 12);

        // At a silence-to-signal edge, ITU-R BS.1770-5's 400 ms / 75% overlap window creates
        // three partial transition blocks (0.25, 0.50, 0.75) above the -10 LU relative gate:
        // 17 full blocks + 3 transition blocks => mean factor 18.5 / 20 (~ -0.34 LU).
        double expectedTransitionBiasLu = 10.0 * Math.Log10(18.5 / 20.0);
        double actualDiff2sLu = resultSilence2s.IntegratedLufs.Value - result2s.IntegratedLufs.Value;
        Assert.InRange(actualDiff2sLu, expectedTransitionBiasLu - 0.05, expectedTransitionBiasLu + 0.05);

        // Over 20 s of signal, those 3 transition blocks dilute to ~ -0.033 LU (within 0.05 LU).
        float[] signal20s = GenerateInterleavedSine(sampleRate, channels, 20.0, 1000.0, 0.1);
        float[] silence2sThenSignal20s = new float[signal2s.Length + signal20s.Length];
        signal20s.CopyTo(silence2sThenSignal20s.AsSpan(signal2s.Length));
        EbuR128TrackAnalysis result20s = AnalyzeBuffer(sampleRate, channels, signal20s);
        EbuR128TrackAnalysis resultSilence2sThen20s = AnalyzeBuffer(sampleRate, channels, silence2sThenSignal20s);
        Assert.NotNull(result20s.IntegratedLufs);
        Assert.NotNull(resultSilence2sThen20s.IntegratedLufs);
        Assert.InRange(
            resultSilence2sThen20s.IntegratedLufs.Value,
            result20s.IntegratedLufs.Value - 0.05,
            result20s.IntegratedLufs.Value + 0.05);
    }

    [Fact]
    public void TruePeak4x_DetectsInterSamplePeakAboveSamplePeak()
    {
        float[] samples48k = GenerateInterleavedSine(
            sampleRate: 48_000,
            channels: 1,
            durationSeconds: 0.05,
            frequencyHz: 12_000.0,
            amplitude: 1.0,
            phaseOffsetRadians: Math.PI / 4.0);
        double samplePeak48k = samples48k.Max(MathF.Abs);
        Assert.InRange(samplePeak48k, 0.70, 0.715);

        EbuR128TrackAnalysis tp48k = AnalyzeBuffer(48_000, 1, samples48k);
        Assert.True(tp48k.TruePeak >= 0.99, $"Expected 4x true peak >= 0.99, got {tp48k.TruePeak:F6}.");

        // 96 kHz uses 2x oversampling (phases 0 and 2), which still catches the 24 kHz inter-sample peak.
        float[] samples96k = GenerateInterleavedSine(
            sampleRate: 96_000,
            channels: 1,
            durationSeconds: 0.05,
            frequencyHz: 24_000.0,
            amplitude: 1.0,
            phaseOffsetRadians: Math.PI / 4.0);
        EbuR128TrackAnalysis tp96k = AnalyzeBuffer(96_000, 1, samples96k);
        Assert.True(tp96k.TruePeak >= 0.99, $"Expected 2x true peak >= 0.99, got {tp96k.TruePeak:F6}.");

        // 192 kHz uses 1x sample peak only (no oversampling interpolation).
        float[] samples192k = GenerateInterleavedSine(
            sampleRate: 192_000,
            channels: 1,
            durationSeconds: 0.05,
            frequencyHz: 48_000.0,
            amplitude: 1.0,
            phaseOffsetRadians: Math.PI / 4.0);
        double samplePeak192k = samples192k.Max(MathF.Abs);
        EbuR128TrackAnalysis tp192k = AnalyzeBuffer(192_000, 1, samples192k);
        Assert.Equal(samplePeak192k, tp192k.TruePeak, precision: 6);
    }

    [Fact]
    public void MultiChannel51_LfeWeightIsZeroAndSurroundIs141()
    {
        const int sampleRate = 48_000;
        const int channels = 6;

        float[] lfeOnly = GenerateInterleavedSine(sampleRate, channels, 2.0, 100.0, 0.5, activeChannels: [3]);
        EbuR128TrackAnalysis lfeResult = AnalyzeBuffer(sampleRate, channels, lfeOnly);
        Assert.Null(lfeResult.IntegratedLufs);
        Assert.Null(lfeResult.ReplayGain2Db);
        Assert.Empty(lfeResult.GatedBlockEnergies);

        float[] frontLr = GenerateInterleavedSine(sampleRate, channels, 2.0, 1000.0, 0.1, activeChannels: [0, 1]);
        float[] surroundLsRs = GenerateInterleavedSine(sampleRate, channels, 2.0, 1000.0, 0.1, activeChannels: [4, 5]);
        EbuR128TrackAnalysis frontResult = AnalyzeBuffer(sampleRate, channels, frontLr);
        EbuR128TrackAnalysis surroundResult = AnalyzeBuffer(sampleRate, channels, surroundLsRs);

        Assert.NotNull(frontResult.IntegratedLufs);
        Assert.NotNull(surroundResult.IntegratedLufs);
        double diffLu = surroundResult.IntegratedLufs.Value - frontResult.IntegratedLufs.Value;
        double expectedDiffLu = 10.0 * Math.Log10(1.41);
        Assert.InRange(diffLu, expectedDiffLu - 0.05, expectedDiffLu + 0.05);
    }

    [Fact]
    public void ShortSub400ms_Silence_AndNonFiniteSamples_AreHandledSafely()
    {
        const int sampleRate = 48_000;
        const int channels = 2;

        Assert.Throws<ArgumentOutOfRangeException>(() => new EbuR128Analyzer(0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EbuR128Analyzer(48_000, 0));

        EbuR128TrackAnalysis silent = AnalyzeBuffer(sampleRate, channels, new float[sampleRate * channels]);
        Assert.Null(silent.IntegratedLufs);
        Assert.Null(silent.ReplayGain2Db);
        Assert.Equal(0.0, silent.TruePeak);
        Assert.Empty(silent.GatedBlockEnergies);

        float[] shortTone = GenerateInterleavedSine(sampleRate, channels, 0.15, 1000.0, 0.1);
        EbuR128TrackAnalysis shortResult = AnalyzeBuffer(sampleRate, channels, shortTone);
        Assert.NotNull(shortResult.IntegratedLufs);
        Assert.True(double.IsFinite(shortResult.IntegratedLufs.Value));
        Assert.InRange(shortResult.IntegratedLufs.Value, -20.05, -19.95);
        Assert.NotEmpty(shortResult.GatedBlockEnergies);

        float[] withNonFinite = GenerateInterleavedSine(sampleRate, channels, 1.0, 1000.0, 0.1);
        withNonFinite[100] = float.NaN;
        withNonFinite[101] = float.PositiveInfinity;
        withNonFinite[102] = float.NegativeInfinity;
        EbuR128TrackAnalysis sanitized = AnalyzeBuffer(sampleRate, channels, withNonFinite);
        Assert.NotNull(sanitized.IntegratedLufs);
        Assert.True(double.IsFinite(sanitized.IntegratedLufs.Value));
        Assert.True(double.IsFinite(sanitized.TruePeak));
        Assert.All(sanitized.GatedBlockEnergies, e => Assert.True(double.IsFinite(e)));

        double? albumGain = EbuR128Analyzer.ComputeAlbumReplayGain2Db([sanitized, shortResult, silent]);
        Assert.NotNull(albumGain);
        Assert.True(double.IsFinite(albumGain.Value));
    }

    [Fact]
    public void AlbumLoudness_CombinesGatedBlocksAndIgnoresSilentTrack()
    {
        const int sampleRate = 48_000;
        const int channels = 2;

        double ampMinus10 = Math.Pow(10.0, -10.0 / 20.0);
        double ampMinus24 = Math.Pow(10.0, -24.0 / 20.0);

        EbuR128TrackAnalysis loud = AnalyzeBuffer(sampleRate, channels, GenerateInterleavedSine(sampleRate, channels, 2.0, 1000.0, ampMinus10));
        EbuR128TrackAnalysis quiet = AnalyzeBuffer(sampleRate, channels, GenerateInterleavedSine(sampleRate, channels, 2.0, 1000.0, ampMinus24));
        EbuR128TrackAnalysis silent = AnalyzeBuffer(sampleRate, channels, new float[sampleRate * channels]);

        double? albumLufsWithSilent = EbuR128Analyzer.ComputeIntegratedLoudness(
            loud.GatedBlockEnergies.Concat(quiet.GatedBlockEnergies).Concat(silent.GatedBlockEnergies));
        double? albumGainWithSilent = EbuR128Analyzer.ComputeAlbumReplayGain2Db([loud, quiet, silent]);
        double? albumGainWithoutSilent = EbuR128Analyzer.ComputeAlbumReplayGain2Db([loud, quiet]);

        Assert.NotNull(albumLufsWithSilent);
        Assert.NotNull(albumGainWithSilent);
        Assert.NotNull(albumGainWithoutSilent);

        // Closer to -10 LUFS than the arithmetic mean (-17 LUFS).
        double distanceToLoud = Math.Abs(albumLufsWithSilent.Value - (-10.0));
        double distanceToArithmeticMean = Math.Abs(albumLufsWithSilent.Value - (-17.0));
        Assert.True(distanceToLoud < distanceToArithmeticMean, $"Expected album LUFS ({albumLufsWithSilent.Value:F2}) closer to -10 than -17.");
        Assert.Equal(albumGainWithoutSilent.Value, albumGainWithSilent.Value, precision: 12);
        Assert.Equal(EbuR128Analyzer.ReferenceLoudnessLufs - albumLufsWithSilent.Value, albumGainWithSilent.Value, precision: 12);
    }
}
