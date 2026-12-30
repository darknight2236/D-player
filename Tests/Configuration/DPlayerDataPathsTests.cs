using System.IO;
using DPlayer.Configuration;
using Xunit;

namespace DPlayer.Tests.Configuration;

public sealed class DPlayerDataPathsTests
{
    [Fact]
    public void Directory_ComposesRootAndFolder_AndDefaultFolderIsEmpty()
    {
        Assert.Equal(Path.Combine(@"C:\root", "D-player"),
            new DPlayerDataPaths(@"C:\root", "D-player").Directory);
        Assert.Equal(@"C:\root", new DPlayerDataPaths(@"C:\root", string.Empty).Directory);
        Assert.Equal(string.Empty, new DPlayerDataPaths { Root = @"C:\root" }.FolderName);
    }

    /// <summary>
    /// 钉住 WPF 壳 App.OnStartup 的真实构造（FolderName="D-player"，Root 取默认 LocalApplicationData）。
    /// 这条是唯一能挡住"默认 Root 被改动 → 每个真实用户的数据目录静默搬家、库被清空"的回归测试。
    /// 只算路径字符串，不碰磁盘、不读写 %LOCALAPPDATA%。
    /// </summary>
    [Fact]
    public void Directory_WpfShellConstruction_IsLocalAppDataDPlayer()
        => Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "D-player"),
            new DPlayerDataPaths { FolderName = "D-player" }.Directory);

    [Fact]
    public void GetSingleInstanceIdentifiers_NormalizesCaseAndSeparators_AndIsolatesDifferentDataDirectories()
    {
        var canonical = new DPlayerDataPaths(@"C:\Users\A\AppData\Local", "D-player")
            .GetSingleInstanceIdentifiers();
        var variant = new DPlayerDataPaths(@"c:/users/a/appdata/local/", @"d-player\")
            .GetSingleInstanceIdentifiers();
        var winui = new DPlayerDataPaths(@"C:\Users\A\AppData\Local", "D-player-winui")
            .GetSingleInstanceIdentifiers();

        Assert.StartsWith(@"Local\DPlayer.SingleInstance.", canonical.MutexName);
        Assert.StartsWith("DPlayer.Activate.", canonical.ActivateMessageName);
        Assert.Equal(@"Local\DPlayer.SingleInstance.".Length + 16, canonical.MutexName.Length);
        Assert.Equal("DPlayer.Activate.".Length + 16, canonical.ActivateMessageName.Length);

        Assert.Equal(canonical.MutexName, variant.MutexName);
        Assert.Equal(canonical.ActivateMessageName, variant.ActivateMessageName);

        Assert.NotEqual(canonical.MutexName, winui.MutexName);
        Assert.NotEqual(canonical.ActivateMessageName, winui.ActivateMessageName);
    }

    [Fact]
    public void GetSingleInstancePipeName_NormalizesCaseAndSeparators_SharesIdentifierHash_AndIsolatesShells()
    {
        var canonicalPaths = new DPlayerDataPaths(@"C:\Users\A\AppData\Local", "D-player");
        var variantPaths = new DPlayerDataPaths(@"c:/users/a/appdata/local/", @"d-player\");
        var winuiPaths = new DPlayerDataPaths(@"C:\Users\A\AppData\Local", "D-player-winui");

        var canonicalIds = canonicalPaths.GetSingleInstanceIdentifiers();
        var canonicalPipe = canonicalPaths.GetSingleInstancePipeName();
        var variantPipe = variantPaths.GetSingleInstancePipeName();
        var winuiPipe = winuiPaths.GetSingleInstancePipeName();

        const string prefix = "DPlayer.SingleInstance.Pipe.";
        Assert.StartsWith(prefix, canonicalPipe);
        Assert.Equal(prefix.Length + 16, canonicalPipe.Length);

        var pipeHex = canonicalPipe[prefix.Length..];
        var mutexHex = canonicalIds.MutexName[@"Local\DPlayer.SingleInstance.".Length..];
        Assert.Equal(mutexHex, pipeHex);
        Assert.All(pipeHex, ch => Assert.True(ch is (>= '0' and <= '9') or (>= 'A' and <= 'F')));

        Assert.Equal(canonicalPipe, variantPipe);
        Assert.NotEqual(canonicalPipe, winuiPipe);
    }
}
