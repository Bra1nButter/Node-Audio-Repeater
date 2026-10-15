using System;
using System.Threading;
using System.Threading.Tasks;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier4_Scenarios;

public class DeviceInvalidationFailoverTests
{
    [Fact]
    [Trait("Category", "Scenario")]
    public async Task StreamRecoveryCoordinator_RestoresStream_WhenDeviceReturns()
    {
        using var enumerator = new MockAudioDeviceEnumerator();
        var device = new AudioDeviceInfo("hotplug-dev-1", "Hotplug Endpoint", AudioDeviceFlow.Render, AudioFormat.Canonical(), true);
        enumerator.RegisterDevice(device);

        var config = AudioStreamConfig.Standard();
        var failedClient = new MockAudioStreamClient(device, config);

        var restoredSignal = new ManualResetEventSlim(false);
        string? restoredDeviceId = null;

        using var coordinator = new StreamRecoveryCoordinator(
            enumerator,
            clientFactory: (dev, cfg) => new MockAudioStreamClient(dev, cfg));

        coordinator.StreamRestored += (_, e) =>
        {
            restoredDeviceId = e.DeviceId;
            restoredSignal.Set();
        };

        coordinator.BeginRecovery(failedClient, (span, frames, channels) => { }, maxAttempts: 5);

        // Wait for coordinator to pick up the device and restore
        bool restored = restoredSignal.Wait(TimeSpan.FromSeconds(3));

        Assert.True(restored, "Stream should be restored when device is registered and available.");
        Assert.Equal("hotplug-dev-1", restoredDeviceId);
    }

    [Fact]
    [Trait("Category", "Scenario")]
    public async Task StreamRecoveryCoordinator_FaultsStream_WhenDeviceNeverReturns()
    {
        using var enumerator = new MockAudioDeviceEnumerator();
        var missingDevice = new AudioDeviceInfo("unplugged-dev", "Unplugged Device", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
        // Do NOT register device in enumerator

        var config = AudioStreamConfig.Standard();
        var failedClient = new MockAudioStreamClient(missingDevice, config);

        var faultedSignal = new ManualResetEventSlim(false);
        string? faultedDeviceId = null;

        using var coordinator = new StreamRecoveryCoordinator(
            enumerator,
            clientFactory: (dev, cfg) => new MockAudioStreamClient(dev, cfg));

        coordinator.StreamFaulted += (_, e) =>
        {
            faultedDeviceId = e.DeviceId;
            faultedSignal.Set();
        };

        coordinator.BeginRecovery(failedClient, (span, frames, channels) => { }, maxAttempts: 2);

        bool faulted = faultedSignal.Wait(TimeSpan.FromSeconds(3));

        Assert.True(faulted, "Stream should fault when maximum attempts are exceeded and device is not found.");
        Assert.Equal("unplugged-dev", faultedDeviceId);
    }
}
