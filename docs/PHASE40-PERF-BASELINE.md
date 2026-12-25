# Phase 40 Performance Benchmark

- Commit: `5426906`
- OS: Microsoft Windows NT 10.0.26300.0
- Runtime: 11.0.1
- Processor: AMD64 Family 25 Model 68 Stepping 1, AuthenticAMD (16 logical cores)
- Timestamp (UTC): 2026-12-25T03:20:06.4365206Z

## 1. DSP Throughput & Accuracy (`EbuR128Analyzer`)

| Scenario | sr/ch | sec | median ms | ms/audio-s | ×RT | alloc B/run | thread alloc B/run | LUFS | TruePeak | max LUFS err | max TP err |
|---|---|---|---|---|---|---|---|---|---|---|---|
| 44.1kHz-stereo-dynamic | 44100/2 | 60 | 180.488 | 3.008 | 332.43× | 39,016 | 38,904 | -12.660765 | 0.808257 | 0.00E+000 | 0.00E+000 |
| 48kHz-stereo-fullscale-multitone | 48000/2 | 60 | 184.815 | 3.080 | 324.65× | 39,016 | 38,904 | -3.330206 | 1.000672 | 0.00E+000 | 0.00E+000 |
| 96kHz-stereo-dynamic | 96000/2 | 60 | 217.786 | 3.630 | 275.50× | 39,016 | 38,904 | -12.686268 | 0.805450 | 0.00E+000 | 0.00E+000 |
| 48kHz-mono-dynamic | 48000/1 | 60 | 90.872 | 1.515 | 660.27× | 38,792 | 38,680 | -15.674886 | 0.799026 | 0.00E+000 | 0.00E+000 |

## 2. ReplayGain End-to-End Scan

| Mode | tracks (albums+singles) | audio-s | elapsed ms | ms/track | ×RT | scanned | skipped | failed | cache writes | cache B | alloc B | Gen0/1/2 | LOH Δ after GC B |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| cold-scan | 40 (4×5+20) | 120.0 | 863.75 | 21.59 | 138.93× | 40 | 0 | 0 | 24 | 17,535 | 18,990,736 | 3/3/3 | 3,146,400 |
| cached-rescan | 40 (4×5+20) | 120.0 | 24.67 | 0.62 | 4864.82× | 0 | 40 | 0 | 0 | 17,535 | 3,480,160 | 0/0/0 | 0 |

## 3. Library Cache & Metadata Batch Scan

### 3.1 `JsonLibraryCache` (5 roots × 2,000 entries = 10,000 entries, file 4,608,398 B)

| Operation | elapsed ms | alloc B |
|---|---|---|
| Save all roots | 222.55 | 91,682,384 |
| Cold load all roots (fresh instance) | 469.95 | 238,792,312 |
| Warm load all roots (same instance) | 553.34 | 146,535,496 |
| Incremental save 1 root | 116.85 | 26,883,632 |

### 3.2 `LibraryScannerService.ReadMetadataBatchAsync` (`AtlMetadataReader`)

| Files | Tracks read | elapsed ms | ms/file | files/s | alloc B | Gen0/1/2 |
|---|---|---|---|---|---|---|
| 40 | 40 | 15.10 | 0.38 | 2648.3 | 6,389,008 | 0/0/0 |

## 4. Collection Replace Notification Overhead

| Collection | items | runs | median ms | mean ms | CollectionChanged / run | items notified / run | alloc B/run |
|---|---|---|---|---|---|---|---|
| ObservableCollection (Clear+Add) | 1,000 | 50 | 0.0339 | 0.0907 | 1,001 | 1,000 | 72,531 |
