using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization.Dtos;

namespace NodeAudioRepeater.Core.Serialization.Devices;

public interface IDeviceResolver
{
    PresetDeviceResolutionReport Resolve(
        GraphPresetDto preset,
        IReadOnlyList<AudioDeviceInfo> availableDevices,
        AudioDeviceInfo? defaultCaptureDevice = null,
        AudioDeviceInfo? defaultRenderDevice = null);
}

public sealed class DeviceResolver : IDeviceResolver
{
    public PresetDeviceResolutionReport Resolve(
        GraphPresetDto preset,
        IReadOnlyList<AudioDeviceInfo> availableDevices,
        AudioDeviceInfo? defaultCaptureDevice = null,
        AudioDeviceInfo? defaultRenderDevice = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(availableDevices);

        var resolutions = new List<NodeDeviceResolution>();
        int missingCount = 0;

        foreach (var node in preset.Nodes)
        {
            if (node.Type == NodeTypeDto.Mixer || node.Type == NodeTypeDto.Processing)
            {
                resolutions.Add(new NodeDeviceResolution(
                    node.Id,
                    node.Name,
                    node.Type,
                    null,
                    null,
                    DeviceResolutionStatus.NotApplicable,
                    null,
                    "Internal software node; no physical hardware binding required."));
                continue;
            }

            bool isCapture = node.Type == NodeTypeDto.InputDevice;
            var flowDevices = availableDevices.Where(d => d.IsCapture == isCapture).ToList();

            // 1. Exact Match by DeviceId
            if (!string.IsNullOrWhiteSpace(node.DeviceId))
            {
                var exact = flowDevices.FirstOrDefault(d => string.Equals(d.Id, node.DeviceId, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    resolutions.Add(new NodeDeviceResolution(
                        node.Id,
                        node.Name,
                        node.Type,
                        node.DeviceId,
                        node.DeviceRole,
                        DeviceResolutionStatus.ExactMatch,
                        exact,
                        $"Exact hardware match bound to '{exact.Name}' ({exact.Id})."));
                    continue;
                }
            }

            // 2. Friendly Name Fallback
            var nameMatch = flowDevices.FirstOrDefault(d =>
                string.Equals(d.Name, node.Name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.AdapterName, node.Name, StringComparison.OrdinalIgnoreCase));
            if (nameMatch != null)
            {
                resolutions.Add(new NodeDeviceResolution(
                    node.Id,
                    node.Name,
                    node.Type,
                    node.DeviceId,
                    node.DeviceRole,
                    DeviceResolutionStatus.FriendlyNameFallback,
                    nameMatch,
                    $"Fallback match by friendly name '{nameMatch.Name}' ({nameMatch.Id}). Saved ID '{node.DeviceId}' was not found."));
                continue;
            }

            // 3. Role Fallback
            var roleFallback = isCapture ? defaultCaptureDevice : defaultRenderDevice;
            if (!string.IsNullOrWhiteSpace(node.DeviceRole) && roleFallback != null)
            {
                resolutions.Add(new NodeDeviceResolution(
                    node.Id,
                    node.Name,
                    node.Type,
                    node.DeviceId,
                    node.DeviceRole,
                    DeviceResolutionStatus.RoleFallback,
                    roleFallback,
                    $"Fallback match by role '{node.DeviceRole}' bound to default endpoint '{roleFallback.Name}' ({roleFallback.Id})."));
                continue;
            }

            // 4. Missing Placeholder (Graceful Non-Destructive Fallback)
            missingCount++;
            resolutions.Add(new NodeDeviceResolution(
                node.Id,
                node.Name,
                node.Type,
                node.DeviceId,
                node.DeviceRole,
                DeviceResolutionStatus.MissingPlaceholder,
                null,
                $"Device '{node.Name}' (ID: '{node.DeviceId}') is disconnected or unavailable. Node retained in graph as an inactive placeholder."));
        }

        return new PresetDeviceResolutionReport(
            resolutions,
            HasMissingDevices: missingCount > 0,
            MissingDeviceCount: missingCount);
    }
}
