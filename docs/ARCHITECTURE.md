# Архитектура Node Audio Repeater

## 1. Трёхуровневая структура проекта

1. **`NodeAudioRepeater.Core`** — Доменное ядро и алгоритмы DSP:
   - Потокобезопасная модель DAG (`AudioRoutingGraphModel`), топологическая сортировка Кана (`GraphTopologySorter`), динамические порты `X + 1` на всех узлах (`AudioNode`), поузловая политика буферов (`NodeBufferMode`: `Global` / `Auto` / `Manual` вплоть до `2048` сэмплов) и аппаратно-ориентированный алгоритм `AutoBufferPolicy` (~5.3 мс базовый ориентир в Shared Mode, ~2.7 мс в Exclusive Mode);
   - Полифазный ресэмплер с окном Кайзера (`SincResampler`), матрица каналов ITU-R BS.775 (`ChannelMatrix`), `VolumeSmoother`, `SoftKneePeakLimiter`, `BitDepthConverter`;
   - AOT-совместимая JSON-сериализация пресетов (`PresetSerializer`, `PresetValidator`, `DeviceResolver`) с обратной совместимостью для профилей без поля `bufferMode`.
2. **`NodeAudioRepeater.Engine`** — Подсистема реального времени и аппаратный уровень WASAPI:
   - RCU-компилятор планов (`RcuPlanCompiler`, `GraphExecutionPlan`, `PlanReclamationCoordinator`), рассчитывающий размер `AudioScratchBufferPool` и кольцевых буферов от максимального активного поузлового буфера (`64..2048`) и частоты дискретизации;
   - **Архитектура единых мастер-часов (Single Master Clock) и развязка многовыходных схем**: ведущим назначается один активный (приоритетно не-muted) выход с наименьшим аппаратным периодом; вторичные выходы работают через `RenderOutputClockAdapter` с собственным прогревом и 4-точечным кубическим микро-ASRC (`±2500 ppm`);
   - **Двухуровневая система «Авто-буфер» (`AutoBufferPolicy` + `AutoBufferSupervisor`)**:
     - *Уровень 1 (предстарт)*: `DeviceEnumerator` считывает `AudioDevicePeriodCapabilities` (`IAudioClient3.GetSharedModeEnginePeriod`: `Min/Max/Fundamental/Default`), и `AutoBufferPolicy` подбирает кратный аппаратному периоду буфер (~5.3 мс в Shared Mode: `256` @ 48 кГц, `512` @ 96 кГц, `576` @ VAC `MS=3`, `480` @ Voicemod, `1024` @ 192 кГц);
     - *Уровень 2 (рантайм)*: `WasapiStreamClient` фиксирует аппаратные сбои (`DataDiscontinuity`, пакетные заторы захвата, голодание/опоздание буфера рендера `HW`);
       - *Ступень A (бесшовная двусторонняя подушка)*: при сбоях расширяет `ExtraJitterMarginMs` (`0 -> +3 -> +6 -> +10 мс`) без перезапуска потока, а при **20 секундах чистой работы без сбоев автоматически плавно уменьшает подушку обратно (`+10 -> +6 -> +3 -> 0 мс`)** с 0 щелчков;
       - *Ступень B (аппаратный шаг вверх)*: монотонно повышает настроенный аппаратный буфер проблемного узла (`512 -> 1024 -> 2048`, без зацикливания на фиксированном 10-мс периоде legacy Shared Mode) и при включённой настройке `PersistAutoBufferAdjustments` запоминает результат в `app_settings.json` (`LearnedAutoBuffers`).
3. **`NodeAudioRepeater.App`** — Десктопная оболочка WPF (MVVM):
   - Центральное хранилище `AudioRoutingStateStore` (Single Source of Truth), буфер отмены/повтора `UndoRedoService` (30 шагов), `ProfileLibraryService`, синхронизированное поузловое управление буферами и опция сохранения калибровки авто-режима;
   - Визуальная янтарная подсветка селектора буфера (`IsAutoBufferAdjusted`), отображение аппаратных сбоев `HW` на карточке и контрастная цветовая индикация кнопок `🔊 ON` (зелёная) / `🔇 MUTE` (красная).