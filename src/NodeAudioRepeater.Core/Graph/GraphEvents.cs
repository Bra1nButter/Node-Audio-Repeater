using System;
using System.Collections.Generic;

namespace NodeAudioRepeater.Core.Graph;

public enum GraphChangeType
{
    NodeAdded = 0,
    NodeRemoved = 1,
    LinkAdded = 2,
    LinkRemoved = 3,
    ParameterChanged = 4,
    Cleared = 5
}

public enum ParameterType
{
    Volume = 0,
    Mute = 1,
    Position = 2
}

public sealed class GraphChangedEventArgs : EventArgs
{
    public GraphChangeType ChangeType { get; }
    public AudioNode? Node { get; }
    public RouteLink? Link { get; }
    public IReadOnlyList<RouteLink>? RemovedLinks { get; }

    public GraphChangedEventArgs(GraphChangeType changeType, AudioNode? node = null, IReadOnlyList<RouteLink>? removedLinks = null)
    {
        ChangeType = changeType;
        Node = node;
        RemovedLinks = removedLinks;
    }

    public GraphChangedEventArgs(GraphChangeType changeType, RouteLink link)
    {
        ChangeType = changeType;
        Link = link;
    }
}

public sealed class NodeEventArgs : EventArgs
{
    public AudioNode Node { get; }

    public NodeEventArgs(AudioNode node)
    {
        Node = node;
    }
}

public sealed class LinkEventArgs : EventArgs
{
    public RouteLink Link { get; }

    public LinkEventArgs(RouteLink link)
    {
        Link = link;
    }
}

public sealed class ParameterChangedEventArgs : EventArgs
{
    public string EntityId { get; }
    public ParameterType ParameterType { get; }
    public object NewValue { get; }

    public ParameterChangedEventArgs(string entityId, ParameterType parameterType, object newValue)
    {
        EntityId = entityId;
        ParameterType = parameterType;
        NewValue = newValue;
    }
}
