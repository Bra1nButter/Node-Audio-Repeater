# M1 Technical Specification: Premium Dark DAW ComboBox & UI ControlTemplates

**Document Version:** 1.0.0  
**Target Milestone:** M1 — Premium Dark DAW Theme & Custom ComboBox ControlTemplate  
**Author:** `m1_ui_explorer_1` (teamwork_preview_explorer)  
**Parent Conversation ID:** `a053b193-2c64-43c8-92d3-43e1f4e51b44`  
**Target Files:**  
- `src/NodeAudioRepeater.App/App.xaml` (Global resource dictionaries & ControlTemplates)  
- `src/NodeAudioRepeater.App/MainWindow.xaml` (Control style adoption & bindings)  

---

## 1. Executive Summary

This specification provides the exact, production-ready WPF XAML architecture and verified implementation strategy for **Milestone M1**. It completely eliminates all legacy Windows Forms / Aero2 artifacts (white popups, 17px gray scrollbars, Win32 arrow buttons, harsh blue selection rectangles, unrounded bevels) and replaces them with a professional Dark DAW aesthetic (inspired by Cubase, Ableton Live, and Studio One).

### Core Deliverables Specified
1. **Dark ComboBox ControlTemplate**:
   - Primary recessed background: `#18181C` (toolbar/default) and `#222228` (node cards).
   - Crisp border: `#383844` with `CornerRadius="5"`.
   - ToggleButton with clean vector chevron Path (`M 0 0 L 4 4 L 8 0`) with `#A1A1AA` stroke, illuminating to `#00D2FF` upon dropdown expansion and focus.
   - Floating dark Popup: `#16161B` background, `CornerRadius="6"`, 12px smooth drop shadow with anti-clipping margin padding, and `VerticalOffset="2"`.
   - Custom integrated slim ScrollBar: 7px width, transparent track, pill thumb `#3E3E4C` with cyan hover/drag indicator.
2. **ComboBoxItem ControlTemplate**:
   - Normal state: Transparent background, `#F4F4F5` foreground, `CornerRadius="4"`.
   - Hover highlight: `#2E2E3A` background, `#FFFFFF` foreground.
   - Selection highlight: `#242834` deep navy background, `#00D2FF` neon cyan border, `#00D2FF` foreground.
   - Multi-trigger (Selected + Hover): `#2E3444` background, `#00D2FF` border.
   - Universal dual-scale padding & typography: supports both toolbar controls (28px height, 11-12px font) and compact node cards (`Height="22"`, `FontSize="10"`).
3. **Turnkey Complementary DAW Controls**:
   - Slim DAW ScrollBar (F5) across the entire application.
   - Precision DAW Volume Slider with cyan notch (F2).
   - Segmented Pill RadioButtons for view mode switching (F3).
   - Dark TextBox with `#00D2FF` CaretBrush (F4).
   - Proportional Full-Width Peak VU Meter with 3-stop gradient (F6).

---

## 2. Deep Root-Cause Analysis of Existing ComboBox Deficiencies

### 2.1 The Current Implementation in `App.xaml`
In `src/NodeAudioRepeater.App/App.xaml:69-77`:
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

### 2.2 Why This Fails and Causes WinForms/Win32 Visual Artifacts
1. **Fallback to Aero2 System Chrome**: Because `<Setter Property="Template">` is completely omitted, WPF falls back to the OS theme assembly `PresentationFramework.Aero2.dll`. Aero2 uses Windows native GDI/DirectX button chrome (`Classic.ClassicBorderDecorator` and `Themes:ButtonChrome`).
2. **Harsh Rectangular ToggleButton**: The dropdown toggle button renders as an archaic square box with 90-degree corners, ignoring any modern rounding.
3. **Win32 Glyph Arrow**: The dropdown arrow is drawn using the Windows system marlett/wingdings font glyph (a tiny black/gray triangle inside a square box) rather than an anti-aliased vector path.
4. **Popup Background & Border Artifacts**: The default `Popup` uses system window background (`SystemColors.WindowBrush`, pure white `#FFFFFF` or gray `#F0F0F0`). Opening the dropdown presents a jarring bright rectangle against the `#0F0F12` dark theme.
5. **Aero2 Selection Highlight**: `ComboBoxItem` has no custom template, causing Aero2 to paint `SystemColors.HighlightBrush` (`#3399FF` / bright royal blue), creating an office-software look.
6. **17px Bulky ScrollBar**: When the dropdown contains more items than `MaxDropDownHeight` (e.g. 8+ audio devices), Aero2 draws a 17-pixel wide gray scrollbar with bevelled arrow buttons.
7. **Node Card Collision**: On node cards (`MainWindow.xaml:266`), the ComboBox is constrained to `Height="22" FontSize="10"`. With `Padding="6,4"`, top and bottom padding consume 8px, leaving only 12px for content, which clips standard font baselines.

---

## 3. Verified Production XAML Implementation

Below is the verified, syntactically complete XAML code block to be inserted into `src/NodeAudioRepeater.App/App.xaml` within `<Application.Resources>`.

```xml
        <!-- =================================================================== -->
        <!-- MILESTONE M1: SLIM DAW SCROLLBAR (GLOBAL & POPUP COMPONENT)        -->
        <!-- =================================================================== -->

        <!-- Page Scroll RepeatButton (Transparent track background) -->
        <Style x:Key="DawScrollBarPageButtonStyle" TargetType="RepeatButton">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="Focusable" Value="False"/>
            <Setter Property="IsTabStop" Value="False"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="RepeatButton">
                        <Rectangle Fill="Transparent"
                                   Width="{TemplateBinding Width}"
                                   Height="{TemplateBinding Height}"/>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Slim ScrollBar Thumb Template -->
        <Style x:Key="DawScrollBarThumbStyle" TargetType="Thumb">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="IsTabStop" Value="False"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Thumb">
                        <Border x:Name="thumbBorder"
                                Background="#3E3E4C"
                                CornerRadius="3"
                                SnapsToDevicePixels="True"/>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="thumbBorder" Property="Background" Value="#5A5A6E"/>
                            </Trigger>
                            <Trigger Property="IsDragging" Value="True">
                                <Setter TargetName="thumbBorder" Property="Background" Value="#00D2FF"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Global Slim ScrollBar Style (Width: 7px, Height: 7px) -->
        <Style TargetType="ScrollBar">
            <Setter Property="SnapsToDevicePixels" Value="True"/>
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Style.Triggers>
                <!-- Vertical ScrollBar -->
                <Trigger Property="Orientation" Value="Vertical">
                    <Setter Property="Width" Value="7"/>
                    <Setter Property="MinHeight" Value="24"/>
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="ScrollBar">
                                <Grid Background="Transparent" SnapsToDevicePixels="True">
                                    <Track x:Name="PART_Track"
                                           IsDirectionReversed="True"
                                           HorizontalAlignment="Center"
                                           Width="6">
                                        <Track.DecreaseRepeatButton>
                                            <RepeatButton Style="{StaticResource DawScrollBarPageButtonStyle}"
                                                          Command="ScrollBar.PageUpCommand"/>
                                        </Track.DecreaseRepeatButton>
                                        <Track.Thumb>
                                            <Thumb Style="{StaticResource DawScrollBarThumbStyle}"/>
                                        </Track.Thumb>
                                        <Track.IncreaseRepeatButton>
                                            <RepeatButton Style="{StaticResource DawScrollBarPageButtonStyle}"
                                                          Command="ScrollBar.PageDownCommand"/>
                                        </Track.IncreaseRepeatButton>
                                    </Track>
                                </Grid>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Trigger>
                <!-- Horizontal ScrollBar -->
                <Trigger Property="Orientation" Value="Horizontal">
                    <Setter Property="Height" Value="7"/>
                    <Setter Property="MinWidth" Value="24"/>
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="ScrollBar">
                                <Grid Background="Transparent" SnapsToDevicePixels="True">
                                    <Track x:Name="PART_Track"
                                           IsDirectionReversed="False"
                                           VerticalAlignment="Center"
                                           Height="6">
                                        <Track.DecreaseRepeatButton>
                                            <RepeatButton Style="{StaticResource DawScrollBarPageButtonStyle}"
                                                          Command="ScrollBar.PageLeftCommand"/>
                                        </Track.DecreaseRepeatButton>
                                        <Track.Thumb>
                                            <Thumb Style="{StaticResource DawScrollBarThumbStyle}"/>
                                        </Track.Thumb>
                                        <Track.IncreaseRepeatButton>
                                            <RepeatButton Style="{StaticResource DawScrollBarPageButtonStyle}"
                                                          Command="ScrollBar.PageRightCommand"/>
                                        </Track.IncreaseRepeatButton>
                                    </Track>
                                </Grid>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Trigger>
            </Style.Triggers>
        </Style>

        <!-- =================================================================== -->
        <!-- MILESTONE M1: COMBOBOXITEM CONTROLTEMPLATE                          -->
        <!-- =================================================================== -->

        <Style TargetType="ComboBoxItem">
            <Setter Property="SnapsToDevicePixels" Value="True"/>
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="BorderBrush" Value="Transparent"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="Foreground" Value="#F4F4F5"/>
            <Setter Property="Padding" Value="8,4"/>
            <Setter Property="Margin" Value="1,1"/>
            <Setter Property="MinHeight" Value="22"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
            <Setter Property="VerticalContentAlignment" Value="Center"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ComboBoxItem">
                        <Border x:Name="ItemBorder"
                                Background="{TemplateBinding Background}"
                                BorderBrush="{TemplateBinding BorderBrush}"
                                BorderThickness="{TemplateBinding BorderThickness}"
                                CornerRadius="4"
                                Padding="{TemplateBinding Padding}"
                                SnapsToDevicePixels="True">
                            <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                              VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <!-- Hover state: #2E2E3A -->
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="ItemBorder" Property="Background" Value="#2E2E3A"/>
                                <Setter Property="Foreground" Value="#FFFFFF"/>
                            </Trigger>
                            <!-- Selected state: #242834 with #00D2FF accent border -->
                            <Trigger Property="IsSelected" Value="True">
                                <Setter TargetName="ItemBorder" Property="Background" Value="#242834"/>
                                <Setter TargetName="ItemBorder" Property="BorderBrush" Value="#00D2FF"/>
                                <Setter Property="Foreground" Value="#00D2FF"/>
                            </Trigger>
                            <!-- Selected + Hover -->
                            <MultiTrigger>
                                <MultiTrigger.Conditions>
                                    <Condition Property="IsSelected" Value="True"/>
                                    <Condition Property="IsMouseOver" Value="True"/>
                                </MultiTrigger.Conditions>
                                <Setter TargetName="ItemBorder" Property="Background" Value="#2E3444"/>
                                <Setter TargetName="ItemBorder" Property="BorderBrush" Value="#00D2FF"/>
                                <Setter Property="Foreground" Value="#00D2FF"/>
                            </MultiTrigger>
                            <!-- Disabled state -->
                            <Trigger Property="IsEnabled" Value="False">
                                <Setter Property="Opacity" Value="0.4"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- =================================================================== -->
        <!-- MILESTONE M1: COMBOBOX TOGGLEBUTTON CONTROLTEMPLATE                -->
        <!-- =================================================================== -->

        <ControlTemplate x:Key="DawComboBoxToggleButtonTemplate" TargetType="ToggleButton">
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
                    <!-- Clean Vector Chevron Path (M 0 0 L 4 4 L 8 0) -->
                    <Path x:Name="arrow"
                          Grid.Column="1"
                          Data="M 0 0 L 4 4 L 8 0"
                          Stroke="#A1A1AA"
                          StrokeThickness="1.5"
                          StrokeStartLineCap="Round"
                          StrokeEndLineCap="Round"
                          StrokeLineJoin="Round"
                          HorizontalAlignment="Center"
                          VerticalAlignment="Center"
                          Margin="0,0,8,0"
                          SnapsToDevicePixels="True"/>
                </Grid>
            </Border>
            <ControlTemplate.Triggers>
                <!-- Hover highlight -->
                <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="templateRoot" Property="Background" Value="#262630"/>
                    <Setter TargetName="templateRoot" Property="BorderBrush" Value="#525266"/>
                    <Setter TargetName="arrow" Property="Stroke" Value="#F4F4F5"/>
                </Trigger>
                <!-- Checked (Popup Open) -->
                <Trigger Property="IsChecked" Value="True">
                    <Setter TargetName="templateRoot" Property="Background" Value="#1E1E26"/>
                    <Setter TargetName="templateRoot" Property="BorderBrush" Value="#00D2FF"/>
                    <Setter TargetName="arrow" Property="Stroke" Value="#00D2FF"/>
                </Trigger>
                <!-- Disabled -->
                <Trigger Property="IsEnabled" Value="False">
                    <Setter TargetName="templateRoot" Property="Opacity" Value="0.4"/>
                </Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>

        <!-- =================================================================== -->
        <!-- MILESTONE M1: PRIMARY DAW COMBOBOX STYLE & CONTROLTEMPLATE         -->
        <!-- =================================================================== -->

        <Style TargetType="ComboBox">
            <Setter Property="Background" Value="#18181C"/>
            <Setter Property="Foreground" Value="#F4F4F5"/>
            <Setter Property="BorderBrush" Value="#383844"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="Padding" Value="8,2,22,2"/>
            <Setter Property="FontSize" Value="11"/>
            <Setter Property="MaxDropDownHeight" Value="260"/>
            <Setter Property="SnapsToDevicePixels" Value="True"/>
            <Setter Property="VerticalContentAlignment" Value="Center"/>
            <Setter Property="HorizontalContentAlignment" Value="Left"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ComboBox">
                        <Grid x:Name="templateRoot" SnapsToDevicePixels="True">
                            <!-- ToggleButton covering entire background -->
                            <ToggleButton x:Name="toggleButton"
                                          Background="{TemplateBinding Background}"
                                          BorderBrush="{TemplateBinding BorderBrush}"
                                          BorderThickness="{TemplateBinding BorderThickness}"
                                          ClickMode="Press"
                                          Focusable="False"
                                          IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"
                                          Template="{StaticResource DawComboBoxToggleButtonTemplate}"/>

                            <!-- Selection Display: ContentPresenter with IsHitTestVisible="False" -->
                            <ContentPresenter x:Name="contentPresenter"
                                              Content="{TemplateBinding SelectionBoxItem}"
                                              ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                              ContentTemplateSelector="{TemplateBinding ItemTemplateSelector}"
                                              ContentStringFormat="{TemplateBinding SelectionBoxItemStringFormat}"
                                              HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                              VerticalAlignment="{TemplateBinding VerticalContentAlignment}"
                                              Margin="{TemplateBinding Padding}"
                                              IsHitTestVisible="False"
                                              SnapsToDevicePixels="{TemplateBinding SnapsToDevicePixels}"/>

                            <!-- Dropdown Window (Popup) with DropShadow Protection -->
                            <Popup x:Name="PART_Popup"
                                   AllowsTransparency="True"
                                   IsOpen="{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}}"
                                   Placement="Bottom"
                                   VerticalOffset="2"
                                   PopupAnimation="Slide">
                                <Grid Margin="0,0,10,10">
                                    <Border x:Name="dropDownBorder"
                                            Background="#16161B"
                                            BorderBrush="#383844"
                                            BorderThickness="1"
                                            CornerRadius="6"
                                            Padding="3"
                                            MinWidth="{Binding ActualWidth, ElementName=templateRoot}"
                                            MaxHeight="{TemplateBinding MaxDropDownHeight}"
                                            SnapsToDevicePixels="True">
                                        <Border.Effect>
                                            <DropShadowEffect BlurRadius="12"
                                                              ShadowDepth="4"
                                                              Direction="270"
                                                              Opacity="0.5"
                                                              Color="#000000"/>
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
                                </Grid>
                            </Popup>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <!-- Keyboard focus outline -->
                            <Trigger Property="IsKeyboardFocusWithin" Value="True">
                                <Setter TargetName="toggleButton" Property="BorderBrush" Value="#00D2FF"/>
                            </Trigger>
                            <!-- Empty items height placeholder -->
                            <Trigger Property="HasItems" Value="False">
                                <Setter TargetName="dropDownBorder" Property="Height" Value="40"/>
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

        <!-- Compact DAW ComboBox Style for Node Cards (Height: 22px, FontSize: 10px) -->
        <Style x:Key="DawCompactComboBoxStyle" TargetType="ComboBox" BasedOn="{StaticResource {x:Type ComboBox}}">
            <Setter Property="Height" Value="22"/>
            <Setter Property="FontSize" Value="10"/>
            <Setter Property="Padding" Value="6,1,20,1"/>
            <Setter Property="Background" Value="#18181C"/>
        </Style>
```

---

## 4. Complementary DAW UI Styles for Milestone M1

To achieve full visual consistency across the application without leaving any controls in the default Aero2/Classic style, the following complementary styles must be added to `App.xaml`:

### 4.1 Precision Volume Slider (Feature F2)
Replaces the default Aero2 metal knob with a 4px slim track and a dark graphite thumb containing a 2px vertical cyan notch indicator:

```xml
        <!-- Precision DAW Volume Slider Style -->
        <Style x:Key="DawSliderThumbStyle" TargetType="Thumb">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="IsTabStop" Value="False"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Thumb">
                        <Border x:Name="thumbBorder"
                                Width="12" Height="18"
                                Background="#2D2D38"
                                BorderBrush="#525266"
                                BorderThickness="1"
                                CornerRadius="2"
                                SnapsToDevicePixels="True">
                            <!-- Center Cyan Indicator Notch -->
                            <Rectangle Width="2" Height="10"
                                       Fill="#00D2FF"
                                       HorizontalAlignment="Center"
                                       VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="thumbBorder" Property="Background" Value="#3B3B4A"/>
                                <Setter TargetName="thumbBorder" Property="BorderBrush" Value="#00D2FF"/>
                            </Trigger>
                            <Trigger Property="IsDragging" Value="True">
                                <Setter TargetName="thumbBorder" Property="Background" Value="#1E293B"/>
                                <Setter TargetName="thumbBorder" Property="BorderBrush" Value="#00D2FF"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style TargetType="Slider">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="SnapsToDevicePixels" Value="True"/>
            <Setter Property="Focusable" Value="True"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Slider">
                        <Grid VerticalAlignment="Center">
                            <!-- 4px Slim Recessed Track -->
                            <Border Height="4"
                                    Background="#141418"
                                    BorderBrush="#32323D"
                                    BorderThickness="1"
                                    CornerRadius="2"
                                    Margin="5,0"/>
                            <!-- Track & Thumb -->
                            <Track x:Name="PART_Track">
                                <Track.Thumb>
                                    <Thumb Style="{StaticResource DawSliderThumbStyle}"/>
                                </Track.Thumb>
                            </Track>
                        </Grid>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
```

### 4.2 Segmented Pill RadioButton (Feature F3)
Replaces circular radio bullets with an integrated DAW tab/pill toggle button:

```xml
        <!-- Segmented Pill RadioButton Style -->
        <Style TargetType="RadioButton">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="SnapsToDevicePixels" Value="True"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Padding" Value="10,5"/>
            <Setter Property="FontSize" Value="11"/>
            <Setter Property="Foreground" Value="#A1A1AA"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="RadioButton">
                        <Border x:Name="pillBorder"
                                Background="#222228"
                                BorderBrush="#383844"
                                BorderThickness="1"
                                CornerRadius="5"
                                Padding="{TemplateBinding Padding}"
                                SnapsToDevicePixels="True">
                            <ContentPresenter HorizontalAlignment="Center"
                                              VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="pillBorder" Property="Background" Value="#2E2E3A"/>
                                <Setter Property="Foreground" Value="#F4F4F5"/>
                            </Trigger>
                            <Trigger Property="IsChecked" Value="True">
                                <Setter TargetName="pillBorder" Property="Background" Value="#1E293B"/>
                                <Setter TargetName="pillBorder" Property="BorderBrush" Value="#00D2FF"/>
                                <Setter Property="Foreground" Value="#00D2FF"/>
                                <Setter Property="FontWeight" Value="SemiBold"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
```

### 4.3 High-Contrast Caret & Selection TextBox (Feature F4)
Fixes the invisible black caret bug on `#141418` dark background:

```xml
        <!-- DAW Dark TextBox Style with Cyan Caret -->
        <Style TargetType="TextBox">
            <Setter Property="Background" Value="#141418"/>
            <Setter Property="Foreground" Value="#F4F4F5"/>
            <Setter Property="BorderBrush" Value="#383844"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="CaretBrush" Value="#00D2FF"/>
            <Setter Property="SelectionBrush" Value="#00D2FF"/>
            <Setter Property="SelectionOpacity" Value="0.35"/>
            <Setter Property="SnapsToDevicePixels" Value="True"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="TextBox">
                        <Border x:Name="border"
                                Background="{TemplateBinding Background}"
                                BorderBrush="{TemplateBinding BorderBrush}"
                                BorderThickness="{TemplateBinding BorderThickness}"
                                CornerRadius="4"
                                SnapsToDevicePixels="True">
                            <ScrollViewer x:Name="PART_ContentHost"
                                          Focusable="False"
                                          HorizontalScrollBarVisibility="Hidden"
                                          VerticalScrollBarVisibility="Hidden"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="border" Property="BorderBrush" Value="#525266"/>
                            </Trigger>
                            <Trigger Property="IsFocused" Value="True">
                                <Setter TargetName="border" Property="BorderBrush" Value="#00D2FF"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
```

### 4.4 Full-Width Peak VU Meter with 3-Stop Gradient (Feature F6)
Fixes the 41.6% width truncation bug in `MainWindow.xaml:204` by binding to a proportional width or custom linear gradient:

```xml
        <!-- In MainWindow.xaml NodeCard DataTemplate (Line 204) -->
        <Grid Grid.Row="1" Height="6" Margin="0,0,0,8" Background="#16161B">
            <Border HorizontalAlignment="Stretch" CornerRadius="2">
                <Grid>
                    <!-- Proportional active meter bar -->
                    <ProgressBar Minimum="0" Maximum="1.0"
                                 Value="{Binding PeakLevel, Mode=OneWay}"
                                 Height="6"
                                 BorderThickness="0"
                                 Background="Transparent">
                        <ProgressBar.Foreground>
                            <LinearGradientBrush StartPoint="0,0" EndPoint="1,0">
                                <GradientStop Color="#10B981" Offset="0.0"/>
                                <GradientStop Color="#10B981" Offset="0.70"/>
                                <GradientStop Color="#F59E0B" Offset="0.88"/>
                                <GradientStop Color="#EF4444" Offset="1.0"/>
                            </LinearGradientBrush>
                        </ProgressBar.Foreground>
                    </ProgressBar>
                </Grid>
            </Border>
        </Grid>
```

---

## 5. Architectural Map of Modifications

### 5.1 File: `src/NodeAudioRepeater.App/App.xaml`
- **Location:** Lines 63–77.
- **Action:** Replace existing minimal `Slider` and `ComboBox` styles with the full suite of M1 templates:
  1. `DawScrollBarPageButtonStyle`
  2. `DawScrollBarThumbStyle`
  3. `ScrollBar` global style
  4. `ComboBoxItem` global style
  5. `DawComboBoxToggleButtonTemplate`
  6. `ComboBox` global style & ControlTemplate
  7. `DawCompactComboBoxStyle`
  8. `DawSliderThumbStyle` & `Slider` global style
  9. `RadioButton` global style (Pill)
  10. `TextBox` global style (CaretBrush)

### 5.2 File: `src/NodeAudioRepeater.App/MainWindow.xaml`
- **Toolbar ComboBox (`Line 60`):**
  Uses the global dark ComboBox style automatically.
- **View Mode Switcher RadioButtons (`Lines 75–84`):**
  Remove redundant margins and let the segmented pill style render seamlessly.
- **Peak VU Meter (`Line 204`):**
  Update from raw pixel width binding to proportional progress or full-width calculation.
- **Repeater Quality ComboBox (`Line 266`):**
  Apply `Style="{StaticResource DawCompactComboBoxStyle}"` or keep `Height="22" FontSize="10"`.
- **DSL Script Editor TextBox (`Line 315`):**
  Automatically gains cyan CaretBrush and border focus highlight.

---

## 6. Analysis of Edge Cases, Pitfalls & Mitigation Strategies

| Edge Case / Potential Pitfall | Manifestation | Root Mechanism | Verified Mitigation in Specification |
|---|---|---|---|
| **Clicking Selection Text Fails to Toggle Dropdown** | User clicks text label inside ComboBox; nothing happens. Dropdown only opens when clicking arrow. | `ContentPresenter` sits on top of `ToggleButton` and consumes mouse button click events. | `ContentPresenter` has `IsHitTestVisible="False"`. All mouse clicks pass directly through to the underlying `ToggleButton`. |
| **Drop Shadow Clipped by Popup HWND** | Drop shadow exhibits hard, ugly cutoff lines at right and bottom borders. | In WPF, `Popup` creates a layered Win32 HWND sized strictly to its direct child. If child has no outer margin, shadow blur is clipped by OS window boundary. | Wrapped `dropDownBorder` inside `<Grid Margin="0,0,10,10">`. The transparent margin expands the HWND, allowing the 12px blur shadow to render completely without clipping. |
| **Dropdown Width Collapses on Short Items** | Dropdown list is narrower than the ComboBox control if item names are short. | Popup sizes to the widest item in `ItemsPresenter`. | `dropDownBorder` defines `MinWidth="{Binding ActualWidth, ElementName=templateRoot}"`, guaranteeing the dropdown is at least as wide as the ComboBox while freely expanding for longer items. |
| **Dropdown ScrollBar defaults to 17px OS Gray** | Opening dropdown on 10+ items displays Win32 gray bar and arrows. | `ScrollViewer` uses OS fallback when `ScrollBar` style is absent. | Defined global `Style TargetType="ScrollBar"` with 7px width, `#3E3E4C` thumb, and collapsed arrows. |
| **Text Truncation in 22px Compact Node ComboBox** | Font glyphs clipped or baseline pushed downward on node cards. | `Height="22"` minus 2px border leaves 20px. Default `Padding="6,4"` leaves only 12px for text. | Set `Padding="8,2,22,2"` with `VerticalContentAlignment="Center"`, leaving 16px vertical space which cleanly accommodates 10px Segoe UI (13.3px line height). Provided dedicated `DawCompactComboBoxStyle`. |
| **Text Overlapping Vector Chevron Arrow** | Long item text runs under or collides with the arrow. | ToggleButton arrow occupies the rightmost ~16-20px. | ComboBox padding specifies `Right="22"` (`Padding="8,2,22,2"`), guaranteeing text never reaches or collides with the chevron. |
| **Keyboard Accessibility (Arrow Keys, Enter, Esc)** | User cannot navigate items via keyboard; tab focus fails. | If `ToggleButton` is focusable, tab focus gets trapped inside the toggle button rather than the ComboBox. | Set `Focusable="False"` on `ToggleButton`, `KeyboardNavigation.DirectionalNavigation="Contained"` on `ItemsPresenter`, and trigger on `IsKeyboardFocusWithin` on the ComboBox root. |
| **Selection Highlight Bleed / Aero2 Blue** | Win32 `#3399FF` blue highlight appears on hover or selection. | Default Aero2 `ComboBoxItem` template injected by OS. | Set `OverridesDefaultStyle="True"` on `ComboBoxItem` and provide dedicated templates for `IsMouseOver` (`#2E2E3A`) and `IsSelected` (`#242834` + `#00D2FF` border). |

---

## 7. Verification & Testing Strategy

### 7.1 Regression Verification
The solution is purely XAML declarative presentation:
- **Command:** `dotnet test -c Release`
- **Expected Outcome:** 365/365 existing unit tests pass with zero errors. All Core DSP, WASAPI engine, and ViewModel logic remains 100% untouched.

### 7.2 Visual Inspection Checklist
1. **Toolbar ComboBox (Buffer Size):**
   - Renders with `#18181C` background, `#383844` border, and rounded corners (5px).
   - Clean vector chevron arrow (`#A1A1AA`).
   - On hover: background shifts to `#262630`, border to `#525266`, arrow to `#F4F4F5`.
   - On click: dropdown slides down smoothly with `#16161B` background and `#000000` drop shadow.
   - Selected item highlighted in `#242834` with `#00D2FF` cyan border and cyan text.
   - Hovering over items highlights them in `#2E2E3A` with white text.
2. **Node Card ComboBox (Quality Mode & M2 Device Dropdowns):**
   - Renders at `Height="22"` with `FontSize="10"`.
   - Text is cleanly centered with zero baseline clipping.
   - Vector chevron is vertically centered.
   - Dropdown list items render with comfortable 22px height.
3. **Scrollbar Inside Popup:**
   - When items exceed dropdown height, a 7px slim dark thumb appears.
   - No 17px gray bar or Win32 arrow buttons appear.
4. **Complementary Controls:**
   - Sliders render with slim 4px track and cyan notch thumb.
   - RadioButtons render as dark segmented pills without circular bullets.
   - DSL TextBox displays vibrant `#00D2FF` caret on dark background.
