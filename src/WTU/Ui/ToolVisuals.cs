using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WTU.Core;

namespace WTU.Ui;

/// <summary>Tool icons (real exe icon when installed, else a category glyph tile) and badges.</summary>
public static class ToolVisuals
{
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static readonly Dictionary<string, (string glyph, Color color)> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Files & Search"] = ("", Color.FromRgb(0x25, 0x63, 0xEB)),
        ["Disk & Storage"] = ("", Color.FromRgb(0x0D, 0x94, 0x88)),
        ["System & Diagnostics"] = ("", Color.FromRgb(0xDC, 0x26, 0x26)),
        ["Text & Code"] = ("", Color.FromRgb(0x7C, 0x3A, 0xED)),
        ["Productivity"] = ("", Color.FromRgb(0xD9, 0x77, 0x06)),
        ["Media & Capture"] = ("", Color.FromRgb(0xDB, 0x27, 0x77)),
        ["Developer"] = ("", Color.FromRgb(0x47, 0x55, 0x69)),
        ["Network & Sharing"] = ("", Color.FromRgb(0x05, 0x96, 0x69)),
        ["Security & Privacy"] = ("", Color.FromRgb(0xB9, 0x1C, 0x1C)),
        ["Internet & Communication"] = ("", Color.FromRgb(0x02, 0x84, 0xC7)),
        ["Office & Documents"] = ("", Color.FromRgb(0x15, 0x80, 0x3D)),
        ["Gaming"] = ("", Color.FromRgb(0x9D, 0x17, 0x4D)),
        ["My Addons"] =("", Color.FromRgb(0x8B, 0x5C, 0xF6)),
    };

    /// <summary>Library order of the categories: your addons first, then by broad use case. Unknown ones go last, A–Z.</summary>
    public static readonly string[] CategoryOrder =
    [
        "My Addons", "Files & Search", "Disk & Storage", "System & Diagnostics", "Productivity", "Media & Capture", "Text & Code",
        "Developer", "Network & Sharing", "Security & Privacy", "Internet & Communication", "Office & Documents", "Gaming",
    ];

    public static int CategoryRank(string c) { int i = Array.IndexOf(CategoryOrder, c); return i < 0 ? CategoryOrder.Length : i; }

    public static (string glyph, Color color) CategoryLook(string category) =>
        Categories.TryGetValue(category, out var v) ? v : ("", Color.FromRgb(0x64, 0x74, 0x8B));

    public static FrameworkElement Icon(ToolManifest m, InstalledTool? state, double size)
    {
        if (state?.LaunchPath is { } exe && File.Exists(exe) && ShellIcon(exe) is { } img)
        {
            return new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.22),
                Background = ColorKeyToBrush.Get("SurfaceAlt"),
                Child = new Image { Source = img, Width = size * 0.66, Height = size * 0.66, Stretch = Stretch.Uniform },
            };
        }
        var (glyph, color) = CategoryLook(m.Category);
        var tile = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.22),
            Background = new LinearGradientBrush(color, Darken(color, 0.75), 45),
            Child = new TextBlock
            {
                Text = glyph, FontFamily = IconFont, FontSize = size * 0.45, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        if (RemoteIcon(m.IconUrl, size) is not { } logo) return tile;
        // The glyph tile shows until the logo has downloaded, and stays if it can't be (offline, bad URL).
        var host = new Grid { Width = size, Height = size };
        host.Children.Add(tile);
        var image = new Image { Source = logo, Width = size, Height = size, Stretch = Stretch.Uniform, Opacity = 0 };
        void Show() { image.Opacity = 1; tile.Visibility = Visibility.Hidden; }
        if (logo is BitmapImage { IsDownloading: true } b) b.DownloadCompleted += (_, _) => Show(); else Show();
        host.Children.Add(image);
        return host;
    }

    private static readonly Dictionary<string, BitmapImage?> RemoteCache = [];

    /// <summary>True while any addon logo is still downloading (the --snapshot debug aid waits for them).</summary>
    public static bool RemoteIconsLoading => RemoteCache.Values.Any(b => b is { IsDownloading: true });

    /// <summary>Logo from the manifest's iconUrl (https only), downloaded once per session.</summary>
    private static BitmapImage? RemoteIcon(string? url, double size)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        if (RemoteCache.TryGetValue(url, out var hit)) return hit;
        BitmapImage? img = null;
        try
        {
            img = new BitmapImage();
            img.BeginInit();
            img.UriSource = uri;
            img.DecodePixelWidth = 96;
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.DownloadFailed += (_, _) => RemoteCache[url] = null;
        }
        catch { img = null; }
        RemoteCache[url] = img;
        return img;
    }

    private static Color Darken(Color c, double f) => Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));

    /// <summary>A small rounded label in a palette colour.</summary>
    public static Border Badge(string text, string colorKey, string? tip = null)
    {
        var c = Application.Current.TryFindResource("C." + colorKey) is Color col ? col : Colors.Gray;
        return new Border
        {
            Style = (Style)Application.Current.FindResource("Badge"),
            Background = new SolidColorBrush(Color.FromArgb(0x22, c.R, c.G, c.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, c.R, c.G, c.B)),
            ToolTip = tip,
            Margin = new Thickness(0, 4, 5, 0),
            Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(c) },
        };
    }

    /// <summary>Portable/Non-portable, addon, admin, installed and update badges for one tool.</summary>
    public static WrapPanel Badges(ToolManifest m, InstalledTool? state, string? latest)
    {
        var wp = new WrapPanel();
        if (m.IsPortable)
            wp.Children.Add(Badge("Portable", "Portable", "Runs from WTU's own folder. Nothing is installed into Windows; removing it just deletes the folder."));
        else
            wp.Children.Add(Badge("Non-portable", "NonPortable", "Installed with its official installer (Program Files or your user profile). WTU tracks it and can uninstall it."));
        if (m.IsAddon) wp.Children.Add(Badge("Addon", "Addon", "One of your own tools, installed from a GitHub repository."));
        if (m.InstallNeedsAdmin) wp.Children.Add(Badge("Needs admin", "Admin", "Installing needs admin rights (one UAC prompt). Hidden in Non-admin mode."));
        else if (m.Install.RunAsAdmin) wp.Children.Add(Badge("Runs as admin", "Admin", "The tool itself asks for admin rights when it starts. Hidden in Non-admin mode."));
        else if (!m.IsPortable && m.SupportsMachineScope) wp.Children.Add(Badge("No admin needed", "Success", "Can be installed just for you without admin rights; optionally for all users (admin)."));
        else wp.Children.Add(Badge("No admin needed", "Success", "Installs and runs without admin rights."));
        if (state != null)
        {
            var v = string.IsNullOrEmpty(state.Version) ? "" : " " + state.Version;
            wp.Children.Add(state.External
                ? Badge("On this PC" + v, "TextMuted", "Already installed on this PC (not by WTU). WTU can still open, update or uninstall it.")
                : Badge("Installed" + v, "Success", state.InstallDir));
        }
        if (latest != null) wp.Children.Add(Badge("Update → " + latest, "Accent", "A newer version is available."));
        return wp;
    }

    // ---------- shell icons ----------

    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? ShellIcon(string path)
    {
        if (Cache.TryGetValue(path, out var hit)) return hit;
        ImageSource? result = null;
        var info = new SHFILEINFO();
        if (SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 /*ICON*/ | 0x0 /*LARGE*/) != IntPtr.Zero && info.hIcon != IntPtr.Zero)
        {
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                result = src;
            }
            finally { DestroyIcon(info.hIcon); }
        }
        Cache[path] = result;
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr h);
}
