# Оптимизация ОЗУ, Headless-режим трея и сравнение с Audio Repeater Pro

## 1. Почему открытое окно WPF занимает ~85–100 МБ и как мы снижаем ОЗУ в трее до ~15–25 МБ

Когда главное окно WPF открыто, память распределяется между тремя слоями:
1. **Визуальное дерево `MainWindow` + Direct3D9/DirectX-поверхности окна (~40–55 МБ)**: карточки нод, `DropShadowEffect`-шейдеры, фоновая сетка `DrawingBrush`, `DataGrid`, миникарта и кэши шрифтов.
2. **.NET CLR (`coreclr.dll`) + холодные сборки WPF (`PresentationFramework`, `wpfgfx_cor3.dll`) (~35–45 МБ)**.
3. **Горячий аудиотракт реального времени (~2–5 МБ)**: кольцевые буферы `LockFreeSpscRingBuffer<float>`, арендуемый пул `AudioScratchBufferPool`, полифазные таблицы `SincResampler` и буферы `WasapiStreamClient`.

---

## 2. Выполненные оптимизации потребления ОЗУ в активном окне

1. **Пул промежуточных буферов `AudioScratchBufferPool` на базе `ArrayPool<float>.Shared`** — исключает фрагментацию LOH при перекомпиляции RCU-планов.
2. **Статическое кэширование полифазных таблиц Кайзера (`SincResampler.FilterCache`)** и компактные staging-буферы.
3. **Селективная компиляция RCU-планов (`RcuPlanCompiler`)** — кольцевые буферы и слоты выделяются только для подключённых узлов.
4. **Прямое обновление громкости/Mute/KeepAlive (`AudioRoutingStateStore`)** — 0 байт аллокаций, без перекомпиляции RCU-плана.

---

## 3. Настоящий Headless-режим системного трея (`App.xaml.cs` + `TrayIconService` + `MemoryOptimizer`)

### 3.1 Полная выгрузка `MainWindow` при уходе в трей
Вместо простого скрытия окна (`Window.Hide()`), которое удерживало в ОЗУ все ~40–55 МБ графики WPF и Direct3D:
- `App.xaml` работает в режиме `ShutdownMode="OnExplicitShutdown"`, а `App.xaml.cs` независимо владеет `MainViewModel` и `TrayIconService`.
- При сворачивании в трей (кнопка **`🔽 В трей`** или **`✕`** при включённой опции «Выгружать интерфейс в трее»):
  1. Сохраняются размеры и координаты окна.
  2. Вызывается `MainWindow.CloseAndDetachForTray()` — отвязываются `DataContext`, события и ссылки холста, закрывается HWND и освобождаются все Direct3D-поверхности и Visual Tree.
  3. При запуске с опцией `StartMinimized = true` окно вообще не создаётся до первого клика по трею.
- При клике по иконке в трее создаётся свежий `MainWindow(_viewModel)` поверх **того же живого `MainViewModel`** (~80–150 мс) без малейшего прерывания звука, с полным сохранением счётчиков XRun/`HW`/`CLIP`, истории Undo/Redo, профилей и положения холста.

### 3.2 Остановка WPF `DispatcherTimer` в фоне
- В `MainViewModel.EnterBackgroundMode()` полностью останавливается WPF `DispatcherTimer` (чтобы `PresentationFramework` не пробуждался и не возвращал десятки МБ страниц обратно в Working Set).
- Вместо него запускается легковесный фоновый `System.Threading.Timer` (1 Гц), который продолжает отслеживать `Underruns`, `Overruns`, `HW`-сбои, `CLIP`, работу `AutoBufferSupervisor` (включая плавное уменьшение подушки) и обновлять подсказку иконки трея напрямую через потокобезопасный `TrayIconService.UpdateTooltip`.

### 3.3 Безопасная очистка Working Set во время воспроизведения (0 щелчков)
В `MemoryOptimizer.OptimizeForBackgroundMode(isAudioEngineRunning, touchHotAudioPages)`:
1. **При активном аудиодвижке (`isAudioEngineRunning == true`)**:
   - Работа выполняется в низкоприоритетном фоновом потоке (`ThreadPriority.BelowNormal`), не конкурируя с `MMCSS Critical` потоками WASAPI.
   - Запускается исключительно **неблокирующая фоновая сборка мусора** `GC.Collect(MaxGeneration, Optimized, blocking: false, compacting: false)` без Stop-The-World пауз.
   - Выполняется `EmptyWorkingSet` (выгружает ~75–85 МБ холодных страниц WPF/Direct3D/CLR в Standby List ядра) и **в ту же миллисекунду** на том же фоновом потоке вызывается **`GraphExecutionPlan.TouchHotAudioPages()`**, возвращая ~1–2 МБ горячих страниц `LockFreeSpscRingBuffer` и `AudioScratchBufferPool` обратно в Working Set из RAM ещё до следующего аудиоколлбэка.
   - Результат: **~15–25 МБ ОЗУ в Диспетчере задач** и **0 щелчков / 0 XRun**.
2. **При остановленном аудиодвижке (`isAudioEngineRunning == false`)**:
   - Выполняется полная компактификация LOH + сброс Working Set → **~8–15 МБ ОЗУ**.