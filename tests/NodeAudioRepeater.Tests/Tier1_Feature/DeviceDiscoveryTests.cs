using System;
using System.Linq;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class DeviceDiscoveryTests
{
    [Fact]
    [Trait("Category", "DeviceDiscovery")]
    public void MockAudioDeviceEnumerator_DefaultDevices_AreDiscovered()
    {
        using var enumerator = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();

        var captureDevices = enumerator.GetActiveDevices(capture: true);
        var renderDevices = enumerator.GetActiveDevices(capture: false);

        Assert.NotEmpty(captureDevices);
        Assert.NotEmpty(renderDevices);
        Assert.True(captureDevices.All(d => d.IsCapture));
        Assert.True(renderDevices.All(d => d.IsRender));
    }

    [Fact]
    [Trait("Category", "DeviceDiscovery")]
    public void MockAudioDeviceEnumerator_GetDefaultDevice_ReturnsRegisteredDefault()
    {
        using var enumerator = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();

        var defaultCapture = enumerator.GetDefaultDevice(capture: true);
        var defaultRender = enumerator.GetDefaultDevice(capture: false);

        Assert.NotNull(defaultCapture);
        Assert.NotNull(defaultRender);
        Assert.Equal("mock-capture-default", defaultCapture.Id);
        Assert.Equal("mock-render-default", defaultRender.Id);
    }

    [Fact]
    [Trait("Category", "DeviceDiscovery")]
    public void MockAudioDeviceEnumerator_HotplugLifecycle_DispatchesEvents()
    {
        using var enumerator = new MockAudioDeviceEnumerator();

        bool addedFired = false;
        bool stateFired = false;
        bool removedFired = false;

        enumerator.DeviceAdded += (_, e) =>
        {
            if (e.DeviceId == "test-dynamic-1") addedFired = true;
        };

        enumerator.DeviceStateChanged += (_, e) =>
        {
            if (e.DeviceId == "test-dynamic-1") stateFired = true;
        };

        enumerator.DeviceRemoved += (_, e) =>
        {
            if (e.DeviceId == "test-dynamic-1") removedFired = true;
        };

        var dev = new AudioDeviceInfo("test-dynamic-1", "Test Dynamic", AudioDeviceFlow.Render, AudioFormat.Canonical(), true);
        enumerator.RegisterDevice(dev);

        Assert.True(addedFired);
        Assert.True(stateFired);
        Assert.NotNull(enumerator.GetDeviceById("test-dynamic-1"));

        enumerator.UnregisterDevice("test-dynamic-1");
        Assert.True(removedFired);
        Assert.Null(enumerator.GetDeviceById("test-dynamic-1"));
    }

    [Fact]
    [Trait("Category", "DeviceDiscovery")]
    public void DeviceEnumerator_RealHardwareProbe_RunsWithoutUnhandledExceptions()
    {
        using var enumerator = new DeviceEnumerator();

        var captures = enumerator.GetActiveDevices(capture: true);
        var renders = enumerator.GetActiveDevices(capture: false);

        Assert.NotNull(captures);
        Assert.NotNull(renders);

        foreach (var dev in captures.Concat(renders))
        {
            Assert.False(string.IsNullOrWhiteSpace(dev.Id));
            Assert.False(string.IsNullOrWhiteSpace(dev.Name));
            Assert.NotNull(dev.DefaultFormat);
            Assert.InRange(dev.DefaultFormat.SampleRate, 8000, 384000);
            Assert.InRange(dev.DefaultFormat.Channels, 1, 32);
        }
    }

    [Fact]
    [Trait("Category", "DeviceDiscovery")]
    public void DeviceEnumerator_GetDefaultDevice_ResolvesOrReturnsNullGracefully()
    {
        using var enumerator = new DeviceEnumerator();

        // Must never throw unhandled COM exception even if headless
        var defaultRender = enumerator.GetDefaultDevice(capture: false);
        var defaultCapture = enumerator.GetDefaultDevice(capture: true);

        if (defaultRender != null)
        {
            Assert.False(defaultRender.IsCapture);
            Assert.True(defaultRender.IsRender);
        }

        if (defaultCapture != null)
        {
            Assert.True(defaultCapture.IsCapture);
            Assert.False(defaultCapture.IsRender);
        }
    }
}
