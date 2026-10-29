# Dispatch Messages

## 2026-10-16T10:01:00Z
You are the Project Orchestrator (teamwork_preview_orchestrator).

## Identity & Workspace
- Archetype: teamwork_preview_orchestrator
- Working directory: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\orchestrator_ui
- Sentinel conversation ID: b1fd12f6-f805-4911-aab3-612f3eb5883f
- Authoritative User Request: C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\ORIGINAL_REQUEST.md (specifically the latest request under ## 2026-10-16T09:53:49Z)

## Context
The codebase is located at `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app`.
Current test suite status: 365/365 tests pass (`dotnet test -c Release`).
The existing solution consists of:
- `src/NodeAudioRepeater.Core`
- `src/NodeAudioRepeater.Engine`
- `src/NodeAudioRepeater.App` (WPF UI)
- `tests/NodeAudioRepeater.Tests`

## Mission & Requirements
Execute a full-scale specialist team workflow to modernize the Node Audio Repeater UI according to the requirements:

### R1. Премиальный современный темный дизайн и кастомный ComboBox
- Разработать полноценный темный `ControlTemplate` для `ComboBox`: темный фон `#18181C` / `#222228`, тонкая граница `#383844`, векторная стрелка-шеврон, плавная подсветка при наведении и фокусе, темный выпадающий список `Popup` с элегантным скроллбаром и подсветкой элементов `#2E2E3A`.
- Унифицировать стилизацию всех элементов управления (Slider, RadioButton, Button, текстовые поля, пиковые индикаторы, полосы прокрутки) в стиле профессиональных DAW.

### R2. Интерактивный выбор аудиоустройства на нодах
- Для нод входа (`InputDeviceNode`): выпадающий список со всеми активными устройствами захвата.
- Для нод выхода (`OutputDeviceNode`): выпадающий список со всеми активными устройствами воспроизведения.
- При смене устройства в списке: немедленное обновление `DeviceId` и `DeviceDisplayName`, динамическая переконфигурация активного аудиодвижка WASAPI без перезапуска приложения и синхронизация со строковым видом DSL и таблицей.

### R3. Адаптивная верстка окна и навигация по холсту (Zoom & Pan)
- Верхняя панель инструментов (`Toolbar`) с адаптивным оборачиванием (WrapPanel или гибкая сетка), исключающим обрезание кнопок и бейджей.
- Холст нод (`Canvas`) со свободным панорамированием (drag-to-pan) и плавным масштабированием (zoom колесиком мыши 50%–200%).
- В строковом/табличном представлении: защитные `MinWidth` и отзывчивый `GridSplitter` без схлопывания в нулевую ширину.

### Quality & Acceptance Criteria
- 100% прохождение всех тестов (`dotnet test -c Release`). Добавить новые тесты для нового функционала (выбор устройств на нодах, переконфигурация WASAPI, zoom & pan математика/трансформации, сериализация и т.д.).
- Сохранение и загрузка пресетов JSON и экспорт DSL с новыми параметрами устройств.
- Четкие коммиты в git по этапам.
