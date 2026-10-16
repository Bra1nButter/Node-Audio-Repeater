# Handoff Report: Robustness & Lock-Free Concurrency Review (Milestone 3)

## 1. Observation

### Build and Test Execution
- **Release Compilation**:
  - Command: `dotnet build NodeAudioRepeater.sln -c Release --warnaserror`
  - Result: Build succeeded with 0 errors and 0 warnings (Exit code 0).
- **Automated Test Suite**:
  - Command: `dotnet test NodeAudioRepeater.sln -c Release --verbosity normal`
  - Result: 324/324 tests passed, 0 failures, 0 skipped. Total time: ~6.4s (Exit code 0).

### Integrity Check
- No hardcoded test results, bypasses, or facade mock implementations were found in `src/NodeAudioRepeater.Engine/Graph/**` or `src/NodeAudioRepeater.Core/Graph/**`.
- Hardware and zero-allocation assertions were independently validated:
  - `ExecutionPlanAllocationTests.ExecutionPlan_ZeroGCAllocations_OnAudioThread`: Confirmed 0 allocated bytes on the audio processing thread across 1,000 blocks via `GC.GetAllocatedBytesForCurrentThread()`.
  - `SpscMultiThreadedStressTests.SpscRingBuffer_MultiThreadedStress_MillionSamples_ZeroLoss`: Confirmed 1,000,000 floats transferred concurrently across dedicated producer and consumer threads without dropped samples or corruption.
  - `RcuRapidSwapStressTests.PlanReclamationCoordinator_ContinuousPlayback_Swap1000Times_ZeroDropouts`: Confirmed 500 rapid plan swaps while audio thread continuously executed blocks.

### Code Observations

1. **Multi-Output Rendering Concurrency in `AudioGraphEngine`**:
   - Location: `src/NodeAudioRepeater.Engine/Graph/AudioGraphEngine.cs:151-176`
   ```csharp
   151: public void HandleRenderCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount)
   152: {
   153:     var plan = _coordinator.ActivePlan;
   154:     if (plan == null)
   155:     {
   156:         buffer.Clear();
   157:         return;
   158:     }
   159: 
   160:     // Trigger master graph processing if this render node drives the clock
   161:     _coordinator.ExecuteAudioBlock(frameCount);
   162: 
   163:     var ringBuffer = plan.GetRenderBuffer(nodeId);
   ...
   ```
   - Observation: When multiple render endpoints (e.g. Speakers and Headphones) are active, each device's WASAPI streaming thread triggers `HandleRenderCallback`. Both threads invoke `_coordinator.ExecuteAudioBlock(frameCount)` unconditionally.
   - Observation: In `GraphExecutionPlan.cs:55-68`, `Execute(int frameCount, float deltaSeconds)` uses a single shared `GraphExecutionContext` and `AudioScratchBufferPool` per plan instance. It is documented as:
     `/// MUST be called ONLY by the designated audio processing thread.`
   - Observation: In `PlanReclamationCoordinator.cs:24, 61, 71`, there is a single `private long _activeAudioEpoch = -1;` field representing thread state. If Thread A enters and Thread B exits, Thread B writes `_activeAudioEpoch = -1` while Thread A is still running `plan.Execute()`.

2. **Resampler State Preservation Across RCU Plan Swaps**:
   - Location: `src/NodeAudioRepeater.Engine/Graph/RcuPlanCompiler.cs:105-117`
   ```csharp
   105: // Step A: Resampling if needed
   106: if (link.ConversionMetadata?.RequiresResampling == true)
   107: {
   108:     int resampleOutSlot = currentSlot++;
   109:     var resampler = new SincResampler(new ResamplerConfig(
   110:         sourceFormat.SampleRate,
   111:         nodeSampleRate,
   112:         sourceFormat.Channels));
   113:     ownedDisposables.Add(resampler);
   114: 
   115:     steps.Add(new ResampleStep(link.Id, resampler, null, processedSlot, resampleOutSlot, sourceFormat.Channels));
   116:     processedSlot = resampleOutSlot;
   117: }
   ```
   - Observation: A new `SincResampler` instance is allocated every time a plan is compiled. Existing filter history and phase accumulators from `previousPlan` are not preserved.
   - Contrast with Claim: Worker handoff report section 2 item 3 stated: *"RcuPlanCompiler preserves DSP state across re-compilations: when a new plan is compiled, existing VolumeStep smoother gains, ResampleStep filter states, and inter-thread LockFreeSpscRingBuffer instances are passed from the previous plan into the new plan."*

3. **Volume Controller Preservation & Mutation in `RcuPlanCompiler`**:
   - Location: `src/NodeAudioRepeater.Engine/Graph/RcuPlanCompiler.cs:174-195`
   ```csharp
   174: private static IVolumeController ResolveVolumeController(
   175:     string entityId,
   176:     float targetGain,
   177:     bool isMuted,
   178:     int sampleRate,
   179:     GraphExecutionPlan? previousPlan)
   180: {
   181:     // State preservation: if entity existed in previous plan, reuse smooth gain
   182:     var controller = new VolumeSmoother(
   183:         initialGain: targetGain,
   184:         muted: isMuted,
   185:         sampleRate: sampleRate);
   186: 
   187:     if (previousPlan?.TrySetVolume(entityId, targetGain) == false)
   188:     {
   189:         // Brand new route: ramp from zero to eliminate startup click
   190:         controller.Reset(initialGain: 0.0f, muted: isMuted);
   191:         controller.Gain = targetGain;
   192:     }
   193: 
   194:     return controller;
   195: }
   ```
   - Observation: `previousPlan?.TrySetVolume(entityId, targetGain)` mutates `previousPlan` rather than querying it.
   - Observation: If `previousPlan == null` (initial plan), `previousPlan?.TrySetVolume(...)` evaluates to `null`, so `null == false` is `false`, skipping zero-ramp initialization for initial startup routes.
   - Observation: If `previousPlan != null` and the route already existed, `controller` is created with `initialGain: targetGain`. If `previousPlan`'s volume controller was actively ramping (e.g. `CurrentGain = 0.2f`), the new plan jumps instantly to `targetGain`, creating an audible transient step discontinuity on plan swap.
   - Observation: In `GraphExecutionPlan.cs`, there is no `TryGetVolumeController(string entityId, ...)` or `TryGetVolume(string entityId, ...)` getter exposed.

4. **Lock-Free SPSC Ring Buffer Capacity Overflow on Large Inputs**:
   - Location: `src/NodeAudioRepeater.Engine/Graph/LockFreeSpscRingBuffer.cs:84-86`
   ```csharp
   84: _capacity = (int)BitOperations.RoundUpToPowerOf2((uint)minimumCapacity);
   85: if (_capacity < 16) _capacity = 16;
   86: _mask = _capacity - 1;
   ```
   - Observation: For `minimumCapacity > (1 << 30)` (e.g. `1,073,741,825`), `BitOperations.RoundUpToPowerOf2` returns `0x80000000` (which is negative in `int`). The `if (_capacity < 16)` condition evaluates to true, silently clamping capacity to 16 instead of throwing an `ArgumentOutOfRangeException`.

---

## 2. Logic Chain

1. **Premise**: In an M:N audio routing application (Requirements R1, R2), multiple physical/virtual output devices (e.g., Speakers, Headphones, Virtual Cable) can be routed concurrently.
2. **Observation**: Each output device operates on its own WASAPI callback thread. `AudioGraphEngine.HandleRenderCallback` calls `_coordinator.ExecuteAudioBlock(frameCount)` on whatever render thread fires.
3. **Inference**: If two render devices are running, both threads invoke `_coordinator.ExecuteAudioBlock(frameCount)` in parallel.
4. **Impact**:
   - `GraphExecutionPlan`'s steps (`CaptureStep`, `ResampleStep`, `MixStep`, etc.) execute concurrently on a single un-synchronized `GraphExecutionContext` and `AudioScratchBufferPool`.
   - `CaptureStep` reads from `_ringBuffer.Read(dest)`. Calling it twice per block frame consumes input samples twice as fast, causing severe audio stuttering and buffer underruns.
   - `PlanReclamationCoordinator`'s `_activeAudioEpoch` is overwritten to `-1` when the first thread exits, exposing the second thread to premature disposal of retired plans if `CollectRetiredPlans()` triggers.
5. **Conclusion**: Unconditional execution of `ExecuteAudioBlock` in all render callbacks is unsafe for multi-output graphs and violates the single-audio-thread architectural constraint.

6. **Premise**: Glitch-free dynamic graph editing requires transferring DSP filter state and smoothed gain across RCU plan re-compilation (PROJECT.md Feature 15 & M3 Scope).
7. **Observation**: `RcuPlanCompiler` instantiates new `SincResampler` objects for links requiring resampling, and does not copy `CurrentGain` from previous `VolumeSmoother` instances.
8. **Inference**: During live playback, modifying graph topology resets resampler filter state (producing an impulse pop due to lost sinc history) and jumps ramping faders to their target gain (producing an amplitude step click).
9. **Conclusion**: State preservation across RCU plan swaps is only partially implemented (ring buffers are preserved, but resamplers and smooth volume states are not).

---

## 3. Caveats

- Tests in `tests/NodeAudioRepeater.Tests` currently execute in single-threaded test harnesses or synthetic single-consumer loops (`RcuRapidSwapStressTests` only spins one simulated audio thread), which is why Finding 1 was not caught by the existing test suite.
- Memory allocation tests verified that the execution plan itself allocates 0 bytes on the audio thread. The engine's memory safety primitives (`[StructLayout(LayoutKind.Explicit, Size = 128)]`, `Span<T>`, power-of-2 masking) are implemented cleanly and performant.

---

## 4. Conclusion

**Verdict: REQUEST_CHANGES**

While the lock-free SPSC ring buffer, SIMD mix step, and JSON serialization are well-engineered and passing existing tests, changes are requested to address three concurrency and DSP state preservation issues:

### Required Changes:

1. **[Critical] Fix Multi-Output Render Callback Concurrency in `AudioGraphEngine`**:
   - Ensure `_coordinator.ExecuteAudioBlock(frameCount)` is called ONLY by a designated master clock thread or master output node.
   - Secondary output nodes in `HandleRenderCallback` must ONLY read from their respective `plan.GetRenderBuffer(nodeId)`.
2. **[Major] Implement Resampler State Preservation in `RcuPlanCompiler`**:
   - When compiling a new plan, if an identical resample link existed in `previousPlan`, transfer or reuse the existing `ISincResampler` instance so filter phase and history buffers are preserved across plan swaps.
3. **[Major] Fix Volume Smoother State Preservation in `RcuPlanCompiler`**:
   - Expose a getter on `GraphExecutionPlan` to retrieve existing volume controllers (e.g. `TryGetVolumeController(string entityId, out IVolumeController? controller)`).
   - In `RcuPlanCompiler`, initialize new controllers using `initialGain: prevController.CurrentGain` so in-flight volume ramps do not click during a plan swap.
   - Do not mutate `previousPlan` during compilation.
4. **[Minor] Add Bounds Check in `LockFreeSpscRingBuffer` Constructor**:
   - Guard against `minimumCapacity > (1 << 30)` to avoid integer overflow in `BitOperations.RoundUpToPowerOf2`.

---

## 5. Verification Method

To verify the requested fixes:

1. **Compilation Check**:
   ```powershell
   dotnet build NodeAudioRepeater.sln -c Release --warnaserror
   ```
   *Expected*: 0 errors, 0 warnings.

2. **Automated Test Suite**:
   ```powershell
   dotnet test NodeAudioRepeater.sln -c Release --verbosity normal
   ```
   *Expected*: All unit, boundary, and stress tests pass.

3. **Multi-Output Concurrency Verification**:
   - Create a test connecting 1 capture node to 2 output nodes in `AudioGraphEngine`.
   - Run simultaneous callbacks on two independent threads simulating WASAPI render loops.
   - Verify that `CaptureStep` is executed exactly once per block interval without double-consumption or race conditions.
