namespace WTU.Core;

/// <summary>
/// Keeps WTU itself up to date from its GitHub releases (asset <c>WTU.exe</c>, checked against GitHub's SHA-256 digest).
/// The new exe is staged in Data\update and swapped in when WTU restarts or exits: Windows lets a running exe be
/// renamed, so WTU.exe → WTU.exe.old, staged → WTU.exe, and the .old file is deleted on the next start.
/// </summary>
public sealed class SelfUpdate(AppPaths paths, Settings settings, GitHub github)
{
    public const string DefaultRepo = "Sulpharus/WTU";
    public const string AssetPattern = @"^WTU\.exe$";

    public string Repo => string.IsNullOrWhiteSpace(settings.UpdateRepo) ? DefaultRepo : settings.UpdateRepo!;
    public static string CurrentVersion => typeof(SelfUpdate).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>Newer version found on GitHub, or null.</summary>
    public string? Available { get; private set; }
    /// <summary>Version that is downloaded, verified and waiting in Data\update, or null.</summary>
    public string? Staged { get; private set; }
    public string? Error { get; private set; }
    public DateTime? LastCheck { get; private set; }
    public bool Busy { get; private set; }
    public event Action? Changed;

    private string StageDir => Path.Combine(paths.Data, "update");
    private string StagedExe => Path.Combine(StageDir, "WTU.exe");
    private string StagedVersionFile => Path.Combine(StageDir, "version.txt");

    /// <summary>Only a WTU started from its own root can replace itself (not a dev build or the first-run copy).</summary>
    public bool CanApply => paths.IsSetUp && string.Equals(Environment.ProcessPath, paths.Exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>Start-up housekeeping: removes the previous exe and picks up an update staged by an earlier run.</summary>
    public void Initialize()
    {
        try { File.Delete(paths.Exe + ".old"); } catch { /* still locked: next time */ }
        try
        {
            if (File.Exists(StagedExe) && File.Exists(StagedVersionFile))
            {
                var v = File.ReadAllText(StagedVersionFile).Trim();
                if (Versions.Compare(v, CurrentVersion) > 0) { Staged = v; Available = v; }
                else Directory.Delete(StageDir, true); // already running that version (or newer)
            }
        }
        catch { }
    }

    /// <summary>Asks GitHub for the latest release; when <paramref name="download"/> is set, also stages it.</summary>
    public async Task CheckAsync(bool download, CancellationToken ct = default)
    {
        if (Busy) return;
        Busy = true; Error = null; Changed?.Invoke();
        try
        {
            var r = await github.ResolveLatestAsync(Repo, AssetPattern, ct);
            LastCheck = DateTime.Now;
            Available = Versions.Compare(r.Version, CurrentVersion) > 0 ? r.Version : null;
            if (Available != null && download && Staged != Available)
            {
                if (r.Sha256 == null) throw new InvalidOperationException("The release has no SHA-256 digest, so WTU won't install it automatically.");
                Directory.CreateDirectory(StageDir);
                await Net.DownloadAsync(r.Url, StagedExe, null, ct);
                Net.Verify(StagedExe, r.Sha256);
                File.WriteAllText(StagedVersionFile, r.Version);
                Staged = r.Version;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } ? $"No releases found in {Repo}." : ex.Message;
        }
        finally { Busy = false; Changed?.Invoke(); }
    }

    /// <summary>Swaps the staged exe into place. The running process keeps working from the renamed old file.</summary>
    public bool Apply()
    {
        if (Staged == null || !CanApply || !File.Exists(StagedExe)) return false;
        var old = paths.Exe + ".old";
        try { File.Delete(old); } catch { }
        File.Move(paths.Exe, old);
        try { File.Move(StagedExe, paths.Exe); }
        catch { File.Move(old, paths.Exe); throw; }
        try { Directory.Delete(StageDir, true); } catch { }
        Staged = null;
        return true;
    }
}
