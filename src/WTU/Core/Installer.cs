using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using WTU.Ui;

namespace WTU.Core;

/// <summary>A command that has to run with admin rights, collected so several run under one UAC prompt.</summary>
public sealed record ElevatedCommand(string Exe, string Args, string? ExeSha256 = null);

/// <summary>An installer that is downloaded and ready to run.</summary>
public sealed record PreparedInstall(ToolManifest Manifest, string Scope, ElevatedCommand Command, string? Version);

/// <summary>
/// Installs, updates and uninstalls tools.
/// Portable tools go to Tools\&lt;id&gt; (addons to Addons\&lt;id&gt;) and get a Start Menu shortcut plus an HKCU
/// Settings › Apps entry. Installers run silently; WTU diffs the Uninstall registry before/after to learn how to
/// remove the program again. Only machine-wide installers are elevated, and they can be batched behind one prompt.
/// </summary>
public sealed class Installer(AppPaths paths, Settings settings, Catalog catalog, InstallDb db, GitHub github)
{
    /// <summary>Tools found on the PC that WTU did not install (by id).</summary>
    public Dictionary<string, InstalledTool> External { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Latest known versions (by id), filled by <see cref="CheckUpdatesAsync"/>.</summary>
    public Dictionary<string, string> Latest { get; } = new(StringComparer.OrdinalIgnoreCase);
    public event Action? StateChanged;

    // ---------- policy ----------

    /// <summary>Non-admin mode: admin-only tools and features are hidden/disabled. Automatic when the user can't elevate.</summary>
    public bool NonAdminMode => settings.NonAdminMode ?? !WinIntegration.CanElevate;

    public string DefaultScope(ToolManifest m) => m.SupportsUserScope ? "user" : "machine";

    public IEnumerable<string> AllowedScopes(ToolManifest m)
    {
        if (m.IsPortable) { yield return "user"; yield break; }
        if (m.SupportsUserScope) yield return "user";
        if (m.SupportsMachineScope && !NonAdminMode) yield return "machine";
    }

    /// <summary>Why this tool can't be installed right now, or null.</summary>
    public string? Blocked(ToolManifest m)
    {
        if (NonAdminMode && m.InstallNeedsAdmin) return "Needs admin rights to install. Not available in Non-admin mode.";
        if (NonAdminMode && m.Install.RunAsAdmin) return "Needs admin rights to run. Not available in Non-admin mode.";
        if (m.Install.Kind == InstallKind.Winget && !WingetAvailable) return "Needs winget (App Installer from the Microsoft Store).";
        return null;
    }

    public InstalledTool? StateOf(string id) => db.Get(id) ?? (External.TryGetValue(id, out var e) ? e : null);

    public bool HasUpdate(string id, out string? latest)
    {
        latest = null;
        var t = db.Get(id);
        if (t == null || !Latest.TryGetValue(id, out var l)) return false;
        latest = l;
        return Versions.IsComparable(t.Version) && Versions.IsComparable(l) && Versions.Compare(l, t.Version) > 0;
    }

    public static bool WingetAvailable { get; } = FindOnPath("winget.exe") != null;

    // ---------- resolve + download ----------

    public async Task<ResolvedDownload> ResolveAsync(ToolManifest m, string scope, CancellationToken ct)
    {
        bool machine = scope == "machine";
        var s = m.Source;
        switch (s.Type)
        {
            case SourceType.Github:
                var pattern = machine && s.MachineAssetPattern != null ? s.MachineAssetPattern : s.AssetPattern;
                var r = await github.ResolveLatestAsync(s.Repo!, pattern, ct);
                return r with { Sha256 = m.Sha256 ?? r.Sha256 };
            case SourceType.Url:
                var url = machine && s.MachineUrl != null ? s.MachineUrl : s.Url!;
                return new ResolvedDownload(url, await Net.ResolveFileNameAsync(url, ct), s.Version ?? "latest", m.Sha256);
            default:
                return new ResolvedDownload("", "", s.Version ?? "", null); // winget downloads itself
        }
    }

    private async Task<(string file, ResolvedDownload res)> DownloadAsync(ToolManifest m, string scope, IProgress<JobProgress> p, Action<string> log, CancellationToken ct)
    {
        p.Report(new(0, "Finding the latest version…"));
        var res = await ResolveAsync(m, scope, ct);
        log($"Source: {res.Url}");
        log($"Version: {res.Version}");
        var file = Path.Combine(paths.Downloads, AppPaths.SafeName(m.Id), res.FileName);
        p.Report(new(0, $"Downloading {res.FileName}…"));
        await Net.DownloadAsync(res.Url, file, new Progress<double>(f => p.Report(new(f * 0.7, $"Downloading {res.FileName}… {f:P0}"))), ct);
        if (res.Sha256 != null)
        {
            p.Report(new(0.72, "Verifying checksum…"));
            Net.Verify(file, res.Sha256);
            log("SHA-256 verified.");
        }
        else log("No checksum published for this download; skipped verification.");
        return (file, res);
    }

    // ---------- install ----------

    /// <summary>Installs (or updates) a tool. Machine-scope installs need <paramref name="elevatedRunner"/> when WTU isn't elevated.</summary>
    public async Task InstallAsync(ToolManifest m, string scope, IProgress<JobProgress> p, Action<string> log, CancellationToken ct,
                                   Func<List<ElevatedCommand>, CancellationToken, Task<int[]>>? elevatedRunner = null)
    {
        if (Blocked(m) is { } why) throw new InvalidOperationException(why);
        if (!AllowedScopes(m).Contains(scope)) throw new InvalidOperationException($"{m.Name} can't be installed with scope '{scope}' here.");
        log($"Installing {m.Name} ({(m.IsPortable ? "portable" : "non-portable")}, {scope} scope)");

        if (m.IsPortable)
        {
            var (file, res) = await DownloadAsync(m, scope, p, log, ct);
            await InstallPortableAsync(m, file, res.Version, p, log);
        }
        else
        {
            await InstallWithInstallerAsync(m, scope, p, log, ct, elevatedRunner);
        }
        CleanDownloads(m.Id);
        StateChanged?.Invoke();
    }

    private Task InstallPortableAsync(ToolManifest m, string file, string version, IProgress<JobProgress> p, Action<string> log)
    {
        var dir = paths.ToolDir(m.Id, m.IsAddon);
        Directory.CreateDirectory(dir);
        bool restart = StopRunning(m.Name, m.Install.StopArgs, dir, log);
        p.Report(new(0.75, "Unpacking…"));
        bool isZip = file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        if (isZip)
        {
            var tmp = Path.Combine(paths.Downloads, AppPaths.SafeName(m.Id), "_extract");
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            ZipFile.ExtractToDirectory(file, tmp);
            // Many zips wrap everything in one top folder; flatten it.
            var src = tmp;
            while (Directory.GetFiles(src).Length == 0 && Directory.GetDirectories(src) is { Length: 1 } only) src = only[0];
            // Copy over the existing folder (an update keeps the tool's own settings files).
            CopyTree(src, dir);
            Directory.Delete(tmp, true);
            log($"Extracted to {dir}");
        }
        else
        {
            var name = m.Install.Launch ?? Path.GetFileName(file);
            File.Copy(file, Path.Combine(dir, name), true);
            log($"Copied to {Path.Combine(dir, name)}");
        }

        var launch = FindPortableLaunch(m, dir);
        var t = new InstalledTool
        {
            Id = m.Id, Name = m.Name, Version = version, Kind = m.Install.Kind, Portable = true, Scope = "user",
            InstallDir = dir, LaunchPath = launch, RunAsAdmin = m.Install.RunAsAdmin, Origin = m.Origin,
        };
        if (settings.RegisteredWithWindows) RegisterPortable(m, t, log);
        db.Upsert(t);
        if (restart && launch != null && !m.Install.RunAsAdmin)
        {
            try { Process.Start(new ProcessStartInfo(launch) { UseShellExecute = true, WorkingDirectory = dir }); log($"Restarted {m.Name}."); }
            catch (Exception ex) { log($"Couldn't restart {m.Name}: {ex.Message}"); }
        }
        p.Report(new(1, "Installed."));
        return Task.CompletedTask;
    }

    /// <summary>
    /// An update can't replace the files of a tool that is running (tray apps run all the time). Asks running copies from
    /// <paramref name="dir"/> to quit: the manifest's stop arguments if it has them, otherwise a window close. Returns true
    /// when something was stopped (so it gets started again afterwards); throws when it won't quit.
    /// </summary>
    private static bool StopRunning(string name, string? stopArgs, string dir, Action<string> log)
    {
        static List<Process> Running(string dir)
        {
            var root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            var list = new List<Process>();
            foreach (var pr in Process.GetProcesses())
            {
                try { if (pr.MainModule?.FileName is { } f && f.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { list.Add(pr); continue; } }
                catch { /* other users' / elevated processes */ }
                pr.Dispose();
            }
            return list;
        }
        var running = Running(dir);
        if (running.Count == 0) return false;
        log($"{name} is running; asking it to quit first.");
        var exe = running[0].MainModule!.FileName;
        if (!string.IsNullOrWhiteSpace(stopArgs))
        {
            try { using var s = Process.Start(new ProcessStartInfo(exe, stopArgs) { UseShellExecute = false, CreateNoWindow = true }); s?.WaitForExit(10_000); }
            catch (Exception ex) { log($"Stop command failed: {ex.Message}"); }
        }
        else foreach (var pr in running) { try { pr.CloseMainWindow(); } catch { } }
        var deadline = DateTime.UtcNow.AddSeconds(10);
        foreach (var pr in running)
        {
            try { pr.WaitForExit((int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds)); } catch { }
        }
        if (Running(dir) is { Count: > 0 } still)
        {
            foreach (var pr in still) pr.Dispose();
            throw new InvalidOperationException($"{name} is still running. Quit it (check the notification area) and try again.");
        }
        log($"{name} closed.");
        return true;
    }

    /// <summary>Start Menu shortcut + Settings › Apps entry for a portable tool.</summary>
    public void RegisterPortable(ToolManifest m, InstalledTool t, Action<string>? log = null)
    {
        if (t.LaunchPath != null && File.Exists(t.LaunchPath))
        {
            var lnk = Path.Combine(WinIntegration.ToolsMenuFolder, AppPaths.SafeName(m.Name) + ".lnk");
            WinIntegration.CreateShortcut(lnk, t.LaunchPath, null, Path.GetDirectoryName(t.LaunchPath), t.LaunchPath, m.Description);
            t.ShortcutPath = lnk;
            log?.Invoke($"Start Menu shortcut: {lnk}");
        }
        var key = WinIntegration.ToolKey(m.Id);
        WinIntegration.RegisterUninstall(new WinIntegration.AppRegistration(
            key, m.Name + (m.IsAddon ? " (WTU addon)" : " (WTU portable)"), t.Version ?? "", m.Publisher ?? "Unknown",
            t.InstallDir!, t.LaunchPath ?? paths.Exe,
            $"\"{paths.Exe}\" --uninstall {m.Id}", $"\"{paths.Exe}\" --uninstall {m.Id} --quiet",
            m.Homepage, WinIntegration.DirSize(t.InstallDir!)));
        t.OwnUninstallKey = key;
        log?.Invoke("Listed in Settings › Apps.");
    }

    public static void UnregisterPortable(InstalledTool t)
    {
        WinIntegration.DeleteFileQuiet(t.ShortcutPath);
        if (t.OwnUninstallKey != null) WinIntegration.UnregisterUninstall(t.OwnUninstallKey);
        t.ShortcutPath = null;
        t.OwnUninstallKey = null;
    }

    private static string? FindPortableLaunch(ToolManifest m, string dir)
    {
        if (m.Install.Launch is { } l)
        {
            var direct = Path.Combine(dir, l);
            if (File.Exists(direct)) return direct;
            var found = Directory.EnumerateFiles(dir, Path.GetFileName(l), SearchOption.AllDirectories).FirstOrDefault();
            if (found != null) return found;
        }
        // Prefer x64 builds over arm/x86 ones, shallow over deep, newest first (an update may leave an older exe next to it).
        var exes = Directory.EnumerateFiles(dir, "*.exe", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(Path.GetFileName(f), "(?i)unins|uninstall|update|crash|helper|vc_?redist|createdump"))
            .Where(f => !Regex.IsMatch(Path.GetRelativePath(dir, f), @"(?i)(^|[\\_-])(arm64|arm|x86|i386|win32)([\\_.-]|$)"))
            .OrderBy(f => f.Count(c => c == '\\')).ThenByDescending(File.GetLastWriteTimeUtc).ToList();
        string key = Regex.Replace(m.Id, "[^a-z0-9]", "", RegexOptions.IgnoreCase);
        return exes.FirstOrDefault(f => Regex.Replace(Path.GetFileNameWithoutExtension(f), "[^a-z0-9]", "", RegexOptions.IgnoreCase)
                                           .Contains(key, StringComparison.OrdinalIgnoreCase))
               ?? exes.FirstOrDefault();
    }

    /// <summary>The command line that installs <paramref name="file"/> silently.</summary>
    public static ElevatedCommand InstallerCommand(ToolManifest m, string scope, string file)
    {
        m.Install.SilentArgs.TryGetValue(scope, out var extra);
        extra ??= "";
        switch (m.Install.Kind)
        {
            case InstallKind.Msi:
                var scopeArgs = scope == "user" ? "ALLUSERS=2 MSIINSTALLPERUSER=1" : "ALLUSERS=1";
                return new("msiexec.exe", $"/i \"{file}\" /qn /norestart {scopeArgs} {extra}".Trim());
            case InstallKind.Winget:
                return new(FindOnPath("winget.exe") ?? "winget.exe",
                    $"install --id {m.Source.WingetId} --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity --scope {scope} {extra}".Trim());
            default:
                return new(file, extra);
        }
    }

    private async Task InstallWithInstallerAsync(ToolManifest m, string scope, IProgress<JobProgress> p, Action<string> log, CancellationToken ct,
                                                 Func<List<ElevatedCommand>, CancellationToken, Task<int[]>>? elevatedRunner)
    {
        var prep = await PrepareInstallerAsync(m, scope, p, log, ct);
        var cmd = prep.Command;
        var version = prep.Version;
        bool machine = scope == "machine";
        var before = WinIntegration.SnapshotUninstall();

        p.Report(new(0.78, machine ? "Installing (admin)…" : "Installing…"));
        log($"Running: {Path.GetFileName(cmd.Exe)} {cmd.Args}");
        int code;
        if (machine && !WinIntegration.IsElevated)
        {
            if (elevatedRunner != null) code = (await elevatedRunner([cmd], ct))[0];
            else code = await WinIntegration.RunAsync(cmd.Exe, cmd.Args, elevate: true, ct);
        }
        else
        {
            try { code = await WinIntegration.RunAsync(cmd.Exe, cmd.Args, elevate: false, ct); }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740)
            { throw new InvalidOperationException($"{m.Name}'s installer demands admin rights even for a per-user install."); }
        }
        CheckExitCode(m, code, log);

        p.Report(new(0.95, "Registering…"));
        await RecordInstallerResultAsync(m, scope, version, before, log, ct);
        p.Report(new(1, "Installed."));
    }

    /// <summary>Downloads an installer and builds its silent command line (no changes to the PC yet).</summary>
    public async Task<PreparedInstall> PrepareInstallerAsync(ToolManifest m, string scope, IProgress<JobProgress> p, Action<string> log, CancellationToken ct)
    {
        string file = "";
        var version = m.Source.Version;
        string? sha = null;
        if (m.Install.Kind != InstallKind.Winget)
        {
            var (f, res) = await DownloadAsync(m, scope, p, log, ct);
            file = f; version = res.Version;
            sha = Net.Sha256Of(f);
        }
        var cmd = InstallerCommand(m, scope, file);
        if (cmd.Exe == file) cmd = cmd with { ExeSha256 = sha };
        // winget install does nothing for a package that is already there: updates go through winget upgrade.
        if (m.Install.Kind == InstallKind.Winget && db.Get(m.Id) != null)
            cmd = cmd with { Args = $"upgrade --id {m.Source.WingetId} --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity" };
        return new PreparedInstall(m, scope, cmd, version);
    }

    public static void CheckExitCode(ToolManifest m, int code, Action<string> log)
    {
        log($"Installer exit code: {code}");
        if (code is 3010 or 1641) { log("A restart is needed to finish the installation."); return; } // success, reboot required
        if (code == 0) return;
        if (m.Install.Kind == InstallKind.Winget && (uint)code is 0x8A15002B or 0x8A150061) return; // winget: no newer version / already installed
        throw new InvalidOperationException($"The installer failed (exit code {code}).");
    }

    public void CleanDownloadsFor(string id) => CleanDownloads(id);
    public void NotifyChanged() => StateChanged?.Invoke();

    /// <summary>After an installer ran: find its Settings › Apps entry and remember how to remove it.</summary>
    public async Task RecordInstallerResultAsync(ToolManifest m, string scope, string? version, Dictionary<string, UninstallEntry> before,
                                                 Action<string> log, CancellationToken ct)
    {
        var after = WinIntegration.SnapshotUninstall();
        var changed = after.Values.Where(e => !before.TryGetValue(e.KeyPath, out var b) || b.DisplayVersion != e.DisplayVersion).ToList();
        var entry = PickEntry(m, changed) ?? PickEntry(m, after.Values); // re-install of an existing version: no diff
        var t = new InstalledTool
        {
            Id = m.Id, Name = m.Name, Kind = m.Install.Kind, Portable = false, Scope = scope, Version = version,
            RunAsAdmin = m.Install.RunAsAdmin, Origin = m.Origin, WingetId = m.Source.WingetId,
        };
        if (entry != null)
        {
            log($"Found in Settings › Apps: {entry.DisplayName} {entry.DisplayVersion} ({entry.KeyPath})");
            t.UninstallKeyPath = entry.KeyPath;
            t.UninstallCommand = entry.UninstallString;
            t.QuietUninstallCommand = entry.QuietUninstallString;
            t.InstallDir = entry.InstallLocation;
            t.Version = entry.DisplayVersion ?? version;
            if (entry.IsMachine) t.Scope = "machine";
        }
        else if (m.Install.Kind == InstallKind.Winget)
        {
            t.Version = await WingetVersionAsync(m.Source.WingetId!, ct) ?? version;
        }
        else log("Warning: the installer did not create a Settings › Apps entry WTU could find. Uninstall will need to be done manually.");
        t.LaunchPath = FindInstalledLaunch(m, entry);
        db.Upsert(t);
    }

    public static UninstallEntry? PickEntry(ToolManifest m, IEnumerable<UninstallEntry> entries)
    {
        var list = entries.ToList();
        if (m.Detect?.DisplayNameRegex is { } rx)
        {
            var r = new Regex(rx, RegexOptions.IgnoreCase);
            return list.FirstOrDefault(e => r.IsMatch(e.DisplayName));
        }
        return list.FirstOrDefault(e => e.DisplayName.StartsWith(m.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static string? FindInstalledLaunch(ToolManifest m, UninstallEntry? e)
    {
        var l = m.Install.Launch;
        if (l == null) return null;
        var expanded = Environment.ExpandEnvironmentVariables(l);
        if (Path.IsPathRooted(expanded)) return File.Exists(expanded) ? expanded : null;
        var roots = new List<string?>
        {
            e?.InstallLocation,
            e?.DisplayIcon is { } ic ? Path.GetDirectoryName(WinIntegration.SplitCommand(ic.Split(',')[0]).exe) : null,
        };
        foreach (var r in roots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)))
        {
            var direct = Path.Combine(r!, expanded);
            if (File.Exists(direct)) return direct;
            try
            {
                var f = Directory.EnumerateFiles(r!, Path.GetFileName(expanded), new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).FirstOrDefault();
                if (f != null) return f;
            }
            catch { }
        }
        // App execution aliases (wt.exe) and PATH entries resolve through the shell.
        return FindOnPath(expanded) ?? (m.Install.Kind == InstallKind.Winget ? expanded : null);
    }

    // ---------- uninstall ----------

    public async Task UninstallAsync(string id, IProgress<JobProgress> p, Action<string> log, CancellationToken ct)
    {
        var t = StateOf(id) ?? throw new InvalidOperationException($"{id} is not installed.");
        log($"Uninstalling {t.Name}");
        if (t.Portable)
        {
            p.Report(new(0.2, "Removing files…"));
            if (t.InstallDir != null && Directory.Exists(t.InstallDir))
                StopRunning(t.Name, catalog.Find(t.Id)?.Install.StopArgs, t.InstallDir, log);
            UnregisterPortable(t);
            if (t.InstallDir != null && Directory.Exists(t.InstallDir))
            {
                try { Directory.Delete(t.InstallDir, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { throw new IOException($"Some files are in use. Close {t.Name} and try again. ({ex.Message})"); }
            }
            log("Files, shortcut and Settings › Apps entry removed.");
        }
        else if (t.Kind == InstallKind.Winget && t.WingetId != null && t.UninstallCommand == null)
        {
            p.Report(new(0.3, "Uninstalling with winget…"));
            int code = await WinIntegration.RunAsync(FindOnPath("winget.exe") ?? "winget.exe",
                $"uninstall --id {t.WingetId} --exact --silent --disable-interactivity", t.MachineWide, ct);
            log($"winget exit code: {code}");
            if (code != 0) throw new InvalidOperationException($"winget could not uninstall it (exit code {code}).");
        }
        else
        {
            if (t.MachineWide && NonAdminMode) throw new InvalidOperationException("This program was installed for all users; removing it needs admin rights (disabled in Non-admin mode).");
            var cmd = t.QuietUninstallCommand ?? MakeQuiet(t.UninstallCommand) ?? throw new InvalidOperationException("No uninstall command is known for this program. Remove it from Settings › Apps.");
            var (exe, args) = WinIntegration.SplitCommand(cmd);
            p.Report(new(0.3, t.MachineWide ? "Running the uninstaller (admin)…" : "Running the uninstaller…"));
            log($"Running: {Path.GetFileName(exe)} {args}");
            int code = await WinIntegration.RunAsync(exe, args, t.MachineWide, ct);
            log($"Uninstaller exit code: {code}");
            // Some uninstallers hand off to a copy of themselves and exit at once: wait for the entry to disappear.
            for (int i = 0; i < 60 && t.UninstallKeyPath != null && WinIntegration.SnapshotUninstall().ContainsKey(t.UninstallKeyPath); i++)
                await Task.Delay(1000, ct);
            if (t.UninstallKeyPath != null && WinIntegration.SnapshotUninstall().ContainsKey(t.UninstallKeyPath))
                throw new InvalidOperationException("The uninstaller finished but the program is still listed in Settings › Apps.");
        }
        db.Remove(id);
        External.Remove(id);
        p.Report(new(1, "Uninstalled."));
        StateChanged?.Invoke();
    }

    /// <summary>Adds the usual silent switches for MSI, Inno Setup and NSIS uninstallers.</summary>
    public static string? MakeQuiet(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        if (cmd.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
            return Regex.Replace(cmd, @"(?i)/I\s*\{", "/X{") + " /qn /norestart";
        var exe = Path.GetFileName(WinIntegration.SplitCommand(cmd).exe).ToLowerInvariant();
        if (Regex.IsMatch(exe, @"^unins\d{3}\.exe$")) return cmd + " /VERYSILENT /NORESTART /SUPPRESSMSGBOXES";   // Inno Setup
        if (exe is "uninstall.exe" or "uninst.exe") return cmd + " /S";                                                // NSIS
        return cmd; // unknown: the uninstaller shows its own UI
    }

    // ---------- detection + updates ----------

    /// <summary>Finds catalog tools that are already on this PC but weren't installed by WTU.</summary>
    public async Task DetectExternalAsync(CancellationToken ct = default)
    {
        var snap = await Task.Run(WinIntegration.SnapshotUninstall, ct);
        var found = new Dictionary<string, InstalledTool>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in catalog.Tools)
        {
            if (db.Get(m.Id) != null) continue;
            if (m.Detect?.DisplayNameRegex != null && PickEntry(m, snap.Values) is { } e)
            {
                found[m.Id] = new InstalledTool
                {
                    Id = m.Id, Name = m.Name, Kind = m.Install.Kind, Portable = false, External = true,
                    Version = e.DisplayVersion, Scope = e.IsMachine ? "machine" : "user", UninstallKeyPath = e.KeyPath,
                    UninstallCommand = e.UninstallString, QuietUninstallCommand = e.QuietUninstallString,
                    InstallDir = e.InstallLocation, LaunchPath = FindInstalledLaunch(m, e), Origin = m.Origin,
                };
            }
            else if (m.Detect?.Path is { } dp && File.Exists(Environment.ExpandEnvironmentVariables(dp)))
            {
                found[m.Id] = new InstalledTool { Id = m.Id, Name = m.Name, Kind = m.Install.Kind, External = true, LaunchPath = Environment.ExpandEnvironmentVariables(dp) };
            }
        }
        if (WingetAvailable)
        {
            foreach (var m in catalog.Tools.Where(m => m.Install.Kind == InstallKind.Winget && db.Get(m.Id) == null && !found.ContainsKey(m.Id)))
            {
                if (await WingetVersionAsync(m.Source.WingetId!, ct) is { } v)
                    found[m.Id] = new InstalledTool { Id = m.Id, Name = m.Name, Kind = InstallKind.Winget, External = true, Version = v, WingetId = m.Source.WingetId, LaunchPath = FindInstalledLaunch(m, null) };
            }
        }
        External = found;
        StateChanged?.Invoke();
    }

    /// <summary>Looks up the latest version of every installed tool (GitHub responses are ETag-cached).</summary>
    public async Task<List<string>> CheckUpdatesAsync(CancellationToken ct = default)
    {
        var errors = new List<string>();
        foreach (var t in db.Items.ToList())
        {
            var m = catalog.Find(t.Id);
            if (m == null) continue;
            try
            {
                if (m.Source.Type == SourceType.Winget)
                {
                    if (WingetAvailable && await WingetLatestAsync(m.Source.WingetId!, ct) is { } wv) Latest[t.Id] = wv;
                }
                else Latest[t.Id] = (await ResolveAsync(m, t.Scope, ct)).Version;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"{t.Name}: {ex.Message}"); }
        }
        LastUpdateCheck = DateTime.Now;
        StateChanged?.Invoke();
        return errors;
    }

    public DateTime? LastUpdateCheck { get; private set; }

    /// <summary>Installed tools with a newer version available.</summary>
    public List<InstalledTool> Updatable() => db.Items.Where(t => HasUpdate(t.Id, out _)).ToList();

    /// <summary>The version winget would install now ("Version:" in winget show).</summary>
    public static async Task<string?> WingetLatestAsync(string wingetId, CancellationToken ct)
    {
        var exe = FindOnPath("winget.exe");
        if (exe == null) return null;
        try
        {
            var psi = new ProcessStartInfo(exe, $"show --id {wingetId} --exact --disable-interactivity --accept-source-agreements")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            using var proc = Process.Start(psi)!;
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0) return null;
            var m = Regex.Match(output, @"^\s*Version:\s*(\S+)", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }

    public static async Task<string?> WingetVersionAsync(string wingetId, CancellationToken ct)
    {
        var exe = FindOnPath("winget.exe");
        if (exe == null) return null;
        try
        {
            var psi = new ProcessStartInfo(exe, $"list --id {wingetId} --exact --disable-interactivity --accept-source-agreements")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            using var proc = Process.Start(psi)!;
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0) return null;
            var line = output.Split('\n').FirstOrDefault(l => l.Contains(wingetId, StringComparison.OrdinalIgnoreCase));
            if (line == null) return null;
            var after = line[(line.IndexOf(wingetId, StringComparison.OrdinalIgnoreCase) + wingetId.Length)..].Trim();
            return after.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        catch { return null; }
    }

    // ---------- misc ----------

    public void Launch(InstalledTool t)
    {
        if (t.LaunchPath == null) throw new InvalidOperationException($"WTU doesn't know how to start {t.Name}. Use the Start Menu.");
        WinIntegration.Open(t.LaunchPath, elevate: t.RunAsAdmin && !WinIntegration.IsElevated);
    }

    private void CleanDownloads(string id)
    {
        try { var d = Path.Combine(paths.Downloads, AppPaths.SafeName(id)); if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
    }

    private static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src)) CopyTree(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    public static string? FindOnPath(string exe)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps"));
        foreach (var d in dirs)
        {
            try { var f = Path.Combine(d.Trim(), exe); if (File.Exists(f)) return f; } catch { }
        }
        return null;
    }
}
