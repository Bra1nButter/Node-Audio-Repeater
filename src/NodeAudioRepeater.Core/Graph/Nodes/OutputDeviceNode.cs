using System;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed class OutputDeviceNode : AudioNode
{
    private AudioFormat _deviceFormat;

    public override AudioNodeType NodeType => AudioNodeType.OutputDevice;

    public string DeviceId { get; set; }
    public string AdapterName { get; set; }

    public AudioFormat DeviceFormat
    {
        get => _deviceFormat;
        set
        {
            _deviceFormat = value ?? throw new ArgumentNullException(nameof(value));
            if (DefaultInputPin != null)
            {
                DefaultInputPin.Format = _deviceFormat;
                DefaultInputPin.Channels = _deviceFormat.Channels;
            }
        }
    }

    public AudioStreamConfig StreamConfig { get; set; }
    public QualityMode QualityMode { get; set; } = QualityMode.Manual;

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
        _deviceFormat = deviceFormat ?? throw new ArgumentNullException(nameof(deviceFormat));
        StreamConfig = streamConfig ?? throw new ArgumentNullException(nameof(streamConfig));

        // Terminal sink node: 1 multi-connection input pin (allows direct M:1 mixing), 0 output pins
        DefaultInputPin = AddInputPin("in-0", "Render In", _deviceFormat.Channels, _deviceFormat, allowMultiple: true);
    }
}