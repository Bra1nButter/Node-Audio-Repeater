using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Resolves target stream formats according to the active QualityMode and incoming source formats.
/// </summary>
public interface IQualityModeResolver
{
    AudioFormat Resolve(
        QualityMode mode,
        IReadOnlyList<AudioFormat> sourceFormats,
        AudioFormat? manualFormat = null);
}