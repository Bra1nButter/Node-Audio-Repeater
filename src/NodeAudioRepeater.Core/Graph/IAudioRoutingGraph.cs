using System;
using System.Collections.Generic;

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
