using System;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed class InputDeviceNode : AudioNode
{
    private AudioFormat _deviceFormat;

    public override AudioNodeType NodeType => AudioNodeType.InputDevice;

    public string DeviceId { get; set; }
    public string AdapterName { get; set; }

    public AudioFormat DeviceFormat
    {
        get => _deviceFormat;
        set
        {
            _deviceFormat = value ?? throw new ArgumentNullException(nameof(value));
            if (DefaultOutputPin != null)
            {
                DefaultOutputPin.Format = _deviceFormat;
                DefaultOutputPin.Channels = _deviceFormat.Channels;
            }
        }
    }

    public AudioStreamConfig StreamConfig { get; set; }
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
        _deviceFormat = deviceFormat ?? throw new ArgumentNullException(nameof(deviceFormat));
        StreamConfig = streamConfig ?? throw new ArgumentNullException(nameof(streamConfig));

        // Source node has 0 inputs, and 1 default multi-fanout output pin
        DefaultOutputPin = AddOutputPin("out-0", "Capture Out", _deviceFormat.Channels, _deviceFormat, allowMultiple: true);
    }
}