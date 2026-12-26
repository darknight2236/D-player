using System;
using System.IO;
using System.Threading.Tasks;
using ATL;
using DPlayer.Services;
using DPlayer.Tests.Services;
using Xunit;

namespace DPlayer.Tests;

public sealed class FolderCoverArtResolverTests : IDisposable
{
    private readonly string _tempRoot;

    public FolderCoverArtResolverTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"dplayer-p42-t4-cover-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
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
    public void TryLoad_RespectsStemPriority_AndCueStemFirst()
    {
        var dir = CreateSubDir("stem-priority");
        var audio = Path.Combine(dir, "Album.wav");
        var cue = Path.Combine(dir, "MyCue.cue");
        File.WriteAllBytes(audio, [1, 2, 3]);
        File.WriteAllText(cue, string.Empty);

        byte[] cueBytes = [10, 1];
        byte[] coverBytes = [10, 2];
        byte[] folderBytes = [10, 3];
        byte[] frontBytes = [10, 4];
        byte[] albumBytes = [10, 5];
        byte[] albumArtBytes = [10, 6];
        byte[] smallBytes = [10, 7];

        File.WriteAllBytes(Path.Combine(dir, "albumartsmall.jpg"), smallBytes);
        Assert.Equal(smallBytes, FolderCoverArtResolver.TryLoad(audio));

        File.WriteAllBytes(Path.Combine(dir, "AlbumArt.JPG"), albumArtBytes);
        Assert.Equal(albumArtBytes, FolderCoverArtResolver.TryLoad(audio));

        File.WriteAllBytes(Path.Combine(dir, "album.jpg"), albumBytes);
        Assert.Equal(albumBytes, FolderCoverArtResolver.TryLoad(audio));

        File.WriteAllBytes(Path.Combine(dir, "front.jpg"), frontBytes);
        Assert.Equal(frontBytes, FolderCoverArtResolver.TryLoad(audio));

        File.WriteAllBytes(Path.Combine(dir, "FOLDER.jpg"), folderBytes);
        Assert.Equal(folderBytes, FolderCoverArtResolver.TryLoad(audio));

        File.WriteAllBytes(Path.Combine(dir, "CoVeR.jpg"), coverBytes);
        Assert.Equal(coverBytes, FolderCoverArtResolver.TryLoad(audio));

        File.WriteAllBytes(Path.Combine(dir, "mycue.webp"), cueBytes);
        Assert.Equal(cueBytes, FolderCoverArtResolver.TryLoad(audio, cue));
    }

    [Fact]
    public void TryLoad_RespectsExtensionPriorityPerStem()
    {
        var dir = CreateSubDir("ext-priority");
        var audio = Path.Combine(dir, "song.wav");
        File.WriteAllBytes(audio, [1]);

        byte[] webp = [1, 1];
        byte[] png = [2, 2];
        byte[] jpeg = [3, 3];
        byte[] jpg = [4, 4];

        File.WriteAllBytes(Path.Combine(dir, "cover.webp"), webp);
        Assert.Equal(webp, FolderCoverArtResolver.TryLoad(audio));

        File.WriteAllBytes(Path.Combine(dir, "cover.png"), png);
        Assert.Equal(png, FolderCoverArtResolver.TryLoad(audio));

        File.WriteAllBytes(Path.Combine(dir, "cover.jpeg"), jpeg);
        Assert.Equal(jpeg, FolderCoverArtResolver.TryLoad(audio));

        File.WriteAllBytes(Path.Combine(dir, "cover.jpg"), jpg);
        Assert.Equal(jpg, FolderCoverArtResolver.TryLoad(audio));
    }

    [Fact]
    public void TryLoad_SkipsFilesOverTenMegabytes_AndAcceptsExactLimit()
    {
        const int tenMb = 10 * 1024 * 1024;
        var dirSkip = CreateSubDir("size-skip");
        var audioSkip = Path.Combine(dirSkip, "song.wav");
        File.WriteAllBytes(audioSkip, [1]);
        File.WriteAllBytes(Path.Combine(dirSkip, "cover.jpg"), new byte[tenMb + 1]);
        byte[] fallback = [42, 43];
        File.WriteAllBytes(Path.Combine(dirSkip, "folder.png"), fallback);

        Assert.Equal(fallback, FolderCoverArtResolver.TryLoad(audioSkip));

        var dirExact = CreateSubDir("size-exact");
        var audioExact = Path.Combine(dirExact, "song.wav");
        File.WriteAllBytes(audioExact, [1]);
        var exactBytes = new byte[tenMb];
        exactBytes[0] = 0xAA;
        exactBytes[^1] = 0x55;
        File.WriteAllBytes(Path.Combine(dirExact, "cover.jpg"), exactBytes);

        var loaded = FolderCoverArtResolver.TryLoad(audioExact);
        Assert.NotNull(loaded);
        Assert.Equal(tenMb, loaded!.Length);
        Assert.Equal(0xAA, loaded[0]);
        Assert.Equal(0x55, loaded[^1]);
    }

    [Fact]
    public void TryLoad_NeverTraversesParentDirectory_AndNeverThrowsOnBadInput()
    {
        var parent = CreateSubDir("parent");
        var child = Path.Combine(parent, "Disc 1");
        Directory.CreateDirectory(child);

        File.WriteAllBytes(Path.Combine(parent, "cover.jpg"), [99, 98]);
        var audio = Path.Combine(child, "track.wav");
        File.WriteAllBytes(audio, [1]);

        Assert.Null(FolderCoverArtResolver.TryLoad(audio));
        Assert.Null(FolderCoverArtResolver.TryLoad(""));
        Assert.Null(FolderCoverArtResolver.TryLoad("   "));
        Assert.Null(FolderCoverArtResolver.TryLoad(@"Z:\nonexistent\bad<>path\a.wav"));
    }

    [Fact]
    public async Task AtlMetadataReader_NeverOverridesEmbeddedArt_AndMetadataOnlySkipsDiskCover()
    {
        var dir = CreateSubDir("embedded-vs-folder");
        var embeddedAudio = Path.Combine(dir, "embedded.mp3");
        WriteMinimalMp3(embeddedAudio);
        byte[] embeddedPic = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02, 0x03, 0xFF, 0xD9];
        var atl = new ATL.Track(embeddedAudio) { Title = "Embedded" };
        atl.EmbeddedPictures.Add(PictureInfo.fromBinaryData(embeddedPic));
        Assert.True(atl.Save());

        byte[] folderPic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        File.WriteAllBytes(Path.Combine(dir, "cover.jpg"), folderPic);

        var reader = new AtlMetadataReader();
        var fullEmbedded = await reader.ReadAsync(embeddedAudio);
        Assert.Equal(embeddedPic, fullEmbedded.AlbumArt);

        var wavNoArt = Path.Combine(dir, "plain.wav");
        TestAudio.WriteWav(wavNoArt, seconds: 1, amplitude: 0);

        var fullFallback = await reader.ReadAsync(wavNoArt);
        Assert.Equal(folderPic, fullFallback.AlbumArt);

        var metaOnly = await reader.ReadMetadataOnlyAsync(wavNoArt);
        Assert.Null(metaOnly.AlbumArt);
    }

    private static void WriteMinimalMp3(string path)
    {
        const int frameSize = 417;
        const int frameCount = 10;
        var buffer = new byte[frameSize * frameCount];
        for (int i = 0; i < frameCount; i++)
        {
            int offset = i * frameSize;
            buffer[offset] = 0xFF;
            buffer[offset + 1] = 0xFB;
            buffer[offset + 2] = 0x90;
            buffer[offset + 3] = 0x00;
        }
        File.WriteAllBytes(path, buffer);
    }
}
