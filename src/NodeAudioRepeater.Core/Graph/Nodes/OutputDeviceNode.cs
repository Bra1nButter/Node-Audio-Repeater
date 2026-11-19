using System;
using System.Linq;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

/// <summary>
/// Hardware or virtual audio output (Render) node with dynamic input pin allocation (X occupied + 1 free)
/// and per-node buffer policy (Global, Auto, or Manual).
/// </summary>
public sealed class OutputDeviceNode : AudioNode
{
    private AudioFormat _deviceFormat;

    public override AudioNodeType NodeType => AudioNodeType.OutputDevice;
    public override bool SupportsDynamicInputPins => true;
    public override bool SupportsDynamicOutputPins => false;
    protected override AudioFormat? PinFormat => _deviceFormat;

    public string DeviceId { get; set; }
    public string AdapterName { get; set; }
    public NodeBufferMode BufferMode { get; set; } = NodeBufferMode.Global;
    public int ManualBufferFrameSize { get; set; }

    public AudioFormat DeviceFormat
    {
        get => _deviceFormat;
        set
        {
            _deviceFormat = value ?? throw new ArgumentNullException(nameof(value));
            UpdatePinsFormat(_deviceFormat);
        }
    }

    public AudioStreamConfig StreamConfig { get; set; }

    public AudioPin DefaultInputPin => InputPinList.LastOrDefault() ?? EnsureFreeInputPin([]);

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
        ManualBufferFrameSize = streamConfig.BufferFrameSize;

        SyncDynamicPins([], []);
    }
}