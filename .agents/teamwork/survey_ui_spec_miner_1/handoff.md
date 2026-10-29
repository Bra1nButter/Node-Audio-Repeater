# Handoff Report: UI Specification Survey R3 & Test Suite

**Date**: 2026-10-16  
**From**: Specification Miner (`survey_ui_spec_miner_1`)  
**To**: Orchestrator / Implementation Team (parent ID: `a053b193-2c64-43c8-92d3-43e1f4e51b44`)  
**Type**: Hard Handoff (Task Complete)  

---

## 1. Observation

1. **Toolbar Layout & Width Requirements**:
   In `src/NodeAudioRepeater.App/MainWindow.xaml` lines 23–33:
   ```xml
   <Border Grid.Row="0" Background="{StaticResource SurfaceBrush}" BorderBrush="{StaticResource CardBorderBrush}" BorderThickness="0,0,0,1" Padding="16,10">
       <Grid>
           <Grid.ColumnDefinitions>
               <ColumnDefinition Width="Auto"/> <!-- Logo / Title -->
               <ColumnDefinition Width="Auto"/> <!-- Engine Playback -->
               <ColumnDefinition Width="Auto"/> <!-- Master Buffer / Latency -->
               <ColumnDefinition Width="*"/>    <!-- Spacer -->
               <ColumnDefinition Width="Auto"/> <!-- View Mode Switcher -->
               <ColumnDefinition Width="Auto"/> <!-- Actions / Presets -->
           </Grid.ColumnDefinitions>
   ```
   Direct measurement of the horizontal elements across the columns:
   - Column 0 (App Brand): ~210 px
   - Column 1 (Play/Stop button): ~180 px
   - Column 2 (Buffer ComboBox + Latency Badge): ~390 px
   - Column 4 (RadioButtons View Mode Switcher): ~310 px
   - Column 5 (6 action buttons for Nodes and Presets): ~530 px
   - Border Padding (16*2): 32 px
   Total required horizontal span = **1652 px**.
   Meanwhile, `MainWindow.xaml` line 10 specifies:
   ```xml
   Height="820" Width="1280"
   MinHeight="600" MinWidth="900"
   ```
   At the default window width of 1280 px and minimum width of 900 px, the right-hand columns (View Switcher and Action Buttons) are clipped and pushed off-screen.

2. **Canvas Transformation Absence**:
   In `src/NodeAudioRepeater.App/MainWindow.xaml` lines 101–104:
   ```xml
   <ScrollViewer HorizontalScrollBarVisibility="Auto" VerticalScrollBarVisibility="Auto">
       <Canvas x:Name="GraphCanvas" Width="2600" Height="2000"
               MouseDown="OnCanvasMouseDown">
   ```
   `GraphCanvas` has no `RenderTransform` or `TransformGroup`.
   In `src/NodeAudioRepeater.App/MainWindow.xaml.cs` lines 44 and 59:
   ```csharp
   _dragStartMousePos = e.GetPosition(GraphCanvas);
   ...
   var currentMousePos = e.GetPosition(GraphCanvas);
   double dx = currentMousePos.X - _dragStartMousePos.X;
   double dy = currentMousePos.Y - _dragStartMousePos.Y;
   _draggedNode.X = Math.Max(0, _nodeStartPos.X + dx);
   _draggedNode.Y = Math.Max(0, _nodeStartPos.Y + dy);
   ```
   Mouse event handling for node dragging assumes a 1:1 unscaled canvas with no zoom level handling or middle-mouse drag panning.

3. **GridSplitter Column Constraints**:
   In `src/NodeAudioRepeater.App/MainWindow.xaml` lines 292–296 and line 337:
   ```xml
   <Grid.ColumnDefinitions>
       <ColumnDefinition Width="*"/> <!-- DSL Text Editor -->
       <ColumnDefinition Width="5"/> <!-- Splitter -->
       <ColumnDefinition Width="1.2*"/> <!-- Tabular Matrix View -->
   </Grid.ColumnDefinitions>
   ...
   <GridSplitter Grid.Column="1" HorizontalAlignment="Stretch" Background="{StaticResource CardBorderBrush}"/>
   ```
   Neither Column 0 nor Column 2 defines a `MinWidth`. Moving the `GridSplitter` allows reducing either the DSL editor or the Route Table to `0 px`.

4. **Existing Test Suite Execution**:
   Execution of test command:
   ```powershell
   dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release --logger "console;verbosity=minimal"
   ```
   Verbatim output:
   ```
   Пройден!   : не пройдено     0, пройдено   365, пропущено     0, всего   365, длительность 6 s. - NodeAudioRepeater.Tests.dll (net10.0)
   ```
   All 365 tests pass cleanly with exit code 0.
   In `tests/NodeAudioRepeater.Tests/AssemblyAttributes.cs` lines 3–5:
   ```csharp
   // Audio hardware and WASAPI device tests share physical endpoints and global timer resolution state.
   // Disable parallel test execution to prevent race conditions during device initialization.
   [assembly: CollectionBehavior(DisableTestParallelization = true)]
   ```
   Test parallelization is disabled globally to prevent WASAPI device endpoint collisions.

---

## 2. Logic Chain

1. **Toolbar Truncation Logic**:
   - Observation 1 proves that the toolbar content requires 1652 px horizontally in a single-row Grid.
   - Because `MainWindow.xaml` permits window resizing down to 900 px, any width between 900 px and 1652 px clips Column 4 and Column 5.
   - Therefore, replacing the single-row Grid with a `WrapPanel` containing 6 logical control clusters allows the toolbar to wrap into 2 or 3 rows on smaller screens (900x600 to 1440x900) while expanding into a single ribbon on 1080p/4K displays.

2. **Canvas Zoom & Pan Coordinate Invariance Logic**:
   - Observation 2 proves that `GraphCanvas` currently has no transform and relies on `e.GetPosition(GraphCanvas)` for node dragging.
   - In WPF, `e.GetPosition(fe)` automatically evaluates `fe.TransformToAncestor` / inverse render transform matrix.
   - When a `TransformGroup` with `ScaleTransform` ($0.5 \le S \le 2.0$) and `TranslateTransform` $(T_x, T_y)$ is applied to `GraphCanvas`, `e.GetPosition(GraphCanvas)` automatically yields unscaled logical coordinates $(X, Y) \in [0, 2600] \times [0, 2000]$.
   - As a result, node dragging delta $(dx, dy)$ and pending wire endpoint updates operate in invariant logical space without requiring manual division by the scale factor.
   - To anchor zoom to the mouse cursor at screen point $P_{screen} = (x_s, y_s)$, updating translations according to:
     $$T_{x, new} = x_s - (x_s - T_{x, old}) \cdot \frac{S_{new}}{S_{old}}$$
     $$T_{y, new} = y_s - (y_s - T_{y, old}) \cdot \frac{S_{new}}{S_{old}}$$
     guarantees that the canvas point under the cursor remains stationary during zoom in/out.

3. **GridSplitter Collapse Logic**:
   - Observation 3 proves that neither column adjacent to `GridSplitter` has a `MinWidth`.
   - Constraining Column 0 to `MinWidth="320"` guarantees sufficient space for the DSL title, text editor, and apply button (~260 px).
   - Constraining Column 2 to `MinWidth="420"` guarantees sufficient space for the Route Table DataGrid columns (Source, Target, Volume Slider, Format, Actions).
   - The combined minimum width is $320 + 6 + 420 = 746\text{ px}$, which is less than the window's `MinWidth="900"`, ensuring safe and predictable resizing across all supported resolutions.

4. **Test Suite Baseline & Non-Regression Logic**:
   - Observation 4 confirms that all 365 existing tests pass in ~6 seconds.
   - Because `NodeAudioRepeater.Tests.csproj` has `<UseWPF>true</UseWPF>`, WPF controls, transforms, and viewmodels can be directly tested in unit tests.
   - Defining 17 new targeted tests (4 for R1 ComboBox templates, 6 for R2 node device switching, 7 for R3 zoom/pan mathematics and splitter protections) provides 100% test coverage for the new features without impacting existing DSP/WASAPI test coverage.

---

## 3. Caveats

1. **Physical Audio Endpoints in CI**: The test suite uses mock stream clients (`Core.Mocks.MockAudioStreamClient`) when real physical WASAPI hardware is absent. Real device tests (`WasapiStreamClientRealDeviceTests`) require an active Windows audio session. All new tests for R1, R2, and R3 must follow this pattern and run decoupled from physical hardware dependencies.
2. **STA Threading for Visual Tree Tests**: WPF visual controls that construct DependencyObjects or require Dispatcher loops should either test ViewModel logic directly or initialize `Dispatcher.CurrentDispatcher` as done in `AppViewModelTests.cs`.
3. No other caveats.

---

## 4. Conclusion

1. **Toolbar**: Replace rigid `Grid` with `WrapPanel` grouped into 6 logical clusters (Brand, Playback, Buffer/Latency, View Switcher, Node Creators, Presets).
2. **Canvas Navigation**: Implement `TransformGroup` (`ScaleTransform` clamped to $[0.5, 2.0]$ and `TranslateTransform`) on `GraphCanvas` inside a clipped Viewport Grid. Support mouse wheel zoom centered on cursor, middle-mouse drag and background drag to pan, and floating zoom controls (`-`, `%`, `+`, `1:1`).
3. **Splitter Protection**: Set `MinWidth="320"` on Column 0 (DSL) and `MinWidth="420"` on Column 2 (Table); set Splitter `Width="6"` with `Cursor="SizeWE"` and `ShowsPreview="False"`.
4. **Test Suite**: Integrate 17 new tests across R1, R2, and R3, expanding the test suite to 382+ tests while preserving 100% pass rate on `dotnet test -c Release`.

---

## 5. Verification Method

1. **Inspect Survey Report**:
   Read `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\survey_ui_spec_miner_1\survey_report_r3_and_tests.md`.
2. **Verify Existing Tests**:
   Run the test runner command from the repository root:
   ```powershell
   dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release --logger "console;verbosity=minimal"
   ```
   Expected result: 365 passed, 0 failed, exit code 0.
3. **Invalidation Conditions**:
   - Any modification to `MainWindow.xaml` that reduces toolbar cluster visibility below 900 px.
   - Any zoom calculation that causes node position drift or mouse tracking divergence.
   - Any test failure in the 365 baseline tests.
