namespace DPlayer.ViewModels;

/// <summary>
/// 频谱柱体增益与指数移动平均（EMA）平滑器。
/// </summary>
internal sealed class SpectrumSmoother
{
    private readonly float[] _smoothed;

    public SpectrumSmoother(int barCount = 32)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(barCount);
        _smoothed = new float[barCount];
    }

    public int BarCount => _smoothed.Length;

    /// <summary>
    /// 对输入频谱快照施加灵敏度增益与 EMA 平滑，不修改调用方数组。
    /// 长度不匹配时返回空数组。
    /// </summary>
    public float[] Smooth(float[] rawSpectrum, double sensitivity, double smoothing)
    {
        ArgumentNullException.ThrowIfNull(rawSpectrum);
        if (rawSpectrum.Length != _smoothed.Length)
            return Array.Empty<float>();

        float clampedSensitivity = Math.Clamp((float)sensitivity, 0.5f, 2.0f);
        float clampedSmoothing = Math.Clamp((float)smoothing, 0f, 0.95f);
        float blend = 1f - clampedSmoothing;

        for (int i = 0; i < rawSpectrum.Length; i++)
        {
            float scaled = rawSpectrum[i] * clampedSensitivity;
            _smoothed[i] = _smoothed[i] * clampedSmoothing + scaled * blend;
        }

        return _smoothed.ToArray();
    }

    public void Reset() => Array.Clear(_smoothed);
}
