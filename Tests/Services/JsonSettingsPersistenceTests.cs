using System.IO;
using DPlayer.Configuration;
using DPlayer.Services;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class JsonSettingsPersistenceTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), $"dplayer-settings-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    [Fact]
    public async Task UpdateAsync_PersistsLibraryFolders()
    {
        var persistence = new JsonSettingsPersistence(new DPlayerDataPaths { Root = _dir });

        await persistence.UpdateAsync(s => s with
        {
            LibraryFolders = new[] { @"C:\Music", @"D:\Audio" }
        });

        var loaded = await persistence.LoadAsync();
        Assert.Equal(new[] { @"C:\Music", @"D:\Audio" }, loaded.LibraryFolders);
    }

    [Fact]
    public async Task LoadAsync_MissingFile_ReturnsEmptyLibraryFolders()
    {
        var persistence = new JsonSettingsPersistence(new DPlayerDataPaths { Root = _dir });

        Assert.Empty((await persistence.LoadAsync()).LibraryFolders);
    }

    [Fact]
    public async Task UpdateAsync_WriteFailure_KeepsOldSettings()
    {
        var persistence = new JsonSettingsPersistence(new DPlayerDataPaths { Root = _dir });
        await persistence.UpdateAsync(s => s with { DefaultVolume = 0.5f });
        var path = Path.Combine(_dir, "settings.json");

        await using (var hold = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.None))
        {
            // 见 JsonFileStoreTests：Windows 的 Move 覆盖失败是 UnauthorizedAccessException。
            var ex = await Record.ExceptionAsync(() =>
                persistence.UpdateAsync(s => s with { DefaultVolume = 0.2f }));
            Assert.True(ex is IOException or UnauthorizedAccessException,
                $"expected locked settings write to fail, got {ex?.GetType().Name ?? "no exception"}");
        }

        var text = await File.ReadAllTextAsync(path,
            TestContext.Current.CancellationToken);
        Assert.Contains("0.5", text);
    }

    [Fact]
    public async Task LoadAndUpdate_PreferredAsioDriver_DefaultsNullOnLegacyJson_AndRoundTripsOrthogonallyWithWasapiDevice()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "DefaultVolume": 0.75,
              "OutputMode": "WasapiShared",
              "PreferredDeviceId": "wasapi-1",
              "PreferredDeviceName": "USB DAC"
            }
            """,
            TestContext.Current.CancellationToken);

        var persistence = new JsonSettingsPersistence(new DPlayerDataPaths { Root = _dir });

        var legacy = await persistence.LoadAsync();
        Assert.Null(legacy.PreferredAsioDriver);
        Assert.Equal("wasapi-1", legacy.PreferredDeviceId);

        await persistence.UpdateAsync(s => s with
        {
            OutputMode = "Asio",
            PreferredAsioDriver = "Gustard USB Audio Device",
            PreferredDeviceId = "wasapi-1",
        });

        var roundTripped = await persistence.LoadAsync();
        Assert.Equal("Asio", roundTripped.OutputMode);
        Assert.Equal("Gustard USB Audio Device", roundTripped.PreferredAsioDriver);
        Assert.Equal("wasapi-1", roundTripped.PreferredDeviceId);
        Assert.Equal("USB DAC", roundTripped.PreferredDeviceName);
    }

    [Fact]
    public async Task LoadAndUpdate_CloseToTray_DefaultsFalseOnLegacyJson_AndRoundTripsTrue()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "DefaultVolume": 0.75,
              "OutputMode": "WasapiShared"
            }
            """,
            TestContext.Current.CancellationToken);

        var persistence = new JsonSettingsPersistence(new DPlayerDataPaths { Root = _dir });

        var legacy = await persistence.LoadAsync();
        Assert.False(legacy.CloseToTray);

        await persistence.UpdateAsync(s => s with { CloseToTray = true });

        var roundTripped = await persistence.LoadAsync();
        Assert.True(roundTripped.CloseToTray);
    }

    [Fact]
    public async Task LoadAndUpdate_TrackInfoCoverCollapsed_DefaultsFalseOnLegacyJson_AndRoundTripsTrue()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "DefaultVolume": 0.75,
              "OutputMode": "WasapiShared"
            }
            """,
            TestContext.Current.CancellationToken);

        var persistence = new JsonSettingsPersistence(new DPlayerDataPaths { Root = _dir });

        var legacy = await persistence.LoadAsync();
        Assert.False(legacy.TrackInfoCoverCollapsed);

        await persistence.UpdateAsync(s => s with { TrackInfoCoverCollapsed = true });

        var roundTripped = await persistence.LoadAsync();
        Assert.True(roundTripped.TrackInfoCoverCollapsed);
    }

    [Fact]
    public async Task LoadAndUpdate_LyricsFolders_DefaultsEmptyOnLegacyJson_AndRoundTripsArray()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "DefaultVolume": 0.75,
              "OutputMode": "WasapiShared"
            }
            """,
            TestContext.Current.CancellationToken);

        var persistence = new JsonSettingsPersistence(new DPlayerDataPaths { Root = _dir });

        var legacy = await persistence.LoadAsync();
        Assert.Empty(legacy.LyricsFolders);

        await persistence.UpdateAsync(s => s with { LyricsFolders = [@"D:\Music\Lyrics", @"E:\Lrc"] });

        var roundTripped = await persistence.LoadAsync();
        Assert.Equal([@"D:\Music\Lyrics", @"E:\Lrc"], roundTripped.LyricsFolders);
    }

    [Fact]
    public async Task LoadAndUpdate_ReplayGainSettings_DefaultsOffOnLegacyJson_AndRoundTrips()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "DefaultVolume": 0.75,
              "OutputMode": "WasapiShared"
            }
            """,
            TestContext.Current.CancellationToken);

        var persistence = new JsonSettingsPersistence(new DPlayerDataPaths { Root = _dir });

        var legacy = await persistence.LoadAsync();
        Assert.Equal("Off", legacy.ReplayGainMode);
        Assert.Equal(0.0, legacy.ReplayGainPreampWithRgDb);
        Assert.Equal(0.0, legacy.ReplayGainPreampWithoutRgDb);
        Assert.True(legacy.ReplayGainPreventClipping);

        await persistence.UpdateAsync(s => s with
        {
            ReplayGainMode = "Album",
            ReplayGainPreampWithRgDb = -1.5,
            ReplayGainPreampWithoutRgDb = 2.5,
            ReplayGainPreventClipping = false,
        });

        var roundTripped = await persistence.LoadAsync();
        Assert.Equal("Album", roundTripped.ReplayGainMode);
        Assert.Equal(-1.5, roundTripped.ReplayGainPreampWithRgDb);
        Assert.Equal(2.5, roundTripped.ReplayGainPreampWithoutRgDb);
        Assert.False(roundTripped.ReplayGainPreventClipping);
    }

    [Fact]
    public async Task LoadAndUpdate_ThemeModeAndAcrylicBackdrop_DefaultsOnLegacyJson_AndRoundTrips()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "DefaultVolume": 0.75,
              "OutputMode": "WasapiShared"
            }
            """,
            TestContext.Current.CancellationToken);

        var persistence = new JsonSettingsPersistence(new DPlayerDataPaths { Root = _dir });

        var legacy = await persistence.LoadAsync();
        Assert.Equal("Dark", legacy.ThemeMode);
        Assert.True(legacy.EnableAcrylicBackdrop);

        await persistence.UpdateAsync(s => s with
        {
            ThemeMode = "System",
            EnableAcrylicBackdrop = false,
        });

        var roundTripped = await persistence.LoadAsync();
        Assert.Equal("System", roundTripped.ThemeMode);
        Assert.False(roundTripped.EnableAcrylicBackdrop);
    }
}
