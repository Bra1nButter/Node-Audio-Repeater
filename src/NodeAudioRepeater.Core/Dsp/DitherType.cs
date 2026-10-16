namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Dithering algorithm applied during word-length reduction to prevent quantization distortion.
/// </summary>
public enum DitherType
{
    /// <summary>
    /// No dithering (direct truncation or rounding).
    /// </summary>
    None,

    /// <summary>
    /// Triangular Probability Density Function (TPDF) dither (2 LSB peak-to-peak).
    /// </summary>
    Tpdf,

    /// <summary>
    /// Highpass noise-shaped TPDF dither shifting noise energy toward higher frequencies.
    /// </summary>
    NoiseShaped
}
