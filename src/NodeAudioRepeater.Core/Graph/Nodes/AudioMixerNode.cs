using System;
using System.Linq;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

/// <summary>
/// Repeater / Mixer node with dynamic input and output pin allocation (X occupied + 1 free)
/// and optional sub-audible Keep-Alive tone generation to prevent speaker standby.
/// </summary>
public sealed class AudioMixerNode : AudioNode
{
    private AudioFormat? _busFormat;

    public override AudioNodeType NodeType => AudioNodeType.Mixer;
    public override bool SupportsDynamicInputPins => true;
    public override bool SupportsDynamicOutputPins => true;
    protected override AudioFormat? PinFormat => _busFormat;

    public QualityMode QualityMode { get; set; } = QualityMode.AutoBestSource;

    public AudioFormat? BusFormat
    {
        get => _busFormat;
        set
        {
            _busFormat = value;
            UpdatePinsFormat(value);
        }
    }

    public ChannelMatrix? CustomMatrix { get; set; }
    public bool EnableSafetyLimiter { get; set; } = true;

    /// <summary>
    /// When enabled, continuously injects an inaudible 18 Hz (-72 dBFS) pilot tone
    /// so connected Bluetooth, S/PDIF, or active studio speakers never enter sleep mode.
    /// </summary>
    public bool EnableKeepAlive { get; set; }

    public AudioPin DefaultInputPin => InputPinList.LastOrDefault() ?? EnsureFreeInputPin([]);
    public AudioPin DefaultOutputPin => OutputPinList.LastOrDefault() ?? EnsureFreeOutputPin([]);

    public AudioMixerNode(string id, string name, int channels = 2, AudioFormat? busFormat = null)
        : base(id, name)
    {
        _busFormat = busFormat ?? AudioFormat.Canonical(48000, Math.Clamp(channels, 1, 32));
        SyncDynamicPins([], []);
    }
}