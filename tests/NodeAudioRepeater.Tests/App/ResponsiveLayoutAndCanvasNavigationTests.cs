using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Mocks;
using Xunit;

namespace NodeAudioRepeater.Tests.App;

public sealed class ResponsiveLayoutAndCanvasNavigationTests
{
    private static string GetMainWindowXamlPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NodeAudioRepeater.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "NodeAudioRepeater.App", "MainWindow.xaml");
    }

    [Fact]
    public void MainWindowXaml_UsesResponsiveToolbarWrapPanel_WithSixLogicalClusters()
    {
        var doc = XDocument.Load(GetMainWindowXamlPath());
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var wrapPanel = doc.Descendants(ns + "WrapPanel")
            .FirstOrDefault(e => (string?)e.Attribute(x + "Name") == "ToolbarWrapPanel");

        Assert.NotNull(wrapPanel);
        var clusters = wrapPanel!.Elements().ToList();
        Assert.Equal(6, clusters.Count);
    }

    [Fact]
    public void MainWindowXaml_DefinesClippedCanvasViewport_TransformGroup_AndZoomHud()
    {
        var doc = XDocument.Load(GetMainWindowXamlPath());
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var viewport = doc.Descendants(ns + "Grid")
            .FirstOrDefault(e => (string?)e.Attribute(x + "Name") == "CanvasViewport");
        Assert.NotNull(viewport);
        Assert.Equal("True", (string?)viewport!.Attribute("ClipToBounds"));

        var canvas = viewport.Descendants(ns + "Canvas")
            .FirstOrDefault(e => (string?)e.Attribute(x + "Name") == "GraphCanvas");
        Assert.NotNull(canvas);

        var transformGroup = canvas!.Descendants(ns + "TransformGroup").FirstOrDefault();
        Assert.NotNull(transformGroup);

        var transformElements = transformGroup!.Elements().ToList();
        Assert.Equal(2, transformElements.Count);
        Assert.Equal("ScaleTransform", transformElements[0].Name.LocalName);
        Assert.Equal("TranslateTransform", transformElements[1].Name.LocalName);

        var zoomHud = viewport.Descendants(ns + "Border")
            .FirstOrDefault(e => (string?)e.Attribute(x + "Name") == "ZoomHudBorder");
        Assert.NotNull(zoomHud);
    }

    [Fact]
    public void MainWindowXaml_DefinesSafeGridSplitterMinWidthConstraints()
    {
        var doc = XDocument.Load(GetMainWindowXamlPath());
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var dslCol = doc.Descendants(ns + "ColumnDefinition")
            .FirstOrDefault(e => (string?)e.Attribute(x + "Name") == "DslEditorColumn");
        var tableCol = doc.Descendants(ns + "ColumnDefinition")
            .FirstOrDefault(e => (string?)e.Attribute(x + "Name") == "RouteTableColumn");

        Assert.NotNull(dslCol);
        Assert.NotNull(tableCol);
        Assert.Equal("320", (string?)dslCol!.Attribute("MinWidth"));
        Assert.Equal("420", (string?)tableCol!.Attribute("MinWidth"));
    }

    [Fact]
    public void ZoomAtPoint_PreservesLogicalCoordinateUnderCursor_AndClampsToValidRange()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        double screenX = 480.0;
        double screenY = 320.0;

        // Logical point before zoom: (screen - translate) / scale
        double logicalXBefore = (screenX - vm.CanvasTranslateX) / vm.CanvasScale;
        double logicalYBefore = (screenY - vm.CanvasTranslateY) / vm.CanvasScale;

        vm.ZoomAtPoint(1.6, screenX, screenY);

        Assert.Equal(1.6, vm.CanvasScale, 5);
        Assert.Equal("160%", vm.ZoomPercentText);

        double logicalXAfter = (screenX - vm.CanvasTranslateX) / vm.CanvasScale;
        double logicalYAfter = (screenY - vm.CanvasTranslateY) / vm.CanvasScale;

        Assert.Equal(logicalXBefore, logicalXAfter, 5);
        Assert.Equal(logicalYBefore, logicalYAfter, 5);

        // Zoom again from 1.6x to 0.75x at a different cursor point
        double screenX2 = 250.0;
        double screenY2 = 190.0;
        double logicalX2Before = (screenX2 - vm.CanvasTranslateX) / vm.CanvasScale;
        double logicalY2Before = (screenY2 - vm.CanvasTranslateY) / vm.CanvasScale;

        vm.ZoomAtPoint(0.75, screenX2, screenY2);

        double logicalX2After = (screenX2 - vm.CanvasTranslateX) / vm.CanvasScale;
        double logicalY2After = (screenY2 - vm.CanvasTranslateY) / vm.CanvasScale;

        Assert.Equal(logicalX2Before, logicalX2After, 5);
        Assert.Equal(logicalY2Before, logicalY2After, 5);

        // Verify clamping to [0.5, 2.0]
        vm.ZoomAtPoint(0.1, screenX, screenY);
        Assert.Equal(0.5, vm.CanvasScale, 5);

        vm.ZoomAtPoint(5.0, screenX, screenY);
        Assert.Equal(2.0, vm.CanvasScale, 5);

        // Reset 1:1
        vm.ResetZoomCommand.Execute(null);
        Assert.Equal(1.0, vm.CanvasScale, 5);
        Assert.Equal(0.0, vm.CanvasTranslateX, 5);
        Assert.Equal(0.0, vm.CanvasTranslateY, 5);
        Assert.Equal("100%", vm.ZoomPercentText);
    }

    [Fact]
    public void ZoomHudCommands_AndPanning_OperateDeterministically()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        vm.ZoomInCommand.Execute(null);
        Assert.Equal(1.1, vm.CanvasScale, 5);
        Assert.Equal("110%", vm.ZoomPercentText);

        vm.ZoomOutCommand.Execute(null);
        vm.ZoomOutCommand.Execute(null);
        Assert.Equal(0.9, vm.CanvasScale, 5);
        Assert.Equal("90%", vm.ZoomPercentText);

        vm.Pan(120.5, -45.25);
        Assert.Equal(120.5, vm.CanvasTranslateX, 5);
        Assert.Equal(-45.25, vm.CanvasTranslateY, 5);

        // Ignore NaN / Infinity inputs
        vm.Pan(double.NaN, double.PositiveInfinity);
        Assert.Equal(120.5, vm.CanvasTranslateX, 5);
        Assert.Equal(-45.25, vm.CanvasTranslateY, 5);
    }
}