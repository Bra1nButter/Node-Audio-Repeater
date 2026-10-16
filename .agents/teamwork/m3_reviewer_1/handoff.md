# Milestone 3 Architecture & Graph Model Review Report

**Reviewer**: `m3_reviewer_1` (Reviewer & Adversarial Critic)  
**Date**: 2026-10-16  
**Verdict**: `REQUEST_CHANGES`

---

## Review Summary

**Verdict**: `REQUEST_CHANGES`  
**Overall Risk Assessment**: `HIGH`

The Milestone 3 implementation establishes a clean, high-performance architecture for the dynamic M:N audio routing graph model, Native AOT source-generated JSON persistence, speculative BFS cycle prevention, Kahn's topological sort, lock-free SPSC ring buffers, and 4-stage device fallback resolution.

**Integrity Check**: PASSED. No hardcoded test outputs, facade methods, or bypassed tasks were found. All components contain genuine, production-grade logic. Build is clean (0 warnings, 0 errors under `--warnaserror`), and all 324 automated tests pass.

**However**, adversarial stress testing and code analysis revealed a **Critical Defect** in the flat execution plan compiler (`RcuPlanCompiler.cs`): in 1:N fan-out (splitting) topologies with passthrough formats, route links mutate the source buffer slot in-place. This causes severe cross-talk: link volumes compound across sibling routes (`gain1 * gain2`), and muting any split route silences all subsequent sibling routes originating from that source node. This directly violates Requirement R2 (independent route-level volume faders and clean 1:N splitting).

---

## 1. Observation

### Exact Commands and Execution Outputs
1. **Compilation Command**:
   `dotnet build NodeAudioRepeater.sln -c Release --warnaserror`
   *Result*:
   ```text
   Сборка успешно завершена.
       Предупреждений: 0
       Ошибок: 0
   Прошло времени 00:00:01.36
   ```
   Exit Code: 0.

2. **Test Suite Execution Command**:
   `dotnet test NodeAudioRepeater.sln -c Release --verbosity normal`
   *Result*:
   ```text
   Тестовый запуск выполнен.
   Всего тестов: 324
        Пройдено: 324
        Ошибок: 0
    Пропущено: 0
    Общее время: 6,4418 Секунды
   ```
   Exit Code: 0.

### Code Observations

1. **`src/NodeAudioRepeater.Engine/Graph/RcuPlanCompiler.cs` (lines 103-134)**:
   ```csharp
   int processedSlot = sourceSlot;

   // Step A: Resampling if needed
   if (link.ConversionMetadata?.RequiresResampling == true)
   {
       int resampleOutSlot = currentSlot++;
       var resampler = new SincResampler(...);
       ...
       steps.Add(new ResampleStep(link.Id, resampler, null, processedSlot, resampleOutSlot, sourceFormat.Channels));
       processedSlot = resampleOutSlot;
   }

   // Step B: Channel Matrix Mapping if needed
   if (link.ConversionMetadata?.RequiresChannelMapping == true && link.ConversionMetadata.ChannelMatrix != null)
   {
       int matrixOutSlot = currentSlot++;
       steps.Add(new ChannelMatrixStep(link.Id, link.ConversionMetadata.ChannelMatrix, processedSlot, matrixOutSlot));
       processedSlot = matrixOutSlot;
   }

   // Step C: Route Link Volume Smoother
   var linkVolume = ResolveVolumeController(link.Id, link.Volume, link.IsMuted, nodeSampleRate, previousPlan);
   volumeControllers[link.Id] = linkVolume;
   steps.Add(new VolumeStep(link.Id, linkVolume, null, processedSlot, nodeChannels));

   // Step D: Mix/Accumulate into Target Mixer Bus
   steps.Add(new MixStep($"SumTo:{node.Name}", processedSlot, targetMixSlot, nodeChannels, clearDestinationFirst: isFirstSource));
   ```
   - When a link does not require resampling and does not require channel matrix mapping, `processedSlot` remains equal to `sourceSlot`.
   - `VolumeStep` executes `VolumeSmoother.Process` directly on `processedSlot`.

2. **`src/NodeAudioRepeater.Engine/Graph/Steps/VolumeStep.cs` (lines 33-41)**:
   ```csharp
   public void Execute(GraphExecutionContext context)
   {
       Span<float> buffer = context.Pool.GetSlot(_slot, context.FrameCount * _channels);
       _volumeController.Process(buffer, context.FrameCount, _channels);
       _peakLimiter?.Process(buffer, context.FrameCount, _channels);
   }
   ```
   - `VolumeStep` modifies the memory span of `_slot` in-place.

3. **`src/NodeAudioRepeater.Core/Dsp/VolumeSmoother.cs` (lines 90-116)**:
   ```csharp
   if (_isMuted && _mutePhase >= MathF.PI)
   {
       buffer.Slice(0, totalSamples).Clear();
       ...
       return;
   }
   ...
   MultiplyBuffer(buffer.Slice(0, totalSamples), _currentGain);
   ```
   - On mute, `VolumeSmoother.Process` writes zeros across `buffer`.
   - On gain scaling, `MultiplyBuffer` scales `buffer` in-place.

4. **`src/NodeAudioRepeater.Core/Graph/AudioRoutingGraphModel.cs` (lines 141-146)**:
   ```csharp
   if (GraphTopologySorter.PathExists(targetNodeId, sourceNodeId, GetOutgoingNeighborIds))
   {
       throw new CycleDetectedException(sourceNodeId, targetNodeId,
           $"Connecting '{sourceNodeId}' to '{targetNodeId}' creates a directed cycle.");
   }
   ```
   - Correctly tests reachability from `targetNodeId` to `sourceNodeId` using BFS before committing link creation.

5. **`src/NodeAudioRepeater.Core/Serialization/Json/GraphPresetJsonContext.cs` (lines 8-25)**:
   - Annotated with `[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]` and `[JsonSerializable]` attributes covering all DTOs and nested types.

6. **`src/NodeAudioRepeater.Core/Serialization/Devices/DeviceResolver.cs` (lines 51-115)**:
   - Implements 4-stage hierarchy: (1) Exact DeviceId, (2) Friendly/Adapter Name, (3) Default Device Role, (4) Missing Placeholder with non-destructive loading.

---

## 2. Logic Chain

1. **Cycle Prevention & Topological Sorting**:
   - `AudioRoutingGraphModel.Connect` checks if a directed path already exists from `targetNodeId` to `sourceNodeId` via BFS (`GraphTopologySorter.PathExists`). If `targetNodeId` can reach `sourceNodeId`, adding the directed link would form a directed cycle. The exception `CycleDetectedException` is thrown before modifying `_links`.
   - `GraphTopologySorter.Sort` implements Kahn's algorithm using in-degree maps and a FIFO queue, successfully ordering DAGs and detecting feedback loops if unsorted nodes remain.
   - Self-loops are explicitly caught and rejected with `CycleDetectedException`.

2. **JSON Serialization & Device Resolution**:
   - `PresetSerializer` delegates exclusively to `GraphPresetJsonContext.Default`, providing 100% zero-reflection Native AOT serialization.
   - `PresetValidator` verifies schema version, ranges, port directions, endpoint existence, and executes Kahn's algorithm on the preset DTO structure.
   - `DeviceResolver` preserves missing endpoints non-destructively as `MissingPlaceholder`, allowing offline editing of presets created on other machines.

3. **Audio Plan Execution & 1:N Fan-Out Cross-Talk Bug**:
   - In `RcuPlanCompiler.Compile`, intermediate nodes iterate through `incomingLinks`.
   - If `sourceNode` has multiple outgoing links (1:N fan-out), say Link 1 to Sink A and Link 2 to Sink B:
   - When Sink A is processed, if Link 1 has no sample rate conversion or channel mapping, `processedSlot` is assigned `sourceSlot` (the source node's leased slot).
   - `VolumeStep` for Link 1 executes on `sourceSlot`. It mutates `sourceSlot` in-place.
   - Next, when Sink B is processed, Link 2 also has `processedSlot = sourceSlot`.
   - `VolumeStep` for Link 2 executes on `sourceSlot`, which now already contains Link 1's attenuated (or zeroed) data.
   - Consequently, Sink B receives `sourceSlot * Link1.Volume * Link2.Volume`.
   - If Link 1 is muted, `VolumeSmoother` zeros out `sourceSlot`, resulting in Sink B receiving complete silence even if Link 2 is unmuted.

---

## 3. Findings

### [Critical] Finding 1: 1:N Fan-Out Audio Cross-Talk Due to In-Place Buffer Mutation in `RcuPlanCompiler`

- **What**: When a route link does not require resampling or channel matrixing, `RcuPlanCompiler` assigns `processedSlot = sourceSlot` and attaches a `VolumeStep` operating directly on `processedSlot`.
- **Where**: `src/NodeAudioRepeater.Engine/Graph/RcuPlanCompiler.cs`, lines 103-134; `src/NodeAudioRepeater.Engine/Graph/Steps/VolumeStep.cs`, lines 33-41.
- **Why**: `VolumeStep` mutates the scratch buffer span in-place. In a 1:N splitting topology (one source fanning out to multiple mixers/outputs), the first branch's volume smoother mutates the source node's output buffer. Sibling branches subsequently process the already-mutated buffer, compounding gains (`gain_branch1 * gain_branch2`) and muting all sibling branches whenever any branch is muted.
- **Suggestion**:
  In `RcuPlanCompiler.cs`, ensure every link with route-specific processing operates on an isolated scratch slot:
  ```csharp
  int processedSlot = sourceSlot;

  // If no upstream step allocated a dedicated link buffer, allocate one to preserve sourceSlot
  if (link.ConversionMetadata?.RequiresResampling == true)
  {
      int resampleOutSlot = currentSlot++;
      var resampler = new SincResampler(...);
      ownedDisposables.Add(resampler);
      steps.Add(new ResampleStep(link.Id, resampler, null, processedSlot, resampleOutSlot, sourceFormat.Channels));
      processedSlot = resampleOutSlot;
  }
  else if (link.ConversionMetadata?.RequiresChannelMapping == true && link.ConversionMetadata.ChannelMatrix != null)
  {
      int matrixOutSlot = currentSlot++;
      steps.Add(new ChannelMatrixStep(link.Id, link.ConversionMetadata.ChannelMatrix, processedSlot, matrixOutSlot));
      processedSlot = matrixOutSlot;
  }
  else
  {
      // Allocate dedicated link slot and copy sourceSlot so sourceSlot remains untouched for sibling fanout links
      int linkSlot = currentSlot++;
      steps.Add(new MixStep($"Copy:{link.Id}", sourceSlot, linkSlot, nodeChannels, clearDestinationFirst: true));
      processedSlot = linkSlot;
  }

  // Step C: Volume Step safely modifies the dedicated linkSlot
  var linkVolume = ResolveVolumeController(link.Id, link.Volume, link.IsMuted, nodeSampleRate, previousPlan);
  volumeControllers[link.Id] = linkVolume;
  steps.Add(new VolumeStep(link.Id, linkVolume, null, processedSlot, nodeChannels));

  // Step D: Mix into Target Mixer Bus
  steps.Add(new MixStep($"SumTo:{node.Name}", processedSlot, targetMixSlot, nodeChannels, clearDestinationFirst: isFirstSource));
  ```
  Additionally, add unit tests in `tests/NodeAudioRepeater.Tests/Tier1_Feature/ExecutionPlanTests.cs` verifying audio signal independence when 1 source fans out to 2 outputs with different volume and mute settings.

---

### [Minor] Finding 2: String Comparer Inconsistency Between PresetValidator DTO Maps and Graph Model

- **What**: `PresetValidator.cs` initializes `nodeMap`, `portMap`, and `linkIds` using `StringComparer.Ordinal`, whereas `AudioRoutingGraphModel` and `GraphTopologySorter` use `StringComparer.OrdinalIgnoreCase`.
- **Where**: `src/NodeAudioRepeater.Core/Serialization/Validation/PresetValidator.cs`, lines 60-61, 148-149.
- **Why**: Two node IDs differing only by case (e.g., `mic-1` vs `MIC-1`) would be accepted by `PresetValidator` as distinct, but treated as duplicate/identical during graph reconstruction in `AudioRoutingGraphModel` or cycle detection in `DetectCycleKahn`.
- **Suggestion**: Use `StringComparer.OrdinalIgnoreCase` consistently across `PresetValidator.cs` to align with `AudioRoutingGraphModel`.

---

## 4. Verified Claims

| Claim from Worker Report | Verification Method | Status | Notes |
|--------------------------|---------------------|--------|-------|
| Clean compilation with `--warnaserror` | `dotnet build NodeAudioRepeater.sln -c Release --warnaserror` | **PASS** | 0 warnings, 0 errors |
| Test suite passes 324/324 tests | `dotnet test NodeAudioRepeater.sln -c Release --verbosity normal` | **PASS** | All 324 tests pass |
| Speculative BFS cycle prevention | Source inspection & `GraphCycleDetectionTests` | **PASS** | `CycleDetectedException` thrown prior to edge commit |
| Kahn's topological sort | Source inspection & `Milestone3ChallengerStressTests` | **PASS** | Strict linear dependency resolution |
| Zero GC allocations on audio thread | `ExecutionPlanAllocationTests` | **PASS** | 0 bytes allocated over 1,000 blocks |
| SPSC Lock-free ring buffer concurrency | `SpscRingBuffer_ExtremeConcurrencyAndWrapAround_TwoMillionSamples_ZeroLoss` | **PASS** | 2,000,000 samples transferred with 0 drops |
| Native AOT JSON source generation | `PresetSerializationTests` | **PASS** | Zero-reflection serialization working |
| 4-Stage device resolution resilience | `PresetMissingDeviceFallbackScenarioTests` | **PASS** | Exact, Friendly, Role, Placeholder verified |
| 1:N splitting independent link volume | Mathematical & code trace of `RcuPlanCompiler.cs` | **FAIL** | Source buffer mutated in-place causing cross-talk |

---

## 5. Adversarial Challenge & Stress Test Results

### Challenge 1: 1:N Fan-Out Cross-Talk & Muting Bleed
- **Assumption Challenged**: Flat execution plan preserves route link volume isolation during 1:N splitting.
- **Attack Scenario**: Connect 1 Input device to 2 Output devices. Set Link 1 Volume = 0.5 (Muted = true), Link 2 Volume = 1.0 (Muted = false).
- **Blast Radius**: High. In-place mutation of `sourceSlot` in `VolumeStep` causes Link 1's mute to zero out the shared buffer, silencing Link 2 completely.
- **Status**: **FAILED**. Fix required in `RcuPlanCompiler.cs`.

### Challenge 2: Speculative Cycle Detection Under Case Variation and Deep Feedback Loops
- **Assumption Challenged**: Graph cycle detection prevents cycles regardless of identifier casing or path depth.
- **Attack Scenario**: Fuzz 200 random edge connections and multi-hop feedback loops (`node-9 -> node-0`).
- **Blast Radius**: Critical if failed (infinite loops/hangs).
- **Status**: **PASSED**. Graph model cleanly rejects invalid edges while preserving state.

### Challenge 3: Unplugged Hardware Resilience
- **Assumption Challenged**: Presets created with unavailable USB audio hardware load safely without crashing or dropping graph connections.
- **Attack Scenario**: Load preset referencing missing hardware GUIDs.
- **Blast Radius**: Medium (loss of preset state on machine transfer).
- **Status**: **PASSED**. Correctly identified as `MissingPlaceholder`, preserving full node and link topology.

---

## 6. Coverage Gaps & Unverified Items

- **Coverage Gap**: `ExecutionPlanTests` lacked an automated test asserting numeric sample values for 1:N fanout with divergent link gains and mute states.
  - *Risk Level*: High.
  - *Recommendation*: Add a dedicated test `ExecutionPlan_FanOut_MaintainsIndependentLinkVolumesAndMute` in `tests/NodeAudioRepeater.Tests/Tier1_Feature/ExecutionPlanTests.cs`.
- **Unverified Items**: Direct hardware execution on Windows audio drivers with physical USB disconnects during playback (covered via `MockAudioDeviceEnumerator` and `MockAudioStreamClient`).
  - *Reason*: Headless review environment without physical WASAPI audio hardware.

---

## 7. Caveats

- **No caveats**: The codebase was thoroughly reviewed across `src/NodeAudioRepeater.Core/Graph/**`, `src/NodeAudioRepeater.Core/Serialization/**`, `src/NodeAudioRepeater.Engine/Graph/**`, and all related test suites.

---

## 8. Conclusion

Milestone 3 demonstrates outstanding engineering rigor across the graph model, AOT serialization, and lock-free SPSC concurrency. However, due to Finding 1 (`RcuPlanCompiler` in-place buffer mutation during 1:N fanout), the implementation cannot be approved in its current state.

**Verdict: REQUEST_CHANGES**

### Required Action Items for Worker:
1. In `src/NodeAudioRepeater.Engine/Graph/RcuPlanCompiler.cs`, allocate a dedicated link scratch slot and copy `sourceSlot` into it whenever `processedSlot == sourceSlot`, ensuring `sourceSlot` remains immutable for subsequent fan-out links.
2. Add a comprehensive regression test in `tests/NodeAudioRepeater.Tests/Tier1_Feature/ExecutionPlanTests.cs` validating that 1:N fan-out routes (e.g. Mic -> [Spk1 (Vol 0.5, Muted), Spk2 (Vol 1.0, Unmuted)]) maintain independent, uncorrupted audio buffers.
3. Align `StringComparer.Ordinal` in `PresetValidator.cs` to `StringComparer.OrdinalIgnoreCase`.
4. Re-run `dotnet build -c Release --warnaserror` and `dotnet test -c Release`.

---

## 9. Verification Method

To independently verify the issue and validate the subsequent fix:

1. **Inspect Code Flow**:
   Inspect `src/NodeAudioRepeater.Engine/Graph/RcuPlanCompiler.cs` lines 103-134. Note how `processedSlot = sourceSlot` is passed directly to `VolumeStep`, which mutates the memory in-place.
2. **Execute Regression Test**:
   Write a test that builds a 1:N graph (1 input to 2 outputs), sets Link 1 muted and Link 2 unmuted, runs `plan.Execute(128)`, and checks that Link 2 receives full non-zero audio.
3. **Run Build & Test Suite**:
   ```powershell
   dotnet build NodeAudioRepeater.sln -c Release --warnaserror
   dotnet test NodeAudioRepeater.sln -c Release --verbosity normal
   ```
