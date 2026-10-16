using System;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed class OutputDeviceNode : AudioNode
{
    public override AudioNodeType NodeType => AudioNodeType.OutputDevice;

    public string DeviceId { get; init; }
    public string AdapterName { get; init; }
    public AudioFormat DeviceFormat { get; init; }
    public AudioStreamConfig StreamConfig { get; init; }

    public AudioPin DefaultInputPin { get; }

    public OutputDeviceNode(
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

        // Terminal sink node: 1 multi-connection input pin (allows direct M:1 mixing), 0 output pins
        DefaultInputPin = AddInputPin("in-0", "Render In", deviceFormat.Channels, deviceFormat, allowMultiple: true);
    }
}
