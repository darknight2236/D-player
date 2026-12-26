using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Cue;
using DPlayer.Tests.Services;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests;

public sealed class CueLibraryAndMetadataTests : IDisposable
{
    private readonly string _tempRoot;

    public CueLibraryAndMetadataTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dplayer-p42-t4-lib-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        CueSheetCache.Default.Clear();
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // best effort cleanup
        }
    }

    private string CreateSubDir(string name)
    {
        var dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task AtlMetadataReader_ReadsAiffAndOpusWith48kHzFallback()
    {
        var dir = CreateSubDir("formats");
        var aiffPath = Path.Combine(dir, "sample.aiff");
        WriteAiff(aiffPath, seconds: 2, sampleRate: 44100, channels: 2);

        var opusPath = Path.Combine(dir, "sample.opus");
        WriteMinimalOpus(opusPath, durationSamples48k: 48000 * 3, inputSampleRate: 0);

        var reader = new AtlMetadataReader();
        var aiffTrack = await reader.ReadAsync(aiffPath);
        var opusTrack = await reader.ReadAsync(opusPath);

        Assert.Equal(44100, aiffTrack.SampleRate);
        Assert.InRange(aiffTrack.Duration.TotalSeconds, 1.9, 2.1);
        Assert.Equal(48000, opusTrack.SampleRate);
        Assert.InRange(opusTrack.Duration.TotalSeconds, 2.9, 3.1);
    }

    [Fact]
    public async Task AtlMetadataReader_CueTracks_CacheHeaderOnce_ComputeDurations_FallbackTagsAndFolderCover()
    {
        var dir = CreateSubDir("cue-meta");
        var wavPath = Path.Combine(dir, "Album.wav");
        TestAudio.WriteWav(wavPath, seconds: 10, amplitude: 0, sampleRate: 44100, channels: 1);

        byte[] coverBytes = [1, 2, 3, 4, 5];
        File.WriteAllBytes(Path.Combine(dir, "AlbumSheet.png"), coverBytes);

        var cuePath = Path.Combine(dir, "AlbumSheet.cue");
        File.WriteAllText(cuePath, """
            PERFORMER "Sheet Artist"
            TITLE "Sheet Album"
            REM GENRE "Jazz"
            REM DATE 2021
            REM DISCNUMBER 2
            FILE "Album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Opening"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Middle"
                INDEX 01 00:03:00
              TRACK 03 AUDIO
                TITLE "Closing"
                INDEX 01 00:07:00
            """);

        var cache = new CueSheetCache();
        int headerReads = 0;
        var reader = new AtlMetadataReader(cache, _ => headerReads++);

        var t1 = await reader.ReadAsync(TrackLocator.FormatCueTrack(cuePath, 1));
        var t2 = await reader.ReadAsync(TrackLocator.FormatCueTrack(cuePath, 2));
        var t3 = await reader.ReadMetadataOnlyAsync(TrackLocator.FormatCueTrack(cuePath, 3));

        Assert.Equal(1, headerReads);
        Assert.Equal("Opening", t1.Title);
        Assert.Equal("Sheet Artist", t1.Artist);
        Assert.Equal("Sheet Album", t1.Album);
        Assert.Equal("Jazz", t1.Genre);
        Assert.Equal(2021, t1.Year);
        Assert.Equal(2, t1.DiscNumber);
        Assert.Equal(1, t1.TrackNumber);
        Assert.Equal(44100, t1.SampleRate);
        Assert.InRange(t1.Duration.TotalSeconds, 2.95, 3.05);
        Assert.Equal(coverBytes, t1.AlbumArt);

        Assert.InRange(t2.Duration.TotalSeconds, 3.95, 4.05);
        Assert.Equal(coverBytes, t2.AlbumArt);

        Assert.InRange(t3.Duration.TotalSeconds, 2.95, 3.05);
        Assert.Null(t3.AlbumArt);

        var fallback = reader.CreateFallback(TrackLocator.FormatCueTrack(cuePath, 4));
        Assert.Equal("AlbumSheet - Track 04", fallback.Title);
    }

    [Fact]
    public void LibraryScannerService_ReviewFocus3_FallbackMirrorTiebreakAndCorruptCue()
    {
        var dir = CreateSubDir("scan-cue");
        var albumFlac = Path.Combine(dir, "Album.flac");
        var looseOpus = Path.Combine(dir, "Loose.opus");
        var mirror1 = Path.Combine(dir, "01.flac");
        var mirror2 = Path.Combine(dir, "02.flac");
        var safeAudio = Path.Combine(dir, "Safe.flac");
        File.WriteAllBytes(albumFlac, [1]);
        File.WriteAllBytes(looseOpus, [2]);
        File.WriteAllBytes(mirror1, [3]);
        File.WriteAllBytes(mirror2, [4]);
        File.WriteAllBytes(safeAudio, [5]);

        const string singleCueContent = """
            FILE "Album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 01 02:00:00
            """;
        var cueA = Path.Combine(dir, "a.cue");
        var cueB = Path.Combine(dir, "b.cue");
        File.WriteAllText(cueA, singleCueContent);
        File.WriteAllText(cueB, singleCueContent);

        var mirrorCue = Path.Combine(dir, "mirror.cue");
        File.WriteAllText(mirrorCue, """
            FILE "01.flac" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
            FILE "02.flac" WAVE
              TRACK 02 AUDIO
                INDEX 01 00:00:00
            """);

        var onlyApe = Path.Combine(dir, "OnlyApe.ape");
        File.WriteAllBytes(onlyApe, [6]);

        var corruptCue = Path.Combine(dir, "corrupt.cue");
        File.WriteAllText(corruptCue, """
            NOT_A_VALID_CUE_HEADER
            FILE
              TRACK 01 AUDIO
                TITLE "Broken Without Index"
            """);

        var apeCue = Path.Combine(dir, "only-ape.cue");
        File.WriteAllText(apeCue, """
            FILE "OnlyApe.ape" WAVE
              TRACK 01 AUDIO
                TITLE "Ape One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Ape Two"
                INDEX 01 02:00:00
            """);

        var scanner = new LibraryScannerService(new AtlMetadataReader());
        var result = scanner.ScanFolderWithStatus(dir, TestContext.Current.CancellationToken);
        var available = Assert.IsType<ScanAvailable>(result);

        Assert.True(CueSheetCache.Default.TryGetSheet(corruptCue, out var corruptSheet));
        Assert.NotNull(corruptSheet);
        Assert.False(corruptSheet!.IsMultiFileMirrorCue);
        Assert.Empty(corruptSheet.Tracks);

        Assert.True(CueSheetCache.Default.TryGetSheet(apeCue, out var apeSheet));
        Assert.NotNull(apeSheet);
        Assert.False(apeSheet!.IsMultiFileMirrorCue);
        Assert.Empty(apeSheet.Tracks);
        Assert.Empty(apeSheet.CoveredAudioPaths);

        Assert.DoesNotContain(albumFlac, available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(onlyApe, available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(looseOpus, available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(mirror1, available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(mirror2, available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(safeAudio, available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(TrackLocator.FormatCueTrack(cueA, 1), available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(TrackLocator.FormatCueTrack(cueA, 2), available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(TrackLocator.FormatCueTrack(cueB, 1), available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(TrackLocator.FormatCueTrack(cueB, 2), available.Files, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(available.Files, f => f.StartsWith(corruptCue + TrackLocator.Separator, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(available.Files, f => f.StartsWith(apeCue + TrackLocator.Separator, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(available.Files, f => f.StartsWith(mirrorCue + TrackLocator.Separator, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(6, available.Files.Count);
    }

    [Fact]
    public async Task ReviewFocus5_EditingCueInvalidatesCache_DeletingRestoresPhysical_AndLegacyCacheLoads()
    {
        var dataDir = CreateSubDir("data");
        var libDir = CreateSubDir("lib");
        var wavPath = Path.Combine(libDir, "Image.wav");
        TestAudio.WriteWav(wavPath, seconds: 6, amplitude: 0, sampleRate: 44100, channels: 1);

        var cuePath = Path.Combine(libDir, "Image.cue");
        File.WriteAllText(cuePath, """
            TITLE "Album"
            FILE "Image.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Old Title"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Second"
                INDEX 01 00:03:00
            """);

        var cache = new JsonLibraryCache(new DPlayerDataPaths { Root = dataDir });
        var reader = new AtlMetadataReader();
        var scanner = new LibraryScannerService(reader);
        var rootScanner = new LibraryRootScanner(scanner, cache, reader);

        using var lease1 = new LibraryScanLease(TestContext.Current.CancellationToken);
        var snap1 = await rootScanner.ScanAsync(libDir, lease1);
        Assert.Equal(2, snap1.Entries.Count);
        var expectedTicks1 = new FileInfo(cuePath).LastWriteTimeUtc.Ticks;
        Assert.All(snap1.Entries, e => Assert.Equal(expectedTicks1, e.SourceStampTicks));
        Assert.Contains(snap1.Entries, e => e.Title == "Old Title");

        // Null SourceStampTicks must trigger re-read in ComputeDiff
        var v1Path = TrackLocator.FormatCueTrack(cuePath, 1);
        var diffNullStamp = scanner.ComputeDiff(
            [v1Path],
            [snap1.Entries[0] with { FilePath = v1Path, SourceStampTicks = null }]);
        Assert.Single(diffNullStamp.AddedPaths);
        Assert.Empty(diffNullStamp.Unchanged);

        // Edit .cue and bump LastWriteTimeUtc
        File.WriteAllText(cuePath, """
            TITLE "Album"
            FILE "Image.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Updated Title"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Second"
                INDEX 01 00:03:00
            """);
        var bumpedTime = new FileInfo(cuePath).LastWriteTimeUtc.AddSeconds(5);
        File.SetLastWriteTimeUtc(cuePath, bumpedTime);

        using var lease2 = new LibraryScanLease(TestContext.Current.CancellationToken);
        var snap2 = await rootScanner.ScanAsync(libDir, lease2);
        Assert.Contains(snap2.Entries, e => e.Title == "Updated Title");
        Assert.All(snap2.Entries, e => Assert.Equal(bumpedTime.Ticks, e.SourceStampTicks));

        // Delete .cue -> physical wav restored
        File.Delete(cuePath);
        using var lease3 = new LibraryScanLease(TestContext.Current.CancellationToken);
        var snap3 = await rootScanner.ScanAsync(libDir, lease3);
        var only = Assert.Single(snap3.Entries);
        Assert.Equal(Path.GetFullPath(wavPath), only.FilePath);
        Assert.Null(only.SourceStampTicks);

        // Legacy library-cache.json without SourceStampTicks property deserializes cleanly
        var cacheFile = Path.Combine(dataDir, "library-cache.json");
        var rootObj = JsonNode.Parse(await File.ReadAllTextAsync(cacheFile, TestContext.Current.CancellationToken))!.AsObject();
        var key = Path.GetFullPath(libDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        var arr = rootObj[key]!.AsArray();
        arr[0]!.AsObject().Remove("SourceStampTicks");
        await File.WriteAllTextAsync(cacheFile, rootObj.ToJsonString(), TestContext.Current.CancellationToken);

        var reloaded = await cache.LoadAsync(libDir);
        Assert.Single(reloaded);
        Assert.Null(reloaded[0].SourceStampTicks);
    }

    [Fact]
    public void MultiDiscCue_MergesIntoOneMultiDiscAlbum()
    {
        var baseDir = CreateSubDir("multidisc");
        var disc1 = TrackLocator.FormatCueTrack(Path.Combine(baseDir, "Disc 1", "Album.cue"), 1);
        var disc2 = TrackLocator.FormatCueTrack(Path.Combine(baseDir, "Disc 2", "Album.cue"), 1);

        var tracks = new[]
        {
            new Track(disc2, "D2T1", "Artist", "Double Album", null, 2024, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: null),
            new Track(disc1, "D1T1", "Artist", "Double Album", null, 2024, 44100, null, TimeSpan.FromMinutes(3), 1, DiscNumber: null),
        };

        var key1 = LibraryIdentity.AlbumOf(tracks[1]);
        var key2 = LibraryIdentity.AlbumOf(tracks[0]);
        Assert.Equal(key1, key2);
        Assert.Equal(Path.GetFullPath(baseDir), key1.Directory);

        var grouped = LibraryGrouping.Build(tracks);
        var album = Assert.Single(grouped.Albums);
        Assert.True(album.IsMultiDisc);
        Assert.Equal(["D1T1", "D2T1"], album.Tracks.Select(t => t.Title));
    }

    [Fact]
    public void GaplessTrackMetadataHelper_MergeMissingFields_ReplacesCueFallbackTitleAndPreservesRealTitle()
    {
        var cueTrackPath = TrackLocator.FormatCueTrack(Path.Combine(_tempRoot, "AlbumSheet.cue"), 1);
        var cueFallback = new Track(
            cueTrackPath, "AlbumSheet - Track 01", null, null, null, null, null, null, TimeSpan.Zero, 1);
        var cueFallbackLower = cueFallback with { Title = "albumsheet - track 01" };
        var cueReal = cueFallback with { Title = "Custom Real Title" };
        var incoming = new Track(
            cueTrackPath, "Opening", "Artist", "Album", "Jazz", 2024, 44100, [1, 2, 3], TimeSpan.FromMinutes(3), 1);

        var mergedFallback = GaplessTrackMetadataHelper.MergeMissingFields(cueFallback, incoming);
        Assert.Equal("Opening", mergedFallback.Title);
        Assert.Equal("Artist", mergedFallback.Artist);

        var mergedLowerFallback = GaplessTrackMetadataHelper.MergeMissingFields(cueFallbackLower, incoming);
        Assert.Equal("Opening", mergedLowerFallback.Title);

        var mergedReal = GaplessTrackMetadataHelper.MergeMissingFields(cueReal, incoming);
        Assert.Equal("Custom Real Title", mergedReal.Title);
        Assert.Equal("Artist", mergedReal.Artist);

        var plainPath = Path.Combine(_tempRoot, "song.flac");
        var plainFallback = new Track(plainPath, "song", null, null, null, null, null, null, TimeSpan.Zero, null);
        var plainIncoming = plainFallback with { Title = "Real Song" };
        Assert.Equal("Real Song", GaplessTrackMetadataHelper.MergeMissingFields(plainFallback, plainIncoming).Title);
    }

    private static void WriteAiff(string path, int seconds, int sampleRate, short channels)
    {
        const short bitsPerSample = 16;
        int numFrames = sampleRate * seconds;
        int soundDataBytes = numFrames * channels * (bitsPerSample / 8);
        int commChunkSize = 18;
        int ssndChunkSize = 8 + soundDataBytes;
        int formSize = 4 + (8 + commChunkSize) + (8 + ssndChunkSize);

        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);

        void WriteAscii(string s) => bw.Write(Encoding.ASCII.GetBytes(s));
        void WriteBE32(int v)
        {
            var b = BitConverter.GetBytes(v);
            Array.Reverse(b);
            bw.Write(b);
        }
        void WriteBE16(short v)
        {
            var b = BitConverter.GetBytes(v);
            Array.Reverse(b);
            bw.Write(b);
        }
        void WriteExtended80(int rate)
        {
            // IEEE 754 80-bit extended for positive integer rate (e.g. 44100); bit 63 is the explicit integer bit
            int exp = 16383 + 63;
            ulong mantissa = (ulong)rate;
            while ((mantissa & 0x8000_0000_0000_0000UL) == 0)
            {
                mantissa <<= 1;
                exp--;
            }
            WriteBE16((short)exp);
            for (int i = 7; i >= 0; i--)
                bw.Write((byte)((mantissa >> (i * 8)) & 0xFF));
        }

        WriteAscii("FORM");
        WriteBE32(formSize);
        WriteAscii("AIFF");

        WriteAscii("COMM");
        WriteBE32(commChunkSize);
        WriteBE16(channels);
        WriteBE32(numFrames);
        WriteBE16(bitsPerSample);
        WriteExtended80(sampleRate);

        WriteAscii("SSND");
        WriteBE32(ssndChunkSize);
        WriteBE32(0); // offset
        WriteBE32(0); // blockSize
        bw.Write(new byte[soundDataBytes]);
    }

    private static void WriteMinimalOpus(string path, ulong durationSamples48k, uint inputSampleRate)
    {
        var opusHead = new byte[19];
        Encoding.ASCII.GetBytes("OpusHead").CopyTo(opusHead, 0);
        opusHead[8] = 1; // version
        opusHead[9] = 1; // channels
        BitConverter.GetBytes((ushort)0).CopyTo(opusHead, 10); // pre-skip
        BitConverter.GetBytes(inputSampleRate).CopyTo(opusHead, 12);
        BitConverter.GetBytes((short)0).CopyTo(opusHead, 16); // output gain
        opusHead[18] = 0; // mapping family

        var vendor = Encoding.UTF8.GetBytes("DPlayer");
        var opusTags = new byte[8 + 4 + vendor.Length + 4];
        Encoding.ASCII.GetBytes("OpusTags").CopyTo(opusTags, 0);
        BitConverter.GetBytes(vendor.Length).CopyTo(opusTags, 8);
        vendor.CopyTo(opusTags, 12);
        BitConverter.GetBytes(0).CopyTo(opusTags, 12 + vendor.Length);

        var audioPayload = new byte[] { 0xFC, 0xFF, 0xFE };

        using var ms = new MemoryStream();
        WriteOggPage(ms, headerType: 0x02, granulePosition: 0, serial: 1, seq: 0, opusHead);
        WriteOggPage(ms, headerType: 0x00, granulePosition: 0, serial: 1, seq: 1, opusTags);
        WriteOggPage(ms, headerType: 0x04, granulePosition: durationSamples48k, serial: 1, seq: 2, audioPayload);
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void WriteOggPage(
        Stream stream, byte headerType, ulong granulePosition, uint serial, uint seq, byte[] payload)
    {
        var page = new byte[27 + 1 + payload.Length];
        Encoding.ASCII.GetBytes("OggS").CopyTo(page, 0);
        page[4] = 0; // stream structure version
        page[5] = headerType;
        BitConverter.GetBytes(granulePosition).CopyTo(page, 6);
        BitConverter.GetBytes(serial).CopyTo(page, 14);
        BitConverter.GetBytes(seq).CopyTo(page, 18);
        // CRC at 22..25 filled below
        page[26] = 1; // segment count
        page[27] = (byte)payload.Length;
        payload.CopyTo(page, 28);

        uint crc = ComputeOggCrc(page);
        BitConverter.GetBytes(crc).CopyTo(page, 22);
        stream.Write(page, 0, page.Length);
    }

    private static uint ComputeOggCrc(byte[] data)
    {
        const uint poly = 0x04C11DB7;
        uint crc = 0;
        foreach (byte b in data)
        {
            crc ^= (uint)b << 24;
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x8000_0000U) != 0 ? (crc << 1) ^ poly : crc << 1;
        }
        return crc;
    }
}
