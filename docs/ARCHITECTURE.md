# Архитектура Node Audio Repeater

## 1. Трёхуровневая структура проекта

1. **`NodeAudioRepeater.Core`** — Доменное ядро и алгоритмы DSP:
   - Потокобезопасная модель DAG (`AudioRoutingGraphModel`), топологическая сортировка Кана (`GraphTopologySorter`), динамические порты `X + 1` на всех узлах (`AudioNode`), усиление до `400%` (`4.0f`) для повторителей и анти-сон (`EnableKeepAlive`);
   - Полифазный ресэмплер с окном Кайзера (`SincResampler`), матрица каналов ITU-R BS.775 (`ChannelMatrix`), `VolumeSmoother`, `SoftKneePeakLimiter`, `BitDepthConverter`;
   - AOT-совместимая JSON-сериализация пресетов (`PresetSerializer`, `PresetValidator`, `DeviceResolver`).
2. **`NodeAudioRepeater.Engine`** — Подсистема реального времени и аппаратный уровень WASAPI:
   - RCU-компилятор планов (`RcuPlanCompiler`, `GraphExecutionPlan`, `PlanReclamationCoordinator`) с zero-allocation сбором телеметрии XRun (`GetTotalXrunCounts`) и масштабированием ёмкости кольцевых буферов под частоту дискретизации (~170 мс запаса при 48/96/192 кГц);
   - **Архитектура единых мастер-часов (Single Master Clock) и развязка многовыходных схем**: только один ведущий активный (приоритетно не-muted) выход с наименьшим аппаратным периодом вызывает `ExecuteAudioBlock` (с масштабированием дефицита по `MasterSampleRate / NodeSampleRate` и watchdog-фейловером);
   - **Двусторонняя компенсация дрейфа кварцевых генераторов (Input + Secondary Output micro-ASRC)**: и на входах (`CaptureStep`), и на вторичных выходах (`RenderOutputClockAdapter`) работает критически демпфированный, инвариантный к частоте дискретизации PI-регулятор (`deltaSeconds`, `omega_n ~= 0.45 рад/с`, `zeta ~= 1.0`) с фазонепрерывным 4-точечным кубическим микро-ASRC Catmull-Rom (`±2500 ppm`), чистым стартовым/пост-XRun прогревом по фактическому периоду устройства (`WasapiAudioClient.ActualPeriodFrames`) и bit-exact pass-through при синхронных часах;
   - Прозрачная адаптация частоты дискретизации в `WasapiStreamClient` при откате на системный `MixFormat`, полное стартовое заполнение буфера рендера (`prefillFrames = totalBufferFrames`), MMCSS-потоки `"Pro Audio"` с приоритетом `AvrtPriority.Critical`;
   - Арендуемый пул памяти (`AudioScratchBufferPool`), `LockFreeSpscRingBuffer<float>`, `VolumeStep` (анти-сон `18 Гц / -46 dBFS`).
3. **`NodeAudioRepeater.App`** — Десктопная оболочка WPF (MVVM):
   - Центральное хранилище `AudioRoutingStateStore` (Single Source of Truth), буфер отмены/повтора `UndoRedoService` (30 шагов) и менеджер библиотеки профилей `ProfileLibraryService` с поддержкой настраиваемого профиля автозапуска (`AppSettingsModel.StartupProfileId`);
   - Холст, табличная студия, DSL-скрипт, многослойные хитбоксы кабелей/пинов, бокс-выделение, `TrayIconService` и `MemoryOptimizer`.

---

## 2. Стабилизация многовыходного и разночастотного тракта (`64 .. 1024` сэмплов)

При одновременной работе разнородных устройств (например, `Наушники` 96 кГц @ 256 сэмплов / 2.67 мс + `Колонки` 48 кГц + виртуальные кабели VAC `MS = 1 / MS = 3` + `Voicemod` 48 кГц @ 10 мс) устранены пять классов искажений и XRun:
1. **Единые мастер-часы без конкуренции выходов**: вторичные выходы больше не вызывают `ExecuteAudioBlock` и не «выдёргивают» сэмплы из входных буферов вразнобой; мастер-выход выбирается до старта потоков захвата, исключая стартовую гонку.
2. **Масштабирование дефицита между частотами (`MasterSampleRate / NodeSampleRate`)**: при переключении мастер-выхода на устройство с другой частотой (например 48 кГц на 96-кГц плане) дефицит кадров корректно пересчитывается в кванты мастер-частоты без преждевременного выхода из цикла.
3. **Адаптер часов вторичных выходов (`RenderOutputClockAdapter`)**: каждый вторичный выход имеет собственный стартовый прогрев, 32-сэмпловый кроссфейд при аварийной обрезке и микро-ASRC (`±2500 ppm`), благодаря чему независимые кварцы выходов не приводят ни к опустошениям, ни к скачкам `DiscardOldest`.
4. **Критически демпфированный PI-регулятор и стартовый прогрев `CaptureStep`**: учёт фактического периода `WasapiAudioClient.ActualPeriodFrames` (например `288`/`576` сэмплов для VAC `MS = 3`, `480` для Voicemod), временной потолок прогрева (вместо фиксированных 3 тиков) и масштабирование интегратора на `dt` полностью устраняют автоколебания скорости и биения смешанных периодов.
5. **Нулевые аллокации в реальном времени**: `CaptureStep`, `RenderOutputClockAdapter` и телеметрия `GraphExecutionPlan.GetTotalXrunCounts` работают по предвыделенным буферам без нагрузки на GC.

---

## 3. Библиотека профилей (`ProfileLibraryService`) и профиль автозапуска

- Каждый профиль сохраняется как независимый JSON-файл (`{id}.json`) в каталоге `%AppData%\NodeAudioRepeater\Profiles\`.
- В `app_settings.json` хранятся поля `StartupProfileId` и `StartupProfileName`.
- При запуске приложения `MainViewModel` проверяет `StartupProfileId`: если профиль существует, загружается он; если автозапуск не задан или профиль удалён — загружается встроенный стартовый шаблон.