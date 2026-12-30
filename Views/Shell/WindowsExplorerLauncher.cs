using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using DPlayer.Models;

namespace DPlayer.Views.Shell;

/// <summary>
/// Windows 资源管理器文件定位与多项目高亮选中启动器。
/// 优先通过 shell32 原生 PIDL 调用 <c>SHOpenFolderAndSelectItems</c>，失败时安全降级至 <c>explorer.exe</c> 命令行。
/// 置于独立 <c>DPlayer.Views.Shell</c> 叶子命名空间以保证 <c>M2 = 0</c> 零循环依赖。
/// </summary>
public static class WindowsExplorerLauncher
{
    public static bool TryExecute(ExplorerRevealPlan plan, out string? errorMessage)
    {
        if (plan is null)
        {
            errorMessage = "无法打开文件所在位置。";
            return false;
        }

        return plan.Kind switch
        {
            ExplorerRevealKind.SelectItemsInFolder => TrySelectItemsInFolder(plan, out errorMessage),
            ExplorerRevealKind.OpenFolder => TryOpenFolderWithExplorer(plan.FolderPath, plan.ErrorMessage, out errorMessage),
            ExplorerRevealKind.Unavailable => FailWithMessage(plan.ErrorMessage, out errorMessage),
            _ => FailWithMessage(plan.ErrorMessage, out errorMessage),
        };
    }

    private static bool TrySelectItemsInFolder(ExplorerRevealPlan plan, out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(plan.FolderPath))
            return FailWithMessage(plan.ErrorMessage ?? "目标文件夹路径为空。", out errorMessage);

        if (plan.SelectedItemPaths is not { Count: > 0 })
            return TryOpenFolderWithExplorer(plan.FolderPath, plan.ErrorMessage, out errorMessage);

        nint folderPidl = nint.Zero;
        var allocatedItemPidls = new List<nint>(plan.SelectedItemPaths.Count);
        var childPidls = new List<nint>(plan.SelectedItemPaths.Count);
        try
        {
            folderPidl = ILCreateFromPathW(plan.FolderPath);
            if (folderPidl != nint.Zero)
            {
                foreach (var itemPath in plan.SelectedItemPaths)
                {
                    if (string.IsNullOrWhiteSpace(itemPath))
                        continue;

                    nint fullItemPidl = ILCreateFromPathW(itemPath);
                    if (fullItemPidl == nint.Zero)
                        continue;

                    allocatedItemPidls.Add(fullItemPidl);
                    nint childPidl = ILFindLastID(fullItemPidl);
                    if (childPidl != nint.Zero)
                        childPidls.Add(childPidl);
                }

                if (childPidls.Count > 0)
                {
                    var apidl = childPidls.ToArray();
                    int hr = SHOpenFolderAndSelectItems(folderPidl, (uint)apidl.Length, apidl, 0u);
                    if (hr >= 0)
                    {
                        errorMessage = null;
                        return true;
                    }
                }
            }
        }
        catch
        {
            // 原生 Shell 调用异常时回退到 explorer.exe 命令行启动
        }
        finally
        {
            foreach (nint allocatedItemPidl in allocatedItemPidls)
            {
                if (allocatedItemPidl != nint.Zero)
                    ILFree(allocatedItemPidl);
            }

            if (folderPidl != nint.Zero)
                ILFree(folderPidl);
        }

        var firstExistingTarget = plan.SelectedItemPaths
            .FirstOrDefault(static p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)));
        if (!string.IsNullOrWhiteSpace(firstExistingTarget))
            return TryStartExplorerProcess($"/select,\"{firstExistingTarget}\"", out errorMessage);

        return TryOpenFolderWithExplorer(plan.FolderPath, plan.ErrorMessage, out errorMessage);
    }

    private static bool TryOpenFolderWithExplorer(
        string? folderPath,
        string? fallbackErrorMessage,
        out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return FailWithMessage(fallbackErrorMessage ?? "目标文件夹不存在。", out errorMessage);

        try
        {
            var shellOpenInfo = new ProcessStartInfo
            {
                FileName = folderPath,
                UseShellExecute = true,
            };
            using var _ = Process.Start(shellOpenInfo);
            errorMessage = null;
            return true;
        }
        catch
        {
            return TryStartExplorerProcess($"\"{folderPath}\"", out errorMessage);
        }
    }

    private static bool TryStartExplorerProcess(string arguments, out string? errorMessage)
    {
        try
        {
            var startInfo = new ProcessStartInfo("explorer.exe")
            {
                Arguments = arguments,
                UseShellExecute = true,
            };
            using var _ = Process.Start(startInfo);
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"无法启动资源管理器：{ex.Message}";
            return false;
        }
    }

    private static bool FailWithMessage(string? message, out string? errorMessage)
    {
        errorMessage = string.IsNullOrWhiteSpace(message) ? "无法打开文件所在位置。" : message;
        return false;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint ILCreateFromPathW(string pszPath);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern nint ILFindLastID(nint pidl);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(
        nint pidlFolder,
        uint cidl,
        [In, MarshalAs(UnmanagedType.LPArray)] nint[]? apidl,
        uint dwFlags);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void ILFree(nint pidl);
}
