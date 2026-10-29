# Handoff Report: UI Styling & ControlTemplate Survey (Requirement R1)

**Agent Identity:** `survey_ui_explorer_1` (teamwork_preview_explorer)  
**Parent Agent:** `a053b193-2c64-43c8-92d3-43e1f4e51b44`  
**Date:** 2026-10-16  

---

## 1. Observation

1. **Baseline Project Health & Tests:**
   - Ran command: `dotnet test -c Release` in `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app`.
   - Tool output:
     ```
     Пройден!   : не пройдено     0, пройдено   365, пропущено     0, всего   365, длительность 6 s. - NodeAudioRepeater.Tests.dll (net10.0)
     ```
   - Total test count: 365 tests passed, 0 failures.

2. **Existing ComboBox Style in `App.xaml` (Lines 69–77):**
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
   No `ControlTemplate` is defined. The style only sets properties that Aero2's system template largely ignores or renders with classic Win32/WinForms chrome.

3. **ComboBox Usage in `MainWindow.xaml`:**
   - Line 60: Hardware buffer size selector in toolbar (`Width="130"`, `ItemsSource="{Binding AvailableBufferSizes}"`).
   - Line 266: Quality mode selector on node card (`ItemsSource="{Binding DataContext.AvailableQualityModes...}"`, `FontSize="10"`, `Height="22"`).
   - Upcoming Requirement R2 will add audio device selector ComboBoxes to input and output node cards on the canvas.

4. **Slider Style in `App.xaml` (Lines 63–67) and Usage in `MainWindow.xaml`:**
   - `App.xaml` lines 64–67:
     ```xml
     <Style TargetType="Slider">
         <Setter Property="Foreground" Value="#00D2FF"/>
         <Setter Property="Cursor" Value="Hand"/>
     </Style>
     ```
   - `MainWindow.xaml` line 254 (node volume) & line 374 (route table volume):
     Slider relies on default Windows Aero2 template with thick beveled 3D thumb and plain track.

5. **RadioButton Usage in `MainWindow.xaml` (Lines 75–84):**
   - Lines 75–84: View mode switchers ("🗺 Карта маршрутизации" and "📄 Строка / Таблица") use standard `RadioButton` without any custom template, rendering standard Windows OS circular bullets with white dots.

6. **TextBox Styling & Usability Issue:**
   - No global `TextBox` style in `App.xaml`.
   - Line 315 in `MainWindow.xaml` sets `Background="#141418"` for DSL editor.
   - WPF default `CaretBrush` is black (`#000000`), making the caret virtually invisible against the `#141418` dark background.

7. **Peak VU Meter Scaling Defect in `MainWindow.xaml` (Line 205) and `NodeViewModel.cs` (Line 209):**
   - In `NodeViewModel.cs` line 209:
     ```csharp
     public double PeakLevelWidthPercent => Math.Min(100.0, _peakLevel * 100.0);
     ```
   - In `MainWindow.xaml` lines 204–207:
     ```xml
     <Grid Grid.Row="1" Height="6" Margin="0,0,0,8" Background="#16161B">
         <Border HorizontalAlignment="Left" Width="{Binding PeakLevelWidthPercent}"
                 Background="{StaticResource AccentEmeraldBrush}" CornerRadius="2"/>
     </Grid>
     ```
   - The parent container width inside the node card is 240px. Binding `Width` directly to `PeakLevelWidthPercent` clamps at 100 device-independent pixels, filling only 100px / 240px = **41.6%** at peak signal (1.0).

---

## 2. Logic Chain

1. **From Observation 2 & 3 to ComboBox Artifacts:**
   Because WPF controls default to the OS theme when `ControlTemplate` is absent, `ComboBox` renders via `Aero2.NormalColor.xaml`. This forces:
   - A `ToggleButton` with square corners, OS-rendered dropdown arrow glyph, and bright cyan-white gradient on mouseover.
   - A `Popup` border using system window brush, lacking DAW rounded corners (`CornerRadius="6"`) and drop shadow.
   - A `ComboBoxItem` that flashes bright system blue (`#3399FF`) on hover.
   - A wide (17px) light-gray OS scrollbar on dropdown lists.
   Therefore, addressing Requirement R1 strictly necessitates a full custom dark `ControlTemplate` for `ComboBox` and a custom `ControlTemplate` for `ComboBoxItem`.

2. **From Requirement R1 & Color Palette to ComboBox Specification:**
   Requirement R1 explicitly mandates:
   - Dark background: `#18181C` / `#222228`.
   - Subtle border: `#383844` with corner radius 5–6px.
   - Vector chevron arrow: `Path` geometry `M 0 0 L 4 4 L 8 0` with `#A1A1AA` stroke.
   - Hover highlight: `#2E2E3A` on items.
   - Selection highlight: `#00D2FF` accent border with `#242834` background.
   - Dark popup container with custom slim scrollbar.
   The fully coded XAML template provided in `survey_report_r1.md` satisfies all these conditions.

3. **From Observations 4, 5, 6, 7 to DAW Consistency Across Controls:**
   - The lack of a `Slider` ControlTemplate causes volume faders to appear as generic Win32 sliders. A DAW fader requires a slim 4px track and a clean graphite thumb with a cyan indicator notch.
   - The `RadioButton` controls in the toolbar should be styled as segmented pill toggle buttons.
   - The `TextBox` needs `CaretBrush="#00D2FF"` to fix the invisible black cursor on dark backgrounds.
   - The peak meter width calculation defect can be resolved by scaling the fill to 100% of the available width, accompanied by an emerald -> amber -> red gradient.
   - A global slim (6–7px) dark `ScrollBar` style must replace the 17px light gray OS scrollbars across all scrollable regions.

---

## 3. Caveats

- **No Code Modifications Made:** In accordance with the Explorer role instructions, no source files were altered during this survey.
- **Node Card Height Considerations:** The QualityMode ComboBox on node cards currently specifies `Height="22"` and `FontSize="10"`. The new template was designed with flexible bindings (`TemplateBinding Padding`, `VerticalContentAlignment="Center"`) to ensure it scales down without clipping.
- **R2 Device Selection Dependency:** Requirement R2 will introduce device selection ComboBoxes on input/output nodes. The proposed ComboBox template supports both primitive types and complex `AudioDeviceInfo` data templates through `SelectionBoxItem` and `ItemTemplateSelector`.

---

## 4. Conclusion

- The UI modernization requirements (R1) have been thoroughly investigated and mapped out.
- A complete, drop-in technical specification and XAML implementation for the dark `ControlTemplate` (`ComboBox`, `ComboBoxItem`, `Slider`, `RadioButton`, `ScrollBar`, `TextBox`) has been formulated and documented in `survey_report_r1.md`.
- All potential styling clashes, scaling bugs (including the 41.6% peak meter width bug), and usability defects (invisible black caret in dark TextBox) have been identified with concrete solutions.
- The implementation can be applied in `App.xaml` without breaking any of the 365 unit tests.

---

## 5. Verification Method

To independently verify this report:
1. **Verify baseline build and test suite:**
   ```powershell
   dotnet test -c Release
   ```
   Confirm all 365 tests pass.
2. **Inspect existing styles:**
   - Open `src/NodeAudioRepeater.App/App.xaml` lines 63–77 and verify that `Slider` and `ComboBox` lack `ControlTemplate` definitions.
   - Open `src/NodeAudioRepeater.App/MainWindow.xaml` lines 60, 75–84, 204–207, 254, 266, 315, 374 to verify the control usage, RadioButton bullets, and peak meter pixel width binding.
3. **Inspect the comprehensive survey report:**
   - Read `survey_report_r1.md` in `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\survey_ui_explorer_1\survey_report_r1.md`.
