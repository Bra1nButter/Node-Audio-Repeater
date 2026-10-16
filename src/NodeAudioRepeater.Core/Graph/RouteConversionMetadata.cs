using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed record RouteConversionMetadata(
    AudioFormat SourceFormat,
    AudioFormat TargetFormat,
    bool RequiresResampling,
    bool RequiresBitDepthConversion,
    bool RequiresChannelMapping,
    ChannelMatrix? ChannelMatrix)
{
    public bool IsDirectPassThrough =>
        !RequiresResampling && !RequiresBitDepthConversion && !RequiresChannelMapping;
}
