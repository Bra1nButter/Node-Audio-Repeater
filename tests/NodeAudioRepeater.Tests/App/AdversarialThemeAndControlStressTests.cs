using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.App;

public sealed class AdversarialThemeAndControlStressTests
{
    private static readonly object _resourceLock = new();
    private static ResourceDictionary? _appResources;

    private static ResourceDictionary GetResources()
    {
        lock (_resourceLock)
        {
            if (_appResources != null)
                return _appResources;

            if (Application.Current != null)
            {
                _appResources = Application.Current.Resources;
                return _appResources;
            }

            var app = new NodeAudioRepeater.App.App();
            app.InitializeComponent();
            _appResources = app.Resources;
            return _appResources;
        }
    }

    private static void RunInSta(Action action)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (caught != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(caught).Throw();
        }
    }

    // =========================================================================
    // 1. PeakLevel Boundary Values & IEEE 754 Specials Stress Testing
    // =========================================================================

    [Theory]
    [InlineData(-1000.0f)]
    [InlineData(-1e9f)]
    [InlineData(float.MinValue)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(-0.0001f)]
    [InlineData(-0.0f)]
    public void PeakLevel_ExtremeNegativeValues_ClampedToZeroWithoutException(float negativeValue)
    {
        var node = new NodeViewModel("node-neg", "Negative Test Node", AudioNodeType.Mixer);

        node.PeakLevel = negativeValue;

        Assert.Equal(0.0, node.PeakLevelWidth);
        Assert.Equal(0.0, node.PeakLevelWidthPercent);
        Assert.False(double.IsNegative(node.PeakLevelWidth));
        Assert.False(double.IsInfinity(node.PeakLevelWidth));
        Assert.False(double.IsNaN(node.PeakLevelWidth));
    }

    [Theory]
    [InlineData(1.0f)]
    [InlineData(1.0001f)]
    [InlineData(2.0f)]
    [InlineData(1e6f)]
    [InlineData(float.MaxValue)]
    [InlineData(float.PositiveInfinity)]
    public void PeakLevel_ExtremePositiveValues_ClampedToMaxTrackWidthWithoutException(float positiveValue)
    {
        var node = new NodeViewModel("node-pos", "Positive Test Node", AudioNodeType.Mixer);

        node.PeakLevel = positiveValue;

        Assert.Equal(NodeViewModel.PeakMeterTrackWidth, node.PeakLevelWidth);
        Assert.Equal(240.0, node.PeakLevelWidth);
        Assert.Equal(100.0, node.PeakLevelWidthPercent);
        Assert.False(double.IsInfinity(node.PeakLevelWidth));
        Assert.False(double.IsNaN(node.PeakLevelWidth));
    }

    [Fact]
    public void PeakLevel_NaN_DoesNotThrowAndBehavesSafelyInWpfLayout()
    {
        var node = new NodeViewModel("node-nan", "NaN Test Node", AudioNodeType.Mixer);

        // Setting NaN must not throw an exception in NodeViewModel
        var record = Record.Exception(() => node.PeakLevel = float.NaN);
        Assert.Null(record);

        // In IEEE 754, Math.Clamp(NaN, 0, 1) returns NaN
        Assert.True(double.IsNaN(node.PeakLevelWidth));
        Assert.True(double.IsNaN(node.PeakLevelWidthPercent));

        // Empirically verify that WPF layout engine accepts double.NaN (which represents 'Auto' width)
        // without throwing ArgumentException or InvalidOperationException
        RunInSta(() =>
        {
            var border = new Border
            {
                Width = node.PeakLevelWidth, // Assign double.NaN
                Height = 6.0
            };

            var measureRecord = Record.Exception(() =>
            {
                border.Measure(new Size(240, 20));
                border.Arrange(new Rect(0, 0, 240, 20));
            });

            Assert.Null(measureRecord);
        });
    }

    // =========================================================================
    // 2. Rapid Fluctuations & Multithreading Stress Testing
    // =========================================================================

    [Fact]
    public void PeakLevel_RapidFluctuations_100kIterations_StabilityAndEventConsistency()
    {
        var node = new NodeViewModel("node-stress", "Stress Node", AudioNodeType.InputDevice);
        int widthEventCount = 0;
        int percentEventCount = 0;

        node.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(NodeViewModel.PeakLevelWidth))
                Interlocked.Increment(ref widthEventCount);
            else if (e.PropertyName == nameof(NodeViewModel.PeakLevelWidthPercent))
                Interlocked.Increment(ref percentEventCount);
        };

        float[] sampleValues =
        [
            -1000.0f, 0.0f, 0.123f, 0.5f, 0.999f, 1.0f, 1.5f, 1e6f,
            float.NegativeInfinity, float.PositiveInfinity, float.NaN, float.MinValue, float.MaxValue
        ];

        const int iterations = 100_000;
        for (int i = 0; i < iterations; i++)
        {
            float val = sampleValues[i % sampleValues.Length];
            node.PeakLevel = val;

            // Verify width calculation invariant
            double width = node.PeakLevelWidth;
            if (!double.IsNaN(width))
            {
                Assert.InRange(width, 0.0, NodeViewModel.PeakMeterTrackWidth);
            }
        }

        Assert.True(widthEventCount > 0, "PeakLevelWidth notifications should have fired");
        Assert.Equal(widthEventCount, percentEventCount);
    }

    [Fact]
    public void PeakLevel_ConcurrentMultithreadedUpdates_NoDeadlocksOrCrashes()
    {
        var node = new NodeViewModel("node-threaded", "Threaded Node", AudioNodeType.OutputDevice);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = cts.Token;

        // 8 writer tasks rapidly updating PeakLevel
        var writers = new Task[8];
        for (int w = 0; w < writers.Length; w++)
        {
            int writerId = w;
            writers[w] = Task.Run(() =>
            {
                float[] patterns = [0.0f, 0.25f, 0.75f, 1.0f, -50.0f, 100.0f, float.PositiveInfinity];
                int i = 0;
                while (!token.IsCancellationRequested && i < 20_000)
                {
                    node.PeakLevel = patterns[(writerId + i) % patterns.Length];
                    i++;
                }
            }, token);
        }

        // 4 reader tasks reading properties concurrently
        var readers = new Task[4];
        for (int r = 0; r < readers.Length; r++)
        {
            readers[r] = Task.Run(() =>
            {
                int reads = 0;
                while (!token.IsCancellationRequested && reads < 20_000)
                {
                    double w = node.PeakLevelWidth;
                    double p = node.PeakLevelWidthPercent;
                    if (!double.IsNaN(w))
                    {
                        Assert.InRange(w, 0.0, NodeViewModel.PeakMeterTrackWidth);
                    }
                    reads++;
                }
            }, token);
        }

        Task.WaitAll([.. writers, .. readers]);
    }

    // =========================================================================
    // 3. ComboBox ItemsSource Adversarial Bindings (Null, Empty, Rapid Changes)
    // =========================================================================

    [Fact]
    public void ComboBox_DawStyle_NullItemsSource_DoesNotThrowAndRendersSafely()
    {
        RunInSta(() =>
        {
            var res = GetResources();
            var combo = new ComboBox
            {
                Style = res[typeof(ComboBox)] as Style,
                ItemsSource = null
            };

            // Loading template & applying
            combo.ApplyTemplate();
            Assert.False(combo.HasItems);

            // Attempt to open dropdown with null items without throwing
            var ex = Record.Exception(() => combo.IsDropDownOpen = true);
            Assert.Null(ex);

            // Measure and arrange pass
            combo.Measure(new Size(200, 32));
            combo.Arrange(new Rect(0, 0, 200, 32));

            // Select null or invalid index
            combo.SelectedItem = null;
            combo.SelectedIndex = -1;

            // Close dropdown
            combo.IsDropDownOpen = false;
        });
    }

    [Fact]
    public void ComboBox_DawStyle_EmptyItemsSource_GracefullyHandlesDynamicPopulation()
    {
        RunInSta(() =>
        {
            var res = GetResources();
            var items = new ObservableCollection<string>();
            var combo = new ComboBox
            {
                Style = res[typeof(ComboBox)] as Style,
                ItemsSource = items
            };

            combo.ApplyTemplate();
            Assert.False(combo.HasItems);

            // Open dropdown while collection is empty
            combo.IsDropDownOpen = true;
            combo.Measure(new Size(200, 32));
            combo.Arrange(new Rect(0, 0, 200, 32));

            // Dynamically add items while dropdown is open
            items.Add("DirectSound Out 1/2");
            items.Add("WASAPI Exclusive Out");
            items.Add("Virtual Audio Cable C");

            Assert.True(combo.HasItems);
            Assert.Equal(3, combo.Items.Count);

            // Select item
            combo.SelectedItem = "WASAPI Exclusive Out";
            Assert.Equal("WASAPI Exclusive Out", combo.SelectedItem);

            // Clear items while dropdown is open
            items.Clear();
            Assert.False(combo.HasItems);
            Assert.Null(combo.SelectedItem);

            combo.IsDropDownOpen = false;
        });
    }

    [Fact]
    public void ComboBox_DawCompactStyle_HandlesNullElementsAndEmptyCollections()
    {
        RunInSta(() =>
        {
            var res = GetResources();
            var style = res["DawCompactComboBoxStyle"] as Style;
            Assert.NotNull(style);

            var devices = new ObservableCollection<AudioDeviceInfo?>
            {
                null,
                new AudioDeviceInfo("dev-1", "Focusrite Scarlett 2i2", AudioDeviceFlow.Capture, AudioFormat.StandardStereo48k, true),
                null,
                new AudioDeviceInfo("dev-2", "Realtek High Definition", AudioDeviceFlow.Render, AudioFormat.StandardStereo48k, true)
            };

            var combo = new ComboBox
            {
                Style = style,
                ItemsSource = devices
            };

            combo.ApplyTemplate();
            combo.IsDropDownOpen = true;

            // Select null element
            combo.SelectedIndex = 0;
            Assert.Null(combo.SelectedItem);

            // Select valid element
            combo.SelectedIndex = 1;
            Assert.NotNull(combo.SelectedItem);
            Assert.Equal("dev-1", ((AudioDeviceInfo)combo.SelectedItem).Id);

            combo.Measure(new Size(160, 22));
            combo.Arrange(new Rect(0, 0, 160, 22));

            combo.IsDropDownOpen = false;
        });
    }

    [Fact]
    public void ComboBox_DawStyle_RapidSelectionChanges_StableUnderStress()
    {
        RunInSta(() =>
        {
            var res = GetResources();
            var items = new ObservableCollection<string>();
            for (int i = 0; i < 50; i++)
            {
                items.Add($"Audio Device Endpoint #{i}");
            }

            var combo = new ComboBox
            {
                Style = res[typeof(ComboBox)] as Style,
                ItemsSource = items
            };

            combo.ApplyTemplate();
            combo.IsDropDownOpen = true;

            // 10,000 rapid index updates
            for (int i = 0; i < 10_000; i++)
            {
                combo.SelectedIndex = i % items.Count;
            }

            Assert.Equal(9999 % items.Count, combo.SelectedIndex);
            Assert.Equal(items[9999 % items.Count], combo.SelectedItem);

            combo.IsDropDownOpen = false;
        });
    }

    // =========================================================================
    // 4. Peak Meter Full-Width WPF Layout Pass with DAW Gradient
    // =========================================================================

    [Theory]
    [InlineData(float.NegativeInfinity, 0.0)]
    [InlineData(float.MinValue, 0.0)]
    [InlineData(-100.0f, 0.0)]
    [InlineData(0.0f, 0.0)]
    [InlineData(0.5f, 120.0)]
    [InlineData(1.0f, 240.0)]
    [InlineData(100.0f, 240.0)]
    [InlineData(float.MaxValue, 240.0)]
    [InlineData(float.PositiveInfinity, 240.0)]
    public void PeakMeter_WpfBorderWithDawGradient_LayoutPassSucceedsForAllBoundaryValues(
        float peakInput, double expectedWidth)
    {
        RunInSta(() =>
        {
            var res = GetResources();
            var brush = res["DawPeakMeterBrush"] as Brush;
            Assert.NotNull(brush);

            var node = new NodeViewModel("node-layout", "Layout Node", AudioNodeType.Mixer)
            {
                PeakLevel = peakInput
            };

            var border = new Border
            {
                Width = node.PeakLevelWidth,
                Height = 6.0,
                Background = brush,
                CornerRadius = new CornerRadius(2)
            };

            border.Measure(new Size(260, 20));
            border.Arrange(new Rect(0, 0, 260, 20));

            Assert.Equal(expectedWidth, border.Width);
            Assert.Equal(expectedWidth, border.DesiredSize.Width);
        });
    }
}
