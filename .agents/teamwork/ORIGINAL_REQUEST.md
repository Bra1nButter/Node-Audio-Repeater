# Original User Request

## 2026-10-15T20:57:39Z

High-performance, ultra-low-latency Windows desktop multi-channel audio repeater and routing application featuring dual visual interfaces (an interactive node graph canvas and an equivalent structured string/tabular view), dynamic M:N routing, volume control, format/sample rate/bit-depth/channel conversion with auto quality matching, and configurable real-time hardware audio buffers targeting sub-5ms to ~1ms latencies.

Working directory: `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app`
Integrity mode: demo

## Requirements

### R1. Low-Latency Audio Streaming & DSP Engine
A Windows audio engine built with C# (.NET 10) utilizing WASAPI (supporting both Exclusive mode for minimum latency down to ~1–3ms and Shared mode for maximum compatibility). The engine must support:
- Real hardware-level buffer configuration (configurable frame sizes e.g. 64, 128, 256, 512 frames) directly affecting streaming latency and CPU load, rather than artificial delays.
- Dynamic volume adjustment per route/link with smooth ramp to prevent audio clicks/pops.
- Real-time sample rate conversion (e.g. 44.1 kHz, 48 kHz, 96 kHz, 192 kHz) and bit depth conversion (16-bit, 24-bit, 32-bit float).
- Flexible channel matrix routing (mono, stereo, surround).
- Quality modes: manual configuration, "Auto (worst source)" (matches the lowest common denominator format among incoming sources), and "Auto (best source)" (matches the highest fidelity source).

### R2. Flexible Multi-Input / Multi-Output Node Topology
A routing graph model where each routing node/channel supports multiple audio inputs and multiple audio outputs (M:N routing matrix). Inputs can be mixed, split, or routed across different physical and virtual audio devices. Dynamic changes to routes (adding/removing links, changing parameters) must occur smoothly during playback without deadlocks or crashes.

### R3. Modern Minimalist Dual-View UI
A clean, lightweight, modern desktop user interface providing two synchronized representations of the routing state:
1. **Node Graph View**: Interactive canvas with draggable nodes, connection bezier/straight wires for routing, port indicators, and real-time audio volume sliders and level meters.
2. **String / Tabular View**: An ergonomic, compact list or table representation that expresses the routing graph as structured rules/strings for fast keyboard editing, batch inspection, and power-user workflows.
Changes made in either view must immediately reflect in the other in real time.

### R4. Project Documentation & Structured Git History
Comprehensive documentation stored in a dedicated `docs/` directory inside the repository covering:
- Architecture overview, audio processing pipeline, and buffer latency analysis.
- User guide for node graph and string route editor.
- Performance and latency benchmarks on Windows.
Every discrete phase and milestone of the implementation must be recorded with clear git commits (and pushed if an upstream remote is configured).

## Acceptance Criteria

### Audio Engine & Performance
- [ ] Audio engine initializes Windows WASAPI capture and render endpoints without errors.
- [ ] Buffer size can be configured down to minimal hardware-supported limits (e.g., 64–128 frames) with verified low latency.
- [ ] Sample rate converter accurately handles conversions between different rates (e.g., 44.1 kHz to 48 kHz) without drift or buffer overflow/underflow.
- [ ] "Auto (worst source)" mode selects the minimum sample rate / bit depth among linked sources, and "Auto (best source)" selects the maximum.
- [ ] Per-node volume fader modifies output amplitude from 0.0 to 2.0 (+6dB) with smooth interpolation without audible clipping or glitches.

### Node Routing & Dual UI
- [ ] The user can connect multiple source audio devices to one output (mixing).
- [ ] The user can connect one source audio device to multiple outputs (splitting/repeating).
- [ ] UI provides both an interactive visual Node Graph and an equivalent String/Table view.
- [ ] Modifying routes or parameters in the Node Graph instantly updates the String/Table view, and vice versa.
- [ ] Routing configuration can be serialized to and loaded from a configuration file (JSON).

### Quality, Verification & Repository
- [ ] Automated test suite covering DSP buffer conversion, volume scaling, resampling math, and graph route resolution with 100% test pass rate.
- [ ] Documentation is published in `docs/` detailing architecture, format conversions, and usage.
- [ ] Git commit history reflects incremental milestones with clear messages.
