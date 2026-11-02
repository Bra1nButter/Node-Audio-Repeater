namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Dithering algorithm applied during word-length reduction to prevent quantization distortion.
/// </summary>
public enum DitherType
{
    None,
    Tpdf,
    NoiseShaped
}