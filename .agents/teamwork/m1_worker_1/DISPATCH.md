## 2026-10-15T22:07:10Z
You are m1_worker_1, the implementation worker for Milestone 1 (Audio Hardware Abstraction & WASAPI Engine).
Your working directory is: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_worker_1
Project root: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app
Original request file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md
Project architecture file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\PROJECT.md

Explorer handoff reports to read and follow:
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_explorer_1\handoff.md
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_explorer_2\handoff.md
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_spec_miner_1\handoff.md

You MUST read ORIGINAL_REQUEST.md first.

MANDATORY INTEGRITY WARNING:
DO NOT CHEAT. All implementations must be genuine. DO NOT hardcode test results, create dummy/facade implementations, or circumvent the intended task. A teamwork_preview_auditor will independently verify your work. Integrity violations WILL be detected and your work WILL be rejected.

File Write Ownership:
You have exclusive write ownership of:
- `NodeAudioRepeater.sln`
- `src/NodeAudioRepeater.Core/**`
- `src/NodeAudioRepeater.Engine/**`
- `tests/NodeAudioRepeater.Tests/**`

Objectives for Milestone 1:
1. Solution and Project Setup:
   - Create `NodeAudioRepeater.sln`
   - Create `src/NodeAudioRepeater.Core/NodeAudioRepeater.Core.csproj` targeting `net10.0`, with Nullable=enable, AllowUnsafeBlocks=true.
   - Create `src/NodeAudioRepeater.Engine/NodeAudioRepeater.Engine.csproj` targeting `net10.0-windows`, with Nullable=enable, AllowUnsafeBlocks=true, PackageReference `NAudio.Wasapi` (3.2.0), and ProjectReference to Core.
   - Create `tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj` targeting `net10.0-windows` (per m1_explorer_1 TFM finding), with xunit (2.9.3), Microsoft.NET.Test.Sdk (17.12.0), coverlet.collector, and ProjectReferences to Core and Engine.
2. Implement Core Models & Interfaces in `NodeAudioRepeater.Core`:
   - `AudioFormat`: sample rate, bit depth, channels, encoding (Pcm, IeeeFloat), byte/frame size helpers, factory methods.
   - `AudioDeviceInfo`: id, friendly name, flow (capture/render), format, exclusive support.
   - `AudioStreamConfig`: buffer frame size, mode (Exclusive/Shared), target format, MMCSS toggle, fallback toggle, latency calculation.
   - `IAudioDeviceEnumerator` and `IAudioStreamClient` interfaces with `AudioCallback(Span<float> buffer, int frameCount, int channelCount)`.
   - `MockAudioDeviceEnumerator` and `MockAudioStreamClient` for headless and automated testing.
3. Implement Engine in `NodeAudioRepeater.Engine`:
   - `NativeMethods`: `avrt.dll` MMCSS Pro Audio task registration (`AvSetMmThreadCharacteristics`, `AvRevertMmThreadCharacteristics`), `winmm.dll` timer period.
   - `BufferConverter`: High-performance zero-allocation SIMD-friendly conversion between hardware buffers (PCM16, PCM24, Float32) and canonical `Span<float>`.
   - `WasapiAudioClient`: Manages `MMDevice.CreateAudioClient()`, Exclusive mode initialization with `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED` (0x88890019) alignment retry, Shared mode / `IAudioClient3` initialization, event handle binding.
   - `WasapiStreamClient`: Implements `IAudioStreamClient`, dedicated MMCSS Pro Audio worker thread, event-driven streaming loop with timeout protection, initial silence pre-fill for render underrun prevention, safe teardown protocol on `AUDCLNT_E_DEVICE_INVALIDATED` (0x88890004).
   - `DeviceEnumerator`: Enumerates active endpoints via `MMDeviceEnumerator`, handles `SupportsExclusive` probing with `0x8889000E` protection, hotplug monitoring via `MMDeviceNotificationClient`.
4. Unit Tests in `tests/NodeAudioRepeater.Tests`:
   - Tier 1 Feature tests: format conversions, buffer duration/latency calculations (64, 128, 256, 512 frames), device discovery, stream start/stop, callback delivery.
   - Tier 2 Boundary tests: buffer alignment math, invalid formats, null handling, extreme rates (8k-384k).
   - Tests for mock and real endpoints where available.
5. Verification & Git Commit:
   - Run `dotnet build -c Release` (0 warnings, 0 errors).
   - Run `dotnet test -c Release --verbosity normal` (100% pass rate).
   - Commit changes cleanly to git on branch `audio_routing_desktop_app`:
     `git add .`
     `git commit -m "feat(engine): implement WASAPI hardware abstraction and low-latency streaming (M1)"`
6. Output:
   - Write your complete handoff report to:
     `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_worker_1\handoff.md`
   - Include all build/test commands and output in your handoff.
   - Communicate completion back to me via send_message.
