using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization.Dtos;

namespace NodeAudioRepeater.Core.Serialization.Devices;

public enum DeviceResolutionStatus
{
    NotApplicable = 0,     // Internal mixer or processing node
    ExactMatch = 1,        // Matched by exact DeviceId
    FriendlyNameFallback = 2, // Matched by Name/AdapterName (e.g. USB port changed)
    RoleFallback = 3,      // Matched default device for specified role
    MissingPlaceholder = 4 // Device disconnected/absent; retained as non-blocking placeholder
}

public sealed record NodeDeviceResolution(
    string NodeId,
    string NodeName,
    NodeTypeDto NodeType,
    string? SavedDeviceId,
    string? SavedDeviceRole,
    DeviceResolutionStatus Status,
    AudioDeviceInfo? MatchedDevice,
    string StatusMessage
);

public sealed record PresetDeviceResolutionReport(
    IReadOnlyList<NodeDeviceResolution> Resolutions,
    bool HasMissingDevices,
    int MissingDeviceCount
);
