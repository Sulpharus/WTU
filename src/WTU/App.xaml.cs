using System.Windows;
using System.Windows.Threading;
using WTU.Core;
using WTU.Core.Search;
using WTU.Ui;

namespace WTU;

public partial class App : Application
{
    // Singletons shared by every view (set up once in OnStartup, because they depend on the root folder).
    public static AppPaths Paths { get; private set; } = null!;
    public static Settings Settings { get; private set; } = null!;
    public static GitHub GitHub { get; private set; } = null!;
    public static Catalog Catalog { get; private set; } = null!;
    public static InstallDb Db { get; private set; } = null!;
    public static Installer Installer { get; private set; } = null!;
    public static SearchService Search { get; private set; } = null!;
    public static JobQueue Jobs { get; private set; } = null!;
    public static SelfUpdate Updater { get; private set; } = null!;

    public static string Version => SelfUpdate.CurrentVersion;
    public static bool HasArg(string a) => Environment.GetCommandLineArgs().Any(x => x.Equals(a, StringComparison.OrdinalIgnoreCase));
    public static string? ArgValue(string a)
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.FindIndex(args, x => x.Equals(a, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        // Elevated helper: runs queued admin installers, no UI at all.
        if (ArgValue("--elevated-batch") is { } batch)
        {
            var args = e.Args;
            int i = Array.FindIndex(args, a => a.Equals("--elevated-batch", StringComparison.OrdinalIgnoreCase));
            Shutdown(ElevatedBatch.Execute(batch, i + 2 < args.Length ? args[i + 2] : ""));
            return;
        }

        InitServices(AppPaths.Detect(e.Args));
        Theme.ThemeManager.Initialize();

        if (ArgValue("--render-icon") is { } iconDir) { Logo.RenderIcon(iconDir); Shutdown(0); return; }
        if (HasArg("--selftest")) { Shutdown(SelfTest.Run(e.Args)); return; }
        if (ArgValue("--check-catalog") is { } report) { Shutdown(CommandLine.CheckCatalog(report, ArgValue("--ids"))); return; }
        if (ArgValue("--cleanup") is { } old) CleanupOldCopy(old);

        if (ArgValue("--uninstall") is { } id) { Shutdown(CommandLine.UninstallTool(id, HasArg("--quiet"))); return; }
        if (HasArg("--uninstall-self")) { Shutdown(CommandLine.UninstallSelf()); return; }

        // A verified update staged by an earlier run that didn't get swapped in on exit: install it now and restart into it.
        if (Settings.AutoUpdate && Updater.Staged != null && Updater.CanApply && !HasArg("--snapshot"))
        {
            try
            {
                if (Updater.Apply())
                {
                    SelfInstall.Relaunch(Paths.Exe, string.Join(" ", e.Args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
                    Shutdown(0);
                    return;
                }
            }
            catch { /* keep running this version; the badge offers the update */ }
        }

        // Intro animation, skipped for automation (--snapshot), on request (--nosplash) and when Windows animations are off.
        bool splash = HasArg("--splash-frames") ||
                      (SystemParameters.ClientAreaAnimation && !HasArg("--snapshot") && !HasArg("--nosplash"));
        if (!splash) { Continue(); return; }
        var s = new SplashWindow();
        s.Finished += () => { Continue(); s.Close(); };
        s.Show();
    }

    public static void InitServices(AppPaths paths)
    {
        Paths = paths;
        Settings = Settings.Load(paths);
        GitHub = new GitHub(paths, Settings);
        Catalog = new Catalog(paths, Settings, GitHub);
        Db = new InstallDb(paths);
        Installer = new Installer(paths, Settings, Catalog, Db, GitHub);
        Search = new SearchService(paths, Settings, Catalog);
        Jobs = new JobQueue(paths, Catalog, Installer);
        Updater = new SelfUpdate(paths, Settings, GitHub);
        if (paths.IsSetUp) { Db.Load(); Updater.Initialize(); }
        Catalog.LoadOffline();
    }

    /// <summary>After the splash: first-run setup if this exe isn't inside a WTU root yet, otherwise the main window.</summary>
    private void Continue()
    {
        if (!Paths.IsSetUp)
        {
            var wizard = new FirstRunWindow();
            if (wizard.ShowDialog() != true || wizard.Result is not { } r) { Shutdown(0); return; }
            var currentExe = Environment.ProcessPath!;
            try
            {
                SelfInstall.PlaceAt(Paths, r.Root);
                Settings.AttachTo(Paths);
                Settings.SemanticSearch = r.SemanticSearch ? true : null;
                Settings.Save();
                if (r.Register) SelfInstall.Register(Paths, Settings);
            }
            catch (Exception ex)
            {
                Ask.Error("Setup failed", $"WTU could not set itself up in {r.Root}:\n\n{ex.Message}");
                Shutdown(1);
                return;
            }
            if (!currentExe.Equals(Paths.Exe, StringComparison.OrdinalIgnoreCase))
            {
                var extra = r.DeleteOriginal ? $" --cleanup \"{currentExe}\"" : "";
                SelfInstall.Relaunch(Paths.Exe, "--nosplash --welcome" + extra);
                Shutdown(0);
                return;
            }
            Db.Load();
        }
        var w = new MainWindow();
        MainWindow = w;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        w.Show();
        _mainShown = true;
    }

    // Application.MainWindow is already cleared when the main window has closed, so OnExit can't test it.
    private static bool _mainShown;

    /// <summary>The copy WTU was first started from: deleted once that process has exited.</summary>
    private static void CleanupOldCopy(string path)
    {
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 20; i++)
            {
                try { if (File.Exists(path)) File.Delete(path); return; }
                catch { await Task.Delay(500); }
            }
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Search?.Dispose();
        // A downloaded WTU update is swapped in on exit, so the next start runs the new version.
        if (_mainShown && Settings?.AutoUpdate == true)
            try { Updater?.Apply(); } catch { }
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { File.AppendAllText(Path.Combine(Paths.Logs, "errors.log"), $"{DateTime.Now:s} {e.Exception}\r\n\r\n"); } catch { }
        MessageBox.Show(e.Exception.Message, "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
