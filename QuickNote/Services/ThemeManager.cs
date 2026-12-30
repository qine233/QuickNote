using System.Windows;
using System.Windows.Media;

namespace QuickNote.Services;

/// <summary>
/// Applies Light/Dark color palettes and list readability density
/// (Compact / Standard / Comfortable) to <see cref="Application.Resources"/>
/// live without restarting the app.
/// </summary>
public static class ThemeManager
{
    public static void Apply(AppSettings settings) =>
        Apply(settings.ThemeMode, settings.DensityMode);

    public static void Apply(string? themeMode, string? densityMode)
    {
        var resources = Application.Current?.Resources;
        if (resources == null)
            return;

        var dark = string.Equals(themeMode, "Dark", StringComparison.OrdinalIgnoreCase);

        if (dark)
        {
            SetBrush(resources, "PrimaryBrush", "#0A84FF");
            SetBrush(resources, "PrimaryDarkBrush", "#0070E0");
            SetBrush(resources, "PrimaryLightBrush", "#1A324D");
            SetBrush(resources, "AccentBrush", "#FF9F0A");
            SetBrush(resources, "DangerBrush", "#FF453A");

            SetBrush(resources, "BgMainBrush", "#1C1C1E");
            SetBrush(resources, "BgSidebarBrush", "#1C1C1E");
            SetBrush(resources, "BgCardBrush", "#2C2C2E");
            SetBrush(resources, "BgInputBrush", "#3A3A3C");
            SetBrush(resources, "BgInputHoverBrush", "#48484A");
            SetBrush(resources, "BgHoverBrush", "#3A3A3C");
            SetBrush(resources, "BgSelectedBrush", "#1E3A5F");
            SetBrush(resources, "BgSegmentActiveBrush", "#48484A");

            SetBrush(resources, "TextPrimaryBrush", "#F2F2F7");
            SetBrush(resources, "TextSecondaryBrush", "#AEAEB2");
            SetBrush(resources, "TextHintBrush", "#8E8E93");
            SetBrush(resources, "TextOnPrimaryBrush", "#FFFFFF");

            SetBrush(resources, "BorderBrush", "#3F3F44");
            SetBrush(resources, "DividerBrush", "#3A3A3E");
            SetBrush(resources, "WindowBorderBrush", "#55FFFFFF");
            SetBrush(resources, "ScrollThumbBrush", "#5A5A5E");
            SetBrush(resources, "SearchHighlightBrush", "#7A5B00");
        }
        else
        {
            SetBrush(resources, "PrimaryBrush", "#007AFF");
            SetBrush(resources, "PrimaryDarkBrush", "#0066D6");
            SetBrush(resources, "PrimaryLightBrush", "#E8F2FF");
            SetBrush(resources, "AccentBrush", "#FF9500");
            SetBrush(resources, "DangerBrush", "#FF3B30");

            SetBrush(resources, "BgMainBrush", "#F2F2F7");
            SetBrush(resources, "BgSidebarBrush", "#F2F2F7");
            SetBrush(resources, "BgCardBrush", "#FFFFFF");
            SetBrush(resources, "BgInputBrush", "#E9E9EB");
            SetBrush(resources, "BgInputHoverBrush", "#DEDEE3");
            SetBrush(resources, "BgHoverBrush", "#F2F2F7");
            SetBrush(resources, "BgSelectedBrush", "#E5F0FF");
            SetBrush(resources, "BgSegmentActiveBrush", "#FFFFFF");

            SetBrush(resources, "TextPrimaryBrush", "#1C1C1E");
            SetBrush(resources, "TextSecondaryBrush", "#6C6C70");
            SetBrush(resources, "TextHintBrush", "#AEAEB2");
            SetBrush(resources, "TextOnPrimaryBrush", "#FFFFFF");

            SetBrush(resources, "BorderBrush", "#E5E5EA");
            SetBrush(resources, "DividerBrush", "#E5E5EA");
            SetBrush(resources, "WindowBorderBrush", "#22000000");
            SetBrush(resources, "ScrollThumbBrush", "#C7C7CC");
            SetBrush(resources, "SearchHighlightBrush", "#FFE08A");
        }

        switch ((densityMode ?? "Standard").Trim().ToLowerInvariant())
        {
            case "compact":
                resources["ListFontSize"] = 12.0;
                resources["ListRowPadding"] = new Thickness(6, 2, 14, 2);
                break;
            case "comfortable":
                resources["ListFontSize"] = 14.5;
                resources["ListRowPadding"] = new Thickness(6, 8, 14, 8);
                break;
            default:
                resources["ListFontSize"] = 13.0;
                resources["ListRowPadding"] = new Thickness(6, 4, 14, 4);
                break;
        }
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }
}
