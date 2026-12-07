using System.Diagnostics;

namespace WTU.Core;

/// <summary>
/// WTU placing and registering itself: copy into a root folder, create the structure, and (unless in stick mode)
/// add a Start Menu shortcut, a Settings › Apps entry and a Win+R alias. All per-user, no admin rights.
/// </summary>
public static class SelfInstall
{
    /// <summary>Creates the folder structure at <paramref name="root"/> and copies the running exe there. Returns the new exe path.</summary>
    public static string PlaceAt(AppPaths paths, string root)
    {
        paths.SetRoot(root);
        paths.EnsureStructure();
        var src = Environment.ProcessPath!;
        if (!src.Equals(paths.Exe, StringComparison.OrdinalIgnoreCase))
            File.Copy(src, paths.Exe, true);
        return paths.Exe;
    }

    public static void Register(AppPaths paths, Settings settings)
    {
        var version = typeof(SelfInstall).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        WinIntegration.CreateShortcut(WinIntegration.WtuShortcut, paths.Exe, null, paths.Root, paths.Exe,
            "Find, install and manage every Windows tool you need.");
        WinIntegration.RegisterUninstall(new WinIntegration.AppRegistration(
            WinIntegration.WtuKey, WinIntegration.WtuDisplayName, version, "WTU", paths.Root, paths.Exe,
            $"\"{paths.Exe}\" --uninstall-self", null, null, WinIntegration.DirSize(paths.Root)));
        WinIntegration.RegisterAppPath("wtu.exe", paths.Exe);
        settings.RegisteredWithWindows = true;
        settings.Save();
    }

    public static void Unregister(Settings settings)
    {
        WinIntegration.DeleteFileQuiet(WinIntegration.WtuShortcut);
        WinIntegration.UnregisterUninstall(WinIntegration.WtuKey);
        WinIntegration.UnregisterAppPath("wtu.exe");
        settings.RegisteredWithWindows = false;
        settings.Save();
    }

    /// <summary>Registers or unregisters every portable tool too, so stick mode ↔ registered mode stays consistent.</summary>
    public static void SyncToolRegistrations(Settings settings, InstallDb db, Catalog catalog, Installer installer)
    {
        foreach (var t in db.Items.Where(t => t.Portable))
        {
            if (settings.RegisteredWithWindows && catalog.Find(t.Id) is { } m)
            {
                installer.RegisterPortable(m, t);
                db.Upsert(t);
            }
            else if (!settings.RegisteredWithWindows)
            {
                Installer.UnregisterPortable(t);
                db.Upsert(t);
            }
        }
    }

    /// <summary>Starts the copied exe and lets the caller exit.</summary>
    public static void Relaunch(string exe, string args = "")
    {
        Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
    }

    /// <summary>Removes WTU's registrations and, optionally, every portable tool and the whole root folder.</summary>
    public static void UninstallSelf(AppPaths paths, Settings settings, InstallDb db, bool removeEverything)
    {
        foreach (var t in db.Items.Where(t => t.Portable)) Installer.UnregisterPortable(t);
        try { if (Directory.Exists(WinIntegration.ToolsMenuFolder) && !Directory.EnumerateFileSystemEntries(WinIntegration.ToolsMenuFolder).Any()) Directory.Delete(WinIntegration.ToolsMenuFolder); } catch { }
        Unregister(settings);
        // Only WTU's own folders are removed, never anything else the user may have put into the root.
        var cmds = new List<string> { $"del /f /q \"{paths.Exe}\"" };
        if (removeEverything)
        {
            foreach (var d in new[] { paths.Tools, paths.Addons, paths.Downloads, paths.Data })
                cmds.Add($"rmdir /s /q \"{d}\"");
            cmds.Add($"rmdir \"{paths.Root}\""); // only succeeds when the root is now empty
        }
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 4 >nul & {string.Join(" & ", cmds)}")
        { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
    }
}
