using System.Text.RegularExpressions;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class Phase49ExternalOpenShellContractTests
{
    private static readonly Regex ViewsNamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void WindowsShellIdentity_RegistersHkcuOpenWithIdempotentlyWithoutUserChoiceOrHklm()
    {
        var code = ReadRepoText("Views/WindowsShellIdentity.cs");

        Assert.DoesNotContain("UserChoice", code, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Registry.LocalMachine", code, StringComparison.Ordinal);

        Assert.Contains("using DPlayer.Models;", code, StringComparison.Ordinal);
        Assert.Contains("private const uint ShcneAssocChanged = 0x08000000;", code, StringComparison.Ordinal);
        Assert.Contains("private const uint ShcnfIdList = 0x0000;", code, StringComparison.Ordinal);
        Assert.Contains(
            "[DllImport(\"shell32.dll\", EntryPoint = \"SHChangeNotify\")]",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "private static extern void SHChangeNotify(uint wEventId, uint uFlags, nint dwItem1, nint dwItem2);",
            code,
            StringComparison.Ordinal);

        var ensureBody = ExtractMethodBody(code, "EnsureProcessAndShellRegistration");
        var skipGuardIdx = ensureBody.IndexOf("ShellIdentitySpec.IsRegistrationSkipped(", StringComparison.Ordinal);
        var exeGuardIdx = ensureBody.IndexOf("ShellIdentitySpec.IsRegisterableExecutable(exePath)", StringComparison.Ordinal);
        var openWithCallIdx = ensureBody.IndexOf("EnsureOpenWithRegistration(exePath!)", StringComparison.Ordinal);
        Assert.True(
            skipGuardIdx >= 0 && exeGuardIdx > skipGuardIdx && openWithCallIdx > exeGuardIdx,
            "EnsureOpenWithRegistration must be invoked strictly after IsRegistrationSkipped and IsRegisterableExecutable guards.");

        var openWithBody = ExtractMethodBody(code, "EnsureOpenWithRegistration");
        foreach (var token in new[]
        {
            "ShellIdentitySpec.AudioProgId",
            "ShellIdentitySpec.PlaylistProgId",
            "ShellIdentitySpec.AudioFriendlyTypeName",
            "ShellIdentitySpec.PlaylistFriendlyTypeName",
            "ShellIdentitySpec.FormatDefaultIcon(",
            "ShellIdentitySpec.FormatOpenCommand(",
            "ShellIdentitySpec.GetOpenWithProgId(",
            "AudioConstants.AllOpenWithExtensions",
            @"Software\Classes\Applications\D-player.exe",
            "SupportedTypes",
            "OpenWithProgids",
            "FriendlyAppName",
            "DefaultIcon",
            @"shell\open\command",
            "Registry.CurrentUser",
        })
        {
            Assert.Contains(token, code, StringComparison.Ordinal);
        }

        Assert.Contains("var changed = false;", openWithBody, StringComparison.Ordinal);
        var ifChangedIdx = openWithBody.IndexOf("if (changed)", StringComparison.Ordinal);
        var notifyIdx = openWithBody.IndexOf(
            "SHChangeNotify(ShcneAssocChanged, ShcnfIdList, nint.Zero, nint.Zero);",
            StringComparison.Ordinal);
        Assert.True(
            ifChangedIdx >= 0 && notifyIdx > ifChangedIdx,
            "SHChangeNotify(ShcneAssocChanged, ShcnfIdList, nint.Zero, nint.Zero) must be gated inside 'if (changed)'.");

        var helperBody = ExtractMethodBody(code, "EnsureRegistryStringValue");
        Assert.Contains("GetValue(name)", helperBody, StringComparison.Ordinal);
        Assert.Contains("string.Equals(existing, expected, StringComparison.Ordinal)", helperBody, StringComparison.Ordinal);
        Assert.Contains("key.SetValue(name, expected, RegistryValueKind.String);", helperBody, StringComparison.Ordinal);
        Assert.Contains("changed = true;", helperBody, StringComparison.Ordinal);
    }

    [Fact]
    public void AppXamlCs_ManagesSingleInstancePipeLifecycleWithColdStartFifoAndCleanDispose()
    {
        var code = ReadRepoText("App.xaml.cs");

        Assert.Contains("private SingleInstancePipeServer? _ipcServer;", code, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(code, @"SubmitExternalLaunchArguments\("));

        var onStartupBody = ExtractMethodBody(code, "OnStartup");
        var pipeNameIdx = onStartupBody.IndexOf("dataPaths.GetSingleInstancePipeName()", StringComparison.Ordinal);
        var notCreatedIdx = onStartupBody.IndexOf("if (!createdNew)", StringComparison.Ordinal);
        Assert.True(pipeNameIdx >= 0 && notCreatedIdx > pipeNameIdx,
            "App.OnStartup must compute pipeName via dataPaths.GetSingleInstancePipeName() before the !createdNew branch.");

        var secondaryBranch = ExtractBalancedBlock(onStartupBody, onStartupBody.IndexOf('{', notCreatedIdx));
        var allowFgIdx = secondaryBranch.IndexOf("AllowSetForegroundWindow(AsfwAny);", StringComparison.Ordinal);
        var trySendIdx = secondaryBranch.IndexOf("SingleInstancePipeClient.TrySend(pipeName, e.Args)", StringComparison.Ordinal);
        var fallbackGuardIdx = secondaryBranch.IndexOf("!sent && e.Args.Length == 0 && activateMsg != 0", StringComparison.Ordinal);
        var postMsgIdx = secondaryBranch.IndexOf("PostMessageW(HwndBroadcast, activateMsg, nint.Zero, nint.Zero);", StringComparison.Ordinal);
        Assert.True(
            allowFgIdx >= 0 && trySendIdx > allowFgIdx && fallbackGuardIdx > trySendIdx && postMsgIdx > fallbackGuardIdx,
            "Secondary instance must call AllowSetForegroundWindow, SingleInstancePipeClient.TrySend(pipeName, e.Args), and fall back to PostMessageW only when !sent && e.Args.Length == 0 && activateMsg != 0.");

        var afterSecondaryIdx = onStartupBody.IndexOf(secondaryBranch, StringComparison.Ordinal) + secondaryBranch.Length;
        var serverCreateIdx = onStartupBody.IndexOf("_ipcServer = new SingleInstancePipeServer(pipeName);", afterSecondaryIdx, StringComparison.Ordinal);
        var argsGuardIdx = onStartupBody.IndexOf("if (e.Args.Length > 0)", serverCreateIdx >= 0 ? serverCreateIdx : 0, StringComparison.Ordinal);
        var enqueueIdx = onStartupBody.IndexOf("_ipcServer.EnqueueInitialArguments(e.Args);", argsGuardIdx >= 0 ? argsGuardIdx : 0, StringComparison.Ordinal);
        var shellRegIdx = onStartupBody.IndexOf("WindowsShellIdentity.EnsureProcessAndShellRegistration();", StringComparison.Ordinal);
        var migrateIdx = onStartupBody.IndexOf("LegacyDataMigration.MigrateIfNeeded(dataPaths);", StringComparison.Ordinal);
        var buildSpIdx = onStartupBody.IndexOf("services.BuildServiceProvider();", StringComparison.Ordinal);
        var getVmIdx = onStartupBody.IndexOf("var vm = _services.GetRequiredService<MainViewModel>();", buildSpIdx >= 0 ? buildSpIdx : 0, StringComparison.Ordinal);
        var fallbackMatch = Regex.Match(
            onStartupBody,
            @"if\s*\(\s*_ipcServer\s+is\s+null\s*&&\s*e\.Args\.Length\s*>\s*0\s*\)\s*(?:\{\s*)?vm\.SubmitExternalLaunchArguments\(e\.Args\);");
        var newMainWindowIdx = onStartupBody.IndexOf("new Views.MainWindow(vm, persistence, activateMsg, _ipcServer)", StringComparison.Ordinal);

        Assert.True(
            serverCreateIdx >= afterSecondaryIdx
            && argsGuardIdx > serverCreateIdx
            && enqueueIdx > argsGuardIdx
            && shellRegIdx > enqueueIdx
            && migrateIdx > shellRegIdx
            && buildSpIdx > migrateIdx
            && getVmIdx > buildSpIdx
            && fallbackMatch.Success
            && fallbackMatch.Index > getVmIdx
            && newMainWindowIdx > fallbackMatch.Index,
            "App.OnStartup must start SingleInstancePipeServer and EnqueueInitialArguments(e.Args) immediately after !createdNew (before shell registration, migration, and BuildServiceProvider), allow vm.SubmitExternalLaunchArguments(e.Args) ONLY inside the strict '_ipcServer is null && e.Args.Length > 0' cold-start fallback between resolving MainViewModel and constructing MainWindow, and pass _ipcServer to MainWindow.");

        var onExitBody = ExtractMethodBody(code, "OnExit");
        Assert.Contains("_ipcServer?.Dispose();", onExitBody, StringComparison.Ordinal);
        Assert.Contains("_ipcServer = null;", onExitBody, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindowExternalOpenPartial_BridgesPipeToViewModelHandlesWakePoliciesAndSuppressesNullRestoreDialog()
    {
        var partialPath = ResolveRepoFile("Views/MainWindow.ExternalOpen.cs");
        Assert.True(File.Exists(partialPath), $"Expected file to exist: {partialPath}");

        var code = File.ReadAllText(partialPath);
        Assert.True(ViewsNamespaceDeclRegex.IsMatch(code), "MainWindow.ExternalOpen.cs must declare 'namespace DPlayer.Views;'.");
        Assert.Contains("public partial class MainWindow", code, StringComparison.Ordinal);

        var initBody = ExtractMethodBody(code, "InitializeExternalOpenBridge");
        Assert.Contains("_vm.ExternalLaunchWakeRequested += OnExternalLaunchWakeRequested;", initBody, StringComparison.Ordinal);
        Assert.Contains("ipcServer?.AttachConsumer(", initBody, StringComparison.Ordinal);
        Assert.Contains("Dispatcher.CheckAccess()", initBody, StringComparison.Ordinal);
        Assert.Contains("Dispatcher.BeginInvoke(", initBody, StringComparison.Ordinal);
        Assert.Contains("_vm.SubmitExternalLaunchArguments(args)", initBody, StringComparison.Ordinal);

        var disposeBody = ExtractMethodBody(code, "DisposeExternalOpenBridge");
        Assert.Contains("_vm.ExternalLaunchWakeRequested -= OnExternalLaunchWakeRequested;", disposeBody, StringComparison.Ordinal);

        var wakeBody = ExtractMethodBody(code, "OnExternalLaunchWakeRequested");
        Assert.Contains("ExternalLaunchWakeAction.RestoreMainWindow", wakeBody, StringComparison.Ordinal);
        Assert.Contains("RestoreFromTray();", wakeBody, StringComparison.Ordinal);
        Assert.Contains("ExternalLaunchWakeAction.KeepMiniPlayer", wakeBody, StringComparison.Ordinal);

        var keepMiniIdx = wakeBody.IndexOf("case ExternalLaunchWakeAction.KeepMiniPlayer:", StringComparison.Ordinal);
        Assert.True(keepMiniIdx >= 0, "Expected explicit KeepMiniPlayer case in OnExternalLaunchWakeRequested.");
        var keepMiniSlice = wakeBody[keepMiniIdx..];
        var nextBreakIdx = keepMiniSlice.IndexOf("break;", StringComparison.Ordinal);
        Assert.True(nextBreakIdx > 0, "KeepMiniPlayer branch must terminate with break.");
        Assert.DoesNotContain("RestoreFromTray", keepMiniSlice[..nextBreakIdx], StringComparison.Ordinal);

        var mainCode = ReadRepoText("Views/MainWindow.xaml.cs");
        var loadedBody = ExtractMethodBody(mainCode, "MainWindow_Loaded");
        var guardIdx = loadedBody.IndexOf("if (restoreWarning is not null)", StringComparison.Ordinal);
        var dialogIdx = loadedBody.IndexOf("ConfirmDialog.ShowInfo(this, \"恢复播放位置\", restoreWarning);", StringComparison.Ordinal);
        Assert.True(
            guardIdx >= 0 && dialogIdx > guardIdx,
            "MainWindow_Loaded must suppress ConfirmDialog.ShowInfo when restoreWarning is null.");
    }

    [Fact]
    public void MainWindowMotionPartial_AnimatesLibrarySwitchAndPlaylistSwitchAfterInitialization()
    {
        var partialPath = ResolveRepoFile("Views/MainWindow.Motion.cs");
        Assert.True(File.Exists(partialPath), $"Expected file to exist: {partialPath}");

        var code = File.ReadAllText(partialPath);
        Assert.True(ViewsNamespaceDeclRegex.IsMatch(code), "MainWindow.Motion.cs must declare 'namespace DPlayer.Views;'.");
        Assert.Contains("using DPlayer.Views.Animation;", code, StringComparison.Ordinal);
        Assert.Contains("public partial class MainWindow", code, StringComparison.Ordinal);

        var initBody = ExtractMethodBody(code, "InitializeMainContentMotion");
        Assert.Contains("_vm.PropertyChanged +=", initBody, StringComparison.Ordinal);
        Assert.Contains("_vm.Playlists.PropertyChanged +=", initBody, StringComparison.Ordinal);

        var disposeBody = ExtractMethodBody(code, "DisposeMainContentMotion");
        Assert.Contains("_vm.PropertyChanged -=", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_vm.Playlists.PropertyChanged -=", disposeBody, StringComparison.Ordinal);

        var vmChangedBody = ExtractMethodBody(code, "OnMainContentMotionViewModelPropertyChanged");
        Assert.Contains("nameof(MainViewModel.IsLibraryViewActive)", vmChangedBody, StringComparison.Ordinal);
        Assert.Contains("_vm.IsInitialized", vmChangedBody, StringComparison.Ordinal);
        Assert.Contains("LibraryPanel", vmChangedBody, StringComparison.Ordinal);
        Assert.Contains("PlaylistPanel", vmChangedBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.PlayEntrance(", vmChangedBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.PageEntranceDuration", vmChangedBody, StringComparison.Ordinal);

        var playlistsChangedBody = ExtractMethodBody(code, "OnMainContentMotionPlaylistsPropertyChanged");
        Assert.Contains("nameof(PlaylistsViewModel.ViewedPlaylist)", playlistsChangedBody, StringComparison.Ordinal);
        Assert.Contains("_vm.IsInitialized", playlistsChangedBody, StringComparison.Ordinal);
        Assert.Contains("_vm.IsLibraryViewActive", playlistsChangedBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.PlayEntrance(", playlistsChangedBody, StringComparison.Ordinal);
        Assert.Contains("PlaylistPanel", playlistsChangedBody, StringComparison.Ordinal);
        Assert.Contains("0.35", code, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindowCodeBehind_StaysWithin575Loc_WiresPhase49PartialsAndPreservesShortcutSliceOrder()
    {
        var mainPath = ResolveRepoFile("Views/MainWindow.xaml.cs");
        var lines = File.ReadAllLines(mainPath);
        Assert.True(
            lines.Length <= 575,
            $"Views/MainWindow.xaml.cs must stay <= 575 LOC (actual: {lines.Length}).");

        var code = string.Join('\n', lines);

        Assert.Contains("SingleInstancePipeServer? ipcServer = null", code, StringComparison.Ordinal);

        var ctorBody = ExtractSlice(code, "public MainWindow(", "private void OnMainViewModelPropertyChanged(");
        var initLocateIdx = ctorBody.IndexOf("InitializeLocateBridge();", StringComparison.Ordinal);
        var initExternalIdx = ctorBody.IndexOf("InitializeExternalOpenBridge(ipcServer);", StringComparison.Ordinal);
        var initMotionIdx = ctorBody.IndexOf("InitializeMainContentMotion();", StringComparison.Ordinal);
        var loadedIdx = ctorBody.IndexOf("Loaded += MainWindow_Loaded;", StringComparison.Ordinal);
        Assert.True(
            initLocateIdx >= 0
            && initExternalIdx > initLocateIdx
            && initMotionIdx > initExternalIdx
            && loadedIdx > initMotionIdx,
            "MainWindow constructor must wire InitializeExternalOpenBridge(ipcServer) and InitializeMainContentMotion() after InitializeLocateBridge() and before Loaded += MainWindow_Loaded.");

        var closingBody = ExtractSlice(code, "private async void Window_Closing(", "private Rect? ResolveBoundsToPersist()");
        var hideReturnIdx = closingBody.IndexOf("Hide();\n            return;", StringComparison.Ordinal);
        var disposeLocateIdx = closingBody.IndexOf("DisposeLocateBridge();", StringComparison.Ordinal);
        var disposeExternalIdx = closingBody.IndexOf("DisposeExternalOpenBridge();", StringComparison.Ordinal);
        var disposeMotionIdx = closingBody.IndexOf("DisposeMainContentMotion();", StringComparison.Ordinal);
        var cleanupIdx = closingBody.IndexOf("await _vm.CleanupAsync();", StringComparison.Ordinal);
        Assert.True(
            hideReturnIdx >= 0
            && disposeLocateIdx > hideReturnIdx
            && disposeExternalIdx > disposeLocateIdx
            && disposeMotionIdx > disposeExternalIdx
            && cleanupIdx > disposeMotionIdx,
            "Window_Closing must dispose external-open and motion bridges strictly after CloseToTray early return and DisposeLocateBridge(), and before CleanupAsync().");

        var keyDownIdx = code.IndexOf("private void MainWindow_PreviewKeyDown(", StringComparison.Ordinal);
        var mapKeyIdx = code.IndexOf("private static ShortcutKey MapKey(", StringComparison.Ordinal);
        var dispatchIdx = code.IndexOf("private void DispatchShortcut(", StringComparison.Ordinal);
        var settingsIdx = code.IndexOf("private void OpenSettingsDialog()", StringComparison.Ordinal);
        Assert.True(
            keyDownIdx >= 0 && mapKeyIdx > keyDownIdx && dispatchIdx > mapKeyIdx && settingsIdx > dispatchIdx,
            "MainWindow.xaml.cs must preserve MainWindow_PreviewKeyDown -> MapKey -> DispatchShortcut -> OpenSettingsDialog slice ordering.");
    }

    private static string ExtractMethodBody(string source, string methodName)
    {
        var declMatch = Regex.Match(
            source,
            $@"\b(?:private|internal|public|protected)\s+(?:static\s+)?(?:async\s+)?(?:override\s+)?[A-Za-z0-9_<>,\?\.\[\]]+\s+{Regex.Escape(methodName)}\s*\(");
        Assert.True(declMatch.Success, $"Expected method declaration '{methodName}'.");
        var openBraceIdx = source.IndexOf('{', declMatch.Index + declMatch.Length);
        Assert.True(openBraceIdx >= 0, $"Expected opening brace for method '{methodName}'.");
        return ExtractBalancedBlock(source, openBraceIdx);
    }

    private static string ExtractSlice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Start marker not found: {startMarker}");
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"End marker not found after '{startMarker}': {endMarker}");
        return source[start..end];
    }

    private static string ExtractBalancedBlock(string source, int openBraceIndex)
    {
        Assert.True(openBraceIndex >= 0 && openBraceIndex < source.Length && source[openBraceIndex] == '{',
            "Expected valid opening brace index.");

        int depth = 0;
        for (int i = openBraceIndex; i < source.Length; i++)
        {
            if (source[i] == '{')
            {
                depth++;
            }
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                    return source[openBraceIndex..(i + 1)];
            }
        }

        throw new InvalidOperationException("Unbalanced braces while extracting code block.");
    }

    private static string ReadRepoText(string relativePath)
    {
        var fullPath = ResolveRepoFile(relativePath);
        Assert.True(File.Exists(fullPath), $"Expected source file does not exist: {relativePath}");
        return File.ReadAllText(fullPath);
    }

    private static string ResolveRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "D-player.slnf")))
                return Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing D-player.slnf starting from {AppContext.BaseDirectory}");
    }
}
