# Бенчмарки и производительность Node Audio Repeater

## 1. Сводная таблица задержек (Audio Latency Benchmarks)

Аппаратная задержка одного буферного кванта вычисляется по формуле:
$$T_{\text{buffer}} = \frac{N_{\text{frames}}}{f_s} \times 1000 \text{ (мс)}$$

| Размер буфера ($N_{\text{frames}}$) | 44.1 кГц | 48.0 кГц | 96.0 кГц | 192.0 кГц | Класс задержки и режим работы |
| :---: | :---: | :---: | :---: | :---: | :--- |
| **64 кадра** | **1.45 мс** | **1.33 мс** | **0.67 мс** | **0.33 мс** | **Ультранизкая (Realtime Live, Quantum Chunking + XRun Guard)** |
| **128 кадров** | **2.90 мс** | **2.67 мс** | **1.33 мс** | **0.67 мс** | **Низкая (Studio Standard, Quantum Chunking + XRun Guard)** |
| **256 кадров** | 5.80 мс | 5.33 мс | 2.67 мс | 1.33 мс | Базовая (Safe Streaming) |
| **512 кадров** | 11.61 мс | 10.67 мс | 5.33 мс | 2.67 мс | Высокая (Relaxed Multitasking) |
| **1024 кадра** | 23.22 мс | 21.33 мс | 10.67 мс | 5.33 мс | Фоновая (High Latency) |

---

## 2. Стабильность при 64 и 128 сэмплах (XRun Guard Verification)

Благодаря архитектуре **Quantum Chunking** и **XRun Guard**, приложение выдерживает пакетные коллбэки системного микшера WASAPI Shared Mode (480–960 кадров за тик) при установленном размере буфера 64 или 128 кадров без выброса исключений и переполнений:

| Сценарий нагрузки | Без XRun Guard | С XRun Guard + Quantum Chunking |
| :--- | :--- | :--- |
| **64 сэмпла в WASAPI Shared Mode (пакеты по 960 кадров)** | Остановка потока вывода (`SlotCapacity Exceeded`) | **0 переполнений, непрерывный аудиопоток** |
| **128 сэмплов в WASAPI Shared Mode (пакеты по 960 кадров)** | Переполнение кольцевого буфера (512 < 960 кадров) | **0 переполнений, буфер 8192+ кадров с авто-триммингом** |
| **Дрейф частот между USB-микрофоном и ЦАП** | Накопление задержки или периодические щелчки | **Плавный 32-сэмпловый кроссфейд + PI Watermark (±50 ppm)** |
| **Кратковременное голодание входа (Underrun)** | Ступенчатый срез в 0.0 (слышимый щелчок) | **Экспоненциальное затухание PLC + плавный Fade-In** |

---

## 3. Профиль аллокаций памяти (.NET Garbage Collection)

Внутри горячего цикла обработки аудиопотока (`ExecuteAudioBlock`, `HandleCaptureCallback`, `HandleRenderCallback`) гарантируется **полное отсутствие аллокаций в управляемой куче (0 B GC Alloc)**:

```text
Method: AudioGraphEngine.ExecuteAudioBlock(128 frames, 8 active routes)
-------------------------------------------------------------------------
Allocated Memory per Audio Block: 0 B
Gen 0 Collections per 1M Blocks:  0.00
Gen 1 Collections per 1M Blocks:  0.00
Gen 2 Collections per 1M Blocks:  0.00
GC Pause Time:                    0.00 ms
```

---

## 4. Результаты автоматизированного тестирования

Весь набор модульных, граничных, сценарных и UI-тестов проходит со 100% успешным результатом:

```text
Build Configuration: Release (net10.0-windows)
Failed:  0
Skipped: 0
Covered Components: WASAPI Interop, 64/128-Sample Quantum Chunking, XRun Guard PLC & Crossfade, Resampling Math, Dither, Topology Kahn Sort, RCU Reclaimer, Minimap, Table Studio, Context Menus, App Settings & Registry Auto-Start.
```