namespace WTU.Core;

/// <summary>
/// The WTU folder structure. A folder is a WTU root when it contains Data\wtu.root.
/// Everything WTU owns (tools, addons, cache, settings, search model) lives below the root, so the whole
/// toolbox can be moved or carried on a USB stick.
/// </summary>
public sealed class AppPaths
{
    public string Root { get; private set; } = "";
    public string Exe => Path.Combine(Root, "WTU.exe");
    public string Tools => Path.Combine(Root, "Tools");
    public string Addons => Path.Combine(Root, "Addons");
    public string Downloads => Path.Combine(Root, "Downloads");
    public string Data => Path.Combine(Root, "Data");
    public string CatalogCache => Path.Combine(Data, "catalog");
    public string Models => Path.Combine(Data, "models");
    public string Logs => Path.Combine(Data, "logs");
    public string Marker => Path.Combine(Data, "wtu.root");
    public string SettingsFile => Path.Combine(Data, "settings.json");
    public string InstalledFile => Path.Combine(Data, "installed.json");
    public string SearchIndex => Path.Combine(Data, "index.bin");

    /// <summary>True when <see cref="Root"/> is a set-up WTU root.</summary>
    public bool IsSetUp => Root.Length > 0 && File.Exists(Marker);

    /// <summary>The folder the running exe lives in.</summary>
    public static string ExeDir => Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    /// <summary>--root &lt;dir&gt; overrides (self-test, dev); otherwise the exe's own folder.</summary>
    public static AppPaths Detect(string[] args)
    {
        var p = new AppPaths();
        int i = Array.FindIndex(args, a => a.Equals("--root", StringComparison.OrdinalIgnoreCase));
        p.Root = i >= 0 && i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : ExeDir;
        return p;
    }

    public void SetRoot(string root) => Root = Path.GetFullPath(root);

    public void EnsureStructure()
    {
        foreach (var d in new[] { Root, Tools, Addons, Downloads, Data, CatalogCache, Models, Logs })
            Directory.CreateDirectory(d);
        if (!File.Exists(Marker))
            File.WriteAllText(Marker, "This folder is a WTU (Windows Toolbox Ultimate) root. Do not delete this file.\r\n");
    }

    /// <summary>C:\WTU when it can be created without admin rights, else %LOCALAPPDATA%\Programs\WTU.</summary>
    public static string DefaultRoot()
    {
        const string preferred = @"C:\WTU";
        if (CanWrite(preferred)) return preferred;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WTU");
    }

    public static bool CanWrite(string dir)
    {
        bool existed = Directory.Exists(dir);
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".wtu-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            if (!existed) Directory.Delete(dir);
            return true;
        }
        catch { return false; }
    }

    public string ToolDir(string id, bool addon) => Path.Combine(addon ? Addons : Tools, SafeName(id));

    public static string SafeName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Trim();
    }
}
