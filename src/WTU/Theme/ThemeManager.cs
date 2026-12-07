using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace WTU.Theme;

/// <summary>
/// Light/dark theme. Every colour comes from Palette(.Dark).xaml and is resolved when a view is built
/// (StaticResource / FindResource), so switching = swap the palette, reload the styles, rebuild the main window.
/// The choice is saved in Data\settings.json.
/// </summary>
public static class ThemeManager
{
    public static bool IsDark { get; private set; }

    /// <summary>Called once at startup, before any window exists.</summary>
    public static void Initialize()
    {
        // --theme dark|light overrides for this run only (used for screenshots).
        var args = Environment.GetCommandLineArgs();
        int i = Array.FindIndex(args, a => a.Equals("--theme", StringComparison.OrdinalIgnoreCase));
        bool? forced = i >= 0 && i + 1 < args.Length ? args[i + 1].Equals("dark", StringComparison.OrdinalIgnoreCase) : null;
        IsDark = forced ?? LoadSaved() ?? WindowsUsesDarkApps();
        ApplyResources();
        // Native title bars follow the theme too (Windows 10 2004+ / 11).
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => ApplyTitleBar((Window)s)));
    }

    public static void Set(bool dark)
    {
        if (dark == IsDark) return;
        IsDark = dark;
        ApplyResources();
        Save();
        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
    }

    private static void ApplyResources()
    {
        var md = Application.Current.Resources.MergedDictionaries;
        md.Clear();
        md.Add(new ResourceDictionary { Source = new Uri(IsDark ? "/Theme/Palette.Dark.xaml" : "/Theme/Palette.xaml", UriKind.Relative) });
        md.Add(new ResourceDictionary { Source = new Uri("/Theme/Styles.xaml", UriKind.Relative) });
    }

    private static bool? LoadSaved() => App.Settings.Theme switch
    {
        "dark" => true,
        "light" => false,
        _ => null,
    };

    private static void Save()
    {
        App.Settings.Theme = IsDark ? "dark" : "light";
        App.Settings.Save();
    }

    private static bool WindowsUsesDarkApps()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int i && i == 0;
        }
        catch { return false; }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private static void ApplyTitleBar(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero) return;
        int on = IsDark ? 1 : 0;
        if (DwmSetWindowAttribute(h, 20, ref on, sizeof(int)) != 0) // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(h, 19, ref on, sizeof(int));        // pre-20H1 value
    }
}
