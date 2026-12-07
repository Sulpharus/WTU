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
