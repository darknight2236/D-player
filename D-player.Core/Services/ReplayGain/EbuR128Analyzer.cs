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

    private const double Stage1FreqHz = 1681.974450955533;
    private const double Stage1GainDb = 3.999843853973347;
    private const double Stage1Q = 0.7071752369554196;
    private const double Stage1VbExponent = 0.4996667741545416;

    private const double Stage2FreqHz = 38.13547087602444;
    private const double Stage2Q = 0.5003270373238773;

    private const int SubBlocksPerBlock = 4;
    private const int TapsPerPhase = 12;
    private const int FlushFrames = TapsPerPhase - 1;

    private static readonly int[] FourXPhases = [0, 1, 2, 3];
    private static readonly int[] TwoXPhases = [0, 2];

    // Standard 48-tap 4-phase polyphase FIR coefficients from ITU-R BS.1770-4/5 Annex 2,
    // normalized per phase so each phase has unity DC gain.
    private static readonly double[][] FirPhases = CreateNormalizedFirPhases();

    private readonly int _channels;
    private readonly int _hopFrames;
    private readonly long _blockFrames;
    private readonly double[] _channelWeights;
    private readonly BiquadFilter[] _stage1Filters;
    private readonly BiquadFilter[] _stage2Filters;
    private readonly double[] _subBlockSumSq;
    private readonly double[] _recentSubBlockEnergies = new double[SubBlocksPerBlock];
    private readonly List<double> _gatedBlockEnergies = [];
    private readonly int[] _activeFirPhases;
    private readonly double[] _truePeakDelay;
    private readonly int[] _truePeakWriteIndex;

    private int _channelCursor;
    private int _framesInSubBlock;
    private int _subBlockRingIndex;
    private long _completedSubBlocks;
    private long _totalFrames;
    private double _truePeak;
    private bool _completed;
    private EbuR128TrackAnalysis? _completedResult;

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

        if (sampleRate <= 48_000)
        {
            _activeFirPhases = FourXPhases;
        }
        else if (sampleRate <= 96_000)
        {
            _activeFirPhases = TwoXPhases;
        }
        else
        {
            _activeFirPhases = [];
        }

        if (_activeFirPhases.Length > 0)
        {
            _truePeakDelay = new double[channels * TapsPerPhase];
            _truePeakWriteIndex = new int[channels];
        }
        else
        {
            _truePeakDelay = [];
            _truePeakWriteIndex = [];
        }
    }

    public void Process(ReadOnlySpan<float> interleavedSamples)
    {
        if (_completed)
        {
            throw new InvalidOperationException("Cannot process additional samples after Complete() has been called.");
        }

        if (interleavedSamples.IsEmpty)
        {
            return;
        }

        for (int i = 0; i < interleavedSamples.Length; i++)
        {
            float raw = interleavedSamples[i];
            double sample = float.IsFinite(raw) ? raw : 0.0;
            int ch = _channelCursor;

            UpdateTruePeak(ch, sample);

            double weighted = _stage1Filters[ch].Process(sample);
            weighted = _stage2Filters[ch].Process(weighted);
            _subBlockSumSq[ch] += weighted * weighted;

            ch++;
            if (ch == _channels)
            {
                _channelCursor = 0;
                _totalFrames++;
                _framesInSubBlock++;
                if (_framesInSubBlock == _hopFrames)
                {
                    FinalizeSubBlock();
                }
            }
            else
            {
                _channelCursor = ch;
            }
        }
    }

    public EbuR128TrackAnalysis Complete()
    {
        if (_completed && _completedResult is not null)
        {
            return _completedResult;
        }

        _completed = true;

        if (_activeFirPhases.Length > 0)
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
                weightedSumSq += _recentSubBlockEnergies[k] * _hopFrames;
            }

            for (int ch = 0; ch < _channels; ch++)
            {
                weightedSumSq += _channelWeights[ch] * _subBlockSumSq[ch];
            }

            double shortBlockEnergy = weightedSumSq / _totalFrames;
            if (IsAboveAbsoluteGate(shortBlockEnergy))
            {
                _gatedBlockEnergies.Add(shortBlockEnergy);
            }
        }

        double[] gatedBlocks = _gatedBlockEnergies.ToArray();
        double? integratedLufs = ComputeIntegratedLoudness(gatedBlocks);
        double? replayGain2Db = integratedLufs.HasValue
            ? ReferenceLoudnessLufs - integratedLufs.Value
            : null;

        _completedResult = new EbuR128TrackAnalysis(
            integratedLufs,
            replayGain2Db,
            _truePeak,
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
            if (IsAboveAbsoluteGate(energy))
            {
                absGated.Add(energy);
                absSum += energy;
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

        double relativeThresholdLufs = EnergyToLufs(meanAbs) - RelativeGateOffsetLu;
        double relSum = 0.0;
        int relCount = 0;
        foreach (double energy in absGated)
        {
            if (EnergyToLufs(energy) > relativeThresholdLufs)
            {
                relSum += energy;
                relCount++;
            }
        }

        if (relCount == 0)
        {
            return null;
        }

        double meanRel = relSum / relCount;
        if (!(meanRel > 0.0) || !double.IsFinite(meanRel))
        {
            return null;
        }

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
            {
                combinedBlocks.AddRange(energies);
            }
        }

        double? albumLufs = ComputeIntegratedLoudness(combinedBlocks);
        return albumLufs.HasValue
            ? ReferenceLoudnessLufs - albumLufs.Value
            : null;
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
                _recentSubBlockEnergies[0] +
                _recentSubBlockEnergies[1] +
                _recentSubBlockEnergies[2] +
                _recentSubBlockEnergies[3]);
            if (IsAboveAbsoluteGate(blockEnergy))
            {
                _gatedBlockEnergies.Add(blockEnergy);
            }
        }
    }

    private void UpdateTruePeak(int channel, double sample)
    {
        double absSample = Math.Abs(sample);
        if (absSample > _truePeak)
        {
            _truePeak = absSample;
        }

        if (_activeFirPhases.Length == 0)
        {
            return;
        }

        int baseOffset = channel * TapsPerPhase;
        int writeIndex = _truePeakWriteIndex[channel];
        _truePeakDelay[baseOffset + writeIndex] = sample;

        double maxPeak = _truePeak;
        foreach (int phase in _activeFirPhases)
        {
            double[] coeffs = FirPhases[phase];
            double acc = 0.0;
            int idx = writeIndex;
            for (int tap = 0; tap < TapsPerPhase; tap++)
            {
                acc += coeffs[tap] * _truePeakDelay[baseOffset + idx];
                if (--idx < 0)
                {
                    idx = TapsPerPhase - 1;
                }
            }

            double absInterpolated = Math.Abs(acc);
            if (double.IsFinite(absInterpolated) && absInterpolated > maxPeak)
            {
                maxPeak = absInterpolated;
            }
        }

        _truePeak = maxPeak;
        if (++writeIndex == TapsPerPhase)
        {
            writeIndex = 0;
        }
        _truePeakWriteIndex[channel] = writeIndex;
    }

    private static bool IsAboveAbsoluteGate(double energy)
        => energy > 0.0 && double.IsFinite(energy) && EnergyToLufs(energy) > AbsoluteGateLufs;

    private static double EnergyToLufs(double energy)
        => LoudnessOffset + 10.0 * Math.Log10(energy);

    private static double[] CreateChannelWeights(int channels)
    {
        double[] weights = new double[channels];
        switch (channels)
        {
            case 1:
                weights[0] = 1.0;
                break;
            case 2:
                weights[0] = 1.0;
                weights[1] = 1.0;
                break;
            case 3:
                weights[0] = 1.0;
                weights[1] = 1.0;
                weights[2] = 1.0;
                break;
            case 4:
                weights[0] = 1.0;
                weights[1] = 1.0;
                weights[2] = SurroundWeight;
                weights[3] = SurroundWeight;
                break;
            case 5:
                weights[0] = 1.0;
                weights[1] = 1.0;
                weights[2] = 1.0;
                weights[3] = SurroundWeight;
                weights[4] = SurroundWeight;
                break;
            default:
                weights[0] = 1.0;
                weights[1] = 1.0;
                weights[2] = 1.0;
                weights[3] = 0.0; // LFE
                for (int ch = 4; ch < channels; ch++)
                {
                    weights[ch] = SurroundWeight;
                }
                break;
        }

        return weights;
    }

    private static BiquadCoefficients CreateStage1Coefficients(int sampleRate)
    {
        if (sampleRate < MinimumFilterSampleRate || Stage1FreqHz >= sampleRate / MaxNyquistDivisor)
        {
            return BiquadCoefficients.Bypass;
        }

        double k = Math.Tan(Math.PI * Stage1FreqHz / sampleRate);
        double kSquared = k * k;
        double vh = Math.Pow(10.0, Stage1GainDb / 20.0);
        double vb = Math.Pow(vh, Stage1VbExponent);
        double a0 = 1.0 + k / Stage1Q + kSquared;

        return new BiquadCoefficients(
            B0: (vh + vb * k / Stage1Q + kSquared) / a0,
            B1: 2.0 * (kSquared - vh) / a0,
            B2: (vh - vb * k / Stage1Q + kSquared) / a0,
            A1: 2.0 * (kSquared - 1.0) / a0,
            A2: (1.0 - k / Stage1Q + kSquared) / a0);
    }

    private static BiquadCoefficients CreateStage2Coefficients(int sampleRate)
    {
        if (sampleRate < MinimumFilterSampleRate || Stage2FreqHz >= sampleRate / MaxNyquistDivisor)
        {
            return BiquadCoefficients.Bypass;
        }

        double k = Math.Tan(Math.PI * Stage2FreqHz / sampleRate);
        double kSquared = k * k;
        double a0 = 1.0 + k / Stage2Q + kSquared;

        return new BiquadCoefficients(
            B0: 1.0,
            B1: -2.0,
            B2: 1.0,
            A1: 2.0 * (kSquared - 1.0) / a0,
            A2: (1.0 - k / Stage2Q + kSquared) / a0);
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

    private readonly record struct BiquadCoefficients(
        double B0,
        double B1,
        double B2,
        double A1,
        double A2)
    {
        public static BiquadCoefficients Bypass => new(1.0, 0.0, 0.0, 0.0, 0.0);
    }

    private struct BiquadFilter(BiquadCoefficients coefficients)
    {
        private readonly double _b0 = coefficients.B0;
        private readonly double _b1 = coefficients.B1;
        private readonly double _b2 = coefficients.B2;
        private readonly double _a1 = coefficients.A1;
        private readonly double _a2 = coefficients.A2;
        private double _z1;
        private double _z2;

        // Direct Form II Transposed: y[n] = b0*x[n] + b1*x[n-1] + b2*x[n-2] - a1*y[n-1] - a2*y[n-2].
        public double Process(double input)
        {
            double output = _b0 * input + _z1;
            if (!double.IsFinite(output))
            {
                _z1 = 0.0;
                _z2 = 0.0;
                return 0.0;
            }

            double nextZ1 = _b1 * input - _a1 * output + _z2;
            double nextZ2 = _b2 * input - _a2 * output;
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
