using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization.Dtos;

namespace NodeAudioRepeater.Core.Serialization.Devices;

public enum DeviceResolutionStatus
{
    NotApplicable = 0,
    ExactMatch = 1,
    FriendlyNameFallback = 2,
    RoleFallback = 3,
    MissingPlaceholder = 4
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