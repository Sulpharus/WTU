namespace WTU.Core;

/// <summary>Where the download comes from.</summary>
public enum SourceType { Github, Url, Winget }

/// <summary>What WTU does with the download.</summary>
public enum InstallKind
{
    Zip,            // portable: extracted into Tools\<id>
    PortableExe,    // portable: a single exe copied into Tools\<id>
    ExeInstaller,   // non-portable: official setup.exe run silently
    Msi,            // non-portable: msiexec
    Winget,         // non-portable: installed through winget
    Addon,          // portable: one of your own tools from a GitHub repo, into Addons\<id>
}

public sealed class SourceSpec
{
    public SourceType Type { get; set; }
    public string? Repo { get; set; }                 // github: owner/repo
    public string? AssetPattern { get; set; }         // github: regex for the release asset (user scope / default)
    public string? MachineAssetPattern { get; set; }  // github: regex when installing machine-wide, if different
    public string? Url { get; set; }                  // url: direct official download
    public string? MachineUrl { get; set; }
    public string? Version { get; set; }              // url: the version that URL delivers
    public string? WingetId { get; set; }
}

public sealed class InstallSpec
{
    public InstallKind Kind { get; set; }
    /// <summary>Supported scopes for installers: "user" (no admin) and/or "machine" (admin). Portable kinds are always user.</summary>
    public List<string> Scopes { get; set; } = [];
    /// <summary>Silent arguments per scope ("user", "machine"). {dir} is replaced by the target folder.</summary>
    public Dictionary<string, string> SilentArgs { get; set; } = [];
    /// <summary>Portable: exe to launch, relative to the tool folder. Installer: exe name or full path (env vars allowed).</summary>
    public string? Launch { get; set; }
    /// <summary>The tool itself needs admin rights to run (e.g. Rufus).</summary>
    public bool RunAsAdmin { get; set; }
    /// <summary>Portable: arguments that ask a running copy to quit (e.g. "--exit"), used before an update replaces its files.
    /// Without them WTU asks its windows to close.</summary>
    public string? StopArgs { get; set; }
}

public sealed class DetectSpec
{
    /// <summary>Regex matched against DisplayName in the Windows uninstall registry.</summary>
    public string? DisplayNameRegex { get; set; }
    /// <summary>A file that exists when the tool is installed (env vars allowed).</summary>
    public string? Path { get; set; }
}

public sealed class ToolManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Publisher { get; set; }
    public string Description { get; set; } = "";
    public string? Homepage { get; set; }
    /// <summary>Optional https URL of a square PNG logo, shown until the tool is installed (then its exe icon is used).</summary>
    public string? IconUrl { get; set; }
    public string? License { get; set; }
    public string Category { get; set; } = "Other";
    /// <summary>Finer grouping inside the category, e.g. "Archives" in "Files &amp; Search".</summary>
    public string? Subcategory { get; set; }
    public List<string> Tags { get; set; } = [];
    public List<string> Keywords { get; set; } = [];
    public SourceSpec Source { get; set; } = new();
    public InstallSpec Install { get; set; } = new();
    public string? Sha256 { get; set; }
    public DetectSpec? Detect { get; set; }

    /// <summary>"seed", "remote" or "addon": where this manifest came from.</summary>
    [JsonIgnore] public string Origin { get; set; } = "seed";

    [JsonIgnore] public bool IsPortable => Install.Kind is InstallKind.Zip or InstallKind.PortableExe or InstallKind.Addon;
    [JsonIgnore] public bool IsAddon => Install.Kind == InstallKind.Addon;
    [JsonIgnore] public bool SupportsUserScope => IsPortable || Install.Scopes.Contains("user", StringComparer.OrdinalIgnoreCase);
    [JsonIgnore] public bool SupportsMachineScope => !IsPortable && Install.Scopes.Contains("machine", StringComparer.OrdinalIgnoreCase);
    /// <summary>Installing is impossible without admin rights.</summary>
    [JsonIgnore] public bool InstallNeedsAdmin => !SupportsUserScope;
    /// <summary>Installing or using it needs admin rights. These are hidden in Non-admin mode.</summary>
    [JsonIgnore] public bool NeedsAdmin => InstallNeedsAdmin || Install.RunAsAdmin;

    /// <summary>The text the semantic index embeds.</summary>
    [JsonIgnore] public string SearchText =>
        $"{Name}. {Description} Category: {Category}{(Subcategory != null ? " › " + Subcategory : "")}. {string.Join(", ", Tags)}. {string.Join(", ", Keywords)}";

    /// <summary>Basic sanity check; returns the problem or null.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) return "missing id";
        if (string.IsNullOrWhiteSpace(Name)) return $"{Id}: missing name";
        switch (Source.Type)
        {
            case SourceType.Github when string.IsNullOrWhiteSpace(Source.Repo): return $"{Id}: github source needs repo";
            case SourceType.Url when string.IsNullOrWhiteSpace(Source.Url): return $"{Id}: url source needs url";
            case SourceType.Winget when string.IsNullOrWhiteSpace(Source.WingetId): return $"{Id}: winget source needs wingetId";
        }
        if (Install.Kind == InstallKind.Winget && Source.Type != SourceType.Winget) return $"{Id}: winget install needs a winget source";
        if (!IsPortable && Install.Scopes.Count == 0) return $"{Id}: installer needs at least one scope";
        return null;
    }
}
