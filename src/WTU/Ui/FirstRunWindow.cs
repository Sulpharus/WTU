using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WTU.Core;
using WTU.Core.Search;

namespace WTU.Ui;

public sealed record FirstRunResult(string Root, bool Register, bool SemanticSearch, bool DeleteOriginal);

/// <summary>Shown when WTU is started from outside a WTU root: choose the folder, Windows integration and smart search.</summary>
public sealed class FirstRunWindow : FormDialog
{
    public FirstRunResult? Result { get; private set; }

    public FirstRunWindow() : base("Set up WTU",
        "WTU keeps itself and every tool it manages in one folder of its own. Pick where that folder should be.", "Set up", width: 520)
    {
        Title = "WTU - Windows Toolbox Ultimate";
        Icon = Logo.Image();

        AddElement(new Image { Source = Logo.Image(), Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 4) });

        var exeDir = AppPaths.ExeDir;
        var root = AddText("WTU folder", "WTU copies itself here and creates Tools, Addons, Downloads and Data inside. No admin rights are needed for C:\\WTU or anywhere in your user profile.",
            AppPaths.DefaultRoot());
        var browse = new Button { Content = "Browse…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 8, 0) };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the WTU folder" };
            if (dlg.ShowDialog(this) == true) root.Text = Path.Combine(dlg.FolderName, "WTU");
        };
        var here = new Button { Content = "Use this exe's folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), ToolTip = exeDir };
        here.Click += (_, _) => root.Text = exeDir;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(browse); row.Children.Add(here);
        AddElement(row);

        AddSection("Windows integration");
        var reg = AddRadio("Register with Windows (recommended)",
            "Start Menu shortcut, Windows search (\"WTU\"), Settings › Apps entry with Uninstall, and Win+R → wtu. The same for every portable tool you install. Per-user, no admin rights.",
            "mode", true);
        AddRadio("Stick mode: don't touch Windows",
            "Nothing is written to the registry or the Start menu. For USB sticks or borrowed PCs. You can switch later in Settings.", "mode");

        AddSection("Smart search");
        var sem = AddCheck($"Download the smart search model ({Embedder.ApproxDownloadBytes / 1_000_000} MB, runs locally)",
            "Lets you search by describing what you want to do. Downloaded from Hugging Face when you first open Discover; you can also do this later.", true);

        CheckBox? del = null;
        if (!exeDir.Equals(Path.GetFullPath(root.Text), StringComparison.OrdinalIgnoreCase))
            del = AddCheck("Delete this copy of WTU.exe after moving it", $"Removes {Environment.ProcessPath} once WTU runs from its new folder.", false);

        AddInfo("You can change everything later in Settings. WTU never needs admin rights itself; tools that do ask once, when you install them.");

        Validate = () =>
        {
            string full;
            try { full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(root.Text.Trim())); }
            catch { return "That isn't a valid folder path."; }
            if (full.Length <= 3) return "Pick a folder, not the root of a drive.";
            if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any() &&
                !File.Exists(Path.Combine(full, "Data", "wtu.root")) && !full.Equals(exeDir, StringComparison.OrdinalIgnoreCase))
                return "That folder isn't empty. Pick an empty or new folder (e.g. add \\WTU at the end).";
            if (!AppPaths.CanWrite(full)) return "WTU can't write there without admin rights. Pick a folder in your user profile or C:\\WTU.";
            Result = new FirstRunResult(full, reg.IsChecked == true, sem.IsChecked == true,
                del?.IsChecked == true && !full.Equals(exeDir, StringComparison.OrdinalIgnoreCase));
            return null;
        };
    }
}
