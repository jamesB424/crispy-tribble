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

    public static void Apply(bool dark)
    {
        IsDark = dark;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        // Index 0 is the palette (see App.xaml).
        dictionaries[0] = new ResourceDictionary { Source = dark ? DarkUri : LightUri };
        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w, dark);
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
