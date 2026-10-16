using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Dsp;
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
                ?? throw new PinNotFoundException(sourceNodeId, $"Node '{sourceNodeId}' has no output pins.");
            var targetPin = targetNode.InputPins.FirstOrDefault()
                ?? throw new PinNotFoundException(targetNodeId, $"Node '{targetNodeId}' has no input pins.");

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
                throw new CycleDetectedException(sourceNodeId, targetNodeId, "Self-connections are not permitted in DAG topology.");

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
                throw new CycleDetectedException(sourceNodeId, targetNodeId,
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
                reason = "Connection would create a feedback loop/cycle.";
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
