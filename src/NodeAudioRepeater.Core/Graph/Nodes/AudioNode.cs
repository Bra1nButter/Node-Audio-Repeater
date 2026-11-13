using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

/// <summary>
/// Base audio graph node supporting dynamic pin management (X occupied + 1 free)
/// in accordance with the node's directional capabilities (InputDevice, Mixer, OutputDevice).
/// Repeater/Mixer nodes support up to 400% (4.0f) volume amplification; device nodes support up to 200% (2.0f).
/// </summary>
public abstract class AudioNode
{
    protected readonly List<AudioPin> InputPinList = [];
    protected readonly List<AudioPin> OutputPinList = [];
    private int _nextInputPinId = 1;
    private int _nextOutputPinId = 1;
    private float _volume = 1.0f;

    public string Id { get; init; }
    public string Name { get; set; }
    public abstract AudioNodeType NodeType { get; }

    public virtual bool SupportsDynamicInputPins => NodeType is AudioNodeType.Mixer or AudioNodeType.OutputDevice;
    public virtual bool SupportsDynamicOutputPins => NodeType is AudioNodeType.Mixer or AudioNodeType.InputDevice;
    public virtual float MaxVolume => NodeType == AudioNodeType.Mixer ? 4.0f : 2.0f;
    protected virtual AudioFormat? PinFormat => null;

    public double PositionX { get; set; }
    public double PositionY { get; set; }

    public bool IsEnabled { get; set; } = true;
    public bool IsMuted { get; set; }

    public float Volume
    {
        get => _volume;
        set
        {
            float max = MaxVolume;
            if (float.IsNaN(value) || value < 0.0f || value > max)
                throw new ArgumentOutOfRangeException(nameof(value), value, $"Node volume fader must be within [0.0, {max:0.0}].");
            _volume = value;
        }
    }

    public float VolumeDecibels => _volume > 0.00001f ? 20.0f * MathF.Log10(_volume) : -96.0f;

    public IReadOnlyList<AudioPin> InputPins => InputPinList.AsReadOnly();
    public IReadOnlyList<AudioPin> OutputPins => OutputPinList.AsReadOnly();

    protected AudioNode(string id, string name)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Name = name ?? throw new ArgumentNullException(nameof(name));
    }

    public AudioPin? FindPin(string pinId, PortDirection? direction = null)
    {
        if (direction == null || direction == PortDirection.Input)
        {
            var pin = InputPinList.Find(p => string.Equals(p.Id, pinId, StringComparison.OrdinalIgnoreCase));
            if (pin != null) return pin;
        }

        if (direction == null || direction == PortDirection.Output)
        {
            var pin = OutputPinList.Find(p => string.Equals(p.Id, pinId, StringComparison.OrdinalIgnoreCase));
            if (pin != null) return pin;
        }

        return null;
    }

    protected AudioPin AddInputPin(string pinId, string name, int channels = 2, AudioFormat? format = null, bool allowMultiple = true)
    {
        var pin = new AudioPin(pinId, Id, name, PortDirection.Input, channels, format, allowMultiple);
        InputPinList.Add(pin);
        AdvanceCounterIfNumeric(pinId, "in-", ref _nextInputPinId);
        return pin;
    }

    protected AudioPin AddOutputPin(string pinId, string name, int channels = 2, AudioFormat? format = null, bool allowMultiple = true)
    {
        var pin = new AudioPin(pinId, Id, name, PortDirection.Output, channels, format, allowMultiple);
        OutputPinList.Add(pin);
        AdvanceCounterIfNumeric(pinId, "out-", ref _nextOutputPinId);
        return pin;
    }

    protected void UpdatePinsFormat(AudioFormat? format)
    {
        if (format == null) return;

        foreach (var pin in InputPinList)
        {
            pin.Format = format;
            pin.Channels = format.Channels;
        }

        foreach (var pin in OutputPinList)
        {
            pin.Format = format;
            pin.Channels = format.Channels;
        }
    }

    public void RegisterPresetPort(string pinId, string name, PortDirection direction, int channels)
    {
        if (string.IsNullOrWhiteSpace(pinId)) return;
        int safeCh = Math.Clamp(channels > 0 ? channels : (PinFormat?.Channels ?? 2), 1, 32);

        if (direction == PortDirection.Input && SupportsDynamicInputPins)
        {
            if (FindPin(pinId, PortDirection.Input) == null)
            {
                AddInputPin(pinId, string.IsNullOrWhiteSpace(name) ? "Вход" : name, safeCh, PinFormat, allowMultiple: true);
            }
        }
        else if (direction == PortDirection.Output && SupportsDynamicOutputPins)
        {
            if (FindPin(pinId, PortDirection.Output) == null)
            {
                AddOutputPin(pinId, string.IsNullOrWhiteSpace(name) ? "Выход" : name, safeCh, PinFormat, allowMultiple: true);
            }
        }
    }

    public AudioPin GetOrCreateInputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeIncomingLinks)
    {
        if (!SupportsDynamicInputPins)
        {
            if (!string.IsNullOrWhiteSpace(requestedPinId))
            {
                return FindPin(requestedPinId, PortDirection.Input)
                    ?? throw new PinNotFoundException(Id, $"Input pin '{requestedPinId}' not found on node '{Id}'.");
            }

            return InputPinList.FirstOrDefault()
                ?? throw new PinNotFoundException(Id, $"Node '{Id}' has no input pins.");
        }

        var occupiedIds = new HashSet<string>(
            activeIncomingLinks.Select(l => l.TargetPortId),
            StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(requestedPinId))
        {
            var existing = FindPin(requestedPinId, PortDirection.Input);
            if (existing != null)
            {
                if (!existing.AllowMultipleConnections && occupiedIds.Contains(existing.Id))
                    return existing;

                if (!occupiedIds.Contains(existing.Id))
                    return existing;
            }
            else if (IsCompatibleDynamicPinId(requestedPinId, PortDirection.Input))
            {
                if (!occupiedIds.Contains(requestedPinId))
                {
                    var fmt = PinFormat;
                    int ch = fmt?.Channels ?? 2;
                    return AddInputPin(requestedPinId, $"Вход {InputPinList.Count + 1}", ch, fmt, allowMultiple: true);
                }
            }
            else
            {
                throw new PinNotFoundException(Id, $"Input pin '{requestedPinId}' not found on node '{Id}'.");
            }
        }

        return EnsureFreeInputPin(occupiedIds);
    }

    public AudioPin GetOrCreateOutputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeOutgoingLinks)
    {
        if (!SupportsDynamicOutputPins)
        {
            if (!string.IsNullOrWhiteSpace(requestedPinId))
            {
                return FindPin(requestedPinId, PortDirection.Output)
                    ?? throw new PinNotFoundException(Id, $"Output pin '{requestedPinId}' not found on node '{Id}'.");
            }

            return OutputPinList.FirstOrDefault()
                ?? throw new PinNotFoundException(Id, $"Node '{Id}' has no output pins.");
        }

        var occupiedIds = new HashSet<string>(
            activeOutgoingLinks.Select(l => l.SourcePortId),
            StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(requestedPinId))
        {
            var existing = FindPin(requestedPinId, PortDirection.Output);
            if (existing != null)
            {
                if (!existing.AllowMultipleConnections && occupiedIds.Contains(existing.Id))
                    return existing;

                if (!occupiedIds.Contains(existing.Id))
                    return existing;
            }
            else if (IsCompatibleDynamicPinId(requestedPinId, PortDirection.Output))
            {
                if (!occupiedIds.Contains(requestedPinId))
                {
                    var fmt = PinFormat;
                    int ch = fmt?.Channels ?? 2;
                    return AddOutputPin(requestedPinId, $"Выход {OutputPinList.Count + 1}", ch, fmt, allowMultiple: true);
                }
            }
            else
            {
                throw new PinNotFoundException(Id, $"Output pin '{requestedPinId}' not found on node '{Id}'.");
            }
        }

        return EnsureFreeOutputPin(occupiedIds);
    }

    public virtual void SyncDynamicPins(
        IEnumerable<RouteLink> incomingLinks,
        IEnumerable<RouteLink> outgoingLinks)
    {
        var fmt = PinFormat;
        int ch = fmt?.Channels ?? 2;

        if (SupportsDynamicInputPins)
        {
            var occupiedInIds = incomingLinks
                .Select(l => l.TargetPortId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var occupiedInSet = new HashSet<string>(occupiedInIds, StringComparer.OrdinalIgnoreCase);
            var retainedInputs = new List<AudioPin>(occupiedInIds.Count + 1);

            foreach (var pin in InputPinList)
            {
                if (occupiedInSet.Contains(pin.Id))
                {
                    retainedInputs.Add(pin);
                }
            }

            foreach (string inId in occupiedInIds)
            {
                if (!retainedInputs.Any(p => string.Equals(p.Id, inId, StringComparison.OrdinalIgnoreCase)))
                {
                    AdvanceCounterIfNumeric(inId, "in-", ref _nextInputPinId);
                    retainedInputs.Add(new AudioPin(inId, Id, "Вход", PortDirection.Input, ch, fmt, allowMultipleConnections: true));
                }
            }

            var existingFreeInput = InputPinList.LastOrDefault(p => !occupiedInSet.Contains(p.Id));
            if (existingFreeInput == null)
            {
                string newInId = AllocateNextPinId("in-", ref _nextInputPinId, retainedInputs);
                existingFreeInput = new AudioPin(newInId, Id, "Вход", PortDirection.Input, ch, fmt, allowMultipleConnections: true);
            }
            retainedInputs.Add(existingFreeInput);

            InputPinList.Clear();
            for (int i = 0; i < retainedInputs.Count; i++)
            {
                var p = retainedInputs[i];
                p.Name = $"Вход {i + 1}";
                p.Channels = ch;
                p.Format = fmt;
                InputPinList.Add(p);
            }
        }

        if (SupportsDynamicOutputPins)
        {
            var occupiedOutIds = outgoingLinks
                .Select(l => l.SourcePortId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var occupiedOutSet = new HashSet<string>(occupiedOutIds, StringComparer.OrdinalIgnoreCase);
            var retainedOutputs = new List<AudioPin>(occupiedOutIds.Count + 1);

            foreach (var pin in OutputPinList)
            {
                if (occupiedOutSet.Contains(pin.Id))
                {
                    retainedOutputs.Add(pin);
                }
            }

            foreach (string outId in occupiedOutIds)
            {
                if (!retainedOutputs.Any(p => string.Equals(p.Id, outId, StringComparison.OrdinalIgnoreCase)))
                {
                    AdvanceCounterIfNumeric(outId, "out-", ref _nextOutputPinId);
                    retainedOutputs.Add(new AudioPin(outId, Id, "Выход", PortDirection.Output, ch, fmt, allowMultipleConnections: true));
                }
            }

            var existingFreeOutput = OutputPinList.LastOrDefault(p => !occupiedOutSet.Contains(p.Id));
            if (existingFreeOutput == null)
            {
                string newOutId = AllocateNextPinId("out-", ref _nextOutputPinId, retainedOutputs);
                existingFreeOutput = new AudioPin(newOutId, Id, "Выход", PortDirection.Output, ch, fmt, allowMultipleConnections: true);
            }
            retainedOutputs.Add(existingFreeOutput);

            OutputPinList.Clear();
            for (int i = 0; i < retainedOutputs.Count; i++)
            {
                var p = retainedOutputs[i];
                p.Name = $"Выход {i + 1}";
                p.Channels = ch;
                p.Format = fmt;
                OutputPinList.Add(p);
            }
        }
    }

    protected AudioPin EnsureFreeInputPin(HashSet<string> occupiedIds)
    {
        var free = InputPinList.FirstOrDefault(p => !occupiedIds.Contains(p.Id));
        if (free != null) return free;

        var fmt = PinFormat;
        int ch = fmt?.Channels ?? 2;
        string newId = AllocateNextPinId("in-", ref _nextInputPinId, InputPinList);
        return AddInputPin(newId, $"Вход {InputPinList.Count + 1}", ch, fmt, allowMultiple: true);
    }

    protected AudioPin EnsureFreeOutputPin(HashSet<string> occupiedIds)
    {
        var free = OutputPinList.FirstOrDefault(p => !occupiedIds.Contains(p.Id));
        if (free != null) return free;

        var fmt = PinFormat;
        int ch = fmt?.Channels ?? 2;
        string newId = AllocateNextPinId("out-", ref _nextOutputPinId, OutputPinList);
        return AddOutputPin(newId, $"Выход {OutputPinList.Count + 1}", ch, fmt, allowMultiple: true);
    }

    private static bool IsCompatibleDynamicPinId(string pinId, PortDirection direction)
    {
        string prefix = direction == PortDirection.Input ? "in-" : "out-";
        return pinId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(pinId[prefix.Length..], out int num) &&
               num >= 0 && num <= 64;
    }

    private static string AllocateNextPinId(string prefix, ref int counter, List<AudioPin> existingPins)
    {
        while (true)
        {
            string candidate = $"{prefix}{counter++}";
            if (!existingPins.Any(p => string.Equals(p.Id, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }
    }

    private static void AdvanceCounterIfNumeric(string pinId, string prefix, ref int counter)
    {
        if (pinId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(pinId[prefix.Length..], out int num) &&
            num >= counter)
        {
            counter = num + 1;
        }
    }

    public virtual IEnumerable<GraphValidationError> Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
            yield return new GraphValidationError(Id, "Node ID cannot be empty.");
    }
}