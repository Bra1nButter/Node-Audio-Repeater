# Progress — survey_ui_explorer_1

- Last visited: 2026-10-16T10:19:00Z
- Status: Deep investigation of UI styling and controls complete; formulating survey report and handoff
- Baseline test status: 365/365 tests passed in Release mode (6.0s)
- Key discoveries:
  1. ComboBox lacks any ControlTemplate; default Aero2 template causes WinForms/Win32 artifacts (OS toggle button, white/light-gray dropdown popup border, bright blue selection highlight, wide system scrollbars).
  2. Slider lacks ControlTemplate; uses standard 3D beveled Aero2 thumb.
  3. RadioButton lacks styling; uses standard OS round bullet.
  4. TextBox lacks global style; caret defaults to black (invisible on dark backgrounds).
  5. Peak VU Meter bug: `PeakLevelWidthPercent` bound directly to `Width` in pixels, filling only 100px out of 240px (41.6% maximum fill).
  6. ScrollViewer / ScrollBar lacks dark styling, exposing standard 17px light gray OS scrollbars on large lists.
