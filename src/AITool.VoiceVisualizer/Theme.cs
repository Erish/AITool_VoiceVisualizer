using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AITool.VoiceVisualizer;

/// <summary>
/// Fluent theme tokens, resolved from WinUI theme resources instead of
/// hardcoded colors (ui-ux-pro-max WinUI guidance: "Use WinUI theme
/// resources", "Support light and dark themes"). Brushes are re-resolved
/// on every theme change by the callers' ApplyTheme paths, so the system
/// light/dark setting is followed live. Fallbacks keep the translucent
/// card look over the acrylic backdrop if a key is unavailable.
/// </summary>
internal static class FluentTheme
{
    public static Brush ResourceBrush(string key, Color fallback)
    {
        try
        {
            ResourceDictionary resources = Application.Current.Resources;
            if (resources.ContainsKey(key) && resources[key] is Brush brush)
                return brush;
        }
        catch
        {
            // Fall through to the fallback color.
        }
        return new SolidColorBrush(fallback);
    }

    public static Brush CardBackground(bool isDark) => ResourceBrush(
        "CardBackgroundFillColorDefaultBrush",
        isDark ? Color.FromArgb(150, 44, 44, 44)
               : Color.FromArgb(170, 255, 255, 255));

    public static Brush CardStroke(bool isDark) => ResourceBrush(
        "CardStrokeColorDefaultBrush",
        isDark ? Color.FromArgb(40, 255, 255, 255)
               : Color.FromArgb(35, 0, 0, 0));

    public static Brush PrimaryText(bool isDark) => ResourceBrush(
        "TextFillColorPrimaryBrush",
        isDark ? Colors.White : Color.FromArgb(255, 27, 27, 27));

    public static Brush SecondaryText(bool isDark) => ResourceBrush(
        "TextFillColorSecondaryBrush",
        isDark ? Color.FromArgb(255, 197, 197, 197)
               : Color.FromArgb(255, 93, 93, 93));

    public static Brush AccentText(bool isDark) => ResourceBrush(
        "AccentTextFillColorPrimaryBrush",
        isDark ? Color.FromArgb(255, 76, 194, 255)
               : Color.FromArgb(255, 0, 103, 192));

    /// <summary>The built-in accent button style for primary actions.</summary>
    public static Style? AccentButtonStyle
    {
        get
        {
            try
            {
                ResourceDictionary resources = Application.Current.Resources;
                if (resources.ContainsKey("AccentButtonStyle") &&
                    resources["AccentButtonStyle"] is Style style)
                    return style;
            }
            catch
            {
                // No accent style available; default button styling applies.
            }
            return null;
        }
    }

    /// <summary>Tabular numeric font for readouts and the log.</summary>
    public static FontFamily NumericFont { get; } =
        new("Cascadia Mono, Consolas, Yu Gothic UI");
}
