namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Strategy for negotiating audio stream format parameters across multiple linked sources.
/// </summary>
public enum QualityMode
{
    /// <summary>
    /// User explicitly specifies fixed sample rate, bit depth, and channel count.
    /// </summary>
    Manual = 0,

    /// <summary>
    /// Dynamically selects the lowest sample rate, lowest bit depth, and lowest channel count
    /// among all linked sources to maximize compatibility and minimize CPU load.
    /// </summary>
    AutoWorstSource = 1,

    /// <summary>
    /// Dynamically selects the highest sample rate, highest bit depth, and highest channel count
    /// among all linked sources to maximize audio fidelity.
    /// </summary>
    AutoBestSource = 2
}
