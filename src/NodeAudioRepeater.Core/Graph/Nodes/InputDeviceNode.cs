using System;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed class InputDeviceNode : AudioNode
{
    public override AudioNodeType NodeType => AudioNodeType.InputDevice;

    public string DeviceId { get; init; }
    public string AdapterName { get; init; }
    public AudioFormat DeviceFormat { get; init; }
    public AudioStreamConfig StreamConfig { get; init; }
    public QualityMode QualityMode { get; set; } = QualityMode.AutoBestSource;

    public AudioPin DefaultOutputPin { get; }

    public InputDeviceNode(
        string id,
        string name,
        string deviceId,
        string adapterName,
        AudioFormat deviceFormat,
        AudioStreamConfig streamConfig)
        : base(id, name)
    {
        DeviceId = deviceId ?? throw new ArgumentNullException(nameof(deviceId));
        AdapterName = adapterName ?? name;
        DeviceFormat = deviceFormat ?? throw new ArgumentNullException(nameof(deviceFormat));
        StreamConfig = streamConfig ?? throw new ArgumentNullException(nameof(streamConfig));

        // Source node has 0 inputs, and 1 default multi-fanout output pin
        DefaultOutputPin = AddOutputPin("out-0", "Capture Out", deviceFormat.Channels, deviceFormat, allowMultiple: true);
    }
}
