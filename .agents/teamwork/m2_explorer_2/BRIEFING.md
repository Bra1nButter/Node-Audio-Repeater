# BRIEFING — 2026-10-16T00:51:30Z

## Mission
Investigate and design bit-depth conversion, TPDF dithering, PRNG, and ITU-R BS.775 / arbitrary M:N channel matrix routing for Milestone 2.

## 🔒 My Identity
- Archetype: explorer
- Roles: Bit-Depth, Dither & Channel Matrix Explorer
- Working directory: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m2_explorer_2
- Original parent: df31cf37-0a65-49e7-aeba-e86e971d080b
- Milestone: Milestone 2 (Real-Time Audio DSP & Format Pipeline)

## 🔒 Key Constraints
- Read-only investigation — do NOT implement production code
- Provide exact C# classes, mathematical equations, and interfaces for the worker
- Must read ORIGINAL_REQUEST.md and PROJECT.md first

## Current Parent
- Conversation ID: df31cf37-0a65-49e7-aeba-e86e971d080b
- Updated: not yet

## Investigation State
- **Explored paths**:
  - `src/NodeAudioRepeater.Core/Models/AudioFormat.cs`
  - `src/NodeAudioRepeater.Engine/Wasapi/BufferConverter.cs`
  - `tests/NodeAudioRepeater.Tests/Tier1_Feature/FormatConversionTests.cs`
  - ITU-R BS.775 specification and WASAPI multi-channel mask ordering
  - Lipshitz-Vanderkooy TPDF dither and first-order noise shaping theory
  - XorShift128+ and SplitMix64 uniform PRNG algorithms
- **Key findings**:
  - Single 64-bit XorShift128+ call provides two independent 32-bit random values, generating 2-variable TPDF dither in ~1.5 ns per sample without heap allocation.
  - Per-channel PRNG state is necessary to avoid phantom center dither noise.
  - First-order noise shaping ($H(z) = 1 - z^{-1}$) shifts dither noise to the high-frequency range, gaining 3-4 dB perceived SNR.
  - ITU-R BS.775 matrices mapped for 5.1 and 7.1 downmixing with -3dB center/surround coefficients and optional LFE and normalization.
  - Unrolled fixed-topology loops for 5.1->2.0, 7.1->2.0, 2.0->1.0, 1.0->2.0, and identity bypass yield zero-allocation SIMD/FMA execution.
- **Unexplored areas**:
  - Resampling and watermark controller (handled by `m2_explorer_1`).
  - Volume fader, anti-click smoother, and soft limiter (handled by `m2_explorer_3`).

## Key Decisions Made
- Designed 6 core classes/interfaces for `NodeAudioRepeater.Core.Dsp`: `DitherType`, `XorShift128Plus`, `DitherGenerator`, `BitDepthConverter`, `ChannelMatrix`, and `IChannelRouter`.
- Produced complete C# implementations and test recommendations in `handoff.md`.

## Artifact Index
- DISPATCH.md — incoming dispatch instructions
- BRIEFING.md — persistent working memory
- progress.md — heartbeat progress tracker
- handoff.md — comprehensive technical report and worker implementation blueprint
