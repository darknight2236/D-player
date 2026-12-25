# Phase 40 Performance Benchmark

- Commit: `3480809`
- OS: Microsoft Windows NT 10.0.26300.0
- Runtime: 11.0.1
- Processor: AMD64 Family 25 Model 68 Stepping 1, AuthenticAMD (16 logical cores)
- Timestamp (UTC): 2026-12-25T04:03:07.3523027Z

## 1. DSP Throughput & Accuracy (`EbuR128Analyzer`)

| Scenario | sr/ch | sec | median ms | ms/audio-s | ×RT | alloc B/run | thread alloc B/run | LUFS | TruePeak | max LUFS err | max TP err |
|---|---|---|---|---|---|---|---|---|---|---|---|
| 44.1kHz-stereo-dynamic | 44100/2 | 60 | 138.376 | 2.306 | 433.60× | 43,504 | 43,392 | -12.660765 | 0.808257 | 0.00E+000 | 0.00E+000 |
| 48kHz-stereo-fullscale-multitone | 48000/2 | 60 | 38.163 | 0.636 | 1572.19× | 43,504 | 43,392 | -3.330206 | 1.000672 | 0.00E+000 | 0.00E+000 |
| 96kHz-stereo-dynamic | 96000/2 | 60 | 41.938 | 0.699 | 1430.69× | 43,504 | 43,392 | -12.686268 | 0.805450 | 0.00E+000 | 0.00E+000 |
| 48kHz-mono-dynamic | 48000/1 | 60 | 12.837 | 0.214 | 4673.84× | 41,120 | 41,008 | -15.674886 | 0.799026 | 0.00E+000 | 0.00E+000 |

## 2. ReplayGain End-to-End Scan

| Mode | tracks (albums+singles) | audio-s | elapsed ms | ms/track | ×RT | scanned | skipped | failed | cache writes | cache B | alloc B | Gen0/1/2 | LOH Δ after GC B |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| cold-scan | 40 (4×5+20) | 120.0 | 209.64 | 5.24 | 572.42× | 40 | 0 | 0 | 1 | 14,489 | 4,467,304 | 0/0/0 | 0 |
| cached-rescan | 40 (4×5+20) | 120.0 | 12.07 | 0.30 | 9940.60× | 0 | 40 | 0 | 0 | 14,489 | 231,512 | 0/0/0 | 0 |

## 3. Library Cache & Metadata Batch Scan

### 3.1 `JsonLibraryCache` (5 roots × 2,000 entries = 10,000 entries, file 3,588,351 B)

| Operation | elapsed ms | alloc B |
|---|---|---|
| Save all roots | 95.49 | 320,048 |
| Cold load all roots (fresh instance) | 71.92 | 19,041,432 |
| Warm load all roots (same instance) | 1.50 | 4,408 |
| Incremental save 1 root | 23.87 | 69,496 |

### 3.2 `LibraryScannerService.ReadMetadataBatchAsync` (`AtlMetadataReader`)

| Files | Tracks read | elapsed ms | ms/file | files/s | alloc B | Gen0/1/2 |
|---|---|---|---|---|---|---|
| 40 | 40 | 10.40 | 0.26 | 3845.0 | 3,260,584 | 0/0/0 |

## 4. Collection Replace Notification Overhead

| Collection | items | runs | median ms | mean ms | CollectionChanged / run | items notified / run | alloc B/run |
|---|---|---|---|---|---|---|---|
| ObservableCollection (Clear+Add) | 1,000 | 50 | 0.0336 | 0.0874 | 1,001 | 1,000 | 72,039 |
| BatchObservableCollection (ReplaceAll) | 1,000 | 50 | 0.0507 | 0.0763 | 1 | 0 | 135 |
