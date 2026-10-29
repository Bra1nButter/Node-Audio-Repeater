using System;

namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Audio data flow direction.
/// </summary>
public enum AudioDeviceFlow
{
    Capture = 0,
    Render = 1
}

/// <summary>
/// Audio device endpoint descriptor.
/// </summary>
public sealed record AudioDeviceInfo
{
    public string Id { get; init; }
    public string Name { get; init; }
    public string AdapterName { get; init; }
    public AudioDeviceFlow Flow { get; init; }
    public AudioFormat DefaultFormat { get; init; }
    public bool SupportsExclusive { get; init; }

    public AudioFormat Format => DefaultFormat;
    public bool IsCapture => Flow == AudioDeviceFlow.Capture;
    public bool IsRender => Flow == AudioDeviceFlow.Render;

    public AudioDeviceInfo(
        string id,
        string name,
        string adapterName,
        AudioDeviceFlow flow,
        AudioFormat defaultFormat,
        bool supportsExclusive)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Name = name ?? throw new ArgumentNullException(nameof(name));
        AdapterName = adapterName ?? name;
        Flow = flow;
        DefaultFormat = defaultFormat ?? throw new ArgumentNullException(nameof(defaultFormat));
        SupportsExclusive = supportsExclusive;
    }

    public AudioDeviceInfo(
        string id,
        string name,
        string adapterName,
        bool isCapture,
        AudioFormat defaultFormat,
        bool supportsExclusive)
        : this(id, name, adapterName, isCapture ? AudioDeviceFlow.Capture : AudioDeviceFlow.Render, defaultFormat, supportsExclusive)
    {
    }

    public AudioDeviceInfo(
        string id,
        string name,
        AudioDeviceFlow flow,
        AudioFormat defaultFormat,
        bool supportsExclusive)
        : this(id, name, name, flow, defaultFormat, supportsExclusive)
    {
    }

    public AudioDeviceInfo(
        string id,
        string name,
        bool isCapture,
        AudioFormat defaultFormat,
        bool supportsExclusive)
        : this(id, name, name, isCapture ? AudioDeviceFlow.Capture : AudioDeviceFlow.Render, defaultFormat, supportsExclusive)
    {
    }
}