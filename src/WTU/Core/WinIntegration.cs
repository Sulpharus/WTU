using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace WTU.Core;

/// <summary>One program as Windows lists it under Settings › Apps (an Uninstall registry key).</summary>
public sealed record UninstallEntry(
    string KeyPath, bool IsMachine, string DisplayName, string? DisplayVersion, string? Publisher,
    string? UninstallString, string? QuietUninstallString, string? InstallLocation, string? DisplayIcon);

/// <summary>
/// Everything that makes WTU and its tools behave like properly installed apps, all per-user (no admin):
/// Start Menu shortcuts (= Windows Search), HKCU Uninstall keys (= Settings › Apps), App Paths (= Win+R).
/// </summary>
public static class WinIntegration
{
    public const string UninstallRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    public const string AppPathsRoot = @"Software\Microsoft\Windows\CurrentVersion\App Paths";
    public const string WtuKey = "WTU";
    public const string WtuDisplayName = "WTU - Windows Toolbox Ultimate";
    public static string ToolKey(string id) => "WTU." + id;

    /// <summary>Per-user Start Menu\Programs. Overridable for the self-test.</summary>
    public static string StartMenuPrograms { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    public static string ToolsMenuFolder => Path.Combine(StartMenuPrograms, "WTU Tools");
    public static string WtuShortcut => Path.Combine(StartMenuPrograms, WtuDisplayName + ".lnk");

    // ---------- elevation ----------

    public static bool IsElevated
    {
        get { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
    }

    /// <summary>True when this user can get admin rights through a UAC prompt (member of Administrators, possibly filtered by UAC).</summary>
    public static bool CanElevate
    {
        get
        {
            if (IsElevated) return true;
            using var id = WindowsIdentity.GetCurrent();
            const string admins = "S-1-5-32-544";
            // With UAC on, Administrators is in the token as a deny-only group until the user elevates.
            return id.Claims.Any(c => c.Value == admins &&
                c.Type is System.Security.Claims.ClaimTypes.DenyOnlySid or System.Security.Claims.ClaimTypes.GroupSid);
        }
    }

    // ---------- shortcuts ----------

    public static void CreateShortcut(string lnk, string target, string? args = null, string? workDir = null, string? icon = null, string? description = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(target);
        if (args != null) link.SetArguments(args);
        link.SetWorkingDirectory(workDir ?? Path.GetDirectoryName(target)!);
        if (icon != null) link.SetIconLocation(icon, 0);
        if (description != null) link.SetDescription(description.Length > 250 ? description[..250] : description);
        ((IPersistFile)link).Save(lnk, true);
        Marshal.ReleaseComObject(link);
    }

    public static void DeleteFileQuiet(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (dir != null && dir.StartsWith(StartMenuPrograms, StringComparison.OrdinalIgnoreCase) &&
                !dir.Equals(StartMenuPrograms, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch { }
    }

    // ---------- Settings › Apps ----------

    public sealed record AppRegistration(
        string KeyName, string DisplayName, string Version, string Publisher, string InstallLocation,
        string DisplayIcon, string UninstallString, string? QuietUninstallString, string? Homepage, long SizeBytes);

    public static void RegisterUninstall(AppRegistration r)
    {
        using var k = Registry.CurrentUser.CreateSubKey($@"{UninstallRoot}\{r.KeyName}");
        k.SetValue("DisplayName", r.DisplayName);
        k.SetValue("DisplayVersion", r.Version);
        k.SetValue("Publisher", r.Publisher);
        k.SetValue("InstallLocation", r.InstallLocation);
        k.SetValue("DisplayIcon", r.DisplayIcon);
        k.SetValue("UninstallString", r.UninstallString);
        if (r.QuietUninstallString != null) k.SetValue("QuietUninstallString", r.QuietUninstallString);
        if (r.Homepage != null) k.SetValue("URLInfoAbout", r.Homepage);
        k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, r.SizeBytes / 1024), RegistryValueKind.DWord);
        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    public static void UnregisterUninstall(string keyName)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree($@"{UninstallRoot}\{keyName}", false); } catch { }
    }

    public static bool HasUserUninstallKey(string keyName)
    {
        using var k = Registry.CurrentUser.OpenSubKey($@"{UninstallRoot}\{keyName}");
        return k != null;
    }

    /// <summary>Lets "wtu" (or "<exeName>") start from Win+R.</summary>
    public static void RegisterAppPath(string exeName, string exePath)
    {
        using var k = Registry.CurrentUser.CreateSubKey($@"{AppPathsRoot}\{exeName}");
        k.SetValue("", exePath);
        k.SetValue("Path", Path.GetDirectoryName(exePath)!);
    }

    public static void UnregisterAppPath(string exeName)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree($@"{AppPathsRoot}\{exeName}", false); } catch { }
    }

    // ---------- reading what's installed ----------

    /// <summary>Every Settings › Apps entry: HKCU, HKLM 64-bit and HKLM 32-bit.</summary>
    public static Dictionary<string, UninstallEntry> SnapshotUninstall()
    {
        var all = new Dictionary<string, UninstallEntry>(StringComparer.OrdinalIgnoreCase);
        void Scan(RegistryHive hive, RegistryView view)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(UninstallRoot);
                if (root == null) return;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(name);
                    if (k?.GetValue("DisplayName") is not string dn || string.IsNullOrWhiteSpace(dn)) continue;
                    if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    var path = $"{(hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM")}{(view == RegistryView.Registry32 ? "32" : "")}\\{name}";
                    all[path] = new UninstallEntry(path, hive == RegistryHive.LocalMachine, dn.Trim(),
                        k.GetValue("DisplayVersion") as string, k.GetValue("Publisher") as string,
                        k.GetValue("UninstallString") as string, k.GetValue("QuietUninstallString") as string,
                        k.GetValue("InstallLocation") as string, k.GetValue("DisplayIcon") as string);
                }
            }
            catch { }
        }
        Scan(RegistryHive.CurrentUser, RegistryView.Registry64);
        Scan(RegistryHive.LocalMachine, RegistryView.Registry64);
        Scan(RegistryHive.LocalMachine, RegistryView.Registry32);
        return all;
    }

    // ---------- processes ----------

    /// <summary>Splits an uninstall command line into exe + arguments (handles quoted and unquoted paths with spaces).</summary>
    public static (string exe, string args) SplitCommand(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        // Unquoted: take the longest prefix that is an existing file.
        var parts = cmd.Split(' ');
        for (int i = parts.Length; i > 0; i--)
        {
            var candidate = string.Join(' ', parts[..i]);
            if (File.Exists(candidate)) return (candidate, string.Join(' ', parts[i..]));
        }
        return (parts[0], string.Join(' ', parts[1..]));
    }

    /// <summary>Runs a process, optionally elevated (one UAC prompt), and waits. Returns the exit code.</summary>
    public static async Task<int> RunAsync(string exe, string args, bool elevate, CancellationToken ct, string? workDir = null)
    {
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = workDir ?? "" };
        if (elevate && !IsElevated) psi.Verb = "runas";
        else { psi.UseShellExecute = false; psi.CreateNoWindow = true; }
        Process? p;
        try { p = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        { throw new OperationCanceledException("The admin prompt was declined."); }
        if (p == null) throw new InvalidOperationException($"Could not start {exe}.");
        using (p)
        {
            await p.WaitForExitAsync(ct);
            return p.ExitCode;
        }
    }

    public static void Open(string pathOrUrl, string? args = null, bool elevate = false)
    {
        var psi = new ProcessStartInfo(pathOrUrl) { UseShellExecute = true };
        if (args != null) psi.Arguments = args;
        if (File.Exists(pathOrUrl)) psi.WorkingDirectory = Path.GetDirectoryName(pathOrUrl)!;
        if (elevate) psi.Verb = "runas";
        try { Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { /* UAC declined */ }
    }

    public static long DirSize(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch { return 0; }
    }

    // ---------- COM: IShellLink ----------

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder f, int cch, IntPtr fd, int flags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string rel, int reserved);
        void Resolve(IntPtr hwnd, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }
}
