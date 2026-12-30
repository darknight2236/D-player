using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using DPlayer.Configuration;
using DPlayer.Models;
using Microsoft.Win32;

namespace DPlayer.Views;

/// <summary>
/// WPF 桌面壳 Windows Shell 身份注册（纯 P/Invoke + 手写 COM 接口，零第三方依赖）：
/// 在创建窗口与 SMTC 会话前绑定显式 AUMID（DPlayer.Desktop），并幂等维护当前用户的
/// HKCU AppUserModelId 显示名与开始菜单 D-player.lnk 快捷方式，确保 Windows 11 媒体卡片
/// 正确显示应用名称与图标而非“未知应用”。
/// </summary>
internal static class WindowsShellIdentity
{
    private const uint StgmRead = 0x00000000;
    private const ushort VtLpwstr = 31;
    private const uint ShcneCreate = 0x00000002;
    private const uint ShcneUpdateItem = 0x00002000;
    private const uint ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;
    private const uint ShcnfPathW = 0x0005;
    private const int MaxPathBuffer = 1024;

    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly PropertyKey PkeyAppUserModelId = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

    internal static void EnsureProcessAndShellRegistration()
    {
        var aumid = ShellIdentitySpec.AppUserModelId;
        var displayName = ShellIdentitySpec.DisplayName;

        var hr = SetCurrentProcessExplicitAppUserModelID(aumid);
        if (hr != 0)
            Trace.TraceWarning($"[ShellIdentity] SetCurrentProcessExplicitAppUserModelID failed (HR=0x{hr:X8}).");

        if (ShellIdentitySpec.IsRegistrationSkipped(Environment.GetEnvironmentVariable(ShellIdentitySpec.SkipRegistrationEnvVar)))
            return;

        var exePath = Environment.ProcessPath;
        if (!ShellIdentitySpec.IsRegisterableExecutable(exePath))
            return;

        EnsureRegistryDisplayName(aumid, displayName);
        EnsureStartMenuShortcut(exePath!, aumid, displayName);
        EnsureOpenWithRegistration(exePath!);
    }

    private static void EnsureRegistryDisplayName(string aumid, string displayName)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{aumid}");
            var existing = key?.GetValue("DisplayName") as string;
            if (key is not null && !string.Equals(existing, displayName, StringComparison.Ordinal))
                key.SetValue("DisplayName", displayName, RegistryValueKind.String);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ShellIdentity] Failed to update HKCU AppUserModelId entry: {ex.Message}");
        }
    }

    private static void EnsureOpenWithRegistration(string exePath)
    {
        try
        {
            var changed = false;
            var defaultIcon = ShellIdentitySpec.FormatDefaultIcon(exePath);
            var openCommand = ShellIdentitySpec.FormatOpenCommand(exePath);

            EnsureProgId(
                ShellIdentitySpec.AudioProgId,
                ShellIdentitySpec.AudioFriendlyTypeName,
                defaultIcon,
                openCommand,
                ref changed);

            EnsureProgId(
                ShellIdentitySpec.PlaylistProgId,
                ShellIdentitySpec.PlaylistFriendlyTypeName,
                defaultIcon,
                openCommand,
                ref changed);

            EnsureApplicationRegistration(defaultIcon, openCommand, ref changed);

            foreach (var ext in AudioConstants.AllOpenWithExtensions)
            {
                var progId = ShellIdentitySpec.GetOpenWithProgId(ext);
                if (string.IsNullOrEmpty(progId))
                    continue;

                using var openWithKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids");
                if (openWithKey is not null)
                    EnsureRegistryStringValue(openWithKey, progId, string.Empty, ref changed);
            }

            if (changed)
                SHChangeNotify(ShcneAssocChanged, ShcnfIdList, nint.Zero, nint.Zero);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ShellIdentity] Failed to update HKCU OpenWith registration: {ex.Message}");
        }
    }

    private static void EnsureProgId(
        string progId,
        string friendlyTypeName,
        string defaultIcon,
        string openCommand,
        ref bool changed)
    {
        var rootPath = $@"Software\Classes\{progId}";
        using (var progKey = Registry.CurrentUser.CreateSubKey(rootPath))
        {
            if (progKey is not null)
            {
                EnsureRegistryStringValue(progKey, null, friendlyTypeName, ref changed);
                EnsureRegistryStringValue(progKey, "FriendlyAppName", ShellIdentitySpec.DisplayName, ref changed);
            }
        }

        using (var iconKey = Registry.CurrentUser.CreateSubKey($@"{rootPath}\DefaultIcon"))
        {
            if (iconKey is not null)
                EnsureRegistryStringValue(iconKey, null, defaultIcon, ref changed);
        }

        using (var cmdKey = Registry.CurrentUser.CreateSubKey($@"{rootPath}\shell\open\command"))
        {
            if (cmdKey is not null)
                EnsureRegistryStringValue(cmdKey, null, openCommand, ref changed);
        }
    }

    private static void EnsureApplicationRegistration(string defaultIcon, string openCommand, ref bool changed)
    {
        const string appRootPath = @"Software\Classes\Applications\D-player.exe";
        using (var appKey = Registry.CurrentUser.CreateSubKey(appRootPath))
        {
            if (appKey is not null)
                EnsureRegistryStringValue(appKey, "FriendlyAppName", ShellIdentitySpec.DisplayName, ref changed);
        }

        using (var appIconKey = Registry.CurrentUser.CreateSubKey($@"{appRootPath}\DefaultIcon"))
        {
            if (appIconKey is not null)
                EnsureRegistryStringValue(appIconKey, null, defaultIcon, ref changed);
        }

        using (var appCmdKey = Registry.CurrentUser.CreateSubKey($@"{appRootPath}\shell\open\command"))
        {
            if (appCmdKey is not null)
                EnsureRegistryStringValue(appCmdKey, null, openCommand, ref changed);
        }

        using (var supportedTypesKey = Registry.CurrentUser.CreateSubKey($@"{appRootPath}\SupportedTypes"))
        {
            if (supportedTypesKey is not null)
            {
                foreach (var ext in AudioConstants.AllOpenWithExtensions)
                    EnsureRegistryStringValue(supportedTypesKey, ext, string.Empty, ref changed);
            }
        }
    }

    private static void EnsureRegistryStringValue(RegistryKey key, string? name, string expected, ref bool changed)
    {
        var existing = key.GetValue(name) as string;
        if (existing is not null && string.Equals(existing, expected, StringComparison.Ordinal))
            return;

        key.SetValue(name, expected, RegistryValueKind.String);
        changed = true;
    }

    private static void EnsureStartMenuShortcut(string exePath, string aumid, string displayName)
    {
        try
        {
            var programsDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            if (string.IsNullOrWhiteSpace(programsDir))
                return;

            Directory.CreateDirectory(programsDir);
            var shortcutPath = Path.Combine(programsDir, ShellIdentitySpec.ShortcutFileName);
            var existed = File.Exists(shortcutPath);

            if (existed)
            {
                var current = ReadShortcutInfo(shortcutPath);
                if (!ShellIdentitySpec.NeedsShortcutUpdate(
                        shortcutExists: true,
                        existingTargetPath: current.TargetPath,
                        existingIconPath: current.IconPath,
                        existingIconIndex: current.IconIndex,
                        existingAumid: current.Aumid,
                        expectedExePath: exePath,
                        expectedAumid: aumid))
                {
                    return;
                }
            }

            WriteShortcut(shortcutPath, exePath, aumid, displayName);
            SHChangeNotify(existed ? ShcneUpdateItem : ShcneCreate, ShcnfPathW, shortcutPath, nint.Zero);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ShellIdentity] Failed to ensure Start Menu shortcut: {ex.Message}");
        }
    }

    private static (string? TargetPath, string? IconPath, int IconIndex, string? Aumid) ReadShortcutInfo(string shortcutPath)
    {
        var linkObj = CreateShellLink();
        if (linkObj is null)
            return (null, null, -1, null);

        try
        {
            var persistFile = (IPersistFile)linkObj;
            var loadHr = persistFile.Load(shortcutPath, StgmRead);
            if (loadHr != 0)
                return (null, null, -1, null);

            var shellLink = (IShellLinkW)linkObj;
            var targetBuf = new StringBuilder(MaxPathBuffer);
            var targetHr = shellLink.GetPath(targetBuf, targetBuf.Capacity, nint.Zero, 0);
            var targetPath = targetHr == 0 ? targetBuf.ToString() : null;

            var iconBuf = new StringBuilder(MaxPathBuffer);
            var iconHr = shellLink.GetIconLocation(iconBuf, iconBuf.Capacity, out var iconIndex);
            var iconPath = iconHr == 0 ? iconBuf.ToString() : null;
            if (iconHr != 0)
                iconIndex = -1;

            string? aumid = null;
            var propStore = (IPropertyStore)linkObj;
            var key = PkeyAppUserModelId;
            var propVar = default(PropVariant);
            try
            {
                if (propStore.GetValue(ref key, out propVar) == 0 && propVar.vt == VtLpwstr && propVar.ptr != nint.Zero)
                    aumid = Marshal.PtrToStringUni(propVar.ptr);
            }
            finally
            {
                _ = PropVariantClear(ref propVar);
            }

            return (targetPath, iconPath, iconIndex, aumid);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ShellIdentity] Failed to read existing shortcut '{shortcutPath}': {ex.Message}");
            return (null, null, -1, null);
        }
        finally
        {
            Marshal.FinalReleaseComObject(linkObj);
        }
    }

    private static void WriteShortcut(string shortcutPath, string exePath, string aumid, string displayName)
    {
        var linkObj = CreateShellLink()
            ?? throw new InvalidOperationException("Failed to create CLSID_ShellLink COM instance.");

        try
        {
            var shellLink = (IShellLinkW)linkObj;
            Marshal.ThrowExceptionForHR(shellLink.SetPath(exePath));
            Marshal.ThrowExceptionForHR(shellLink.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? string.Empty));
            Marshal.ThrowExceptionForHR(shellLink.SetDescription(displayName));
            Marshal.ThrowExceptionForHR(shellLink.SetIconLocation(exePath, 0));

            var propStore = (IPropertyStore)linkObj;
            var key = PkeyAppUserModelId;
            var propVar = new PropVariant
            {
                vt = VtLpwstr,
                ptr = Marshal.StringToCoTaskMemUni(aumid),
            };
            try
            {
                Marshal.ThrowExceptionForHR(propStore.SetValue(ref key, ref propVar));
                Marshal.ThrowExceptionForHR(propStore.Commit());
            }
            finally
            {
                _ = PropVariantClear(ref propVar);
            }

            var persistFile = (IPersistFile)linkObj;
            Marshal.ThrowExceptionForHR(persistFile.Save(shortcutPath, fRemember: true));
        }
        finally
        {
            Marshal.FinalReleaseComObject(linkObj);
        }
    }

    private static object? CreateShellLink()
    {
        var type = Type.GetTypeFromCLSID(ClsidShellLink);
        return type is null ? null : Activator.CreateInstance(type);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public nint ptr;
        public nint ptr2;
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, nint pfd, uint fFlags);
        [PreserveSig] int GetIDList(out nint ppidl);
        [PreserveSig] int SetIDList(nint pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        [PreserveSig] int GetHotkey(out ushort pwHotkey);
        [PreserveSig] int SetHotkey(ushort wHotkey);
        [PreserveSig] int GetShowCmd(out int piShowCmd);
        [PreserveSig] int SetShowCmd(int iShowCmd);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        [PreserveSig] int Resolve(nint hwnd, uint fFlags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        [PreserveSig] int GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        [PreserveSig] int Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        [PreserveSig] int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        [PreserveSig] int GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant pv);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string appId);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, string dwItem1, nint dwItem2);

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, nint dwItem1, nint dwItem2);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);
}
