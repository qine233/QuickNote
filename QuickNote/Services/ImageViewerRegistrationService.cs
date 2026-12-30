using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace QuickNote.Services;

/// <summary>
/// Registers QuickNote's lightweight image viewer under HKCU (no administrator
/// privileges required) so Windows Explorer shows "用 QuickNote 看图" in the
/// right-click menu, "打开方式", and Windows "默认应用" for PNG/JPG/WebP/GIF/BMP/TIF/ICO.
/// </summary>
public static class ImageViewerRegistrationService
{
    private const string ProgId = "QuickNote.Image";
    private const string CapabilitiesPath = @"Software\QuickNote\Capabilities";
    private const string RegisteredAppsPath = @"Software\RegisteredApplications";
    private const string AppClassesPath = @"Software\Classes\Applications\QuickNote.exe";

    public static bool IsRegistered()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command", false);
            var cmd = key?.GetValue(null) as string;
            return !string.IsNullOrWhiteSpace(cmd);
        }
        catch
        {
            return false;
        }
    }

    public static bool TrySetRegistered(bool enabled, out string error)
    {
        error = string.Empty;
        if (!OperatingSystem.IsWindows())
            return true;

        try
        {
            if (!enabled)
            {
                UnregisterCore();
                NotifyShell();
                return true;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) ||
                string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                error = "调试模式（dotnet）下无法注册看图组件，请使用发布后的 QuickNote.exe 开启。";
                return false;
            }

            RegisterCore(exe);
            NotifyShell();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void RegisterCore(string exePath)
    {
        var openCommand = $"\"{exePath}\" --view \"%1\"";

        // 1. ProgID: QuickNote.Image
        using (var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            progKey.SetValue(null, "QuickNote 图片");
            progKey.SetValue("FriendlyTypeName", "QuickNote 图片");
        }
        using (var iconKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}\DefaultIcon"))
        {
            iconKey.SetValue(null, $"\"{exePath}\",0");
        }
        using (var cmdKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}\shell\open\command"))
        {
            cmdKey.SetValue(null, openCommand);
        }

        // 2. Applications\QuickNote.exe (for Explorer "打开方式")
        using (var appKey = Registry.CurrentUser.CreateSubKey(AppClassesPath))
        {
            appKey.SetValue("FriendlyAppName", "QuickNote 看图");
        }
        using (var appCmd = Registry.CurrentUser.CreateSubKey($@"{AppClassesPath}\shell\open\command"))
        {
            appCmd.SetValue(null, openCommand);
        }
        using (var supported = Registry.CurrentUser.CreateSubKey($@"{AppClassesPath}\SupportedTypes"))
        {
            foreach (var ext in FastImageDecoder.SupportedExtensions)
                supported.SetValue(ext, "");
        }

        // 3. Capabilities + RegisteredApplications (for Windows Settings -> Default Apps)
        using (var capKey = Registry.CurrentUser.CreateSubKey(CapabilitiesPath))
        {
            capKey.SetValue("ApplicationName", "QuickNote 看图");
            capKey.SetValue("ApplicationDescription", "QuickNote 轻量级高速图片查看器，支持 PNG、JPG、WebP、GIF、BMP 等格式。");
        }
        using (var assocKey = Registry.CurrentUser.CreateSubKey($@"{CapabilitiesPath}\FileAssociations"))
        {
            foreach (var ext in FastImageDecoder.SupportedExtensions)
                assocKey.SetValue(ext, ProgId);
        }
        using (var regApps = Registry.CurrentUser.CreateSubKey(RegisteredAppsPath))
        {
            regApps.SetValue("QuickNote", CapabilitiesPath);
        }

        // 4. Per-extension OpenWithProgids + Explorer right-click menu "用 QuickNote 看图"
        foreach (var ext in FastImageDecoder.SupportedExtensions)
        {
            using (var owKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids"))
            {
                owKey.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.Binary);
            }

            using (var menuKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\SystemFileAssociations\{ext}\shell\QuickNoteView"))
            {
                menuKey.SetValue(null, "用 QuickNote 看图");
                menuKey.SetValue("Icon", $"\"{exePath}\",0");
            }
            using (var menuCmd = Registry.CurrentUser.CreateSubKey($@"Software\Classes\SystemFileAssociations\{ext}\shell\QuickNoteView\command"))
            {
                menuCmd.SetValue(null, openCommand);
            }
        }
    }

    private static void UnregisterCore()
    {
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProgId}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(AppClassesPath, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\QuickNote", throwOnMissingSubKey: false);

        using (var regApps = Registry.CurrentUser.OpenSubKey(RegisteredAppsPath, writable: true))
        {
            regApps?.DeleteValue("QuickNote", throwOnMissingValue: false);
        }

        foreach (var ext in FastImageDecoder.SupportedExtensions)
        {
            using (var owKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids", writable: true))
            {
                owKey?.DeleteValue(ProgId, throwOnMissingValue: false);
            }

            Registry.CurrentUser.DeleteSubKeyTree(
                $@"Software\Classes\SystemFileAssociations\{ext}\shell\QuickNoteView",
                throwOnMissingSubKey: false);
        }
    }

    private static void NotifyShell()
    {
        try
        {
            SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
