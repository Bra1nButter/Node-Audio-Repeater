# Архитектура Node Audio Repeater

## 1. Трёхуровневая структура проекта

1. **`NodeAudioRepeater.Core`** — Доменное ядро и алгоритмы DSP:
   - Потокобезопасная модель DAG (`AudioRoutingGraphModel`), топологическая сортировка Кана (`GraphTopologySorter`), динамические порты `X + 1` на всех узлах (`AudioNode`), усиление до `400%` (`4.0f`) для повторителей и анти-сон (`EnableKeepAlive`);
   - Полифазный ресэмплер с окном Кайзера (`SincResampler`), матрица каналов ITU-R BS.775 (`ChannelMatrix`), `VolumeSmoother`, `SoftKneePeakLimiter`, `BitDepthConverter`;
   - AOT-совместимая JSON-сериализация пресетов (`PresetSerializer`, `PresetValidator`, `DeviceResolver`).
2. **`NodeAudioRepeater.Engine`** — Подсистема реального времени и аппаратный уровень WASAPI:
   - RCU-компилятор планов (`RcuPlanCompiler`, `GraphExecutionPlan`, `PlanReclamationCoordinator`) с zero-allocation сбором телеметрии XRun (`GetTotalXrunCounts`);
   - Адаптивная компенсация дрейфа кварцевых генераторов между независимыми устройствами ввода и вывода (`CaptureStep` с PI-регулятором заполнения буфера и фазонепрерывным 4-точечным кубическим микро-ASRC Catmull-Rom `±2000 ppm`, с bit-exact pass-through при синхронных часах);
   - Корректное выравнивание периода `IAudioClient3` в пределах `[MinPeriodInFrames, MaxPeriodInFrames]`, полное стартовое заполнение буфера рендера (`prefillFrames = totalBufferFrames`) без стартового рывка, MMCSS-потоки `"Pro Audio"` с приоритетом `AvrtPriority.Critical`;
   - Арендуемый пул памяти (`AudioScratchBufferPool`), `LockFreeSpscRingBuffer<float>`, `VolumeStep` (анти-сон `18 Гц / -46 dBFS`).
3. **`NodeAudioRepeater.App`** — Десктопная оболочка WPF (MVVM):
   - Центральное хранилище `AudioRoutingStateStore` (Single Source of Truth), буфер отмены/повтора `UndoRedoService` (30 шагов) и менеджер библиотеки профилей `ProfileLibraryService` с поддержкой настраиваемого профиля автозапуска (`AppSettingsModel.StartupProfileId`);
   - Холст, табличная студия, DSL-скрипт, многослойные хитбоксы кабелей/пинов, бокс-выделение, `TrayIconService` и `MemoryOptimizer`.

---

## 2. Стабилизация низколатентного тракта (`64 .. 512` сэмплов)

При работе с независимыми физическими устройствами ввода и вывода на малых буферах (`<= 512` сэмплов) возможны три источника периодических искажений раз в несколько секунд:
1. **Срыв инициализации `IAudioClient3`**: при округлении запрошенного периода `512` вверх до кратности `FundamentalPeriodInFrames` (например `128`) значение могло превысить `MaxPeriodInFrames` (`480`), вызывая откат в legacy Shared Mode. Теперь округление гарантированно удерживается внутри `[MinPeriodInFrames, MaxPeriodInFrames]`.
2. **Стартовый рывок (Burst) в Shared Mode**: неполное предзаполнение буфера рендера приводило к тому, что первый коллбэк запрашивал `totalBufferFrames - prefillFrames` (до 1024 кадров за один тик), мгновенно опустошая кольцевой буфер захвата. Теперь `RunRenderLoop` предзаполняет полный аппаратный буфер (`prefillFrames = totalBufferFrames`), обеспечивая ровный каданс с первого пакета.
3. **Расхождение кварцевых генераторов (Clock Drift 30–200 ppm)**: даже при одинаковой номинальной частоте `48000 Гц` разные звуковые карты расходятся на 2–10 сэмплов в секунду, из-за чего через несколько секунд буфер захвата неизбежно опустошался или переполнялся. В `CaptureStep` внедрён PI-регулятор целевого запаса буфера с фазонепрерывным 4-точечным кубическим микро-ASRC (Catmull-Rom, отклонение скорости `< 0.1–0.2%`, абсолютно неслышимое для уха) и защита от повторных частичных чтений после XRun.
4. **Нулевые аллокации телеметрии**: `GraphExecutionPlan.GetTotalXrunCounts` и `DesktopAudioService.GetStats()` работают по предвыделенным массивам кольцевых буферов без создания временных коллекций и давления на GC.

---

## 3. Библиотека профилей (`ProfileLibraryService`) и профиль автозапуска

- Каждый профиль сохраняется как независимый JSON-файл (`{id}.json`) в каталоге `%AppData%\NodeAudioRepeater\Profiles\`.
- В `app_settings.json` хранятся поля `StartupProfileId` и `StartupProfileName`.
- При запуске приложения `MainViewModel` проверяет `StartupProfileId`: если профиль существует, загружается он (вместе с буфером, устройствами, узлами и связями); если автозапуск не задан или профиль удалён — загружается встроенный стартовый шаблон.