using System;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Devices;
using NodeAudioRepeater.Core.Serialization.Dtos;
using NodeAudioRepeater.Core.Serialization.Json;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier4_Scenarios;

public class PresetMissingDeviceFallbackScenarioTests
{
    private static (PresetManager Manager, MockAudioDeviceEnumerator Enumerator) CreateSetup()
    {
        var enumerator = new MockAudioDeviceEnumerator();
        var manager = new PresetManager(enumerator);
        return (manager, enumerator);
    }

    [Fact]
    public void PresetManager_DeviceDisconnected_ResolvesAsPlaceholder()
    {
        var (manager, enumerator) = CreateSetup();

        // Register only an onboard Realtek render device
        enumerator.RegisterDevice(new AudioDeviceInfo("realtek-out", "Speakers", false, AudioFormat.StandardStereo48k, true));

        // Create preset with a disconnected USB microphone
        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "broadcast-preset",
            Name = "Broadcast",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "usb-mic",
                    Name = "Rode NT-USB",
                    DeviceId = "missing-guid-12345",
                    Type = NodeTypeDto.InputDevice,
                    Position = new NodePositionDto(100, 100),
                    Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = 2 }]
                },
                new NodePresetDto
                {
                    Id = "main-spk",
                    Name = "Speakers",
                    DeviceId = "realtek-out",
                    Type = NodeTypeDto.OutputDevice,
                    Position = new NodePositionDto(400, 100),
                    Ports = [new PortDto { Id = "in-0", Direction = PortDirectionDto.Input, Channels = 2 }]
                }
            ],
            Links =
            [
                new LinkPresetDto
                {
                    Id = "link-1",
                    SourceNodeId = "usb-mic",
                    SourcePortId = "out-0",
                    TargetNodeId = "main-spk",
                    TargetPortId = "in-0",
                    Volume = 1.0f
                }
            ]
        };

        string json = PresetSerializer.Serialize(preset);
        var report = manager.ImportFromJson(json);

        // Assert non-destructive loading: loading succeeded, graph is intact
        Assert.True(report.Success);
        Assert.True(report.DeviceResolutions.HasMissingDevices);
        Assert.Equal(1, report.DeviceResolutions.MissingDeviceCount);

        var micRes = report.DeviceResolutions.Resolutions[0];
        Assert.Equal(DeviceResolutionStatus.MissingPlaceholder, micRes.Status);
        Assert.Contains("disconnected", micRes.StatusMessage, StringComparison.OrdinalIgnoreCase);

        var spkRes = report.DeviceResolutions.Resolutions[1];
        Assert.Equal(DeviceResolutionStatus.ExactMatch, spkRes.Status);

        // Graph nodes and links are fully preserved
        Assert.Equal(2, report.Preset.Nodes.Count);
        Assert.Single(report.Preset.Links);
    }

    [Fact]
    public void PresetManager_DeviceMovedUsbPort_ResolvesByFriendlyName()
    {
        var (manager, enumerator) = CreateSetup();

        // Device plugged into new USB port with new hardware ID but same Friendly Name
        enumerator.RegisterDevice(new AudioDeviceInfo("new-usb-guid-999", "Shure MV7", true, AudioFormat.StandardStereo48k, true));

        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "podcast-preset",
            Name = "Podcast",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "mic",
                    Name = "Shure MV7",
                    DeviceId = "old-usb-guid-111", // Old ID
                    Type = NodeTypeDto.InputDevice,
                    Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = 2 }]
                }
            ]
        };

        string json = PresetSerializer.Serialize(preset);
        var report = manager.ImportFromJson(json);

        Assert.True(report.Success);
        var res = report.DeviceResolutions.Resolutions[0];

        Assert.Equal(DeviceResolutionStatus.FriendlyNameFallback, res.Status);
        Assert.NotNull(res.MatchedDevice);
        Assert.Equal("new-usb-guid-999", res.MatchedDevice.Id);
    }

    [Fact]
    public void PresetManager_RoleFallback_ResolvesDefaultDevice()
    {
        var (manager, enumerator) = CreateSetup();

        var defaultMic = new AudioDeviceInfo("default-mic-id", "Default Mic", true, AudioFormat.StandardStereo48k, true);
        enumerator.RegisterDevice(defaultMic, isDefault: true);

        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "role-preset",
            Name = "Role Preset",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "comm-mic",
                    Name = "Communications In",
                    DeviceId = "absent-id",
                    DeviceRole = "Communications",
                    Type = NodeTypeDto.InputDevice,
                    Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = 2 }]
                }
            ]
        };

        string json = PresetSerializer.Serialize(preset);
        var report = manager.ImportFromJson(json);

        Assert.True(report.Success);
        var res = report.DeviceResolutions.Resolutions[0];

        Assert.Equal(DeviceResolutionStatus.RoleFallback, res.Status);
        Assert.NotNull(res.MatchedDevice);
        Assert.Equal("default-mic-id", res.MatchedDevice.Id);
    }
}
