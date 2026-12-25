using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// Block-oriented ITU-R BS.1770-5 4x/2x/1x true-peak engine with mathematically exact
/// L1-norm block early-out and transposed SIMD polyphase FIR evaluation (non-FMA).
/// </summary>
internal sealed class EbuR128TruePeakEngine
{
    internal const int TapsPerPhase = 12;
    internal const int FlushFrames = TapsPerPhase - 1;
    internal const int MaxBlockFrames = 256;

    // Standard 48-tap 4-phase polyphase FIR coefficients from ITU-R BS.1770-4/5 Annex 2,
    // normalized per phase so each phase has unity DC gain.
    private static readonly double[][] FirPhases = CreateNormalizedFirPhases();

    /// <summary>
    /// Exact maximum L1 norm across the 4 normalized polyphase FIR phases:
    /// max_p sum_{k=0..11} |h_p[k]| (~2.023). By Holder's inequality, any interpolated
    /// output over a block (including the 11-sample prefix) satisfies |y| &lt;= M_block * L1MaxNorm.
    /// </summary>
    internal static readonly double L1MaxNorm = ComputeL1MaxNorm(FirPhases);

    // Tiny IEEE-754 rounding guard (1e-14) ensures boundary ties never falsely skip a peak.
    private static readonly double L1EarlyOutBoundFactor = L1MaxNorm * (1.0 + 1e-14);

    // Transposed 4-phase FIR constants: lane p holds FirPhases[p][tap].
    private static readonly Vector256<double> C0_4x = Create4x(0);
    private static readonly Vector256<double> C1_4x = Create4x(1);
    private static readonly Vector256<double> C2_4x = Create4x(2);
    private static readonly Vector256<double> C3_4x = Create4x(3);
    private static readonly Vector256<double> C4_4x = Create4x(4);
    private static readonly Vector256<double> C5_4x = Create4x(5);
    private static readonly Vector256<double> C6_4x = Create4x(6);
    private static readonly Vector256<double> C7_4x = Create4x(7);
    private static readonly Vector256<double> C8_4x = Create4x(8);
    private static readonly Vector256<double> C9_4x = Create4x(9);
    private static readonly Vector256<double> C10_4x = Create4x(10);
    private static readonly Vector256<double> C11_4x = Create4x(11);

    // Transposed 2-lane pairs for 4x fallback when only Vector128<double> is accelerated.
    private static readonly Vector128<double> C0_4xLo = CreatePair(0, 1, 0);
    private static readonly Vector128<double> C1_4xLo = CreatePair(0, 1, 1);
    private static readonly Vector128<double> C2_4xLo = CreatePair(0, 1, 2);
    private static readonly Vector128<double> C3_4xLo = CreatePair(0, 1, 3);
    private static readonly Vector128<double> C4_4xLo = CreatePair(0, 1, 4);
    private static readonly Vector128<double> C5_4xLo = CreatePair(0, 1, 5);
    private static readonly Vector128<double> C6_4xLo = CreatePair(0, 1, 6);
    private static readonly Vector128<double> C7_4xLo = CreatePair(0, 1, 7);
    private static readonly Vector128<double> C8_4xLo = CreatePair(0, 1, 8);
    private static readonly Vector128<double> C9_4xLo = CreatePair(0, 1, 9);
    private static readonly Vector128<double> C10_4xLo = CreatePair(0, 1, 10);
    private static readonly Vector128<double> C11_4xLo = CreatePair(0, 1, 11);

    private static readonly Vector128<double> C0_4xHi = CreatePair(2, 3, 0);
    private static readonly Vector128<double> C1_4xHi = CreatePair(2, 3, 1);
    private static readonly Vector128<double> C2_4xHi = CreatePair(2, 3, 2);
    private static readonly Vector128<double> C3_4xHi = CreatePair(2, 3, 3);
    private static readonly Vector128<double> C4_4xHi = CreatePair(2, 3, 4);
    private static readonly Vector128<double> C5_4xHi = CreatePair(2, 3, 5);
    private static readonly Vector128<double> C6_4xHi = CreatePair(2, 3, 6);
    private static readonly Vector128<double> C7_4xHi = CreatePair(2, 3, 7);
    private static readonly Vector128<double> C8_4xHi = CreatePair(2, 3, 8);
    private static readonly Vector128<double> C9_4xHi = CreatePair(2, 3, 9);
    private static readonly Vector128<double> C10_4xHi = CreatePair(2, 3, 10);
    private static readonly Vector128<double> C11_4xHi = CreatePair(2, 3, 11);

    // Transposed 2x oversampling constants (phases 0 and 2) for 48 kHz < sr <= 96 kHz.
    private static readonly Vector128<double> C0_2x = CreatePair(0, 2, 0);
    private static readonly Vector128<double> C1_2x = CreatePair(0, 2, 1);
    private static readonly Vector128<double> C2_2x = CreatePair(0, 2, 2);
    private static readonly Vector128<double> C3_2x = CreatePair(0, 2, 3);
    private static readonly Vector128<double> C4_2x = CreatePair(0, 2, 4);
    private static readonly Vector128<double> C5_2x = CreatePair(0, 2, 5);
    private static readonly Vector128<double> C6_2x = CreatePair(0, 2, 6);
    private static readonly Vector128<double> C7_2x = CreatePair(0, 2, 7);
    private static readonly Vector128<double> C8_2x = CreatePair(0, 2, 8);
    private static readonly Vector128<double> C9_2x = CreatePair(0, 2, 9);
    private static readonly Vector128<double> C10_2x = CreatePair(0, 2, 10);
    private static readonly Vector128<double> C11_2x = CreatePair(0, 2, 11);

    private readonly int _channels;
    private readonly OversamplingMode _mode;
    private readonly double[] _history;
    private readonly double[] _historyMaxAbs;
    private readonly double[] _singleSampleWork;

    private double _truePeak;
    private long _firBlocksSkipped;

    internal EbuR128TruePeakEngine(int sampleRate, int channels)
    {
        _channels = channels;
        _mode = sampleRate <= 48_000
            ? OversamplingMode.FourX
            : sampleRate <= 96_000
                ? OversamplingMode.TwoX
                : OversamplingMode.None;

        if (_mode != OversamplingMode.None)
        {
            _history = new double[channels * FlushFrames];
            _historyMaxAbs = new double[channels];
            _singleSampleWork = new double[TapsPerPhase];
        }
        else
        {
            _history = [];
            _historyMaxAbs = [];
            _singleSampleWork = [];
        }
    }

    internal bool UsesOversampling => _mode != OversamplingMode.None;
    internal double TruePeak => _truePeak;
    internal long FirBlocksSkipped => _firBlocksSkipped;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void UpdateSamplePeakOnly(double absSampleOrBlockMax)
    {
        if (absSampleOrBlockMax > _truePeak)
        {
            _truePeak = absSampleOrBlockMax;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CopyHistoryTo(int channel, Span<double> destinationPrefix)
    {
        _history.AsSpan(channel * FlushFrames, FlushFrames).CopyTo(destinationPrefix);
    }

    internal void ProcessSingleSample(int channel, double finiteSample)
    {
        double absSample = Math.Abs(finiteSample);
        if (absSample > _truePeak)
        {
            _truePeak = absSample;
        }

        if (_mode == OversamplingMode.None)
        {
            return;
        }

        Span<double> work = _singleSampleWork;
        CopyHistoryTo(channel, work);
        work[FlushFrames] = finiteSample;
        ProcessChannelWithPrefix(channel, work, sampleCount: 1, absSample);
    }

    internal void ProcessChannelWithPrefix(
        int channel,
        ReadOnlySpan<double> prefixAndSamples,
        int sampleCount,
        double samplesMaxAbs)
    {
        if (sampleCount <= 0)
        {
            return;
        }

        if (samplesMaxAbs > _truePeak)
        {
            _truePeak = samplesMaxAbs;
        }

        if (_mode == OversamplingMode.None)
        {
            return;
        }

        double histMax = _historyMaxAbs[channel];
        double blockMaxAbs = histMax > samplesMaxAbs ? histMax : samplesMaxAbs;
        double bound = blockMaxAbs * L1EarlyOutBoundFactor;
        if (double.IsFinite(bound) && bound <= _truePeak)
        {
            _firBlocksSkipped++;
        }
        else if (_mode == OversamplingMode.FourX)
        {
            RunFir4x(prefixAndSamples, sampleCount);
        }
        else
        {
            RunFir2x(prefixAndSamples, sampleCount);
        }

        UpdateHistory(channel, prefixAndSamples, sampleCount);
    }

    internal void Flush()
    {
        if (_mode == OversamplingMode.None)
        {
            return;
        }

        Span<double> flushBuffer = stackalloc double[FlushFrames + FlushFrames];
        flushBuffer.Slice(FlushFrames).Clear();
        for (int ch = 0; ch < _channels; ch++)
        {
            CopyHistoryTo(ch, flushBuffer);
            ProcessChannelWithPrefix(ch, flushBuffer, FlushFrames, samplesMaxAbs: 0.0);
        }
    }

    private void UpdateHistory(int channel, ReadOnlySpan<double> prefixAndSamples, int sampleCount)
    {
        Span<double> dst = _history.AsSpan(channel * FlushFrames, FlushFrames);
        prefixAndSamples.Slice(sampleCount, FlushFrames).CopyTo(dst);

        double maxAbs = 0.0;
        for (int i = 0; i < FlushFrames; i++)
        {
            double a = Math.Abs(dst[i]);
            if (a > maxAbs)
            {
                maxAbs = a;
            }
        }

        _historyMaxAbs[channel] = maxAbs;
    }

    private void RunFir4x(ReadOnlySpan<double> buf, int sampleCount)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            RunFir4xVector256(buf, sampleCount);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            RunFir4xVector128(buf, sampleCount);
        }
        else
        {
            RunFirScalar(buf, sampleCount, [0, 1, 2, 3]);
        }
    }

    private void RunFir2x(ReadOnlySpan<double> buf, int sampleCount)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            RunFir2xVector128(buf, sampleCount);
        }
        else
        {
            RunFirScalar(buf, sampleCount, [0, 2]);
        }
    }

    private void RunFir4xVector256(ReadOnlySpan<double> buf, int sampleCount)
    {
        Vector256<double> c0 = C0_4x, c1 = C1_4x, c2 = C2_4x, c3 = C3_4x;
        Vector256<double> c4 = C4_4x, c5 = C5_4x, c6 = C6_4x, c7 = C7_4x;
        Vector256<double> c8 = C8_4x, c9 = C9_4x, c10 = C10_4x, c11 = C11_4x;
        Vector256<double> maxVec = Vector256.Create(_truePeak);

        ref double bufRef = ref MemoryMarshal.GetReference(buf);
        for (int i = 0; i < sampleCount; i++)
        {
            ref double w = ref Unsafe.Add(ref bufRef, i);
            Vector256<double> acc = Vector256.Multiply(c0, Vector256.Create(Unsafe.Add(ref w, 11)));
            acc = Vector256.Add(acc, Vector256.Multiply(c1, Vector256.Create(Unsafe.Add(ref w, 10))));
            acc = Vector256.Add(acc, Vector256.Multiply(c2, Vector256.Create(Unsafe.Add(ref w, 9))));
            acc = Vector256.Add(acc, Vector256.Multiply(c3, Vector256.Create(Unsafe.Add(ref w, 8))));
            acc = Vector256.Add(acc, Vector256.Multiply(c4, Vector256.Create(Unsafe.Add(ref w, 7))));
            acc = Vector256.Add(acc, Vector256.Multiply(c5, Vector256.Create(Unsafe.Add(ref w, 6))));
            acc = Vector256.Add(acc, Vector256.Multiply(c6, Vector256.Create(Unsafe.Add(ref w, 5))));
            acc = Vector256.Add(acc, Vector256.Multiply(c7, Vector256.Create(Unsafe.Add(ref w, 4))));
            acc = Vector256.Add(acc, Vector256.Multiply(c8, Vector256.Create(Unsafe.Add(ref w, 3))));
            acc = Vector256.Add(acc, Vector256.Multiply(c9, Vector256.Create(Unsafe.Add(ref w, 2))));
            acc = Vector256.Add(acc, Vector256.Multiply(c10, Vector256.Create(Unsafe.Add(ref w, 1))));
            acc = Vector256.Add(acc, Vector256.Multiply(c11, Vector256.Create(w)));
            maxVec = Vector256.Max(maxVec, Vector256.Abs(acc));
        }

        double maxPeak = _truePeak;
        for (int lane = 0; lane < Vector256<double>.Count; lane++)
        {
            double v = maxVec.GetElement(lane);
            if (double.IsFinite(v) && v > maxPeak)
            {
                maxPeak = v;
            }
        }

        _truePeak = maxPeak;
    }

    private void RunFir4xVector128(ReadOnlySpan<double> buf, int sampleCount)
    {
        Vector128<double> lo0 = C0_4xLo, lo1 = C1_4xLo, lo2 = C2_4xLo, lo3 = C3_4xLo;
        Vector128<double> lo4 = C4_4xLo, lo5 = C5_4xLo, lo6 = C6_4xLo, lo7 = C7_4xLo;
        Vector128<double> lo8 = C8_4xLo, lo9 = C9_4xLo, lo10 = C10_4xLo, lo11 = C11_4xLo;

        Vector128<double> hi0 = C0_4xHi, hi1 = C1_4xHi, hi2 = C2_4xHi, hi3 = C3_4xHi;
        Vector128<double> hi4 = C4_4xHi, hi5 = C5_4xHi, hi6 = C6_4xHi, hi7 = C7_4xHi;
        Vector128<double> hi8 = C8_4xHi, hi9 = C9_4xHi, hi10 = C10_4xHi, hi11 = C11_4xHi;

        Vector128<double> maxVec = Vector128.Create(_truePeak);
        ref double bufRef = ref MemoryMarshal.GetReference(buf);
        for (int i = 0; i < sampleCount; i++)
        {
            ref double w = ref Unsafe.Add(ref bufRef, i);
            Vector128<double> s0 = Vector128.Create(Unsafe.Add(ref w, 11));
            Vector128<double> s1 = Vector128.Create(Unsafe.Add(ref w, 10));
            Vector128<double> s2 = Vector128.Create(Unsafe.Add(ref w, 9));
            Vector128<double> s3 = Vector128.Create(Unsafe.Add(ref w, 8));
            Vector128<double> s4 = Vector128.Create(Unsafe.Add(ref w, 7));
            Vector128<double> s5 = Vector128.Create(Unsafe.Add(ref w, 6));
            Vector128<double> s6 = Vector128.Create(Unsafe.Add(ref w, 5));
            Vector128<double> s7 = Vector128.Create(Unsafe.Add(ref w, 4));
            Vector128<double> s8 = Vector128.Create(Unsafe.Add(ref w, 3));
            Vector128<double> s9 = Vector128.Create(Unsafe.Add(ref w, 2));
            Vector128<double> s10 = Vector128.Create(Unsafe.Add(ref w, 1));
            Vector128<double> s11 = Vector128.Create(w);

            Vector128<double> accLo = Vector128.Multiply(lo0, s0);
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo1, s1));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo2, s2));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo3, s3));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo4, s4));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo5, s5));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo6, s6));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo7, s7));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo8, s8));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo9, s9));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo10, s10));
            accLo = Vector128.Add(accLo, Vector128.Multiply(lo11, s11));

            Vector128<double> accHi = Vector128.Multiply(hi0, s0);
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi1, s1));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi2, s2));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi3, s3));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi4, s4));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi5, s5));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi6, s6));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi7, s7));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi8, s8));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi9, s9));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi10, s10));
            accHi = Vector128.Add(accHi, Vector128.Multiply(hi11, s11));

            maxVec = Vector128.Max(maxVec, Vector128.Abs(accLo));
            maxVec = Vector128.Max(maxVec, Vector128.Abs(accHi));
        }

        UpdatePeakFromVector128(maxVec);
    }

    private void RunFir2xVector128(ReadOnlySpan<double> buf, int sampleCount)
    {
        Vector128<double> c0 = C0_2x, c1 = C1_2x, c2 = C2_2x, c3 = C3_2x;
        Vector128<double> c4 = C4_2x, c5 = C5_2x, c6 = C6_2x, c7 = C7_2x;
        Vector128<double> c8 = C8_2x, c9 = C9_2x, c10 = C10_2x, c11 = C11_2x;
        Vector128<double> maxVec = Vector128.Create(_truePeak);

        ref double bufRef = ref MemoryMarshal.GetReference(buf);
        for (int i = 0; i < sampleCount; i++)
        {
            ref double w = ref Unsafe.Add(ref bufRef, i);
            Vector128<double> acc = Vector128.Multiply(c0, Vector128.Create(Unsafe.Add(ref w, 11)));
            acc = Vector128.Add(acc, Vector128.Multiply(c1, Vector128.Create(Unsafe.Add(ref w, 10))));
            acc = Vector128.Add(acc, Vector128.Multiply(c2, Vector128.Create(Unsafe.Add(ref w, 9))));
            acc = Vector128.Add(acc, Vector128.Multiply(c3, Vector128.Create(Unsafe.Add(ref w, 8))));
            acc = Vector128.Add(acc, Vector128.Multiply(c4, Vector128.Create(Unsafe.Add(ref w, 7))));
            acc = Vector128.Add(acc, Vector128.Multiply(c5, Vector128.Create(Unsafe.Add(ref w, 6))));
            acc = Vector128.Add(acc, Vector128.Multiply(c6, Vector128.Create(Unsafe.Add(ref w, 5))));
            acc = Vector128.Add(acc, Vector128.Multiply(c7, Vector128.Create(Unsafe.Add(ref w, 4))));
            acc = Vector128.Add(acc, Vector128.Multiply(c8, Vector128.Create(Unsafe.Add(ref w, 3))));
            acc = Vector128.Add(acc, Vector128.Multiply(c9, Vector128.Create(Unsafe.Add(ref w, 2))));
            acc = Vector128.Add(acc, Vector128.Multiply(c10, Vector128.Create(Unsafe.Add(ref w, 1))));
            acc = Vector128.Add(acc, Vector128.Multiply(c11, Vector128.Create(w)));
            maxVec = Vector128.Max(maxVec, Vector128.Abs(acc));
        }

        UpdatePeakFromVector128(maxVec);
    }

    private void RunFirScalar(ReadOnlySpan<double> buf, int sampleCount, ReadOnlySpan<int> phases)
    {
        double maxPeak = _truePeak;
        for (int p = 0; p < phases.Length; p++)
        {
            double[] c = FirPhases[phases[p]];
            for (int i = 0; i < sampleCount; i++)
            {
                double acc = c[0] * buf[i + 11]
                           + c[1] * buf[i + 10]
                           + c[2] * buf[i + 9]
                           + c[3] * buf[i + 8]
                           + c[4] * buf[i + 7]
                           + c[5] * buf[i + 6]
                           + c[6] * buf[i + 5]
                           + c[7] * buf[i + 4]
                           + c[8] * buf[i + 3]
                           + c[9] * buf[i + 2]
                           + c[10] * buf[i + 1]
                           + c[11] * buf[i];
                double absOut = Math.Abs(acc);
                if (double.IsFinite(absOut) && absOut > maxPeak)
                {
                    maxPeak = absOut;
                }
            }
        }

        _truePeak = maxPeak;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void UpdatePeakFromVector128(Vector128<double> maxVec)
    {
        double maxPeak = _truePeak;
        double e0 = maxVec.GetElement(0);
        if (double.IsFinite(e0) && e0 > maxPeak)
        {
            maxPeak = e0;
        }

        double e1 = maxVec.GetElement(1);
        if (double.IsFinite(e1) && e1 > maxPeak)
        {
            maxPeak = e1;
        }

        _truePeak = maxPeak;
    }

    private static Vector256<double> Create4x(int tap)
        => Vector256.Create(FirPhases[0][tap], FirPhases[1][tap], FirPhases[2][tap], FirPhases[3][tap]);

    private static Vector128<double> CreatePair(int phaseA, int phaseB, int tap)
        => Vector128.Create(FirPhases[phaseA][tap], FirPhases[phaseB][tap]);

    private static double ComputeL1MaxNorm(double[][] phases)
    {
        double maxNorm = 0.0;
        for (int p = 0; p < phases.Length; p++)
        {
            double sum = 0.0;
            double[] taps = phases[p];
            for (int k = 0; k < taps.Length; k++)
            {
                sum += Math.Abs(taps[k]);
            }

            if (sum > maxNorm)
            {
                maxNorm = sum;
            }
        }

        return maxNorm;
    }

    private static double[][] CreateNormalizedFirPhases()
    {
        double[][] rawPhases =
        [
            [
                 0.0017089843750,  0.0109863281250, -0.0196533203125,  0.0332031250000,
                -0.0594482421875,  0.1373291015625,  0.9721679687500, -0.1022949218750,
                 0.0476074218750, -0.0266113281250,  0.0148925781250, -0.0083007812500
            ],
            [
                -0.0291748046875,  0.0292968750000, -0.0517578125000,  0.0891113281250,
                -0.1665039062500,  0.4650878906250,  0.7797851562500, -0.2003173828125,
                 0.1015625000000, -0.0582275390625,  0.0330810546875, -0.0189208984375
            ],
            [
                -0.0189208984375,  0.0330810546875, -0.0582275390625,  0.1015625000000,
                -0.2003173828125,  0.7797851562500,  0.4650878906250, -0.1665039062500,
                 0.0891113281250, -0.0517578125000,  0.0292968750000, -0.0291748046875
            ],
            [
                -0.0083007812500,  0.0148925781250, -0.0266113281250,  0.0476074218750,
                -0.1022949218750,  0.9721679687500,  0.1373291015625, -0.0594482421875,
                 0.0332031250000, -0.0196533203125,  0.0109863281250,  0.0017089843750
            ]
        ];

        double[][] normalized = new double[rawPhases.Length][];
        for (int p = 0; p < rawPhases.Length; p++)
        {
            double[] raw = rawPhases[p];
            double sum = 0.0;
            for (int tap = 0; tap < raw.Length; tap++)
            {
                sum += raw[tap];
            }

            double[] phase = new double[raw.Length];
            for (int tap = 0; tap < raw.Length; tap++)
            {
                phase[tap] = raw[tap] / sum;
            }

            normalized[p] = phase;
        }

        return normalized;
    }

    private enum OversamplingMode : byte
    {
        None,
        TwoX,
        FourX
    }
}
