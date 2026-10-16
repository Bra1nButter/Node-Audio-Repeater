# Handoff Report: Graph Model & DAG Topology Architecture (Milestone 3)

**Agent:** `m3_explorer_1` (Graph Model & DAG Topology Explorer)  
**Target Audience:** Orchestrator (`df31cf37-0a65-49e7-aeba-e86e971d080b`), Milestone 3 Workers (`m3_worker_1`), Peer Explorers (`m3_explorer_2`, `m3_explorer_3`)  
**Scope:** Single Source of Truth (SSoT) Graph Data Model in `src/NodeAudioRepeater.Core/Graph`, Node Hierarchy, Ports/Pins, Route Links, Mutation Engine, Cycle Detection, Kahn's Topological Sorting, Multi-Input Mixing, Multi-Output Splitting, and Validation Rules.

---

## 1. Observation

Direct observations from the repository, architecture specifications, and existing DSP codebase:

1. **Project Architecture Interface (`PROJECT.md:124-136`):**
   ```csharp
   public interface IAudioRoutingGraph {
       IReadOnlyList<AudioNode> Nodes { get; }
       IReadOnlyList<RouteLink> Links { get; }
       void AddNode(AudioNode node);
       void RemoveNode(string nodeId);
       void Connect(string sourceNodeId, string targetNodeId, RouteParameters parameters);
       void Disconnect(string linkId);
       void SetVolume(string entityId, float volume);
       void SetMute(string entityId, bool muted);
       GraphExecutionPlan CompileExecutionPlan();
   }
   ```
2. **Feature Inventory Requirements (`PROJECT.md:71-74`):**
   - Feature 14: "M:N Routing Graph Model: Directed Acyclic Graph supporting multi-source mixing, splitting, and repeating (Milestone 3)."
   - Feature 15: "Lock-Free RCU Plan Swapping: Dynamic topology mutations during live playback via atomic pointer exchange (Milestone 3)."
   - Feature 17: "JSON Configuration Persistence: Full serialization and deserialization of graph topology and settings to/from JSON (Milestone 3)."
3. **Volume and DSP Constraints (`src/NodeAudioRepeater.Core/Dsp/IVolumeController.cs:12-14`):**
   - Fader gain range is explicitly defined as `[0.0, 2.0]` linear amplitude ($-\infty\text{ dB}$ to $+6.02\text{ dB}$).
   - Mute state is boolean with smooth raised-cosine interpolation handled by the DSP layer.
4. **Channel Matrix & Format Conversions (`src/NodeAudioRepeater.Core/Dsp/ChannelMatrix.cs:266-368` and `AudioFormat.cs:8-77`):**
   - `ChannelMatrix` provides zero-allocation transformation matrices for Stereo-to-Mono, Mono-to-Stereo, 5.1-to-Stereo, 7.1-to-Stereo, 7.1-to-5.1, and Stereo-to-5.1.
   - `AudioFormat` defines `SampleRate`, `BitDepth` (16, 24, 32), `Channels` (1-32), and `AudioEncoding` (`IeeeFloat`, `Pcm`).
   - Links between disparate nodes must evaluate if resampling (`SourceFormat.SampleRate != TargetFormat.SampleRate`), channel conversion (`SourceFormat.Channels != TargetFormat.Channels`), or bit depth conversion is required.
5. **Existing Folder Layout (`src/NodeAudioRepeater.Core`):**
   - Currently contains `Dsp/`, `Interfaces/`, `Mocks/`, `Models/`.
   - `src/NodeAudioRepeater.Core/Graph/` does not yet exist and is designated to be created in Milestone 3.
6. **Peer Explorer Boundaries:**
   - `m3_explorer_2` is responsible for `GraphExecutionPlan`, audio worker steps, cache-line padded `SpscRingBuffer<float>`, and RCU atomic plan swapping in `NodeAudioRepeater.Engine`.
   - `m3_explorer_3` is responsible for `System.Text.Json` DTOs, versioned schema validation, and preset serialization in `NodeAudioRepeater.Core/Serialization`.

---

## 2. Logic Chain

1. **Separation of Concerns:**
   - The graph model in `NodeAudioRepeater.Core/Graph` serves as the Single Source of Truth (SSoT) for the routing topology.
   - It must remain completely independent of WASAPI hardware driver callbacks or COM pointers, holding high-level audio descriptors, node parameters, port configurations, and link relationships.
   - Thread safety must be enforced on the graph model: operations (`AddNode`, `RemoveNode`, `Connect`, `Disconnect`, `SetVolume`, `SetMute`) may originate from the UI thread, background deserializer, or text DSL editor, while the audio engine thread reads immutable execution plans.
2. **Node Specialization:**
   - Audio routing graphs have three distinct operational roles:
     - **Sources (`InputDeviceNode`)**: Acquire audio from hardware/virtual capture endpoints. They have 0 input pins and 1+ output pins.
     - **Processors/Mixers (`AudioMixerNode`)**: Aggregate multiple incoming streams (M:1 summing), apply bus volume/mute, perform optional safety limiting, and distribute audio (1:N splitting). They have 1+ input pins and 1+ output pins.
     - **Sinks (`OutputDeviceNode`)**: Render audio to hardware/virtual render endpoints. They have 1+ input pins (supporting M:1 summing directly into the device) and 0 output pins.
3. **Pin and Port Abstraction:**
   - Multi-input mixing (M:1) requires input pins to support multiple incoming links (`AllowMultipleConnections = true`).
   - Multi-output fan-out (1:N) requires output pins to feed multiple target pins simultaneously.
   - Enforcing port directions (`OutputPin -> InputPin`) strictly prevents backwards or invalid connections at the data model level.
4. **Prevention of Feedback Loops & Deadlocks (Strict DAG Invariant):**
   - Unbuffered feedback loops in digital audio repeaters cause infinite amplitude blowup, buffer deadlocks, or non-terminating dependency resolution.
   - To guarantee stability, the routing graph MUST be a strictly Directed Acyclic Graph (DAG).
   - A two-tier cycle strategy is required:
     - **Speculative Reachability Check on `Connect`**: An $O(V + E)$ BFS check from `targetNode` to `sourceNode`. If `sourceNode` is already reachable from `targetNode`, the connection is immediately rejected before mutating state, throwing `GraphCycleException`.
     - **Topological Sorting via Kahn's Algorithm**: Orders nodes such that every dependency appears before its consumer. If the number of processed nodes is less than $|V|$, a cycle exists and diagnostic loop information is generated.
5. **Cascading Mutations & Referential Integrity:**
   - Removing a node must automatically remove all connected links (both incoming and outgoing). This guarantees that orphaned links with invalid endpoint references never exist in the graph.
   - Orphan nodes (nodes with 0 incoming and 0 outgoing links) are syntactically valid in a visual canvas (e.g., a newly placed device node before wiring), but are reported as `GraphValidationWarning` so the execution compiler can ignore them during playback.

---

## 3. Caveats

1. **Delay-Line Feedback:** Real-world physical sound mixing consoles sometimes allow feedback loops if an explicit delay buffer is present. However, for ultra-low latency routing (1–3 ms) in Node Audio Repeater, feedback cycles are strictly prohibited to prevent acoustic oscillation and buffer deadlocks.
2. **Channel Matrix Customization:** The graph model supplies default channel matrices (Stereo $\leftrightarrow$ Mono, 5.1 $\leftrightarrow$ Stereo, 7.1 $\leftrightarrow$ Stereo). Custom arbitrary weighting is supported via `RouteParameters.CustomChannelMatrix`, but arbitrary matrices must match the source and target channel counts.
3. **Existing DSP Unit Test Baseline:** During exploration, 4 existing M2 unit tests in `ResamplerTests`, `WatermarkControllerTests`, and `SoftKneePeakLimiterTests` exhibited floating-point tolerance variations under `net10.0`. These relate solely to M2 DSP filter tuning and do not impact or impede Milestone 3 Graph Model architecture.

---

## 4. Conclusion & Recommended Architecture for Worker

The worker should implement the graph architecture in `src/NodeAudioRepeater.Core/Graph`. Below are the exact class designs, interfaces, and algorithms.

### 4.1 Namespace and File Structure

```
src/NodeAudioRepeater.Core/
└── Graph/
    ├── IAudioRoutingGraph.cs
    ├── AudioRoutingGraphModel.cs
    ├── AudioPin.cs
    ├── PortDirection.cs
    ├── RouteLink.cs
    ├── RouteParameters.cs
    ├── RouteConversionMetadata.cs
    ├── GraphValidationResult.cs
    ├── GraphValidationError.cs
    ├── GraphValidationWarning.cs
    ├── GraphTopologySorter.cs
    ├── TopologicalSortResult.cs
    ├── CycleInfo.cs
    ├── Nodes/
    │   ├── AudioNode.cs
    │   ├── AudioNodeType.cs
    │   ├── InputDeviceNode.cs
    │   ├── AudioMixerNode.cs
    │   └── OutputDeviceNode.cs
    ├── Events/
    │   ├── GraphChangedEventArgs.cs
    │   ├── NodeEventArgs.cs
    │   ├── LinkEventArgs.cs
    │   └── ParameterChangedEventArgs.cs
    └── Exceptions/
        ├── GraphCycleException.cs
        ├── GraphValidationException.cs
        ├── NodeNotFoundException.cs
        ├── PinNotFoundException.cs
        └── InvalidRouteException.cs
```

---

### 4.2 Port & Pin Definitions (`PortDirection.cs`, `AudioPin.cs`)

```csharp
namespace NodeAudioRepeater.Core.Graph;

public enum PortDirection
{
    Input = 0,
    Output = 1
}

public sealed class AudioPin
{
    public string Id { get; }
    public string NodeId { get; }
    public string Name { get; set; }
    public PortDirection Direction { get; }
    public int Channels { get; set; }
    public AudioFormat? Format { get; set; }
    public bool AllowMultipleConnections { get; }

    public bool IsInput => Direction == PortDirection.Input;
    public bool IsOutput => Direction == PortDirection.Output;

    public AudioPin(
        string id,
        string nodeId,
        string name,
        PortDirection direction,
        int channels = 2,
        AudioFormat? format = null,
        bool allowMultipleConnections = true)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Direction = direction;
        Channels = channels > 0 ? channels : throw new ArgumentOutOfRangeException(nameof(channels));
        Format = format;
        AllowMultipleConnections = allowMultipleConnections;
    }

    public override string ToString() => $"{NodeId}:{Id} ({Direction}, {Channels}ch)";
}
```

---

### 4.3 Node Hierarchy (`AudioNode.cs` & Subclasses)

#### Base Class: `AudioNode.cs`
```csharp
using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph.Nodes;

public enum AudioNodeType
{
    InputDevice = 0,
    Mixer = 1,
    OutputDevice = 2
}

public abstract class AudioNode
{
    private readonly List<AudioPin> _inputPins = new();
    private readonly List<AudioPin> _outputPins = new();
    private float _volume = 1.0f;

    public string Id { get; init; }
    public string Name { get; set; }
    public abstract AudioNodeType NodeType { get; }

    // Canvas visual coordinates (SSoT for UI Canvas & JSON persistence)
    public double PositionX { get; set; }
    public double PositionY { get; set; }

    public bool IsEnabled { get; set; } = true;
    public bool IsMuted { get; set; } = false;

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
```

#### `InputDeviceNode.cs`
```csharp
namespace NodeAudioRepeater.Core.Graph.Nodes;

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
```

#### `AudioMixerNode.cs`
```csharp
using NodeAudioRepeater.Core.Dsp;

namespace NodeAudioRepeater.Core.Graph.Nodes;

public sealed class AudioMixerNode : AudioNode
{
    public override AudioNodeType NodeType => AudioNodeType.Mixer;

    public QualityMode QualityMode { get; set; } = QualityMode.AutoBestSource;
    public AudioFormat? BusFormat { get; set; }
    public ChannelMatrix? CustomMatrix { get; set; }
    public bool EnableSafetyLimiter { get; set; } = true;

    public AudioPin DefaultInputPin { get; }
    public AudioPin DefaultOutputPin { get; }

    public AudioMixerNode(string id, string name, int channels = 2, AudioFormat? busFormat = null)
        : base(id, name)
    {
        BusFormat = busFormat;
        // Allows multiple inputs (M:1 summing)
        DefaultInputPin = AddInputPin("in-0", "Bus In", channels, busFormat, allowMultiple: true);
        // Allows multiple outputs (1:N splitting)
        DefaultOutputPin = AddOutputPin("out-0", "Bus Out", channels, busFormat, allowMultiple: true);
    }
}
```

#### `OutputDeviceNode.cs`
```csharp
namespace NodeAudioRepeater.Core.Graph.Nodes;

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
```

---

### 4.4 Links & Conversion Metadata (`RouteLink.cs`, `RouteParameters.cs`)

```csharp
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed record RouteParameters(
    float Volume = 1.0f,
    bool IsMuted = false,
    ChannelMatrix? CustomChannelMatrix = null,
    string? Label = null);

public sealed record RouteConversionMetadata(
    AudioFormat SourceFormat,
    AudioFormat TargetFormat,
    bool RequiresResampling,
    bool RequiresBitDepthConversion,
    bool RequiresChannelMapping,
    ChannelMatrix? ChannelMatrix)
{
    public bool IsDirectPassThrough =>
        !RequiresResampling && !RequiresBitDepthConversion && !RequiresChannelMapping;
}

public sealed class RouteLink
{
    private float _volume = 1.0f;

    public string Id { get; }
    public string SourceNodeId { get; }
    public string SourcePortId { get; }
    public string TargetNodeId { get; }
    public string TargetPortId { get; }

    public string? Label { get; set; }
    public bool IsMuted { get; set; }

    public float Volume
    {
        get => _volume;
        set
        {
            if (value < 0.0f || value > 2.0f)
                throw new ArgumentOutOfRangeException(nameof(value), value, "Route link volume fader must be within [0.0, 2.0] (+6.02 dB max).");
            _volume = value;
        }
    }

    public float VolumeDecibels => _volume > 0.00001f ? 20.0f * MathF.Log10(_volume) : -96.0f;

    public RouteConversionMetadata? ConversionMetadata { get; set; }

    public RouteLink(
        string id,
        string sourceNodeId,
        string sourcePortId,
        string targetNodeId,
        string targetPortId,
        float volume = 1.0f,
        bool isMuted = false,
        string? label = null)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        SourceNodeId = sourceNodeId ?? throw new ArgumentNullException(nameof(sourceNodeId));
        SourcePortId = sourcePortId ?? throw new ArgumentNullException(nameof(sourcePortId));
        TargetNodeId = targetNodeId ?? throw new ArgumentNullException(nameof(targetNodeId));
        TargetPortId = targetPortId ?? throw new ArgumentNullException(nameof(targetPortId));
        Volume = volume;
        IsMuted = isMuted;
        Label = label;
    }

    public override string ToString() => $"{SourceNodeId}:{SourcePortId} -> {TargetNodeId}:{TargetPortId} (Vol: {_volume:F2})";
}
```

---

### 4.5 Graph Interface & SSoT Implementation (`IAudioRoutingGraph.cs`, `AudioRoutingGraphModel.cs`)

#### Interface: `IAudioRoutingGraph.cs`
```csharp
using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Graph.Nodes;
using NodeAudioRepeater.Core.Graph.Events;

namespace NodeAudioRepeater.Core.Graph;

public interface IAudioRoutingGraph
{
    IReadOnlyList<AudioNode> Nodes { get; }
    IReadOnlyList<RouteLink> Links { get; }

    // Mutations
    void AddNode(AudioNode node);
    bool RemoveNode(string nodeId);
    RouteLink Connect(string sourceNodeId, string targetNodeId, RouteParameters? parameters = null);
    RouteLink Connect(string sourceNodeId, string sourcePortId, string targetNodeId, string targetPortId, RouteParameters? parameters = null);
    bool Disconnect(string linkId);
    bool Disconnect(string sourceNodeId, string targetNodeId);
    void SetVolume(string entityId, float volume);
    void SetMute(string entityId, bool muted);
    void Clear();

    // Query & Validation
    AudioNode? GetNode(string nodeId);
    RouteLink? GetLink(string linkId);
    IEnumerable<RouteLink> GetIncomingLinks(string targetNodeId);
    IEnumerable<RouteLink> GetOutgoingLinks(string sourceNodeId);
    bool CanConnect(string sourceNodeId, string targetNodeId, out string? reason);
    GraphValidationResult Validate();
    TopologicalSortResult GetTopologicalOrder();

    // Events
    event EventHandler<GraphChangedEventArgs>? GraphChanged;
    event EventHandler<NodeEventArgs>? NodeAdded;
    event EventHandler<NodeEventArgs>? NodeRemoved;
    event EventHandler<LinkEventArgs>? LinkAdded;
    event EventHandler<LinkEventArgs>? LinkRemoved;
    event EventHandler<ParameterChangedEventArgs>? ParameterChanged;
}
```

#### SSoT Implementation: `AudioRoutingGraphModel.cs`
```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph.Events;
using NodeAudioRepeater.Core.Graph.Exceptions;
using NodeAudioRepeater.Core.Graph.Nodes;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed class AudioRoutingGraphModel : IAudioRoutingGraph
{
    private readonly object _lock = new();
    private readonly Dictionary<string, AudioNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RouteLink> _links = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler<GraphChangedEventArgs>? GraphChanged;
    public event EventHandler<NodeEventArgs>? NodeAdded;
    public event EventHandler<NodeEventArgs>? NodeRemoved;
    public event EventHandler<LinkEventArgs>? LinkAdded;
    public event EventHandler<LinkEventArgs>? LinkRemoved;
    public event EventHandler<ParameterChangedEventArgs>? ParameterChanged;

    public IReadOnlyList<AudioNode> Nodes
    {
        get
        {
            lock (_lock) return _nodes.Values.ToList().AsReadOnly();
        }
    }

    public IReadOnlyList<RouteLink> Links
    {
        get
        {
            lock (_lock) return _links.Values.ToList().AsReadOnly();
        }
    }

    public void AddNode(AudioNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        lock (_lock)
        {
            if (_nodes.ContainsKey(node.Id))
                throw new InvalidOperationException($"Node with ID '{node.Id}' already exists in the graph.");

            _nodes[node.Id] = node;
            NodeAdded?.Invoke(this, new NodeEventArgs(node));
            GraphChanged?.Invoke(this, new GraphChangedEventArgs(GraphChangeType.NodeAdded, node));
        }
    }

    public bool RemoveNode(string nodeId)
    {
        ArgumentNullException.ThrowIfNull(nodeId);
        lock (_lock)
        {
            if (!_nodes.TryGetValue(nodeId, out var node))
                return false;

            // Cascade remove all incoming and outgoing links
            var linksToRemove = _links.Values
                .Where(l => string.Equals(l.SourceNodeId, nodeId, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(l.TargetNodeId, nodeId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var link in linksToRemove)
            {
                _links.Remove(link.Id);
                LinkRemoved?.Invoke(this, new LinkEventArgs(link));
            }

            _nodes.Remove(nodeId);
            NodeRemoved?.Invoke(this, new NodeEventArgs(node));
            GraphChanged?.Invoke(this, new GraphChangedEventArgs(GraphChangeType.NodeRemoved, node, linksToRemove));

            return true;
        }
    }

    public RouteLink Connect(string sourceNodeId, string targetNodeId, RouteParameters? parameters = null)
    {
        lock (_lock)
        {
            if (!_nodes.TryGetValue(sourceNodeId, out var sourceNode))
                throw new NodeNotFoundException(sourceNodeId, $"Source node '{sourceNodeId}' was not found.");
            if (!_nodes.TryGetValue(targetNodeId, out var targetNode))
                throw new NodeNotFoundException(targetNodeId, $"Target node '{targetNodeId}' was not found.");

            var sourcePin = sourceNode.OutputPins.FirstOrDefault()
                ?? throw new PinNotFoundException(sourceNodeId, "Node has no output pins.");
            var targetPin = targetNode.InputPins.FirstOrDefault()
                ?? throw new PinNotFoundException(targetNodeId, "Node has no input pins.");

            return Connect(sourceNodeId, sourcePin.Id, targetNodeId, targetPin.Id, parameters);
        }
    }

    public RouteLink Connect(
        string sourceNodeId,
        string sourcePortId,
        string targetNodeId,
        string targetPortId,
        RouteParameters? parameters = null)
    {
        lock (_lock)
        {
            if (!_nodes.TryGetValue(sourceNodeId, out var sourceNode))
                throw new NodeNotFoundException(sourceNodeId, $"Source node '{sourceNodeId}' not found.");
            if (!_nodes.TryGetValue(targetNodeId, out var targetNode))
                throw new NodeNotFoundException(targetNodeId, $"Target node '{targetNodeId}' not found.");

            var sourcePin = sourceNode.FindPin(sourcePortId, PortDirection.Output)
                ?? throw new PinNotFoundException(sourceNodeId, $"Output pin '{sourcePortId}' not found on node '{sourceNodeId}'.");
            var targetPin = targetNode.FindPin(targetPortId, PortDirection.Input)
                ?? throw new PinNotFoundException(targetNodeId, $"Input pin '{targetPortId}' not found on node '{targetNodeId}'.");

            // Self-loop check
            if (string.Equals(sourceNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase))
                throw new GraphCycleException(sourceNodeId, targetNodeId, "Self-connections are not permitted in DAG topology.");

            // Duplicate link check
            bool linkExists = _links.Values.Any(l =>
                string.Equals(l.SourceNodeId, sourceNodeId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(l.SourcePortId, sourcePortId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(l.TargetNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(l.TargetPortId, targetPortId, StringComparison.OrdinalIgnoreCase));

            if (linkExists)
                throw new InvalidOperationException($"Connection from {sourceNodeId}:{sourcePortId} to {targetNodeId}:{targetPortId} already exists.");

            // Check pin capacity
            if (!targetPin.AllowMultipleConnections)
            {
                bool targetHasLink = _links.Values.Any(l =>
                    string.Equals(l.TargetNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.TargetPortId, targetPortId, StringComparison.OrdinalIgnoreCase));
                if (targetHasLink)
                    throw new InvalidOperationException($"Pin '{targetPortId}' on node '{targetNodeId}' does not allow multiple incoming connections.");
            }

            // Speculative Cycle Check (Is source reachable from target?)
            if (GraphTopologySorter.PathExists(targetNodeId, sourceNodeId, GetOutgoingNeighborIds))
            {
                throw new GraphCycleException(sourceNodeId, targetNodeId,
                    $"Connecting '{sourceNodeId}' to '{targetNodeId}' creates a directed cycle.");
            }

            // Resolve conversion metadata
            var sourceFormat = sourcePin.Format ?? GetNodeDefaultFormat(sourceNode);
            var targetFormat = targetPin.Format ?? GetNodeDefaultFormat(targetNode);
            var metadata = CreateConversionMetadata(sourceFormat, targetFormat, parameters?.CustomChannelMatrix);

            string linkId = $"link_{sourceNodeId}_{sourcePortId}->{targetNodeId}_{targetPortId}";
            var link = new RouteLink(
                linkId,
                sourceNodeId,
                sourcePortId,
                targetNodeId,
                targetPortId,
                parameters?.Volume ?? 1.0f,
                parameters?.IsMuted ?? false,
                parameters?.Label)
            {
                ConversionMetadata = metadata
            };

            _links[linkId] = link;
            LinkAdded?.Invoke(this, new LinkEventArgs(link));
            GraphChanged?.Invoke(this, new GraphChangedEventArgs(GraphChangeType.LinkAdded, link));

            return link;
        }
    }

    public bool Disconnect(string linkId)
    {
        ArgumentNullException.ThrowIfNull(linkId);
        lock (_lock)
        {
            if (!_links.TryGetValue(linkId, out var link))
                return false;

            _links.Remove(linkId);
            LinkRemoved?.Invoke(this, new LinkEventArgs(link));
            GraphChanged?.Invoke(this, new GraphChangedEventArgs(GraphChangeType.LinkRemoved, link));

            return true;
        }
    }

    public bool Disconnect(string sourceNodeId, string targetNodeId)
    {
        lock (_lock)
        {
            var targetLinks = _links.Values
                .Where(l => string.Equals(l.SourceNodeId, sourceNodeId, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(l.TargetNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (targetLinks.Count == 0) return false;

            foreach (var link in targetLinks)
            {
                _links.Remove(link.Id);
                LinkRemoved?.Invoke(this, new LinkEventArgs(link));
                GraphChanged?.Invoke(this, new GraphChangedEventArgs(GraphChangeType.LinkRemoved, link));
            }
            return true;
        }
    }

    public void SetVolume(string entityId, float volume)
    {
        lock (_lock)
        {
            if (_links.TryGetValue(entityId, out var link))
            {
                link.Volume = volume;
                ParameterChanged?.Invoke(this, new ParameterChangedEventArgs(entityId, ParameterType.Volume, volume));
                return;
            }

            if (_nodes.TryGetValue(entityId, out var node))
            {
                node.Volume = volume;
                ParameterChanged?.Invoke(this, new ParameterChangedEventArgs(entityId, ParameterType.Volume, volume));
                return;
            }

            throw new KeyNotFoundException($"No node or link with ID '{entityId}' exists in the graph.");
        }
    }

    public void SetMute(string entityId, bool muted)
    {
        lock (_lock)
        {
            if (_links.TryGetValue(entityId, out var link))
            {
                link.IsMuted = muted;
                ParameterChanged?.Invoke(this, new ParameterChangedEventArgs(entityId, ParameterType.Mute, muted));
                return;
            }

            if (_nodes.TryGetValue(entityId, out var node))
            {
                node.IsMuted = muted;
                ParameterChanged?.Invoke(this, new ParameterChangedEventArgs(entityId, ParameterType.Mute, muted));
                return;
            }

            throw new KeyNotFoundException($"No node or link with ID '{entityId}' exists in the graph.");
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _links.Clear();
            _nodes.Clear();
            GraphChanged?.Invoke(this, new GraphChangedEventArgs(GraphChangeType.Cleared));
        }
    }

    public AudioNode? GetNode(string nodeId)
    {
        lock (_lock) return _nodes.GetValueOrDefault(nodeId);
    }

    public RouteLink? GetLink(string linkId)
    {
        lock (_lock) return _links.GetValueOrDefault(linkId);
    }

    public IEnumerable<RouteLink> GetIncomingLinks(string targetNodeId)
    {
        lock (_lock)
        {
            return _links.Values
                .Where(l => string.Equals(l.TargetNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public IEnumerable<RouteLink> GetOutgoingLinks(string sourceNodeId)
    {
        lock (_lock)
        {
            return _links.Values
                .Where(l => string.Equals(l.SourceNodeId, sourceNodeId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public bool CanConnect(string sourceNodeId, string targetNodeId, out string? reason)
    {
        lock (_lock)
        {
            if (string.Equals(sourceNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase))
            {
                reason = "Cannot connect a node to itself.";
                return false;
            }
            if (!_nodes.ContainsKey(sourceNodeId))
            {
                reason = $"Source node '{sourceNodeId}' does not exist.";
                return false;
            }
            if (!_nodes.ContainsKey(targetNodeId))
            {
                reason = $"Target node '{targetNodeId}' does not exist.";
                return false;
            }
            if (GraphTopologySorter.PathExists(targetNodeId, sourceNodeId, GetOutgoingNeighborIds))
            {
                reason = $"Connection would create a feedback loop/cycle.";
                return false;
            }

            reason = null;
            return true;
        }
    }

    public GraphValidationResult Validate()
    {
        lock (_lock)
        {
            var errors = new List<GraphValidationError>();
            var warnings = new List<GraphValidationWarning>();

            // 1. Validate Nodes
            foreach (var node in _nodes.Values)
            {
                foreach (var err in node.Validate())
                    errors.Add(err);

                // Check for orphan nodes (warning)
                bool hasIn = _links.Values.Any(l => string.Equals(l.TargetNodeId, node.Id, StringComparison.OrdinalIgnoreCase));
                bool hasOut = _links.Values.Any(l => string.Equals(l.SourceNodeId, node.Id, StringComparison.OrdinalIgnoreCase));

                if (node.NodeType == AudioNodeType.InputDevice && !hasOut)
                    warnings.Add(new GraphValidationWarning(node.Id, $"Input device '{node.Name}' has no outgoing connections."));
                else if (node.NodeType == AudioNodeType.OutputDevice && !hasIn)
                    warnings.Add(new GraphValidationWarning(node.Id, $"Output device '{node.Name}' has no incoming connections."));
                else if (node.NodeType == AudioNodeType.Mixer && !hasIn && !hasOut)
                    warnings.Add(new GraphValidationWarning(node.Id, $"Mixer node '{node.Name}' is disconnected."));
            }

            // 2. Validate Links
            foreach (var link in _links.Values)
            {
                if (!_nodes.ContainsKey(link.SourceNodeId))
                    errors.Add(new GraphValidationError(link.Id, $"Link source node '{link.SourceNodeId}' does not exist."));
                if (!_nodes.ContainsKey(link.TargetNodeId))
                    errors.Add(new GraphValidationError(link.Id, $"Link target node '{link.TargetNodeId}' does not exist."));
            }

            // 3. Cycle Validation
            var topoResult = GraphTopologySorter.Sort(_nodes.Values, _links.Values);
            if (!topoResult.Success)
            {
                errors.Add(new GraphValidationError("Graph", topoResult.ErrorMessage ?? "Cycle detected in routing graph."));
            }

            return new GraphValidationResult(errors, warnings);
        }
    }

    public TopologicalSortResult GetTopologicalOrder()
    {
        lock (_lock)
        {
            return GraphTopologySorter.Sort(_nodes.Values, _links.Values);
        }
    }

    private IEnumerable<string> GetOutgoingNeighborIds(string nodeId)
    {
        return _links.Values
            .Where(l => string.Equals(l.SourceNodeId, nodeId, StringComparison.OrdinalIgnoreCase))
            .Select(l => l.TargetNodeId);
    }

    private static AudioFormat GetNodeDefaultFormat(AudioNode node) => node switch
    {
        InputDeviceNode inNode => inNode.DeviceFormat,
        OutputDeviceNode outNode => outNode.DeviceFormat,
        AudioMixerNode mixerNode => mixerNode.BusFormat ?? AudioFormat.StandardStereo48k,
        _ => AudioFormat.StandardStereo48k
    };

    private static RouteConversionMetadata CreateConversionMetadata(
        AudioFormat src,
        AudioFormat tgt,
        ChannelMatrix? customMatrix)
    {
        bool reqResample = src.SampleRate != tgt.SampleRate;
        bool reqBitDepth = src.BitDepth != tgt.BitDepth || src.Encoding != tgt.Encoding;
        bool reqChannels = src.Channels != tgt.Channels;

        ChannelMatrix? matrix = customMatrix;
        if (reqChannels && matrix == null)
        {
            matrix = ResolveDefaultChannelMatrix(src.Channels, tgt.Channels);
        }

        return new RouteConversionMetadata(src, tgt, reqResample, reqBitDepth, reqChannels, matrix);
    }

    private static ChannelMatrix ResolveDefaultChannelMatrix(int inCh, int outCh)
    {
        if (inCh == 2 && outCh == 1) return ChannelMatrix.CreateStereoToMono();
        if (inCh == 1 && outCh == 2) return ChannelMatrix.CreateMonoToStereo();
        if (inCh == 6 && outCh == 2) return ChannelMatrix.Create5Point1ToStereo();
        if (inCh == 8 && outCh == 2) return ChannelMatrix.Create7Point1ToStereo();
        if (inCh == 8 && outCh == 6) return ChannelMatrix.Create7Point1To5Point1();
        if (inCh == 2 && outCh == 6) return ChannelMatrix.CreateStereoTo5Point1();

        // Generic fallback matrix
        float[] weights = new float[inCh * outCh];
        int min = Math.Min(inCh, outCh);
        for (int i = 0; i < min; i++) weights[i * inCh + i] = 1.0f;
        return new ChannelMatrix(inCh, outCh, weights);
    }
}
```

---

### 4.6 DAG Topology & Cycle Detection Algorithms (`GraphTopologySorter.cs`)

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Graph.Nodes;

namespace NodeAudioRepeater.Core.Graph;

public sealed record TopologicalSortResult(
    bool Success,
    IReadOnlyList<AudioNode> OrderedNodes,
    IReadOnlyList<string>? CyclicNodeIds = null,
    string? ErrorMessage = null)
{
    public static TopologicalSortResult Succeeded(IReadOnlyList<AudioNode> nodes) =>
        new(true, nodes);

    public static TopologicalSortResult Failed(IReadOnlyList<string> cyclicIds, string error) =>
        new(false, Array.Empty<AudioNode>(), cyclicIds, error);
}

public static class GraphTopologySorter
{
    /// <summary>
    /// Checks whether targetNodeId is reachable from startNodeId using BFS (O(V + E)).
    /// Used for speculative cycle detection before adding a new link.
    /// </summary>
    public static bool PathExists(
        string startNodeId,
        string targetNodeId,
        Func<string, IEnumerable<string>> getOutgoingNeighbors)
    {
        if (string.Equals(startNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase))
            return true;

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        queue.Enqueue(startNodeId);
        visited.Add(startNodeId);

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            foreach (string neighbor in getOutgoingNeighbors(current))
            {
                if (string.Equals(neighbor, targetNodeId, StringComparison.OrdinalIgnoreCase))
                    return true;

                if (visited.Add(neighbor))
                {
                    queue.Enqueue(neighbor);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Kahn's Algorithm for DAG topological sorting.
    /// Handles M:1 mixing (in-degree summing) and 1:N splitting (out-degree fanout).
    /// </summary>
    public static TopologicalSortResult Sort(
        IEnumerable<AudioNode> nodes,
        IEnumerable<RouteLink> links)
    {
        var nodeList = nodes.ToList();
        var linkList = links.ToList();

        var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var adj = new Dictionary<string, List<AudioNode>>(StringComparer.OrdinalIgnoreCase);
        var nodeMap = new Dictionary<string, AudioNode>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in nodeList)
        {
            inDegree[node.Id] = 0;
            adj[node.Id] = new List<AudioNode>();
            nodeMap[node.Id] = node;
        }

        foreach (var link in linkList)
        {
            if (nodeMap.ContainsKey(link.SourceNodeId) && nodeMap.TryGetValue(link.TargetNodeId, out var targetNode))
            {
                inDegree[link.TargetNodeId]++;
                adj[link.SourceNodeId].Add(targetNode);
            }
        }

        var queue = new Queue<AudioNode>();
        foreach (var (nodeId, deg) in inDegree)
        {
            if (deg == 0)
            {
                queue.Enqueue(nodeMap[nodeId]);
            }
        }

        var sorted = new List<AudioNode>(nodeList.Count);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            sorted.Add(current);

            foreach (var neighbor in adj[current.Id])
            {
                inDegree[neighbor.Id]--;
                if (inDegree[neighbor.Id] == 0)
                {
                    queue.Enqueue(neighbor);
                }
            }
        }

        if (sorted.Count != nodeList.Count)
        {
            // Cycle detected: identify remaining nodes with in-degree > 0
            var cyclicNodeIds = inDegree
                .Where(kvp => kvp.Value > 0)
                .Select(kvp => kvp.Key)
                .ToList();

            string error = $"Feedback loop detected involving node(s): {string.Join(", ", cyclicNodeIds)}.";
            return TopologicalSortResult.Failed(cyclicNodeIds, error);
        }

        return TopologicalSortResult.Succeeded(sorted);
    }
}
```

---

### 4.7 Recommended Worker Unit Tests (`NodeAudioRepeater.Tests/Tier1_Feature/GraphModelTests.cs`)

The worker should implement the following test suites in `tests/NodeAudioRepeater.Tests/Tier1_Feature/`:

1. **`GraphMutationTests`**:
   - `AddNode_ValidNodes_AddedSuccessfully`: Verify `Nodes.Count`, retrieve by ID.
   - `AddNode_DuplicateId_ThrowsInvalidOperationException`: Verify ID uniqueness.
   - `RemoveNode_CascadesConnectedLinks`: Verify removing a node with 2 incoming and 2 outgoing links removes all 4 links cleanly.
   - `Connect_DefaultPins_EstablishesLink`: Verify linking `InputDeviceNode` to `OutputDeviceNode`.
   - `Disconnect_RemovesLink_FiresEvent`: Verify link removal and event invocation.
   - `SetVolume_NodeAndLink_ValidRange_UpdatesSuccessfully`: Test 0.0, 1.0, 2.0.
   - `SetVolume_OutOfRange_ThrowsArgumentOutOfRangeException`: Test -0.1 and 2.1.
   - `SetMute_NodeAndLink_UpdatesSuccessfully`: Test true/false toggling.
2. **`GraphTopologyTests`**:
   - `Topology_LinearPipeline_ProducesCorrectOrder`: `Mic -> Mixer -> Speakers` ordered `[Mic, Mixer, Speakers]`.
   - `Topology_MultiInputMixing_SummingNodeScheduledLast`: `[Mic1, Mic2] -> Mixer` schedules `Mic1` and `Mic2` before `Mixer`.
   - `Topology_MultiOutputFanOut_SourceNodeScheduledFirst`: `Mic -> [Headphones, Speakers, Stream]` schedules `Mic` before all 3 sinks.
   - `Topology_SelfLoop_ThrowsGraphCycleException`: Connecting `NodeA -> NodeA` throws immediately.
   - `Topology_DirectCycle_ThrowsGraphCycleException`: Connecting `A -> B` then `B -> A` throws on second connect.
   - `Topology_IndirectCycle_ThrowsGraphCycleException`: Connecting `A -> B -> C -> A` throws on final connect.
   - `Topology_OrphanNodes_FlaggedAsWarningsInValidate`: Unconnected nodes generate warnings, not errors.

---

## 5. Verification Method

To verify the worker's implementation once completed:

1. **Build Solution:**
   ```powershell
   dotnet build src/NodeAudioRepeater.Core/NodeAudioRepeater.Core.csproj -c Debug
   ```
   *Expected result:* 0 compilation errors, 0 warnings.
2. **Run Graph Model Tests:**
   ```powershell
   dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj --filter "FullyQualifiedName~Graph"
   ```
   *Expected result:* 100% of newly added graph unit tests pass.
3. **Inspect File Layout Compliance:**
   - Confirm all production files are located in `src/NodeAudioRepeater.Core/Graph/`.
   - Confirm `.agents/teamwork/` contains ONLY agent metadata (`BRIEFING.md`, `progress.md`, `handoff.md`, `DISPATCH.md`).
4. **Invalidation Conditions:**
   - If `AudioRoutingGraphModel` allows a cycle to be connected without throwing `GraphCycleException`.
   - If `RemoveNode` leaves dangling `RouteLink`s in the `Links` collection.
   - If `SetVolume` permits values outside $[0.0, 2.0]$.
   - If Kahn's algorithm fails to order multiple inputs before their summing target.
