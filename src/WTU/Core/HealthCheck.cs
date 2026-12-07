using System.Diagnostics;

namespace WTU.Core;

/// <summary>One tool's source check: null Error means the download (or winget package) is reachable.</summary>
public sealed record SourceStatus(ToolManifest Tool, string? Error, string Detail);

/// <summary>
/// Checks that every source still resolves: GitHub patterns match a release asset, URLs answer, winget ids exist.
/// Used for addons when they're added, from the Addons page, and by <c>WTU.exe --check-catalog report.txt</c>.
/// </summary>
public static class HealthCheck
{
    public static async Task<List<SourceStatus>> RunAsync(Installer installer, IEnumerable<ToolManifest> tools, IProgress<(int done, int total)>? progress = null, CancellationToken ct = default)
    {
        var list = tools.ToList();
        var results = new SourceStatus[list.Count];
        int done = 0;
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(list.Select(async (m, i) =>
        {
            await gate.WaitAsync(ct);
            try { results[i] = await CheckAsync(installer, m, ct); }
            finally { gate.Release(); progress?.Report((Interlocked.Increment(ref done), list.Count)); }
        }));
        return [.. results];
    }

    public static async Task<SourceStatus> CheckAsync(Installer installer, ToolManifest m, CancellationToken ct)
    {
        try
        {
            if (m.Source.Type == SourceType.Winget)
            {
                if (!Installer.WingetAvailable) return new(m, null, "winget not available here; skipped");
                return await WingetExistsAsync(m.Source.WingetId!, ct) ? new(m, null, "winget " + m.Source.WingetId)
                                                                         : new(m, $"winget has no package {m.Source.WingetId}", "");
            }
            var details = new List<string>();
            var scopes = m.IsPortable ? ["user"] : m.Install.Scopes.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var scope in scopes)
            {
                var r = await installer.ResolveAsync(m, scope, ct);
                await ProbeUrlAsync(r.Url, ct);
                details.Add($"{r.FileName} {r.Version}{(r.Sha256 != null ? " sha256" : "")}");
            }
            return new(m, null, string.Join(" | ", details.Distinct()));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new(m, ex.Message, "");
        }
    }

    /// <summary>Throws unless the URL answers with success (HEAD, falling back to a ranged GET for servers that reject HEAD).</summary>
    public static async Task ProbeUrlAsync(string url, CancellationToken ct)
    {
        using (var head = new HttpRequestMessage(HttpMethod.Head, url))
        using (var resp = await Net.Http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, ct))
            if (resp.IsSuccessStatusCode) return;
        using var get = new HttpRequestMessage(HttpMethod.Get, url);
        get.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
        using var r2 = await Net.Http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!r2.IsSuccessStatusCode) throw new HttpRequestException($"{(int)r2.StatusCode} {r2.ReasonPhrase} for {url}");
    }

    private static async Task<bool> WingetExistsAsync(string id, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Installer.FindOnPath("winget.exe")!, $"show --id {id} --exact --disable-interactivity --accept-source-agreements")
        { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return p.ExitCode == 0;
    }

    public static string Report(IEnumerable<SourceStatus> results)
    {
        var sb = new System.Text.StringBuilder();
        var list = results.ToList();
        sb.AppendLine($"WTU source check {DateTime.Now:yyyy-MM-dd HH:mm} · {list.Count(r => r.Error == null)}/{list.Count} OK");
        foreach (var r in list.OrderBy(r => r.Error == null).ThenBy(r => r.Tool.Id))
            sb.AppendLine($"{(r.Error == null ? "OK  " : "FAIL")} {r.Tool.Id,-24} {r.Error ?? r.Detail}");
        return sb.ToString();
    }
}
