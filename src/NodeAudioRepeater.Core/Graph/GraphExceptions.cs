using System;
using System.Collections.Generic;

namespace NodeAudioRepeater.Core.Graph;

public class GraphCycleException : InvalidOperationException
{
    public string? SourceNodeId { get; }
    public string? TargetNodeId { get; }

    public GraphCycleException(string message) : base(message) { }

    public GraphCycleException(string sourceNodeId, string targetNodeId, string message)
        : base(message)
    {
        SourceNodeId = sourceNodeId;
        TargetNodeId = targetNodeId;
    }
}

public class CycleDetectedException : GraphCycleException
{
    public CycleDetectedException(string message) : base(message) { }

    public CycleDetectedException(string sourceNodeId, string targetNodeId, string message)
        : base(sourceNodeId, targetNodeId, message) { }
}

public class NodeNotFoundException : KeyNotFoundException
{
    public string NodeId { get; }

    public NodeNotFoundException(string nodeId, string message) : base(message)
    {
        NodeId = nodeId;
    }
}

public class PinNotFoundException : KeyNotFoundException
{
    public string EntityId { get; }

    public PinNotFoundException(string entityId, string message) : base(message)
    {
        EntityId = entityId;
    }
}

public class GraphValidationException : InvalidOperationException
{
    public GraphValidationResult ValidationResult { get; }

    public GraphValidationException(GraphValidationResult result)
        : base($"Graph validation failed with {result.Errors.Count} error(s): {string.Join("; ", result.Errors)}")
    {
        ValidationResult = result;
    }
}

public class InvalidRouteException : InvalidOperationException
{
    public InvalidRouteException(string message) : base(message) { }
}