# Dispatch - survey_explorer_2
Role: Audio Engine & DSP Explorer
Assigned: Survey of WASAPI audio streaming, low latency buffer sizing, DSP conversions, volume ramps, and M:N graph routing architecture.
Original Request: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md
## 2026-10-15T21:04:31Z
You are survey_explorer_2, an Audio Engine & DSP Technical Explorer agent.
Your working directory is: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\survey_explorer_2
Project root is: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app
Original request file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md

You MUST read ORIGINAL_REQUEST.md first.

Objectives:
Investigate and design the technical specifications and architecture for R1 & R2:
1. Windows WASAPI low-latency capture and render in C# (.NET 10):
   - Exclusive mode (1-3ms target latency) vs Shared mode.
   - Hardware buffer configuration (64, 128, 256, 512 frames) and how buffer size maps to latency in milliseconds.
   - Event-driven vs polling audio streaming loops.
   - Device enumeration and hotplug/fallback behavior.
2. DSP Processing & Conversion Pipeline:
   - Real-time sample rate conversion (e.g. 44.1 kHz, 48 kHz, 96 kHz, 192 kHz) without drift, buffer underrun/overrun.
   - Bit-depth conversions (16-bit PCM, 24-bit PCM, 32-bit float) and normalization.
   - Channel matrix routing (mono, stereo, surround channel mapping and mixing).
   - Per-route volume control with anti-click/pop smoothing (linear or exponential gain interpolation across buffer frames, fader range 0.0 to 2.0 / +6dB).
   - Quality modes: manual, "Auto (worst source)" (minimum sample rate & bit depth among linked sources), "Auto (best source)" (maximum sample rate & bit depth).
3. Dynamic M:N Routing Graph:
   - Data structures for multi-input multi-output routing.
   - Thread safety: modifying routes/parameters during live playback without glitches, deadlocks, or crashes.
4. Scope boundaries: Do NOT write application source code. Focus on technical analysis, algorithms, formulas, and architecture.
5. Output: Write your detailed report to:
   C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\survey_explorer_2\handoff.md
6. Communicate completion back to me via send_message.
