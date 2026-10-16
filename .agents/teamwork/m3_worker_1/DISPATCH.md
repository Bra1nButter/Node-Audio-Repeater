## 2026-10-16T02:16:50Z
You are m3_worker_1, the implementation worker for Milestone 3 (Dynamic M:N Routing Graph & JSON Serialization).
Your working directory is: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m3_worker_1
Project root: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app
Original request file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md
Project architecture file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\PROJECT.md

Explorer handoff reports to read and follow:
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m3_explorer_1\handoff.md
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m3_explorer_2\handoff.md
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m3_explorer_3\handoff.md

You MUST read ORIGINAL_REQUEST.md and PROJECT.md first.

MANDATORY INTEGRITY WARNING:
DO NOT CHEAT. All implementations must be genuine. DO NOT hardcode test results, create dummy/facade implementations, or circumvent the intended task. A teamwork_preview_auditor will independently verify your work. Integrity violations WILL be detected and your work WILL be rejected.

File Write Ownership:
You have exclusive write ownership of:
- `src/NodeAudioRepeater.Core/Graph/**`
- `src/NodeAudioRepeater.Core/Serialization/**`
- `src/NodeAudioRepeater.Engine/Graph/**`
- `tests/NodeAudioRepeater.Tests/**`

Objectives for Milestone 3:
1. SSoT Routing Graph Model (`src/NodeAudioRepeater.Core/Graph/`):
   - Implement `AudioNode` abstract base class with `InputDeviceNode`, `AudioMixerNode`, and `OutputDeviceNode`.
   - Implement `AudioPin` (Input/Output pins with format and channel count) and `RouteLink` (with volume fader, muted state, and format conversion metadata).
   - Implement `AudioRoutingGraphModel` and `IAudioRoutingGraph`: thread-safe graph mutations (`AddNode`, `RemoveNode`, `Connect`, `Disconnect`, `SetVolume`, `SetMute`), speculative BFS reachability check to strictly reject cycles before link creation (`CycleDetectedException`), and Kahn's algorithm for topological ordering.
   - Support M:1 mixing (multiple sources summing to a single input pin/bus) and 1:N splitting (a single source fanning out to multiple targets).
2. Lock-Free RCU Execution Engine & SPSC Ring Buffer (`src/NodeAudioRepeater.Engine/Graph/`):
   - Implement `LockFreeSpscRingBuffer<T>` with 128-byte cache-line padding between producer and consumer fields (`[StructLayout(LayoutKind.Explicit)]`), power-of-2 bitwise masking, volatile acquire/release semantics, and zero-allocation `Span<T>` batch read/write.
   - Implement `GraphExecutionPlan` and `IGraphExecutionStep`: sequential flat execution of steps (`CaptureStep`, `ResampleStep`, `ChannelMatrixStep`, `VolumeStep`, `MixStep`, `RenderStep`) executing on the audio callback with zero heap allocations, zero locks, zero synchronization primitives.
   - Implement `RcuPlanCompiler`: compiles `AudioRoutingGraphModel` into an immutable `GraphExecutionPlan` while preserving DSP state (resampler phase/history, volume smoothing gains, SPSC buffer data) across plan swaps to eliminate clicks, pops, and discontinuities.
   - Implement `PlanReclamationCoordinator`: manages live dynamic plan swaps via `Interlocked.Exchange(ref _activePlan, newPlan)` with epoch-based safe deferred reclamation ensuring retired plans are never disposed while an audio callback is running.
   - Implement `AudioGraphEngine`: orchestrates capture devices, execution plan processing, and render devices.
3. JSON Serialization & Preset Manager (`src/NodeAudioRepeater.Core/Serialization/`):
   - Implement JSON schema DTOs (`GraphPresetDto`, `NodePresetDto`, `LinkPresetDto`, `EngineSettingsDto`, etc.).
   - Implement `PresetSerializer` using `System.Text.Json` source generator (`GraphPresetJsonContext`) for zero runtime reflection.
   - Implement `PresetValidator`: validates schema versioning (`schemaVersion: 1`), node/link ID uniqueness, pin direction compatibility, and absence of cycles.
   - Implement `DeviceResolver`: 4-stage resolution hierarchy (Exact ID -> Friendly Name -> Default Role -> Non-destructive Placeholder) so unplugged hardware never crashes or destroys saved graph topologies.
   - Implement `PresetManager`: high-level async file save/load with idempotent roundtrip fidelity (`Serialize(Deserialize(json)) == json`).
4. Comprehensive Automated Tests (`tests/NodeAudioRepeater.Tests/`):
   - Tier 1 Feature tests: Node/Link creation, cycle prevention, M:1 mixing, 1:N splitting, SPSC ring buffer FIFO ordering, RCU plan compilation, JSON serialization roundtrip.
   - Tier 2 Boundary tests: Multi-threaded SPSC stress testing (producer/consumer threads running concurrently over 1,000,000 frames), zero GC allocations on audio execution path, rapid dynamic plan swaps during active streaming (1,000 swaps/sec), invalid JSON and cyclic presets rejection, missing device fallback.
5. Verification & Git Commit:
   - Run `dotnet build NodeAudioRepeater.sln -c Release --warnaserror` (0 warnings, 0 errors).
   - Run `dotnet test NodeAudioRepeater.sln -c Release --verbosity normal` (100% pass rate).
   - Clean git commit on branch `audio_routing_desktop_app`:
     `git add .`
     `git commit -m "feat(graph): implement dynamic M:N routing graph, lock-free RCU engine, and JSON persistence (M3)"`
6. Output:
   - Write your complete handoff report to:
     `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m3_worker_1\handoff.md`
   - Include all build/test commands and output in your handoff.
   - Communicate completion back to me via send_message.
