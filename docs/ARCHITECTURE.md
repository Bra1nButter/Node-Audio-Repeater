# Архитектура Node Audio Repeater

## 1. Трёхуровневая структура проекта

1. **`NodeAudioRepeater.Core`** — Доменное ядро и алгоритмы DSP:
   - Потокобезопасная модель DAG (`AudioRoutingGraphModel`), топологическая сортировка Кана (`GraphTopologySorter`), динамические порты `X + 1` на всех узлах (`AudioNode`), поузловая политика буферов (`NodeBufferMode`: `Global` / `Auto` / `Manual` вплоть до `2048` сэмплов) и аппаратно-ориентированный алгоритм `AutoBufferPolicy`;
   - Полифазный ресэмплер с окном Кайзера (`SincResampler`), матрица каналов ITU-R BS.775 (`ChannelMatrix`), `VolumeSmoother`, `SoftKneePeakLimiter`, `BitDepthConverter`;
   - AOT-совместимая JSON-сериализация пресетов (`PresetSerializer`, `PresetValidator`, `DeviceResolver`) с обратной совместимостью для профилей без поля `bufferMode`.
2. **`NodeAudioRepeater.Engine`** — Подсистема реального времени и аппаратный уровень WASAPI:
   - RCU-компилятор планов (`RcuPlanCompiler`, `GraphExecutionPlan`, `PlanReclamationCoordinator`), рассчитывающий размер `AudioScratchBufferPool` и кольцевых буферов от максимального активного поузлового буфера (`64..2048`) и частоты дискретизации;
   - **Архитектура единых мастер-часов (Single Master Clock) и развязка многовыходных схем**: ведущим назначается один активный (приоритетно не-muted) выход с наименьшим аппаратным периодом; вторичные выходы работают через `RenderOutputClockAdapter` с собственным прогревом и 4-точечным кубическим микро-ASRC (`±2500 ppm`);
   - **Двухуровневая система «Авто-буфер» (`AutoBufferPolicy` + `AutoBufferSupervisor`, Вариант А)**:
     - *Уровень 1 (предстарт)*: `DeviceEnumerator` считывает `AudioDevicePeriodCapabilities` (`IAudioClient3.GetSharedModeEnginePeriod`: `Min/Max/Fundamental/Default`), и `AutoBufferPolicy` подбирает кратный аппаратному периоду буфер (~2.67–3.0 мс на 48/96/192 кГц, `288` для VAC `MS=3`, `480` для Voicemod);
     - *Уровень 2 (рантайм)*: `WasapiStreamClient` фиксирует аппаратные `DataDiscontinuity` / опустошения рендера, а `AutoBufferSupervisor` при сбоях сначала бесшовно расширяет программную подушку (`Ступень A`, `+3 -> +6 -> +10 мс`, 0 щелчков), а при стойких сбоях изолированно повышает аппаратный буфер проблемного узла (`Ступень B`, `ReconfigureNodeBuffer`) без автоматического отката вниз до перезапуска или ручного сброса.
3. **`NodeAudioRepeater.App`** — Десктопная оболочка WPF (MVVM):
   - Центральное хранилище `AudioRoutingStateStore` (Single Source of Truth), буфер отмены/повтора `UndoRedoService` (30 шагов), `ProfileLibraryService` и синхронизированное поузловое управление буферами на холсте, в таблице и DSL;
   - Визуальная янтарная подсветка селектора буфера (`IsAutoBufferAdjusted`) при автоматическом изменении во время работы и контрастная цветовая индикация кнопок `🔊 ON` (зелёная) / `🔇 MUTE` (красная).

---

## 2. Стабилизация многовыходного и разночастотного тракта (`64 .. 2048` сэмплов)

1. **Единые мастер-часы без конкуренции выходов** и пересчёт дефицита по `MasterSampleRate / NodeSampleRate`.
2. **Двусторонний критически демпфированный PI микро-ASRC (`CaptureStep` + `RenderOutputClockAdapter`)** с чистым стартовым прогревом и бесшовным расширением `ExtraJitterMarginMs`.
3. **Поддержка крупных буферов `1024` / `2048` в Shared Mode**: `WasapiAudioClient` корректно выделяет запрошенный буфер поверх `MaxPeriodInFrames`, когда пользователь или `AutoBufferSupervisor` выбирает `>= 1024` / `2048` сэмплов.