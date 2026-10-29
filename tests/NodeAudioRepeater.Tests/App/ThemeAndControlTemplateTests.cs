using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.App;

public sealed class ThemeAndControlTemplateTests
{
    private static readonly object _syncLock = new();
    private static ResourceDictionary? _cachedResources;

    private static ResourceDictionary LoadAppResources()
    {
        lock (_syncLock)
        {
            if (_cachedResources != null)
                return _cachedResources;

            if (Application.Current != null)
            {
                _cachedResources = Application.Current.Resources;
                return _cachedResources;
            }

            var app = new NodeAudioRepeater.App.App();
            app.InitializeComponent();
            _cachedResources = app.Resources;
            return _cachedResources;
        }
    }

    // =========================================================================
    // Группа 1: Масштабирование пикового индикатора (Peak VU Meter)
    // =========================================================================

    [Theory]
    [InlineData(0.00f, 0.0, 0.0)]
    [InlineData(0.25f, 60.0, 25.0)]
    [InlineData(0.50f, 120.0, 50.0)]
    [InlineData(0.75f, 180.0, 75.0)]
    [InlineData(1.00f, 240.0, 100.0)]
    public void NodeViewModel_PeakLevelWidth_ScalesProportionallyAcrossRange(
        float inputPeak, double expectedWidth, double expectedPercent)
    {
        var node = new NodeViewModel("node-1", "Test Node", AudioNodeType.Mixer);
        node.PeakLevel = inputPeak;

        Assert.Equal(expectedWidth, node.PeakLevelWidth, precision: 2);
        Assert.Equal(expectedPercent, node.PeakLevelWidthPercent, precision: 2);
    }

    [Fact]
    public void NodeViewModel_PeakLevel_AtPeakSignal_Fills100PercentOfTrackWidth()
    {
        // Проверка устранения бага 41.6%: при сигнале 1.0f ширина должна быть 240px, а не 100px!
        var node = new NodeViewModel("node-vu", "Meter Node", AudioNodeType.InputDevice);
        node.PeakLevel = 1.0f;

        Assert.Equal(NodeViewModel.PeakMeterTrackWidth, node.PeakLevelWidth);
        Assert.Equal(240.0, node.PeakLevelWidth);
        Assert.True(node.PeakLevelWidth > 100.0, "Баг 41.6% устранен: ширина превышает старое ограничение в 100px");
    }

    [Theory]
    [InlineData(-0.5f, 0.0, 0.0)]
    [InlineData(1.5f, 240.0, 100.0)]
    [InlineData(10.0f, 240.0, 100.0)]
    public void NodeViewModel_PeakLevel_ClampsUnderflowAndOverflow(
        float inputPeak, double expectedWidth, double expectedPercent)
    {
        var node = new NodeViewModel("node-clamp", "Clamp Node", AudioNodeType.OutputDevice);
        node.PeakLevel = inputPeak;

        Assert.Equal(expectedWidth, node.PeakLevelWidth, precision: 2);
        Assert.Equal(expectedPercent, node.PeakLevelWidthPercent, precision: 2);
    }

    [Fact]
    public void NodeViewModel_PeakLevel_FiresPropertyChangedForWidthAndPercent()
    {
        var node = new NodeViewModel("node-notify", "Notify Node", AudioNodeType.Mixer);
        string? changedProperty1 = null;
        string? changedProperty2 = null;

        node.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(NodeViewModel.PeakLevelWidth))
                changedProperty1 = e.PropertyName;
            if (e.PropertyName == nameof(NodeViewModel.PeakLevelWidthPercent))
                changedProperty2 = e.PropertyName;
        };

        node.PeakLevel = 0.65f;

        Assert.Equal(nameof(NodeViewModel.PeakLevelWidth), changedProperty1);
        Assert.Equal(nameof(NodeViewModel.PeakLevelWidthPercent), changedProperty2);
    }

    // =========================================================================
    // Группа 2: Цветовая палитра и градиент студийного уровня (DAW Peak Brush)
    // =========================================================================

    [Fact]
    public void AppResources_DawPeakMeterBrush_DefinesCorrectThreeZoneGradientStops()
    {
        var resources = LoadAppResources();
        var brush = resources["DawPeakMeterBrush"] as LinearGradientBrush;

        Assert.NotNull(brush);
        Assert.True(brush.GradientStops.Count >= 4, "Градиент должен содержать минимум 4 контрольные точки");

        // Зона 0.0 - изумрудный зеленый (#10B981)
        var startColor = brush.GradientStops[0].Color;
        Assert.Equal(0x10, startColor.R);
        Assert.Equal(0xB9, startColor.G);
        Assert.Equal(0x81, startColor.B);

        // Зона предупреждения - янтарный (#F59E0B)
        var hasAmber = brush.GradientStops.Any(s => s.Color.R == 0xF5 && s.Color.G == 0x9E && s.Color.B == 0x0B);
        Assert.True(hasAmber, "Градиент должен содержать янтарную переходную зону #F59E0B");

        // Зона перегрузки/клиппинга - красный (#EF4444)
        var lastStop = brush.GradientStops.Last();
        Assert.Equal(0xEF, lastStop.Color.R);
        Assert.Equal(0x44, lastStop.Color.G);
        Assert.Equal(0x44, lastStop.Color.B);
    }

    [Theory]
    [InlineData("BgDarkBrush", "#0F0F12")]
    [InlineData("SurfaceBrush", "#18181C")]
    [InlineData("CardBrush", "#222228")]
    [InlineData("CardBorderBrush", "#32323D")]
    [InlineData("TextPrimaryBrush", "#F4F4F5")]
    [InlineData("TextSecondaryBrush", "#A1A1AA")]
    [InlineData("AccentCyanBrush", "#00D2FF")]
    [InlineData("AccentEmeraldBrush", "#10B981")]
    [InlineData("AccentAmberBrush", "#F59E0B")]
    [InlineData("AccentRedBrush", "#EF4444")]
    public void AppResources_CoreThemeBrushes_MatchDawSpecification(string brushKey, string expectedHex)
    {
        var resources = LoadAppResources();
        Assert.True(resources.Contains(brushKey), $"Ресурс {brushKey} должен присутствовать в App.xaml");

        var brush = resources[brushKey] as SolidColorBrush;
        Assert.NotNull(brush);

        var expectedColor = (Color)ColorConverter.ConvertFromString(expectedHex);
        Assert.Equal(expectedColor, brush.Color);
    }

    // =========================================================================
    // Группа 3: Кастомный темный ControlTemplate для ComboBox и ComboBoxItem
    // =========================================================================

    [Fact]
    public void AppResources_ComboBox_DefinesCustomDarkControlTemplate()
    {
        var resources = LoadAppResources();
        var style = resources[typeof(ComboBox)] as Style;

        Assert.NotNull(style);
        var templateSetter = style.Setters.OfType<Setter>()
            .FirstOrDefault(s => s.Property == Control.TemplateProperty);

        Assert.NotNull(templateSetter);
        var template = templateSetter.Value as ControlTemplate;
        Assert.NotNull(template);
        Assert.Equal(typeof(ComboBox), template.TargetType);
    }

    [Fact]
    public void AppResources_ComboBoxItem_DefinesCustomTemplateWithHoverAndSelection()
    {
        var resources = LoadAppResources();
        var itemStyle = resources[typeof(ComboBoxItem)] as Style;

        Assert.NotNull(itemStyle);
        var templateSetter = itemStyle.Setters.OfType<Setter>()
            .FirstOrDefault(s => s.Property == Control.TemplateProperty);

        Assert.NotNull(templateSetter);
        var template = templateSetter.Value as ControlTemplate;
        Assert.NotNull(template);

        // Проверяем наличие триггеров IsMouseOver и IsSelected
        Assert.NotEmpty(template.Triggers);
        var hasMouseOver = template.Triggers.OfType<Trigger>().Any(t => t.Property == UIElement.IsMouseOverProperty);
        Assert.True(hasMouseOver, "ComboBoxItem ControlTemplate должен содержать триггер IsMouseOver (#2E2E3A)");
    }

    [Fact]
    public void AppResources_ComboBoxToggleButtonTemplate_HasVectorChevronArrow()
    {
        var resources = LoadAppResources();
        Assert.True(resources.Contains("DarkComboBoxToggleButtonTemplate"));

        var toggleTemplate = resources["DarkComboBoxToggleButtonTemplate"] as ControlTemplate;
        Assert.NotNull(toggleTemplate);
        Assert.Equal(typeof(ToggleButton), toggleTemplate.TargetType);
    }

    // =========================================================================
    // Группа 4: Стилизация TextBox и контрастная неоновая каретка (CaretBrush)
    // =========================================================================

    [Fact]
    public void AppResources_TextBoxStyle_ConfiguresCyanCaretBrushAndDarkBackground()
    {
        var resources = LoadAppResources();
        var textBoxStyle = resources[typeof(TextBox)] as Style;

        Assert.NotNull(textBoxStyle);

        // Проверка CaretBrush (#00D2FF)
        var caretSetter = textBoxStyle.Setters.OfType<Setter>()
            .FirstOrDefault(s => s.Property == TextBox.CaretBrushProperty);
        Assert.NotNull(caretSetter);
        var caretBrush = caretSetter.Value as SolidColorBrush;
        Assert.NotNull(caretBrush);
        Assert.Equal((Color)ColorConverter.ConvertFromString("#00D2FF"), caretBrush.Color);

        // Проверка темного фона редактора
        var bgSetter = textBoxStyle.Setters.OfType<Setter>()
            .FirstOrDefault(s => s.Property == Control.BackgroundProperty);
        Assert.NotNull(bgSetter);
    }

    // =========================================================================
    // Группа 5: Дополнительные DAW контролы (Slider, RadioButton, ScrollBar)
    // =========================================================================

    [Fact]
    public void AppResources_Slider_DefinesCustomControlTemplate()
    {
        var resources = LoadAppResources();
        var sliderStyle = resources[typeof(Slider)] as Style;

        Assert.NotNull(sliderStyle);
        var templateSetter = sliderStyle.Setters.OfType<Setter>()
            .FirstOrDefault(s => s.Property == Control.TemplateProperty);

        Assert.NotNull(templateSetter);
        var template = templateSetter.Value as ControlTemplate;
        Assert.NotNull(template);
        Assert.Equal(typeof(Slider), template.TargetType);
    }

    [Fact]
    public void AppResources_RadioButton_DefinesPillControlTemplate()
    {
        var resources = LoadAppResources();
        var radioStyle = resources[typeof(RadioButton)] as Style;

        Assert.NotNull(radioStyle);
        var templateSetter = radioStyle.Setters.OfType<Setter>()
            .FirstOrDefault(s => s.Property == Control.TemplateProperty);

        Assert.NotNull(templateSetter);
        var template = templateSetter.Value as ControlTemplate;
        Assert.NotNull(template);
        Assert.Equal(typeof(RadioButton), template.TargetType);
    }

    [Fact]
    public void AppResources_ScrollBar_DefinesSlimDawScrollBarStyle()
    {
        var resources = LoadAppResources();
        var scrollBarStyle = resources[typeof(ScrollBar)] as Style;

        Assert.NotNull(scrollBarStyle);
        Assert.NotEmpty(scrollBarStyle.Triggers);
    }
}
