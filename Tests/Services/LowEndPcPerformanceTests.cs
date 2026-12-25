using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Json.Nodes;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;
using NAudio.Dsp;
using NAudio.Wave;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class LowEndPcPerformanceTests : IDisposable
{
    private readonly string _tempDir;

    public LowEndPcPerformanceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"DPlayerPerfTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    [Fact]
    public async Task AtlMetadataReader_ReadMetadataOnlyAsync_SkipsAlbumArt_WhileReadAsyncLoadsIt()
    {
        var path = Path.Combine(_tempDir, "with-cover.wav");
        TestAudio.WriteWav(path, seconds: 1, amplitude: 4000);

        // Minimal 1x1 PNG header/bytes payload embedded via ATL
        byte[] coverBytes =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
            0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
            0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
            0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
            0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
            0x42, 0x60, 0x82
        ];

        var atl = new ATL.Track(path)
        {
            Title = "Cover Song",
            Artist = "Cover Artist",
            Album = "Cover Album",
            TrackNumber = 3,
            DiscNumber = 2,
        };
        atl.EmbeddedPictures.Add(ATL.PictureInfo.fromBinaryData(coverBytes, ATL.PictureInfo.PIC_TYPE.Front));
        Assert.True(atl.Save());

        var reader = new AtlMetadataReader();
        Assert.IsAssignableFrom<IMetadataOnlyTrackReader>(reader);
        var fastReader = (IMetadataOnlyTrackReader)reader;

        var fullTrack = await reader.ReadAsync(path);
        var metadataOnlyTrack = await fastReader.ReadMetadataOnlyAsync(path);

        Assert.NotNull(fullTrack.AlbumArt);
        Assert.Equal(coverBytes, fullTrack.AlbumArt);
        Assert.Null(metadataOnlyTrack.AlbumArt);

        Assert.Equal(fullTrack.Title, metadataOnlyTrack.Title);
        Assert.Equal(fullTrack.Artist, metadataOnlyTrack.Artist);
        Assert.Equal(fullTrack.Album, metadataOnlyTrack.Album);
        Assert.Equal(fullTrack.TrackNumber, metadataOnlyTrack.TrackNumber);
        Assert.Equal(fullTrack.DiscNumber, metadataOnlyTrack.DiscNumber);
        Assert.Equal(fullTrack.SampleRate, metadataOnlyTrack.SampleRate);
        Assert.Equal(fullTrack.Duration, metadataOnlyTrack.Duration);
    }

    [Fact]
    public async Task LibraryScannerService_UsesMetadataOnlyReaderWhenSupported_AndRunsBoundedParallelism()
    {
        var ct = TestContext.Current.CancellationToken;
        int maxAllowed = Math.Clamp(Environment.ProcessorCount, 2, 4);
        int fileCount = maxAllowed + 4;
        var paths = Enumerable.Range(0, fileCount).Select(i => Path.Combine(_tempDir, $"t{i:D2}.flac")).ToArray();

        var fake = new DualTrackMetadataReader(expectedParallelToRelease: 2);
        var scanner = new LibraryScannerService(fake);

        var scanTask = scanner.ReadMetadataBatchAsync(paths, ct);
        await fake.ParallelReached.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        fake.ReleaseGate.TrySetResult();

        var tracks = await scanTask.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal(fileCount, tracks.Count);
        Assert.Equal(paths, tracks.Select(t => t.FilePath));
        Assert.Equal(0, fake.ReadAsyncCalls);
        Assert.Equal(fileCount, fake.MetadataOnlyCalls);
        Assert.InRange(fake.MaxObservedConcurrency, 2, maxAllowed);
    }

    [Fact]
    public async Task JsonLibraryCache_CachesInMemory_ReloadsOnExternalFileModification_AndUpgradesMissingDiscNumber()
    {
        var ct = TestContext.Current.CancellationToken;
        var cache = new JsonLibraryCache(new DPlayerDataPaths { Root = _tempDir });
        var cacheFile = Path.Combine(_tempDir, "library-cache.json");
        var folderA = Path.Combine(_tempDir, "FolderA");
        var folderB = Path.Combine(_tempDir, "FolderB");
        var keyA = NormalizeKey(folderA);
        var keyB = NormalizeKey(folderB);

        var entryA1 = new LibraryCacheEntry(
            FilePath: Path.Combine(folderA, "a1.flac"), Title: "Original A", Artist: "Artist A",
            Album: "Album A", Genre: null, Year: 2024, Duration: TimeSpan.FromMinutes(3),
            SampleRate: 44100, TrackNumber: 1, DiscNumber: 1);
        var entryB1 = new LibraryCacheEntry(
            FilePath: Path.Combine(folderB, "b1.flac"), Title: "Track B", Artist: "Artist B",
            Album: "Album B", Genre: null, Year: 2024, Duration: TimeSpan.FromMinutes(4),
            SampleRate: 48000, TrackNumber: 1, DiscNumber: 2);

        await cache.SaveAsync(folderA, [entryA1]);
        await cache.SaveAsync(folderB, [entryB1]);

        var firstJson = await File.ReadAllTextAsync(cacheFile, ct);
        Assert.DoesNotContain("\n", firstJson); // compact JSON

        var warm1 = await cache.LoadAsync(folderA);
        var warm2 = await cache.LoadAsync(folderA);
        Assert.Single(warm1);
        Assert.Equal("Original A", warm1[0].Title);
        Assert.Equal("Original A", warm2[0].Title);

        // 1) External modification with same byte length or changed content + bumped timestamp
        var modifiedJson = firstJson.Replace("Original A", "Modified A", StringComparison.Ordinal);
        await File.WriteAllTextAsync(cacheFile, modifiedJson, ct);
        File.SetLastWriteTimeUtc(cacheFile, File.GetLastWriteTimeUtc(cacheFile).AddSeconds(2));

        var afterModify = await cache.LoadAsync(folderA);
        Assert.Single(afterModify);
        Assert.Equal("Modified A", afterModify[0].Title);

        // 2) External truncation
        await File.WriteAllTextAsync(cacheFile, string.Empty, ct);
        File.SetLastWriteTimeUtc(cacheFile, File.GetLastWriteTimeUtc(cacheFile).AddSeconds(2));
        Assert.Empty(await cache.LoadAsync(folderA));

        // 3) Rewrite pre-Phase-33 legacy JSON lacking DiscNumber on FolderA while keeping FolderB modern
        var legacyDoc = new JsonObject
        {
            [keyA] = new JsonArray(new JsonObject
            {
                ["FilePath"] = entryA1.FilePath,
                ["Title"] = "Legacy A",
                ["Artist"] = "Artist A",
                ["Album"] = "Album A",
                ["Genre"] = null,
                ["Year"] = 2024,
                ["Duration"] = "00:03:00",
                ["SampleRate"] = 44100,
                ["TrackNumber"] = 1,
            }),
            [keyB] = new JsonArray(new JsonObject
            {
                ["FilePath"] = entryB1.FilePath,
                ["Title"] = "Track B",
                ["Artist"] = "Artist B",
                ["Album"] = "Album B",
                ["Genre"] = null,
                ["Year"] = 2024,
                ["Duration"] = "00:04:00",
                ["SampleRate"] = 48000,
                ["TrackNumber"] = 1,
                ["DiscNumber"] = 2,
            }),
        };
        await File.WriteAllTextAsync(cacheFile, legacyDoc.ToJsonString(), ct);
        File.SetLastWriteTimeUtc(cacheFile, File.GetLastWriteTimeUtc(cacheFile).AddSeconds(2));

        Assert.Empty(await cache.LoadAsync(folderA));
        var stillValidB = await cache.LoadAsync(folderB);
        Assert.Single(stillValidB);
        Assert.Equal(2, stillValidB[0].DiscNumber);

        // Saving FolderA upgrades it and keeps FolderB intact
        await cache.SaveAsync(folderA, [entryA1 with { Title = "Upgraded A", DiscNumber = 3 }]);
        var upgradedA = await cache.LoadAsync(folderA);
        Assert.Single(upgradedA);
        Assert.Equal("Upgraded A", upgradedA[0].Title);
        Assert.Equal(3, upgradedA[0].DiscNumber);
        Assert.Single(await cache.LoadAsync(folderB));

        // 4) External deletion
        File.Delete(cacheFile);
        Assert.Empty(await cache.LoadAsync(folderA));
        Assert.Empty(await cache.LoadAsync(folderB));
    }

    [Fact]
    public async Task JsonLibraryCache_TransientReadFailure_DoesNotPoisonCacheOrWipeOtherRoots_AndSupportsUtf8Bom()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new DPlayerDataPaths { Root = _tempDir };
        var cacheFile = Path.Combine(_tempDir, "library-cache.json");
        var folderA = Path.Combine(_tempDir, "FolderA");
        var folderB = Path.Combine(_tempDir, "FolderB");

        var entryA = new LibraryCacheEntry(
            FilePath: Path.Combine(folderA, "a1.flac"), Title: "Track A", Artist: "Artist A",
            Album: "Album A", Genre: null, Year: 2024, Duration: TimeSpan.FromMinutes(3),
            SampleRate: 44100, TrackNumber: 1, DiscNumber: 1);
        var entryB = new LibraryCacheEntry(
            FilePath: Path.Combine(folderB, "b1.flac"), Title: "Track B", Artist: "Artist B",
            Album: "Album B", Genre: null, Year: 2024, Duration: TimeSpan.FromMinutes(4),
            SampleRate: 48000, TrackNumber: 1, DiscNumber: 2);

        using (var seed = new JsonLibraryCache(paths))
        {
            await seed.SaveAsync(folderA, [entryA]);
            await seed.SaveAsync(folderB, [entryB]);
        }

        // 1) Transient exclusive lock during cold LoadAsync must NOT latch empty cache onto FileStamp.
        using (var reader = new JsonLibraryCache(paths))
        {
            using (new FileStream(cacheFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Empty(await reader.LoadAsync(folderA));
            }

            // Once unlocked, next LoadAsync recovers both roots without any file timestamp change.
            var recoveredA = await reader.LoadAsync(folderA);
            var recoveredB = await reader.LoadAsync(folderB);
            Assert.Single(recoveredA);
            Assert.Equal("Track A", recoveredA[0].Title);
            Assert.Single(recoveredB);
            Assert.Equal("Track B", recoveredB[0].Title);
        }

        // 2) After transient LoadAsync failure, immediate SaveAsync(folderA) must reload disk and preserve folderB.
        using (var writer = new JsonLibraryCache(paths))
        {
            using (new FileStream(cacheFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Empty(await writer.LoadAsync(folderA));
                await Assert.ThrowsAsync<IOException>(() =>
                    writer.SaveAsync(folderA, [entryA with { Title = "Blocked A" }]));
            }

            await writer.SaveAsync(folderA, [entryA with { Title = "Updated A" }]);
        }

        using (var verifier = new JsonLibraryCache(paths))
        {
            var verifiedA = await verifier.LoadAsync(folderA);
            var verifiedB = await verifier.LoadAsync(folderB);
            Assert.Single(verifiedA);
            Assert.Equal("Updated A", verifiedA[0].Title);
            Assert.Single(verifiedB);
            Assert.Equal("Track B", verifiedB[0].Title);
            Assert.Equal(2, verifiedB[0].DiscNumber);

            // 3) UTF-8 BOM prefixed file written externally remains 100% readable.
            byte[] rawJson = await File.ReadAllBytesAsync(cacheFile, ct);
            byte[] withBom = [0xEF, 0xBB, 0xBF, .. rawJson];
            await File.WriteAllBytesAsync(cacheFile, withBom, ct);
            File.SetLastWriteTimeUtc(cacheFile, File.GetLastWriteTimeUtc(cacheFile).AddSeconds(2));

            var bomA = await verifier.LoadAsync(folderA);
            var bomB = await verifier.LoadAsync(folderB);
            Assert.Single(bomA);
            Assert.Equal("Updated A", bomA[0].Title);
            Assert.Single(bomB);
            Assert.Equal("Track B", bomB[0].Title);
        }
    }

    [Fact]
    public void BatchObservableCollection_ReplaceAllAndAddRange_EmitSingleResetNotification()
    {
        var collection = new BatchObservableCollection<string>(["old-1", "old-2"]);
        var actions = new List<NotifyCollectionChangedAction>();
        var props = new List<string?>();
        collection.CollectionChanged += (_, e) => actions.Add(e.Action);
        ((INotifyPropertyChanged)collection).PropertyChanged += (_, e) => props.Add(e.PropertyName);

        collection.ReplaceAll(["a", "b", "c"]);
        Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
        Assert.Equal(["a", "b", "c"], collection);
        Assert.Contains(nameof(BatchObservableCollection<string>.Count), props);
        Assert.Contains("Item[]", props);

        actions.Clear();
        props.Clear();
        collection.AddRange(["d", "e"]);
        Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
        Assert.Equal(["a", "b", "c", "d", "e"], collection);

        actions.Clear();
        collection.AddRange([]);
        Assert.Empty(actions);

        collection.ReplaceAll(collection);
        Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
        Assert.Equal(["a", "b", "c", "d", "e"], collection);

        actions.Clear();
        collection.ReplaceAll([]);
        Assert.Equal([NotifyCollectionChangedAction.Reset], actions);
        Assert.Empty(collection);

        actions.Clear();
        collection.ReplaceAll([]);
        Assert.Empty(actions);
    }

    [Fact]
    public async Task LibraryCoverLoader_LruEvictsOldestNonSelectedAlbum_AndReloadsWhenRequestedAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var artMap = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        LibraryAlbum MakeAlbum(string id)
        {
            var file = Path.Combine(_tempDir, $"{id}.flac");
            artMap[file] = [(byte)id[0], 1, 2, 3];
            return new LibraryAlbum(id, "Artist", false, 2024,
                [new Track(file, id, "Artist", id, null, 2024, 44100, null, TimeSpan.FromMinutes(3), 1)]);
        }

        var album1 = MakeAlbum("A1");
        var album2 = MakeAlbum("B2");
        var album3 = MakeAlbum("C3");
        var album4 = MakeAlbum("D4");
        LibraryAlbum? selected = album1;

        var reader = new CountingCoverReader(counts, artMap);
        var sync = new ImmediateSyncContext();
        var loader = new LibraryCoverLoader(
            reader,
            sync,
            maxCachedCovers: 2,
            maxConcurrency: 2,
            isProtected: album => ReferenceEquals(album, selected));

        await loader.EnsureCoverAsync(album1, () => 1, _ => true).WaitAsync(TimeSpan.FromSeconds(5), ct);
        await loader.EnsureCoverAsync(album2, () => 1, _ => true).WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.NotNull(album1.CoverArt);
        Assert.NotNull(album2.CoverArt);

        // Touch album2 so it becomes more recent than album1, though album1 is protected.
        loader.Touch(album2);
        await loader.EnsureCoverAsync(album3, () => 1, _ => true).WaitAsync(TimeSpan.FromSeconds(5), ct);

        // Capacity is 2, album1 is protected => oldest non-protected (album2) must be evicted.
        Assert.NotNull(album1.CoverArt);
        Assert.Null(album2.CoverArt);
        Assert.False(album2.CoverAttempted);
        Assert.NotNull(album3.CoverArt);

        // Reloading evicted album2 re-reads metadata and evicts album3 (since album1 stays protected).
        await loader.EnsureCoverAsync(album2, () => 1, _ => true).WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.NotNull(album2.CoverArt);
        Assert.Equal(2, counts[album2.Tracks[0].FilePath]);
        Assert.Null(album3.CoverArt);
        Assert.False(album3.CoverAttempted);

        // Unprotect album1 and touch album1 => loading album4 should evict album2 instead of album1.
        selected = null;
        loader.Touch(album1);
        await loader.EnsureCoverAsync(album4, () => 1, _ => true).WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.NotNull(album1.CoverArt);
        Assert.NotNull(album4.CoverArt);
        Assert.Null(album2.CoverArt);
        Assert.False(album2.CoverAttempted);

        await loader.DrainAndDisposeAsync().WaitAsync(TimeSpan.FromSeconds(5), ct);
    }

    [Fact]
    public async Task SampleAggregator_ExtractSpectrumData_WithoutRedundantSqrt_MatchesExpectedRmsOutput()
    {
        const int fftSize = 8192;
        const int barCount = 32;
        const int sampleRate = 44100;

        var data = new float[fftSize];
        for (int i = 0; i < fftSize; i++)
        {
            data[i] = 0.25f * MathF.Sin(2 * MathF.PI * 300f * i / sampleRate)
                    + 0.15f * MathF.Sin(2 * MathF.PI * 1800f * i / sampleRate)
                    + 0.08f * MathF.Sin(2 * MathF.PI * 6500f * i / sampleRate);
        }

        using var aggregator = new SampleAggregator(
            new FloatBufferSource(data, sampleRate),
            new SpectrumConfig { FftSize = fftSize, BarCount = barCount });

        var ready = new TaskCompletionSource<float[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        aggregator.SpectrumDataReady += bars => ready.TrySetResult(bars);

        var scratch = new float[256];
        int read = 0;
        while (read < data.Length)
        {
            int n = aggregator.Read(scratch.AsSpan(0, Math.Min(scratch.Length, data.Length - read)));
            if (n <= 0) break;
            read += n;
        }

        var actual = await ready.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        var expected = ComputeReferenceSpectrum(data, fftSize, barCount, sampleRate);

        Assert.Equal(barCount, actual.Length);
        for (int i = 0; i < barCount; i++)
            Assert.Equal(expected[i], actual[i], precision: 5);
    }

    private static float[] ComputeReferenceSpectrum(float[] samples, int fftSize, int barCount, int sampleRate)
    {
        var fft = new Complex[fftSize];
        for (int j = 0; j < fftSize; j++)
        {
            float w = (float)(0.5 * (1 - Math.Cos(2 * Math.PI * j / (fftSize - 1))));
            fft[j].X = samples[j] * w;
            fft[j].Y = 0;
        }
        FastFourierTransform.FFT(true, (int)Math.Log2(fftSize), fft);

        float logMin = MathF.Log10(20f);
        float logMax = MathF.Log10(16000f);
        int binCount = fftSize / 2;
        var bars = new float[barCount];
        for (int bar = 0; bar < barCount; bar++)
        {
            float f0 = MathF.Pow(10, logMin + (logMax - logMin) * bar / barCount);
            float f1 = MathF.Pow(10, logMin + (logMax - logMin) * (bar + 1) / barCount);
            int startBin = Math.Max(1, (int)(f0 / sampleRate * fftSize));
            int endBin = Math.Min(binCount, (int)(f1 / sampleRate * fftSize) + 1);
            float sumSq = 0;
            int count = 0;
            for (int i = startBin; i < endBin; i++)
            {
                float mag = (float)Math.Sqrt(fft[i].X * fft[i].X + fft[i].Y * fft[i].Y);
                sumSq += mag * mag;
                count++;
            }
            float rms = count > 0 ? MathF.Sqrt(sumSq / count) : 0;
            float db = rms > 0 ? 20 * MathF.Log10(rms * 8f) : -100;
            bars[bar] = MathF.Pow(Math.Clamp((db + 60) / 60, 0, 1), 0.8f);
        }
        return bars;
    }

    private static string NormalizeKey(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();

    private sealed class DualTrackMetadataReader(int expectedParallelToRelease)
        : ITrackMetadataReader, IMetadataOnlyTrackReader
    {
        private int _active;
        private int _maxActive;
        private int _readAsyncCalls;
        private int _metadataOnlyCalls;

        public TaskCompletionSource ParallelReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ReadAsyncCalls => Volatile.Read(ref _readAsyncCalls);
        public int MetadataOnlyCalls => Volatile.Read(ref _metadataOnlyCalls);
        public int MaxObservedConcurrency => Volatile.Read(ref _maxActive);

        public Task<Track> ReadAsync(string filePath)
        {
            Interlocked.Increment(ref _readAsyncCalls);
            return Task.FromResult(CreateFallback(filePath));
        }

        public async Task<Track> ReadMetadataOnlyAsync(string filePath)
        {
            Interlocked.Increment(ref _metadataOnlyCalls);
            int now = Interlocked.Increment(ref _active);
            while (true)
            {
                int prev = Volatile.Read(ref _maxActive);
                if (now <= prev || Interlocked.CompareExchange(ref _maxActive, now, prev) == prev)
                    break;
            }
            if (now >= expectedParallelToRelease)
                ParallelReached.TrySetResult();
            try
            {
                await ReleaseGate.Task.ConfigureAwait(false);
                return CreateFallback(filePath) with { Duration = TimeSpan.FromMinutes(2), SampleRate = 44100 };
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        public Track CreateFallback(string filePath) => new(
            filePath, Path.GetFileNameWithoutExtension(filePath), null, null, null, null, null, null,
            TimeSpan.Zero, null);
    }

    private sealed class CountingCoverReader(
        Dictionary<string, int> counts,
        Dictionary<string, byte[]> artMap) : ITrackMetadataReader
    {
        public Task<Track> ReadAsync(string filePath)
        {
            lock (counts)
                counts[filePath] = counts.TryGetValue(filePath, out var c) ? c + 1 : 1;
            return Task.FromResult(new Track(
                filePath, "T", "Artist", "Album", null, 2024, 44100, artMap[filePath], TimeSpan.FromMinutes(3), 1));
        }

        public Track CreateFallback(string filePath) => new(
            filePath, "T", null, null, null, null, null, null, TimeSpan.Zero, null);
    }

    private sealed class ImmediateSyncContext : SynchronizationContext
    {
        public override void Send(SendOrPostCallback d, object? state) => d(state);
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    private sealed class FloatBufferSource(float[] data, int sampleRate) : ISampleProvider
    {
        private int _pos;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);

        public int Read(Span<float> buffer)
        {
            int n = Math.Min(buffer.Length, data.Length - _pos);
            if (n <= 0) return 0;
            data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
    }
}
