## 2026-10-15T23:39:08Z
You are m1_it2_explorer_1, the COM Lifecycle & Recovery Explorer for Milestone 1 Iteration 2.
Your working directory is: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_it2_explorer_1
Project root: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app
Original request file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md
Project architecture file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\PROJECT.md
Reviewer 1 Report: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_reviewer_1\handoff.md
Reviewer 2 Report: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_reviewer_2\handoff.md

You MUST read ORIGINAL_REQUEST.md first.

Objectives:
Reviewers 1 and 2 identified critical issues in COM lifecycle and recovery:
1. `StreamRecoveryCoordinator.OnDeviceStateChanged` was left as an empty dummy facade. Design the genuine reactive hotplug wakeup logic: when `e.DeviceId == _deviceId` and device is Added/Active, cancel/accelerate the retry delay and attempt immediate reconnection.
2. `WasapiStreamClient` leaks `_audioClient` on `AUDCLNT_E_DEVICE_INVALIDATED` because `_isRunning = false` causes subsequent calls to `Stop()` to early return. Design the safe teardown method: explicitly stop worker, dispose and null out `_audioClient`, and ensure `Stop()` / `Dispose()` cleans up properly even if stream was invalidated.
3. `DeviceEnumerator`: `GetActiveDevices` and `GetDefaultDevice` leak native unmanaged `IMMDeviceCollection` and `IMMDevice` COM pointers. Design proper `using` or `dev.Dispose()` cleanup patterns.
4. Output: Write your detailed remediation blueprints to:
   C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_it2_explorer_1\handoff.md
5. Communicate completion back to me via send_message.
