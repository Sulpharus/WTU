namespace WTU.Core;

/// <summary>User settings, stored in Data\settings.json. Before the root is set up they only live in memory.</summary>
public sealed class Settings
{
    public string? Theme { get; set; }                 // "dark" | "light" | null = follow Windows
    public bool? NonAdminMode { get; set; }            // null = automatic (on when the user can't elevate)
    public bool RegisteredWithWindows { get; set; }    // Start Menu shortcut + Settings › Apps entry for WTU itself
    public bool? SemanticSearch { get; set; }          // null = not decided yet
    public List<string> CatalogUrls { get; set; } = [];
    public List<string> AddonRepos { get; set; } = [.. DefaultAddons];  // "owner/repo"
    /// <summary>The Sulpharus app family, offered as addons on a fresh WTU. Removing one in Addons sticks.</summary>
    public static readonly string[] DefaultAddons = ["Sulpharus/Drawers", "Sulpharus/UltiMacro", "Sulpharus/WebDownloader", "Sulpharus/PartitionEditor", "Sulpharus/AppMover"];
    public string? GitHubToken { get; set; }           // optional, raises the GitHub API limit from 60 to 5000 requests/h
    public bool AutoUpdate { get; set; } = true;       // download new WTU releases and install them on restart
    public string? UpdateRepo { get; set; }            // null = SelfUpdate.DefaultRepo
    public bool CheckToolUpdates { get; set; } = true; // look for new tool/addon versions at start and every few hours
    public bool AutoInstallToolUpdates { get; set; }   // also install them, for portable tools and addons (no admin, no installer)

    [JsonIgnore] private string? _file;

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    public static Settings Load(AppPaths paths)
    {
        Settings s = new();
        if (paths.IsSetUp && File.Exists(paths.SettingsFile))
        {
            try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(paths.SettingsFile), Json) ?? new(); }
            catch { /* corrupt file: start fresh, it is rewritten on the next save */ }
        }
        s._file = paths.IsSetUp ? paths.SettingsFile : null;
        return s;
    }

    public void AttachTo(AppPaths paths) => _file = paths.SettingsFile;

    public void Save()
    {
        if (_file == null) return;
        try { File.WriteAllText(_file, JsonSerializer.Serialize(this, Json)); } catch { }
    }
}
