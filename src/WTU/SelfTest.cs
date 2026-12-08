using System.Diagnostics;
using System.Text;
using WTU.Core;
using WTU.Core.Search;
using WTU.Ui;

namespace WTU;

/// <summary>
/// WTU.exe --selftest --root &lt;temp dir&gt; [--out file] [--offline] [--model &lt;dir with model&gt;]
/// Runs against a throw-away root and a throw-away Start Menu folder. Exit code = number of failures.
/// </summary>
public static class SelfTest
{
    private static readonly StringBuilder Log = new();
    private static int _fail, _pass;

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _pass++; else _fail++;
        Log.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail != null ? "  — " + detail : "")}");
    }

    /// <summary>Runs async code off the UI thread: blocking on it from the dispatcher thread would deadlock.</summary>
    private static T Sync<T>(Func<Task<T>> f) => Task.Run(f).GetAwaiter().GetResult();
    private static void Sync(Func<Task> f) => Task.Run(f).GetAwaiter().GetResult();

    private static void Try(string name, Action a)
    {
        try { a(); }
        catch (Exception ex) { Check(name, false, ex.GetType().Name + ": " + ex.Message); }
    }

    public static int Run(string[] args)
    {
        var paths = App.Paths;
        bool offline = App.HasArg("--offline");
        paths.EnsureStructure();
        App.InitServices(paths);
        var settings = App.Settings;
        settings.AttachTo(paths);
        settings.RegisteredWithWindows = true;
        WinIntegration.StartMenuPrograms = Path.Combine(paths.Root, "_startmenu");
        Log.AppendLine($"WTU self-test · root {paths.Root} · elevated={WinIntegration.IsElevated} canElevate={WinIntegration.CanElevate}");

        if (App.ArgValue("--expect-can-elevate") is { } exp)
            Check("admin detection matches this account", WinIntegration.CanElevate == (exp == "true"), $"CanElevate={WinIntegration.CanElevate}");

        // ---------- catalog + tags ----------
        Try("catalog", () =>
        {
            var c = App.Catalog;
            Check("seed catalog loads without problems", c.Tools.Count >= 14 && c.Problems.Count == 0, $"{c.Tools.Count} tools, problems: {string.Join("; ", c.Problems)}");
            var ev = c.Find("everything")!; var sz = c.Find("7zip")!; var pt = c.Find("powertoys")!; var ru = c.Find("rufus")!; var wt = c.Find("windows-terminal")!;
            Check("Everything = portable, no admin", ev.IsPortable && !ev.NeedsAdmin);
            Check("7-Zip = non-portable, needs admin", !sz.IsPortable && sz.InstallNeedsAdmin && sz.NeedsAdmin);
            Check("PowerToys = non-portable, user scope, no admin", !pt.IsPortable && pt.SupportsUserScope && pt.SupportsMachineScope && !pt.NeedsAdmin);
            Check("Rufus = portable but runs as admin", ru.IsPortable && ru.NeedsAdmin && !ru.InstallNeedsAdmin);
            Check("Windows Terminal = winget, user scope", wt.Install.Kind == InstallKind.Winget && !wt.NeedsAdmin);

            // library structure: every built-in tool sits in a known category and a subcategory with at least two picks
            var seed = c.Tools.Where(t => t.Origin == "seed").ToList();
            var noSub = seed.Where(t => t.Subcategory == null || ToolVisuals.CategoryRank(t.Category) >= ToolVisuals.CategoryOrder.Length).Select(t => t.Id).ToList();
            Check("every seed tool has a known category and a subcategory", noSub.Count == 0, string.Join(",", noSub));
            var thin = seed.GroupBy(t => t.Category + " › " + t.Subcategory).Where(g => g.Count() < 2).Select(g => g.Key).ToList();
            Check("every subcategory offers at least two tools", thin.Count == 0, string.Join("; ", thin));
            Check("library is broad (≥ 12 categories, ≥ 35 subcategories)",
                seed.Select(t => t.Category).Distinct().Count() >= 12 && seed.Select(t => t.Category + t.Subcategory).Distinct().Count() >= 35,
                $"{seed.Select(t => t.Category).Distinct().Count()} categories, {seed.Select(t => t.Category + t.Subcategory).Distinct().Count()} subcategories");
        });

        // ---------- self-update staging ----------
        Try("self-update", () =>
        {
            var dir = Path.Combine(paths.Data, "update");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "WTU.exe"), "stub");
            File.WriteAllText(Path.Combine(dir, "version.txt"), "99.0.0");
            File.WriteAllText(paths.Exe + ".old", "old");
            var u = new SelfUpdate(paths, settings, App.GitHub);
            u.Initialize();
            Check("a staged newer WTU version is picked up", u.Staged == "99.0.0");
            Check("the previous exe (.old) is cleaned up", !File.Exists(paths.Exe + ".old"));
            Check("only a WTU started from its own folder replaces itself", !u.CanApply && !u.Apply());
            File.WriteAllText(Path.Combine(dir, "version.txt"), "0.0.1");
            u = new SelfUpdate(paths, settings, App.GitHub);
            u.Initialize();
            Check("a staged older version is discarded", u.Staged == null && !Directory.Exists(dir));
            Check("default update repo", u.Repo == SelfUpdate.DefaultRepo);
        });

        // ---------- non-admin mode ----------
        Try("non-admin", () =>
        {
            var inst = App.Installer; var c = App.Catalog;
            settings.NonAdminMode = true;
            Check("Non-admin mode blocks admin-only installs", inst.Blocked(c.Find("7zip")!) != null);
            Check("Non-admin mode blocks run-as-admin tools", inst.Blocked(c.Find("rufus")!) != null);
            Check("Non-admin mode allows portable tools", inst.Blocked(c.Find("everything")!) == null);
            Check("Non-admin mode offers only user scope", inst.AllowedScopes(c.Find("powertoys")!).SequenceEqual(["user"]));
            settings.NonAdminMode = false;
            Check("Admin mode offers both scopes", inst.AllowedScopes(c.Find("powertoys")!).SequenceEqual(["user", "machine"]));
            Check("Admin mode allows 7-Zip", inst.Blocked(c.Find("7zip")!) == null);
            settings.NonAdminMode = null;
        });

        // ---------- helpers ----------
        Try("helpers", () =>
        {
            Check("version compare 4.10 > 4.9", Versions.Compare("4.10", "4.9") > 0);
            Check("version compare v8.9.9.1 > 8.9.9", Versions.Compare("v8.9.9.1", "8.9.9") > 0);
            Check("version compare equal", Versions.Compare("1.4.1.1026", "1.4.1.1026") == 0);
            Check("'latest' isn't comparable", !Versions.IsComparable("latest"));
            Check("MakeQuiet MSI", Installer.MakeQuiet("MsiExec.exe /I{ABC}") == "MsiExec.exe /X{ABC} /qn /norestart");
            Check("MakeQuiet Inno", Installer.MakeQuiet("\"C:\\X\\unins000.exe\"")!.EndsWith("/VERYSILENT /NORESTART /SUPPRESSMSGBOXES"));
            var (exe, a) = WinIntegration.SplitCommand("\"C:\\Program Files\\App\\uninst.exe\" /S");
            Check("SplitCommand quoted", exe == "C:\\Program Files\\App\\uninst.exe" && a == "/S");
            Check("NormalizeRepo URL", Catalog.NormalizeRepo("https://github.com/owner/repo.git/") == "owner/repo");
            var m = App.Catalog.Find("git")!;
            var entries = new[]
            {
                new UninstallEntry("HKCU\\x", false, "GitHub Desktop", "3.0", null, "a", null, null, null),
                new UninstallEntry("HKLM\\Git_is1", true, "Git", "2.56.1", null, "b", null, null, null),
            };
            Check("installer diff picks the right entry", Installer.PickEntry(m, entries)?.KeyPath == "HKLM\\Git_is1");
            var cmd = Installer.InstallerCommand(App.Catalog.Find("powertoys")!, "user", "C:\\d\\setup.exe");
            Check("silent args per scope", cmd.Exe == "C:\\d\\setup.exe" && cmd.Args == "/quiet /norestart");
            Check("logo renders", Logo.RenderPng(32).Length > 200);
        });

        // ---------- network: GitHub + real portable install ----------
        if (!offline)
        {
            Try("github", () =>
            {
                var r = Sync(() => App.GitHub.ResolveLatestAsync("notepad-plus-plus/notepad-plus-plus", "^npp\\.[\\d.]+\\.portable\\.x64\\.zip$", CancellationToken.None));
                Check("GitHub resolves Notepad++ portable asset", r.FileName.EndsWith(".zip") && Versions.IsComparable(r.Version), $"{r.FileName} v{r.Version}");
                Check("GitHub asset has a SHA-256 digest", r.Sha256?.StartsWith("sha256:") == true, r.Sha256);
                var z = Sync(() => App.GitHub.ResolveLatestAsync("ip7z/7zip", null, CancellationToken.None));
                Check("addon without asset pattern falls back to the source zip", z.Url.Contains("zipball"), z.Url);
                var none = Sync(async () => { try { await App.GitHub.ResolveLatestAsync("ip7z/7zip", "^does-not-exist$", CancellationToken.None); return null; } catch (Exception ex) { return ex.Message; } });
                Check("a pattern no release matches fails with a clear message", none?.Contains("No recent release") == true, none);
            });

            Try("health check", () =>
            {
                var ids = new[] { "everything", "wiztree", "grepwin", "windows-terminal" };
                var res = Sync(() => HealthCheck.RunAsync(App.Installer, ids.Select(i => App.Catalog.Find(i)!)));
                Check("source health check passes for url, github and winget tools", res.All(r => r.Error == null), string.Join("; ", res.Where(r => r.Error != null).Select(r => r.Tool.Id + ": " + r.Error)));
                var bad = JsonSerializer.Deserialize<ToolManifest>(JsonSerializer.Serialize(App.Catalog.Find("everything"), Settings.Json), Settings.Json)!;
                bad.Source.Url = "https://www.voidtools.com/does-not-exist-wtu.zip";
                Check("health check reports a dead link", Sync(() => HealthCheck.CheckAsync(App.Installer, bad, CancellationToken.None)).Error != null);
                if (Installer.WingetAvailable)
                {
                    var wv = Sync(() => Installer.WingetLatestAsync("Microsoft.WindowsTerminal", CancellationToken.None));
                    Check("winget reports the latest version for update checks", Versions.IsComparable(wv), wv);
                }
            });

            Try("portable install", () =>
            {
                var src = App.Catalog.Find("everything")!;
                var json = JsonSerializer.Serialize(src, Settings.Json);
                var m = JsonSerializer.Deserialize<ToolManifest>(json, Settings.Json)!;
                m.Id = "wtu-selftest-everything"; m.Name = "WTU Selftest Everything";
                var log = new List<string>();
                Sync(() => App.Installer.InstallAsync(m, "user", new Progress<JobProgress>(), log.Add, CancellationToken.None));
                var t = App.Db.Get(m.Id);
                Check("portable install recorded", t != null && t.Portable && t.Version == "1.4.1.1026");
                Check("files extracted into Tools\\<id>", t?.LaunchPath != null && File.Exists(t.LaunchPath), t?.LaunchPath);
                Check("Start Menu shortcut created", t?.ShortcutPath != null && File.Exists(t.ShortcutPath), t?.ShortcutPath);
                Check("Settings › Apps entry created", WinIntegration.HasUserUninstallKey(WinIntegration.ToolKey(m.Id)));
                Check("checksum was verified", log.Any(l => l.Contains("SHA-256 verified")));
                Check("download cache cleaned", !Directory.Exists(Path.Combine(paths.Downloads, m.Id)));
                // reinstall over the top (update path keeps files)
                var marker = Path.Combine(t!.InstallDir!, "user-setting.ini");
                File.WriteAllText(marker, "keep me");
                Sync(() => App.Installer.InstallAsync(m, "user", new Progress<JobProgress>(), log.Add, CancellationToken.None));
                Check("update keeps the tool's own files", File.Exists(marker));

                Sync(() => App.Installer.UninstallAsync(m.Id, new Progress<JobProgress>(), log.Add, CancellationToken.None));
                Check("uninstall removes the folder", !Directory.Exists(t.InstallDir));
                Check("uninstall removes the shortcut", !File.Exists(t.ShortcutPath!));
                Check("uninstall removes the Settings › Apps entry", !WinIntegration.HasUserUninstallKey(WinIntegration.ToolKey(m.Id)));
                Check("uninstall removes the record", App.Db.Get(m.Id) == null);
            });

            // --addons owner/repo,owner/repo: the real addon flow against published repos (large downloads, so opt-in).
            if (App.ArgValue("--addons") is { } addonList)
                foreach (var repo in addonList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    Try($"addon {repo}", () =>
                    {
                        var m = Sync(() => App.Catalog.ProbeAddonAsync(repo));
                        Check($"{repo}: wtu-addon.json resolves to a download", m.IsAddon && m.Install.Launch != null, m.Install.Launch);
                        var log = new List<string>();
                        Sync(() => App.Installer.InstallAsync(m, "user", new Progress<JobProgress>(), log.Add, CancellationToken.None));
                        var t = App.Db.Get(m.Id);
                        Check($"{repo}: installed into Addons\\{m.Id}", t?.InstallDir != null && t.InstallDir.Contains(Path.Combine("Addons", m.Id)), t?.InstallDir);
                        Check($"{repo}: launch exe found", t?.LaunchPath != null && File.Exists(t.LaunchPath) &&
                              Path.GetFileName(t.LaunchPath).Equals(m.Install.Launch, StringComparison.OrdinalIgnoreCase), t?.LaunchPath);
                        Check($"{repo}: release digest verified", log.Any(l => l.Contains("SHA-256 verified")));
                        Check($"{repo}: version recorded", !string.IsNullOrEmpty(t?.Version), t?.Version);
                        Check($"{repo}: runs as admin only if declared", t?.RunAsAdmin == m.Install.RunAsAdmin);
                        if (App.Settings.RegisteredWithWindows)
                            Check($"{repo}: Start Menu shortcut", t?.ShortcutPath != null && File.Exists(t.ShortcutPath), t?.ShortcutPath);
                        var marker = Path.Combine(t!.InstallDir!, "data-survives-update.txt");
                        File.WriteAllText(marker, "x");
                        // Start it (unless it needs admin): an update must stop the running copy, replace it and start it again.
                        // Apps that are already running elsewhere on this PC hand over to that copy and exit; nothing to test then.
                        Process? running = null;
                        if (!m.Install.RunAsAdmin)
                        {
                            running = Process.Start(new ProcessStartInfo(t.LaunchPath!) { UseShellExecute = true, WorkingDirectory = t.InstallDir });
                            Thread.Sleep(4000);
                            if (running == null || running.HasExited) running = null;
                        }
                        Sync(() => App.Installer.InstallAsync(m, "user", new Progress<JobProgress>(), log.Add, CancellationToken.None));
                        Check($"{repo}: update keeps the addon's own data", File.Exists(marker));
                        if (running != null)
                        {
                            Check($"{repo}: update stopped the running copy", running.HasExited && log.Any(l => l.Contains("closed.")));
                            Check($"{repo}: and started it again", log.Any(l => l.StartsWith("Restarted ")));
                            Thread.Sleep(3000);
                        }
                        Sync(() => App.Installer.UninstallAsync(m.Id, new Progress<JobProgress>(), log.Add, CancellationToken.None));
                        Check($"{repo}: uninstall removes it", !Directory.Exists(t.InstallDir) && App.Db.Get(m.Id) == null);
                    });
        }

        // ---------- search ----------
        Try("search", () =>
        {
            var s = App.Search;
            string Top(string q, int n = 2) => string.Join(",", s.Query(q, App.Catalog.Tools).Take(n).Select(h => h.Tool.Id));
            void Expect(string q, string id, int within = 2)
            {
                var top = Top(q, within);
                Check($"search \"{q}\" → {id}", top.Split(',').Contains(id), top);
            }
            var modelDir = App.ArgValue("--model");
            if (modelDir != null && File.Exists(Path.Combine(modelDir, "model_quantized.onnx")))
            {
                Directory.CreateDirectory(Embedder.Dir(paths));
                foreach (var f in new[] { "model_quantized.onnx", "vocab.txt" }) File.Copy(Path.Combine(modelDir, f), Path.Combine(Embedder.Dir(paths), f), true);
                settings.SemanticSearch = true;
                Sync(() => s.BuildAsync());
                Check("semantic index built", s.SemanticReady, s.SemanticError);
                var wp = new WordPiece(Embedder.VocabFile(paths)).Encode("Hello, world!");
                Check("WordPiece encodes [CLS] hello , world ! [SEP]", wp.SequenceEqual(new long[] { 101, 7592, 1010, 2088, 999, 102 }), string.Join(" ", wp));
            }
            Log.AppendLine($"      (search mode: {(s.SemanticReady ? "semantic + lexical" : "lexical only")})");
            Expect("find big files", "wiztree");
            Expect("record my screen", "sharex");
            Expect("unzip rar", "7zip");
            Expect("notepad", "notepad-plus-plus", 1);
            Expect("bootable usb", "rufus");
            Expect("everythng", "everything", 1); // typo
            if (s.SemanticReady)
            {
                Expect("what is using all my storage", "wiztree");
                Expect("make a stick to install linux", "rufus");
                Expect("send photos to my phone over wifi", "localsend");
                Expect("see which programs start with windows", "sysinternals-suite");
                Expect("version control for my code", "git");
            }
        });

        Log.AppendLine($"\n{_pass} passed, {_fail} failed.");
        var outFile = App.ArgValue("--out") ?? Path.Combine(paths.Root, "selftest.txt");
        File.WriteAllText(outFile, Log.ToString());
        return _fail;
    }
}
