using System;
using System.Collections.Generic;
using System.Linq;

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
            adj[node.Id] = [];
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
