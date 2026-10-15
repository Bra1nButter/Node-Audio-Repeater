# Project Plan: Ultra-Low-Latency Windows Multi-Channel Audio Routing Desktop App

## Overview
Develop a high-performance Windows desktop multi-channel audio repeater and routing application in C# (.NET 10) utilizing WASAPI with dual visual interfaces (interactive Node Graph and structured String/Tabular view), dynamic M:N routing, volume control with anti-click ramps, format/rate/bit-depth/channel conversion with auto quality matching, and configurable real-time hardware audio buffers.

## Execution Phases

### Phase 0: Survey & Discovery (In-Progress)
- **Explorer 1 (Codebase & Environment)**: Check existing workspace, files, .NET SDK version, git repository status, build tools.
- **Explorer 2 (Audio Engine & DSP)**: WASAPI interop (.NET 10, Exclusive & Shared modes, frame sizes 64-512), Resampling algorithms, Bit-depth conversion, Volume ramping, Channel matrix routing, Auto quality logic.
- **Spec Miner 1 (UI & Spec Analysis)**: UI framework architecture (Node Graph canvas, Bezier cables, meters, volume sliders, synchronized String/Tabular view), JSON schema for route configuration, test tier mapping.

### Phase 1: Project Architecture & Decomposition
- Synthesize survey findings into `PROJECT.md` (Architecture, Feature Inventory, Milestones, Interface Contracts, Code Layout).
- Create `TEST_INFRA.md` (Test philosophy, 4-tier testing hierarchy, coverage thresholds).

### Phase 2: Dual-Track Execution
- **Track A: E2E Testing Track**
  - E2E Testing Orchestrator builds test harness, runners, and comprehensive test suite across Tiers 1-4.
  - Publishes `TEST_READY.md`.
- **Track B: Implementation Milestones (Delegated to Sub-Orchestrators)**
  - Milestone 1: Audio Hardware Layer & WASAPI Engine (Exclusive/Shared endpoints, buffer sizing 64-512 frames, device discovery).
  - Milestone 2: DSP Processing & Format Conversion (Sample rate converter, bit-depth, volume ramp, channel matrix, Auto worst/best quality modes).
  - Milestone 3: M:N Routing Graph & Serialization (Multi-in / multi-out topology, thread-safe dynamic updates, mixing/splitting, JSON configuration).
  - Milestone 4: Dual-View UI (Node Graph canvas with draggable nodes & wires + String/Table view with real-time two-way synchronization).
  - Milestone 5: Integration, Pass 100% E2E Test Suite (Tiers 1-4), Documentation (`docs/`), Git commit history verification.

### Phase 3: Adversarial Coverage Hardening (Tier 5)
- White-box challenger stress testing, edge case generation, verification and fixes.

### Phase 4: Final Verification & Handover
- Forensic integrity audit.
- Verification of acceptance criteria.
- Completion report to Sentinel for Victory Audit.
