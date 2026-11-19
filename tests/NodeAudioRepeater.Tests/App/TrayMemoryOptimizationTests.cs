using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Threading;
using NodeAudioRepeater.App;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.App;

public sealed class TrayMemoryOptimizationTests
{
    [Fact]
    public void GraphExecutionPlan_TouchHotAudioPages_SucceedsAndIsSafeAfterDispose()
    {
        var graph = new AudioRoutingGraphModel();
        var fmt = AudioFormat.Canonical(96000, 2);
        var cfg = new AudioStreamConfig(256, false, 96000, 32, 2);
        graph.AddNode(new InputDeviceNode("in-1", "In", "d1", "In", fmt, cfg));
        graph.AddNode(new OutputDeviceNode("out-1", "Out", "d2", "Out", fmt, cfg));
        graph.Connect("in-1", "out-1");

        var compiler = new RcuPlanCompiler();
        var plan = compiler.Compile(graph, 256);

        plan.TouchHotAudioPages();
        plan.Dispose();
        // Must remain safe and no-op after disposal
        plan.TouchHotAudioPages();
    }

    [Fact]
    public void AppSettingsService_PersistsOptimizeMemoryInTrayMode()
    {
        string path = Path.Combine(Path.GetTempPath(), $"nar_tray_opt_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new AppSettingsService(path);
            var defaults = svc.Load();
            Assert.True(defaults.OptimizeMemoryInTrayMode);

            defaults.OptimizeMemoryInTrayMode = false;
            svc.Save(defaults);

            var reloaded = svc.Load();
            Assert.False(reloaded.OptimizeMemoryInTrayMode);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_HeadlessTrayCycle_KeepsEngineRunningAndPublishesTooltip()
    {
        var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        string tempSettings = Path.Combine(Path.GetTempPath(), $"nar_headless_cycle_{Guid.NewGuid():N}.json");
        try
        {
            using var audioSvc = new DesktopAudioService(mockEnum);
            var settingsSvc = new AppSettingsService(tempSettings);
            using var vm = new MainViewModel(audioSvc, new StringDslService(), settingsSvc);

            string? lastTooltip = null;
            vm.OnTrayTooltipUpdated = t => lastTooltip = t;

            vm.StartEngine();
            Assert.True(vm.IsRunning);

            vm.EnterBackgroundMode();
            Assert.True(vm.IsInBackgroundTrayMode);
            Assert.NotNull(lastTooltip);
            Assert.Contains("Активен", lastTooltip);
            Assert.True(vm.IsRunning);

            vm.ExitBackgroundMode();
            Assert.False(vm.IsInBackgroundTrayMode);
            Assert.True(vm.IsRunning);
        }
        finally
        {
            if (File.Exists(tempSettings)) File.Delete(tempSettings);
        }
    }

    [Fact]
    public void MainWindow_CloseAndDetachForTray_AllowsGarbageCollectionWhileEngineStaysRunning()
    {
        Exception? staException = null;
        bool engineStillRunning = false;
        bool windowCollected = false;

        var staThread = new Thread(() =>
        {
            string tempSettings = Path.Combine(Path.GetTempPath(), $"nar_win_gc_{Guid.NewGuid():N}.json");
            try
            {
                var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
                using var audioSvc = new DesktopAudioService(mockEnum);
                var settingsSvc = new AppSettingsService(tempSettings);
                using var vm = new MainViewModel(audioSvc, new StringDslService(), settingsSvc);
                vm.StartEngine();

                WeakReference weakWindow = CreateAndDetachWindow(vm);

                PumpDispatcherBriefly();

                for (int i = 0; i < 6 && weakWindow.IsAlive; i++)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                    GC.WaitForPendingFinalizers();
                    PumpDispatcherBriefly();
                }

                windowCollected = !weakWindow.IsAlive;
                engineStillRunning = vm.IsRunning;
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                if (File.Exists(tempSettings)) File.Delete(tempSettings);
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        Assert.True(staThread.Join(15000), "STA test thread timed out.");
        Assert.Null(staException);
        Assert.True(engineStillRunning, "Audio engine must remain running after MainWindow is unloaded for tray.");
        Assert.True(windowCollected, "MainWindow should be garbage-collected after CloseAndDetachForTray() with zero memory leaks.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateAndDetachWindow(MainViewModel vm)
    {
        var window = new MainWindow(vm, isAppManaged: true);
        var weakRef = new WeakReference(window);
        window.CloseAndDetachForTray();
        return weakRef;
    }

    private static void PumpDispatcherBriefly()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }
}