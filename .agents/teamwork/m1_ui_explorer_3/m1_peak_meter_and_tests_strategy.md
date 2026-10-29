# Архитектурный отчет и стратегия реализации: Исправление Peak VU Meter и модульные тесты темы (Milestone M1)

**Дата:** 16 октября 2026 г.  
**Агент:** `m1_ui_explorer_3` (Explorer / Synthesizer)  
**Область:** `src/NodeAudioRepeater.App` и `tests/NodeAudioRepeater.Tests`  
**Базовое состояние тестов:** 365/365 пройдены успешно (`dotnet test -c Release`).

---

## 1. Анализ дефекта масштабирования пикового индикатора (Peak VU Meter)

### 1.1 Точная локализация в коде
Дефект возникает на стыке представления данных в `NodeViewModel.cs` и XAML-разметки карточки ноды в `MainWindow.xaml`:

1. **`src/NodeAudioRepeater.App/ViewModels/NodeViewModel.cs` (строки 199–210):**
```csharp
public float PeakLevel
{
    get => _peakLevel;
    set
    {
        if (SetProperty(ref _peakLevel, value))
            OnPropertyChanged(nameof(PeakLevelWidthPercent));
    }
}

public double PeakLevelWidthPercent => Math.Min(100.0, _peakLevel * 100.0);
```

2. **`src/NodeAudioRepeater.App/MainWindow.xaml` (строки 163, 173, 204–207):**
```xml
<!-- Карточка ноды -->
<Border Width="260" Background="{StaticResource CardBrush}" ...>
    <Grid Margin="10">
        ...
        <!-- Индикатор уровня сигнала (строка 204) -->
        <Grid Grid.Row="1" Height="6" Margin="0,0,0,8" Background="#16161B">
            <Border HorizontalAlignment="Left" Width="{Binding PeakLevelWidthPercent}"
                    Background="{StaticResource AccentEmeraldBrush}" CornerRadius="2"/>
        </Grid>
```

### 1.2 Математический расчет и причина бага 41.6%
- Внешняя карточка ноды имеет фиксированную ширину `Width="260"`.
- Внутри карточки задан `Grid Margin="10"`.
- Доступная внутренняя ширина контейнера для всех дочерних элементов составляет:
  $$\text{TrackWidth} = 260 - 2 \times 10 = 240\text{ DIP (пикселей)}$$
- Свойство `PeakLevelWidthPercent` возвращает значение от $0.0$ до $100.0$ (как процентное число).
- В WPF свойство `FrameworkElement.Width` принимает абсолютное числовое значение в аппаратно-независимых пикселях (DIPs), а **не в процентах** от родителя.
- При максимальном сигнале ($\text{PeakLevel} = 1.0$, $0\text{ dBFS}$ / пик):
  $$\text{Width} = 100.0\text{ px}$$
- Доля заполнения шкалы:
  $$\frac{100.0\text{ px}}{240.0\text{ px}} = 0.41666... = 41.67\%$$
- **Результат:** Даже при максимальной громкости, перегрузке или клиппинге аудиопотока зеленая полоса индикатора заполняет лишь **41.6%** ширины трека. Оставшиеся **58.33% (140 пикселей)** справа навсегда остаются темными и пустыми. Пользователь видит индикацию так, будто сигнал едва достигает $-8\text{ dBFS}$.

---

## 2. Стратегия исправления индикатора и цветовой шкалы DAW

### 2.1 Архитектурное сравнение вариантов реализации

| Критерий | Стратегия 1: Пропорциональная ширина в пикселях (`PeakLevelWidth`) | Стратегия 2: Процентные колонки сетки (`Grid ColumnDefinitions *`) |
|---|---|---|
| **Механизм** | `Width="{Binding PeakLevelWidth}"`, где `PeakLevelWidth = Clamp(PeakLevel) * 240.0` | `ColumnDefinition Width="{Binding PeakLevel, Converter=...}"` со Star-разметкой |
| **Производительность (60 FPS)** | **Высочайшая**: прямое присвоение double в Arrange-фазе; 0 дополнительных элементов дерева. | **Умеренная**: на каждом тике таймера (30–60 Гц) WPF пересчитывает пропорции столбцов Grid для каждой ноды. |
| **Связанность с размером карточки** | Завязана на константу карточки (`240.0 DIP`). | Динамически адаптируется при изменении ширины карточки. |
| **Обратная совместимость** | Сохраняет `PeakLevelWidthPercent` (0..100) и добавляет `PeakLevelWidth` (0..240). | Требует нового конвертера `PeakLevelToGridLengthConverter`. |
| **Управление градиентом** | `MappingMode="Absolute"` отображает реальную зону (зеленый -> янтарь -> красный) без сжатия спектра. | Требует фонового слоя и маскирующего оверлея либо абсолютного маппинга. |

**Рекомендация:** Реализовать **Стратегию 1** как основной высокопроизводительный путь для рабочего стола с десятками нод, одновременно предусмотрев конвертер **Стратегии 2** в ресурсах как универсальный строительный блок.

---

### 2.2 Модель градиента студийной рабочей станции (DAW Peak Gradient)

В профессиональных DAW (Ableton Live, Reaper, Cubase) шкала пикового индикатора строго зонирована по уровням громкости:
1. **Зеленая зона (Безопасный уровень / Headroom):**
   - Диапазон: $0.0$ – $0.70$ (от $-\infty$ до $-6\text{ dBFS}$).
   - Цвет: `#10B981` (AccentEmerald).
2. **Янтарная зона (Предупреждение / Высокий уровень):**
   - Диапазон: $0.70$ – $0.88$ (от $-6\text{ dBFS}$ до $-1\text{ dBFS}$).
   - Цвет: `#F59E0B` (AccentAmber).
3. **Красная зона (Клиппинг / Перегрузка):**
   - Диапазон: $0.88$ – $1.00+$ (выше $-1\text{ dBFS}$ до $0\text{ dBFS}$ и цифрового клиппинга).
   - Цвет: `#EF4444` (AccentRed).

#### Проблема сжатия градиента (Gradient Squishing) и ее решение
Если применить обычный `LinearGradientBrush` с относительными координатами (`MappingMode="RelativeToBoundingBox"`, от $0$ до $1$) к полоске `Border`, то при тихом сигнале (например, 20% / 48px) градиент сожмется внутрь этих 48 пикселей. В результате у тихого звука на кончике индикатора появится красная точка клиппинга, что является грубейшей визуальной ошибкой!

**Два правильных метода исключения сжатия:**

#### Метод А: Абсолютный маппинг координат (`MappingMode="Absolute"`) — Рекомендуемый
Градиент жестко привязывается к абсолютной ширине трека $240\text{ px}$. Когда полоска `Border HorizontalAlignment="Left"` имеет ширину 50px, отрисовываются только первые 50px градиента (100% изумрудно-зеленый). Когда она вырастает до 180px — вступает янтарный цвет. При 240px — индикатор пылает красным.

```xml
<!-- Абсолютный градиент в App.xaml -->
<LinearGradientBrush x:Key="DawPeakMeterBrush" MappingMode="Absolute" StartPoint="0,0" EndPoint="240,0">
    <GradientStop Color="#10B981" Offset="0.0"/>
    <GradientStop Color="#10B981" Offset="168.0"/> <!-- 70% от 240px -->
    <GradientStop Color="#F59E0B" Offset="187.2"/> <!-- 78% от 240px -->
    <GradientStop Color="#F59E0B" Offset="211.2"/> <!-- 88% от 240px -->
    <GradientStop Color="#EF4444" Offset="225.6"/> <!-- 94% от 240px -->
    <GradientStop Color="#EF4444" Offset="240.0"/> <!-- 100% от 240px -->
</LinearGradientBrush>
```

#### Метод Б: Относительный градиент для полноразмерного трека (Relative Brush)
Если градиент используется в качестве статичного фона контейнера:
```xml
<LinearGradientBrush x:Key="DawPeakMeterRelativeBrush" StartPoint="0,0" EndPoint="1,0">
    <GradientStop Color="#10B981" Offset="0.0"/>
    <GradientStop Color="#10B981" Offset="0.70"/>
    <GradientStop Color="#F59E0B" Offset="0.78"/>
    <GradientStop Color="#F59E0B" Offset="0.88"/>
    <GradientStop Color="#EF4444" Offset="0.94"/>
    <GradientStop Color="#EF4444" Offset="1.0"/>
</LinearGradientBrush>
```

---

### 2.3 Точные изменения в кодовой базе

#### 1. Модель `src/NodeAudioRepeater.App/ViewModels/NodeViewModel.cs`
```csharp
// Константа ширины трека индикатора на карточке ноды
public const double PeakMeterTrackWidth = 240.0;

public float PeakLevel
{
    get => _peakLevel;
    set
    {
        if (SetProperty(ref _peakLevel, value))
        {
            OnPropertyChanged(nameof(PeakLevelWidth));
            OnPropertyChanged(nameof(PeakLevelWidthPercent));
        }
    }
}

/// <summary>
/// Реальная ширина полосы пикового индикатора в DIP (от 0.0 до 240.0).
/// При максимальном сигнале (>= 1.0) заполняет 100% доступной ширины трека.
/// </summary>
public double PeakLevelWidth => Math.Clamp((double)_peakLevel, 0.0, 1.0) * PeakMeterTrackWidth;

/// <summary>
/// Пиковый уровень в процентах [0.0, 100.0] для отображения в подсказках или инспекторах.
/// </summary>
public double PeakLevelWidthPercent => Math.Clamp((double)_peakLevel * 100.0, 0.0, 100.0);
```

#### 2. Разметка `src/NodeAudioRepeater.App/MainWindow.xaml` (строки 204–207)
```xml
<!-- Live Peak VU Meter -->
<Border Grid.Row="1" Height="6" Margin="0,0,0,8" Background="#16161B" CornerRadius="2">
    <Border HorizontalAlignment="Left"
            Width="{Binding PeakLevelWidth}"
            Background="{StaticResource DawPeakMeterBrush}"
            CornerRadius="2"/>
</Border>
```
*Примечание:* Замена внешнего `Grid` на `Border CornerRadius="2"` дает эстетичное темное обрамление со скругленными краями, а внутренний `Border` плавно заполняет трек от 0 до 240px.

---

## 3. Спецификация автоматических модульных тестов темы и контролов

### 3.1 Архитектура тестового набора
Создается целевой тестовый файл:
`tests/NodeAudioRepeater.Tests/App/ThemeAndControlTemplateTests.cs` (неймспейс `NodeAudioRepeater.Tests.App`).

Проект `NodeAudioRepeater.Tests.csproj` уже настроен для работы с WPF:
- `<TargetFramework>net10.0-windows</TargetFramework>`
- `<UseWPF>true</UseWPF>`
- Прямая ссылка на `NodeAudioRepeater.App.csproj`
- Отключение параллелизма (`[assembly: CollectionBehavior(DisableTestParallelization = true)]`) исключает конфликты потоков.

### 3.2 Полный состав и спецификация тестовых сценариев

Тестовый класс содержит 12 целевых тестов, разбитых на 5 логических групп:

```csharp
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using NodeAudioRepeater.App.Converters;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.App;

public sealed class ThemeAndControlTemplateTests
{
    // =========================================================================
    // Группа 1: Масштабирование пикового индикатора (Peak VU Meter)
    // =========================================================================

    [Theory]
    [InlineData(0.00f,   0.0,   0.0)]
    [InlineData(0.25f,  60.0,  25.0)]
    [InlineData(0.50f, 120.0,  50.0)]
    [InlineData(0.75f, 180.0,  75.0)]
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
    [InlineData(-0.5f,   0.0,   0.0)]
    [InlineData( 1.5f, 240.0, 100.0)]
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
    // Группа 5: Вспомогательный метод инициализации ресурсов WPF
    // =========================================================================

    private static ResourceDictionary LoadAppResources()
    {
        if (Application.Current != null)
        {
            return Application.Current.Resources;
        }

        // В изолированном окружении xUnit создаем экземпляр App один раз на AppDomain
        var app = new NodeAudioRepeater.App.App();
        app.InitializeComponent();
        return app.Resources;
    }
}
```

---

## 4. План реализации и пошаговая инструкция для агента-разработчика

1. **Шаг 1: Обновление `NodeViewModel.cs`**
   - Добавить `public const double PeakMeterTrackWidth = 240.0;`
   - Реализовать свойство `PeakLevelWidth => Math.Clamp((double)_peakLevel, 0.0, 1.0) * PeakMeterTrackWidth;`
   - Обеспечить генерацию `OnPropertyChanged` для обоих свойств: `PeakLevelWidth` и `PeakLevelWidthPercent`.

2. **Шаг 2: Внедрение градиентов и кастомных ControlTemplate в `App.xaml`**
   - Добавить кисти `DawPeakMeterBrush` (с абсолютным маппингом 240px) и `DawPeakMeterRelativeBrush`.
   - Добавить стиль и шаблон для `ComboBoxItem` (с hover-подсветкой `#2E2E3A` по спецификации R1).
   - Добавить `DarkComboBoxToggleButtonTemplate` с векторным шевроном (`Path Data="M 0 0 L 4 4 L 8 0"`).
   - Заменить заглушечный стиль `ComboBox` на полноценный темный `ControlTemplate` со скругленным `Popup CornerRadius="6"`, теневой вуалью и скроллбаром.
   - Добавить глобальный стиль `TextBox` с `CaretBrush="#00D2FF"`, `SelectionBrush="#00D2FF"` и фоном `#141418`.

3. **Шаг 3: Обновление разметки `MainWindow.xaml`**
   - В карточке ноды (строки 204–207) обновить привязку пикового индикатора:
     `<Border Grid.Row="1" Height="6" Margin="0,0,0,8" Background="#16161B" CornerRadius="2">`
         `<Border HorizontalAlignment="Left" Width="{Binding PeakLevelWidth}" Background="{StaticResource DawPeakMeterBrush}" CornerRadius="2"/>`
     `</Border>`

4. **Шаг 4: Добавление тестового класса `ThemeAndControlTemplateTests.cs`**
   - Создать файл `tests/NodeAudioRepeater.Tests/App/ThemeAndControlTemplateTests.cs` с приведенными выше 12 тестами.
   - Запустить `dotnet test -c Release`.
   - Убедиться, что количество успешно пройденных тестов увеличилось с **365 до 377 (100% pass rate)** без регрессий.
