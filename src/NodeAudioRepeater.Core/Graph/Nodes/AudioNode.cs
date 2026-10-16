using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public abstract class AudioNode
{
    private readonly List<AudioPin> _inputPins = [];
    private readonly List<AudioPin> _outputPins = [];
    private float _volume = 1.0f;

    public string Id { get; init; }
    public string Name { get; set; }
    public abstract AudioNodeType NodeType { get; }

    // Canvas visual coordinates (SSoT for UI Canvas & JSON persistence)
    public double PositionX { get; set; }
    public double PositionY { get; set; }

    public bool IsEnabled { get; set; } = true;
    public bool IsMuted { get; set; }

    public float Volume
    {
        get => _volume;
        set
        {
            if (value < 0.0f || value > 2.0f)
                throw new ArgumentOutOfRangeException(nameof(value), value, "Node volume fader must be within [0.0, 2.0] (+6.02 dB max).");
            _volume = value;
        }
    }

    public float VolumeDecibels => _volume > 0.00001f ? 20.0f * MathF.Log10(_volume) : -96.0f;

    public IReadOnlyList<AudioPin> InputPins => _inputPins.AsReadOnly();
    public IReadOnlyList<AudioPin> OutputPins => _outputPins.AsReadOnly();

    protected AudioNode(string id, string name)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Name = name ?? throw new ArgumentNullException(nameof(name));
    }

    public AudioPin? FindPin(string pinId, PortDirection? direction = null)
    {
        if (direction == null || direction == PortDirection.Input)
        {
            var pin = _inputPins.Find(p => string.Equals(p.Id, pinId, StringComparison.OrdinalIgnoreCase));
            if (pin != null) return pin;
        }

        if (direction == null || direction == PortDirection.Output)
        {
            var pin = _outputPins.Find(p => string.Equals(p.Id, pinId, StringComparison.OrdinalIgnoreCase));
            if (pin != null) return pin;
        }

        return null;
    }

    protected AudioPin AddInputPin(string pinId, string name, int channels = 2, AudioFormat? format = null, bool allowMultiple = true)
    {
        var pin = new AudioPin(pinId, Id, name, PortDirection.Input, channels, format, allowMultiple);
        _inputPins.Add(pin);
        return pin;
    }

    protected AudioPin AddOutputPin(string pinId, string name, int channels = 2, AudioFormat? format = null, bool allowMultiple = true)
    {
        var pin = new AudioPin(pinId, Id, name, PortDirection.Output, channels, format, allowMultiple);
        _outputPins.Add(pin);
        return pin;
    }

    public virtual IEnumerable<GraphValidationError> Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
            yield return new GraphValidationError(Id, "Node ID cannot be empty.");
    }
}
