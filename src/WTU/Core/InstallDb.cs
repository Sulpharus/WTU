namespace WTU.Core;

/// <summary>A tool WTU knows to be on this PC: installed by WTU, or detected (External = true).</summary>
public sealed class InstalledTool
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Version { get; set; }
    public InstallKind Kind { get; set; }
    public bool Portable { get; set; }
    public string Scope { get; set; } = "user";           // user | machine
    public bool External { get; set; }                    // found on the PC, not installed by WTU
    public string? InstallDir { get; set; }
    public string? LaunchPath { get; set; }
    public bool RunAsAdmin { get; set; }
    public string? ShortcutPath { get; set; }             // our Start Menu shortcut (portable tools)
    public string? OwnUninstallKey { get; set; }          // our HKCU Uninstall key name (portable tools)
    public string? UninstallKeyPath { get; set; }         // the installer's own entry, e.g. HKLM32\{GUID}
    public string? UninstallCommand { get; set; }
    public string? QuietUninstallCommand { get; set; }
    public string? WingetId { get; set; }
    public DateTime InstalledAt { get; set; } = DateTime.Now;
    public string Origin { get; set; } = "seed";

    [JsonIgnore] public bool MachineWide => Scope == "machine" || (UninstallKeyPath?.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) ?? false);
}

/// <summary>Data\installed.json: what WTU installed. Survives moving the root folder (paths are re-based on load).</summary>
public sealed class InstallDb(AppPaths paths)
{
    private List<InstalledTool> _items = [];
    private readonly object _gate = new();
    public event Action? Changed;

    public IReadOnlyList<InstalledTool> Items { get { lock (_gate) return _items.ToList(); } }

    public InstalledTool? Get(string id)
    {
        lock (_gate) return _items.FirstOrDefault(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    public void Load()
    {
        lock (_gate)
        {
            _items = [];
            try
            {
                if (File.Exists(paths.InstalledFile))
                    _items = JsonSerializer.Deserialize<List<InstalledTool>>(File.ReadAllText(paths.InstalledFile), Settings.Json) ?? [];
            }
            catch { }
            // Portable tools: if the root was moved, point them at the new location.
            foreach (var t in _items.Where(t => t.Portable && t.InstallDir != null))
            {
                var expected = paths.ToolDir(t.Id, t.Kind == InstallKind.Addon);
                if (!t.InstallDir!.Equals(expected, StringComparison.OrdinalIgnoreCase) && Directory.Exists(expected))
                {
                    if (t.LaunchPath != null && t.LaunchPath.StartsWith(t.InstallDir, StringComparison.OrdinalIgnoreCase))
                        t.LaunchPath = expected + t.LaunchPath[t.InstallDir.Length..];
                    t.InstallDir = expected;
                }
            }
        }
        Changed?.Invoke();
    }

    public void Upsert(InstalledTool t)
    {
        lock (_gate)
        {
            _items.RemoveAll(i => i.Id.Equals(t.Id, StringComparison.OrdinalIgnoreCase));
            _items.Add(t);
            SaveLocked();
        }
        Changed?.Invoke();
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            _items.RemoveAll(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            SaveLocked();
        }
        Changed?.Invoke();
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(paths.Data);
            var tmp = paths.InstalledFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_items, Settings.Json));
            File.Move(tmp, paths.InstalledFile, true);
        }
        catch { }
    }
}
