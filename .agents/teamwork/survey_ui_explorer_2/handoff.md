# Handoff Report: Requirement R2 Architecture Survey

**Explorer**: `survey_ui_explorer_2`  
**Working Directory**: `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\survey_ui_explorer_2`  
**Target Milestone**: Requirement R2 — Audio Device Routing Architecture & In-Node Selection  
**Handoff Type**: Hard  

---

## 1. Observation

1. **Node Card Device Display is Static**:
   In `src/NodeAudioRepeater.App/MainWindow.xaml` (line 244):
   ```xml
   <!-- Device Name / Role -->
   <TextBlock Text="{Binding DeviceDisplayName}" FontSize="10" Foreground="{StaticResource TextSecondaryBrush}" TextTrimming="CharacterEllipsis" Margin="0,0,0,6"/>
   ```
   The device display is an uneditable, read-only `TextBlock`. There is no ComboBox on the node card. In addition, lines 260–270 display a "Качество:" (`QualityMode`) ComboBox unconditionally on all node cards, including input and output hardware devices.

2. **Audio Graph Engine Re-Uses Stale Clients on Device Change**:
   In `src/NodeAudioRepeater.Engine/Graph/AudioGraphEngine.cs` (lines 212–226 & lines 228–243):
   ```csharp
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
   `_activeClients` is keyed by `node.Id` (`"in-mic"`). When a user changes the underlying device from Device A to Device B, `node.Id` remains unchanged. `_activeClients.TryGetValue(node.Id, out var client)` returns `true` with the existing client for Device A. The engine does NOT compare `client.Device.Id` to `node.DeviceId`, so Device B is never initialized and the engine continues streaming from Device A.

3. **Preset Manager Resolution Ignored in App**:
   In `src/NodeAudioRepeater.App/ViewModels/MainViewModel.cs` (lines 694–729):
   `_presetManager.LoadFromFile(filePath, out var report);` produces `report.DeviceResolutions` via `DeviceResolver.Resolve()`. However, `MainViewModel.LoadPreset()` directly executes `dto.ToGraphModel()` and maps raw `inDev.DeviceId`, ignoring `report.DeviceResolutions`. Furthermore, line 710 hardcodes `new NodeViewModel(..., 100, 100)`, discarding `node.PositionX` and `node.PositionY`.

4. **Available Device Collections Already Exist in MainViewModel**:
   In `src/NodeAudioRepeater.App/ViewModels/MainViewModel.cs` (lines 45–46, 211–220):
   ```csharp
   public ObservableCollection<AudioDeviceInfo> AvailableCaptureDevices { get; } = [];
   public ObservableCollection<AudioDeviceInfo> AvailableRenderDevices { get; } = [];
   ```
   `RefreshDevices()` populates them from `_audioService.GetCaptureDevices()` and `_audioService.GetRenderDevices()`. However, `MainViewModel` does not currently hook `_audioService.DeviceEnumerator.DeviceStateChanged` or `DeviceAdded` / `DeviceRemoved` for automated hotplug updates.

5. **Test Suite Baseline**:
   Execution of `dotnet test -c Release`:
   Passed: 365, Failed: 0, Skipped: 0. Duration: ~6s.

---

## 2. Logic Chain

1. **From Observation 1**: Because the card template in `MainWindow.xaml` uses only a `TextBlock Text="{Binding DeviceDisplayName}"`, users have no interactive mechanism to choose an audio device on the node. Replacing this `TextBlock` with conditional ComboBoxes bound to `AvailableCaptureDevices` (for `InputDeviceNode`) and `AvailableRenderDevices` (for `OutputDeviceNode`), and hiding the `QualityMode` ComboBox on device nodes, will satisfy Requirement R2's visual contract.
2. **From Observation 2**: When the user selects a new device in the ComboBox, `NodeViewModel.DeviceId` changes, firing `OnChanged` -> `MainViewModel.OnGraphModified()` -> `AudioGraphEngine.SetGraph()`. However, because `SynchronizeStreamClients()` checks only `_activeClients.TryGetValue(node.Id, out var client)`, it fails to recreate the client when `client.Device.Id != node.DeviceId`. Adding a check to detect device/format mismatch and disposing/recreating the stream client resolves this bug, enabling seamless dynamic switching without application restart.
3. **From Observation 3**: Presets saved with specific hardware GUIDs will fail or produce missing device errors when opened on machines with different audio hardware. Using `report.DeviceResolutions` in `MainViewModel.LoadPreset()` will seamlessly rebind nodes to matching physical devices by friendly name or default role fallback.
4. **From Observation 4**: Binding the ComboBoxes directly to `DataContext.AvailableCaptureDevices` and `DataContext.AvailableRenderDevices` (via `RelativeSource={RelativeSource AncestorType=Window}`) enables immediate population of all available hardware endpoints. Adding a hotplug event subscription keeps these collections synchronized with Windows hardware state.

---

## 3. Caveats

- **Exclusive vs Shared Mode WASAPI**: When switching devices dynamically in Exclusive mode, another application may hold an exclusive lock on the newly selected endpoint (`AUDCLNT_E_DEVICE_IN_USE`). The implementation should gracefully catch WASAPI errors and fallback to shared mode or mock client with a status message rather than crashing.
- **Sample Rate / Channel Count Changes**: When switching from a 44.1 kHz mono microphone to a 48 kHz stereo input, `RcuPlanCompiler` will reconfigure resamplers and channel matrix steps. As noted in Section 5.3, the compiler must allocate a new SPSC ring buffer if the channel count differs from the previous buffer.

---

## 4. Conclusion

The architecture of `NodeAudioRepeater` is exceptionally well-structured and already contains the foundational models, device enumerators, and RCU compiler required for dynamic audio routing. The missing capabilities required for R2 are isolated to:
1. Adding ComboBox controls in `MainWindow.xaml` with bindings to `AvailableCaptureDevices` / `AvailableRenderDevices`.
2. Adding helper properties (`IsInputDevice`, `IsOutputDevice`, `IsMixerNode`) and format update logic in `NodeViewModel.cs` / `MainViewModel.cs`.
3. Fixing `AudioGraphEngine.SynchronizeStreamClients()` to detect `DeviceId` or format changes and reinitialize stream clients dynamically.
4. Utilizing `report.DeviceResolutions` in `MainViewModel.LoadPreset()` to restore presets portably.

---

## 5. Verification Method

Independent verification can be executed as follows:

1. **Verify Code Locations**:
   - Inspect `MainWindow.xaml` lines 243–270 (`TextBlock` vs `ComboBox`).
   - Inspect `AudioGraphEngine.cs` lines 212–243 (`SynchronizeStreamClients` key check).
   - Inspect `MainViewModel.cs` lines 700–735 (`LoadPreset` ignoring `report.DeviceResolutions`).
2. **Run Existing Automated Tests**:
   ```pwsh
   dotnet test -c Release
   ```
   Confirms 365 tests pass.
3. **Post-Implementation Invalidation Condition**:
   - If changing `DeviceId` on an active node does not trigger disposal of the old `IAudioStreamClient` and invocation of `_clientFactory` with the new `AudioDeviceInfo`, the fix in `AudioGraphEngine.SynchronizeStreamClients()` is incomplete.
