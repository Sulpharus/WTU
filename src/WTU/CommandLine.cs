using WTU.Core;
using WTU.Ui;

namespace WTU;

/// <summary>Entry points used by Windows itself (Settings › Apps → Uninstall).</summary>
public static class CommandLine
{
    /// <summary>WTU.exe --uninstall &lt;id&gt; [--quiet]: the UninstallString of every portable tool.</summary>
    public static int UninstallTool(string id, bool quiet)
    {
        var t = App.Installer.StateOf(id);
        if (t == null)
        {
            // Not in WTU's list any more: just make sure the orphaned Settings › Apps entry disappears.
            WinIntegration.UnregisterUninstall(WinIntegration.ToolKey(id));
            if (!quiet) Ask.Info("Nothing to uninstall", $"\"{id}\" isn't installed through WTU (any more). Its leftover entry was removed.");
            return 0;
        }
        if (!quiet && !Ask.Confirm($"Uninstall {t.Name}?",
                t.Portable ? $"This removes {t.InstallDir} and its Start Menu shortcut." : $"This runs {t.Name}'s own uninstaller.", "Uninstall", danger: true))
            return 1;
        bool ok = true;
        if (quiet)
        {
            try { Task.Run(() => App.Installer.UninstallAsync(id, new Progress<JobProgress>(), _ => { }, CancellationToken.None)).GetAwaiter().GetResult(); }
            catch { ok = false; }
        }
        else
        {
            ok = ProgressDialog.Run($"Uninstalling {t.Name}", false, (d, p, ct) =>
                App.Installer.UninstallAsync(id, p, d.AppendLog, ct).GetAwaiter().GetResult());
        }
        return ok ? 0 : 1;
    }

    /// <summary>WTU.exe --check-catalog &lt;report.txt&gt; [--ids a,b]: resolves every catalog source; exit code = number of failures.</summary>
    public static int CheckCatalog(string reportFile, string? ids)
    {
        var filter = ids?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = Task.Run(async () =>
        {
            try { await App.Catalog.RefreshAsync(); } catch { }
            var tools = App.Catalog.Tools.Where(m => filter == null || filter.Contains(m.Id));
            return await HealthCheck.RunAsync(App.Installer, tools);
        }).GetAwaiter().GetResult();
        File.WriteAllText(reportFile, HealthCheck.Report(results) + string.Concat(App.Catalog.Problems.Select(p => "PROBLEM " + p + Environment.NewLine)));
        return results.Count(r => r.Error != null) + App.Catalog.Problems.Count;
    }

    /// <summary>WTU.exe --uninstall-self: WTU's own Settings › Apps entry.</summary>
    public static int UninstallSelf()
    {
        var portable = App.Db.Items.Count(t => t.Portable);
        var installed = App.Db.Items.Count(t => !t.Portable);
        var d = new FormDialog("Uninstall WTU", "Removes WTU's Start Menu entries and its Settings › Apps entries.", "Uninstall", danger: true);
        var all = d.AddCheck($"Also delete all {portable} portable tool(s) and addon(s), the download cache and WTU's data in {App.Paths.Root}",
            "Unticked: tools stay where they are and keep working; only their Start Menu shortcuts and Settings › Apps entries are removed.", portable == 0);
        if (installed > 0)
            d.AddInfo($"{installed} program(s) WTU installed with their own installer (e.g. into Program Files) stay installed. Remove them from Settings › Apps if you no longer need them.");
        if (d.ShowDialog() != true) return 1;
        SelfInstall.UninstallSelf(App.Paths, App.Settings, App.Db, all.IsChecked == true);
        Ask.Info("WTU removed", "WTU has been unregistered. Its files are deleted a few seconds after this window closes.");
        return 0;
    }
}
