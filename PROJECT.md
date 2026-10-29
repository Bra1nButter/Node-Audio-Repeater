# Project: Node Audio Repeater — UI Modernization & Low-Latency XRun Guard

## Architecture
The application is structured into four primary assemblies:
1. `NodeAudioRepeater.Core`: Pure domain models, audio formats, DSP algorithms (Kaiser-Sinc resampler, TPDF dither, channel matrix, soft-knee limiter, PI watermark controller), graph definitions, and preset models.
2. `NodeAudioRepeater.Engine`: WASAPI streaming clients, SPSC lock-free ring buffers with backlog trimming, RCU compiler, chunked quantum audio graph execution engine with active Overrun/Underrun (XRun) protection, and device enumerators.
3. `NodeAudioRepeater.App`: WPF desktop interface (MVVM), interactive graph canvas with live Minimap, context menus, full graph-free table configuration studio, DSL rule editor, application settings manager (with Windows Registry auto-start), and dark DAW visual theme.
4. `NodeAudioRepeater.Tests`: xUnit automated test suite verifying Core DSP, Engine streaming, 64/128-sample quantum stability, XRun protection, graph compilation, preset serialization, and UI ViewModels.

### Data & Control Flow
- **Theme & Controls (R1)**: Global resource dictionary in `App.xaml` provides custom dark `ControlTemplate` for `ComboBox`, `ContextMenu`, `MenuItem`, `CheckBox`, `Slider`, `RadioButton`, `TextBox`, `ScrollBar`, and `Peak VU Meter`.
- **Interactive Audio Device & Format Routing (R2)**: `NodeViewModel` exposes device selection collections, current selected device, sample rate, bit depth, channel count, buffer size, quality mode, limiter, exclusive mode, and mute state. `AudioGraphEngine.SynchronizeStreamClients()` detects device ID, format, or stream config changes, safely swapping out the running stream client without stopping unrelated routes.
- **Responsive Layout, Minimap & Canvas Navigation (R3)**: `MainWindow.xaml` toolbar uses `WrapPanel` grouping into 6 responsive clusters. `GraphCanvas` is mounted in a clipped viewport Grid with `TransformGroup` (`ScaleTransform` clamped [0.5, 2.0] and `TranslateTransform`), floating Zoom HUD, and interactive `Minimap` (`MinimapScale = 0.08`).
- **Full Graph-Free Table Studio & Context Menus (R4)**: Table view mode provides two interactive DataGrids (`NodesDataGrid` for full node/device/format/channel configuration and `RoutesDataGrid` with a quick route builder) alongside the DSL editor. Right-click context menus operate on the canvas, node cards, and connection wires.
- **64/128-Sample Quantum Stability & XRun Protection (R5)**: `RcuPlanCompiler` allocates scratch pools sized for both low-latency quantums and WASAPI Shared Mode bursts. `AudioGraphEngine` executes quantum-chunked blocks, while `CaptureStep` and `LockFreeSpscRingBuffer` enforce overrun backlog trimming with 32-sample crossfades and underrun packet-loss concealment (PLC) exponential decay.
- **Application Settings & Windows Auto-Start (R6)**: `AppSettingsService` persists user preferences to `%APPDATA%\NodeAudioRepeater\app_settings.json` and synchronizes Windows startup registration in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

## Feature Inventory
| # | Feature | Description | Milestone | Status |
|---|---------|-------------|-----------|--------|
| F1 | Custom Dark ComboBox ControlTemplate | Full dark ControlTemplate for ComboBox & ComboBoxItem (#18181C/#222228, border #383844, vector chevron arrow, hover #2E2E3A, selection #00D2FF) | M1 | COMPLETED |
| F2 | DAW Slider & Fader Styling | 4px slim track, dark graphite thumb with cyan notch indicator, seamless volume adjustment | M1 | COMPLETED |
| F3 | DAW Segmented Pill RadioButtons | Segmented pill toggle buttons for switching between Graph Canvas and String/Table Studio view modes | M1 | COMPLETED |
| F4 | Dark TextBox Styling & Caret Fix | High-contrast CaretBrush (#00D2FF) and dark background (#141418) for DSL rule editor | M1 | COMPLETED |
| F5 | Slim DAW ScrollBars | 6-7px dark thumb and track scrollbar style replacing 17px gray OS scrollbar | M1 | COMPLETED |
| F6 | Peak VU Meter Full-Width Gradient | Real-time post-fader peak meter filling 100% of container (240px) with emerald->amber->red gradient | M1 | COMPLETED |
| F7 | Input Node Capture Device Dropdown | Dropdown ComboBox on InputDeviceNode card displaying all available active capture devices | M2 | COMPLETED |
| F8 | Output Node Render Device Dropdown | Dropdown ComboBox on OutputDeviceNode card displaying all available active render devices | M2 | COMPLETED |
| F9 | Dynamic WASAPI Stream Client Reconfiguration | Dynamic client recreation in AudioGraphEngine when DeviceId, format, or buffer changes on active node | M2 | COMPLETED |
| F10 | Preset Device Resolution & Position Restore | Restoring portable device resolutions and node (X,Y) coordinates during preset load | M2 | COMPLETED |
| F11 | Device Hotplug Synchronization | Subscribing to device added/removed/state changed events to keep device lists fresh | M2 | COMPLETED |
| F12 | Responsive Toolbar with WrapPanel | 6 logical clusters in WrapPanel preventing button and badge truncation from 900x600 to 4K | M3 | COMPLETED |
| F13 | Canvas Zoom & Pan Transforms | ScaleTransform (0.5x to 2.0x) and TranslateTransform with cursor-anchored wheel zoom and drag-to-pan | M3 | COMPLETED |
| F14 | Floating Canvas Zoom HUD | Zoom controls (+, -, %, 1:1 reset, minimap toggle) on canvas overlay | M3 | COMPLETED |
| F15 | Safe GridSplitter MinWidth Constraints | MinWidth="320" on DSL Editor and MinWidth="420" on Table Studio preventing collapse | M3 | COMPLETED |
| F16 | Interactive Canvas Minimap | Bottom-left scaled minimap displaying all nodes and active viewport frame with click/drag camera panning | M4 | COMPLETED |
| F17 | Full Graph-Free Table Configuration Studio | Complete Nodes DataGrid + Quick Route Builder + Routes DataGrid allowing full setup without the graph | M4 | COMPLETED |
| F18 | Right-Click Context Menus (ПКМ) | Dark DAW ContextMenus for Canvas, Node Cards (Mute, 100%, Duplicate, Disconnect, Delete), and Wires | M4 | COMPLETED |
| F19 | Per-Node Quality, Format & Channel Controls | Direct controls for SampleRate, BitDepth, Channels (1/2/6/8), QualityMode, Mute, Limiter, and ExclusiveMode | M4 | COMPLETED |
| F20 | Populate All System Inputs & Outputs | One-click discovery and structured layout of all active system capture and render endpoints | M4 | COMPLETED |
| F21 | 64/128-Sample Quantum Chunking & XRun Guard | Eliminates dropouts/overruns at 64 & 128 samples via quantum chunking, backlog crossfade trim, and PLC decay | M4 | COMPLETED |
| F22 | Application Settings & Windows Auto-Start | Settings modal with Windows Registry Run auto-start, auto-run engine, start minimized, and XRun toggle | M4 | COMPLETED |

## Milestones
| # | Name | Scope | Dependencies | Status |
|---|------|-------|-------------|--------|
| M1 | Premium Dark DAW Theme & Custom Controls | ComboBox, Slider, RadioButton, TextBox, ScrollBar, ContextMenu, CheckBox, Peak VU meter | None | COMPLETED |
| M2 | Interactive Device Selection & Dynamic WASAPI | Node card ComboBoxes, AudioGraphEngine client swap, preset resolution, hotplug | M1 | COMPLETED |
| M3 | Responsive Layout, Canvas Zoom & Pan, Minimap | WrapPanel toolbar, Canvas Zoom & Pan matrix, HUD, Minimap, MinWidth protections | M1 | COMPLETED |
| M4 | Table Studio, Context Menus, XRun Guard & Settings | Graph-free Table Studio, RMB menus, 64/128 sample fix, XRun protection, App Settings | M1, M2, M3 | COMPLETED |