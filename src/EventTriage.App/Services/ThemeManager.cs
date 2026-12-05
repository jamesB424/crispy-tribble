using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace EventTriage.App.Services;

/// <summary>Swaps the palette dictionary and darkens the native title bar.</summary>
public static class ThemeManager
{
    // Absolute pack URIs so this also works when the app assembly is hosted by something else (e.g. UI smoke tests).
    private static readonly Uri LightUri = new("pack://application:,,,/EventTriage;component/Themes/Light.xaml", UriKind.Absolute);
    private static readonly Uri DarkUri = new("pack://application:,,,/EventTriage;component/Themes/Dark.xaml", UriKind.Absolute);

    public static bool IsDark { get; private set; }

    public static bool IsHighContrast { get; private set; }

    /// <summary>
    /// Light, dark or high contrast. High contrast is used when asked for, or when a Windows contrast theme is on;
    /// it takes its colours from that theme so text and borders match what the user chose.
    /// </summary>
    public static void Apply(bool dark, bool highContrast = false)
    {
        IsHighContrast = highContrast || SystemParameters.HighContrast;
        IsDark = IsHighContrast ? IsDarkColor(SystemColors.WindowColor) : dark;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        // Index 0 is the palette (see App.xaml).
        dictionaries[0] = IsHighContrast ? HighContrastPalette() : new ResourceDictionary { Source = dark ? DarkUri : LightUri };
        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w, IsDark);
    }

    private static bool IsDarkColor(System.Windows.Media.Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 128;

    /// <summary>Same keys as Light.xaml, filled from the Windows system colours. Status colours stay strong and solid.</summary>
    public static ResourceDictionary HighContrastPalette()
    {
        System.Windows.Media.SolidColorBrush B(System.Windows.Media.Color c)
        {
            var b = new System.Windows.Media.SolidColorBrush(c);
            b.Freeze();
            return b;
        }
        var window = SystemParameters.HighContrast ? SystemColors.WindowColor : System.Windows.Media.Colors.Black;
        var text = SystemParameters.HighContrast ? SystemColors.WindowTextColor : System.Windows.Media.Colors.White;
        var highlight = SystemParameters.HighContrast ? SystemColors.HighlightColor : System.Windows.Media.Color.FromRgb(0x1A, 0xEB, 0xFF);
        var highlightText = SystemParameters.HighContrast ? SystemColors.HighlightTextColor : System.Windows.Media.Colors.Black;
        var dark = IsDarkColor(window);
        return new ResourceDictionary
        {
            ["Bg.Window"] = B(window),
            ["Bg.Panel"] = B(window),
            ["Bg.Control"] = B(window),
            ["Bg.ControlHover"] = B(highlight),
            ["Bg.ControlPressed"] = B(highlight),
            ["Bg.Header"] = B(window),
            ["Bg.Selection"] = B(highlight),
            ["Bg.RowAlt"] = B(window),
            ["Fg.Primary"] = B(text),
            ["Fg.Muted"] = B(text),
            ["Fg.OnAccent"] = B(highlightText),
            ["Border.Default"] = B(text),
            ["Accent"] = B(highlight),
            ["Accent.Hover"] = B(highlight),
            ["Badge.Bg"] = B(highlight),
            ["Status.Red"] = B(dark ? System.Windows.Media.Color.FromRgb(0xFF, 0x60, 0x60) : System.Windows.Media.Color.FromRgb(0xB0, 0x00, 0x00)),
            ["Status.Amber"] = B(dark ? System.Windows.Media.Color.FromRgb(0xFF, 0xD0, 0x00) : System.Windows.Media.Color.FromRgb(0x8A, 0x4B, 0x00)),
            ["Status.Green"] = B(dark ? System.Windows.Media.Color.FromRgb(0x3F, 0xF2, 0x3F) : System.Windows.Media.Color.FromRgb(0x00, 0x60, 0x00)),
            ["Status.RedSoft"] = B(window),
            ["Status.AmberSoft"] = B(window),
            ["Status.GreenSoft"] = B(window),
            ["Status.InfoSoft"] = B(window),
        };
    }

    /// <summary>Follows Windows "app mode" (Settings > Personalization > Colors).</summary>
    public static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void ApplyTitleBar(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return; // not shown yet; called again from SourceInitialized
        var value = dark ? 1 : 0;
        // DWMWA_USE_IMMERSIVE_DARK_MODE is 20 on Windows 10 20H1+ and 11; older builds ignore it.
        _ = DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
