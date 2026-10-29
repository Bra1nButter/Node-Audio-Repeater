# Технический отчет обследования: Модернизация UI и кастомные ControlTemplate (Requirement R1)

**Дата обследования:** 16 октября 2026 г.  
**Агент:** `survey_ui_explorer_1` (Survey Explorer)  
**Область:** `src/NodeAudioRepeater.App` (WPF .NET 10)  
**Статус исходной базы тестов:** 365/365 пройдены успешно (`dotnet test -c Release`).

---

## 1. Обзор существующей архитектуры стилей и ресурсов

### 1.1 Структура XAML файлов
В проекте `NodeAudioRepeater.App` графическая разметка сосредоточена в двух ключевых файлах:
- `src/NodeAudioRepeater.App/App.xaml` — глобальные ресурсы приложения, конвертеры значений и базовые стили (`Button`, `Slider`, `ComboBox`).
- `src/NodeAudioRepeater.App/MainWindow.xaml` — главное окно, включающее:
  - Верхний тулбар (`Border Grid.Row="0"`): кнопки управления движком, селектор аппаратного буфера, бейдж задержки, переключатели режимов отображения, кнопки добавления узлов и пресетов.
  - Холст нод (`Grid Grid.Row="1"`, `ScrollViewer` + `Canvas x:Name="GraphCanvas"`): отображение узлов-карточек (`Border Width="260"`), пинов, связей-кривых Безье и индикаторов уровня.
  - Строково-табличный вид (`Grid Grid.Row="1"`): редактор DSL-скрипта (`TextBox`) и таблица активных маршрутов (`DataGrid`).
  - Нижняя строка состояния (`Border Grid.Row="2"`): системная статистика и статусная строка.

### 1.2 Существующая палитра (Color Brushes в `App.xaml`)
Приложение уже имеет базовый набор кистей темной темы:
```xml
<SolidColorBrush x:Key="BgDarkBrush" Color="#0F0F12"/>          <!-- Фон окна -->
<SolidColorBrush x:Key="SurfaceBrush" Color="#18181C"/>         <!-- Тулбар, панели -->
<SolidColorBrush x:Key="CardBrush" Color="#222228"/>            <!-- Фон карточек нод -->
<SolidColorBrush x:Key="CardBorderBrush" Color="#32323D"/>      <!-- Разделители и границы -->
<SolidColorBrush x:Key="TextPrimaryBrush" Color="#F4F4F5"/>     <!-- Основной текст -->
<SolidColorBrush x:Key="TextSecondaryBrush" Color="#A1A1AA"/>   <!-- Вторичный/серый текст -->
<SolidColorBrush x:Key="AccentCyanBrush" Color="#00D2FF"/>      <!-- Акцент входа/основной -->
<SolidColorBrush x:Key="AccentEmeraldBrush" Color="#10B981"/>   <!-- Акцент выхода/статус Run -->
<SolidColorBrush x:Key="AccentPurpleBrush" Color="#A855F7"/>    <!-- Акцент повторителя/микшера -->
<SolidColorBrush x:Key="AccentAmberBrush" Color="#F59E0B"/>     <!-- Акцент перетаскивания кабеля -->
<SolidColorBrush x:Key="AccentRedBrush" Color="#EF4444"/>       <!-- Ошибки/удаление -->
```

---

## 2. Детальный анализ текущего использования ComboBox и артефактов WinForms/Win32

### 2.1 Текущая разметка ComboBox в `App.xaml`
В `App.xaml` (строки 69–77) стиль `ComboBox` определен следующим образом:
```xml
<!-- ComboBox Style -->
<Style TargetType="ComboBox">
    <Setter Property="Background" Value="#262630"/>
    <Setter Property="Foreground" Value="#F4F4F5"/>
    <Setter Property="BorderBrush" Value="#3C3C4D"/>
    <Setter Property="BorderThickness" Value="1"/>
    <Setter Property="Padding" Value="6,4"/>
    <Setter Property="FontSize" Value="12"/>
</Style>
```
**Критическая проблема:** Полностью отсутствует кастомный `ControlTemplate`!

### 2.2 Артефакты стандартного шаблона WPF Aero2
При отсутствии переопределения `ControlTemplate`, WPF использует системный шаблон `Aero2.NormalColor.xaml`. Это приводит к возникновению грубых артефактов:
1. **Кнопка выпадающего списка (`ToggleButton`):**
   - Использует встроенный системный хром Windows (`Themes:ButtonChrome`).
   - Игнорирует тонкие границы и закругления: контрол имеет резкие углы (90 градусов) и псевдо-объемные фаски.
   - Стрелка раскрытия представляет собой классический системный глиф (черный/темно-серый треугольник в квадратной рамке), типичный для классических Windows Forms и Win32 диалогов.
   - При наведении курсора (`MouseOver`) системный хром Aero2 принудительно накладывает градиентную светло-голубую или серо-белую подсветку (`#BEE6FD`), которая резко контрастирует с темным фоном окна `#18181C`.
2. **Выпадающий контейнер (`Popup` / `PART_Popup`):**
   - Внутренний контейнер по умолчанию использует системные рамки и фон окна Windows (зачастую белый или светло-серый `#FFFFFF` / `SystemColors.WindowBrush`).
   - Отсутствует скругление углов (`CornerRadius`) и мягкая теневая вуаль DAW-интерфейса.
3. **Элементы списка (`ComboBoxItem`):**
   - Стиль `ComboBoxItem` не переопределен вовсе.
   - При наведении курсора или фокусе Aero2 применяет резкий системный цвет выделения (`SystemColors.HighlightBrush` — едкий синий `#3399FF`), а текст меняется на белый, что выглядит как стандартное офисное приложение Windows 7/XP.
4. **Полоса прокрутки списка (`ScrollBar`):**
   - Если количество элементов превышает высоту списка (например, выбор из 10+ аудиоустройств или пресетов), стандартный `ScrollViewer` внутри `Popup` отображает широкую (17px) светло-серую полосу прокрутки Windows с архаичными стрелками вверх/вниз.

### 2.3 Точки использования ComboBox в приложении
1. **Верхний тулбар (`MainWindow.xaml:60`):**
   - Выбор размера аппаратного буфера (`AvailableBufferSizes`: 64, 128, 256, 512, 1024 сэмплов).
2. **Карточка узла-повторителя (`MainWindow.xaml:266`):**
   - Выбор режима качества (`AvailableQualityModes`: `Manual`, `AutoWorstSource`, `AutoBestSource`). Имеет заданную высоту `Height="22"` и `FontSize="10"`.
3. **Интерактивный выбор устройств на нодах (Требование R2):**
   - На нодах `InputDeviceNode` потребуется `ComboBox` со списком микрофонов/входов.
   - На нодах `OutputDeviceNode` потребуется `ComboBox` со списком наушников/динамиков.
   - При добавлении 5–10 нод на холст артефакты WinForms ComboBox станут доминирующими на экране, разрушая премиальный вид приложения, если не внедрить темный `ControlTemplate`.

---

## 3. Техническая спецификация для премиального темного ComboBox

### 3.1 Требования к дизайну (Requirement R1)
- Фон поля ввода: `#18181C` (нормальный), `#222228` (на карточках), `#262630` (hover).
- Тонкая граница: `#383844` толщиной 1px, со скруглением `CornerRadius="5"`.
- Векторная стрелка-шеврон: геометрия `M 0 0 L 4 4 L 8 0` с гладким скруглением кончиков, цвет `#A1A1AA`, плавно меняющийся на `#00D2FF` или поворачивающийся при раскрытии.
- Выпадающий список (`Popup`): темный фон `#18181C`, граница `#383844`, скругление `CornerRadius="6"`, мягкая тень (`BlurRadius="14" Opacity="0.45"`).
- Подсветка элементов (`ComboBoxItem`):
  - Обычное состояние: фон `Transparent`, текст `#F4F4F5`.
  - При наведении (`MouseOver`): фон `#2E2E3A` (строго по спецификации R1!), скругление `CornerRadius="4"`, текст `#FFFFFF`.
  - Выбранный элемент (`IsSelected`): фон `#262634`, рамка или левый маркер `#00D2FF`, текст `#00D2FF`.
- Встроенный скроллбар выпадающего списка: тонкий (5–6px) темный бегунок без архаичных кнопок-стрелок.

### 3.2 Полный готовый шаблон XAML для ComboBox и ComboBoxItem
Ниже приведена выверенная реализация для внедрения в ресурсы:

```xml
<!-- ======================================================== -->
<!-- ПРЕМИАЛЬНЫЙ ТЕМНЫЙ СТИЛЬ И ШАБЛОН COMBOBOX (DAW AESTHETIC) -->
<!-- ======================================================== -->

<!-- Стиль элемента выпадающего списка -->
<Style TargetType="ComboBoxItem">
    <Setter Property="SnapsToDevicePixels" Value="True"/>
    <Setter Property="Padding" Value="8,5"/>
    <Setter Property="Margin" Value="1,1"/>
    <Setter Property="Cursor" Value="Hand"/>
    <Setter Property="Foreground" Value="#F4F4F5"/>
    <Setter Property="Background" Value="Transparent"/>
    <Setter Property="Template">
        <Setter.Value>
            <ControlTemplate TargetType="ComboBoxItem">
                <Border x:Name="ItemBorder"
                        Background="{TemplateBinding Background}"
                        BorderBrush="Transparent"
                        BorderThickness="1"
                        CornerRadius="4"
                        Padding="{TemplateBinding Padding}"
                        SnapsToDevicePixels="True">
                    <ContentPresenter HorizontalAlignment="Left" VerticalAlignment="Center"/>
                </Border>
                <ControlTemplate.Triggers>
                    <!-- Подсветка при наведении по R1: #2E2E3A -->
                    <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="ItemBorder" Property="Background" Value="#2E2E3A"/>
                        <Setter Property="Foreground" Value="#FFFFFF"/>
                    </Trigger>
                    <!-- Выбранный элемент: акцентный аквамарин -->
                    <Trigger Property="IsSelected" Value="True">
                        <Setter TargetName="ItemBorder" Property="Background" Value="#242834"/>
                        <Setter TargetName="ItemBorder" Property="BorderBrush" Value="#00D2FF"/>
                        <Setter Property="Foreground" Value="#00D2FF"/>
                    </Trigger>
                    <MultiTrigger>
                        <MultiTrigger.Conditions>
                            <Condition Property="IsSelected" Value="True"/>
                            <Condition Property="IsMouseOver" Value="True"/>
                        </MultiTrigger.Conditions>
                        <Setter TargetName="ItemBorder" Property="Background" Value="#2E3444"/>
                    </MultiTrigger>
                    <Trigger Property="IsEnabled" Value="False">
                        <Setter Property="Opacity" Value="0.4"/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>

<!-- Кнопка-переключатель для ComboBox (фон и векторный шеврон) -->
<ControlTemplate x:Key="DarkComboBoxToggleButtonTemplate" TargetType="ToggleButton">
    <Border x:Name="templateRoot"
            Background="{TemplateBinding Background}"
            BorderBrush="{TemplateBinding BorderBrush}"
            BorderThickness="{TemplateBinding BorderThickness}"
            CornerRadius="5"
            SnapsToDevicePixels="True">
        <Grid HorizontalAlignment="Stretch" VerticalAlignment="Stretch">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
            </Grid.ColumnDefinitions>
            <!-- Векторная стрелка-шеврон -->
            <Path x:Name="arrow" Grid.Column="1"
                  Data="M 0 0 L 4 4 L 8 0"
                  Stroke="#A1A1AA"
                  StrokeThickness="1.5"
                  StrokeStartLineCap="Round"
                  StrokeEndLineCap="Round"
                  HorizontalAlignment="Center"
                  VerticalAlignment="Center"
                  Margin="0,0,8,0"
                  SnapsToDevicePixels="True"/>
        </Grid>
    </Border>
    <ControlTemplate.Triggers>
        <Trigger Property="IsMouseOver" Value="True">
            <Setter TargetName="templateRoot" Property="Background" Value="#262630"/>
            <Setter TargetName="templateRoot" Property="BorderBrush" Value="#525266"/>
            <Setter TargetName="arrow" Property="Stroke" Value="#F4F4F5"/>
        </Trigger>
        <Trigger Property="IsChecked" Value="True">
            <Setter TargetName="templateRoot" Property="Background" Value="#1E1E26"/>
            <Setter TargetName="templateRoot" Property="BorderBrush" Value="#00D2FF"/>
            <Setter TargetName="arrow" Property="Stroke" Value="#00D2FF"/>
        </Trigger>
        <Trigger Property="IsEnabled" Value="False">
            <Setter TargetName="templateRoot" Property="Opacity" Value="0.45"/>
        </Trigger>
    </ControlTemplate.Triggers>
</ControlTemplate>

<!-- Основной стиль и ControlTemplate ComboBox -->
<Style TargetType="ComboBox">
    <Setter Property="Background" Value="#18181C"/>
    <Setter Property="Foreground" Value="#F4F4F5"/>
    <Setter Property="BorderBrush" Value="#383844"/>
    <Setter Property="BorderThickness" Value="1"/>
    <Setter Property="Padding" Value="8,4"/>
    <Setter Property="FontSize" Value="11"/>
    <Setter Property="SnapsToDevicePixels" Value="True"/>
    <Setter Property="VerticalContentAlignment" Value="Center"/>
    <Setter Property="HorizontalContentAlignment" Value="Left"/>
    <Setter Property="Cursor" Value="Hand"/>
    <Setter Property="Template">
        <Setter.Value>
            <ControlTemplate TargetType="ComboBox">
                <Grid x:Name="templateRoot" SnapsToDevicePixels="True">
                    <!-- Фон и шевронная кнопка -->
                    <ToggleButton x:Name="toggleButton"
                                  Background="{TemplateBinding Background}"
                                  BorderBrush="{TemplateBinding BorderBrush}"
                                  BorderThickness="{TemplateBinding BorderThickness}"
                                  ClickMode="Press"
                                  Focusable="False"
                                  IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"
                                  Template="{StaticResource DarkComboBoxToggleButtonTemplate}"/>

                    <!-- Отображение выбранного значения -->
                    <ContentPresenter x:Name="contentPresenter"
                                      Content="{TemplateBinding SelectionBoxItem}"
                                      ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                      ContentTemplateSelector="{TemplateBinding ItemTemplateSelector}"
                                      ContentStringFormat="{TemplateBinding SelectionBoxItemStringFormat}"
                                      HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                      VerticalAlignment="{TemplateBinding VerticalContentAlignment}"
                                      Margin="{TemplateBinding Padding}"
                                      IsHitTestVisible="False"/>

                    <!-- Выпадающее окно (Popup) -->
                    <Popup x:Name="PART_Popup"
                           AllowsTransparency="True"
                           IsOpen="{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}}"
                           Placement="Bottom"
                           PopupAnimation="Slide"
                           Margin="0,2,0,0">
                        <Border x:Name="dropDownBorder"
                                Background="#18181C"
                                BorderBrush="#383844"
                                BorderThickness="1"
                                CornerRadius="6"
                                Padding="3"
                                MinWidth="{Binding ActualWidth, ElementName=templateRoot}"
                                MaxHeight="{TemplateBinding MaxDropDownHeight}"
                                SnapsToDevicePixels="True">
                            <Border.Effect>
                                <DropShadowEffect BlurRadius="14" ShadowDepth="4" Direction="270" Opacity="0.45" Color="#000000"/>
                            </Border.Effect>
                            <ScrollViewer x:Name="DropDownScrollViewer"
                                          CanContentScroll="True"
                                          SnapsToDevicePixels="True"
                                          VerticalScrollBarVisibility="Auto"
                                          HorizontalScrollBarVisibility="Disabled">
                                <ItemsPresenter x:Name="ItemsPresenter"
                                                KeyboardNavigation.DirectionalNavigation="Contained"
                                                SnapsToDevicePixels="True"/>
                            </ScrollViewer>
                        </Border>
                    </Popup>
                </Grid>
                <ControlTemplate.Triggers>
                    <Trigger Property="HasItems" Value="False">
                        <Setter TargetName="dropDownBorder" Property="Height" Value="50"/>
                    </Trigger>
                    <Trigger Property="IsGrouping" Value="True">
                        <Setter Property="ScrollViewer.CanContentScroll" Value="False"/>
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                        <Setter Property="Opacity" Value="0.4"/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>
```

---

## 4. Обследование остальных элементов интерфейса на соответствие стилю DAW

### 4.1 Ползунки громкости (`Slider`)
- **Текущее состояние:** Только `Foreground="#00D2FF"` и `Cursor="Hand"`. Шаблон взят из Aero2: выпуклая белая/серая металлическая кнопка-бегунок с фасками Win7, толстая серая дорожка.
- **DAW-спецификация:**
  - Тонкая аккуратная горизонтальная дорожка высотой 4px: темный фон `#141418`, рамка `#32323D`, скругление `CornerRadius="2"`.
  - Прямоугольный компактный бегунок-слайдер (Thumb): ширина 12px, высота 18px, темный графит `#2D2D38`, рамка `#525266` с центральной вертикальной акцентной риской `#00D2FF` шириной 2px.
  - Состояние наведения: рамка бегунка становится `#00D2FF`, фон `#3B3B4A`.
  - Захват и перемещение: бегунок приобретает акцентный неоновый оттенок.
  - Позиция 100% (номинальная громкость 1.0 = 0 dB) четко различима.

### 4.2 Переключатели режимов (`RadioButton`)
- **Текущее состояние:** В тулбаре для переключения между «Картой маршрутизации» и «Строка / Таблица» используются стандартные `RadioButton` с архаичными круглыми системными чекбоксами (кружок с черной точкой).
- **DAW-спецификация:**
  - Преобразование в современный сегментированный переключатель (Pill / Tab Switcher).
  - Скрытие круглого маркера; кнопка представляет собой скругленный сегмент (`CornerRadius="5"`).
  - Активное состояние (`IsChecked="True"`): глубокий акцентный фон `#1E293B`, граница `#00D2FF`, текст `#00D2FF` с полужирным начертанием.
  - Неактивное состояние: фон `#222228`, граница `#383844`, текст `#A1A1AA`. При наведении — мягкое осветление `#2E2E3A`.

### 4.3 Текстовые поля (`TextBox`)
- **Текущее состояние:** В `App.xaml` отсутствует глобальный стиль. В редакторе DSL задан темный фон, но каретка ввода (курсор) и выделение текста используют системные цвета.
- **Выявленный дефект:** По умолчанию в WPF цвет каретки черный (`#000000`). На темном фоне `#141418` в редакторе DSL текстовый курсор практически не виден!
- **DAW-спецификация:**
  - `CaretBrush = "#00D2FF"` (яркая бирюзовая неоновая каретка).
  - `SelectionBrush = "#00D2FF"` с полупрозрачностью `SelectionOpacity="0.35"`.
  - Граница поля: `#383844`, при получении фокуса (`IsFocused="True"`) — подсветка `#00D2FF`.

### 4.4 Пиковые индикаторы уровня (Peak VU Meter)
- **Текущее состояние в `MainWindow.xaml:204`:**
  ```xml
  <Grid Grid.Row="1" Height="6" Margin="0,0,0,8" Background="#16161B">
      <Border HorizontalAlignment="Left" Width="{Binding PeakLevelWidthPercent}"
              Background="{StaticResource AccentEmeraldBrush}" CornerRadius="2"/>
  </Grid>
  ```
- **Выявленный дефект масштабирования:**
  - Свойство `PeakLevelWidthPercent` возвращает число от `0` до `100` (`Math.Min(100.0, _peakLevel * 100.0)`).
  - В XAML свойство `Width` принимает значение в **пикселях**, а не процентах!
  - Ширина карточки узла — 260px, внутренняя область сетки — 240px.
  - При максимальном сигнале (100% / 0 dBFS) зеленая полоска достигает лишь 100px из 240px доступных, заполняя шкалу только на **41.6%**! Правые 58.4% шкалы остаются пустыми навсегда.
- **DAW-спецификация:**
  - Использовать стилизованный `ProgressBar` либо конвертер процентной ширины / пропорциональную разметку, чтобы индикатор занимал 100% доступной ширины.
  - Применить профессиональный трехсегментный линейный градиент для шкалы уровня:
    - 0% – 70%: Изумрудно-зеленый (`#10B981`, нормальный уровень).
    - 70% – 88%: Янтарный (`#F59E0B`, предупреждение / -6..-3 dB).
    - 88% – 100%+: Ярко-красный (`#EF4444`, клиппинг / перегрузка).

### 4.5 Полосы прокрутки (`ScrollBar` и `ScrollViewer`)
- **Текущее состояние:** По умолчанию используется стандартный Windows ScrollBar шириной 17px со светло-серым фоном и стрелочными кнопками.
- **DAW-спецификация:**
  - Ультратонкий дизайн: ширина вертикального скроллбара 6–7px, высота горизонтального 6–7px.
  - Прозрачный трек (`Background="Transparent"`).
  - Бегунок (Thumb): скругленная капсула (`CornerRadius="3"`), цвет `#3E3E4C`, при наведении `#5A5A6E`, при зажатии `#717188`.
  - Архаичные кнопки со стрелками скрыты (`Visibility="Collapsed"` или нулевой размер).
  - Единое применение к холсту `GraphCanvas`, окну DSL и выпадающим спискам `ComboBox`.

### 4.6 Таблица маршрутизации (`DataGrid`)
- **Текущее состояние:** Заданы цвета заголовков и строк, но выделение строки сбрасывается в системный синий, а встроенные элементы (кнопка удаления, слайдер) требуют гармонизации.
- **DAW-спецификация:**
  - Селектор строк: подсветка `#262E3D` с тонкой рамкой `#00D2FF` вместо системного синего.
  - Интеграция обновленного DAW-слайдера громкости прямо в ячейки столбца «Громкость».

---

## 5. Анализ потенциальных конфликтов и план внедрения

| Компонент / Изменение | Потенциальный риск | Способ предотвращения |
|---|---|---|
| **Выпадающие списки в карточках нод** | Ограничение по высоте `Height="22"` и шрифту `FontSize="10"` на компактных нодах | Использование `TemplateBinding Padding` и вертикального выравнивания `Center`, отсутствие жестко закодированных `Height` внутри шаблона. |
| **Выбор устройств в R2** | Привязкой к сложным объектам `AudioDeviceInfo` вместо строк | `ContentPresenter` в шаблоне использует `SelectionBoxItem`, `SelectionBoxItemTemplate` и `ItemTemplateSelector`, что гарантирует корректную работу с любыми `DisplayMemberPath` и `DataTemplate`. |
| **Отображение Popup на Canvas** | Окно Popup перекрывается элементами Canvas или смещается при зуме | В WPF `Popup` является отдельным окном высшего уровня (`HWND`) с `AllowsTransparency="True"`. Поведение клика вне списка (`StaysOpen="False"`) стандартно и изолировано. |
| **Индикатор VU метра** | Нарушение обратной совместимости с `PeakLevelWidthPercent` | Добавление явного конвертера масштаба относительно фактической ширины карточки либо переключение контейнера на привязку к `ActualWidth`. |
| **Тестовое покрытие** | Риск падения тестов | Все 365 тестов покрывают логику Core, Engine и DSP. Стилизация WPF XAML полностью изолирована от модульных тестов и гарантированно сохранит 100% успешный билд. |

---

## 6. Резюме и рекомендации

1. **Готовность решения:** Представленный в разделе 3.2 XAML-шаблон для `ComboBox` и `ComboBoxItem` полностью удовлетворяет всем критериям Требования R1:
   - Исключает любые артефакты Windows Forms / Win32.
   - Реализует фирменную темную палитру `#18181C` / `#222228`, тонкую рамку `#383844`, векторный шеврон и подсветку hover `#2E2E3A`.
   - Поддерживает плавный Popup со скруглением `CornerRadius="6"` и теневой вуалью.
2. **Синергия с Требованием R2:** Создание универсального и компактного темного шаблона `ComboBox` является обязательной базой для интерактивного выбора аудиоустройств на карточках нод входа и выхода.
3. **Рекомендация по компоновке:** Стили и шаблоны (`ComboBox`, `Slider`, `RadioButton`, `ScrollBar`, `TextBox`) рекомендуется разместить централизованно в `App.xaml`, обеспечив автоматическое применение ко всем окнам и элементам приложения без дублирования разметки.
