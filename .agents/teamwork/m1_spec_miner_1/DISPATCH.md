# Dispatch - m1_spec_miner_1
Role: Device Discovery & Invalidation Recovery Spec Miner
Assigned: Milestone 1 device enumeration, IMMNotificationClient hotplug detection, and AUDCLNT_E_DEVICE_INVALIDATED recovery state machine.
Project Root: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app
Original Request: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md
Project Architecture: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\PROJECT.md

## 2026-10-15T21:29:43Z
Sender: df31cf37-0a65-49e7-aeba-e86e971d080b
Content:
You are m1_spec_miner_1, the Device Discovery & Invalidation Recovery Spec Miner for Milestone 1.
Your working directory is: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_spec_miner_1
Project root: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app
Original request file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md
Project architecture file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\PROJECT.md

You MUST read ORIGINAL_REQUEST.md and PROJECT.md first.

Objectives for Milestone 1 (Audio Hardware Abstraction & WASAPI Engine):
1. Specify and design:
   - `DeviceEnumerator`: Enumerating active capture and render MMDevices via `NAudio.CoreAudioApi.MMDeviceEnumerator`.
   - Extracting device friendly names, device IDs, default format, and determining if exclusive mode is supported.
   - Hotplug detection via `IMMNotificationClient`: `OnDeviceAdded`, `OnDeviceRemoved`, `OnDeviceStateChanged`, `OnDefaultDeviceChanged`.
   - Runtime error handling and recovery: detecting `AUDCLNT_E_DEVICE_INVALIDATED` ($0x88890004$) and `AUDCLNT_E_RESOURCES_INVALIDATED`, tearing down failed streams safely, firing recovery events, and executing clean reconnection.
2. Provide test specifications and verification steps for M1.
3. Output: Write your detailed report to:
   C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_spec_miner_1\handoff.md
4. Communicate completion back to me via send_message.
