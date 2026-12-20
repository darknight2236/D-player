using DPlayer.Configuration;
using Xunit;

namespace DPlayer.Tests.Configuration;

public sealed class ShellIdentitySpecTests
{
    [Fact]
    public void Constants_MatchExpectedDesktopIdentity()
    {
        Assert.Equal("DPlayer.Desktop", ShellIdentitySpec.AppUserModelId);
        Assert.Equal("D-player", ShellIdentitySpec.DisplayName);
        Assert.Equal("D-player.lnk", ShellIdentitySpec.ShortcutFileName);
        Assert.Equal("DPLAYER_SKIP_SHELL_REGISTRATION", ShellIdentitySpec.SkipRegistrationEnvVar);
    }

    [Theory]
    [InlineData(@"D:\CodingProjects\D-player\bin\Debug\net11.0-windows10.0.19041.0\D-player.exe", true)]
    [InlineData(@"C:\Apps\d-player.EXE", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe", false)]
    [InlineData(@"D:\CodingProjects\D-player\Tests\bin\Debug\net11.0-windows\testhost.exe", false)]
    [InlineData("D-player.exe", false)]
    public void IsRegisterableExecutable_ValidatesAbsoluteDPlayerExe(string? processPath, bool expected)
    {
        Assert.Equal(expected, ShellIdentitySpec.IsRegisterableExecutable(processPath));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData(" true ", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    public void IsRegistrationSkipped_ParsesTruthyValues(string? envValue, bool expected)
    {
        Assert.Equal(expected, ShellIdentitySpec.IsRegistrationSkipped(envValue));
    }

    [Fact]
    public void NeedsShortcutUpdate_WhenShortcutMissing_ReturnsTrue()
    {
        var result = ShellIdentitySpec.NeedsShortcutUpdate(
            shortcutExists: false,
            existingTargetPath: @"D:\CodingProjects\D-player\bin\Debug\net11.0-windows10.0.19041.0\D-player.exe",
            existingIconPath: @"D:\CodingProjects\D-player\bin\Debug\net11.0-windows10.0.19041.0\D-player.exe",
            existingIconIndex: 0,
            existingAumid: ShellIdentitySpec.AppUserModelId,
            expectedExePath: @"D:\CodingProjects\D-player\bin\Debug\net11.0-windows10.0.19041.0\D-player.exe",
            expectedAumid: ShellIdentitySpec.AppUserModelId);

        Assert.True(result);
    }

    [Fact]
    public void NeedsShortcutUpdate_WhenAllFieldsMatchIgnoringPathCase_ReturnsFalse()
    {
        var result = ShellIdentitySpec.NeedsShortcutUpdate(
            shortcutExists: true,
            existingTargetPath: @"d:\codingprojects\d-player\bin\debug\net11.0-windows10.0.19041.0\d-player.exe",
            existingIconPath: @"D:\CodingProjects\D-player\bin\Debug\net11.0-windows10.0.19041.0\D-PLAYER.EXE",
            existingIconIndex: 0,
            existingAumid: ShellIdentitySpec.AppUserModelId,
            expectedExePath: @"D:\CodingProjects\D-player\bin\Debug\net11.0-windows10.0.19041.0\D-player.exe",
            expectedAumid: ShellIdentitySpec.AppUserModelId);

        Assert.False(result);
    }

    [Theory]
    [InlineData(
        @"D:\CodingProjects\D-player\bin\Debug\net11.0-windows10.0.19041.0\D-player.exe",
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        0,
        "DPlayer.Desktop")]
    [InlineData(
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        @"D:\CodingProjects\D-player\bin\Debug\net11.0-windows10.0.19041.0\D-player.exe",
        0,
        "DPlayer.Desktop")]
    [InlineData(
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        1,
        "DPlayer.Desktop")]
    [InlineData(
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        0,
        null)]
    [InlineData(
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        0,
        "")]
    [InlineData(
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
        0,
        "dplayer.desktop")]
    public void NeedsShortcutUpdate_WhenAnyFieldDiffers_ReturnsTrue(
        string? existingTarget,
        string? existingIcon,
        int existingIconIndex,
        string? existingAumid)
    {
        var result = ShellIdentitySpec.NeedsShortcutUpdate(
            shortcutExists: true,
            existingTargetPath: existingTarget,
            existingIconPath: existingIcon,
            existingIconIndex: existingIconIndex,
            existingAumid: existingAumid,
            expectedExePath: @"D:\CodingProjects\D-player\bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe",
            expectedAumid: ShellIdentitySpec.AppUserModelId);

        Assert.True(result);
    }
}
