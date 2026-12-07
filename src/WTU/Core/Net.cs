using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace WTU.Core;

/// <summary>One shared HttpClient plus download-with-progress and SHA-256 verification.</summary>
public static class Net
{
    public static readonly HttpClient Http = Create();

    private static HttpClient Create()
    {
        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromMinutes(30) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WTU", "0.1"));
        return h;
    }

    /// <summary>Downloads <paramref name="url"/> to <paramref name="file"/> via a .part file. Reports 0..1.</summary>
    public static async Task DownloadAsync(string url, string file, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var part = file + ".part";
        using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(part);
            var buf = new byte[1 << 16];
            long done = 0; int n; var last = DateTime.MinValue;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0 && (DateTime.UtcNow - last).TotalMilliseconds > 100)
                {
                    progress?.Report((double)done / total.Value);
                    last = DateTime.UtcNow;
                }
            }
        }
        File.Move(part, file, true);
        progress?.Report(1);
    }

    public static string Sha256Of(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    /// <summary>Throws when <paramref name="expected"/> is set and does not match.</summary>
    public static void Verify(string file, string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return;
        var exp = expected.Replace("sha256:", "", StringComparison.OrdinalIgnoreCase).Trim().ToLowerInvariant();
        var got = Sha256Of(file);
        if (got != exp)
        {
            try { File.Delete(file); } catch { }
            throw new InvalidDataException($"Checksum mismatch for {Path.GetFileName(file)}: expected {exp}, got {got}. The download was deleted.");
        }
    }

    /// <summary>A file name for a URL: from Content-Disposition when the server sends one, else the URL path.</summary>
    public static async Task<string> ResolveFileNameAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await Http.SendAsync(req, ct);
            var cd = resp.Content.Headers.ContentDisposition;
            var name = cd?.FileNameStar ?? cd?.FileName;
            if (!string.IsNullOrWhiteSpace(name)) return AppPaths.SafeName(name.Trim('"'));
            var final = resp.RequestMessage?.RequestUri ?? new Uri(url);
            var leaf = Path.GetFileName(final.LocalPath);
            if (leaf.Contains('.')) return AppPaths.SafeName(leaf);
        }
        catch { }
        var l = Path.GetFileName(new Uri(url).LocalPath);
        return AppPaths.SafeName(l.Contains('.') ? l : l + ".exe");
    }
}

/// <summary>A concrete download: what to fetch and which version it is.</summary>
public sealed record ResolvedDownload(string Url, string FileName, string Version, string? Sha256);

/// <summary>
/// Resolves "latest release" for GitHub repos. Responses are cached with their ETag in Data\catalog\github.json,
/// so repeat checks cost no API quota (unauthenticated GitHub allows 60 requests per hour).
/// </summary>
public sealed class GitHub(AppPaths paths, Settings settings)
{
    private sealed class CacheEntry { public string? ETag { get; set; } public string Json { get; set; } = ""; public DateTime Fetched { get; set; } }
    private Dictionary<string, CacheEntry>? _cache;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string CacheFile => Path.Combine(paths.CatalogCache, "github.json");

    public async Task<JsonElement> GetJsonAsync(string apiPath, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            _cache ??= LoadCache();
            _cache.TryGetValue(apiPath, out var hit);
            // Fresh enough: skip the network completely.
            if (hit != null && DateTime.UtcNow - hit.Fetched < TimeSpan.FromMinutes(10))
                return JsonDocument.Parse(hit.Json).RootElement.Clone();

            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/" + apiPath);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            if (hit?.ETag != null) req.Headers.TryAddWithoutValidation("If-None-Match", hit.ETag);
            var token = !string.IsNullOrWhiteSpace(settings.GitHubToken) ? settings.GitHubToken : Environment.GetEnvironmentVariable("GITHUB_TOKEN");
            if (!string.IsNullOrWhiteSpace(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage resp;
            try { resp = await Net.Http.SendAsync(req, ct); }
            catch when (hit != null) { return JsonDocument.Parse(hit.Json).RootElement.Clone(); } // offline: use the cache
            using (resp)
            {
                if (resp.StatusCode == HttpStatusCode.NotModified && hit != null)
                {
                    hit.Fetched = DateTime.UtcNow;
                    SaveCache();
                    return JsonDocument.Parse(hit.Json).RootElement.Clone();
                }
                if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    if (hit != null) return JsonDocument.Parse(hit.Json).RootElement.Clone();
                    throw new HttpRequestException("GitHub API rate limit reached (60 requests/hour without a token). Add a GitHub token in Settings or try again later.");
                }
                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadAsStringAsync(ct);
                _cache[apiPath] = new CacheEntry { ETag = resp.Headers.ETag?.ToString(), Json = json, Fetched = DateTime.UtcNow };
                SaveCache();
                return JsonDocument.Parse(json).RootElement.Clone();
            }
        }
        finally { _lock.Release(); }
    }

    /// <summary>Latest release asset whose name matches <paramref name="assetPattern"/>.</summary>
    /// <remarks>
    /// Falls back so a source doesn't go dead when a release is half-uploaded or renamed its files:
    /// latest release → the newest recent release that has a matching asset → (no pattern) the default branch as a zip.
    /// Pre-releases are only used when the repo has no full release at all.
    /// </remarks>
    public async Task<ResolvedDownload> ResolveLatestAsync(string repo, string? assetPattern, CancellationToken ct)
    {
        bool hasLatest = true;
        try
        {
            var latest = await GetJsonAsync($"repos/{repo}/releases/latest", ct);
            if (MatchRelease(latest, repo, assetPattern) is { } hit) return hit;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { hasLatest = false; }

        var list = await GetJsonAsync($"repos/{repo}/releases?per_page=15", ct);
        foreach (var r in list.EnumerateArray())
        {
            bool pre = r.TryGetProperty("prerelease", out var p) && p.GetBoolean();
            if (pre && hasLatest) continue;
            if (MatchRelease(r, repo, assetPattern) is { } older) return older;
        }
        if (string.IsNullOrWhiteSpace(assetPattern))
            return new ResolvedDownload($"https://api.github.com/repos/{repo}/zipball", $"{repo.Replace('/', '-')}-main.zip", "main", null);
        throw new InvalidOperationException($"No recent release of {repo} has a file matching /{assetPattern}/.");
    }

    private static ResolvedDownload? MatchRelease(JsonElement rel, string repo, string? assetPattern)
    {
        var tag = rel.GetProperty("tag_name").GetString() ?? "";
        var version = CleanVersion(tag);
        if (string.IsNullOrWhiteSpace(assetPattern))
        {
            // No asset: the source zip of that release (used by addons without a packaged build).
            var zip = rel.GetProperty("zipball_url").GetString()!;
            return new ResolvedDownload(zip, $"{repo.Replace('/', '-')}-{version}.zip", version, null);
        }
        var rx = new Regex(assetPattern, RegexOptions.IgnoreCase);
        foreach (var a in rel.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (!rx.IsMatch(name)) continue;
            string? sha = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            return new ResolvedDownload(a.GetProperty("browser_download_url").GetString()!, name, version, sha);
        }
        return null;
    }

    /// <summary>Reads a file from a repo's default branch (used for wtu-addon.json).</summary>
    public async Task<string?> GetRawFileAsync(string repo, string path, CancellationToken ct)
    {
        try { return await Net.Http.GetStringAsync($"https://raw.githubusercontent.com/{repo}/HEAD/{path}", ct); }
        catch (HttpRequestException) { return null; }
    }

    public static string CleanVersion(string tag)
    {
        var m = Regex.Match(tag, @"\d+(\.\d+)*");
        return m.Success ? m.Value : tag;
    }

    private Dictionary<string, CacheEntry> LoadCache()
    {
        try { if (File.Exists(CacheFile)) return JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(File.ReadAllText(CacheFile)) ?? []; }
        catch { }
        return [];
    }

    private void SaveCache()
    {
        try { Directory.CreateDirectory(paths.CatalogCache); File.WriteAllText(CacheFile, JsonSerializer.Serialize(_cache)); } catch { }
    }
}

public static class Versions
{
    /// <summary>Compares dotted versions numerically ("4.10" &gt; "4.9"). Non-numeric parts fall back to ordinal compare.</summary>
    public static int Compare(string? a, string? b)
    {
        if (a == b) return 0;
        if (string.IsNullOrEmpty(a)) return -1;
        if (string.IsNullOrEmpty(b)) return 1;
        var pa = GitHub.CleanVersion(a).Split('.');
        var pb = GitHub.CleanVersion(b).Split('.');
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            long x = i < pa.Length && long.TryParse(pa[i], out var xa) ? xa : 0;
            long y = i < pb.Length && long.TryParse(pb[i], out var yb) ? yb : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    /// <summary>"latest"/"rolling" sources can't be compared, so they never report updates.</summary>
    public static bool IsComparable(string? v) => !string.IsNullOrEmpty(v) && char.IsDigit(GitHub.CleanVersion(v)[0]);
}
