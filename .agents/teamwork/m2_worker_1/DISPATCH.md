## 2026-10-16T00:53:16Z
[Message] timestamp=2026-10-16T00:53:16Z sender=df31cf37-0a65-49e7-aeba-e86e971d080b priority=MESSAGE_PRIORITY_HIGH content=You are m2_worker_1, the implementation worker for Milestone 2 (Real-Time Audio DSP & Format Pipeline).
Your working directory is: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m2_worker_1
Project root: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app
Original request file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md
Project architecture file: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\PROJECT.md

Explorer handoff reports to read and follow:
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m2_explorer_1\handoff.md
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m2_explorer_2\handoff.md
- C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m2_explorer_3\handoff.md

You MUST read ORIGINAL_REQUEST.md first.

MANDATORY INTEGRITY WARNING:
DO NOT CHEAT. All implementations must be genuine. DO NOT hardcode test results, create dummy/facade implementations, or circumvent the intended task. A teamwork_preview_auditor will independently verify your work. Integrity violations WILL be detected and your work WILL be rejected.

File Write Ownership:
You have exclusive write ownership of:
- `src/NodeAudioRepeater.Core/**` (specifically `src/NodeAudioRepeater.Core/Dsp/**` and related models)
- `src/NodeAudioRepeater.Engine/**` (if DSP pipeline helpers are needed in Engine)
- `tests/NodeAudioRepeater.Tests/**`

Objectives for Milestone 2:
1. Resampling & Watermark Controller (`src/NodeAudioRepeater.Core/Dsp/`):
   - Implement `SincResampler`: Polyphase Kaiser window sinc interpolation ($M=64$ phases, $N=32$ taps/phase, Kaiser $\beta=10.5$), DC unity gain normalization per phase row, AVX2 / SIMD optimized dot products, supporting 44.1k, 48k, 96k, 192k and arbitrary clock ratios. Zero-allocation per buffer cycle with state preservation across chunks.
   - Implement `WatermarkController`: Closed-loop PI watermark regulator tracking buffer fill level with low-pass filtering, anti-windup clamping, and $\pm 50\text{ ppm}$ adaptive ratio fine-tuning ($r(t) = r_0 + K_p e(t) + K_i \int e(\tau) d\tau$) maintaining 50% buffer capacity without audible pitch modulation.
2. Bit-Depth Conversion, Dithering & Channel Matrix:
   - Implement `XorShift128Plus` (high-throughput PRNG with SplitMix64 initialization, per-channel decorrelation).
   - Implement `DitherGenerator`: 2-LSB Triangular Probability Density Function (TPDF) dither with optional 1st-order highpass noise shaping ($H(z) = 1 - z^{-1}$).
   - Implement `BitDepthConverter`: Zero-allocation conversion between Float32 canonical format and 16-bit PCM, 24-bit PCM (packed 3-byte), and 32-bit PCM with NaN protection and dithered quantization.
   - Implement `ChannelMatrix`: Dynamic $M:N$ channel router and ITU-R BS.775 multichannel downmixer (5.1 -> Stereo, 7.1 -> Stereo, 7.1 -> 5.1, Stereo -> Mono, Mono -> Stereo) with fast unrolled matrix multiplication and identity bypass.
3. Volume Control, Soft-Knee Limiter & Quality Modes:
   - Implement `VolumeSmoother`: Per-route dynamic fader gain ($0.0$ to $2.0$ / $+6.02\text{ dB}$) with buffer-linear interpolation ($g[n] = g_{\text{start}} + \frac{n+1}{N}(g_{\text{target}} - g_{\text{start}})$) and a 5ms raised-cosine mute envelope ($C^1$ smoothness) eliminating clicks, pops, and zipper noise.
   - Implement `SoftKneePeakLimiter`: Transparent saturation with 0% distortion below threshold $T=0.8$, smooth $C^1$ continuous $\tanh$ saturation above $T$ strictly bounding output within $(-1.0, 1.0)$, and stereo/multichannel linked gain scaling.
   - Implement `QualityModeResolver`: Resolves target format under `Manual`, `AutoWorstSource` (lowest sample rate, bit depth, channels among linked sources), and `AutoBestSource` (highest sample rate, bit depth, channels).
4. Unit, Boundary, and DSP Fidelity Tests (`tests/NodeAudioRepeater.Tests/`):
   - Resampler frequency response, stopband attenuation (>90dB), and continuous streaming fidelity.
   - PI watermark regulation under synthetic clock drift (+30ppm, -30ppm) verifying convergence to 50% watermark.
   - Bit-depth roundtrip and dither statistical properties (mean $\mu \approx 0$, variance $\sigma^2 \approx 1/6$, channel cross-correlation $< 0.05$).
   - Channel matrix downmix coefficient verification (ITU-R BS.775 exact weights).
   - Volume smoothing ramp verification (monotonic, click-free) and limiter output bounding (< 1.0 peak).
   - Quality mode resolution across heterogeneous input configurations.
5. Verification & Git Commit:
   - Run `dotnet build NodeAudioRepeater.sln -c Release --warnaserror` (0 warnings, 0 errors).
   - Run `dotnet test NodeAudioRepeater.sln -c Release --verbosity normal` (100% pass rate across all tests).
   - Clean git commit on branch `audio_routing_desktop_app`:
     `git add .`
     `git commit -m "feat(dsp): implement real-time resampling, dithering, channel matrix, and volume smoothing (M2)"`
6. Output:
   - Write your complete handoff report to:
     `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m2_worker_1\handoff.md`
   - Include all build/test commands and output in your handoff.
   - Communicate completion back to me via send_message.
