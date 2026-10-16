## 2026-10-15T23:56:13Z
You are m1_it2_worker_1, the implementation worker for Milestone 1 Iteration 2 (Remediation of Reviewer & Challenger Findings).
Your working directory is: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_it2_worker_1
Project root: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app
Original request file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md
Project architecture file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\PROJECT.md

Read the 3 remediation explorer handoffs before implementing:
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_it2_explorer_1\handoff.md
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_it2_explorer_2\handoff.md
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_it2_explorer_3\handoff.md

You MUST read ORIGINAL_REQUEST.md first.

MANDATORY INTEGRITY WARNING:
DO NOT CHEAT. All implementations must be genuine. DO NOT hardcode test results, create dummy/facade implementations, or circumvent the intended task. A teamwork_preview_auditor will independently verify your work. Integrity violations WILL be detected and your work WILL be rejected.

File Write Ownership:
You have exclusive write ownership of:
- `NodeAudioRepeater.sln`
- `src/NodeAudioRepeater.Core/**`
- `src/NodeAudioRepeater.Engine/**`
- `tests/NodeAudioRepeater.Tests/**`

Required Remediations to Implement:
1. `StreamRecoveryCoordinator`:
   - Implement genuine reactive hotplug state machine in `OnDeviceStateChanged`. When `e.DeviceId == _deviceId` and device becomes active/added, immediately trigger reconnection wakeup rather than waiting for timer delay.
   - Guard against duplicate concurrent reconnection tasks using session tracking or synchronization lock.
   - Safely dispose `CancellationTokenSource` without throwing `ObjectDisposedException`.
2. `WasapiStreamClient`:
   - Add re-entrant lifecycle lock (`private readonly object _lifecycleLock = new();`) protecting `Start()`, `Stop()`, and `Dispose()` to eliminate race conditions.
   - Separate running state from resource allocation. When `AUDCLNT_E_DEVICE_INVALIDATED` or `AUDCLNT_E_RESOURCES_INVALIDATED` is caught, properly stop worker and dispose/null `_audioClient`. Allow `Stop()` and `Dispose()` to clean up resources even if `_isRunning` was cleared by invalidation. Prevent self-join deadlock if called from worker thread.
   - Set `_workerThread.SetApartmentState(ApartmentState.MTA)` before starting.
   - In `RunRenderLoop`, distinguish Exclusive vs Shared mode: In Exclusive Event-Driven mode, request full `totalBufferFrames` (per hardware packet), eliminating `AUDCLNT_E_BUFFER_SIZE_ERROR` (0x88890018). In Shared mode, retain dynamic padding subtraction.
   - Dispose `_mmDevice` in `Dispose()`.
3. `DeviceEnumerator`:
   - Eliminate unmanaged COM leaks: properly dispose `MMDeviceCollection` and `MMDevice` COM pointers using `using` statements and `finally { dev.Dispose(); }` across `GetActiveDevices`, `GetDefaultDevice`, and `GetDeviceById`.
4. `NativeMethods` & Timer Precision:
   - Create and integrate `TimerResolutionScope` calling `TimeBeginPeriod(1)` on stream start and `TimeEndPeriod(1)` on stream stop (guarded with `OperatingSystem.IsWindows()`).
5. `MockAudioStreamClient`:
   - In `SimulateBufferCycle()`, capture delegate locally under lock (`var cb = _callback; if (cb != null) cb.Invoke(...)`) to eliminate `NullReferenceException` during concurrent `Stop()`.
6. Test Calibration:
   - In `Milestone1ChallengerStressTests.cs`, update test `WasapiAudioClient_BufferAlignmentMath_UnusualFrameSizesAndSampleRates(frameCount: 255, sampleRate: 96000)` to match the calibrated rounding formula from explorer 3.
7. Verification & Commit:
   - Run `dotnet build NodeAudioRepeater.sln -c Release --warnaserror` (0 warnings, 0 errors).
   - Run `dotnet test NodeAudioRepeater.sln -c Release --verbosity normal` (100% pass rate across ALL tests, including challenger stress tests).
   - Commit cleanly: `git add .` and `git commit -m "fix(engine): resolve COM leaks, lifecycle locking, and render protocol (M1)"`.
8. Output:
   - Write your complete handoff report to:
     `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_it2_worker_1\handoff.md`
   - Include all build/test commands and output in your handoff.
   - Communicate completion back to me via send_message.
