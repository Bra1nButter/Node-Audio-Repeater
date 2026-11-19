namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Buffer size selection policy for hardware/virtual audio device nodes.
/// </summary>
public enum NodeBufferMode
{
    /// <summary>Inherits the global toolbar buffer setting (numeric or Auto).</summary>
    Global = 0,

    /// <summary>Automatically picks hardware-aligned buffer and escalates on runtime glitches.</summary>
    Auto = 1,

    /// <summary>Pinned to a specific per-node numeric frame size.</summary>
    Manual = 2
}