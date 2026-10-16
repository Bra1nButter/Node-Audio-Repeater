# Документация проекта Node Audio Repeater

Добро пожаловать в репозиторий технической документации **Node Audio Repeater** — многоканального повторителя и маршрутизатора звуковых каналов для Windows с ультранизкой задержкой (от ~1.3 мс).

---

## 📚 Разделы документации

1. [**Архитектура системы (ARCHITECTURE.md)**](file:///C:/Users/vladk/.gemini/antigravity/worktrees/Node-Audio-Repeater/audio_routing_desktop_app/docs/ARCHITECTURE.md)
   - Обзор трёхуровневой архитектуры (Core, Engine, App).
   - Интеграция с Windows CoreAudio / WASAPI (Exclusive/Shared режимы, Event-driven streaming).
   - Топологический граф, проверка циклов (Kahn's TopoSort) и изоляция scratch-буферов при разветвлении.
   - Движок реального времени RCU (Read-Copy-Update) с нулевыми аллокациями в GC (Zero Allocation).
   - DSP конвейер: Sinc-ресэмплер (Kaiser-Bessel), TPDF дизеринг, матрица каналов M:N, сглаживание громкости и пиковый лимитер.
   - Дуальная архитектура интерфейса (WPF MVVM, холст нод с кривыми Безье и строковый DSL редактор).

2. [**Руководство пользователя (USER_GUIDE.md)**](file:///C:/Users/vladk/.gemini/antigravity/worktrees/Node-Audio-Repeater/audio_routing_desktop_app/docs/USER_GUIDE.md)
   - Системные требования и запуск приложения.
   - Работа с визуальной картой нод: создание, соединение пинов, регулировка громкости, VU-индикаторы уровня.
   - Работа со строковым/табличным представлением: грамматика DSL, пакетное редактирование и подсветка ошибок.
   - Стратегии автоподбора качества («Авто (лучший источник)», «Авто (худший источник)», «Ручной»).
   - Настройка аппаратного буфера задержки (64, 128, 256, 512, 1024 кадра).
   - Сохранение и загрузка пресетов JSON с интеллектуальным сопоставлением отключенных устройств.

3. [**Бенчмарки и производительность (BENCHMARKS.md)**](file:///C:/Users/vladk/.gemini/antigravity/worktrees/Node-Audio-Repeater/audio_routing_desktop_app/docs/BENCHMARKS.md)
   - Таблица аппаратных задержек на частотах 44.1, 48, 96 и 192 кГц.
   - Анализ работы нативного мультимедийного таймера 1 мс (`timeBeginPeriod(1)`) и MMCSS «Pro Audio».
   - Верификация отсутствия GC-пауз и аллокаций в аудиоцикле (`LockFreeSpscRingBuffer<float>`).
   - Измерения SNR (>108 дБ) и THD+N (<0.0008%) алгоритмов DSP.
   - Отчет о 100% успешном прохождении 365 тестов.

4. [**Справочник API и спецификации форматов (API_REFERENCE.md)**](file:///C:/Users/vladk/.gemini/antigravity/worktrees/Node-Audio-Repeater/audio_routing_desktop_app/docs/API_REFERENCE.md)
   - Спецификация структуры JSON-пресетов (`GraphPresetDto`, `NodePresetDto`, `LinkPresetDto`).
   - Полная EBNF грамматика языка разметки DSL маршрутизации.
   - Описание C# классов и интерфейсов движка (`AudioRoutingGraphModel`, `RcuPlanCompiler`, `PlanReclamationCoordinator`, `SincResampler`, `VolumeSmoother`).

---

## 🚀 Быстрый старт разработчика

### Сборка проекта:
```powershell
dotnet build NodeAudioRepeater.sln -c Release
```

### Запуск полного набора тестов:
```powershell
dotnet test --configuration Release
```

### Запуск десктопного приложения:
```powershell
dotnet run --project src/NodeAudioRepeater.App -c Release
```
