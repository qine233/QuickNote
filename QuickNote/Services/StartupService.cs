using System.IO;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace QuickNote.Services;

/// <summary>
/// Manages launching QuickNote automatically when the current Windows user
/// signs in, using <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>
/// with the <c>--tray</c> flag so it starts silently in the system tray.
/// </summary>
public static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "QuickNote";

    public static bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static bool TrySetEnabled(bool enabled, out string error)
    {
        error = string.Empty;
        if (!OperatingSystem.IsWindows())
            return true;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

            if (key == null)
            {
                error = "无法打开当前用户的启动项注册表键。";
                return false;
            }

            if (!enabled)
            {
                if (key.GetValue(ValueName) != null)
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                return true;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) ||
                string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                error = "调试运行模式（dotnet）下无法注册开机自启，请使用发布后的 QuickNote.exe 开启。";
                return false;
            }

            key.SetValue(ValueName, $"\"{exe}\" --tray", RegistryValueKind.String);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
