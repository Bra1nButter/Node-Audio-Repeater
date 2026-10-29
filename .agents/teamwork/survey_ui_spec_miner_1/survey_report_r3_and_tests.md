# Technical Survey Report: R3 (Responsive Layout & Canvas Navigation) and Test Suite Architecture

**Date**: 2026-10-16  
**Author**: Specification Miner (`survey_ui_spec_miner_1`)  
**Scope**: Requirement R3 (Responsive Layout, Canvas Zoom & Pan, GridSplitter Protections) & Test Suite Analysis for R1, R2, R3  
**Integrity Mode**: Development / Read-Only Inspection  

---

## 1. Executive Summary

This report establishes the authoritative technical specification for **Requirement R3 (Responsive Layout & Canvas Navigation)** and the **automated test architecture** for the Node Audio Repeater WPF desktop application (.NET 10).

### Key Architectural Findings:
1. **Toolbar Truncation Vulnerability**: The current `MainWindow.xaml` top toolbar uses a rigid 6-column `Grid` requiring at least **1652 px** of horizontal width. In any window resolution below ~1650 px (including the default `1280x820` and the minimum `900x600`), the right-hand columns containing view switchers, node creation buttons, and preset actions get pushed completely off-screen with no scroll or wrap capability.
2. **Missing Canvas Transformation Matrix**: `GraphCanvas` currently resides inside a static `ScrollViewer` at a fixed size of `2600x2000 px` with **no `RenderTransform`**, no mouse wheel zoom handling, and no drag-to-pan support. The coordinate mapping for node dragging and wire drawing relies strictly on unscaled pixel positions.
3. **GridSplitter Collapse Vulnerability**: In the dual-view string/tabular view, neither Column 0 (DSL Editor) nor Column 2 (Route Table) specifies a `MinWidth`. Dragging the `GridSplitter` currently permits either view to collapse to `Width = 0`, permanently locking the UI until restarted.
4. **Existing Test Suite Baseline**: `tests/NodeAudioRepeater.Tests` currently contains **365 tests** across 4 tiers (Tier 1 Features, Tier 2 Boundaries/Stress, Tier 3 Pairwise, Tier 4 Scenarios). All 365 tests pass in ~6 seconds via `dotnet test -c Release`. Only 8 tests currently verify UI viewmodels, and zero tests currently verify visual styling, zoom/pan mathematics, device switching on nodes, or splitter protections.

---

## 2. Features Discovered

| # | Category | Feature | Description | Inputs | Outputs | Error Behavior | Discovered Via |
|---|----------|---------|-------------|--------|---------|----------------|----------------|
| 1 | R3 Layout | Responsive Toolbar Wrapping | Replaces rigid 6-column Grid with `WrapPanel` or flexible flow grouping to eliminate control truncation from 900x600 to 4K | Window resize event, width changes (900px to 3840px+) | Wrapped clusters of controls on 1 to 3 rows | Clamped by `Window.MinWidth=900` | `MainWindow.xaml:22-96` |
| 2 | R3 Navigation | Canvas Zoom (50%–200%) | ScaleTransform on `GraphCanvas` via mouse wheel, zooming smoothly around cursor anchor or center | `MouseWheelEventArgs` (Delta $\pm 120$), cursor position $(x_s, y_s)$ | Updated `ScaleTransform.ScaleX/ScaleY` ($0.5 \le S \le 2.0$), updated `TranslateTransform` | Clamped to $[0.5, 2.0]$ | `MainWindow.xaml:101-288`, `ORIGINAL_REQUEST.md:80` |
| 3 | R3 Navigation | Canvas Pan (Drag-to-Pan) | TranslateTransform on `GraphCanvas` via middle-mouse drag or canvas background left-click drag | `MouseMove` with Middle or Left button pressed on background | Updated `TranslateTransform.X/Y`, mouse cursor set to `SizeAll` | Mouse capture released on `MouseUp` | `MainWindow.xaml.cs:121-132`, `ORIGINAL_REQUEST.md:80` |
| 4 | R3 Navigation | Unprojected Mouse Coordinates | Mapping viewport screen coordinates to unscaled logical canvas coordinates for node drag & wire routing | `e.GetPosition(GraphCanvas)` | Logical canvas coordinates $(X, Y)$ invariant to zoom/pan | Boundaries clamped to $[0, 2600] \times [0, 2000]$ | `MainWindow.xaml.cs:59-65`, `MainWindow.xaml.cs:91-118` |
| 5 | R3 Navigation | Canvas Zoom Overlay Badge | Visual overlay in canvas corner indicating zoom percentage (e.g. `100%`) with zoom in, zoom out, and reset buttons | Click on `+`, `-`, or `Reset` buttons | Scale reset to `1.0`, Pan reset to $(0,0)$ | Disabled if at limits ($0.5$ or $2.0$) | UX Ergonomics Analysis |
| 6 | R3 Layout | GridSplitter Minimum Width Protection | Enforces minimum width thresholds on DSL Editor and Route Table columns to prevent collapse to 0 | Splitter drag mouse event | Column 0 `MinWidth=320px`, Column 2 `MinWidth=420px` | Dragging halts at boundary constraint | `MainWindow.xaml:291-395` |
| 7 | R3 Layout | Enhanced Splitter Grip & Hit Target | Increases splitter width to 6px with hover highlight, `Cursor="SizeWE"`, and `ShowsPreview="False"` for live resize | Splitter hover/drag | Visual glow `#00D2FF`, live continuous resizing | N/A | `MainWindow.xaml:337` |
| 8 | R2 Architecture | Direct Device Selection on Nodes | Dropdown on Input/Output node cards allowing user to select physical/virtual audio device | ComboBox selection change on Node card | Updates `DeviceId`, `DeviceDisplayName`, invokes `ApplyGraphToEngine()` | Fallback to default device if missing | `ORIGINAL_REQUEST.md:71-75` |
| 9 | R1 Architecture | Dark Pro ComboBox ControlTemplate | Unified DAW dark theme ComboBox with `#18181C` background, `#383844` border, chevron vector, dark Popup list | ComboBox user interaction (hover, click, focus) | Dark styled dropdown popup with custom scrollbar | Disabled state opacity $0.4$ | `ORIGINAL_REQUEST.md:66-70` |
| 10 | Testing | Test Suite Execution Baseline | Execution and verification of existing 365 tests with zero regression | `dotnet test -c Release` | 365 passed, 0 failed, 0 skipped, duration ~6s | Exit code 0 | `TEST_INFRA.md`, `tests/NodeAudioRepeater.Tests` |
| 11 | Testing | UI ViewModel & Navigation Test Suite | Dedicated tests for R1 ComboBox templates, R2 device switching, and R3 Zoom/Pan coordinate mapping | Unit tests executing under `UseWPF=true` | Verified mathematical correctness and state integrity | Assert failure on math drift or state error | Specification Mine Requirement 5 |

---

## 3. Edge Cases

| # | Feature | Input | Observed / Expected Behavior |
|---|---------|-------|-------------------------------|
| 1 | Canvas Zoom | Mouse wheel at scale `0.50` (50%) scrolling down | Scale remains strictly clamped at `0.50`; no further shrinking; no inversion. |
| 2 | Canvas Zoom | Mouse wheel at scale `2.00` (200%) scrolling up | Scale remains strictly clamped at `2.00`; no further enlargement. |
| 3 | Canvas Zoom around Cursor | Rapid zoom in/out with cursor placed on specific node pin $(x_0, y_0)$ | The pin remains visually stationary directly under the mouse cursor while surrounding canvas scales. |
| 4 | Canvas Pan | Dragging canvas beyond edge bounds | Translation offsets allow navigating full $2600 \times 2000$ canvas space; panning smoothly without visual artifacts or clipping bugs. |
| 5 | Node Dragging under Zoom | Dragging a node while zoomed in at `200%` or out at `50%` | Node position $(X, Y)$ updates 1:1 with mouse movement in local canvas space; no acceleration or lag. |
| 6 | Wire Drawing under Zoom | Dragging wire from pin while zoomed at `150%` | Pending wire endpoint tracks mouse cursor precisely in canvas coordinates. |
| 7 | GridSplitter Drag | Dragging splitter all the way to the extreme left | DSL Editor stops shrinking at exactly `320px`; text and "Применить" button remain fully visible. |
| 8 | GridSplitter Drag | Dragging splitter all the way to the extreme right | Route Table stops shrinking at exactly `420px`; DataGrid columns remain legible. |
| 9 | Window Resize to Minimum | Resizing window to `900 x 600` | Toolbar clusters wrap onto 2-3 neat rows; no controls clipped; canvas viewport resizes; splitter respects 320/420 limits ($320 + 6 + 420 = 746 \le 900$). |
| 10 | Window Resize to 4K | Maximizing window on 4K display ($3840 \times 2160$) | Toolbar flows seamlessly into single inline row; Canvas viewport expands to fill full client area; GPU rasterization remains smooth. |
| 11 | View Mode Switching | Switching from Node Graph to String/Table view and back | Zoom scale and pan translation coordinates are preserved; graph layout does not reset. |
| 12 | Node Device Disconnection | Selected audio device unplugged while listed on node card | Graceful fallback to system default device; error message displayed in status bar without crashing. |

---

## 4. Current `MainWindow.xaml` Architecture & Deficiencies

### 4.1 Root Layout Hierarchy
```xml
Window (MinHeight="600" MinWidth="900" Height="820" Width="1280")
└── Grid
    ├── Row 0: Auto   (Top Toolbar Border)
    ├── Row 1: *      (Main View Area: NodeGraph Grid vs StringTable Grid)
    └── Row 2: Auto   (Bottom Status Bar Border)
```

### 4.2 Top Toolbar Deficiencies
The top toolbar (`MainWindow.xaml:23-96`) uses a single-row `Grid` with 6 columns:
- **Column 0 (`Auto`)**: Brand StackPanel (~210 px)
- **Column 1 (`Auto`)**: Engine Playback Button (~180 px)
- **Column 2 (`Auto`)**: Hardware Buffer & Latency Badge (~390 px)
- **Column 3 (`*`)**: Spacer
- **Column 4 (`Auto`)**: View Mode Switcher RadioButtons (~310 px)
- **Column 5 (`Auto`)**: Node Adding & Preset Buttons (~530 px)

**Total Horizontal Width Required**: $210 + 180 + 390 + 310 + 530 + 32\text{ (padding)} = \mathbf{1652\text{ px}}$.
- At `Width="1280"` (the default window width): Columns 4 and 5 overlap or are truncated off-screen by approximately **372 px**.
- At `Width="900"` (the minimum window width): Over **752 px** of essential UI controls are completely invisible!
- Because Column 3 is `<ColumnDefinition Width="*"/>`, the `Grid` has no wrapping ability.

### 4.3 Node Graph Canvas Deficiencies
The Node Graph View (`MainWindow.xaml:101-288`) currently contains:
```xml
<ScrollViewer HorizontalScrollBarVisibility="Auto" VerticalScrollBarVisibility="Auto">
    <Canvas x:Name="GraphCanvas" Width="2600" Height="2000" MouseDown="OnCanvasMouseDown">
```
- **No TransformGroup**: Neither `GraphCanvas` nor `ScrollViewer` defines a `ScaleTransform` or `TranslateTransform`.
- **No Mouse Wheel Handling**: Scrolling the mouse wheel only scrolls the standard vertical scrollbar of the `ScrollViewer`.
- **No Drag-to-Pan**: Middle-mouse dragging does nothing. Clicking on the canvas background only clears selections (`MainWindow.xaml.cs:121-132`).
- **Heavy ScrollBars**: The native scrollbars take up viewport space and do not provide the fluid navigation expected in modern node-based applications (such as Blender, Unreal Engine, or modern DAWs).

### 4.4 GridSplitter Deficiencies
In the String/Table view (`MainWindow.xaml:291-395`):
```xml
<Grid.ColumnDefinitions>
    <ColumnDefinition Width="*"/>     <!-- DSL Text Editor: NO MinWidth! -->
    <ColumnDefinition Width="5"/>     <!-- Splitter -->
    <ColumnDefinition Width="1.2*"/>  <!-- Tabular Matrix View: NO MinWidth! -->
</Grid.ColumnDefinitions>
...
<GridSplitter Grid.Column="1" HorizontalAlignment="Stretch" Background="{StaticResource CardBorderBrush}"/>
```
- **No `MinWidth` Constraints**: Dragging the splitter left or right can reduce either column to `0 px`.
- **Narrow Hit Target**: `Width="5"` is difficult to acquire with the mouse cursor.
- **No Live Resize Feedback**: Missing `ShowsPreview="False"` and cursor indicators.

---

## 5. Requirement R3 Specification & Architecture

### 5.1 Responsive Toolbar Wrapping Architecture
To ensure responsive behavior from **900x600** up to **4K (3840x2160)**, the rigid `Grid` must be structured using an adaptive flow layout (`WrapPanel` with logical item clusters):

#### Logical Control Clusters
1. **Cluster 1: Application Branding**
   - Icon (28x28 rounded border with cyan accent)
   - Title "NODE AUDIO REPEATER" + Subtitle "Windows WASAPI Low-Latency Engine"
   - Container: `<StackPanel Orientation="Horizontal" Margin="0,4,20,4">`
2. **Cluster 2: Engine Playback Control**
   - Start / Stop Button with dynamic status background (`#10B981` / `#71717A`)
   - Container: `<StackPanel Orientation="Horizontal" Margin="0,4,20,4">`
3. **Cluster 3: Hardware Buffer & Latency Indicator**
   - Label "Буфер аппаратный:"
   - ComboBox (frame sizes: 64, 128, 256, 512, 1024)
   - Latency Badge (`⚡ X.X мс (N сэмплов)`) with emerald border
   - Container: `<StackPanel Orientation="Horizontal" Margin="0,4,20,4">`
4. **Cluster 4: View Mode Switcher**
   - Radio buttons: `🗺 Карта маршрутизации` and `📄 Строка / Таблица`
   - Container: `<StackPanel Orientation="Horizontal" Margin="0,4,20,4">`
5. **Cluster 5: Node Generators**
   - Action buttons: `+ Вход`, `+ Повторитель`, `+ Выход`
   - Container: `<StackPanel Orientation="Horizontal" Margin="0,4,12,4">`
6. **Cluster 6: Preset Persistence & Reset**
   - Action buttons: `💾 Сохранить`, `📂 Загрузить`, `🔄 Сброс`
   - Container: `<StackPanel Orientation="Horizontal" Margin="0,4,0,4">`

#### Layout Behavior across Resolutions
- **$\ge 1660\text{ px}$ (Full HD 1080p maximized, 1440p, 4K)**:
  All 6 clusters arrange horizontally in a single sleek DAW-style ribbon (~44 px height).
- **$1200\text{ px} - 1650\text{ px}$ (Standard Desktop / Laptop Screens, 1280x820 default)**:
  Clusters 1, 2, and 3 stay on Row 1; Clusters 4, 5, and 6 wrap to Row 2 (~84 px height).
- **$900\text{ px} - 1199\text{ px}$ (Compact Window / 900x600 minimum)**:
  Clusters wrap cleanly across 2 to 3 tiers without a single button or badge being clipped.

```xml
<Border Grid.Row="0" Background="{StaticResource SurfaceBrush}" BorderBrush="{StaticResource CardBorderBrush}" BorderThickness="0,0,0,1" Padding="14,6">
    <WrapPanel Orientation="Horizontal" VerticalAlignment="Center">
        <!-- Clusters 1 to 6 -->
    </WrapPanel>
</Border>
```

---

### 5.2 Node Graph Canvas Zoom & Pan Architecture

#### 5.2.1 Mathematical Transformation Model
The visual canvas operates on two coordinate systems:
1. **Logical Canvas Space $(X, Y)$**:
   The invariant coordinate system in which nodes (`NodeViewModel.X/Y`), pins (`NodePinViewModel.X/Y`), and bezier wires are defined. Range: $[0, 2600] \times [0, 2000]$.
2. **Viewport Screen Space $(x_s, y_s)$**:
   The pixel coordinates on the user's monitor within the viewport container control.

**Forward Transformation (Logical $\to$ Viewport)**:
$$\begin{pmatrix} x_s \\ y_s \end{pmatrix} = \begin{pmatrix} S & 0 \\ 0 & S \end{pmatrix} \begin{pmatrix} X \\ Y \end{pmatrix} + \begin{pmatrix} T_x \\ T_y \end{pmatrix}$$
where $S \in [0.5, 2.0]$ is the uniform scale factor and $(T_x, T_y)$ is the translation vector.

**Inverse Transformation (Viewport $\to$ Logical)**:
$$\begin{pmatrix} X \\ Y \end{pmatrix} = \begin{pmatrix} \frac{x_s - T_x}{S} \\ \frac{y_s - T_y}{S} \end{pmatrix}$$

#### 5.2.2 WPF TransformGroup Setup
In `MainWindow.xaml`:
```xml
<Grid x:Name="CanvasContainer" ClipToBounds="True" Background="#0F0F12"
      MouseWheel="OnCanvasMouseWheel"
      MouseDown="OnCanvasContainerMouseDown"
      MouseMove="OnCanvasContainerMouseMove"
      MouseUp="OnCanvasContainerMouseUp">
    <Canvas x:Name="GraphCanvas" Width="2600" Height="2000" Background="Transparent">
        <Canvas.RenderTransform>
            <TransformGroup>
                <ScaleTransform x:Name="CanvasScaleTransform" ScaleX="1.0" ScaleY="1.0"/>
                <TranslateTransform x:Name="CanvasTranslateTransform" X="0" Y="0"/>
            </TransformGroup>
        </Canvas.RenderTransform>
        <!-- Background Grid Pattern, Connections ItemsControl, PendingCablePath, Nodes ItemsControl -->
    </Canvas>

    <!-- Floating Zoom Controls Overlay -->
    <Border HorizontalAlignment="Right" VerticalAlignment="Bottom" Margin="16"
            Background="#222228" BorderBrush="#383844" BorderThickness="1" CornerRadius="6" Padding="6,4">
        <StackPanel Orientation="Horizontal">
            <Button Content="−" Width="24" Height="24" Click="OnZoomOutClick" Margin="0,0,4,0"/>
            <TextBlock x:Name="ZoomPercentText" Text="100%" VerticalAlignment="Center" Width="40" TextAlignment="Center" FontSize="11" Foreground="#A1A1AA"/>
            <Button Content="+" Width="24" Height="24" Click="OnZoomInClick" Margin="4,0,4,0"/>
            <Button Content="1:1" Width="30" Height="24" Click="OnZoomResetClick"/>
        </StackPanel>
    </Border>
</Grid>
```

#### 5.2.3 Mouse Wheel Zoom Centered on Cursor
When the mouse wheel is rotated, the zoom anchors to the exact point under the cursor so that the visual point under the cursor does not jump:

Let $P_{screen} = (x_s, y_s)$ be `e.GetPosition(CanvasContainer)`.
1. Calculate candidate scale:
   - If `e.Delta > 0`: $S_{target} = S_{current} \times 1.1$
   - If `e.Delta < 0`: $S_{target} = S_{current} / 1.1$
2. Clamp scale:
   $$S_{new} = \text{Math.Clamp}(S_{target}, 0.5, 2.0)$$
3. If $S_{new} \neq S_{current}$, update translation to maintain cursor invariance:
   $$T_{x, new} = x_s - (x_s - T_{x, old}) \cdot \frac{S_{new}}{S_{current}}$$
   $$T_{y, new} = y_s - (y_s - T_{y, old}) \cdot \frac{S_{new}}{S_{current}}$$
4. Update WPF transforms:
   `CanvasScaleTransform.ScaleX = S_new;`
   `CanvasScaleTransform.ScaleY = S_new;`
   `CanvasTranslateTransform.X = T_x_new;`
   `CanvasTranslateTransform.Y = T_y_new;`

#### 5.2.4 Pan Mechanics (Middle-Mouse Drag or Background Drag)
- **Activation**:
  - Middle mouse button pressed anywhere on the canvas: `e.MiddleButton == MouseButtonState.Pressed`
  - OR Left mouse button pressed directly on canvas background: `e.LeftButton == MouseButtonState.Pressed && e.OriginalSource == GraphCanvas`
- **Pan Drag Flow**:
  1. `_isPanning = true;`
  2. `_panStartMousePos = e.GetPosition(CanvasContainer);`
  3. `_panStartTranslate = new Point(CanvasTranslateTransform.X, CanvasTranslateTransform.Y);`
  4. `CanvasContainer.CaptureMouse();`
  5. `Mouse.OverrideCursor = Cursors.SizeAll;`
- **MouseMove**:
  $$\Delta x = \text{currentPos}.X - \text{startPos}.X$$
  $$\Delta y = \text{currentPos}.Y - \text{startPos}.Y$$
  `CanvasTranslateTransform.X = _panStartTranslate.X + dx;`
  `CanvasTranslateTransform.Y = _panStartTranslate.Y + dy;`
- **MouseUp**:
  `CanvasContainer.ReleaseMouseCapture();`
  `_isPanning = false;`
  `Mouse.OverrideCursor = null;`

#### 5.2.5 Coordinate Invariance for Node Dragging & Wire Drawing
A critical architectural property in WPF:
- When an element has a `RenderTransform`, calling `e.GetPosition(GraphCanvas)` automatically applies the inverse transformation matrix ($\text{RenderTransform}^{-1}$).
- Therefore:
  ```csharp
  var currentMousePos = e.GetPosition(GraphCanvas);
  double dx = currentMousePos.X - _dragStartMousePos.X;
  double dy = currentMousePos.Y - _dragStartMousePos.Y;
  _draggedNode.X = Math.Max(0, _nodeStartPos.X + dx);
  _draggedNode.Y = Math.Max(0, _nodeStartPos.Y + dy);
  ```
  Both `currentMousePos` and `_dragStartMousePos` are **already in logical canvas coordinates**. The delta $(dx, dy)$ is 1:1 with logical pixels regardless of whether zoom is 50%, 100%, or 200%.
- Wire dragging (`PendingCablePath`) similarly uses `e.GetPosition(GraphCanvas)` directly without any manual scaling correction!

---

### 5.3 GridSplitter Protection Specification

#### 5.3.1 Column Constraints
In `MainWindow.xaml`:
```xml
<Grid.ColumnDefinitions>
    <ColumnDefinition Width="*" MinWidth="320"/>     <!-- DSL Editor: Protected -->
    <ColumnDefinition Width="6"/>                     <!-- Splitter Hit Zone -->
    <ColumnDefinition Width="1.2*" MinWidth="420"/>   <!-- Route Table: Protected -->
</Grid.ColumnDefinitions>
```

#### 5.3.2 Boundary Verification
- Minimum Window Width: `900 px`
- Left Column MinWidth: `320 px`
- Splitter Width: `6 px`
- Right Column MinWidth: `420 px`
- Total Min Required: $320 + 6 + 420 = \mathbf{746\text{ px}} \le \mathbf{900\text{ px}}$.
- **Guarantee**: Even at the absolute minimum window size of 900x600, both views retain at least their minimum readable width, preventing UI collapse, stuck splitters, or clipped controls.

#### 5.3.3 Visual Grip & Hit Zone Styling
```xml
<GridSplitter Grid.Column="1" HorizontalAlignment="Stretch" Width="6"
              Background="{StaticResource CardBorderBrush}"
              Cursor="SizeWE" ShowsPreview="False">
    <GridSplitter.Template>
        <ControlTemplate TargetType="GridSplitter">
            <Border Background="Transparent">
                <Border Width="2" HorizontalAlignment="Center" Background="{TemplateBinding Background}" CornerRadius="1"/>
            </Border>
        </ControlTemplate>
    </GridSplitter.Template>
</GridSplitter>
```

---

## 6. Survey of Existing Test Suite (`NodeAudioRepeater.Tests`)

### 6.1 Test Suite Overview
- **Project File**: `tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj`
- **Target Framework**: `net10.0-windows`
- **WPF Support**: Enabled (`<UseWPF>true</UseWPF>`)
- **Parallelization**: Disabled globally via `[assembly: CollectionBehavior(DisableTestParallelization = true)]` in `AssemblyAttributes.cs` to prevent race conditions across WASAPI hardware audio endpoints.
- **Test Runner Command**:
  ```powershell
  dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release --logger "console;verbosity=minimal"
  ```
- **Execution Metrics**:
  - Total Tests: **365**
  - Passed: **365**
  - Failed: **0**
  - Skipped: **0**
  - Execution Duration: **~6.0 seconds**

### 6.2 Existing Test Breakdown by Tier

#### Tier 1: Feature Tests (120 test cases)
- `AppViewModelTests.cs` (8 tests): ViewModel initialization, node pin setup, volume/mute clamping, bezier math, DSL synchronization.
- `AudioFidelityAndLatencyVerificationTests.cs` (10 tests): WASAPI streaming latency math, sample rate fidelity, buffer timing.
- `BitDepthConverterTests.cs` (6 tests): 16/24/32-bit audio conversion with TPDF dither.
- `BufferConfigurationTests.cs` (5 tests): Buffer frame configuration (64, 128, 256, 512).
- `ChannelMatrixTests.cs` (8 tests): Mono, stereo, and 5.1 surround ITU-R BS.775 downmix/upmix matrices.
- `DeviceDiscoveryTests.cs` (5 tests): WASAPI device enumeration and friendly names.
- `DitherTests.cs` (3 tests): Triangular probability density function (TPDF) noise distribution.
- `ExecutionPlanTests.cs` (5 tests): Linearized audio execution plan generation.
- `FormatConversionTests.cs` (5 tests): Format negotiation across source/target nodes.
- `GraphCycleDetectionTests.cs` (6 tests): Cycle detection preventing routing deadlocks.
- `GraphModelTests.cs` (11 tests): Graph node addition, deletion, volume, and connection invariants.
- `NativeMethodsTests.cs` (3 tests): MMCSS Pro Audio scheduling and timeBeginPeriod/timeEndPeriod.
- `PresetSerializationTests.cs` (5 tests): JSON preset export, import, and round-trip fidelity.
- `QualityModeResolverTests.cs` (5 tests): `Manual`, `AutoWorstSource`, and `AutoBestSource` format resolution.
- `RcuPlanCompilerTests.cs` (3 tests): Lock-free RCU atomic pointer swapping during playback.
- `ResamplerTests.cs` (6 tests): Polyphase Kaiser sinc resampler spectral purity.
- `SoftKneePeakLimiterTests.cs` (6 tests): Soft-knee saturation limiter and anti-clipping ceiling.
- `SpscRingBufferTests.cs` (6 tests): Single-producer single-consumer circular buffers with 64-byte cache-line padding.
- `StreamClientLifecycleTests.cs` (5 tests): State transitions (Start, Stop, Invalidation).
- `StringDslServiceTests.cs` (5 tests): EBNF parser, AST generation, and formatting.
- `VolumeSmootherTests.cs` (7 tests): Anti-click linear gain ramping and cosine mute envelopes.
- `WasapiStreamClientRealDeviceTests.cs` (2 tests): MTA apartment state and live buffer pump.
- `WatermarkControllerTests.cs` (6 tests): PI closed-loop clock drift compensation ($\pm 50\text{ ppm}$).

#### Tier 2: Boundary & Challenger Stress Tests (231 test cases)
- `Milestone1ChallengerStressTests.cs` (13 tests)
- `Milestone1Iteration2ChallengerTests.cs` (9 tests)
- `Milestone2ChallengerStressTests.cs` (10 tests)
- `Milestone2ChallengerTests.cs` (13 tests)
- `Milestone3ChallengerStressTests.cs` (18 tests)
- `BufferAlignmentTests.cs` (3 tests)
- `BufferConverterBoundaryTests.cs` (4 tests)
- `ExecutionPlanAllocationTests.cs` (1 test)
- `ExtremeBufferSizesTests.cs` (2 tests)
- `ExtremeSampleRateTests.cs` (2 tests)
- `InvalidConfigurationTests.cs` (5 tests)
- `PresetValidationBoundaryTests.cs` (8 tests)
- `RcuRapidSwapStressTests.cs` (1 test)
- `SpscMultiThreadedStressTests.cs` (1 test)

#### Tier 3: Pairwise Tests (5 test cases)
- `PresetRoundtripFidelityTests.cs` (5 combinatorial cases): Serialization across sample rates, bit depths, buffer sizes, and channel topologies.

#### Tier 4: Scenario Tests (9 test cases)
- `DeviceInvalidationFailoverTests.cs` (5 tests): Automatic recovery from `AUDCLNT_E_DEVICE_INVALIDATED`.
- `PresetMissingDeviceFallbackScenarioTests.cs` (3 tests): Graceful fallback when a saved preset references a missing audio hardware ID.

---

## 7. Required Test Plan for Requirements R1, R2, and R3

To maintain 100% test pass rate while thoroughly verifying the new capabilities, the following unit and integration tests must be implemented in `tests/NodeAudioRepeater.Tests`:

### 7.1 Requirement R1 Tests: Dark Pro ComboBox & Modern Control Templates
Target file: `tests/NodeAudioRepeater.Tests/Tier1_Feature/ThemeAndControlTemplateTests.cs`
1. `ComboBoxStyle_TemplateResourcesExist_AndResolveCorrectly()`:
   Verifies that dark theme brushes (`BgDarkBrush`, `SurfaceBrush`, `CardBrush`, `CardBorderBrush`) and custom `ComboBox` control templates exist in `App.xaml` and resolve without XAML parse errors.
2. `ComboBoxStyle_DarkBackgroundAndBorderColors_MatchSpecification()`:
   Verifies that the `ComboBox` template specifies background `#18181C` / `#222228` and border `#383844`.
3. `ComboBoxStyle_PopupTemplate_ContainsDarkScrollViewerAndBorder()`:
   Verifies that the popup dropdown part contains dark background and rounded corner radius (6px).
4. `ComboBoxStyle_DisabledTrigger_ReducesOpacityToPointFour()`:
   Verifies that `IsEnabled=False` trigger reduces opacity to 0.4.

### 7.2 Requirement R2 Tests: Interactive Audio Device Selection on Nodes
Target file: `tests/NodeAudioRepeater.Tests/Tier1_Feature/NodeDeviceSelectionTests.cs`
1. `NodeViewModel_ExposesAppropriateDeviceList_BasedOnNodeType()`:
   Verifies that an `InputDevice` node exposes capture devices, while an `OutputDevice` node exposes render devices.
2. `NodeViewModel_DeviceSelectionChange_UpdatesDeviceIdAndDisplayName()`:
   Verifies that changing `SelectedDevice` on `NodeViewModel` immediately updates `DeviceId` and `DeviceDisplayName`, and triggers `OnChanged`.
3. `MainViewModel_NodeDeviceSelectionChange_DynamicallyReconfiguresEngine()`:
   Verifies that changing a node's device while playback is active calls `ApplyGraphToEngine()` and updates the active audio streaming endpoints without throwing exceptions.
4. `MainViewModel_NodeDeviceSelectionChange_SyncsToDslTextAndTable()`:
   Verifies that selecting a device on a node immediately reflects in `DslText` (`NODE: ... | DeviceId="..."`) and in the `RouteRows` table.
5. `PresetManager_PreservesSelectedNodeDevices_OnSaveAndLoad()`:
   Verifies that after selecting specific audio devices on input/output nodes, saving to JSON preset and reloading accurately restores the selected `DeviceId` and `DeviceDisplayName`.
6. `NodeViewModel_MissingDeviceFallback_DoesNotCrash()`:
   Verifies that if a device ID from a preset or node is not present in the current hardware list, the node gracefully displays the name or falls back to the primary available device.

### 7.3 Requirement R3 Tests: Responsive Layout & Canvas Navigation
Target file: `tests/NodeAudioRepeater.Tests/Tier1_Feature/ResponsiveLayoutAndNavigationTests.cs`
1. `CanvasNavigation_ZoomRangeClamping_EnforcesLimits()`:
   Verifies that zoom scale values below `0.5` are clamped to `0.5` (50%), and values above `2.0` are clamped to `2.0` (200%).
2. `CanvasNavigation_ZoomAroundCursor_PreservesWorldCoordinateUnderCursor()`:
   Mathematical verification: Given initial scale $S_1 = 1.0$, translation $T_1 = (0, 0)$, cursor at $P_{screen} = (400, 300)$:
   When zooming to $S_2 = 1.5$, calculated translation $T_2 = P_{screen} - (P_{screen} - T_1) \cdot (1.5 / 1.0) = (400 - 600, 300 - 450) = (-200, -150)$.
   Verifies that inverse transformation of $P_{screen}$ under $(S_2, T_2)$ yields the exact initial canvas coordinate $(400, 300)$.
3. `CanvasNavigation_PanTranslationDelta_CalculatesCorrectOffsets()`:
   Verifies that dragging the canvas by $(\Delta x, \Delta y)$ increments `TranslateTransform.X` and `TranslateTransform.Y` by exactly $(\Delta x, \Delta y)$.
4. `CanvasNavigation_CoordinateUnprojection_ReturnsCorrectCanvasLocalPoint()`:
   Verifies that unprojecting viewport coordinates through scale and translation returns accurate canvas coordinates for node dragging and wire drawing.
5. `GridSplitter_MinWidthConstraints_EnforceMinimumReadableSizes()`:
   Verifies that Column 0 (DSL Editor) enforces `MinWidth >= 320` and Column 2 (Route Table) enforces `MinWidth >= 420`.
6. `GridSplitter_FitWithinMinimumWindowWidth_Verified()`:
   Verifies that $320\text{ (Col 0)} + 6\text{ (Splitter)} + 420\text{ (Col 2)} = 746\text{ px} \le 900\text{ px}$ (`Window.MinWidth`).
7. `ToolbarLayout_WrapPanel_AccommodatesAllSixControlClusters()`:
   Verifies that the toolbar layout groups controls into 6 logical clusters that wrap dynamically across window widths from 900px to 3840px.

---

## 8. Implementation Verification & Non-Regression Checklist

Before releasing any changes for R1, R2, and R3, the implementation team must execute:
1. **Compilation Check**:
   `dotnet build -c Release`
2. **Automated Test Run**:
   `dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release --logger "console;verbosity=minimal"`
   - Must achieve **100% pass rate** on all 365 existing tests plus all new R1, R2, R3 tests (target: $\ge 382$ tests).
3. **Visual Verification**:
   - Launch application at minimum window size `900x600`: verify all toolbar buttons, dropdowns, and latency badge are visible.
   - Maximize on 1080p/4K: verify toolbar flows into a single ribbon.
   - Test mouse wheel zoom: verify smooth scaling between 50% and 200%.
   - Test middle-mouse and background drag: verify smooth panning.
   - Test node dragging and wire drawing while zoomed in (150%) and zoomed out (75%): verify 1:1 cursor tracking.
   - Drag GridSplitter to extremes: verify left column halts at 320px and right column halts at 420px.
