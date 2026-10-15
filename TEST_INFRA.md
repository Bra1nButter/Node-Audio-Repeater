# E2E Test Infra: Windows Multi-Channel Audio Repeater & Routing Application

## Test Philosophy
- **Opaque-Box & Requirement-Driven:** Derived strictly from `ORIGINAL_REQUEST.md` and user-facing requirements rather than implementation internals.
- **Methodology:** Systematic 4-tier hierarchy:
  1. *Category-Partition Testing:* Equivalence classes covering each feature's input space.
  2. *Boundary Value Analysis (BVA):* Testing values at limits, just inside, and just outside.
  3. *Pairwise Combinatorial Testing:* Cross-feature interaction testing.
  4. *Real-World Workload Testing:* Multi-stream end-to-end routing scenarios simulating complex production workflows.

---

## Feature Inventory & Test Mapping

| # | Feature | Requirement Source | Tier 1 (Features) | Tier 2 (Boundaries) | Tier 3 (Pairwise) |
|---|---------|-------------------|:-----------------:|:-------------------:|:-----------------:|
| F01 | WASAPI Device Discovery | R1 (Line 13) | 5 | 5 | ✓ |
| F02 | WASAPI Low-Latency Streaming | R1 (Line 13) | 5 | 5 | ✓ |
| F03 | Hardware Buffer Configuration (64-512f)| R1 (Line 14) | 5 | 5 | ✓ |
| F04 | Dynamic Volume Adjustment & Anti-Click | R1 (Line 15) | 5 | 5 | ✓ |
| F05 | Sample Rate Conversion (44.1k-192k) | R1 (Line 16) | 5 | 5 | ✓ |
| F06 | Bit-Depth Conversion (16, 24, 32f) | R1 (Line 16) | 5 | 5 | ✓ |
| F07 | Channel Matrix Routing (Mono/Stereo/Surround)| R1 (Line 17) | 5 | 5 | ✓ |
| F08 | Quality Modes (Auto-worst, Auto-best, Manual)| R1 (Line 18) | 5 | 5 | ✓ |
| F09 | M:N Node Topology & Live Playback Updates | R2 (Lines 20-22) | 5 | 5 | ✓ |
| F10 | Dual-View UI: Node Graph & Canvas | R3 (Line 25) | 5 | 5 | ✓ |
| F11 | Dual-View UI: String / Tabular View | R3 (Line 26) | 5 | 5 | ✓ |
| F12 | Two-Way Synchronization Engine | R3 (Line 27) | 5 | 5 | ✓ |
| F13 | JSON Configuration Persistence | R3 / Criteria (Line 50)| 5 | 5 | ✓ |

---

## Test Architecture
- **Test Runner:** .NET CLI `dotnet test` utilizing `xUnit` 2.9+ with `Microsoft.NET.Test.Sdk`.
- **Invocation Command:**
  ```powershell
  dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release --logger "console;verbosity=normal"
  ```
- **Pass/Fail Semantics:** Exit code `0` on 100% test pass. Any failure, timeout, or uncaught exception fails the build.
- **Directory Layout:**
  ```
  tests/NodeAudioRepeater.Tests/
  ├── Tier1_Feature/
  │   ├── DeviceDiscoveryTests.cs
  │   ├── BufferConfigurationTests.cs
  │   ├── VolumeFaderTests.cs
  │   ├── ResamplerTests.cs
  │   ├── BitDepthConverterTests.cs
  │   ├── ChannelMatrixTests.cs
  │   ├── QualityModeTests.cs
  │   ├── GraphRoutingTests.cs
  │   ├── DslGrammarTests.cs
  │   └── SerializationTests.cs
  ├── Tier2_Boundary/
  │   ├── ExtremeBufferSizesTests.cs
  │   ├── ExtremeSampleRateRatioTests.cs
  │   ├── ExtremeGainAndClippingTests.cs
  │   ├── BufferUnderrunOverrunTests.cs
  │   ├── MalformedDslSyntaxTests.cs
  │   └── MalformedJsonSchemaTests.cs
  ├── Tier3_Pairwise/
  │   ├── DslToCanvasSyncTests.cs
  │   ├── TableToGraphSyncTests.cs
  │   ├── DynamicRouteAddDuringPlaybackTests.cs
  │   ├── VolumeRampingUnderLoadTests.cs
  │   └── QualityModeAutoSwitchingTests.cs
  └── Tier4_Scenarios/
      ├── StreamingAndGamingScenarioTests.cs
      ├── MultiZoneHiResRepeaterScenarioTests.cs
      ├── LivePodcastStudioScenarioTests.cs
      ├── SurroundDownmixerScenarioTests.cs
      └── DeviceInvalidationFailoverScenarioTests.cs
  ```

---

## Real-World Application Scenarios (Tier 4)

| # | Scenario | Features Exercised | Complexity |
|---|----------|--------------------|------------|
| 1 | **Streaming & Gaming Multi-Routing Rig** | F02, F03, F04, F07, F09, F12, F13 | High |
| 2 | **Multi-Zone Hi-Res Audio Repeater** | F03, F05, F06, F08, F09, F13 | High |
| 3 | **Live Podcast Studio Matrix** | F04, F07, F09, F10, F11, F12 | Medium |
| 4 | **5.1 Surround Sound Downmix to Stereo Headset** | F05, F06, F07, F08, F10 | Medium |
| 5 | **Dynamic Device Invalidation & Failover** | F01, F02, F09, F12 | High |

---

## Coverage Thresholds
- **Tier 1 (Feature Coverage):** $\ge 5$ test cases per feature ($13 \times 5 = 65$ minimum).
- **Tier 2 (Boundary & Corner Cases):** $\ge 5$ test cases per feature ($13 \times 5 = 65$ minimum).
- **Tier 3 (Cross-Feature Pairwise):** $\ge 13$ pairwise interaction tests.
- **Tier 4 (Real-World Scenarios):** $\ge 5$ end-to-end application workload scenarios.
- **Total Minimum Target:** $\ge 148$ automated test cases with 100% pass rate.
