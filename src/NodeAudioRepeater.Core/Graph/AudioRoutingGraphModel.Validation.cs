using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed partial class AudioRoutingGraphModel
{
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

            foreach (var node in _nodes.Values)
            {
                foreach (var err in node.Validate())
                    errors.Add(err);

                bool hasIn = _links.Values.Any(l => string.Equals(l.TargetNodeId, node.Id, StringComparison.OrdinalIgnoreCase));
                bool hasOut = _links.Values.Any(l => string.Equals(l.SourceNodeId, node.Id, StringComparison.OrdinalIgnoreCase));

                if (node.NodeType == AudioNodeType.InputDevice && !hasOut)
                    warnings.Add(new GraphValidationWarning(node.Id, $"Input device '{node.Name}' has no outgoing connections."));
                else if (node.NodeType == AudioNodeType.OutputDevice && !hasIn)
                    warnings.Add(new GraphValidationWarning(node.Id, $"Output device '{node.Name}' has no incoming connections."));
                else if (node.NodeType == AudioNodeType.Mixer && !hasIn && !hasOut)
                    warnings.Add(new GraphValidationWarning(node.Id, $"Mixer node '{node.Name}' is disconnected."));
            }

            foreach (var link in _links.Values)
            {
                if (!_nodes.ContainsKey(link.SourceNodeId))
                    errors.Add(new GraphValidationError(link.Id, $"Link source node '{link.SourceNodeId}' does not exist."));
                if (!_nodes.ContainsKey(link.TargetNodeId))
                    errors.Add(new GraphValidationError(link.Id, $"Link target node '{link.TargetNodeId}' does not exist."));
            }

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

        float[] weights = new float[inCh * outCh];
        int min = Math.Min(inCh, outCh);
        for (int i = 0; i < min; i++) weights[i * inCh + i] = 1.0f;
        return new ChannelMatrix(inCh, outCh, weights);
    }
}