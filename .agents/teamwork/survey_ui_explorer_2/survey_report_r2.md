# Survey Report: Audio Device Routing Architecture (Requirement R2)

**Document**: `survey_report_r2.md`  
**Explorer**: `survey_ui_explorer_2`  
**Date**: 2026-10-16  
**Status**: Completed  
**Integrity Mode**: Read-Only Analysis / Development  

---

## 1. Executive Summary

Requirement R2 requires interactive, direct audio device selection directly on node cards:
- **`InputDeviceNode`**: ComboBox displaying all active capture endpoints (microphones, line inputs, virtual cables).
- **`OutputDeviceNode`**: ComboBox displaying all active render endpoints (headphones, speakers, virtual outputs).
- **On Device Change**: Instant update of `DeviceId` and `DeviceDisplayName`, dynamic live WASAPI endpoint reinitialization without application restart or playback interruption, and full synchronization with the DSL script view and the tabular routing table.
- **Preset & DSL Persistence**: Robust persistence and resolution of device identifiers, friendly display names, and graceful handling of missing or disconnected hardware.

### Key Investigation Discoveries:
1. **Node Card View Lacks Interactive Device Selection**: `MainWindow.xaml` (line 244) currently renders `DeviceDisplayName` as a static, read-only `TextBlock`. There is no ComboBox on the node cards for choosing audio hardware. Furthermore, the "Quality Mode" ComboBox (meant for repeaters/mixers) is currently displayed unconditionally on all nodes including hardware endpoints.
2. **Critical Audio Engine Defect in Dynamic Device Switching**: In `AudioGraphEngine.SynchronizeStreamClients()` (lines 214–243), active stream clients in `_activeClients` are keyed strictly by `node.Id` (e.g. `"in-mic"`). When a user changes the underlying device from Device A to Device B, `node.Id` remains the same. The engine checks `if (!_activeClients.TryGetValue(node.Id, out var client))` — which evaluates to `true` — and skips creating the new stream client! As a result, the audio engine **continues streaming from the old hardware device** and ignores the device change unless the application is restarted.
3. **Preset Manager Resolution Report Ignored in App**: `PresetManager.ImportFromJson()` runs a sophisticated 4-tier device resolver (`DeviceResolver.Resolve`: exact GUID match, friendly name fallback, default role fallback, missing placeholder). However, `MainViewModel.LoadPreset()` ignores `report.DeviceResolutions` and directly instantiates `dto.ToGraphModel()` using raw saved GUIDs, breaking portable preset loading across different machines.
4. **Device Enumeration Infrastructure is Robust**: `DeviceEnumerator` (`NAudio.CoreAudioApi`) provides full enumeration of active capture and render devices with format probing and COM hotplug event subscriptions (`DeviceAdded`, `DeviceRemoved`, `DeviceStateChanged`). `MainViewModel` already maintains `AvailableCaptureDevices` and `AvailableRenderDevices`, making ComboBox binding straightforward.

---

## 2. Modeling & View of `InputDeviceNode` and `OutputDeviceNode`

### 2.1 Core Graph Layer (`src/NodeAudioRepeater.Core/Graph/Nodes/`)
- **`InputDeviceNode`** (`InputDeviceNode.cs`):
  - Derives from `AudioNode`.
  - `NodeType` = `AudioNodeType.InputDevice`.
  - Properties: `DeviceId { get; init; }`, `AdapterName { get; init; }`, `DeviceFormat { get; init; }`, `StreamConfig { get; init; }`, `QualityMode { get; set; } = AutoBestSource`.
  - Topology: 0 input pins, 1 default output pin (`DefaultOutputPin`: `"out-0"`, `"Capture Out"`, `allowMultiple: true`).
- **`OutputDeviceNode`** (`OutputDeviceNode.cs`):
  - Derives from `AudioNode`.
  - `NodeType` = `AudioNodeType.OutputDevice`.
  - Properties: `DeviceId { get; init; }`, `AdapterName { get; init; }`, `DeviceFormat { get; init; }`, `StreamConfig { get; init; }`.
  - Topology: 1 default input pin (`DefaultInputPin`: `"in-0"`, `"Render In"`, `allowMultiple: true`), 0 output pins.
- **`AudioNode`** (`AudioNode.cs`):
  - Common base providing `Id`, `Name`, `PositionX`, `PositionY`, `Volume` (0.0 to 2.0 fader with dB conversion), `IsMuted`, and pin management (`InputPins`, `OutputPins`).

*Observation*: In Core, `DeviceId`, `AdapterName`, `DeviceFormat`, and `StreamConfig` use `{ get; init; }`. The graph model is reconstructed whenever `MainViewModel.BuildCoreGraphModel()` is called.

### 2.2 ViewModel Layer (`src/NodeAudioRepeater.App/ViewModels/NodeViewModel.cs`)
- `NodeViewModel` acts as the unified ViewModel for all node types:
  - Backing fields: `_deviceId`, `_deviceDisplayName`, `_nodeType`, `_name`, `_volume`, `_isMuted`, `_sampleRate`, `_bitDepth`, `_channels`, `_bufferFrameSize`, `_qualityMode`, `_peakLevel`.
  - Pin layout initialized in `InitializePins()`:
    - `InputDevice`: 1 output pin (`out-main`).
    - `OutputDevice`: 1 input pin (`in-main`).
    - `Mixer`: 2 input pins (`in-1`, `in-2`), 2 output pins (`out-1`, `out-2`).
  - `OnChanged` Action callback: invoked when any property changes, notifying `MainViewModel.OnGraphModified()`.
  - Gaps in `NodeViewModel`:
    - Does not expose `IsInputDevice`, `IsOutputDevice`, or `IsMixerNode` boolean helper properties for clean XAML binding.
    - When `DeviceId` changes, `NodeViewModel` does not update `DeviceDisplayName` or update format (`SampleRate`, `BitDepth`, `Channels`) from the newly selected device.

### 2.3 View Layer (`src/NodeAudioRepeater.App/MainWindow.xaml`)
- Lines 161–285: `ItemsControl ItemsSource="{Binding Nodes}"` rendered inside `Canvas x:Name="GraphCanvas"`.
- Node Card Template Structure:
  - `Row 0` (Header): Type badge (`NodeTypeToBadgeTextConverter`), editable node title (`TextBox Text="{Binding Name}"`), delete button (`OnDeleteNodeClick`).
  - `Row 1` (VU Meter): Peak level bar (`Border Width="{Binding PeakLevelWidthPercent}"`).
  - `Row 2` (Pins): Left column for `InputPins`, right column for `OutputPins`.
  - `Row 3` (Controls):
    - **Line 244**: `<TextBlock Text="{Binding DeviceDisplayName}" FontSize="10" Foreground="{StaticResource TextSecondaryBrush}" TextTrimming="CharacterEllipsis" Margin="0,0,0,6"/>`
    - Line 247–257: Volume Slider and percentage badge.
    - Line 260–270: "Качество:" ComboBox (`QualityMode`) — rendered for all nodes regardless of type!
    - Line 273–279: Format string (Hz, bits, channels).

---

## 3. Enumeration & Retrieval of Active Audio Devices

### 3.1 WASAPI / Core Audio Enumeration Pipeline
```
[Windows Audio Service / MMDevice API]
                 │
                 ▼
[NAudio.CoreAudioApi.MMDeviceEnumerator]
                 │
                 ▼
[NodeAudioRepeater.Engine.Wasapi.DeviceEnumerator]  <── Implements IAudioDeviceEnumerator
                 │
                 ▼
[NodeAudioRepeater.App.Services.DesktopAudioService]
                 │
                 ▼
[NodeAudioRepeater.App.ViewModels.MainViewModel]
  ├── AvailableCaptureDevices (ObservableCollection<AudioDeviceInfo>)
  └── AvailableRenderDevices (ObservableCollection<AudioDeviceInfo>)
```

1. **`DeviceEnumerator` (`NodeAudioRepeater.Engine/Wasapi/DeviceEnumerator.cs`)**:
   - Uses `MMDeviceEnumerator.EnumerateAudioEndPoints(flow, DeviceState.Active)` for `DataFlow.Capture` and `DataFlow.Render`.
   - Queries `audioClient.MixFormat` to obtain native sample rate, bit depth, and channel count.
   - Probes exclusive mode compatibility via `client.IsFormatSupported(AudioClientShareMode.Exclusive, mixFormat)`.
   - Encapsulates details into `AudioDeviceInfo`:
     - `Id`: Windows endpoint GUID string (e.g., `{0.0.1.00000000}.{...}`).
     - `Name`: Friendly device name (e.g. `"Microphone (Realtek High Definition Audio)"`).
     - `AdapterName`: Physical device name.
     - `Flow`: `Capture` or `Render`.
     - `DefaultFormat`: `AudioFormat` (SampleRate, BitDepth, Channels, Encoding).
     - `SupportsExclusive`: Boolean.
   - Listens to Windows COM notifications via `MMDeviceNotificationClient`: `DeviceAdded`, `DeviceRemoved`, `DeviceStateChanged`, `DefaultDeviceChanged`.
2. **`DesktopAudioService` (`NodeAudioRepeater.App/Services/DesktopAudioService.cs`)**:
   - `GetCaptureDevices()`: returns `_deviceEnumerator.GetActiveDevices(capture: true).ToList()`.
   - `GetRenderDevices()`: returns `_deviceEnumerator.GetActiveDevices(capture: false).ToList()`.
3. **`MainViewModel` (`NodeAudioRepeater.App/ViewModels/MainViewModel.cs`)**:
   - `AvailableCaptureDevices` and `AvailableRenderDevices` are public `ObservableCollection<AudioDeviceInfo>`.
   - Populated in `RefreshDevices()`.
   - Used when adding initial or new nodes (`AddInputNode()`, `AddOutputNode()`).
   - **Hotplug Gap**: `MainViewModel` currently does not subscribe to `_deviceEnumerator.DeviceStateChanged` or `DeviceAdded` / `DeviceRemoved`. Subscribing on the UI Dispatcher allows the ComboBoxes to automatically update when a USB headset or microphone is plugged or unplugged during runtime.

---

## 4. In-Node Device Selection: ComboBox Integration

### 4.1 UI Layout Design on Node Cards
Under `Row 3` (Controls) in the node card `DataTemplate` in `MainWindow.xaml`:

```xml
<!-- 1. For Capture Node: Capture Device ComboBox -->
<Grid Margin="0,0,0,6" Visibility="{Binding IsInputDevice, Converter={StaticResource BooleanToVisibilityConverter}}">
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="*"/>
    </Grid.ColumnDefinitions>
    <TextBlock Grid.Column="0" Text="Устройство:" FontSize="10" Foreground="{StaticResource TextSecondaryBrush}" Margin="0,0,6,0" VerticalAlignment="Center"/>
    <ComboBox Grid.Column="1"
              ItemsSource="{Binding DataContext.AvailableCaptureDevices, RelativeSource={RelativeSource AncestorType=Window}}"
              SelectedValue="{Binding DeviceId, Mode=TwoWay}"
              SelectedValuePath="Id"
              DisplayMemberPath="Name"
              FontSize="10" Height="24"/>
</Grid>

<!-- 2. For Render Node: Render Device ComboBox -->
<Grid Margin="0,0,0,6" Visibility="{Binding IsOutputDevice, Converter={StaticResource BooleanToVisibilityConverter}}">
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="*"/>
    </Grid.ColumnDefinitions>
    <TextBlock Grid.Column="0" Text="Устройство:" FontSize="10" Foreground="{StaticResource TextSecondaryBrush}" Margin="0,0,6,0" VerticalAlignment="Center"/>
    <ComboBox Grid.Column="1"
              ItemsSource="{Binding DataContext.AvailableRenderDevices, RelativeSource={RelativeSource AncestorType=Window}}"
              SelectedValue="{Binding DeviceId, Mode=TwoWay}"
              SelectedValuePath="Id"
              DisplayMemberPath="Name"
              FontSize="10" Height="24"/>
</Grid>

<!-- 3. Quality Mode ComboBox (Restricted to Mixers Only) -->
<Grid Margin="0,0,0,4" Visibility="{Binding IsMixerNode, Converter={StaticResource BooleanToVisibilityConverter}}">
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="*"/>
    </Grid.ColumnDefinitions>
    <TextBlock Grid.Column="0" Text="Качество:" FontSize="10" Foreground="{StaticResource TextSecondaryBrush}" Margin="0,0,6,0" VerticalAlignment="Center"/>
    <ComboBox Grid.Column="1"
              ItemsSource="{Binding DataContext.AvailableQualityModes, RelativeSource={RelativeSource AncestorType=Window}}"
              SelectedItem="{Binding QualityMode, Mode=TwoWay}"
              FontSize="10" Height="22"/>
</Grid>
```

### 4.2 ViewModel Support in `NodeViewModel.cs`
Add boolean flags for template switching:
```csharp
public bool IsInputDevice => _nodeType == AudioNodeType.InputDevice;
public bool IsOutputDevice => _nodeType == AudioNodeType.OutputDevice;
public bool IsMixerNode => _nodeType == AudioNodeType.Mixer;
```

When `DeviceId` is changed in `NodeViewModel`:
```csharp
public string DeviceId
{
    get => _deviceId;
    set
    {
        if (SetProperty(ref _deviceId, value))
        {
            OnDeviceChanged?.Invoke(this, value);
            OnChanged?.Invoke();
        }
    }
}
```
In `MainViewModel`, `OnDeviceChanged` resolves the new `AudioDeviceInfo` from `AvailableCaptureDevices` or `AvailableRenderDevices`, and updates:
1. `node.DeviceDisplayName = dev.Name;`
2. `node.SampleRate = dev.DefaultFormat.SampleRate;`
3. `node.BitDepth = dev.DefaultFormat.BitDepth;`
4. `node.Channels = dev.DefaultFormat.Channels;`
This ensures all UI indicators (sample rate badge, channel count, device name) update in lockstep immediately.

---

## 5. Dynamic WASAPI Reinitialization & Engine Synchronization

### 5.1 Call Chain on Device Selection
```
User selects new device in ComboBox
                 │
                 ▼
NodeViewModel.DeviceId setter fires
                 │
                 ▼
MainViewModel.OnGraphModified()
                 ├──> SyncGraphToDslAndTable()
                 │       ├── Rebuilds DSL script text with new DeviceId
                 │       └── Rebuilds RouteRows with updated target device names & formats
                 │
                 └──> ApplyGraphToEngine()
                         ├── DesktopAudioService.ApplyGraph()
                         └── AudioGraphEngine.SetGraph()
                                 ├── RcuPlanCompiler.Compile()
                                 ├── PlanReclamationCoordinator.SwapPlan()
                                 └── SynchronizeStreamClients() ⚠️ (DEFECT HERE)
```

### 5.2 Defect Analysis in `AudioGraphEngine.SynchronizeStreamClients()`
In `src/NodeAudioRepeater.Engine/Graph/AudioGraphEngine.cs` (lines 201–244):
```csharp
// Current code:
foreach (var node in requiredCaptureNodes)
{
    if (!_activeClients.TryGetValue(node.Id, out var client))
    {
        var devInfo = new AudioDeviceInfo(node.DeviceId, node.Name, true, node.DeviceFormat, node.StreamConfig.ExclusiveMode);
        client = _clientFactory(devInfo, node.StreamConfig);
        _activeClients[node.Id] = client;
    }

    if (!client.IsRunning)
    {
        string nodeId = node.Id;
        client.Start((buf, frames, ch) => HandleCaptureCallback(nodeId, buf, frames, ch));
    }
}
```

**The Bug**:
- If `node.Id` is `"in-mic"` and previously streamed from Device 1:
- User picks Device 2 in the ComboBox.
- `_activeClients.TryGetValue("in-mic", out var client)` is **`true`**!
- The code never checks if `client.Device.Id != node.DeviceId` or if format changed!
- The existing client for Device 1 remains running; Device 2 is never opened.

**The Fix**:
In `SynchronizeStreamClients()`, evaluate whether the existing client matches the requested device and format:
```csharp
// For Capture Nodes:
foreach (var node in requiredCaptureNodes)
{
    if (_activeClients.TryGetValue(node.Id, out var existingClient))
    {
        bool needsRecreation =
            !string.Equals(existingClient.Device.Id, node.DeviceId, StringComparison.OrdinalIgnoreCase) ||
            !existingClient.Config.TargetFormat.Equals(node.DeviceFormat) ||
            existingClient.Config.BufferFrameSize != node.StreamConfig.BufferFrameSize;

        if (needsRecreation)
        {
            try { existingClient.Stop(); existingClient.Dispose(); } catch { }
            _activeClients.TryRemove(node.Id, out _);
            existingClient = null;
        }
    }

    if (!_activeClients.TryGetValue(node.Id, out var client))
    {
        var devInfo = new AudioDeviceInfo(node.DeviceId, node.Name, true, node.DeviceFormat, node.StreamConfig.ExclusiveMode);
        client = _clientFactory(devInfo, node.StreamConfig);
        _activeClients[node.Id] = client;
    }

    if (!client.IsRunning)
    {
        string nodeId = node.Id;
        client.Start((buf, frames, ch) => HandleCaptureCallback(nodeId, buf, frames, ch));
    }
}

// For Render Nodes: Apply identical check!
```

### 5.3 Lock-Free Buffer Swap and Glitch Elimination
- `PlanReclamationCoordinator.SwapPlan()` performs a thread-safe atomic swap of the `GraphExecutionPlan`.
- If channel count changes between devices (e.g. switching from 1-channel mic to 2-channel line in), `RcuPlanCompiler` must allocate a fresh ring buffer instead of reusing a mismatched channel buffer from `previousPlan.GetCaptureBuffer(node.Id)`.

---

## 6. JSON Preset Saving/Loading & DSL Text Synchronization

### 6.1 JSON Presets (`PresetManager.cs`, `PresetMappingExtensions.cs`)
- **Saving**:
  - `graph.ToPresetDto()` serializes each node to `NodePresetDto`:
    - `Id`: string
    - `Type`: `NodeTypeDto.InputDevice` or `OutputDevice`
    - `Name`: Node name
    - `DeviceId`: Windows endpoint GUID
    - `Format`: `AudioFormatDto` (SampleRate, BitDepth, Channels, Encoding)
    - `BufferSize`: Buffer frames
    - `Position`: `(X, Y)` canvas coordinates
  - Preserves exact device IDs and graph wiring.
- **Loading & Resolution**:
  - `PresetManager.ImportFromJson()` executes `DeviceResolver.Resolve()` against currently connected audio devices:
    1. **ExactMatch**: Device with same GUID is present.
    2. **FriendlyNameFallback**: GUID changed (e.g., different USB port or different machine), but device with matching name/adapter is available.
    3. **RoleFallback**: Maps capture to default recording device, render to default playback device.
    4. **MissingPlaceholder**: Device disconnected; node retained as inactive placeholder.
  - **Gap in `MainViewModel.LoadPreset`**:
    - Lines 701–733: Currently calls `dto.ToGraphModel()` directly with raw preset GUIDs, ignoring `report.DeviceResolutions`.
    - Fix: In `LoadPreset()`, iterate over `report.DeviceResolutions.Resolutions`. If a resolved device exists, bind `vm.DeviceId = res.MatchedDevice.Id` and `vm.DeviceDisplayName = res.MatchedDevice.Name`.
    - Also fix: Use `node.PositionX` and `node.PositionY` instead of hardcoded `(100, 100)` when creating `NodeViewModel`.

### 6.2 DSL String View (`StringDslService.cs`)
- **Formatting to DSL** (`FormatGraphToDsl`):
  ```
  NODE: in-mic | Name="Микрофон" | Type=Input | DeviceId="{0.0.1.00000000}.{...}" | Rate=48000 | Bits=24 | Ch=2 | Buffer=64 | Vol=100% | Pos=(60,100)
  NODE: out-speakers | Name="Динамики" | Type=Output | DeviceId="{0.0.0.00000000}.{...}" | Rate=48000 | Bits=24 | Ch=2 | Buffer=64 | Vol=100% | Pos=(720,100)
  ```
  - Emits `DeviceId` and `Name`.
- **Parsing from DSL** (`ParseDslToGraph` & `ApplyDslText`):
  - Parses `DeviceId="val"`.
  - In `MainViewModel.ApplyDslText()`:
    - Finds matched device from `AvailableCaptureDevices` or `AvailableRenderDevices` by `DeviceId` or friendly name.
    - Sets `vm.DeviceId` and `vm.DeviceDisplayName`.
    - Dynamically updates ComboBox selection and reconfigures active WASAPI stream seamlessly.

### 6.3 Tabular Routing View (`RouteRowViewModel.cs`)
- Tabular matrix rows (`RouteRows`) display:
  - `SourceName`: Bound to Source Node Name (`in-mic`).
  - `TargetName`: Bound to Target Node Name (`out-speakers`).
  - `FormatText`: Derived from target node format.
  - `LatencyText`: Derived from target node buffer frame size and sample rate.
- When a device is changed on a node, `SyncGraphToDslAndTable()` re-evaluates all rows, immediately updating the tabular display.

---

## 7. Concrete Action Plan for Implementation

| Step | Component | Target File | Action Required |
|------|-----------|-------------|-----------------|
| 1 | ViewModel Helpers | `NodeViewModel.cs` | Add `IsInputDevice`, `IsOutputDevice`, `IsMixerNode` boolean properties. Add `Action<NodeViewModel, string>? OnDeviceChanged` hook. |
| 2 | Device Metadata Sync | `MainViewModel.cs` | In `OnDeviceChanged`, look up selected `AudioDeviceInfo` in `AvailableCaptureDevices` or `AvailableRenderDevices`, update `node.DeviceDisplayName`, `SampleRate`, `BitDepth`, `Channels`. |
| 3 | Hotplug UI Refresh | `MainViewModel.cs` | Subscribe to `_audioService.DeviceEnumerator.DeviceStateChanged` (via `Dispatcher.Invoke`) to call `RefreshDevices()` when hardware changes. |
| 4 | Card ComboBox UI | `MainWindow.xaml` | In node card template, replace static `TextBlock` with conditional ComboBoxes for capture and render devices. Restrict `QualityMode` ComboBox to mixers only. |
| 5 | WASAPI Dynamic Reconfig | `AudioGraphEngine.cs` | In `SynchronizeStreamClients()`, check if existing client matches `node.DeviceId` and format. If mismatched, stop, dispose, and recreate with new device. |
| 6 | Channel-Safe Buffer Swap | `RcuPlanCompiler.cs` | Ensure ring buffer reuse checks that channel count has not changed; allocate fresh ring buffer if channel count differs. |
| 7 | Preset Device Resolution | `MainViewModel.cs` | In `LoadPreset()`, use `report.DeviceResolutions` to remap device IDs and friendly names, and restore saved node positions `(node.PositionX, node.PositionY)`. |
| 8 | Regression Verification | Test Suite | Verify all 365+ tests pass (`dotnet test -c Release`), and add unit tests verifying dynamic device change and client recreation. |

---
**End of Survey Report R2**
