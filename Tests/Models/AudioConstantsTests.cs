using DPlayer.Models;
using DPlayer.Services.PlaylistFiles;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class AudioConstantsTests
{
    [Fact]
    public void AudioExtensions_ContainsTenExpectedExtensionsInStableOrder()
    {
        Assert.Equal(
            [".mp3", ".wma", ".flac", ".aac", ".wav", ".m4a", ".ogg", ".opus", ".aiff", ".aif"],
            AudioConstants.AudioExtensions);
    }

    [Fact]
    public void PlaylistExtensions_ContainsThreeExpectedExtensionsInStableOrder_AndMatchesPlaylistFileFormats()
    {
        Assert.Equal([".m3u", ".m3u8", ".pls"], AudioConstants.PlaylistExtensions);
        Assert.Equal(AudioConstants.PlaylistExtensions, PlaylistFileFormats.Extensions);
        Assert.Same(AudioConstants.PlaylistExtensions, PlaylistFileFormats.Extensions);
    }

    [Fact]
    public void AllOpenWithExtensions_ContainsFourteenExpectedExtensionsInStableOrder()
    {
        Assert.Equal(14, AudioConstants.AllOpenWithExtensions.Count);
        Assert.Equal(
            [".mp3", ".wma", ".flac", ".aac", ".wav", ".m4a", ".ogg", ".opus", ".aiff", ".aif", ".cue", ".m3u", ".m3u8", ".pls"],
            AudioConstants.AllOpenWithExtensions);
    }

    [Theory]
    [InlineData("list.m3u", true)]
    [InlineData("list.M3U8", true)]
    [InlineData(@"C:\Music\favorites.PLS", true)]
    [InlineData(@"C:\Music\favorites.m3u8|01", false)]
    [InlineData(@"C:\Music\album.cue|01", false)]
    [InlineData("album.cue", false)]
    [InlineData("song.flac", false)]
    [InlineData("readme.txt", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsPlaylistFile_MatchesPhysicalPlaylistExtensionsAndRejectsVirtualPipePaths(string? path, bool expected)
    {
        Assert.Equal(expected, AudioConstants.IsPlaylistFile(path));
        Assert.Equal(expected, PlaylistFileFormats.IsPlaylistFile(path));
    }

    [Theory]
    [InlineData("song.mp3")]
    [InlineData("song.MP3")]
    [InlineData(@"C:\Music\a.flac")]
    [InlineData("track.WaV")]
    [InlineData("track.wma")]
    [InlineData("track.aac")]
    [InlineData("track.m4a")]
    [InlineData("track.OGG")]
    [InlineData("track.Opus")]
    [InlineData("track.aiff")]
    [InlineData("track.AIF")]
    public void IsAudioFile_AcceptsWhitelistedExtensions(string path)
        => Assert.True(AudioConstants.IsAudioFile(path));

    [Theory]
    [InlineData("readme.txt")]
    [InlineData("album.cue")]
    [InlineData("album.CUE")]
    [InlineData("song.ape")]
    [InlineData(@"C:\Music\Album.cue|01")]
    [InlineData(@"C:\Music\song.flac|01")]
    [InlineData("song")]
    [InlineData("")]
    [InlineData(null)]
    public void IsAudioFile_RejectsOthers(string? path)
        => Assert.False(AudioConstants.IsAudioFile(path));

    [Theory]
    [InlineData("album.cue")]
    [InlineData(@"C:\Music\ALBUM.CUE")]
    public void IsCueFile_AcceptsPhysicalCueOnly(string path)
        => Assert.True(AudioConstants.IsCueFile(path));

    [Theory]
    [InlineData(@"C:\Music\Album.cue|01")]
    [InlineData(@"C:\Music\song.flac")]
    [InlineData("readme.txt")]
    [InlineData("")]
    [InlineData(null)]
    public void IsCueFile_RejectsVirtualAndNonCuePaths(string? path)
        => Assert.False(AudioConstants.IsCueFile(path));

    [Theory]
    [InlineData(@"C:\Music\song.mp3", true)]
    [InlineData(@"C:\Music\song.opus", true)]
    [InlineData(@"C:\Music\Album.cue", true)]
    [InlineData(@"C:\Music\Album.cue|01", false)]
    [InlineData(@"C:\Music\song.ape", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSupportedInputFile_MatchesAudioOrCuePhysicalFile(string? path, bool expected)
        => Assert.Equal(expected, AudioConstants.IsSupportedInputFile(path));

    [Fact]
    public void FileDialogFilter_MatchesWhitelistAndCue()
    {
        Assert.Equal(".cue", AudioConstants.CueExtension);
        Assert.Equal(
            "Audio & CUE Files|*.mp3;*.wma;*.flac;*.aac;*.wav;*.m4a;*.ogg;*.opus;*.aiff;*.aif;*.cue",
            AudioConstants.FileDialogFilter);
        foreach (var extension in AudioConstants.AudioExtensions)
            Assert.Contains($"*{extension}", AudioConstants.FileDialogFilter);
        Assert.Contains($"*{AudioConstants.CueExtension}", AudioConstants.FileDialogFilter);
    }
}
