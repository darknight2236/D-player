using DPlayer.Services.ReplayGain;
using Xunit;

namespace DPlayer.Tests.Services.ReplayGain;

public sealed class EbuR128AccuracyAndOptimizationTests
{
    private const double MaxAllowedError = 1e-12;

    [Fact]
    public void OptimizedMatchesScalarReference_Stereo44k_48k_96k_192k_DynamicAndFullScale()
    {
        int[] sampleRates = [44_100, 48_000, 96_000, 192_000];
        foreach (int sampleRate in sampleRates)
        {
            float[] dynamicSignal = GenerateDynamicStereoSignal(sampleRate, durationSeconds: 3.0);
            AssertMatchesOracle(sampleRate, channels: 2, dynamicSignal, chunkSizes: [4096], label: $"dynamic-{sampleRate}");

            float[] fullScaleSignal = GenerateFullScaleMultitone(sampleRate, channels: 2, durationSeconds: 2.0);
            AssertMatchesOracle(sampleRate, channels: 2, fullScaleSignal, chunkSizes: [8192], label: $"fullscale-{sampleRate}");

            // High-frequency pi/4-shifted sine stresses inter-sample True Peak interpolation.
            float[] interSamplePeak = GenerateInterSampleSine(sampleRate, channels: 2, durationSeconds: 0.25, frequencyHz: sampleRate / 4.0);
            AssertMatchesOracle(sampleRate, channels: 2, interSamplePeak, chunkSizes: [512, 1024], label: $"isp-{sampleRate}");
        }
    }

    [Fact]
    public void OptimizedMatchesScalarReference_MonoAndSurround6Ch()
    {
        float[] mono48k = GenerateDynamicMonoSignal(48_000, durationSeconds: 2.5);
        AssertMatchesOracle(48_000, channels: 1, mono48k, chunkSizes: [16_384], label: "mono-48k");

        float[] mono96k = GenerateFullScaleMultitone(96_000, channels: 1, durationSeconds: 1.5);
        AssertMatchesOracle(96_000, channels: 1, mono96k, chunkSizes: [4096], label: "mono-96k");

        float[] surround48k = GenerateSurround6ChSignal(48_000, durationSeconds: 2.5);
        AssertMatchesOracle(48_000, channels: 6, surround48k, chunkSizes: [1024, 3072], label: "surround6ch-48k");

        float[] surround96k = GenerateSurround6ChSignal(96_000, durationSeconds: 1.5);
        AssertMatchesOracle(96_000, channels: 6, surround96k, chunkSizes: [777, 1500], label: "surround6ch-96k");

        float[] surround192k = GenerateSurround6ChSignal(192_000, durationSeconds: 0.5);
        AssertMatchesOracle(192_000, channels: 6, surround192k, chunkSizes: [2048], label: "surround6ch-192k");
    }

    [Fact]
    public void OptimizedMatchesScalarReference_OddAndSingleSampleChunks_AndSpikeRightAfterQuietL1EarlyOutBlock()
    {
        const int sampleRate = 48_000;
        const int channels = 2;

        // Odd and single-sample chunk alignment across stereo channels.
        float[] dynamic = GenerateDynamicStereoSignal(sampleRate, durationSeconds: 1.2);
        AssertMatchesOracle(sampleRate, channels, dynamic, chunkSizes: [1, 2, 3, 5, 7, 11, 13, 257, 511, 1023], label: "odd-chunks-stereo");

        // Single-sample feeding on mono and 6ch as well.
        float[] shortMono = GenerateInterSampleSine(sampleRate, 1, durationSeconds: 0.05, frequencyHz: 12_000.0);
        AssertMatchesOracle(sampleRate, 1, shortMono, chunkSizes: [1], label: "single-sample-mono");

        float[] short6Ch = GenerateSurround6ChSignal(sampleRate, durationSeconds: 0.05);
        AssertMatchesOracle(sampleRate, 6, short6Ch, chunkSizes: [1, 5, 17], label: "odd-chunks-6ch");

        // Loud opening establishes a high peak, long quiet block triggers L1 early-out,
        // then an immediate full-scale inter-sample spike sits right at frame 0 after the quiet block.
        int introFrames = 4_800;
        int quietFrames = 9_600;
        int spikeFrames = 2_400;
        int totalFrames = introFrames + quietFrames + spikeFrames;
        float[] signal = new float[totalFrames * channels];

        for (int n = 0; n < introFrames; n++)
        {
            float s = (float)(0.6 * Math.Sin(2.0 * Math.PI * 1000.0 * n / sampleRate));
            signal[n * 2] = s;
            signal[n * 2 + 1] = s;
        }

        for (int n = 0; n < quietFrames; n++)
        {
            int idx = (introFrames + n) * 2;
            float s = (float)(0.05 * Math.Sin(2.0 * Math.PI * 440.0 * n / sampleRate));
            signal[idx] = s;
            signal[idx + 1] = -s;
        }

        for (int n = 0; n < spikeFrames; n++)
        {
            int idx = (introFrames + quietFrames + n) * 2;
            float s = (float)(1.0 * Math.Sin(2.0 * Math.PI * 12_000.0 * n / sampleRate + Math.PI / 4.0));
            signal[idx] = s;
            signal[idx + 1] = s;
        }

        // Feed exact segment boundaries (including a quiet-only chunk followed by the spike chunk),
        // then also verify odd chunk splits spanning the quiet->spike transition.
        var analyzer = new EbuR128Analyzer(sampleRate, channels);
        var oracle = new ScalarReferenceEbuR128Analyzer(sampleRate, channels);

        int introLen = introFrames * channels;
        int quietLen = quietFrames * channels;
        int spikeLen = spikeFrames * channels;

        analyzer.Process(signal.AsSpan(0, introLen));
        oracle.Process(signal.AsSpan(0, introLen));

        analyzer.Process(signal.AsSpan(introLen, quietLen));
        oracle.Process(signal.AsSpan(introLen, quietLen));
        long skippedAfterQuiet = analyzer.FirBlocksSkippedForTest;

        analyzer.Process(signal.AsSpan(introLen + quietLen, spikeLen));
        oracle.Process(signal.AsSpan(introLen + quietLen, spikeLen));

        EbuR128TrackAnalysis actual = analyzer.Complete();
        EbuR128TrackAnalysis expected = oracle.Complete();

        AssertAnalysisClose(expected, actual, "quiet-then-spike-segmented");
        Assert.True(actual.TruePeak >= 0.99, $"Expected spike inter-sample true peak >= 0.99, got {actual.TruePeak:G17}.");
        Assert.True(skippedAfterQuiet > 0, $"Expected L1 early-out to skip quiet FIR blocks, got {skippedAfterQuiet}.");

        // Also stress a 1-sample offset right across the quiet-to-spike boundary.
        AssertMatchesOracle(sampleRate, channels, signal, chunkSizes: [introLen + 1, 513, 1, 255, 1024], label: "quiet-then-spike-odd");
    }

    [Fact]
    public void OptimizedMatchesScalarReference_WithNaNAndInfinitySamples_MatchesZeroReplacement()
    {
        int[] sampleRates = [48_000, 96_000, 192_000];
        foreach (int sr in sampleRates)
        {
            float[] stereo = GenerateDynamicStereoSignal(sr, durationSeconds: 1.0);
            InjectNonFiniteSamples(stereo, channels: 2);
            AssertMatchesOracle(sr, 2, stereo, chunkSizes: [sr], label: $"nan-inf-stereo-whole-{sr}");
            AssertMatchesOracle(sr, 2, stereo, chunkSizes: [1, 3, 257, 1023], label: $"nan-inf-stereo-odd-{sr}");

            float[] mono = GenerateDynamicMonoSignal(sr, durationSeconds: 0.6);
            InjectNonFiniteSamples(mono, channels: 1);
            AssertMatchesOracle(sr, 1, mono, chunkSizes: [128, 1, 511], label: $"nan-inf-mono-{sr}");
        }

        float[] surround = GenerateSurround6ChSignal(48_000, durationSeconds: 0.6);
        InjectNonFiniteSamples(surround, channels: 6);
        AssertMatchesOracle(48_000, 6, surround, chunkSizes: [7, 500, 1024], label: "nan-inf-6ch-48k");

        // Explicitly compare against a buffer where non-finite samples were pre-replaced with 0.0f.
        float[] withBad = GenerateDynamicStereoSignal(48_000, durationSeconds: 0.8);
        float[] replaced = (float[])withBad.Clone();
        int[] positions = [0, 1, 17, 512, 513, 4095, withBad.Length - 2, withBad.Length - 1];
        float[] badValues = [float.NaN, float.PositiveInfinity, float.NegativeInfinity];
        for (int i = 0; i < positions.Length; i++)
        {
            withBad[positions[i]] = badValues[i % badValues.Length];
            replaced[positions[i]] = 0.0f;
        }

        var actualBad = Analyze(48_000, 2, withBad, [512, 513, 1024]);
        var actualZeroed = Analyze(48_000, 2, replaced, [512, 513, 1024]);
        AssertAnalysisClose(actualZeroed, actualBad, "nan-inf-vs-zero-replaced");
    }

    [Fact]
    public void L1EarlyOut_SkipsFirForQuietTailWithoutMissingEarlierOrLaterTruePeaks()
    {
        const int sampleRate = 48_000;
        const int channels = 2;

        int burstFrames = 4_800;
        int quietTailFrames = 48_000;
        int latePeakFrames = 1_200;
        int totalFrames = burstFrames + quietTailFrames + latePeakFrames;
        float[] signal = new float[totalFrames * channels];

        // Early inter-sample peak ~0.90 (phase-shifted 12 kHz).
        for (int n = 0; n < burstFrames; n++)
        {
            float s = (float)(0.9 * Math.Sin(2.0 * Math.PI * 12_000.0 * n / sampleRate + Math.PI / 4.0));
            signal[n * 2] = s;
            signal[n * 2 + 1] = s;
        }

        // Long quiet tail well below currentPeak / L1MaxNorm (~0.44).
        for (int n = 0; n < quietTailFrames; n++)
        {
            int idx = (burstFrames + n) * 2;
            float s = (float)(0.02 * Math.Sin(2.0 * Math.PI * 330.0 * n / sampleRate));
            signal[idx] = s;
            signal[idx + 1] = s;
        }

        // Also test a pure quiet tail track (no late peak).
        var quietTailAnalyzer = new EbuR128Analyzer(sampleRate, channels);
        var quietTailOracle = new ScalarReferenceEbuR128Analyzer(sampleRate, channels);
        int quietOnlyLength = (burstFrames + quietTailFrames) * channels;
        quietTailAnalyzer.Process(signal.AsSpan(0, quietOnlyLength));
        quietTailOracle.Process(signal.AsSpan(0, quietOnlyLength));
        EbuR128TrackAnalysis quietActual = quietTailAnalyzer.Complete();
        EbuR128TrackAnalysis quietExpected = quietTailOracle.Complete();

        AssertAnalysisClose(quietExpected, quietActual, "quiet-tail-only");
        Assert.True(quietTailAnalyzer.FirBlocksSkippedForTest > 0,
            $"Expected L1 early-out to skip quiet tail FIR blocks, got {quietTailAnalyzer.FirBlocksSkippedForTest}.");

        // Late inter-sample peak ~1.05 must NOT be missed after the skipped quiet tail.
        for (int n = 0; n < latePeakFrames; n++)
        {
            int idx = (burstFrames + quietTailFrames + n) * 2;
            float s = (float)(1.05 * Math.Sin(2.0 * Math.PI * 12_000.0 * n / sampleRate + Math.PI / 4.0));
            signal[idx] = s;
            signal[idx + 1] = s;
        }

        var lateAnalyzer = new EbuR128Analyzer(sampleRate, channels);
        var lateOracle = new ScalarReferenceEbuR128Analyzer(sampleRate, channels);
        lateAnalyzer.Process(signal);
        lateOracle.Process(signal);
        EbuR128TrackAnalysis lateActual = lateAnalyzer.Complete();
        EbuR128TrackAnalysis lateExpected = lateOracle.Complete();

        AssertAnalysisClose(lateExpected, lateActual, "quiet-tail-with-late-peak");
        Assert.True(lateActual.TruePeak > quietActual.TruePeak + 0.1,
            $"Expected late peak ({lateActual.TruePeak:F6}) to exceed early peak ({quietActual.TruePeak:F6}).");
        Assert.True(lateAnalyzer.FirBlocksSkippedForTest > 0,
            $"Expected L1 early-out to skip quiet tail FIR blocks before late peak, got {lateAnalyzer.FirBlocksSkippedForTest}.");
    }

    private static EbuR128TrackAnalysis Analyze(int sampleRate, int channels, float[] samples, int[] chunkSizes)
    {
        var analyzer = new EbuR128Analyzer(sampleRate, channels);
        int offset = 0;
        int chunkIdx = 0;
        while (offset < samples.Length)
        {
            int count = Math.Min(chunkSizes[chunkIdx++ % chunkSizes.Length], samples.Length - offset);
            analyzer.Process(samples.AsSpan(offset, count));
            offset += count;
        }

        return analyzer.Complete();
    }

    private static void AssertMatchesOracle(int sampleRate, int channels, float[] samples, int[] chunkSizes, string label)
    {
        var analyzer = new EbuR128Analyzer(sampleRate, channels);
        var oracle = new ScalarReferenceEbuR128Analyzer(sampleRate, channels);

        int offset = 0;
        int chunkIdx = 0;
        while (offset < samples.Length)
        {
            int count = Math.Min(chunkSizes[chunkIdx++ % chunkSizes.Length], samples.Length - offset);
            ReadOnlySpan<float> slice = samples.AsSpan(offset, count);
            analyzer.Process(slice);
            oracle.Process(slice);
            offset += count;
        }

        EbuR128TrackAnalysis actual = analyzer.Complete();
        EbuR128TrackAnalysis expected = oracle.Complete();
        AssertAnalysisClose(expected, actual, label);
    }

    private static void AssertAnalysisClose(EbuR128TrackAnalysis expected, EbuR128TrackAnalysis actual, string label)
    {
        Assert.Equal(expected.IntegratedLufs.HasValue, actual.IntegratedLufs.HasValue);
        if (expected.IntegratedLufs.HasValue && actual.IntegratedLufs.HasValue)
        {
            double lufsErr = Math.Abs(expected.IntegratedLufs.Value - actual.IntegratedLufs.Value);
            Assert.True(lufsErr <= MaxAllowedError,
                $"[{label}] LUFS mismatch: expected={expected.IntegratedLufs.Value:G17}, actual={actual.IntegratedLufs.Value:G17}, err={lufsErr:E3}");
        }

        Assert.Equal(expected.ReplayGain2Db.HasValue, actual.ReplayGain2Db.HasValue);
        if (expected.ReplayGain2Db.HasValue && actual.ReplayGain2Db.HasValue)
        {
            double gainErr = Math.Abs(expected.ReplayGain2Db.Value - actual.ReplayGain2Db.Value);
            Assert.True(gainErr <= MaxAllowedError,
                $"[{label}] ReplayGain2Db mismatch: expected={expected.ReplayGain2Db.Value:G17}, actual={actual.ReplayGain2Db.Value:G17}, err={gainErr:E3}");
        }

        double tpErr = Math.Abs(expected.TruePeak - actual.TruePeak);
        Assert.True(tpErr <= MaxAllowedError,
            $"[{label}] TruePeak mismatch: expected={expected.TruePeak:G17}, actual={actual.TruePeak:G17}, err={tpErr:E3}");

        Assert.Equal(expected.GatedBlockEnergies.Length, actual.GatedBlockEnergies.Length);
        for (int i = 0; i < expected.GatedBlockEnergies.Length; i++)
        {
            double blockErr = Math.Abs(expected.GatedBlockEnergies[i] - actual.GatedBlockEnergies[i]);
            Assert.True(blockErr <= MaxAllowedError,
                $"[{label}] Block[{i}] energy mismatch: expected={expected.GatedBlockEnergies[i]:G17}, actual={actual.GatedBlockEnergies[i]:G17}, err={blockErr:E3}");
        }
    }

    private static float[] GenerateDynamicStereoSignal(int sampleRate, double durationSeconds)
    {
        int frames = (int)Math.Round(sampleRate * durationSeconds);
        float[] buffer = new float[frames * 2];
        for (int n = 0; n < frames; n++)
        {
            double t = (double)n / sampleRate;
            double env = 0.05 + 0.55 * (0.5 - 0.5 * Math.Cos(2.0 * Math.PI * 0.8 * t));
            if ((n / (sampleRate / 4)) % 5 == 2)
            {
                env = 0.002; // Quiet interlude exercises L1 early-out inside dynamic audio.
            }

            double left = env * (0.6 * Math.Sin(2.0 * Math.PI * 440.0 * t) + 0.4 * Math.Sin(2.0 * Math.PI * 2200.0 * t + 0.3));
            double right = env * (0.5 * Math.Sin(2.0 * Math.PI * 660.0 * t + 0.7) + 0.5 * Math.Sin(2.0 * Math.PI * 3300.0 * t));
            buffer[n * 2] = (float)left;
            buffer[n * 2 + 1] = (float)right;
        }

        return buffer;
    }

    private static float[] GenerateDynamicMonoSignal(int sampleRate, double durationSeconds)
    {
        int frames = (int)Math.Round(sampleRate * durationSeconds);
        float[] buffer = new float[frames];
        for (int n = 0; n < frames; n++)
        {
            double t = (double)n / sampleRate;
            double env = (n / (sampleRate / 5)) % 4 == 1 ? 0.01 : 0.45;
            buffer[n] = (float)(env * (0.7 * Math.Sin(2.0 * Math.PI * 997.0 * t) + 0.3 * Math.Sin(2.0 * Math.PI * 4100.0 * t)));
        }

        return buffer;
    }

    private static float[] GenerateFullScaleMultitone(int sampleRate, int channels, double durationSeconds)
    {
        int frames = (int)Math.Round(sampleRate * durationSeconds);
        float[] buffer = new float[frames * channels];
        for (int n = 0; n < frames; n++)
        {
            double t = (double)n / sampleRate;
            double wave = 0.45 * Math.Sin(2.0 * Math.PI * 997.0 * t)
                        + 0.35 * Math.Sin(2.0 * Math.PI * 5513.0 * t + 0.4)
                        + 0.20 * Math.Sin(2.0 * Math.PI * Math.Min(11_025.0, sampleRate * 0.24) * t + 0.9);
            for (int ch = 0; ch < channels; ch++)
            {
                buffer[n * channels + ch] = (float)(wave * (ch % 2 == 0 ? 1.0 : -0.97));
            }
        }

        return buffer;
    }

    private static float[] GenerateInterSampleSine(int sampleRate, int channels, double durationSeconds, double frequencyHz)
    {
        int frames = (int)Math.Round(sampleRate * durationSeconds);
        float[] buffer = new float[frames * channels];
        for (int n = 0; n < frames; n++)
        {
            float sample = (float)(0.99 * Math.Sin(2.0 * Math.PI * frequencyHz * n / sampleRate + Math.PI / 4.0));
            for (int ch = 0; ch < channels; ch++)
            {
                buffer[n * channels + ch] = ch % 2 == 0 ? sample : -sample;
            }
        }

        return buffer;
    }

    private static float[] GenerateSurround6ChSignal(int sampleRate, double durationSeconds)
    {
        int frames = (int)Math.Round(sampleRate * durationSeconds);
        float[] buffer = new float[frames * 6];
        double[] freqs = [440.0, 660.0, 1000.0, 80.0, 1500.0, 2200.0];
        double[] amps = [0.25, 0.25, 0.2, 0.8, 0.3, 0.3];
        for (int n = 0; n < frames; n++)
        {
            double t = (double)n / sampleRate;
            double env = (n / (sampleRate / 4)) % 3 == 1 ? 0.02 : 1.0;
            int offset = n * 6;
            for (int ch = 0; ch < 6; ch++)
            {
                buffer[offset + ch] = (float)(env * amps[ch] * Math.Sin(2.0 * Math.PI * freqs[ch] * t + ch * 0.5));
            }
        }

        return buffer;
    }

    private static void InjectNonFiniteSamples(float[] samples, int channels)
    {
        int[] offsets = [0, 1, 13, 255, 256, 511, 512, samples.Length / 2, samples.Length - channels - 1, samples.Length - 1];
        float[] values = [float.NaN, float.PositiveInfinity, float.NegativeInfinity];
        for (int i = 0; i < offsets.Length; i++)
        {
            int idx = Math.Clamp(offsets[i], 0, samples.Length - 1);
            samples[idx] = values[i % values.Length];
        }
    }

    /// <summary>
    /// Independent naive scalar ITU-R BS.1770-5 reference oracle (no SIMD, no L1 early-out,
    /// no stereo registerization) used strictly for numerical equivalence verification.
    /// </summary>
    private sealed class ScalarReferenceEbuR128Analyzer
    {
        private const double ReferenceLoudnessLufs = -18.0;
        private const double AbsoluteGateLufs = -70.0;
        private const double RelativeGateOffsetLu = 10.0;
        private const double LoudnessOffset = -0.691;
        private const double MinimumFilterSampleRate = 8000.0;
        private const double MaxNyquistDivisor = 2.2;
        private const double SurroundWeight = 1.41;
        private const int SubBlocksPerBlock = 4;
        private const int TapsPerPhase = 12;
        private const int FlushFrames = TapsPerPhase - 1;

        private static readonly int[] FourXPhases = [0, 1, 2, 3];
        private static readonly int[] TwoXPhases = [0, 2];
        private static readonly double[][] FirPhases = CreateNormalizedFirPhases();

        private readonly int _channels;
        private readonly int _hopFrames;
        private readonly long _blockFrames;
        private readonly double[] _weights;
        private readonly ScalarBiquad[] _stage1;
        private readonly ScalarBiquad[] _stage2;
        private readonly double[] _subBlockSumSq;
        private readonly double[] _recentSubBlocks = new double[SubBlocksPerBlock];
        private readonly List<double> _gatedBlocks = [];
        private readonly int[] _activePhases;
        private readonly double[] _delay;
        private readonly int[] _writeIdx;

        private int _chCursor;
        private int _framesInSub;
        private int _subRingIdx;
        private long _completedSubBlocks;
        private long _totalFrames;
        private double _truePeak;

        public ScalarReferenceEbuR128Analyzer(int sampleRate, int channels)
        {
            _channels = channels;
            _hopFrames = Math.Max(1, (int)Math.Round(sampleRate * 0.1));
            _blockFrames = (long)_hopFrames * SubBlocksPerBlock;
            _weights = CreateWeights(channels);

            var s1 = CreateStage1(sampleRate);
            var s2 = CreateStage2(sampleRate);
            _stage1 = new ScalarBiquad[channels];
            _stage2 = new ScalarBiquad[channels];
            for (int ch = 0; ch < channels; ch++)
            {
                _stage1[ch] = new ScalarBiquad(s1);
                _stage2[ch] = new ScalarBiquad(s2);
            }

            _subBlockSumSq = new double[channels];
            _activePhases = sampleRate <= 48_000 ? FourXPhases : sampleRate <= 96_000 ? TwoXPhases : [];
            _delay = _activePhases.Length > 0 ? new double[channels * TapsPerPhase] : [];
            _writeIdx = _activePhases.Length > 0 ? new int[channels] : [];
        }

        public void Process(ReadOnlySpan<float> interleavedSamples)
        {
            for (int i = 0; i < interleavedSamples.Length; i++)
            {
                float raw = interleavedSamples[i];
                double sample = float.IsFinite(raw) ? raw : 0.0;
                int ch = _chCursor;

                UpdateTruePeak(ch, sample);

                double w = _stage1[ch].Process(sample);
                w = _stage2[ch].Process(w);
                _subBlockSumSq[ch] += w * w;

                ch++;
                if (ch == _channels)
                {
                    _chCursor = 0;
                    _totalFrames++;
                    _framesInSub++;
                    if (_framesInSub == _hopFrames)
                    {
                        FinalizeSubBlock();
                    }
                }
                else
                {
                    _chCursor = ch;
                }
            }
        }

        public EbuR128TrackAnalysis Complete()
        {
            if (_activePhases.Length > 0)
            {
                for (int frame = 0; frame < FlushFrames; frame++)
                {
                    for (int ch = 0; ch < _channels; ch++)
                    {
                        UpdateTruePeak(ch, 0.0);
                    }
                }
            }

            if (_totalFrames > 0 && _totalFrames < _blockFrames)
            {
                double weightedSumSq = 0.0;
                for (int k = 0; k < _completedSubBlocks; k++)
                {
                    weightedSumSq += _recentSubBlocks[k] * _hopFrames;
                }

                for (int ch = 0; ch < _channels; ch++)
                {
                    weightedSumSq += _weights[ch] * _subBlockSumSq[ch];
                }

                double shortEnergy = weightedSumSq / _totalFrames;
                if (IsAboveAbsoluteGate(shortEnergy))
                {
                    _gatedBlocks.Add(shortEnergy);
                }
            }

            double[] blocks = _gatedBlocks.ToArray();
            double? lufs = ComputeLufs(blocks);
            double? gain = lufs.HasValue ? ReferenceLoudnessLufs - lufs.Value : null;
            return new EbuR128TrackAnalysis(lufs, gain, _truePeak, blocks);
        }

        private void FinalizeSubBlock()
        {
            double energy = 0.0;
            for (int ch = 0; ch < _channels; ch++)
            {
                energy += _weights[ch] * (_subBlockSumSq[ch] / _hopFrames);
                _subBlockSumSq[ch] = 0.0;
            }

            _recentSubBlocks[_subRingIdx] = energy;
            _subRingIdx = (_subRingIdx + 1) & (SubBlocksPerBlock - 1);
            _completedSubBlocks++;
            _framesInSub = 0;

            if (_completedSubBlocks >= SubBlocksPerBlock)
            {
                double blockEnergy = 0.25 * (
                    _recentSubBlocks[0] + _recentSubBlocks[1] + _recentSubBlocks[2] + _recentSubBlocks[3]);
                if (IsAboveAbsoluteGate(blockEnergy))
                {
                    _gatedBlocks.Add(blockEnergy);
                }
            }
        }

        private void UpdateTruePeak(int ch, double sample)
        {
            double absSample = Math.Abs(sample);
            if (absSample > _truePeak)
            {
                _truePeak = absSample;
            }

            if (_activePhases.Length == 0)
            {
                return;
            }

            int baseOff = ch * TapsPerPhase;
            int wIdx = _writeIdx[ch];
            _delay[baseOff + wIdx] = sample;

            double maxPeak = _truePeak;
            foreach (int phase in _activePhases)
            {
                double[] coeffs = FirPhases[phase];
                double acc = 0.0;
                int idx = wIdx;
                for (int tap = 0; tap < TapsPerPhase; tap++)
                {
                    acc += coeffs[tap] * _delay[baseOff + idx];
                    if (--idx < 0)
                    {
                        idx = TapsPerPhase - 1;
                    }
                }

                double absOut = Math.Abs(acc);
                if (double.IsFinite(absOut) && absOut > maxPeak)
                {
                    maxPeak = absOut;
                }
            }

            _truePeak = maxPeak;
            if (++wIdx == TapsPerPhase)
            {
                wIdx = 0;
            }
            _writeIdx[ch] = wIdx;
        }

        private static double? ComputeLufs(double[] blocks)
        {
            List<double> absGated = [];
            double absSum = 0.0;
            foreach (double e in blocks)
            {
                if (IsAboveAbsoluteGate(e))
                {
                    absGated.Add(e);
                    absSum += e;
                }
            }

            if (absGated.Count == 0)
            {
                return null;
            }

            double meanAbs = absSum / absGated.Count;
            if (!(meanAbs > 0.0) || !double.IsFinite(meanAbs))
            {
                return null;
            }

            double relThreshold = EnergyToLufs(meanAbs) - RelativeGateOffsetLu;
            double relSum = 0.0;
            int relCount = 0;
            foreach (double e in absGated)
            {
                if (EnergyToLufs(e) > relThreshold)
                {
                    relSum += e;
                    relCount++;
                }
            }

            if (relCount == 0)
            {
                return null;
            }

            double meanRel = relSum / relCount;
            return meanRel > 0.0 && double.IsFinite(meanRel) ? EnergyToLufs(meanRel) : null;
        }

        private static bool IsAboveAbsoluteGate(double energy)
            => energy > 0.0 && double.IsFinite(energy) && EnergyToLufs(energy) > AbsoluteGateLufs;

        private static double EnergyToLufs(double energy)
            => LoudnessOffset + 10.0 * Math.Log10(energy);

        private static double[] CreateWeights(int channels)
        {
            double[] w = new double[channels];
            switch (channels)
            {
                case 1:
                    w[0] = 1.0;
                    break;
                case 2:
                    w[0] = 1.0;
                    w[1] = 1.0;
                    break;
                case 3:
                    w[0] = 1.0;
                    w[1] = 1.0;
                    w[2] = 1.0;
                    break;
                case 4:
                    w[0] = 1.0;
                    w[1] = 1.0;
                    w[2] = SurroundWeight;
                    w[3] = SurroundWeight;
                    break;
                case 5:
                    w[0] = 1.0;
                    w[1] = 1.0;
                    w[2] = 1.0;
                    w[3] = SurroundWeight;
                    w[4] = SurroundWeight;
                    break;
                default:
                    w[0] = 1.0;
                    w[1] = 1.0;
                    w[2] = 1.0;
                    w[3] = 0.0;
                    for (int ch = 4; ch < channels; ch++)
                    {
                        w[ch] = SurroundWeight;
                    }
                    break;
            }

            return w;
        }

        private static (double B0, double B1, double B2, double A1, double A2) CreateStage1(int sampleRate)
        {
            const double f0 = 1681.974450955533;
            const double dbGain = 3.999843853973347;
            const double q = 0.7071752369554196;
            const double vbExp = 0.4996667741545416;
            if (sampleRate < MinimumFilterSampleRate || f0 >= sampleRate / MaxNyquistDivisor)
            {
                return (1.0, 0.0, 0.0, 0.0, 0.0);
            }

            double k = Math.Tan(Math.PI * f0 / sampleRate);
            double k2 = k * k;
            double vh = Math.Pow(10.0, dbGain / 20.0);
            double vb = Math.Pow(vh, vbExp);
            double a0 = 1.0 + k / q + k2;
            return ((vh + vb * k / q + k2) / a0, 2.0 * (k2 - vh) / a0, (vh - vb * k / q + k2) / a0, 2.0 * (k2 - 1.0) / a0, (1.0 - k / q + k2) / a0);
        }

        private static (double B0, double B1, double B2, double A1, double A2) CreateStage2(int sampleRate)
        {
            const double f0 = 38.13547087602444;
            const double q = 0.5003270373238773;
            if (sampleRate < MinimumFilterSampleRate || f0 >= sampleRate / MaxNyquistDivisor)
            {
                return (1.0, 0.0, 0.0, 0.0, 0.0);
            }

            double k = Math.Tan(Math.PI * f0 / sampleRate);
            double k2 = k * k;
            double a0 = 1.0 + k / q + k2;
            return (1.0, -2.0, 1.0, 2.0 * (k2 - 1.0) / a0, (1.0 - k / q + k2) / a0);
        }

        private static double[][] CreateNormalizedFirPhases()
        {
            double[][] raw =
            [
                [0.0017089843750, 0.0109863281250, -0.0196533203125, 0.0332031250000, -0.0594482421875, 0.1373291015625, 0.9721679687500, -0.1022949218750, 0.0476074218750, -0.0266113281250, 0.0148925781250, -0.0083007812500],
                [-0.0291748046875, 0.0292968750000, -0.0517578125000, 0.0891113281250, -0.1665039062500, 0.4650878906250, 0.7797851562500, -0.2003173828125, 0.1015625000000, -0.0582275390625, 0.0330810546875, -0.0189208984375],
                [-0.0189208984375, 0.0330810546875, -0.0582275390625, 0.1015625000000, -0.2003173828125, 0.7797851562500, 0.4650878906250, -0.1665039062500, 0.0891113281250, -0.0517578125000, 0.0292968750000, -0.0291748046875],
                [-0.0083007812500, 0.0148925781250, -0.0266113281250, 0.0476074218750, -0.1022949218750, 0.9721679687500, 0.1373291015625, -0.0594482421875, 0.0332031250000, -0.0196533203125, 0.0109863281250, 0.0017089843750]
            ];

            double[][] normalized = new double[raw.Length][];
            for (int p = 0; p < raw.Length; p++)
            {
                double sum = 0.0;
                for (int t = 0; t < raw[p].Length; t++)
                {
                    sum += raw[p][t];
                }

                normalized[p] = new double[raw[p].Length];
                for (int t = 0; t < raw[p].Length; t++)
                {
                    normalized[p][t] = raw[p][t] / sum;
                }
            }

            return normalized;
        }

        private struct ScalarBiquad((double B0, double B1, double B2, double A1, double A2) c)
        {
            private double _z1;
            private double _z2;

            public double Process(double input)
            {
                double output = c.B0 * input + _z1;
                if (!double.IsFinite(output))
                {
                    _z1 = 0.0;
                    _z2 = 0.0;
                    return 0.0;
                }

                double nextZ1 = c.B1 * input - c.A1 * output + _z2;
                double nextZ2 = c.B2 * input - c.A2 * output;
                if (!double.IsFinite(nextZ1) || !double.IsFinite(nextZ2))
                {
                    _z1 = 0.0;
                    _z2 = 0.0;
                    return 0.0;
                }

                _z1 = nextZ1;
                _z2 = nextZ2;
                return output;
            }
        }
    }
}
