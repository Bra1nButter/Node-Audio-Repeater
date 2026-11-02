using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

/// <summary>
/// Repeater / Mixer node with dynamic pin allocation:
/// Always maintains (X occupied + 1 free) input pins and (Y occupied + 1 free) output pins.
/// </summary>
public sealed class AudioMixerNode : AudioNode
{
    private int _nextInputPinId = 1;
    private int _nextOutputPinId = 1;
    private AudioFormat? _busFormat;

    public override AudioNodeType NodeType => AudioNodeType.Mixer;

    public QualityMode QualityMode { get; set; } = QualityMode.AutoBestSource;

    public AudioFormat? BusFormat
    {
        get => _busFormat;
        set
        {
            _busFormat = value;
            if (value != null)
            {
                foreach (var pin in InputPinList)
                {
                    pin.Format = value;
                    pin.Channels = value.Channels;
                }
                foreach (var pin in OutputPinList)
                {
                    pin.Format = value;
                    pin.Channels = value.Channels;
                }
            }
        }
    }

    public ChannelMatrix? CustomMatrix { get; set; }
    public bool EnableSafetyLimiter { get; set; } = true;

    public AudioPin DefaultInputPin => InputPinList.LastOrDefault() ?? EnsureFreeInputPin([]);
    public AudioPin DefaultOutputPin => OutputPinList.LastOrDefault() ?? EnsureFreeOutputPin([]);

    public AudioMixerNode(string id, string name, int channels = 2, AudioFormat? busFormat = null)
        : base(id, name)
    {
        _busFormat = busFormat ?? AudioFormat.Canonical(48000, Math.Clamp(channels, 1, 32));
        SyncDynamicPins([], []);
    }

    public AudioPin GetOrCreateInputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeIncomingLinks)
    {
        var occupiedIds = new HashSet<string>(
            activeIncomingLinks.Select(l => l.TargetPortId),
            StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(requestedPinId))
        {
            var existing = FindPin(requestedPinId, PortDirection.Input);
            if (existing != null && !occupiedIds.Contains(existing.Id))
            {
                return existing;
            }
            if (existing == null && !occupiedIds.Contains(requestedPinId))
            {
                int ch = _busFormat?.Channels ?? 2;
                var created = AddInputPin(requestedPinId, $"Вход {InputPinList.Count + 1}", ch, _busFormat, allowMultiple: true);
                AdvanceCounterIfNumeric(requestedPinId, "in-", ref _nextInputPinId);
                return created;
            }
        }

        return EnsureFreeInputPin(occupiedIds);
    }

    public AudioPin GetOrCreateOutputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeOutgoingLinks)
    {
        var occupiedIds = new HashSet<string>(
            activeOutgoingLinks.Select(l => l.SourcePortId),
            StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(requestedPinId))
        {
            var existing = FindPin(requestedPinId, PortDirection.Output);
            if (existing != null && !occupiedIds.Contains(existing.Id))
            {
                return existing;
            }
            if (existing == null && !occupiedIds.Contains(requestedPinId))
            {
                int ch = _busFormat?.Channels ?? 2;
                var created = AddOutputPin(requestedPinId, $"Выход {OutputPinList.Count + 1}", ch, _busFormat, allowMultiple: true);
                AdvanceCounterIfNumeric(requestedPinId, "out-", ref _nextOutputPinId);
                return created;
            }
        }

        return EnsureFreeOutputPin(occupiedIds);
    }

    /// <summary>
    /// Enforces the (X occupied + 1 free) invariant for both InputPins and OutputPins.
    /// </summary>
    public void SyncDynamicPins(
        IEnumerable<RouteLink> incomingLinks,
        IEnumerable<RouteLink> outgoingLinks)
    {
        int ch = _busFormat?.Channels ?? 2;

        // 1. Input Pins: retain occupied pins in order, remove extra free pins, ensure exactly 1 free pin at the end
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
                retainedInputs.Add(new AudioPin(inId, Id, "Вход", PortDirection.Input, ch, _busFormat, allowMultipleConnections: true));
            }
        }

        var existingFreeInput = InputPinList.LastOrDefault(p => !occupiedInSet.Contains(p.Id));
        if (existingFreeInput == null)
        {
            string newInId = AllocateNextPinId("in-", ref _nextInputPinId, retainedInputs);
            existingFreeInput = new AudioPin(newInId, Id, "Вход", PortDirection.Input, ch, _busFormat, allowMultipleConnections: true);
        }
        retainedInputs.Add(existingFreeInput);

        InputPinList.Clear();
        for (int i = 0; i < retainedInputs.Count; i++)
        {
            var p = retainedInputs[i];
            p.Name = $"Вход {i + 1}";
            p.Channels = ch;
            p.Format = _busFormat;
            InputPinList.Add(p);
        }

        // 2. Output Pins: retain occupied pins in order, remove extra free pins, ensure exactly 1 free pin at the end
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
                retainedOutputs.Add(new AudioPin(outId, Id, "Выход", PortDirection.Output, ch, _busFormat, allowMultipleConnections: true));
            }
        }

        var existingFreeOutput = OutputPinList.LastOrDefault(p => !occupiedOutSet.Contains(p.Id));
        if (existingFreeOutput == null)
        {
            string newOutId = AllocateNextPinId("out-", ref _nextOutputPinId, retainedOutputs);
            existingFreeOutput = new AudioPin(newOutId, Id, "Выход", PortDirection.Output, ch, _busFormat, allowMultipleConnections: true);
        }
        retainedOutputs.Add(existingFreeOutput);

        OutputPinList.Clear();
        for (int i = 0; i < retainedOutputs.Count; i++)
        {
            var p = retainedOutputs[i];
            p.Name = $"Выход {i + 1}";
            p.Channels = ch;
            p.Format = _busFormat;
            OutputPinList.Add(p);
        }
    }

    private AudioPin EnsureFreeInputPin(HashSet<string> occupiedIds)
    {
        var free = InputPinList.FirstOrDefault(p => !occupiedIds.Contains(p.Id));
        if (free != null) return free;

        int ch = _busFormat?.Channels ?? 2;
        string newId = AllocateNextPinId("in-", ref _nextInputPinId, InputPinList);
        return AddInputPin(newId, $"Вход {InputPinList.Count + 1}", ch, _busFormat, allowMultiple: true);
    }

    private AudioPin EnsureFreeOutputPin(HashSet<string> occupiedIds)
    {
        var free = OutputPinList.FirstOrDefault(p => !occupiedIds.Contains(p.Id));
        if (free != null) return free;

        int ch = _busFormat?.Channels ?? 2;
        string newId = AllocateNextPinId("out-", ref _nextOutputPinId, OutputPinList);
        return AddOutputPin(newId, $"Выход {OutputPinList.Count + 1}", ch, _busFormat, allowMultiple: true);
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
}