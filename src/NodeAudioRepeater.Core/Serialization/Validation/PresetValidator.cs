using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Serialization.Dtos;

namespace NodeAudioRepeater.Core.Serialization.Validation;

public interface IPresetValidator
{
    PresetValidationResult Validate(GraphPresetDto preset);
}

public sealed class PresetValidator : IPresetValidator
{
    public const int CurrentSchemaVersion = 1;

    public PresetValidationResult Validate(GraphPresetDto preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var result = new PresetValidationResult();

        // 1. Schema Version
        if (preset.SchemaVersion <= 0)
        {
            result.AddError("schemaVersion", $"Invalid schemaVersion '{preset.SchemaVersion}'. Must be >= 1.");
        }
        else if (preset.SchemaVersion > CurrentSchemaVersion)
        {
            result.AddError("schemaVersion", $"Unsupported schemaVersion '{preset.SchemaVersion}'. Current supported version is {CurrentSchemaVersion}.");
        }

        // 2. Preset Metadata
        if (string.IsNullOrWhiteSpace(preset.Id))
            result.AddError("id", "Preset id cannot be null or empty.");
        if (string.IsNullOrWhiteSpace(preset.Name))
            result.AddError("name", "Preset name cannot be null or empty.");

        // 3. Engine Settings
        if (preset.EngineSettings == null)
        {
            result.AddError("engineSettings", "EngineSettings object cannot be null.");
        }
        else
        {
            if (preset.EngineSettings.MasterVolume < 0.0f || preset.EngineSettings.MasterVolume > 2.0f)
                result.AddError("engineSettings.masterVolume", $"Master volume {preset.EngineSettings.MasterVolume} is out of valid range [0.0, 2.0].");
            if (preset.EngineSettings.DefaultLatency < 16 || preset.EngineSettings.DefaultLatency > 8192)
                result.AddError("engineSettings.defaultLatency", $"Default latency {preset.EngineSettings.DefaultLatency} is out of valid range [16, 8192].");
            if (preset.EngineSettings.MasterSampleRate < 8000 || preset.EngineSettings.MasterSampleRate > 384000)
                result.AddError("engineSettings.masterSampleRate", $"Master sample rate {preset.EngineSettings.MasterSampleRate} is out of valid range [8000, 384000].");
        }

        // 4. Nodes Validation
        if (preset.Nodes == null)
        {
            result.AddError("nodes", "Nodes list cannot be null.");
            return result;
        }

        var nodeMap = new Dictionary<string, NodePresetDto>(StringComparer.OrdinalIgnoreCase);
        var portMap = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < preset.Nodes.Count; i++)
        {
            var node = preset.Nodes[i];
            string path = $"nodes[{i}]";

            if (string.IsNullOrWhiteSpace(node.Id))
            {
                result.AddError($"{path}.id", "Node id cannot be null or empty.");
                continue;
            }

            if (!nodeMap.TryAdd(node.Id, node))
            {
                result.AddError($"{path}.id", $"Duplicate node id '{node.Id}' found.", node.Id);
                continue;
            }

            if (string.IsNullOrWhiteSpace(node.Name))
                result.AddError($"{path}.name", "Node name cannot be null or empty.", node.Id);

            if (node.Position == null || double.IsNaN(node.Position.X) || double.IsNaN(node.Position.Y))
                result.AddError($"{path}.position", "Node position must have valid finite coordinates.", node.Id);

            if (node.BufferSize < 16 || node.BufferSize > 8192)
                result.AddError($"{path}.bufferSize", $"Buffer size {node.BufferSize} out of range [16, 8192].", node.Id);

            if (node.Volume < 0.0f || node.Volume > 2.0f)
                result.AddError($"{path}.volume", $"Node volume {node.Volume} out of range [0.0, 2.0].", node.Id);

            // Format validation
            if (node.Format == null)
            {
                result.AddError($"{path}.format", "Audio format cannot be null.", node.Id);
            }
            else
            {
                if (node.Format.SampleRate < 8000 || node.Format.SampleRate > 384000)
                    result.AddError($"{path}.format.sampleRate", $"Sample rate {node.Format.SampleRate} out of range [8000, 384000].", node.Id);
                if (node.Format.BitDepth != 16 && node.Format.BitDepth != 24 && node.Format.BitDepth != 32)
                    result.AddError($"{path}.format.bitDepth", $"Bit depth {node.Format.BitDepth} is unsupported (must be 16, 24, or 32).", node.Id);
                if (node.Format.Channels < 1 || node.Format.Channels > 32)
                    result.AddError($"{path}.format.channels", $"Channels {node.Format.Channels} out of range [1, 32].", node.Id);
            }

            // Hardware warning check
            if ((node.Type == NodeTypeDto.InputDevice || node.Type == NodeTypeDto.OutputDevice) &&
                string.IsNullOrWhiteSpace(node.DeviceId) && string.IsNullOrWhiteSpace(node.DeviceRole))
            {
                result.AddWarning($"{path}.deviceId", $"Device node '{node.Name}' ({node.Id}) does not specify a DeviceId or DeviceRole.", node.Id);
            }

            // Ports validation
            var nodePorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            portMap[node.Id] = nodePorts;

            if (node.Ports == null || node.Ports.Count == 0)
            {
                result.AddError($"{path}.ports", $"Node '{node.Id}' must define at least one port.", node.Id);
            }
            else
            {
                for (int p = 0; p < node.Ports.Count; p++)
                {
                    var port = node.Ports[p];
                    string portPath = $"{path}.ports[{p}]";

                    if (string.IsNullOrWhiteSpace(port.Id))
                    {
                        result.AddError($"{portPath}.id", "Port id cannot be null or empty.", node.Id);
                        continue;
                    }

                    if (!nodePorts.Add(port.Id))
                        result.AddError($"{portPath}.id", $"Duplicate port id '{port.Id}' on node '{node.Id}'.", node.Id);
                }
            }
        }

        // 5. Links Validation
        if (preset.Links == null)
        {
            result.AddError("links", "Links list cannot be null.");
            return result;
        }

        var linkIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var connectedEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < preset.Links.Count; i++)
        {
            var link = preset.Links[i];
            string path = $"links[{i}]";

            if (string.IsNullOrWhiteSpace(link.Id))
            {
                result.AddError($"{path}.id", "Link id cannot be null or empty.");
                continue;
            }

            if (!linkIds.Add(link.Id))
                result.AddError($"{path}.id", $"Duplicate link id '{link.Id}' found.", link.Id);

            if (link.Volume < 0.0f || link.Volume > 2.0f)
                result.AddError($"{path}.volume", $"Link volume {link.Volume} out of range [0.0, 2.0].", link.Id);

            // Self-loop check
            if (string.Equals(link.SourceNodeId, link.TargetNodeId, StringComparison.OrdinalIgnoreCase))
            {
                result.AddError($"{path}", $"Self-loop detected: link '{link.Id}' connects node '{link.SourceNodeId}' to itself.", link.Id);
                continue;
            }

            // Source node & port check
            if (!nodeMap.TryGetValue(link.SourceNodeId, out var sourceNode))
            {
                result.AddError($"{path}.sourceNodeId", $"Source node '{link.SourceNodeId}' does not exist.", link.Id);
            }
            else if (portMap.TryGetValue(link.SourceNodeId, out var sPorts) && !sPorts.Contains(link.SourcePortId))
            {
                result.AddError($"{path}.sourcePortId", $"Source port '{link.SourcePortId}' does not exist on node '{link.SourceNodeId}'.", link.Id);
            }
            else
            {
                var sPort = sourceNode.Ports.FirstOrDefault(p => string.Equals(p.Id, link.SourcePortId, StringComparison.OrdinalIgnoreCase));
                if (sPort != null && sPort.Direction != PortDirectionDto.Output)
                    result.AddError($"{path}.sourcePortId", $"Source port '{link.SourcePortId}' direction must be Output, found {sPort.Direction}.", link.Id);
            }

            // Target node & port check
            if (!nodeMap.TryGetValue(link.TargetNodeId, out var targetNode))
            {
                result.AddError($"{path}.targetNodeId", $"Target node '{link.TargetNodeId}' does not exist.", link.Id);
            }
            else if (portMap.TryGetValue(link.TargetNodeId, out var tPorts) && !tPorts.Contains(link.TargetPortId))
            {
                result.AddError($"{path}.targetPortId", $"Target port '{link.TargetPortId}' does not exist on node '{link.TargetNodeId}'.", link.Id);
            }
            else
            {
                var tPort = targetNode.Ports.FirstOrDefault(p => string.Equals(p.Id, link.TargetPortId, StringComparison.OrdinalIgnoreCase));
                if (tPort != null && tPort.Direction != PortDirectionDto.Input)
                    result.AddError($"{path}.targetPortId", $"Target port '{link.TargetPortId}' direction must be Input, found {tPort.Direction}.", link.Id);
            }

            // Duplicate endpoint link check
            string endpointKey = $"{link.SourceNodeId}:{link.SourcePortId}->{link.TargetNodeId}:{link.TargetPortId}";
            if (!connectedEndpoints.Add(endpointKey))
            {
                result.AddError($"{path}", $"Duplicate link connection '{endpointKey}' already exists.", link.Id);
            }
        }

        // 6. DAG Cycle Detection (Kahn's Algorithm)
        if (result.IsValid && preset.Nodes.Count > 0 && preset.Links.Count > 0)
        {
            if (DetectCycleKahn(preset.Nodes, preset.Links, out var cycleNodes))
            {
                string cycleSummary = string.Join(" -> ", cycleNodes);
                result.AddError("links", $"Cycle detected in routing graph: {cycleSummary}. Audio routing graphs must be strictly acyclic (DAG).");
            }
        }

        return result;
    }

    private static bool DetectCycleKahn(
        IReadOnlyList<NodePresetDto> nodes,
        IReadOnlyList<LinkPresetDto> links,
        out List<string> cycleNodes)
    {
        cycleNodes = [];
        var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var adjacency = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in nodes)
        {
            inDegree[node.Id] = 0;
            adjacency[node.Id] = [];
        }

        foreach (var link in links)
        {
            if (adjacency.ContainsKey(link.SourceNodeId) && inDegree.ContainsKey(link.TargetNodeId))
            {
                adjacency[link.SourceNodeId].Add(link.TargetNodeId);
                inDegree[link.TargetNodeId]++;
            }
        }

        var queue = new Queue<string>();
        foreach (var (nodeId, deg) in inDegree)
        {
            if (deg == 0) queue.Enqueue(nodeId);
        }

        int processed = 0;
        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            processed++;

            foreach (var v in adjacency[u])
            {
                inDegree[v]--;
                if (inDegree[v] == 0)
                    queue.Enqueue(v);
            }
        }

        if (processed < nodes.Count)
        {
            // Collect unvisited nodes that form cycles
            cycleNodes = inDegree.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();
            return true;
        }

        return false;
    }
}
