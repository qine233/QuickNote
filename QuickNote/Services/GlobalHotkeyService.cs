using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace QuickNote.Services;

/// <summary>
/// Registers a single system-wide Win32 hotkey (e.g. <c>Alt+Q</c>) on a WPF
/// window handle and raises <see cref="Pressed"/> when triggered.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x514E; // "QN"

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _registered;

    public event EventHandler? Pressed;

    public void Attach(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        _hwnd = handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);
    }

    /// <summary>
    /// Registers <paramref name="hotkeyText"/> (empty disables the hotkey).
    /// Returns false with a human-readable <paramref name="error"/> when
    /// parsing fails or another program already owns the shortcut.
    /// </summary>
    public bool Apply(string? hotkeyText, out string error)
    {
        error = string.Empty;
        Unregister();

        if (string.IsNullOrWhiteSpace(hotkeyText))
            return true;

        if (!TryParseHotkey(hotkeyText, out var modifiers, out var vk, out _))
        {
            error = $"无法识别快捷键「{hotkeyText}」，请使用例如 Alt+Q、Ctrl+Shift+V 的格式。";
            return false;
        }

        if (_hwnd == IntPtr.Zero)
            return false;

        if (!RegisterHotKey(_hwnd, HotkeyId, modifiers | ModNoRepeat, vk))
        {
            error = $"快捷键「{hotkeyText}」已被其他程序占用，请在设置中更换。";
            return false;
        }

        _registered = true;
        return true;
    }

    public void Unregister()
    {
        if (_registered && _hwnd != IntPtr.Zero)
            UnregisterHotKey(_hwnd, HotkeyId);
        _registered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            Pressed?.Invoke(this, EventArgs.Empty);
            handled = true;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Parses a human-readable hotkey string such as <c>Alt+Q</c>,
    /// <c>Ctrl+Shift+Space</c>, or <c>Ctrl+Alt+F2</c> into Win32 modifiers and
    /// virtual-key code. Kept free of HWND calls so it can be unit-tested.
    /// </summary>
    public static bool TryParseHotkey(string? text, out uint modifiers, out uint virtualKey, out string normalized)
    {
        modifiers = 0;
        virtualKey = 0;
        normalized = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
            return false;

        var modNames = new List<string>();
        string? keyName = null;

        for (var i = 0; i < parts.Length; i++)
        {
            var token = parts[i];
            if (i < parts.Length - 1)
            {
                if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("Control", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModControl;
                    if (!modNames.Contains("Ctrl")) modNames.Add("Ctrl");
                }
                else if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModAlt;
                    if (!modNames.Contains("Alt")) modNames.Add("Alt");
                }
                else if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModShift;
                    if (!modNames.Contains("Shift")) modNames.Add("Shift");
                }
                else if (token.Equals("Win", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= ModWin;
                    if (!modNames.Contains("Win")) modNames.Add("Win");
                }
                else
                {
                    return false;
                }
            }
            else
            {
                if (!TryParseVirtualKey(token, out virtualKey, out keyName))
                    return false;
            }
        }

        if (modifiers == 0 || virtualKey == 0 || string.IsNullOrEmpty(keyName))
            return false;

        normalized = string.Join("+", modNames) + "+" + keyName;
        return true;
    }

    private static bool TryParseVirtualKey(string token, out uint vk, out string canonical)
    {
        vk = 0;
        canonical = string.Empty;

        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = ch;
                canonical = ch.ToString();
                return true;
            }
        }

        if (token.StartsWith("F", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(token[1..], out var fn) && fn is >= 1 and <= 12)
        {
            vk = (uint)(0x70 + (fn - 1)); // VK_F1..VK_F12
            canonical = $"F{fn}";
            return true;
        }

        if (token.Equals("Space", StringComparison.OrdinalIgnoreCase))
        {
            vk = 0x20;
            canonical = "Space";
            return true;
        }

        if (token.Equals("`", StringComparison.Ordinal) || token.Equals("Oem3", StringComparison.OrdinalIgnoreCase))
        {
            vk = 0xC0;
            canonical = "`";
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        Unregister();
        _source?.RemoveHook(WndProc);
        _source = null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
