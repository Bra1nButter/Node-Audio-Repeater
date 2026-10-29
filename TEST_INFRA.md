# E2E Test Infra: Node Audio Repeater

## Test Philosophy
- Requirement-driven, opaque-box, and non-regression.
- Baseline + Modernization Suite: All 382+ automated tests pass in Release mode (`dotnet test -c Release`).
- Methodology: Category-Partition, Boundary Value Analysis, Pairwise Combinatorial Testing, Real-Time Allocation Verification, and UI/Engine Integration Testing.

## Feature Inventory & Test Mapping
| # | Feature | Requirement Source | Tier 1 (Coverage) | Tier 2 (Boundary) | Tier 3 (Cross-Feature) | Tier 4 (Workload/E2E) |
|---|---------|-------------------|:-----------------:|:-----------------:|:----------------------:|:---------------------:|
| F1 | Custom Dark ComboBox | R1 | ✓ | ✓ | ✓ | ✓ |
| F2 | DAW Slider & Fader | R1 | ✓ | ✓ | ✓ | ✓ |
| F3 | DAW Pill RadioButtons | R1 | ✓ | ✓ | ✓ | ✓ |
| F4 | Dark TextBox Caret | R1 | ✓ | ✓ | ✓ | ✓ |
| F5 | Slim DAW Scrollbars | R1 | ✓ | ✓ | ✓ | ✓ |
| F6 | Peak VU Meter Full Fill | R1 | ✓ | ✓ | ✓ | ✓ |
| F7 | Input Device Dropdown | R2 | ✓ | ✓ | ✓ | ✓ |
| F8 | Output Device Dropdown | R2 | ✓ | ✓ | ✓ | ✓ |
| F9 | Dynamic WASAPI Reconfig | R2 | ✓ | ✓ | ✓ | ✓ |
| F10 | Preset Device Resolution | R2 | ✓ | ✓ | ✓ | ✓ |
| F11 | Device Hotplug Sync | R2 | ✓ | ✓ | ✓ | ✓ |
| F12 | Responsive Toolbar Wrap | R3 | ✓ | ✓ | ✓ | ✓ |
| F13 | Canvas Zoom & Pan Matrix | R3 | ✓ | ✓ | ✓ | ✓ |
| F14 | Floating Zoom HUD | R3 | ✓ | ✓ | ✓ | ✓ |
| F15 | Safe Splitter MinWidth | R3 | ✓ | ✓ | ✓ | ✓ |
| F16 | Interactive Minimap | R3/R4 | ✓ | ✓ | ✓ | ✓ |
| F17 | Graph-Free Table Studio | R4 | ✓ | ✓ | ✓ | ✓ |
| F18 | RMB Context Menus | R4 | ✓ | ✓ | ✓ | ✓ |
| F19 | Node Format & Channels | R4 | ✓ | ✓ | ✓ | ✓ |
| F20 | Populate All System I/O | R4 | ✓ | ✓ | ✓ | ✓ |
| F21 | 64/128-Sample & XRun Guard | R5 | ✓ | ✓ | ✓ | ✓ |
| F22 | App Settings & Auto-Start | R6 | ✓ | ✓ | ✓ | ✓ |

## Test Architecture
- Test runner: `dotnet test -c Release`
- Test project: `tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj`
- Key New Test Suites:
  - `tests/NodeAudioRepeater.Tests/App/ThemeAndControlTemplateTests.cs`
  - `tests/NodeAudioRepeater.Tests/App/AdversarialThemeAndControlStressTests.cs`
  - `tests/NodeAudioRepeater.Tests/App/DeviceSelectionAndPresetResolutionTests.cs`
  - `tests/NodeAudioRepeater.Tests/App/ResponsiveLayoutAndCanvasNavigationTests.cs`
  - `tests/NodeAudioRepeater.Tests/App/AdvancedFeaturesAndXrunProtectionTests.cs`
  - `tests/NodeAudioRepeater.Tests/Engine/DynamicStreamReconfigurationTests.cs`

## Pass/Fail Criteria
- Exit code 0 on `dotnet test -c Release`.
- Zero test failures across all test fixtures.