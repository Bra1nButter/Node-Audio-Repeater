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

## 2026-10-16T09:53:49Z

Полномасштабная команда агентов с параллельным распределением задач по специалистам: комплексная модернизация пользовательского интерфейса приложения Node Audio Repeater, включая полную замену устаревших стилей ComboBox на премиальный темный ControlTemplate, добавление прямого интерактивного выбора аудиоисточников и аудиоприемников на самих нодах, а также реализацию полностью адаптивного интерфейса окна с поддержкой панорамирования и масштабирования холста (zoom-and-pan).

Working directory: `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app`
Integrity mode: development

## Requirements

### R1. Премиальный современный темный дизайн и кастомный ComboBox
Полностью переработать графические стили приложения, исключив любые элементы, похожие на классический Windows Forms:
- Разработать полноценный темный `ControlTemplate` для `ComboBox`: темный фон `#18181C` / `#222228`, тонкая граница `#383844`, векторная стрелка-шеврон, плавная подсветка при наведении и фокусе, а также темный выпадающий список `Popup` с элегантным скроллбаром и подсветкой элементов `#2E2E3A`.
- Унифицировать стилизацию всех элементов управления: ползунки (`Slider`), кнопки переключения (`RadioButton` и `Button`), текстовые поля ввода, пиковые индикаторы и полосы прокрутки в современном стиле профессиональных звуковых рабочих станций (DAW).

### R2. Интерактивный выбор аудиоустройства на нодах
Обеспечить возможность прямого выбора звукового устройства пользователем на карточках нод:
- Для нод входа (`InputDeviceNode`): выпадающий список со всеми активными устройствами захвата (микрофоны, линейные входы, виртуальные кабели).
- Для нод выхода (`OutputDeviceNode`): выпадающий список со всеми активными устройствами воспроизведения (наушники, динамики, виртуальные выходы).
- При смене устройства в списке: немедленное обновление `DeviceId` и `DeviceDisplayName`, динамическая переконфигурация активного аудиодвижка WASAPI без перезапуска приложения и синхронизация со строковым видом DSL и таблицей.

### R3. Адаптивная верстка окна и навигация по холсту (Zoom & Pan)
Обеспечить безупречную адаптивность интерфейса при любых размерах окна (от минимального 900x600 до полноэкранного 4K):
- Верхняя панель инструментов (`Toolbar`) компонуется с использованием адаптивного оборачивания (`WrapPanel` или гибкой сетки), предотвращая обрезание кнопок, переключателей и бейджей задержки.
- Холст нод (`Canvas`) оснащается поддержкой свободного панорамирования (drag-to-pan зажатием средней кнопки мыши или перетаскиванием свободного пространства) и плавного масштабирования (zoom колесиком мыши от 50% до 200%).
- В строковом/табличном представлении (`StringTable`) колонки редактора DSL и таблицы маршрутов получают защитные минимальные ширины (`MinWidth`) и отзывчивый разделитель (`GridSplitter`), исключающий схлопывание областей.

## Acceptance Criteria

### Визуальный стиль и контролы
- [ ] Все выпадающие списки `ComboBox` (в тулбаре, карточках нод и таблице) используют темный кастомный шаблон без белых рамок и классических Win32-артефактов.
- [ ] Выпадающий список `Popup` имеет темный фон, скругленные углы и аккуратную подсветку при наведении.

### Выбор устройств на нодах
- [ ] Карточка ноды захвата отображает выпадающий список физических и виртуальных входов с возможностью выбора любого доступного микрофона.
- [ ] Карточка ноды вывода отображает выпадающий список физических и виртуальных выходов с возможностью выбора любого доступного устройства вывода.
- [ ] Смена устройства на лету обновляет аудиопоток в `DesktopAudioService` / `AudioGraphEngine`.
- [ ] Выбранное устройство корректно сохраняется в пресет JSON и экспортируется в текст DSL.

### Адаптивность и навигация
- [ ] При изменении размера окна и разворачивании на весь экран элементы тулбара адаптируются без наложений и обрезания текста.
- [ ] Холст масштабируется колесиком мыши (zoom) и панорамируется (pan), позволяя комфортно работать со сложными схемами.
- [ ] Разделитель между DSL-редактором и таблицей маршрутов не допускает схлопывания панелей в нулевую ширину.
- [ ] Все автоматические тесты (365+) компилируются и проходят со 100% успехом (`dotnet test -c Release`).
