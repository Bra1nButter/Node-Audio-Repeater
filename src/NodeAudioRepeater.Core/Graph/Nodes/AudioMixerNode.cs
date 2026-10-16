using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed class AudioMixerNode : AudioNode
{
    public override AudioNodeType NodeType => AudioNodeType.Mixer;

    public QualityMode QualityMode { get; set; } = QualityMode.AutoBestSource;
    public AudioFormat? BusFormat { get; set; }
    public ChannelMatrix? CustomMatrix { get; set; }
    public bool EnableSafetyLimiter { get; set; } = true;

    public AudioPin DefaultInputPin { get; }
    public AudioPin DefaultOutputPin { get; }

    public AudioMixerNode(string id, string name, int channels = 2, AudioFormat? busFormat = null)
        : base(id, name)
    {
        BusFormat = busFormat;
        // Allows multiple inputs (M:1 summing)
        DefaultInputPin = AddInputPin("in-0", "Bus In", channels, busFormat, allowMultiple: true);
        // Allows multiple outputs (1:N splitting)
        DefaultOutputPin = AddOutputPin("out-0", "Bus Out", channels, busFormat, allowMultiple: true);
    }
}
