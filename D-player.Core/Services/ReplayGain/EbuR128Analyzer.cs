using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// Single-track ITU-R BS.1770-5 loudness and true-peak analysis result.
/// </summary>
public sealed record EbuR128TrackAnalysis(
    double? IntegratedLufs,
    double? ReplayGain2Db,
    double TruePeak,
    double[] GatedBlockEnergies);

/// <summary>
/// Pure managed ITU-R BS.1770-5 / EBU R 128 loudness and 4x oversampled true-peak analyzer.
/// </summary>
public sealed class EbuR128Analyzer
{
    public const double ReferenceLoudnessLufs = -18.0;

    private const double AbsoluteGateLufs = -70.0;
    private const double RelativeGateOffsetLu = 10.0;
    private const double LoudnessOffset = -0.691;
    private const double MinimumFilterSampleRate = 8000.0;
    private const double MaxNyquistDivisor = 2.2;
    private const double SurroundWeight = 1.41;
    private const uint FloatExponentMask = 0x7F80_0000u;

    private const double Stage1FreqHz = 1681.974450955533;
    private const double Stage1GainDb = 3.999843853973347;
    private const double Stage1Q = 0.7071752369554196;
    private const double Stage1VbExponent = 0.4996667741545416;
    private const double Stage2FreqHz = 38.13547087602444;
    private const double Stage2Q = 0.5003270373238773;

    private const int SubBlocksPerBlock = 4;
    private const int BlockScratchLength = EbuR128TruePeakEngine.FlushFrames + EbuR128TruePeakEngine.MaxBlockFrames;

    private readonly int _channels;
    private readonly int _hopFrames;
    private readonly long _blockFrames;
    private readonly double[] _channelWeights;
    private readonly BiquadFilter[] _stage1Filters;
    private readonly BiquadFilter[] _stage2Filters;
    private readonly double[] _subBlockSumSq;
    private readonly double[] _recentSubBlockEnergies = new double[SubBlocksPerBlock];
    private readonly List<double> _gatedBlockEnergies = [];
    private readonly EbuR128TruePeakEngine _truePeakEngine;
    private readonly double[] _workPrimary;
    private readonly double[] _workSecondary;

    private int _channelCursor;
    private int _framesInSubBlock;
    private int _subBlockRingIndex;
    private long _completedSubBlocks;
    private long _totalFrames;
    private bool _completed;
    private EbuR128TrackAnalysis? _completedResult;

    internal long FirBlocksSkippedForTest => _truePeakEngine.FirBlocksSkipped;

    public EbuR128Analyzer(int sampleRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);

        _channels = channels;
        _hopFrames = Math.Max(1, (int)Math.Round(sampleRate * 0.1));
        _blockFrames = (long)_hopFrames * SubBlocksPerBlock;
        _channelWeights = CreateChannelWeights(channels);

        BiquadCoefficients stage1 = CreateStage1Coefficients(sampleRate);
        BiquadCoefficients stage2 = CreateStage2Coefficients(sampleRate);
        _stage1Filters = new BiquadFilter[channels];
        _stage2Filters = new BiquadFilter[channels];
        for (int ch = 0; ch < channels; ch++)
        {
            _stage1Filters[ch] = new BiquadFilter(stage1);
            _stage2Filters[ch] = new BiquadFilter(stage2);
        }

        _subBlockSumSq = new double[channels];
        _truePeakEngine = new EbuR128TruePeakEngine(sampleRate, channels);
        _workPrimary = _truePeakEngine.UsesOversampling ? new double[BlockScratchLength] : [];
        _workSecondary = _truePeakEngine.UsesOversampling && channels == 2 ? new double[BlockScratchLength] : [];
    }

    public void Process(ReadOnlySpan<float> interleavedSamples)
    {
        if (_completed)
            throw new InvalidOperationException("Cannot process additional samples after Complete() has been called.");

        if (interleavedSamples.IsEmpty)
            return;

        ReadOnlySpan<float> remaining = interleavedSamples;
        if (_channelCursor != 0)
        {
            int alignCount = Math.Min(_channels - _channelCursor, remaining.Length);
            ProcessScalarSafe(remaining.Slice(0, alignCount));
            remaining = remaining.Slice(alignCount);
            if (remaining.IsEmpty)
                return;
        }

        int fullFrames = remaining.Length / _channels;
        if (fullFrames > 0)
        {
            int alignedLength = fullFrames * _channels;
            ReadOnlySpan<float> frameSpan = remaining.Slice(0, alignedLength);
            if (_channels == 2)
                ProcessStereoFrames(frameSpan, fullFrames);
            else
                ProcessStridedFrames(frameSpan, fullFrames, _channels);

            remaining = remaining.Slice(alignedLength);
        }

        if (!remaining.IsEmpty)
            ProcessScalarSafe(remaining);
    }

    public EbuR128TrackAnalysis Complete()
    {
        if (_completed && _completedResult is not null)
            return _completedResult;

        _completed = true;
        _truePeakEngine.Flush();

        if (_totalFrames > 0 && _totalFrames < _blockFrames)
        {
            double weightedSumSq = 0.0;
            for (int k = 0; k < _completedSubBlocks; k++)
                weightedSumSq += _recentSubBlockEnergies[k] * _hopFrames;
            for (int ch = 0; ch < _channels; ch++)
                weightedSumSq += _channelWeights[ch] * _subBlockSumSq[ch];

            double shortBlockEnergy = weightedSumSq / _totalFrames;
            if (IsAboveAbsoluteGate(shortBlockEnergy))
                _gatedBlockEnergies.Add(shortBlockEnergy);
        }

        double[] gatedBlocks = _gatedBlockEnergies.ToArray();
        double? integratedLufs = ComputeIntegratedLoudness(gatedBlocks);
        double? replayGain2Db = integratedLufs.HasValue
            ? ReferenceLoudnessLufs - integratedLufs.Value
            : null;

        _completedResult = new EbuR128TrackAnalysis(
            integratedLufs,
            replayGain2Db,
            _truePeakEngine.TruePeak,
            gatedBlocks);
        return _completedResult;
    }

    public static double? ComputeIntegratedLoudness(IEnumerable<double> gatedBlockEnergies)
    {
        ArgumentNullException.ThrowIfNull(gatedBlockEnergies);
        List<double> absGated = [];
        double absSum = 0.0;
        foreach (double energy in gatedBlockEnergies)
        {
            if (IsAboveAbsoluteGate(energy)) { absGated.Add(energy); absSum += energy; }
        }
        if (absGated.Count == 0) return null;
        double meanAbs = absSum / absGated.Count;
        if (!(meanAbs > 0.0) || !double.IsFinite(meanAbs)) return null;

        double relativeThresholdLufs = EnergyToLufs(meanAbs) - RelativeGateOffsetLu;
        double relSum = 0.0;
        int relCount = 0;
        foreach (double energy in absGated)
        {
            if (EnergyToLufs(energy) > relativeThresholdLufs) { relSum += energy; relCount++; }
        }
        if (relCount == 0) return null;
        double meanRel = relSum / relCount;
        if (!(meanRel > 0.0) || !double.IsFinite(meanRel)) return null;
        double result = EnergyToLufs(meanRel);
        return double.IsFinite(result) ? result : null;
    }

    public static double? ComputeAlbumReplayGain2Db(IEnumerable<EbuR128TrackAnalysis> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);

        List<double> combinedBlocks = [];
        foreach (EbuR128TrackAnalysis track in tracks)
        {
            if (track?.GatedBlockEnergies is { Length: > 0 } energies)
                combinedBlocks.AddRange(energies);
        }

        double? albumLufs = ComputeIntegratedLoudness(combinedBlocks);
        return albumLufs.HasValue
            ? ReferenceLoudnessLufs - albumLufs.Value
            : null;
    }

    private void ProcessStereoFrames(ReadOnlySpan<float> interleaved, int totalFrames)
    {
        ref BiquadFilter s1L = ref _stage1Filters[0];
        ref BiquadFilter s1R = ref _stage1Filters[1];
        ref BiquadFilter s2L = ref _stage2Filters[0];
        ref BiquadFilter s2R = ref _stage2Filters[1];
        double s1b0 = s1L.B0, s1b1 = s1L.B1, s1b2 = s1L.B2, s1a1 = s1L.A1, s1a2 = s1L.A2;
        double s2b0 = s2L.B0, s2b1 = s2L.B1, s2b2 = s2L.B2, s2a1 = s2L.A1, s2a2 = s2L.A2;
        bool useOversampling = _truePeakEngine.UsesOversampling;
        int offset = 0;

        while (totalFrames > 0)
        {
            int chunkFrames = Math.Min(totalFrames, Math.Min(_hopFrames - _framesInSubBlock, EbuR128TruePeakEngine.MaxBlockFrames));
            int chunkSamples = chunkFrames * 2;
            ReadOnlySpan<float> chunk = interleaved.Slice(offset, chunkSamples);

            if (!IsAllFinite(chunk))
            {
                ProcessScalarSafe(chunk);
                offset += chunkSamples;
                totalFrames -= chunkFrames;
                continue;
            }

            double s1z1L = s1L.Z1, s1z2L = s1L.Z2, s2z1L = s2L.Z1, s2z2L = s2L.Z2;
            double s1z1R = s1R.Z1, s1z2R = s1R.Z2, s2z1R = s2R.Z1, s2z2R = s2R.Z2;
            double sumSqL = _subBlockSumSq[0], sumSqR = _subBlockSumSq[1];
            double maxAbsL = 0.0, maxAbsR = 0.0;
            ref float srcRef = ref MemoryMarshal.GetReference(chunk);

            if (useOversampling)
            {
                Span<double> bufL = _workPrimary;
                Span<double> bufR = _workSecondary;
                _truePeakEngine.CopyHistoryTo(0, bufL);
                _truePeakEngine.CopyHistoryTo(1, bufR);
                ref double dstL = ref Unsafe.Add(ref MemoryMarshal.GetReference(bufL), EbuR128TruePeakEngine.FlushFrames);
                ref double dstR = ref Unsafe.Add(ref MemoryMarshal.GetReference(bufR), EbuR128TruePeakEngine.FlushFrames);
                for (int i = 0; i < chunkFrames; i++)
                {
                    double xL = Unsafe.Add(ref srcRef, i * 2);
                    double xR = Unsafe.Add(ref srcRef, i * 2 + 1);
                    Unsafe.Add(ref dstL, i) = xL;
                    Unsafe.Add(ref dstR, i) = xR;
                    double aL = Math.Abs(xL); if (aL > maxAbsL) maxAbsL = aL;
                    double aR = Math.Abs(xR); if (aR > maxAbsR) maxAbsR = aR;
                    double y1L = s1b0 * xL + s1z1L; s1z1L = s1b1 * xL - s1a1 * y1L + s1z2L; s1z2L = s1b2 * xL - s1a2 * y1L;
                    double wL = s2b0 * y1L + s2z1L; s2z1L = s2b1 * y1L - s2a1 * wL + s2z2L; s2z2L = s2b2 * y1L - s2a2 * wL;
                    sumSqL += wL * wL;
                    double y1R = s1b0 * xR + s1z1R; s1z1R = s1b1 * xR - s1a1 * y1R + s1z2R; s1z2R = s1b2 * xR - s1a2 * y1R;
                    double wR = s2b0 * y1R + s2z1R; s2z1R = s2b1 * y1R - s2a1 * wR + s2z2R; s2z2R = s2b2 * y1R - s2a2 * wR;
                    sumSqR += wR * wR;
                }

                _truePeakEngine.ProcessChannelWithPrefix(0, bufL, chunkFrames, maxAbsL);
                _truePeakEngine.ProcessChannelWithPrefix(1, bufR, chunkFrames, maxAbsR);
            }
            else
            {
                for (int i = 0; i < chunkFrames; i++)
                {
                    double xL = Unsafe.Add(ref srcRef, i * 2);
                    double xR = Unsafe.Add(ref srcRef, i * 2 + 1);
                    double aL = Math.Abs(xL); if (aL > maxAbsL) maxAbsL = aL;
                    double aR = Math.Abs(xR); if (aR > maxAbsR) maxAbsR = aR;
                    double y1L = s1b0 * xL + s1z1L; s1z1L = s1b1 * xL - s1a1 * y1L + s1z2L; s1z2L = s1b2 * xL - s1a2 * y1L;
                    double wL = s2b0 * y1L + s2z1L; s2z1L = s2b1 * y1L - s2a1 * wL + s2z2L; s2z2L = s2b2 * y1L - s2a2 * wL;
                    sumSqL += wL * wL;
                    double y1R = s1b0 * xR + s1z1R; s1z1R = s1b1 * xR - s1a1 * y1R + s1z2R; s1z2R = s1b2 * xR - s1a2 * y1R;
                    double wR = s2b0 * y1R + s2z1R; s2z1R = s2b1 * y1R - s2a1 * wR + s2z2R; s2z2R = s2b2 * y1R - s2a2 * wR;
                    sumSqR += wR * wR;
                }

                _truePeakEngine.UpdateSamplePeakOnly(maxAbsL > maxAbsR ? maxAbsL : maxAbsR);
            }

            s1L.Z1 = s1z1L; s1L.Z2 = s1z2L; s2L.Z1 = s2z1L; s2L.Z2 = s2z2L;
            s1R.Z1 = s1z1R; s1R.Z2 = s1z2R; s2R.Z1 = s2z1R; s2R.Z2 = s2z2R;
            _subBlockSumSq[0] = sumSqL;
            _subBlockSumSq[1] = sumSqR;
            AdvanceFrameCounters(chunkFrames);

            offset += chunkSamples;
            totalFrames -= chunkFrames;
        }
    }

    private void ProcessStridedFrames(ReadOnlySpan<float> interleaved, int totalFrames, int channels)
    {
        bool useOversampling = _truePeakEngine.UsesOversampling;
        int offset = 0;

        while (totalFrames > 0)
        {
            int chunkFrames = Math.Min(totalFrames, Math.Min(_hopFrames - _framesInSubBlock, EbuR128TruePeakEngine.MaxBlockFrames));
            int chunkSamples = chunkFrames * channels;
            ReadOnlySpan<float> chunk = interleaved.Slice(offset, chunkSamples);

            if (!IsAllFinite(chunk))
            {
                ProcessScalarSafe(chunk);
                offset += chunkSamples;
                totalFrames -= chunkFrames;
                continue;
            }

            ref float srcRef = ref MemoryMarshal.GetReference(chunk);
            for (int ch = 0; ch < channels; ch++)
            {
                ref BiquadFilter s1 = ref _stage1Filters[ch];
                ref BiquadFilter s2 = ref _stage2Filters[ch];
                double s1b0 = s1.B0, s1b1 = s1.B1, s1b2 = s1.B2, s1a1 = s1.A1, s1a2 = s1.A2;
                double s2b0 = s2.B0, s2b1 = s2.B1, s2b2 = s2.B2, s2a1 = s2.A1, s2a2 = s2.A2;
                double s1z1 = s1.Z1, s1z2 = s1.Z2, s2z1 = s2.Z1, s2z2 = s2.Z2;
                double sumSq = _subBlockSumSq[ch];
                double maxAbs = 0.0;
                int srcIdx = ch;

                if (useOversampling)
                {
                    Span<double> buf = _workPrimary;
                    _truePeakEngine.CopyHistoryTo(ch, buf);
                    ref double dst = ref Unsafe.Add(ref MemoryMarshal.GetReference(buf), EbuR128TruePeakEngine.FlushFrames);
                    for (int i = 0; i < chunkFrames; i++, srcIdx += channels)
                    {
                        double x = Unsafe.Add(ref srcRef, srcIdx);
                        Unsafe.Add(ref dst, i) = x;
                        double a = Math.Abs(x); if (a > maxAbs) maxAbs = a;
                        double y1 = s1b0 * x + s1z1; s1z1 = s1b1 * x - s1a1 * y1 + s1z2; s1z2 = s1b2 * x - s1a2 * y1;
                        double w = s2b0 * y1 + s2z1; s2z1 = s2b1 * y1 - s2a1 * w + s2z2; s2z2 = s2b2 * y1 - s2a2 * w;
                        sumSq += w * w;
                    }

                    _truePeakEngine.ProcessChannelWithPrefix(ch, buf, chunkFrames, maxAbs);
                }
                else
                {
                    for (int i = 0; i < chunkFrames; i++, srcIdx += channels)
                    {
                        double x = Unsafe.Add(ref srcRef, srcIdx);
                        double a = Math.Abs(x); if (a > maxAbs) maxAbs = a;
                        double y1 = s1b0 * x + s1z1; s1z1 = s1b1 * x - s1a1 * y1 + s1z2; s1z2 = s1b2 * x - s1a2 * y1;
                        double w = s2b0 * y1 + s2z1; s2z1 = s2b1 * y1 - s2a1 * w + s2z2; s2z2 = s2b2 * y1 - s2a2 * w;
                        sumSq += w * w;
                    }

                    _truePeakEngine.UpdateSamplePeakOnly(maxAbs);
                }

                s1.Z1 = s1z1; s1.Z2 = s1z2; s2.Z1 = s2z1; s2.Z2 = s2z2;
                _subBlockSumSq[ch] = sumSq;
            }

            AdvanceFrameCounters(chunkFrames);
            offset += chunkSamples;
            totalFrames -= chunkFrames;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AdvanceFrameCounters(int chunkFrames)
    {
        _totalFrames += chunkFrames;
        _framesInSubBlock += chunkFrames;
        if (_framesInSubBlock == _hopFrames)
            FinalizeSubBlock();
    }

    private void ProcessScalarSafe(ReadOnlySpan<float> interleavedSamples)
    {
        for (int i = 0; i < interleavedSamples.Length; i++)
        {
            float raw = interleavedSamples[i];
            double sample = float.IsFinite(raw) ? raw : 0.0;
            int ch = _channelCursor;

            _truePeakEngine.ProcessSingleSample(ch, sample);
            double weighted = _stage2Filters[ch].Process(_stage1Filters[ch].Process(sample));
            _subBlockSumSq[ch] += weighted * weighted;

            if (++ch == _channels)
            {
                _channelCursor = 0;
                AdvanceFrameCounters(1);
            }
            else
            {
                _channelCursor = ch;
            }
        }
    }

    private void FinalizeSubBlock()
    {
        double subBlockEnergy = 0.0;
        for (int ch = 0; ch < _channels; ch++)
        {
            subBlockEnergy += _channelWeights[ch] * (_subBlockSumSq[ch] / _hopFrames);
            _subBlockSumSq[ch] = 0.0;
        }

        _recentSubBlockEnergies[_subBlockRingIndex] = subBlockEnergy;
        _subBlockRingIndex = (_subBlockRingIndex + 1) & (SubBlocksPerBlock - 1);
        _completedSubBlocks++;
        _framesInSubBlock = 0;

        if (_completedSubBlocks >= SubBlocksPerBlock)
        {
            double blockEnergy = 0.25 * (
                _recentSubBlockEnergies[0] + _recentSubBlockEnergies[1] +
                _recentSubBlockEnergies[2] + _recentSubBlockEnergies[3]);
            if (IsAboveAbsoluteGate(blockEnergy))
                _gatedBlockEnergies.Add(blockEnergy);
        }
    }

    private static bool IsAllFinite(ReadOnlySpan<float> samples)
    {
        ReadOnlySpan<uint> bits = MemoryMarshal.Cast<float, uint>(samples);
        int i = 0;
        ref uint bitsRef = ref MemoryMarshal.GetReference(bits);

        if (Vector256.IsHardwareAccelerated && bits.Length >= Vector256<uint>.Count)
        {
            Vector256<uint> mask = Vector256.Create(FloatExponentMask);
            for (int end = bits.Length - Vector256<uint>.Count; i <= end; i += Vector256<uint>.Count)
            {
                if (Vector256.EqualsAny(Vector256.BitwiseAnd(Vector256.LoadUnsafe(ref bitsRef, (nuint)i), mask), mask))
                    return false;
            }
        }
        else if (Vector128.IsHardwareAccelerated && bits.Length >= Vector128<uint>.Count)
        {
            Vector128<uint> mask = Vector128.Create(FloatExponentMask);
            for (int end = bits.Length - Vector128<uint>.Count; i <= end; i += Vector128<uint>.Count)
            {
                if (Vector128.EqualsAny(Vector128.BitwiseAnd(Vector128.LoadUnsafe(ref bitsRef, (nuint)i), mask), mask))
                    return false;
            }
        }

        for (; i < bits.Length; i++)
        {
            if ((bits[i] & FloatExponentMask) == FloatExponentMask)
                return false;
        }

        return true;
    }

    private static bool IsAboveAbsoluteGate(double energy)
        => energy > 0.0 && double.IsFinite(energy) && EnergyToLufs(energy) > AbsoluteGateLufs;

    private static double EnergyToLufs(double energy)
        => LoudnessOffset + 10.0 * Math.Log10(energy);

    private static double[] CreateChannelWeights(int channels)
    {
        double[] weights = new double[channels];
        Array.Fill(weights, 1.0, 0, Math.Min(channels, 3));
        if (channels == 4) { weights[2] = SurroundWeight; weights[3] = SurroundWeight; }
        else if (channels == 5) { weights[3] = SurroundWeight; weights[4] = SurroundWeight; }
        else if (channels >= 6) { weights[3] = 0.0; Array.Fill(weights, SurroundWeight, 4, channels - 4); }
        return weights;
    }

    private static BiquadCoefficients CreateStage1Coefficients(int sampleRate)
    {
        if (sampleRate < MinimumFilterSampleRate || Stage1FreqHz >= sampleRate / MaxNyquistDivisor)
            return BiquadCoefficients.Bypass;

        double k = Math.Tan(Math.PI * Stage1FreqHz / sampleRate);
        double k2 = k * k;
        double vh = Math.Pow(10.0, Stage1GainDb / 20.0);
        double vb = Math.Pow(vh, Stage1VbExponent);
        double a0 = 1.0 + k / Stage1Q + k2;
        return new BiquadCoefficients(
            (vh + vb * k / Stage1Q + k2) / a0,
            2.0 * (k2 - vh) / a0,
            (vh - vb * k / Stage1Q + k2) / a0,
            2.0 * (k2 - 1.0) / a0,
            (1.0 - k / Stage1Q + k2) / a0);
    }

    private static BiquadCoefficients CreateStage2Coefficients(int sampleRate)
    {
        if (sampleRate < MinimumFilterSampleRate || Stage2FreqHz >= sampleRate / MaxNyquistDivisor)
            return BiquadCoefficients.Bypass;

        double k = Math.Tan(Math.PI * Stage2FreqHz / sampleRate);
        double k2 = k * k;
        double a0 = 1.0 + k / Stage2Q + k2;
        return new BiquadCoefficients(1.0, -2.0, 1.0, 2.0 * (k2 - 1.0) / a0, (1.0 - k / Stage2Q + k2) / a0);
    }

    private readonly record struct BiquadCoefficients(double B0, double B1, double B2, double A1, double A2)
    {
        public static BiquadCoefficients Bypass => new(1.0, 0.0, 0.0, 0.0, 0.0);
    }

    private struct BiquadFilter(BiquadCoefficients coefficients)
    {
        public readonly double B0 = coefficients.B0;
        public readonly double B1 = coefficients.B1;
        public readonly double B2 = coefficients.B2;
        public readonly double A1 = coefficients.A1;
        public readonly double A2 = coefficients.A2;
        public double Z1;
        public double Z2;

        // Direct Form II Transposed: y[n] = b0*x[n] + b1*x[n-1] + b2*x[n-2] - a1*y[n-1] - a2*y[n-2].
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double Process(double input)
        {
            double output = B0 * input + Z1;
            if (!double.IsFinite(output)) { Z1 = 0.0; Z2 = 0.0; return 0.0; }
            double nextZ1 = B1 * input - A1 * output + Z2;
            double nextZ2 = B2 * input - A2 * output;
            if (!double.IsFinite(nextZ1) || !double.IsFinite(nextZ2)) { Z1 = 0.0; Z2 = 0.0; return 0.0; }
            Z1 = nextZ1;
            Z2 = nextZ2;
            return output;
        }
    }
}
