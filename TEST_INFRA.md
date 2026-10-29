# E2E Test Infra: Node Audio Repeater UI Modernization

## Test Philosophy
- Requirement-driven, opaque-box, and non-regression.
- Baseline: 365/365 existing tests pass in Release mode (`dotnet test -c Release`).
- Methodology: Category-Partition, Boundary Value Analysis, Pairwise Combinatorial Testing, and UI/Engine Integration Testing.

## Feature Inventory & Test Mapping
| # | Feature | Requirement Source | Tier 1 (Coverage) | Tier 2 (Boundary) | Tier 3 (Cross-Feature) | Tier 4 (Workload/E2E) |
|---|---------|-------------------|:-----------------:|:-----------------:|:----------------------:|:---------------------:|
| F1 | Custom Dark ComboBox | R1 | 5 | 5 | ✓ | ✓ |
| F2 | DAW Slider & Fader | R1 | 5 | 5 | ✓ | ✓ |
| F3 | DAW Pill RadioButtons | R1 | 5 | 5 | ✓ | ✓ |
| F4 | Dark TextBox Caret | R1 | 5 | 5 | ✓ | ✓ |
| F5 | Slim DAW Scrollbars | R1 | 5 | 5 | ✓ | ✓ |
| F6 | Peak VU Meter Full Fill | R1 | 5 | 5 | ✓ | ✓ |
| F7 | Input Device Dropdown | R2 | 5 | 5 | ✓ | ✓ |
| F8 | Output Device Dropdown | R2 | 5 | 5 | ✓ | ✓ |
| F9 | Dynamic WASAPI Reconfig | R2 | 5 | 5 | ✓ | ✓ |
| F10 | Preset Device Resolution | R2 | 5 | 5 | ✓ | ✓ |
| F11 | Device Hotplug Sync | R2 | 5 | 5 | ✓ | ✓ |
| F12 | Responsive Toolbar Wrap | R3 | 5 | 5 | ✓ | ✓ |
| F13 | Canvas Zoom & Pan Matrix | R3 | 5 | 5 | ✓ | ✓ |
| F14 | Floating Zoom HUD | R3 | 5 | 5 | ✓ | ✓ |
| F15 | Safe Splitter MinWidth | R3 | 5 | 5 | ✓ | ✓ |

## Test Architecture
- Test runner: `dotnet test -c Release`
- Test project: `tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj`
- Mock Stream Clients: `NodeAudioRepeater.Tests.Mocks.MockAudioStreamClient` allowing tests without physical WASAPI audio hardware.
- UI Test Harness: ViewModel testing, WPF STA Dispatcher simulation, and Transform matrix validation.

## Pass/Fail Criteria
- Exit code 0 on `dotnet test -c Release`.
- Zero test failures across all 365 existing + new test fixtures.
