using System;
using System.IO;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization.Devices;
using Xunit;

namespace NodeAudioRepeater.Tests.App;

public sealed class DeviceSelectionAndPresetResolutionTests
{
    [Fact]
    public void InputAndOutputNodes_ExposeActiveCaptureAndRenderDevices_Respectively()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        var inputNode = vm.Nodes.First(n => n.IsInputDevice);
        var outputNode = vm.Nodes.First(n => n.IsOutputDevice);
        var mixerNode = vm.Nodes.First(n => n.IsMixerNode);

        Assert.True(inputNode.IsDeviceNode);
        Assert.False(inputNode.IsOutputDevice);
        Assert.NotEmpty(inputNode.AvailableCaptureDevices);
        Assert.All(inputNode.AvailableCaptureDevices, d => Assert.True(d.IsCapture));
        Assert.Equal("mock-capture-default", inputNode.SelectedDevice?.Id);

        Assert.True(outputNode.IsDeviceNode);
        Assert.False(outputNode.IsInputDevice);
        Assert.Equal(2, outputNode.AvailableRenderDevices.Count);
        Assert.All(outputNode.AvailableRenderDevices, d => Assert.True(d.IsRender));
        Assert.Equal("mock-render-default", outputNode.SelectedDevice?.Id);

        Assert.False(mixerNode.IsDeviceNode);
        Assert.False(mixerNode.IsInputDevice);
        Assert.False(mixerNode.IsOutputDevice);
    }

    [Fact]
    public void ChangingSelectedDevice_UpdatesDeviceIdDisplayNameAndRecompilesEngineGraph()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        var outputNode = vm.Nodes.First(n => n.IsOutputDevice);
        var secondaryRender = outputNode.AvailableRenderDevices.First(d => d.Id == "mock-render-secondary");

        outputNode.SelectedDevice = secondaryRender;

        Assert.Equal("mock-render-secondary", outputNode.DeviceId);
        Assert.Equal("Mock Secondary Render", outputNode.DeviceDisplayName);
        Assert.Contains("mock-render-secondary", vm.DslText);

        var engineOutNode = service.Engine.Graph!.Nodes.OfType<OutputDeviceNode>().Single();
        Assert.Equal("mock-render-secondary", engineOutNode.DeviceId);
    }

    [Fact]
    public void HotplugDeviceEvents_AutomaticallySynchronizeMainAndNodeDeviceCollections()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        var inputNode = vm.Nodes.First(n => n.IsInputDevice);
        Assert.Single(vm.AvailableCaptureDevices);
        Assert.Single(inputNode.AvailableCaptureDevices);

        var usbMic = new AudioDeviceInfo(
            "mock-capture-usb-pro",
            "USB Studio Condenser Mic",
            "USB Audio",
            AudioDeviceFlow.Capture,
            AudioFormat.Canonical(96000, 2),
            supportsExclusive: true);

        mockEnum.RegisterDevice(usbMic);

        Assert.Equal(2, vm.AvailableCaptureDevices.Count);
        Assert.Equal(2, inputNode.AvailableCaptureDevices.Count);
        Assert.Contains(inputNode.AvailableCaptureDevices, d => d.Id == "mock-capture-usb-pro");

        inputNode.SelectedDevice = usbMic;
        Assert.Equal("mock-capture-usb-pro", inputNode.SelectedDevice?.Id);

        mockEnum.UnregisterDevice("mock-capture-usb-pro");

        Assert.Single(vm.AvailableCaptureDevices);
        Assert.Single(inputNode.AvailableCaptureDevices);
        Assert.Null(inputNode.SelectedDevice);
    }

    [Fact]
    public void SaveAndLoadPreset_RestoresExactNodePositionsAndPortableDeviceResolutions()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        var inNode = vm.Nodes.First(n => n.IsInputDevice);
        var mixNode = vm.Nodes.First(n => n.IsMixerNode);
        var outNode = vm.Nodes.First(n => n.IsOutputDevice);

        inNode.X = 145;
        inNode.Y = 230;
        mixNode.X = 490;
        mixNode.Y = 310;
        outNode.X = 860;
        outNode.Y = 185;

        string tempFile = Path.Combine(Path.GetTempPath(), $"nar_preset_{Guid.NewGuid():N}.json");
        try
        {
            vm.SavePreset(tempFile);
            Assert.True(File.Exists(tempFile));

            // Move nodes away and load preset back
            inNode.X = 10;
            inNode.Y = 10;
            outNode.X = 20;
            outNode.Y = 20;

            vm.LoadPreset(tempFile);

            var restoredIn = vm.Nodes.First(n => n.Id == inNode.Id);
            var restoredMix = vm.Nodes.First(n => n.Id == mixNode.Id);
            var restoredOut = vm.Nodes.First(n => n.Id == outNode.Id);

            Assert.Equal(145, restoredIn.X);
            Assert.Equal(230, restoredIn.Y);
            Assert.Equal(490, restoredMix.X);
            Assert.Equal(310, restoredMix.Y);
            Assert.Equal(860, restoredOut.X);
            Assert.Equal(185, restoredOut.Y);

            Assert.NotNull(vm.LastDeviceResolutionReport);
            Assert.False(vm.LastDeviceResolutionReport!.HasMissingDevices);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void LoadPresetFromJson_WithFriendlyNameFallbackAndMissingDevice_ResolvesGracefully()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        string json = vm.ExportPresetToJson("PortablePreset");

        // Simulate USB port change: original capture ID removed, new ID registered with same friendly name
        mockEnum.UnregisterDevice("mock-capture-default");
        mockEnum.RegisterDevice(new AudioDeviceInfo(
            "mock-capture-new-usb-port",
            "Mock Default Capture",
            "Mock Audio Adapter",
            AudioDeviceFlow.Capture,
            AudioFormat.Canonical(48000, 2),
            supportsExclusive: true));

        // Simulate missing output device
        mockEnum.UnregisterDevice("mock-render-default");
        mockEnum.UnregisterDevice("mock-render-secondary");

        var report = vm.LoadPresetFromJson(json);
        Assert.NotNull(report);
        Assert.True(report!.Success);
        Assert.True(report.DeviceResolutions.HasMissingDevices);

        var inResolution = report.DeviceResolutions.Resolutions.Single(r => r.NodeId == "in-mic");
        Assert.Equal(DeviceResolutionStatus.FriendlyNameFallback, inResolution.Status);

        var restoredIn = vm.Nodes.Single(n => n.Id == "in-mic");
        Assert.Equal("mock-capture-new-usb-port", restoredIn.DeviceId);
        Assert.Equal("mock-capture-new-usb-port", restoredIn.SelectedDevice?.Id);

        var outResolution = report.DeviceResolutions.Resolutions.Single(r => r.NodeId == "out-speakers");
        Assert.Equal(DeviceResolutionStatus.MissingPlaceholder, outResolution.Status);
    }
}