using System.Security.Cryptography;
using System.Text;

namespace WTU.Core;

/// <summary>
/// All installable tools. Layers, later ones win on equal id:
/// 1. the seed catalog built into the exe, 2. remote catalogs (Settings.CatalogUrls), 3. addon repos (Settings.AddonRepos).
/// Remote layers are cached under Data\catalog so WTU works offline.
/// </summary>
public sealed class Catalog(AppPaths paths, Settings settings, GitHub github)
{
    private sealed class CatalogFile { public int Schema { get; set; } = 1; public List<ToolManifest> Tools { get; set; } = []; }

    public IReadOnlyList<ToolManifest> Tools { get; private set; } = [];
    public List<string> Problems { get; } = [];
    public event Action? Changed;

    public ToolManifest? Find(string id) => Tools.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Seed + cached remote layers. Instant, no network.</summary>
    public void LoadOffline()
    {
        Problems.Clear();
        var all = new Dictionary<string, ToolManifest>(StringComparer.OrdinalIgnoreCase);
        Merge(all, LoadSeed(), "seed");
        foreach (var url in settings.CatalogUrls)
            if (ReadCache(CacheName(url)) is { } json) Merge(all, Parse(json, url), "remote");
        foreach (var repo in settings.AddonRepos)
            if (ReadCache(CacheName("addon:" + repo)) is { } json && ParseAddon(json, repo) is { } m) Merge(all, [m], "addon");
        Publish(all);
    }

    /// <summary>Re-downloads remote catalogs and addon manifests, then reloads.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        foreach (var url in settings.CatalogUrls)
        {
            try { WriteCache(CacheName(url), await Net.Http.GetStringAsync(url, ct)); }
            catch (Exception ex) { Problems.Add($"Catalog {url}: {ex.Message}"); }
        }
        foreach (var repo in settings.AddonRepos)
        {
            var json = await github.GetRawFileAsync(repo, "wtu-addon.json", ct);
            if (json != null) WriteCache(CacheName("addon:" + repo), json);
            else Problems.Add($"Addon {repo}: no wtu-addon.json found on the default branch.");
        }
        var keep = Problems.ToList();
        LoadOffline();
        Problems.InsertRange(0, keep);
    }

    /// <summary>Checks that a repo is a valid WTU addon and returns its manifest (or throws with the reason).</summary>
    public async Task<ToolManifest> ProbeAddonAsync(string repo, CancellationToken ct = default)
    {
        repo = NormalizeRepo(repo);
        var json = await github.GetRawFileAsync(repo, "wtu-addon.json", ct)
                   ?? throw new InvalidOperationException($"{repo} has no wtu-addon.json in its default branch.");
        var m = ParseAddon(json, repo) ?? throw new InvalidOperationException(Problems.LastOrDefault() ?? "Invalid wtu-addon.json.");
        if (m.Validate() is { } err) throw new InvalidOperationException("wtu-addon.json: " + err);
        // Only accept addons that can actually be installed right now: no dead entries in the library.
        try
        {
            if (m.Source.Type == SourceType.Github) await github.ResolveLatestAsync(m.Source.Repo!, m.Source.AssetPattern, ct);
            else if (m.Source.Type == SourceType.Url) await HealthCheck.ProbeUrlAsync(m.Source.Url!, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new InvalidOperationException($"{repo} has no installable download yet: {ex.Message}"); }
        WriteCache(CacheName("addon:" + repo), json);
        return m;
    }

    /// <summary>Accepts "owner/repo" or a github.com URL.</summary>
    public static string NormalizeRepo(string s)
    {
        s = s.Trim().TrimEnd('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        var i = s.IndexOf("github.com/", StringComparison.OrdinalIgnoreCase);
        if (i >= 0) s = s[(i + 11)..];
        var parts = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new ArgumentException("Use owner/repo or a github.com link.");
        return parts[0] + "/" + parts[1];
    }

    private void Merge(Dictionary<string, ToolManifest> all, IEnumerable<ToolManifest> tools, string origin)
    {
        foreach (var t in tools)
        {
            if (t.Validate() is { } err) { Problems.Add(err); continue; }
            t.Origin = origin;
            all[t.Id] = t;
        }
    }

    private void Publish(Dictionary<string, ToolManifest> all)
    {
        Tools = all.Values.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        Changed?.Invoke();
    }

    private List<ToolManifest> Parse(string json, string from)
    {
        try
        {
            json = json.TrimStart();
            if (json.StartsWith('[')) return JsonSerializer.Deserialize<List<ToolManifest>>(json, Settings.Json) ?? [];
            return JsonSerializer.Deserialize<CatalogFile>(json, Settings.Json)?.Tools ?? [];
        }
        catch (Exception ex) { Problems.Add($"{from}: {ex.Message}"); return []; }
    }

    /// <summary>wtu-addon.json is one manifest. Missing fields are filled in from the repo.</summary>
    private ToolManifest? ParseAddon(string json, string repo)
    {
        try
        {
            var m = JsonSerializer.Deserialize<ToolManifest>(json, Settings.Json)!;
            if (string.IsNullOrWhiteSpace(m.Id)) m.Id = repo.Split('/')[1].ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(m.Name)) m.Name = repo.Split('/')[1];
            m.Publisher ??= repo.Split('/')[0];
            m.Homepage ??= "https://github.com/" + repo;
            m.Install.Kind = InstallKind.Addon;
            if (m.Source.Type != SourceType.Url) { m.Source.Type = SourceType.Github; m.Source.Repo ??= repo; }
            if (!m.Tags.Contains("addon")) m.Tags.Add("addon");
            if (m.Category == "Other") m.Category = "My Addons";
            return m;
        }
        catch (Exception ex) { Problems.Add($"Addon {repo}: {ex.Message}"); return null; }
    }

    private static List<ToolManifest> LoadSeed()
    {
        using var s = typeof(Catalog).Assembly.GetManifestResourceStream("WTU.seed.json")!;
        return JsonSerializer.Deserialize<CatalogFile>(s, Settings.Json)!.Tools;
    }

    private static string CacheName(string key) =>
        "remote-" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant() + ".json";

    private string? ReadCache(string name)
    {
        var f = Path.Combine(paths.CatalogCache, name);
        try { return File.Exists(f) ? File.ReadAllText(f) : null; } catch { return null; }
    }

    private void WriteCache(string name, string json)
    {
        try { Directory.CreateDirectory(paths.CatalogCache); File.WriteAllText(Path.Combine(paths.CatalogCache, name), json); } catch { }
    }
}
