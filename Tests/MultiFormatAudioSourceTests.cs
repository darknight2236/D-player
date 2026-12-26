using DPlayer.Services.Audio;
using DPlayer.Tests.TestSupport;
using NAudio.Wave;
using Xunit;

namespace DPlayer.Tests;

public sealed class MultiFormatAudioSourceTests : IDisposable
{
    // 0.6s, 8 kHz mono, 440 Hz sine wave encoded with libvorbis (3080 bytes, < 4 KB)
    private const string TinyVorbisBase64 =
        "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";

    private readonly string _tempRoot;

    public MultiFormatAudioSourceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dplayer-p42-t2-audio-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void WaveFileAudioSource_DecodesPcm16AndFloat32_WithExactFrameSeek()
    {
        const int sampleRate = 48000;
        const int channels = 2;
        const int frames = 4800;

        var pcmPath = Path.Combine(_tempRoot, "pcm16.wav");
        var floatPath = Path.Combine(_tempRoot, "float32.wav");
        var expected = new float[frames * channels];
        for (int f = 0; f < frames; f++)
        {
            expected[f * 2] = (f - 2400) / 4800f;
            expected[f * 2 + 1] = -expected[f * 2];
        }

        AudioFormatTestVectors.WriteWavPcm16(pcmPath, sampleRate, channels, expected);
        AudioFormatTestVectors.WriteWavFloat32(floatPath, sampleRate, channels, expected);

        using (var source = new WaveFileAudioSource(pcmPath))
        {
            Assert.Equal(sampleRate, source.WaveFormat.SampleRate);
            Assert.Equal(channels, source.WaveFormat.Channels);
            Assert.Equal(frames, source.TotalSampleFrames);
            Assert.Equal(TimeSpan.FromSeconds(frames / (double)sampleRate), source.TotalTime);

            source.PositionSampleFrame = 1234;
            Assert.Equal(1234, source.PositionSampleFrame);
            var buf = new float[4];
            Assert.Equal(4, source.ToSampleProvider().Read(buf));
            Assert.Equal(expected[1234 * 2], buf[0], 0.0002f);
            Assert.Equal(expected[1234 * 2 + 1], buf[1], 0.0002f);
        }

        using (var source = new WaveFileAudioSource(floatPath))
        {
            Assert.Equal(WaveFormatEncoding.IeeeFloat, source.WaveFormat.Encoding);
            Assert.Equal(frames, source.TotalSampleFrames);
            source.PositionSampleFrame = 2500;
            Assert.Equal(2500, source.PositionSampleFrame);
            var buf = new float[2];
            Assert.Equal(2, source.ToSampleProvider().Read(buf));
            Assert.Equal(expected[2500 * 2], buf[0], 1e-6f);
            Assert.Equal(expected[2500 * 2 + 1], buf[1], 1e-6f);
        }
    }

    [Theory]
    [InlineData(".aiff", 16)]
    [InlineData(".aif", 24)]
    public void AiffAudioSource_DecodesBigEndianPcm_WithExactFrameSeek(string ext, int bitsPerSample)
    {
        const int sampleRate = 44100;
        const int channels = 2;
        const int frames = 4410;
        var path = Path.Combine(_tempRoot, $"tone{ext}");

        var expected = new float[frames * channels];
        for (int f = 0; f < frames; f++)
        {
            expected[f * 2] = 0.5f * MathF.Sin(2f * MathF.PI * 440f * f / sampleRate);
            expected[f * 2 + 1] = -0.25f * MathF.Cos(2f * MathF.PI * 220f * f / sampleRate);
        }

        AudioFormatTestVectors.WriteAiffPcm(path, sampleRate, channels, bitsPerSample, expected);

        using var source = CompositeAudioSourceFactory.Default.Create(path);
        var aiff = Assert.IsType<AiffAudioSource>(source);
        Assert.Equal(sampleRate, aiff.WaveFormat.SampleRate);
        Assert.Equal(channels, aiff.WaveFormat.Channels);
        Assert.Equal(frames, aiff.TotalSampleFrames);
        Assert.Equal(TimeSpan.FromSeconds(frames / (double)sampleRate), aiff.TotalTime);

        aiff.PositionSampleFrame = 1000;
        Assert.Equal(1000, aiff.PositionSampleFrame);

        var buf = new float[8];
        Assert.Equal(8, aiff.ToSampleProvider().Read(buf));
        float tol = bitsPerSample == 16 ? 0.0002f : 0.00001f;
        for (int i = 0; i < 8; i++)
            Assert.Equal(expected[1000 * channels + i], buf[i], tol);
    }

    [Fact]
    public void OggOpusAudioSource_DecodesGainTrimmed48kFloat_AndSeeksWithPreroll()
    {
        const int preSkip = 312;
        const short outputGainQ78 = 512; // +2 dB -> 10^(512/5120)
        const int packetFrames = 960;
        const int packetCount = 40;
        const int endTrimFrames = 250;

        var opusPath = Path.Combine(_tempRoot, "synth.opus");
        File.WriteAllBytes(opusPath, AudioFormatTestVectors.BuildOggOpusBytes(2, preSkip, outputGainQ78, packetFrames, packetCount, endTrimFrames, forceMultiPagePacketAtIndex: 5));

        long expectedTotalFrames = (long)packetCount * packetFrames - endTrimFrames - preSkip;
        float expectedGain = MathF.Pow(10f, outputGainQ78 / 5120f);

        using var source = Assert.IsType<OggOpusAudioSource>(CompositeAudioSourceFactory.Default.Create(opusPath));
        Assert.Equal(48000, source.WaveFormat.SampleRate);
        Assert.Equal(2, source.WaveFormat.Channels);
        Assert.Equal(WaveFormatEncoding.IeeeFloat, source.WaveFormat.Encoding);
        Assert.Equal(expectedTotalFrames, source.TotalSampleFrames);

        var full = ReadAllSamples(source.ToSampleProvider());
        Assert.Equal(expectedTotalFrames * 2, full.Length);

        var unityPath = Path.Combine(_tempRoot, "unity.opus");
        File.WriteAllBytes(unityPath, AudioFormatTestVectors.BuildOggOpusBytes(2, preSkip, 0, packetFrames, packetCount, endTrimFrames, forceMultiPagePacketAtIndex: 5));
        using var unitySource = new OggOpusAudioSource(unityPath);
        var unity = ReadAllSamples(unitySource.ToSampleProvider());
        Assert.Equal(full.Length, unity.Length);

        double maxUnity = 0;
        int peakIdx = 0;
        for (int i = 0; i < unity.Length; i++)
        {
            if (Math.Abs(unity[i]) > maxUnity)
            {
                maxUnity = Math.Abs(unity[i]);
                peakIdx = i;
            }
        }
        Assert.True(maxUnity > 0.1);
        Assert.Equal(unity[peakIdx] * expectedGain, full[peakIdx], 0.002f);

        // Verify 80 ms preroll seek accuracy around mid-stream (frame 20000):
        // exact 0-frame lag and converging residual after ResetState() on a pure dual-sine wave.
        const long seekFrame = 20000;
        source.PositionSampleFrame = seekFrame;
        Assert.Equal(seekFrame, source.PositionSampleFrame);
        var afterSeek = new float[8192];
        int read = source.ToSampleProvider().Read(afterSeek);
        Assert.Equal(afterSeek.Length, read);
        AssertZeroLagAndConvergence(full, (int)(seekFrame * 2), afterSeek);

        source.PositionSampleFrame = source.TotalSampleFrames;
        Assert.Equal(0, source.ToSampleProvider().Read(new float[64]));
    }

    [Fact]
    public void CompositeAudioSourceFactory_SniffsOpusHeadInsideOggExtension()
    {
        var oggOpusPath = Path.Combine(_tempRoot, "actually_opus.ogg");
        File.WriteAllBytes(oggOpusPath, AudioFormatTestVectors.BuildOggOpusBytes(2, 312, 0, 960, 10, 0, forceMultiPagePacketAtIndex: -1));

        using var source = CompositeAudioSourceFactory.Default.Create(oggOpusPath);
        Assert.IsType<OggOpusAudioSource>(source);
    }

    [Fact]
    public void OggOpusAudioSource_BinarySearchSeek_AccurateBeyond64KiB()
    {
        const int preSkip = 312;
        const int packetFrames = 960;
        const int packetCount = 300;
        var path = Path.Combine(_tempRoot, "long.opus");
        var bytes = AudioFormatTestVectors.BuildOggOpusBytes(2, preSkip, 0, packetFrames, packetCount, endTrimFrames: 120, forceMultiPagePacketAtIndex: 150);
        Assert.True(bytes.Length > 70000);
        File.WriteAllBytes(path, bytes);

        using var source = new OggOpusAudioSource(path);
        var full = ReadAllSamples(source.ToSampleProvider());

        const long seekFrame = 180000;
        source.PositionSampleFrame = seekFrame;
        Assert.Equal(seekFrame, source.PositionSampleFrame);
        var slice = new float[8192];
        Assert.Equal(slice.Length, source.ToSampleProvider().Read(slice));
        AssertZeroLagAndConvergence(full, (int)(seekFrame * 2), slice);
    }

    [Fact]
    public void VorbisAudioSource_DecodesResetsToZero_AndGuardsTailSeekWithoutThrowing()
    {
        var vorbisPath = Path.Combine(_tempRoot, "tiny.ogg");
        File.WriteAllBytes(vorbisPath, Convert.FromBase64String(TinyVorbisBase64));

        using var source = Assert.IsType<VorbisAudioSource>(CompositeAudioSourceFactory.Default.Create(vorbisPath));
        Assert.Equal(8000, source.WaveFormat.SampleRate);
        Assert.Equal(1, source.WaveFormat.Channels);
        Assert.True(source.TotalSampleFrames > 2500);

        var provider = source.ToSampleProvider();
        var initial = new float[256];
        Assert.Equal(256, provider.Read(initial));
        Assert.Contains(initial, s => Math.Abs(s) > 0.01f);

        source.PositionSampleFrame = 0;
        Assert.Equal(0, source.PositionSampleFrame);
        var replayed = new float[256];
        Assert.Equal(256, provider.Read(replayed));
        for (int i = 0; i < initial.Length; i++)
            Assert.Equal(initial[i], replayed[i], 1e-5f);

        long insideTail = source.TotalSampleFrames - (source.WaveFormat.SampleRate / 8);
        source.PositionSampleFrame = insideTail;
        Assert.Equal(0, provider.Read(new float[128]));
        Assert.Equal(source.TotalTime, source.CurrentTime);

        source.PositionSampleFrame = source.TotalSampleFrames + 5000;
        Assert.Equal(0, provider.Read(new float[128]));
        Assert.Equal(source.TotalTime, source.CurrentTime);

        source.PositionSampleFrame = 0;
        var afterEofReset = new float[256];
        Assert.Equal(256, provider.Read(afterEofReset));
        for (int i = 0; i < initial.Length; i++)
            Assert.Equal(initial[i], afterEofReset[i], 1e-5f);
    }

    private static void AssertZeroLagAndConvergence(float[] full, int expectedStartSample, float[] actual)
    {
        int bestLag = 0;
        double bestLagRms = double.MaxValue;
        for (int lag = -20; lag <= 20; lag++)
        {
            double sum = 0;
            for (int i = 0; i < 1024; i++)
            {
                double d = full[expectedStartSample + i + lag * 2] - actual[i];
                sum += d * d;
            }
            double rms = Math.Sqrt(sum / 1024);
            if (rms < bestLagRms)
            {
                bestLagRms = rms;
                bestLag = lag;
            }
        }

        Assert.Equal(0, bestLag);
        Assert.True(ComputeRms(full, expectedStartSample, actual, 0, 512) < 0.06);
        Assert.True(ComputeRms(full, expectedStartSample, actual, 4096, 4096) < 0.015);
    }

    private static double ComputeRms(float[] expected, int expectedStartSample, float[] actual, int offset, int count)
    {
        double sum = 0;
        for (int i = offset; i < offset + count; i++)
        {
            double d = expected[expectedStartSample + i] - actual[i];
            sum += d * d;
        }
        return Math.Sqrt(sum / count);
    }

    private static float[] ReadAllSamples(ISampleProvider provider)
    {
        var result = new List<float>();
        var buf = new float[1024];
        int read;
        while ((read = provider.Read(buf)) > 0)
        {
            for (int i = 0; i < read; i++)
                result.Add(buf[i]);
        }
        return [.. result];
    }
}
