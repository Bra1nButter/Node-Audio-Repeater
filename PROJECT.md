# Project: Node Audio Repeater UI Modernization

## Architecture
The application is structured into four primary assemblies:
1. `NodeAudioRepeater.Core`: Pure domain models, audio formats, DSP algorithms, graph definitions, and preset models.
2. `NodeAudioRepeater.Engine`: WASAPI streaming clients, SPSC lock-free ring buffers, RCU compiler, audio graph execution engine, and device enumerators.
3. `NodeAudioRepeater.App`: WPF desktop interface (MVVM), interactive graph canvas, route matrix table, DSL rule editor, and DAW visual theme.
4. `NodeAudioRepeater.Tests`: xUnit automated test suite verifying Core DSP, Engine streaming, graph compilation, preset serialization, and UI ViewModels.

### Data & Control Flow for UI Modernization
- **Theme & Controls (R1)**: Global resource dictionary in `App.xaml` provides custom dark `ControlTemplate` for `ComboBox` and unified DAW styling for `Slider`, `RadioButton`, `TextBox`, `ScrollBar`, and `Peak VU Meter`.
- **Interactive Audio Device Routing (R2)**: `NodeViewModel` exposes device selection collections and current selected device. Selection changes trigger graph modification signals to `DesktopAudioService` / `AudioGraphEngine`. `AudioGraphEngine.SynchronizeStreamClients()` detects device ID or format changes, safely swapping out the running stream client without stopping the overall engine or dropping unrelated routes.
- **Responsive Layout & Canvas Navigation (R3)**: `MainWindow.xaml` toolbar uses `WrapPanel` grouping into 6 responsive clusters. `GraphCanvas` is mounted in a clipped viewport Grid with `TransformGroup` (`ScaleTransform` clamped [0.5, 2.0] and `TranslateTransform`). Mouse wheel handles cursor-anchored zoom; middle-click/space/background drag handles smooth pan. DSL/Table `GridSplitter` columns are protected with `MinWidth="320"` and `MinWidth="420"`.

## Feature Inventory
| # | Feature | Description | Milestone | Source |
|---|---------|-------------|-----------|--------|
| F1 | Custom Dark ComboBox ControlTemplate | Full dark ControlTemplate for ComboBox & ComboBoxItem (#18181C/#222228, border #383844, vector chevron arrow, hover #2E2E3A, selection #00D2FF, dark popup with slim scrollbar) | M1 | survey_r1 |
| F2 | DAW Slider & Fader Styling | 4px slim track, dark graphite thumb with cyan notch indicator, seamless volume adjustment | M1 | survey_r1 |
| F3 | DAW Segmented Pill RadioButtons | Segmented pill toggle buttons for switching between Graph Canvas and String Table view modes | M1 | survey_r1 |
| F4 | Dark TextBox Styling & Caret Fix | High-contrast CaretBrush (#00D2FF) and dark background (#141418) for DSL rule editor | M1 | survey_r1 |
| F5 | Slim DAW ScrollBars | 6-7px dark thumb and track scrollbar style replacing 17px gray OS scrollbar | M1 | survey_r1 |
| F6 | Peak VU Meter Full-Width Gradient | Correct peak meter width calculation to fill 100% of container with emerald->amber->red gradient | M1 | survey_r1 |
| F7 | Input Node Capture Device Dropdown | Dropdown ComboBox on InputDeviceNode card displaying all available active capture devices | M2 | survey_r2 |
| F8 | Output Node Render Device Dropdown | Dropdown ComboBox on OutputDeviceNode card displaying all available active render devices | M2 | survey_r2 |
| F9 | Dynamic WASAPI Stream Client Reconfiguration | Dynamic client recreation in AudioGraphEngine when DeviceId or format changes on active node without app restart | M2 | survey_r2 |
| F10 | Preset Device Resolution & Position Restore | Restoring portable device resolutions and node (X,Y) coordinates during preset load | M2 | survey_r2 |
| F11 | Device Hotplug Synchronization | Subscribing to device added/removed/state changed events to keep device lists fresh | M2 | survey_r2 |
| F12 | Responsive Toolbar with WrapPanel | 6 logical clusters in WrapPanel preventing button and badge truncation from 900x600 to 4K | M3 | survey_r3 |
| F13 | Canvas Zoom & Pan Transforms | ScaleTransform (0.5x to 2.0x) and TranslateTransform with cursor-anchored wheel zoom and drag-to-pan | M3 | survey_r3 |
| F14 | Floating Canvas Zoom HUD | Zoom controls (+, -, %, 1:1 reset) on canvas overlay | M3 | survey_r3 |
| F15 | Safe GridSplitter MinWidth Constraints | MinWidth="320" on DSL Editor and MinWidth="420" on Route Table preventing zero-width collapse | M3 | survey_r3 |
| F16 | Regression & Integration Verification | 100% passing tests (existing 365 + new targeted tests) across all modules | M4 | survey_tests |

## Milestones
| # | Name | Scope | Dependencies | Status |
|---|------|-------|-------------|--------|
| M1 | Premium Dark DAW Theme & Custom ComboBox | ComboBox ControlTemplate, DAW Sliders, Pill RadioButtons, TextBox caret, ScrollBar, Peak VU meter | None | COMPLETED |
| M2 | Interactive Device Selection on Nodes & Dynamic WASAPI | Node card ComboBoxes, AudioGraphEngine client swap, preset resolution, hotplug | M1 | COMPLETED |
| M3 | Responsive Layout, Canvas Zoom & Pan, Safe Splitter | WrapPanel toolbar, Canvas Zoom & Pan matrix, HUD, MinWidth protections | M1 | COMPLETED |
| M4 | Final Integration, 100% Test Pass & Hardening | Full test run, adversarial testing, edge cases, preset verification | M1, M2, M3 | COMPLETED |

## Interface Contracts

### NodeViewModel ↔ AudioDeviceInfo
- `ObservableCollection<AudioDeviceInfo> AvailableCaptureDevices`: Populated with active capture endpoints.
- `ObservableCollection<AudioDeviceInfo> AvailableRenderDevices`: Populated with active render endpoints.
- `AudioDeviceInfo? SelectedDevice`: Selected endpoint. Setting updates `DeviceId`, `DeviceDisplayName`, and triggers `OnChanged`.
- `bool IsInputDevice`: True when node represents a capture hardware input.
- `bool IsOutputDevice`: True when node represents a render hardware output.
- `bool IsMixerNode`: True when node represents an internal mixer/passthrough node.

### AudioGraphEngine ↔ IAudioStreamClient
- `SynchronizeStreamClients()`: Inspects `client.Device.Id != node.DeviceId` or `client.Device.Format != node.DeviceFormat` (or stream buffer/exclusivity changes).
- If mismatched, existing client is stopped and disposed (`client.Dispose()`), removed from `_activeClients`, and a new client is instantiated via `_clientFactory(devInfo, node.StreamConfig)` and started.

### Viewport ↔ GraphCanvas Transform
- `TransformGroup`: `ScaleTransform` (`ScaleX`, `ScaleY`) and `TranslateTransform` (`X`, `Y`).
- Zoom factor clamped to `[0.5, 2.0]`.
- Translation update formula on zoom:
  $T_{x, new} = x_s - (x_s - T_{x, old}) \cdot \frac{S_{new}}{S_{old}}$
  $T_{y, new} = y_s - (y_s - T_{y, old}) \cdot \frac{S_{new}}{S_{old}}$
- Logical coordinates returned by `e.GetPosition(GraphCanvas)` remain invariant.

## Code Layout
- `src/NodeAudioRepeater.App/App.xaml`: Global dark theme resources, brushes, and control templates.
- `src/NodeAudioRepeater.App/MainWindow.xaml`: Layout, responsive toolbar, canvas viewport, node card templates, splitters.
- `src/NodeAudioRepeater.App/MainWindow.xaml.cs`: Mouse interaction handlers for Zoom & Pan and node dragging.
- `src/NodeAudioRepeater.App/ViewModels/NodeViewModel.cs`: Node card properties, device selection, peak level calculations.
- `src/NodeAudioRepeater.App/ViewModels/MainViewModel.cs`: Device collections, zoom commands, preset loading resolution.
- `src/NodeAudioRepeater.Engine/Graph/AudioGraphEngine.cs`: Dynamic stream client lifecycle synchronization and peak metering.
- `tests/NodeAudioRepeater.Tests/App/`: UI, ViewModel, Zoom & Pan, Device Selection, and Theme unit tests.
- `tests/NodeAudioRepeater.Tests/Engine/`: AudioGraphEngine dynamic reconfiguration and real-time peak metering tests.