using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.ReplayGain;
using DPlayer.ViewModels;

namespace AudioBench;

internal sealed record Phase40Options(
    bool SelfTest,
    string Commit,
    string JsonPath,
    string MarkdownPath);

internal sealed record Phase40GcMetrics(
    long TotalAllocatedBytes,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    long Gen2SizeBeforeBytes,
    long Gen2SizeAfterGcBytes,
    long LohSizeBeforeBytes,
    long LohSizeAfterGcBytes,
    long LohDeltaAfterGcBytes);

internal sealed record DspScenarioResult(
    string Name,
    int SampleRate,
    int Channels,
    int Seconds,
    int ChunkFloats,
    int Runs,
    double MedianElapsedMs,
    double MeanElapsedMs,
    double MsPerAudioSecond,
    double RealtimeFactor,
    long AllocatedBytesPerRun,
    long ThreadAllocatedBytesPerRun,
    double? IntegratedLufs,
    double? ReplayGain2Db,
    double TruePeak,
    double? ReferenceLufs,
    double ReferenceTruePeak,
    double MaxLufsAbsError,
    double MaxTruePeakAbsError);

internal sealed record ReplayGainPhaseResult(
    string Mode,
    int TrackCount,
    int AlbumGroupCount,
    int SingleTrackAlbumCount,
    double TotalAudioSeconds,
    double ElapsedMs,
    double MsPerTrack,
    double RealtimeFactor,
    int ScannedCount,
    int SkippedCount,
    int FailedCount,
    int CacheWriteCount,
    long CacheFileSizeBytes,
    Phase40GcMetrics Gc);

internal sealed record LibraryCacheBenchmarkResult(
    int RootCount,
    int EntriesPerRoot,
    int TotalEntries,
    double SaveAllRootsElapsedMs,
    long SaveAllRootsAllocatedBytes,
    double ColdLoadAllRootsElapsedMs,
    long ColdLoadAllRootsAllocatedBytes,
    double WarmLoadAllRootsElapsedMs,
    long WarmLoadAllRootsAllocatedBytes,
    double IncrementalSaveOneRootElapsedMs,
    long IncrementalSaveOneRootAllocatedBytes,
    long CacheFileSizeBytes);

internal sealed record LibraryMetadataBatchResult(
    int FileCount,
    int TracksRead,
    double ElapsedMs,
    double MsPerFile,
    double FilesPerSecond,
    long AllocatedBytes,
    Phase40GcMetrics Gc);

internal sealed record LibraryBenchmarkResult(
    LibraryCacheBenchmarkResult Cache,
    LibraryMetadataBatchResult MetadataBatch);

internal sealed record CollectionReplaceRow(
    string Name,
    int ItemCount,
    int Runs,
    double MedianElapsedMs,
    double MeanElapsedMs,
    int CollectionChangedCount,
    long TotalItemsNotified,
    long AllocatedBytesPerRun);

internal sealed record Phase40Report(
    string Suite,
    bool IsSelfTest,
    string Commit,
    string Os,
    string Runtime,
    string? Processor,
    int ProcessorCount,
    DateTime TimestampUtc,
    IReadOnlyList<DspScenarioResult> Dsp,
    IReadOnlyList<ReplayGainPhaseResult> ReplayGain,
    LibraryBenchmarkResult Library,
    IReadOnlyList<CollectionReplaceRow> CollectionReplace);

internal static class Phase40Bench
{
    private const double AccuracyTolerance = 1e-12;
    private const int DspChunkFloats = 16_384;

    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
    };

    public static void Run(string[] args)
    {
        var options = ParseOptions(args);
        if (options.SelfTest)
        {
            RunSelfTest();
            return;
        }

        string tempRoot = CreateTempRoot();
        try
        {
            var report = RunSuite(options, tempRoot);
            WriteJson(options.JsonPath, report);
            WriteMarkdown(options.MarkdownPath, report);
            Console.WriteLine($"Phase 40 AudioBench wrote {options.JsonPath} and {options.MarkdownPath}.");
        }
        finally
        {
            CleanupTempRoot(tempRoot);
        }
    }

    private static Phase40Options ParseOptions(string[] args)
    {
        bool selfTest = args.Contains("--self-test", StringComparer.Ordinal);
        string commit = GetString(args, "--commit", "unknown");
        string jsonPath = GetString(args, "--json", "docs/PHASE40-PERF-BASELINE.json");
        string markdownPath = GetString(args, "--out", "docs/PHASE40-PERF-BASELINE.md");
        return new Phase40Options(selfTest, commit, jsonPath, markdownPath);
    }

    private static string GetString(string[] args, string name, string fallback)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
    }

    private static void RunSelfTest()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            var report = RunSuite(
                new Phase40Options(SelfTest: true, Commit: "self-test", JsonPath: string.Empty, MarkdownPath: string.Empty),
                tempRoot);

            if (report.Dsp.Count != 4 || report.Dsp.Any(d => d.MedianElapsedMs <= 0 || d.RealtimeFactor <= 0))
                throw new InvalidOperationException("DSP self-test produced invalid timing metrics.");
            if (report.ReplayGain.Count != 2 || report.ReplayGain.Any(r => r.ElapsedMs <= 0))
                throw new InvalidOperationException("ReplayGain self-test produced invalid timing metrics.");
            if (report.Library.Cache.TotalEntries <= 0 || report.Library.MetadataBatch.TracksRead <= 0)
                throw new InvalidOperationException("Library self-test produced invalid metrics.");
            if (report.CollectionReplace.Count < 2
                || report.CollectionReplace[0].CollectionChangedCount <= 0
                || report.CollectionReplace[1].CollectionChangedCount != 1)
                throw new InvalidOperationException("CollectionReplace self-test produced invalid metrics.");
        }
        finally
        {
            CleanupTempRoot(tempRoot);
        }

        if (Directory.Exists(tempRoot))
            throw new IOException($"Temp directory was not cleaned up: {tempRoot}");

        Console.WriteLine($"Phase 40 AudioBench self-test passed (temp dir cleaned: {!Directory.Exists(tempRoot)}).");
    }

    private static Phase40Report RunSuite(Phase40Options options, string tempRoot)
    {
        bool quick = options.SelfTest;

        int dspSeconds = quick ? 2 : 60;
        int dspWarmup = quick ? 0 : 1;
        int dspRuns = quick ? 1 : 3;

        int albumCount = quick ? 1 : 4;
        int tracksPerAlbum = quick ? 2 : 5;
        int singleAlbumCount = quick ? 2 : 20;
        double wavSeconds = quick ? 0.5 : 3.0;

        int cacheRoots = quick ? 2 : 5;
        int entriesPerRoot = quick ? 100 : 2_000;

        int collectionItems = quick ? 100 : 1_000;
        int collectionWarmup = quick ? 1 : 5;
        int collectionRuns = quick ? 3 : 50;

        var dspResults = RunDspBenchmarks(dspSeconds, dspWarmup, dspRuns);

        var corpus = GenerateAudioCorpus(
            Path.Combine(tempRoot, "audio-corpus"),
            albumCount,
            tracksPerAlbum,
            singleAlbumCount,
            wavSeconds);

        var replayGainResults = RunReplayGainBenchmarks(
            Path.Combine(tempRoot, "rg-cache"),
            corpus);

        var libraryResult = RunLibraryBenchmarks(
            Path.Combine(tempRoot, "library-cache"),
            cacheRoots,
            entriesPerRoot,
            corpus.AllFilePaths);

        var collectionResults = RunCollectionReplaceBenchmarks(
            collectionItems,
            collectionWarmup,
            collectionRuns);

        return new Phase40Report(
            Suite: "phase40",
            IsSelfTest: quick,
            Commit: options.Commit,
            Os: Environment.OSVersion.ToString(),
            Runtime: Environment.Version.ToString(),
            Processor: Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            ProcessorCount: Environment.ProcessorCount,
            TimestampUtc: DateTime.UtcNow,
            Dsp: dspResults,
            ReplayGain: replayGainResults,
            Library: libraryResult,
            CollectionReplace: collectionResults);
    }

    private static IReadOnlyList<DspScenarioResult> RunDspBenchmarks(int seconds, int warmupRuns, int runs)
    {
        var specs = new (string Name, int SampleRate, int Channels, DspSignalKind Kind)[]
        {
            ("44.1kHz-stereo-dynamic", 44_100, 2, DspSignalKind.DynamicMusic),
            ("48kHz-stereo-fullscale-multitone", 48_000, 2, DspSignalKind.FullScaleMultiTone),
            ("96kHz-stereo-dynamic", 96_000, 2, DspSignalKind.DynamicMusic),
            ("48kHz-mono-dynamic", 48_000, 1, DspSignalKind.DynamicMusic),
        };

        var results = new List<DspScenarioResult>(specs.Length);
        foreach (var spec in specs)
        {
            float[] signal = GenerateDspSignal(spec.SampleRate, spec.Channels, seconds, spec.Kind);

            var reference = AnalyzeWithNaiveScalarReference(signal, spec.SampleRate, spec.Channels, DspChunkFloats);
            if (!reference.IntegratedLufs.HasValue)
                throw new InvalidOperationException($"Reference LUFS was null for scenario '{spec.Name}'.");

            for (int w = 0; w < warmupRuns; w++)
                _ = AnalyzeWithProduction(signal, spec.SampleRate, spec.Channels, DspChunkFloats);

            ForceFullGc();

            var elapsedMsSamples = new double[runs];
            long totalAlloc = 0;
            long threadAlloc = 0;
            double maxLufsError = 0.0;
            double maxPeakError = 0.0;
            EbuR128TrackAnalysis? lastAnalysis = null;

            for (int r = 0; r < runs; r++)
            {
                long procBefore = GC.GetTotalAllocatedBytes(precise: true);
                long threadBefore = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();

                var analysis = AnalyzeWithProduction(signal, spec.SampleRate, spec.Channels, DspChunkFloats);

                elapsedMsSamples[r] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                threadAlloc += GC.GetAllocatedBytesForCurrentThread() - threadBefore;
                totalAlloc += GC.GetTotalAllocatedBytes(precise: true) - procBefore;

                if (!analysis.IntegratedLufs.HasValue)
                    throw new InvalidOperationException($"Production LUFS was null for scenario '{spec.Name}'.");

                double lufsErr = Math.Abs(analysis.IntegratedLufs.Value - reference.IntegratedLufs.Value);
                double peakErr = Math.Abs(analysis.TruePeak - reference.TruePeak);
                if (!(lufsErr <= maxLufsError)) maxLufsError = lufsErr;
                if (!(peakErr <= maxPeakError)) maxPeakError = peakErr;
                lastAnalysis = analysis;
            }

            if (!(maxLufsError <= AccuracyTolerance) || !(maxPeakError <= AccuracyTolerance))
            {
                throw new InvalidOperationException(
                    $"DSP accuracy check failed for '{spec.Name}': " +
                    $"LUFS err={maxLufsError:E3}, TruePeak err={maxPeakError:E3} (limit={AccuracyTolerance:E1}).");
            }

            double medianMs = Median(elapsedMsSamples);
            double meanMs = elapsedMsSamples.Average();
            double msPerAudioSec = medianMs / seconds;
            double realtimeFactor = (seconds * 1000.0) / Math.Max(medianMs, 1e-9);

            results.Add(new DspScenarioResult(
                Name: spec.Name,
                SampleRate: spec.SampleRate,
                Channels: spec.Channels,
                Seconds: seconds,
                ChunkFloats: DspChunkFloats,
                Runs: runs,
                MedianElapsedMs: medianMs,
                MeanElapsedMs: meanMs,
                MsPerAudioSecond: msPerAudioSec,
                RealtimeFactor: realtimeFactor,
                AllocatedBytesPerRun: totalAlloc / runs,
                ThreadAllocatedBytesPerRun: threadAlloc / runs,
                IntegratedLufs: lastAnalysis!.IntegratedLufs,
                ReplayGain2Db: lastAnalysis.ReplayGain2Db,
                TruePeak: lastAnalysis.TruePeak,
                ReferenceLufs: reference.IntegratedLufs,
                ReferenceTruePeak: reference.TruePeak,
                MaxLufsAbsError: maxLufsError,
                MaxTruePeakAbsError: maxPeakError));
        }

        return results;
    }

    private static EbuR128TrackAnalysis AnalyzeWithProduction(
        float[] interleaved,
        int sampleRate,
        int channels,
        int chunkFloats)
    {
        var analyzer = new EbuR128Analyzer(sampleRate, channels);
        for (int offset = 0; offset < interleaved.Length; offset += chunkFloats)
        {
            int count = Math.Min(chunkFloats, interleaved.Length - offset);
            analyzer.Process(interleaved.AsSpan(offset, count));
        }
        return analyzer.Complete();
    }

    private static EbuR128TrackAnalysis AnalyzeWithNaiveScalarReference(
        float[] interleaved,
        int sampleRate,
        int channels,
        int chunkFloats)
    {
        var reference = new NaiveScalarBs1770Reference(sampleRate, channels);
        for (int offset = 0; offset < interleaved.Length; offset += chunkFloats)
        {
            int count = Math.Min(chunkFloats, interleaved.Length - offset);
            reference.Process(interleaved.AsSpan(offset, count));
        }
        return reference.Complete();
    }

    private static IReadOnlyList<ReplayGainPhaseResult> RunReplayGainBenchmarks(
        string cacheDir,
        AudioCorpus corpus)
    {
        Directory.CreateDirectory(cacheDir);
        string cacheFilePath = Path.Combine(cacheDir, "replaygain-cache.json");
        if (File.Exists(cacheFilePath))
            File.Delete(cacheFilePath);

        var cold = RunSingleReplayGainPass("cold-scan", cacheDir, cacheFilePath, corpus, expectCold: true);
        var warm = RunSingleReplayGainPass("cached-rescan", cacheDir, cacheFilePath, corpus, expectCold: false);
        return [cold, warm];
    }

    private static ReplayGainPhaseResult RunSingleReplayGainPass(
        string mode,
        string cacheDir,
        string cacheFilePath,
        AudioCorpus corpus,
        bool expectCold)
    {
        var dataPaths = new DPlayerDataPaths(cacheDir, string.Empty);
        using var innerCache = new JsonReplayGainCache(dataPaths);
        using var countingCache = new CountingReplayGainCache(innerCache);
        using var service = new ReplayGainService(countingCache);

        int expectedTotal = corpus.AllFilePaths.Count;
        var finishedTcs = new TaskCompletionSource<ReplayGainScanSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        service.ScanStateChanged += snapshot =>
        {
            if (snapshot.Phase is ReplayGainScanPhase.Completed or ReplayGainScanPhase.Canceled)
                finishedTcs.TrySetResult(snapshot);
        };

        var gcBefore = BeginGcMeasurement();
        var sw = Stopwatch.StartNew();

        service.EnqueueScan(corpus.Request);
        var completed = finishedTcs.Task.WaitAsync(TimeSpan.FromMinutes(3)).GetAwaiter().GetResult();

        sw.Stop();
        var gc = EndGcMeasurement(gcBefore);

        service.CleanupAsync().GetAwaiter().GetResult();

        if (completed.Phase != ReplayGainScanPhase.Completed)
            throw new InvalidOperationException($"ReplayGain {mode} ended in phase {completed.Phase}.");
        if (completed.CompletedCount != expectedTotal)
            throw new InvalidOperationException($"ReplayGain {mode} completed {completed.CompletedCount}/{expectedTotal}.");
        if (completed.FailedCount != 0)
            throw new InvalidOperationException($"ReplayGain {mode} had {completed.FailedCount} failures.");

        if (expectCold && completed.ScannedCount != expectedTotal)
            throw new InvalidOperationException($"ReplayGain cold-scan expected {expectedTotal} scanned, got {completed.ScannedCount}.");
        if (!expectCold && (completed.SkippedCount != expectedTotal || completed.ScannedCount != 0))
        {
            throw new InvalidOperationException(
                $"ReplayGain cached-rescan expected {expectedTotal} skipped / 0 scanned, got {completed.SkippedCount} skipped / {completed.ScannedCount} scanned.");
        }

        long cacheSize = File.Exists(cacheFilePath) ? new FileInfo(cacheFilePath).Length : 0;
        double elapsedMs = sw.Elapsed.TotalMilliseconds;
        return new ReplayGainPhaseResult(
            Mode: mode,
            TrackCount: expectedTotal,
            AlbumGroupCount: corpus.MultiTrackAlbumCount,
            SingleTrackAlbumCount: corpus.SingleTrackAlbumCount,
            TotalAudioSeconds: corpus.TotalAudioSeconds,
            ElapsedMs: elapsedMs,
            MsPerTrack: elapsedMs / expectedTotal,
            RealtimeFactor: (corpus.TotalAudioSeconds * 1000.0) / Math.Max(elapsedMs, 1e-9),
            ScannedCount: completed.ScannedCount,
            SkippedCount: completed.SkippedCount,
            FailedCount: completed.FailedCount,
            CacheWriteCount: countingCache.SaveCallCount,
            CacheFileSizeBytes: cacheSize,
            Gc: gc);
    }

    private static LibraryBenchmarkResult RunLibraryBenchmarks(
        string cacheDir,
        int rootCount,
        int entriesPerRoot,
        IReadOnlyList<string> wavFiles)
    {
        Directory.CreateDirectory(cacheDir);
        string cacheFilePath = Path.Combine(cacheDir, "library-cache.json");
        if (File.Exists(cacheFilePath))
            File.Delete(cacheFilePath);

        var roots = new List<(string FolderPath, List<LibraryCacheEntry> Entries)>(rootCount);
        for (int r = 0; r < rootCount; r++)
        {
            string folder = Path.Combine(cacheDir, $"virtual-root-{r:D2}");
            var entries = new List<LibraryCacheEntry>(entriesPerRoot);
            for (int i = 0; i < entriesPerRoot; i++)
            {
                int albumIdx = i / 10;
                int trackNum = (i % 10) + 1;
                int discNum = (albumIdx % 2) + 1;
                entries.Add(new LibraryCacheEntry(
                    FilePath: Path.Combine(folder, $"Artist {albumIdx / 4:D2}", $"Album {albumIdx:D3}", $"{trackNum:D2} - Track {i:D4}.flac"),
                    Title: $"Track {i:D4}",
                    Artist: $"Artist {albumIdx / 4:D2}",
                    Album: $"Album {albumIdx:D3}",
                    Genre: (i % 3) switch { 0 => "Classical", 1 => "Jazz", _ => "Electronic" },
                    Year: 1995 + (albumIdx % 30),
                    Duration: TimeSpan.FromSeconds(180 + (i % 150)),
                    SampleRate: (i % 2 == 0) ? 44_100 : 48_000,
                    TrackNumber: trackNum,
                    DiscNumber: discNum));
            }
            roots.Add((folder, entries));
        }

        var dataPaths = new DPlayerDataPaths(cacheDir, string.Empty);

        // Save all roots
        ForceFullGc();
        long saveAllocBefore = GC.GetTotalAllocatedBytes(precise: true);
        var saveSw = Stopwatch.StartNew();
        using (var saveCache = new JsonLibraryCache(dataPaths))
        {
            foreach (var (folder, entries) in roots)
                saveCache.SaveAsync(folder, entries).GetAwaiter().GetResult();
        }
        saveSw.Stop();
        long saveAlloc = GC.GetTotalAllocatedBytes(precise: true) - saveAllocBefore;
        long cacheFileSize = File.Exists(cacheFilePath) ? new FileInfo(cacheFilePath).Length : 0;

        int expectedTotalEntries = rootCount * entriesPerRoot;
        double coldLoadMs;
        long coldLoadAlloc;
        double warmLoadMs;
        long warmLoadAlloc;
        double incSaveMs;
        long incSaveAlloc;

        using (var loadCache = new JsonLibraryCache(dataPaths))
        {
            // Cold load all roots on a fresh JsonLibraryCache instance
            ForceFullGc();
            long coldLoadAllocBefore = GC.GetTotalAllocatedBytes(precise: true);
            var coldLoadSw = Stopwatch.StartNew();
            int coldLoadedCount = 0;
            foreach (var (folder, _) in roots)
                coldLoadedCount += loadCache.LoadAsync(folder).GetAwaiter().GetResult().Count;
            coldLoadSw.Stop();
            coldLoadAlloc = GC.GetTotalAllocatedBytes(precise: true) - coldLoadAllocBefore;
            coldLoadMs = coldLoadSw.Elapsed.TotalMilliseconds;

            if (coldLoadedCount != expectedTotalEntries)
                throw new InvalidOperationException($"JsonLibraryCache cold load expected {expectedTotalEntries} entries, got {coldLoadedCount}.");

            // Warm load all roots on the same JsonLibraryCache instance
            ForceFullGc();
            long warmLoadAllocBefore = GC.GetTotalAllocatedBytes(precise: true);
            var warmLoadSw = Stopwatch.StartNew();
            int warmLoadedCount = 0;
            foreach (var (folder, _) in roots)
                warmLoadedCount += loadCache.LoadAsync(folder).GetAwaiter().GetResult().Count;
            warmLoadSw.Stop();
            warmLoadAlloc = GC.GetTotalAllocatedBytes(precise: true) - warmLoadAllocBefore;
            warmLoadMs = warmLoadSw.Elapsed.TotalMilliseconds;

            if (warmLoadedCount != expectedTotalEntries)
                throw new InvalidOperationException($"JsonLibraryCache warm load expected {expectedTotalEntries} entries, got {warmLoadedCount}.");

            // Incremental save of 1 root with all 5 roots present
            ForceFullGc();
            long incSaveAllocBefore = GC.GetTotalAllocatedBytes(precise: true);
            var incSaveSw = Stopwatch.StartNew();
            loadCache.SaveAsync(roots[0].FolderPath, roots[0].Entries).GetAwaiter().GetResult();
            incSaveSw.Stop();
            incSaveAlloc = GC.GetTotalAllocatedBytes(precise: true) - incSaveAllocBefore;
            incSaveMs = incSaveSw.Elapsed.TotalMilliseconds;
        }

        var cacheResult = new LibraryCacheBenchmarkResult(
            RootCount: rootCount,
            EntriesPerRoot: entriesPerRoot,
            TotalEntries: expectedTotalEntries,
            SaveAllRootsElapsedMs: saveSw.Elapsed.TotalMilliseconds,
            SaveAllRootsAllocatedBytes: saveAlloc,
            ColdLoadAllRootsElapsedMs: coldLoadMs,
            ColdLoadAllRootsAllocatedBytes: coldLoadAlloc,
            WarmLoadAllRootsElapsedMs: warmLoadMs,
            WarmLoadAllRootsAllocatedBytes: warmLoadAlloc,
            IncrementalSaveOneRootElapsedMs: incSaveMs,
            IncrementalSaveOneRootAllocatedBytes: incSaveAlloc,
            CacheFileSizeBytes: cacheFileSize);

        // Batch metadata read via LibraryScannerService + real AtlMetadataReader
        var scanner = new LibraryScannerService(new AtlMetadataReader());
        var gcBefore = BeginGcMeasurement();
        var metaSw = Stopwatch.StartNew();
        var tracks = scanner.ReadMetadataBatchAsync(wavFiles).GetAwaiter().GetResult();
        metaSw.Stop();
        var metaGc = EndGcMeasurement(gcBefore);

        if (tracks.Count != wavFiles.Count)
            throw new InvalidOperationException($"LibraryScannerService expected {wavFiles.Count} tracks, got {tracks.Count}.");

        double metaMs = metaSw.Elapsed.TotalMilliseconds;
        var metadataResult = new LibraryMetadataBatchResult(
            FileCount: wavFiles.Count,
            TracksRead: tracks.Count,
            ElapsedMs: metaMs,
            MsPerFile: metaMs / wavFiles.Count,
            FilesPerSecond: (wavFiles.Count * 1000.0) / Math.Max(metaMs, 1e-9),
            AllocatedBytes: metaGc.TotalAllocatedBytes,
            Gc: metaGc);

        return new LibraryBenchmarkResult(cacheResult, metadataResult);
    }

    private static IReadOnlyList<CollectionReplaceRow> RunCollectionReplaceBenchmarks(
        int itemCount,
        int warmupRuns,
        int runs)
    {
        var items = Enumerable.Range(0, itemCount).Select(i => $"Item-{i:D4}").ToArray();
        var rows = new List<CollectionReplaceRow>(capacity: 2)
        {
            MeasureObservableCollectionClearAdd(items, warmupRuns, runs),
            MeasureBatchObservableCollectionReplaceAll(items, warmupRuns, runs),
        };
        return rows;
    }

    private static CollectionReplaceRow MeasureBatchObservableCollectionReplaceAll(
        string[] items,
        int warmupRuns,
        int runs)
    {
        var collection = new BatchObservableCollection<string>(items);
        int eventCount = 0;
        long itemsNotified = 0;
        NotifyCollectionChangedEventHandler handler = (_, e) =>
        {
            eventCount++;
            if (e.NewItems is not null)
                itemsNotified += e.NewItems.Count;
            if (e.OldItems is not null)
                itemsNotified += e.OldItems.Count;
        };
        collection.CollectionChanged += handler;

        for (int w = 0; w < warmupRuns; w++)
            collection.ReplaceAll(items);

        ForceFullGc();
        var elapsed = new double[runs];
        long totalAlloc = 0;
        int totalEvents = 0;
        long totalItems = 0;

        for (int r = 0; r < runs; r++)
        {
            eventCount = 0;
            itemsNotified = 0;
            long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();

            collection.ReplaceAll(items);

            elapsed[r] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            totalAlloc += GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
            totalEvents += eventCount;
            totalItems += itemsNotified;
        }

        collection.CollectionChanged -= handler;

        return new CollectionReplaceRow(
            Name: "BatchObservableCollection (ReplaceAll)",
            ItemCount: items.Length,
            Runs: runs,
            MedianElapsedMs: Median(elapsed),
            MeanElapsedMs: elapsed.Average(),
            CollectionChangedCount: totalEvents / runs,
            TotalItemsNotified: totalItems / runs,
            AllocatedBytesPerRun: totalAlloc / runs);
    }

    private static CollectionReplaceRow MeasureObservableCollectionClearAdd(
        string[] items,
        int warmupRuns,
        int runs)
    {
        var collection = new ObservableCollection<string>();
        int eventCount = 0;
        long itemsNotified = 0;
        NotifyCollectionChangedEventHandler handler = (_, e) =>
        {
            eventCount++;
            if (e.NewItems is not null)
                itemsNotified += e.NewItems.Count;
            if (e.OldItems is not null)
                itemsNotified += e.OldItems.Count;
        };
        collection.CollectionChanged += handler;

        for (int i = 0; i < items.Length; i++)
            collection.Add(items[i]);

        for (int w = 0; w < warmupRuns; w++)
        {
            collection.Clear();
            for (int i = 0; i < items.Length; i++)
                collection.Add(items[i]);
        }

        ForceFullGc();
        var elapsed = new double[runs];
        long totalAlloc = 0;
        int totalEvents = 0;
        long totalItems = 0;

        for (int r = 0; r < runs; r++)
        {
            eventCount = 0;
            itemsNotified = 0;
            long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();

            collection.Clear();
            for (int i = 0; i < items.Length; i++)
                collection.Add(items[i]);

            elapsed[r] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            totalAlloc += GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
            totalEvents += eventCount;
            totalItems += itemsNotified;
        }

        collection.CollectionChanged -= handler;

        return new CollectionReplaceRow(
            Name: "ObservableCollection (Clear+Add)",
            ItemCount: items.Length,
            Runs: runs,
            MedianElapsedMs: Median(elapsed),
            MeanElapsedMs: elapsed.Average(),
            CollectionChangedCount: totalEvents / runs,
            TotalItemsNotified: totalItems / runs,
            AllocatedBytesPerRun: totalAlloc / runs);
    }

    private enum DspSignalKind
    {
        DynamicMusic,
        FullScaleMultiTone,
    }

    private static float[] GenerateDspSignal(int sampleRate, int channels, int seconds, DspSignalKind kind)
    {
        int totalFrames = sampleRate * seconds;
        var buffer = new float[totalFrames * channels];
        double twoPi = 2.0 * Math.PI;

        for (int frame = 0; frame < totalFrames; frame++)
        {
            double t = (double)frame / sampleRate;
            for (int ch = 0; ch < channels; ch++)
            {
                double phaseOffset = ch * 0.37;
                double sample;
                if (kind == DspSignalKind.FullScaleMultiTone)
                {
                    sample =
                        0.45 * Math.Sin(twoPi * 997.0 * t + phaseOffset) +
                        0.30 * Math.Sin(twoPi * 3_187.0 * t + phaseOffset * 1.7) +
                        0.18 * Math.Sin(twoPi * 7_411.0 * t + phaseOffset * 2.3) +
                        0.05 * Math.Sin(twoPi * 12_347.0 * t + phaseOffset * 0.5);
                }
                else
                {
                    // Deterministic envelope ranging from quiet passages (-48 dB) to loud peaks (~0.85)
                    double phrase = 0.5 - 0.5 * Math.Cos(twoPi * 0.125 * t);
                    double env = 0.004 + 0.85 * phrase * phrase;
                    double beat = 0.65 + 0.35 * Math.Sin(twoPi * 2.0 * t);
                    sample = env * beat * (
                        0.50 * Math.Sin(twoPi * 220.0 * t + phaseOffset) +
                        0.28 * Math.Sin(twoPi * 554.37 * t + phaseOffset * 1.3) +
                        0.15 * Math.Sin(twoPi * 1_760.0 * t + phaseOffset * 0.9) +
                        0.07 * Math.Sin(twoPi * 5_280.0 * t + phaseOffset * 2.1));
                }

                buffer[frame * channels + ch] = (float)Math.Clamp(sample, -0.999, 0.999);
            }
        }

        return buffer;
    }

    private sealed record AudioCorpus(
        int MultiTrackAlbumCount,
        int SingleTrackAlbumCount,
        double TotalAudioSeconds,
        IReadOnlyList<string> AllFilePaths,
        ReplayGainScanRequest Request);

    private static AudioCorpus GenerateAudioCorpus(
        string rootDir,
        int multiTrackAlbumCount,
        int tracksPerAlbum,
        int singleTrackAlbumCount,
        double secondsPerTrack)
    {
        Directory.CreateDirectory(rootDir);
        const int sampleRate = 48_000;
        const int channels = 2;

        var allPaths = new List<string>(multiTrackAlbumCount * tracksPerAlbum + singleTrackAlbumCount);
        var groups = new List<ReplayGainScanGroup>(multiTrackAlbumCount + singleTrackAlbumCount);

        for (int a = 0; a < multiTrackAlbumCount; a++)
        {
            string albumDir = Path.Combine(rootDir, $"Album-{a:D2}");
            Directory.CreateDirectory(albumDir);
            var albumPaths = new List<string>(tracksPerAlbum);
            for (int t = 0; t < tracksPerAlbum; t++)
            {
                string filePath = Path.Combine(albumDir, $"Track-{t + 1:D2}.wav");
                double freq = 220.0 + a * 55.0 + t * 37.0;
                double amplitude = 0.20 + 0.12 * ((a + t) % 5);
                WritePcm16Wav(filePath, sampleRate, channels, secondsPerTrack, freq, amplitude);
                albumPaths.Add(filePath);
                allPaths.Add(filePath);
            }

            groups.Add(new ReplayGainScanGroup($"Album-{a:D2}", ComputeAlbumGain: true, ForceRetryFailed: false, albumPaths));
        }

        for (int s = 0; s < singleTrackAlbumCount; s++)
        {
            string singleDir = Path.Combine(rootDir, $"Single-{s:D2}");
            Directory.CreateDirectory(singleDir);
            string filePath = Path.Combine(singleDir, $"Single-{s:D2}.wav");
            double freq = 330.0 + s * 29.0;
            double amplitude = 0.18 + 0.11 * (s % 6);
            WritePcm16Wav(filePath, sampleRate, channels, secondsPerTrack, freq, amplitude);
            allPaths.Add(filePath);
            groups.Add(new ReplayGainScanGroup($"Single-{s:D2}", ComputeAlbumGain: true, ForceRetryFailed: false, [filePath]));
        }

        return new AudioCorpus(
            multiTrackAlbumCount,
            singleTrackAlbumCount,
            allPaths.Count * secondsPerTrack,
            allPaths,
            new ReplayGainScanRequest(groups));
    }

    private static void WritePcm16Wav(
        string filePath,
        int sampleRate,
        int channels,
        double seconds,
        double baseFrequencyHz,
        double amplitude)
    {
        int totalFrames = (int)Math.Round(sampleRate * seconds);
        const short bitsPerSample = 16;
        int blockAlign = channels * (bitsPerSample / 8);
        int dataBytes = totalFrames * blockAlign;
        int byteRate = sampleRate * blockAlign;

        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65_536);
        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header[0..4]);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..8], 36 + dataBytes);
        "WAVE"u8.CopyTo(header[8..12]);
        "fmt "u8.CopyTo(header[12..16]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..20], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..22], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..24], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..28], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..32], byteRate);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..34], (short)blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(header[34..36], bitsPerSample);
        "data"u8.CopyTo(header[36..40]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..44], dataBytes);
        fs.Write(header);

        const int chunkFrames = 4_096;
        byte[] chunk = new byte[chunkFrames * blockAlign];
        double twoPi = 2.0 * Math.PI;
        int frame = 0;

        while (frame < totalFrames)
        {
            int count = Math.Min(chunkFrames, totalFrames - frame);
            int bytePos = 0;
            for (int i = 0; i < count; i++, frame++)
            {
                double t = (double)frame / sampleRate;
                double env = 0.25 + 0.75 * Math.Sin(Math.PI * frame / Math.Max(1, totalFrames - 1));
                for (int ch = 0; ch < channels; ch++)
                {
                    double phase = ch * 0.45;
                    double value = env * amplitude * (
                        0.7 * Math.Sin(twoPi * baseFrequencyHz * t + phase) +
                        0.3 * Math.Sin(twoPi * baseFrequencyHz * 2.5 * t + phase));
                    short pcm = (short)Math.Round(Math.Clamp(value, -1.0, 1.0) * short.MaxValue);
                    BinaryPrimitives.WriteInt16LittleEndian(chunk.AsSpan(bytePos, 2), pcm);
                    bytePos += 2;
                }
            }

            fs.Write(chunk, 0, bytePos);
        }
    }

    private sealed record GcSnapshot(
        long TotalAllocatedBytes,
        int Gen0,
        int Gen1,
        int Gen2,
        long Gen2SizeBytes,
        long LohSizeBytes);

    private static GcSnapshot BeginGcMeasurement()
    {
        ForceFullGc();
        var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        return new GcSnapshot(
            TotalAllocatedBytes: GC.GetTotalAllocatedBytes(precise: true),
            Gen0: GC.CollectionCount(0),
            Gen1: GC.CollectionCount(1),
            Gen2: GC.CollectionCount(2),
            Gen2SizeBytes: GetGenSizeAfter(info, 2),
            LohSizeBytes: GetGenSizeAfter(info, 3));
    }

    private static Phase40GcMetrics EndGcMeasurement(GcSnapshot before)
    {
        long totalAllocated = GC.GetTotalAllocatedBytes(precise: true) - before.TotalAllocatedBytes;
        int gen0 = GC.CollectionCount(0) - before.Gen0;
        int gen1 = GC.CollectionCount(1) - before.Gen1;
        int gen2 = GC.CollectionCount(2) - before.Gen2;

        // Collect after timing ends so retained Gen2/LOH sizes (such as LOH ArrayPool buckets) are visible.
        ForceFullGc();
        var afterInfo = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        long gen2After = GetGenSizeAfter(afterInfo, 2);
        long lohAfter = GetGenSizeAfter(afterInfo, 3);

        return new Phase40GcMetrics(
            TotalAllocatedBytes: totalAllocated,
            Gen0Collections: gen0,
            Gen1Collections: gen1,
            Gen2Collections: gen2,
            Gen2SizeBeforeBytes: before.Gen2SizeBytes,
            Gen2SizeAfterGcBytes: gen2After,
            LohSizeBeforeBytes: before.LohSizeBytes,
            LohSizeAfterGcBytes: lohAfter,
            LohDeltaAfterGcBytes: lohAfter - before.LohSizeBytes);
    }

    private static long GetGenSizeAfter(GCMemoryInfo info, int generationIndex) =>
        info.GenerationInfo.Length > generationIndex
            ? info.GenerationInfo[generationIndex].SizeAfterBytes
            : 0;

    private static void ForceFullGc()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
    }

    private static double Median(double[] values)
    {
        if (values.Length == 0) return 0;
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 0
            ? (sorted[mid - 1] + sorted[mid]) * 0.5
            : sorted[mid];
    }

    private static string CreateTempRoot()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dplayer-phase40-bench-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempRoot(string path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            return;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch when (attempt < 2)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static void WriteJson(string path, Phase40Report report)
    {
        EnsureParentDirectory(path);
        File.WriteAllText(path, JsonSerializer.Serialize(report, ReportJsonOptions));
    }

    private static void WriteMarkdown(string path, Phase40Report report)
    {
        EnsureParentDirectory(path);
        var sb = new StringBuilder();
        sb.AppendLine("# Phase 40 Performance Benchmark");
        sb.AppendLine();
        sb.AppendLine($"- Commit: `{report.Commit}`");
        sb.AppendLine($"- OS: {report.Os}");
        sb.AppendLine($"- Runtime: {report.Runtime}");
        sb.AppendLine($"- Processor: {report.Processor} ({report.ProcessorCount} logical cores)");
        sb.AppendLine($"- Timestamp (UTC): {report.TimestampUtc:O}");
        sb.AppendLine();

        sb.AppendLine("## 1. DSP Throughput & Accuracy (`EbuR128Analyzer`)");
        sb.AppendLine();
        sb.AppendLine("| Scenario | sr/ch | sec | median ms | ms/audio-s | ×RT | alloc B/run | thread alloc B/run | LUFS | TruePeak | max LUFS err | max TP err |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var d in report.Dsp)
        {
            sb.AppendLine(
                $"| {d.Name} | {d.SampleRate}/{d.Channels} | {d.Seconds} | {d.MedianElapsedMs:F3} | {d.MsPerAudioSecond:F3} | {d.RealtimeFactor:F2}× | {d.AllocatedBytesPerRun:N0} | {d.ThreadAllocatedBytesPerRun:N0} | {d.IntegratedLufs:F6} | {d.TruePeak:F6} | {d.MaxLufsAbsError:E2} | {d.MaxTruePeakAbsError:E2} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 2. ReplayGain End-to-End Scan");
        sb.AppendLine();
        sb.AppendLine("| Mode | tracks (albums+singles) | audio-s | elapsed ms | ms/track | ×RT | scanned | skipped | failed | cache writes | cache B | alloc B | Gen0/1/2 | LOH Δ after GC B |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var r in report.ReplayGain)
        {
            sb.AppendLine(
                $"| {r.Mode} | {r.TrackCount} ({r.AlbumGroupCount}×{GetTracksPerAlbum(r)}+{r.SingleTrackAlbumCount}) | {r.TotalAudioSeconds:F1} | {r.ElapsedMs:F2} | {r.MsPerTrack:F2} | {r.RealtimeFactor:F2}× | {r.ScannedCount} | {r.SkippedCount} | {r.FailedCount} | {r.CacheWriteCount} | {r.CacheFileSizeBytes:N0} | {r.Gc.TotalAllocatedBytes:N0} | {r.Gc.Gen0Collections}/{r.Gc.Gen1Collections}/{r.Gc.Gen2Collections} | {r.Gc.LohDeltaAfterGcBytes:N0} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 3. Library Cache & Metadata Batch Scan");
        sb.AppendLine();
        var c = report.Library.Cache;
        var m = report.Library.MetadataBatch;
        sb.AppendLine($"### 3.1 `JsonLibraryCache` ({c.RootCount} roots × {c.EntriesPerRoot:N0} entries = {c.TotalEntries:N0} entries, file {c.CacheFileSizeBytes:N0} B)");
        sb.AppendLine();
        sb.AppendLine("| Operation | elapsed ms | alloc B |");
        sb.AppendLine("|---|---|---|");
        sb.AppendLine($"| Save all roots | {c.SaveAllRootsElapsedMs:F2} | {c.SaveAllRootsAllocatedBytes:N0} |");
        sb.AppendLine($"| Cold load all roots (fresh instance) | {c.ColdLoadAllRootsElapsedMs:F2} | {c.ColdLoadAllRootsAllocatedBytes:N0} |");
        sb.AppendLine($"| Warm load all roots (same instance) | {c.WarmLoadAllRootsElapsedMs:F2} | {c.WarmLoadAllRootsAllocatedBytes:N0} |");
        sb.AppendLine($"| Incremental save 1 root | {c.IncrementalSaveOneRootElapsedMs:F2} | {c.IncrementalSaveOneRootAllocatedBytes:N0} |");
        sb.AppendLine();
        sb.AppendLine("### 3.2 `LibraryScannerService.ReadMetadataBatchAsync` (`AtlMetadataReader`)");
        sb.AppendLine();
        sb.AppendLine("| Files | Tracks read | elapsed ms | ms/file | files/s | alloc B | Gen0/1/2 |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        sb.AppendLine($"| {m.FileCount} | {m.TracksRead} | {m.ElapsedMs:F2} | {m.MsPerFile:F2} | {m.FilesPerSecond:F1} | {m.AllocatedBytes:N0} | {m.Gc.Gen0Collections}/{m.Gc.Gen1Collections}/{m.Gc.Gen2Collections} |");
        sb.AppendLine();

        sb.AppendLine("## 4. Collection Replace Notification Overhead");
        sb.AppendLine();
        sb.AppendLine("| Collection | items | runs | median ms | mean ms | CollectionChanged / run | items notified / run | alloc B/run |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var row in report.CollectionReplace)
        {
            sb.AppendLine(
                $"| {row.Name} | {row.ItemCount:N0} | {row.Runs} | {row.MedianElapsedMs:F4} | {row.MeanElapsedMs:F4} | {row.CollectionChangedCount:N0} | {row.TotalItemsNotified:N0} | {row.AllocatedBytesPerRun:N0} |");
        }

        File.WriteAllText(path, sb.ToString());
    }

    private static int GetTracksPerAlbum(ReplayGainPhaseResult r) =>
        r.AlbumGroupCount > 0 ? (r.TrackCount - r.SingleTrackAlbumCount) / r.AlbumGroupCount : 0;

    private static void EnsureParentDirectory(string path)
    {
        string full = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    private sealed class CountingReplayGainCache(IReplayGainCache inner) : IReplayGainCache
    {
        private int _saveCallCount;

        public int SaveCallCount => Volatile.Read(ref _saveCallCount);

        public Task<ReplayGainCacheDocument> LoadAsync(CancellationToken ct = default) => inner.LoadAsync(ct);

        public Task SaveAsync(ReplayGainCacheDocument document, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _saveCallCount);
            return inner.SaveAsync(document, ct);
        }

        public Task ClearAsync(CancellationToken ct = default) => inner.ClearAsync(ct);

        public string NormalizeKey(string filePath) => inner.NormalizeKey(filePath);

        public void Dispose()
        {
            // Inner cache lifecycle is managed by caller.
        }
    }

    /// <summary>
    /// Unoptimized naive scalar ITU-R BS.1770-5 / EBU R 128 reference matching the pre-optimization algorithm
    /// so DSP throughput optimizations can be continuously checked against &lt;= 1e-12 LUFS and TruePeak error.
    /// </summary>
    private sealed class NaiveScalarBs1770Reference
    {
        private const double AbsoluteGateLufs = -70.0;
        private const double RelativeGateOffsetLu = 10.0;
        private const double LoudnessOffset = -0.691;
        private const double MinimumFilterSampleRate = 8000.0;
        private const double MaxNyquistDivisor = 2.2;
        private const double SurroundWeight = 1.41;

        private const double Stage1FreqHz = 1681.974450955533;
        private const double Stage1GainDb = 3.999843853973347;
        private const double Stage1Q = 0.7071752369554196;
        private const double Stage1VbExponent = 0.4996667741545416;

        private const double Stage2FreqHz = 38.13547087602444;
        private const double Stage2Q = 0.5003270373238773;

        private const int SubBlocksPerBlock = 4;
        private const int TapsPerPhase = 12;
        private const int FlushFrames = TapsPerPhase - 1;

        private static readonly int[] FourXPhases = [0, 1, 2, 3];
        private static readonly int[] TwoXPhases = [0, 2];
        private static readonly double[][] FirPhases = CreateNormalizedFirPhases();

        private readonly int _channels;
        private readonly int _hopFrames;
        private readonly long _blockFrames;
        private readonly double[] _channelWeights;
        private readonly Biquad[] _stage1;
        private readonly Biquad[] _stage2;
        private readonly double[] _subBlockSumSq;
        private readonly double[] _recentSubBlockEnergies = new double[SubBlocksPerBlock];
        private readonly List<double> _gatedBlockEnergies = [];
        private readonly int[] _activeFirPhases;
        private readonly double[] _truePeakDelay;
        private readonly int[] _truePeakWriteIndex;

        private int _channelCursor;
        private int _framesInSubBlock;
        private int _subBlockRingIndex;
        private long _completedSubBlocks;
        private long _totalFrames;
        private double _truePeak;

        public NaiveScalarBs1770Reference(int sampleRate, int channels)
        {
            _channels = channels;
            _hopFrames = Math.Max(1, (int)Math.Round(sampleRate * 0.1));
            _blockFrames = (long)_hopFrames * SubBlocksPerBlock;
            _channelWeights = CreateChannelWeights(channels);

            var s1 = CreateStage1Coefficients(sampleRate);
            var s2 = CreateStage2Coefficients(sampleRate);
            _stage1 = new Biquad[channels];
            _stage2 = new Biquad[channels];
            for (int ch = 0; ch < channels; ch++)
            {
                _stage1[ch] = new Biquad(s1);
                _stage2[ch] = new Biquad(s2);
            }

            _subBlockSumSq = new double[channels];
            _activeFirPhases = sampleRate <= 48_000
                ? FourXPhases
                : sampleRate <= 96_000
                    ? TwoXPhases
                    : [];

            _truePeakDelay = _activeFirPhases.Length > 0 ? new double[channels * TapsPerPhase] : [];
            _truePeakWriteIndex = _activeFirPhases.Length > 0 ? new int[channels] : [];
        }

        public void Process(ReadOnlySpan<float> interleavedSamples)
        {
            for (int i = 0; i < interleavedSamples.Length; i++)
            {
                float raw = interleavedSamples[i];
                double sample = float.IsFinite(raw) ? raw : 0.0;
                int ch = _channelCursor;

                UpdateTruePeak(ch, sample);

                double weighted = _stage1[ch].Process(sample);
                weighted = _stage2[ch].Process(weighted);
                _subBlockSumSq[ch] += weighted * weighted;

                ch++;
                if (ch == _channels)
                {
                    _channelCursor = 0;
                    _totalFrames++;
                    _framesInSubBlock++;
                    if (_framesInSubBlock == _hopFrames)
                        FinalizeSubBlock();
                }
                else
                {
                    _channelCursor = ch;
                }
            }
        }

        public EbuR128TrackAnalysis Complete()
        {
            if (_activeFirPhases.Length > 0)
            {
                for (int frame = 0; frame < FlushFrames; frame++)
                {
                    for (int ch = 0; ch < _channels; ch++)
                        UpdateTruePeak(ch, 0.0);
                }
            }

            if (_totalFrames > 0 && _totalFrames < _blockFrames)
            {
                double weightedSumSq = 0.0;
                for (int k = 0; k < _completedSubBlocks; k++)
                    weightedSumSq += _recentSubBlockEnergies[k] * _hopFrames;
                for (int ch = 0; ch < _channels; ch++)
                    weightedSumSq += _channelWeights[ch] * _subBlockSumSq[ch];

                double shortBlockEnergy = weightedSumSq / _totalFrames;
                if (IsAboveAbsoluteGate(shortBlockEnergy))
                    _gatedBlockEnergies.Add(shortBlockEnergy);
            }

            double[] blocks = _gatedBlockEnergies.ToArray();
            double? lufs = ComputeIntegratedLoudness(blocks);
            double? gainDb = lufs.HasValue ? EbuR128Analyzer.ReferenceLoudnessLufs - lufs.Value : null;
            return new EbuR128TrackAnalysis(lufs, gainDb, _truePeak, blocks);
        }

        private static double? ComputeIntegratedLoudness(double[] blocks)
        {
            List<double> absGated = [];
            double absSum = 0.0;
            foreach (double energy in blocks)
            {
                if (IsAboveAbsoluteGate(energy))
                {
                    absGated.Add(energy);
                    absSum += energy;
                }
            }

            if (absGated.Count == 0) return null;
            double meanAbs = absSum / absGated.Count;
            if (!(meanAbs > 0.0) || !double.IsFinite(meanAbs)) return null;

            double relativeThreshold = EnergyToLufs(meanAbs) - RelativeGateOffsetLu;
            double relSum = 0.0;
            int relCount = 0;
            foreach (double energy in absGated)
            {
                if (EnergyToLufs(energy) > relativeThreshold)
                {
                    relSum += energy;
                    relCount++;
                }
            }

            if (relCount == 0) return null;
            double meanRel = relSum / relCount;
            if (!(meanRel > 0.0) || !double.IsFinite(meanRel)) return null;

            double result = EnergyToLufs(meanRel);
            return double.IsFinite(result) ? result : null;
        }

        private void FinalizeSubBlock()
        {
            double subBlockEnergy = 0.0;
            for (int ch = 0; ch < _channels; ch++)
            {
                subBlockEnergy += _channelWeights[ch] * (_subBlockSumSq[ch] / _hopFrames);
                _subBlockSumSq[ch] = 0.0;
            }

            _recentSubBlockEnergies[_subBlockRingIndex] = subBlockEnergy;
            _subBlockRingIndex = (_subBlockRingIndex + 1) & (SubBlocksPerBlock - 1);
            _completedSubBlocks++;
            _framesInSubBlock = 0;

            if (_completedSubBlocks >= SubBlocksPerBlock)
            {
                double blockEnergy = 0.25 * (
                    _recentSubBlockEnergies[0] +
                    _recentSubBlockEnergies[1] +
                    _recentSubBlockEnergies[2] +
                    _recentSubBlockEnergies[3]);
                if (IsAboveAbsoluteGate(blockEnergy))
                    _gatedBlockEnergies.Add(blockEnergy);
            }
        }

        private void UpdateTruePeak(int channel, double sample)
        {
            double absSample = Math.Abs(sample);
            if (absSample > _truePeak) _truePeak = absSample;
            if (_activeFirPhases.Length == 0) return;

            int baseOffset = channel * TapsPerPhase;
            int writeIndex = _truePeakWriteIndex[channel];
            _truePeakDelay[baseOffset + writeIndex] = sample;

            double maxPeak = _truePeak;
            foreach (int phase in _activeFirPhases)
            {
                double[] coeffs = FirPhases[phase];
                double acc = 0.0;
                int idx = writeIndex;
                for (int tap = 0; tap < TapsPerPhase; tap++)
                {
                    acc += coeffs[tap] * _truePeakDelay[baseOffset + idx];
                    if (--idx < 0) idx = TapsPerPhase - 1;
                }

                double absInterpolated = Math.Abs(acc);
                if (double.IsFinite(absInterpolated) && absInterpolated > maxPeak)
                    maxPeak = absInterpolated;
            }

            _truePeak = maxPeak;
            if (++writeIndex == TapsPerPhase) writeIndex = 0;
            _truePeakWriteIndex[channel] = writeIndex;
        }

        private static bool IsAboveAbsoluteGate(double energy) =>
            energy > 0.0 && double.IsFinite(energy) && EnergyToLufs(energy) > AbsoluteGateLufs;

        private static double EnergyToLufs(double energy) =>
            LoudnessOffset + 10.0 * Math.Log10(energy);

        private static double[] CreateChannelWeights(int channels)
        {
            double[] weights = new double[channels];
            switch (channels)
            {
                case 1: weights[0] = 1.0; break;
                case 2: weights[0] = 1.0; weights[1] = 1.0; break;
                case 3: weights[0] = 1.0; weights[1] = 1.0; weights[2] = 1.0; break;
                case 4: weights[0] = 1.0; weights[1] = 1.0; weights[2] = SurroundWeight; weights[3] = SurroundWeight; break;
                case 5: weights[0] = 1.0; weights[1] = 1.0; weights[2] = 1.0; weights[3] = SurroundWeight; weights[4] = SurroundWeight; break;
                default:
                    weights[0] = 1.0; weights[1] = 1.0; weights[2] = 1.0; weights[3] = 0.0;
                    for (int ch = 4; ch < channels; ch++) weights[ch] = SurroundWeight;
                    break;
            }
            return weights;
        }

        private static BiquadCoeffs CreateStage1Coefficients(int sampleRate)
        {
            if (sampleRate < MinimumFilterSampleRate || Stage1FreqHz >= sampleRate / MaxNyquistDivisor)
                return BiquadCoeffs.Bypass;

            double k = Math.Tan(Math.PI * Stage1FreqHz / sampleRate);
            double kSquared = k * k;
            double vh = Math.Pow(10.0, Stage1GainDb / 20.0);
            double vb = Math.Pow(vh, Stage1VbExponent);
            double a0 = 1.0 + k / Stage1Q + kSquared;

            return new BiquadCoeffs(
                (vh + vb * k / Stage1Q + kSquared) / a0,
                2.0 * (kSquared - vh) / a0,
                (vh - vb * k / Stage1Q + kSquared) / a0,
                2.0 * (kSquared - 1.0) / a0,
                (1.0 - k / Stage1Q + kSquared) / a0);
        }

        private static BiquadCoeffs CreateStage2Coefficients(int sampleRate)
        {
            if (sampleRate < MinimumFilterSampleRate || Stage2FreqHz >= sampleRate / MaxNyquistDivisor)
                return BiquadCoeffs.Bypass;

            double k = Math.Tan(Math.PI * Stage2FreqHz / sampleRate);
            double kSquared = k * k;
            double a0 = 1.0 + k / Stage2Q + kSquared;

            return new BiquadCoeffs(
                1.0,
                -2.0,
                1.0,
                2.0 * (kSquared - 1.0) / a0,
                (1.0 - k / Stage2Q + kSquared) / a0);
        }

        private static double[][] CreateNormalizedFirPhases()
        {
            double[][] rawPhases =
            [
                [
                     0.0017089843750,  0.0109863281250, -0.0196533203125,  0.0332031250000,
                    -0.0594482421875,  0.1373291015625,  0.9721679687500, -0.1022949218750,
                     0.0476074218750, -0.0266113281250,  0.0148925781250, -0.0083007812500
                ],
                [
                    -0.0291748046875,  0.0292968750000, -0.0517578125000,  0.0891113281250,
                    -0.1665039062500,  0.4650878906250,  0.7797851562500, -0.2003173828125,
                     0.1015625000000, -0.0582275390625,  0.0330810546875, -0.0189208984375
                ],
                [
                    -0.0189208984375,  0.0330810546875, -0.0582275390625,  0.1015625000000,
                    -0.2003173828125,  0.7797851562500,  0.4650878906250, -0.1665039062500,
                     0.0891113281250, -0.0517578125000,  0.0292968750000, -0.0291748046875
                ],
                [
                    -0.0083007812500,  0.0148925781250, -0.0266113281250,  0.0476074218750,
                    -0.1022949218750,  0.9721679687500,  0.1373291015625, -0.0594482421875,
                     0.0332031250000, -0.0196533203125,  0.0109863281250,  0.0017089843750
                ]
            ];

            double[][] normalized = new double[rawPhases.Length][];
            for (int p = 0; p < rawPhases.Length; p++)
            {
                double[] raw = rawPhases[p];
                double sum = 0.0;
                for (int tap = 0; tap < raw.Length; tap++) sum += raw[tap];
                double[] phase = new double[raw.Length];
                for (int tap = 0; tap < raw.Length; tap++) phase[tap] = raw[tap] / sum;
                normalized[p] = phase;
            }
            return normalized;
        }

        private readonly record struct BiquadCoeffs(double B0, double B1, double B2, double A1, double A2)
        {
            public static BiquadCoeffs Bypass => new(1.0, 0.0, 0.0, 0.0, 0.0);
        }

        private struct Biquad(BiquadCoeffs c)
        {
            private readonly double _b0 = c.B0, _b1 = c.B1, _b2 = c.B2, _a1 = c.A1, _a2 = c.A2;
            private double _z1, _z2;

            public double Process(double input)
            {
                double output = _b0 * input + _z1;
                if (!double.IsFinite(output)) { _z1 = 0.0; _z2 = 0.0; return 0.0; }

                double nextZ1 = _b1 * input - _a1 * output + _z2;
                double nextZ2 = _b2 * input - _a2 * output;
                if (!double.IsFinite(nextZ1) || !double.IsFinite(nextZ2)) { _z1 = 0.0; _z2 = 0.0; return 0.0; }

                _z1 = nextZ1;
                _z2 = nextZ2;
                return output;
            }
        }
    }
}
