using System;
using System.Collections.Generic;
using System.Linq;

namespace NodeAudioRepeater.Core.Graph;

/// <summary>
/// Thread-safe directed acyclic graph (DAG) model representing audio nodes and routing links.
/// Dynamically maintains (X occupied + 1 free) input/output pins on all AudioMixerNodes.
/// </summary>
public sealed partial class AudioRoutingGraphModel : IAudioRoutingGraph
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

            if (node is AudioMixerNode mixer)
            {
                mixer.SyncDynamicPins([], []);
            }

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

            var linksToRemove = _links.Values
                .Where(l => string.Equals(l.SourceNodeId, nodeId, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(l.TargetNodeId, nodeId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var affectedNodeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var link in linksToRemove)
            {
                affectedNodeIds.Add(link.SourceNodeId);
                affectedNodeIds.Add(link.TargetNodeId);
                _links.Remove(link.Id);
                LinkRemoved?.Invoke(this, new LinkEventArgs(link));
            }

            _nodes.Remove(nodeId);

            foreach (string affectedId in affectedNodeIds)
            {
                if (!string.Equals(affectedId, nodeId, StringComparison.OrdinalIgnoreCase) &&
                    _nodes.TryGetValue(affectedId, out var affectedNode) &&
                    affectedNode is AudioMixerNode affectedMixer)
                {
                    SyncMixerPinsUnderLock(affectedMixer);
                }
            }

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

            AudioPin sourcePin;
            if (sourceNode is AudioMixerNode srcMixer)
            {
                var outLinks = GetOutgoingLinksUnderLock(srcMixer.Id);
                sourcePin = srcMixer.GetOrCreateOutputPin(null, outLinks);
            }
            else
            {
                sourcePin = sourceNode.OutputPins.FirstOrDefault()
                    ?? throw new PinNotFoundException(sourceNodeId, $"Node '{sourceNodeId}' has no output pins.");
            }

            AudioPin targetPin;
            if (targetNode is AudioMixerNode tgtMixer)
            {
                var inLinks = GetIncomingLinksUnderLock(tgtMixer.Id);
                targetPin = tgtMixer.GetOrCreateInputPin(null, inLinks);
            }
            else
            {
                targetPin = targetNode.InputPins.FirstOrDefault()
                    ?? throw new PinNotFoundException(targetNodeId, $"Node '{targetNodeId}' has no input pins.");
            }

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

            if (string.Equals(sourceNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase))
                throw new CycleDetectedException(sourceNodeId, targetNodeId, "Self-connections are not permitted in DAG topology.");

            bool nodePairLinkExists = _links.Values.Any(l =>
                string.Equals(l.SourceNodeId, sourceNodeId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(l.TargetNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase));

            if (nodePairLinkExists)
                throw new InvalidOperationException($"Connection from {sourceNodeId} to {targetNodeId} already exists.");

            if (GraphTopologySorter.PathExists(targetNodeId, sourceNodeId, GetOutgoingNeighborIds))
            {
                throw new CycleDetectedException(sourceNodeId, targetNodeId,
                    $"Connecting '{sourceNodeId}' to '{targetNodeId}' creates a directed cycle.");
            }

            AudioPin sourcePin;
            if (sourceNode is AudioMixerNode srcMixer)
            {
                var outLinks = GetOutgoingLinksUnderLock(srcMixer.Id);
                sourcePin = srcMixer.GetOrCreateOutputPin(sourcePortId, outLinks);
            }
            else
            {
                sourcePin = sourceNode.FindPin(sourcePortId, PortDirection.Output)
                    ?? throw new PinNotFoundException(sourceNodeId, $"Output pin '{sourcePortId}' not found on node '{sourceNodeId}'.");
            }

            AudioPin targetPin;
            if (targetNode is AudioMixerNode tgtMixer)
            {
                var inLinks = GetIncomingLinksUnderLock(tgtMixer.Id);
                targetPin = tgtMixer.GetOrCreateInputPin(targetPortId, inLinks);
            }
            else
            {
                targetPin = targetNode.FindPin(targetPortId, PortDirection.Input)
                    ?? throw new PinNotFoundException(targetNodeId, $"Input pin '{targetPortId}' not found on node '{targetNodeId}'.");
            }

            if (!targetPin.AllowMultipleConnections)
            {
                bool targetHasLink = _links.Values.Any(l =>
                    string.Equals(l.TargetNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.TargetPortId, targetPin.Id, StringComparison.OrdinalIgnoreCase));
                if (targetHasLink)
                    throw new InvalidOperationException($"Pin '{targetPin.Id}' on node '{targetNodeId}' does not allow multiple incoming connections.");
            }

            var sourceFormat = sourcePin.Format ?? GetNodeDefaultFormat(sourceNode);
            var targetFormat = targetPin.Format ?? GetNodeDefaultFormat(targetNode);
            var metadata = CreateConversionMetadata(sourceFormat, targetFormat, parameters?.CustomChannelMatrix);

            string linkId = $"link_{sourceNodeId}_{sourcePin.Id}->{targetNodeId}_{targetPin.Id}";
            var link = new RouteLink(
                linkId,
                sourceNodeId,
                sourcePin.Id,
                targetNodeId,
                targetPin.Id,
                parameters?.Volume ?? 1.0f,
                parameters?.IsMuted ?? false,
                parameters?.Label)
            {
                ConversionMetadata = metadata
            };

            _links[linkId] = link;

            if (sourceNode is AudioMixerNode sMix)
                SyncMixerPinsUnderLock(sMix);
            if (targetNode is AudioMixerNode tMix)
                SyncMixerPinsUnderLock(tMix);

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

            if (_nodes.TryGetValue(link.SourceNodeId, out var srcNode) && srcNode is AudioMixerNode sMix)
                SyncMixerPinsUnderLock(sMix);
            if (_nodes.TryGetValue(link.TargetNodeId, out var tgtNode) && tgtNode is AudioMixerNode tMix)
                SyncMixerPinsUnderLock(tMix);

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

            if (_nodes.TryGetValue(sourceNodeId, out var srcNode) && srcNode is AudioMixerNode sMix)
                SyncMixerPinsUnderLock(sMix);
            if (_nodes.TryGetValue(targetNodeId, out var tgtNode) && tgtNode is AudioMixerNode tMix)
                SyncMixerPinsUnderLock(tMix);

            return true;
        }
    }

    public void SyncAllDynamicMixerPins()
    {
        lock (_lock)
        {
            foreach (var mixer in _nodes.Values.OfType<AudioMixerNode>())
            {
                SyncMixerPinsUnderLock(mixer);
            }
        }
    }

    public void RefreshConversionMetadata()
    {
        lock (_lock)
        {
            foreach (var link in _links.Values)
            {
                if (_nodes.TryGetValue(link.SourceNodeId, out var src) &&
                    _nodes.TryGetValue(link.TargetNodeId, out var tgt))
                {
                    var srcFmt = GetNodeDefaultFormat(src);
                    var tgtFmt = GetNodeDefaultFormat(tgt);
                    link.ConversionMetadata = CreateConversionMetadata(srcFmt, tgtFmt, link.ConversionMetadata?.ChannelMatrix);
                }
            }
        }
    }

    private void SyncMixerPinsUnderLock(AudioMixerNode mixer)
    {
        var inLinks = GetIncomingLinksUnderLock(mixer.Id);
        var outLinks = GetOutgoingLinksUnderLock(mixer.Id);
        mixer.SyncDynamicPins(inLinks, outLinks);
    }

    private List<RouteLink> GetIncomingLinksUnderLock(string targetNodeId) =>
        _links.Values
            .Where(l => string.Equals(l.TargetNodeId, targetNodeId, StringComparison.OrdinalIgnoreCase))
            .ToList();

    private List<RouteLink> GetOutgoingLinksUnderLock(string sourceNodeId) =>
        _links.Values
            .Where(l => string.Equals(l.SourceNodeId, sourceNodeId, StringComparison.OrdinalIgnoreCase))
            .ToList();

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
}