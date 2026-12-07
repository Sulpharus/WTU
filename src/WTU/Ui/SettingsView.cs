using System.Windows;
using System.Windows.Controls;
using WTU.Core;
using WTU.Core.Search;
using static WTU.Ui.ViewKit;

namespace WTU.Ui;

public sealed class SettingsView : UserControl
{
    public SettingsView()
    {
        var page = Page("Settings", "Where WTU lives, how it appears in Windows, admin rights, smart search and catalog sources.", out var scroller);
        var s = App.Settings;
        var p = App.Paths;

        // ----- folder -----
        page.Children.Add(Card("WTU folder", $"Everything WTU manages lives in {p.Root}. Move or copy the whole folder and WTU keeps working (re-register it after moving).", out var c1));
        c1.Children.Add(new TextBlock
        {
            Text = "Tools\\      portable tools\nAddons\\     your own addon tools\nDownloads\\  temporary download cache\nData\\       settings, installed list, catalog cache, search model, logs",
            FontFamily = Res<System.Windows.Media.FontFamily>("F.Mono"), FontSize = 12, Foreground = ColorKeyToBrush.Get("TextMuted"), Margin = new Thickness(0, 0, 0, 4),
        });
        c1.Children.Add(Button("Open folder", p.Root, (_, _) => WinIntegration.Open(p.Root)));

        // ----- Windows integration -----
        page.Children.Add(Card("Windows integration", s.RegisteredWithWindows
            ? "Registered: WTU and every portable tool appear in the Start menu, in Windows search and in Settings › Apps (with a working Uninstall button). Win+R → wtu starts WTU. All per-user, no admin rights."
            : "Stick mode: nothing is written to the registry or the Start menu. Good for USB sticks and borrowed PCs.", out var c2));
        if (s.RegisteredWithWindows)
            c2.Children.Add(Button("Switch to stick mode", "Remove WTU's and every portable tool's Start Menu shortcuts and Settings › Apps entries. Files stay.", (_, _) =>
            {
                SelfInstall.Unregister(s);
                SelfInstall.SyncToolRegistrations(s, App.Db, App.Catalog, App.Installer);
                Reload();
            }));
        else
            c2.Children.Add(Button("Register with Windows", "Add Start Menu shortcuts and Settings › Apps entries for WTU and its portable tools.", (_, _) =>
            {
                SelfInstall.Register(p, s);
                SelfInstall.SyncToolRegistrations(s, App.Db, App.Catalog, App.Installer);
                Reload();
            }, "Btn.Primary"));

        // ----- admin -----
        page.Children.Add(Card("Admin rights", "WTU itself never runs as administrator. Only installers that install for all users are elevated, and waiting ones share a single prompt.", out var c3));
        c3.Children.Add(new TextBlock
        {
            Text = WinIntegration.IsElevated ? "WTU is currently running as administrator." :
                   WinIntegration.CanElevate ? "This account can get admin rights through a UAC prompt." : "This account has no admin rights.",
            FontSize = 12.5, Margin = new Thickness(0, 0, 0, 6),
        });
        var auto = new RadioButton { Content = $"Automatic (currently {(WinIntegration.CanElevate ? "off" : "on")})", GroupName = "na", IsChecked = s.NonAdminMode == null, ToolTip = "Non-admin mode turns on by itself for accounts that can't get admin rights." };
        var on = new RadioButton { Content = "Non-admin mode always on", GroupName = "na", IsChecked = s.NonAdminMode == true, ToolTip = "Hide every tool and feature that needs admin rights." };
        var off = new RadioButton { Content = "Non-admin mode off", GroupName = "na", IsChecked = s.NonAdminMode == false, IsEnabled = WinIntegration.CanElevate, ToolTip = "Offer everything; admin tasks ask for approval." };
        auto.Checked += (_, _) => SetNonAdmin(null);
        on.Checked += (_, _) => SetNonAdmin(true);
        off.Checked += (_, _) => SetNonAdmin(false);
        c3.Children.Add(auto); c3.Children.Add(on); c3.Children.Add(off);

        // ----- smart search -----
        bool downloaded = Embedder.IsDownloaded(p);
        page.Children.Add(Card("Smart search", $"Understands what you mean, not just tool names. Uses the {Embedder.ModelName} language model " +
            $"(~{Embedder.ApproxDownloadBytes / 1_000_000} MB, from Hugging Face), running entirely on this PC.", out var c4));
        c4.Children.Add(new TextBlock
        {
            Text = App.Search.SemanticReady ? "On. The search index is built." :
                   App.Search.SemanticError != null ? "Error: " + App.Search.SemanticError :
                   s.SemanticSearch == true && downloaded ? "On. The index is being built…" : "Off. Keyword search is used.",
            FontSize = 12.5, Margin = new Thickness(0, 0, 0, 4),
        });
        if (s.SemanticSearch == true && downloaded)
            c4.Children.Add(Button("Turn off", "Use keyword search only. The model stays downloaded.", (_, _) => { s.SemanticSearch = false; s.Save(); Reload(); }));
        else if (downloaded)
            c4.Children.Add(Button("Turn on", "Use the downloaded model.", async (_, _) => { s.SemanticSearch = true; s.Save(); await App.Search.BuildAsync(); Reload(); }, "Btn.Primary"));
        else
            c4.Children.Add(Button("Download and turn on", "Download the model into Data\\models.", (_, _) => { ToolsView.EnableSmartSearch(); Reload(); }, "Btn.Primary"));

        // ----- updates -----
        var up = App.Updater;
        page.Children.Add(Card("Updates", $"WTU updates itself from its GitHub releases ({up.Repo}) and checks your installed tools and addons for new versions at start-up and every 4 hours.", out var cu));
        CheckBox Toggle(string text, string tip, bool value, Action<bool> set)
        {
            var cb = new CheckBox { Content = text, ToolTip = tip, IsChecked = value, Margin = new Thickness(0, 2, 0, 6) };
            cb.Checked += (_, _) => { set(true); s.Save(); };
            cb.Unchecked += (_, _) => { set(false); s.Save(); };
            cu.Children.Add(cb);
            return cb;
        }
        Toggle("Update WTU automatically", "Downloads new WTU releases in the background (SHA-256 verified) and installs them when you restart or close WTU.", s.AutoUpdate, v => s.AutoUpdate = v);
        var checkTools = Toggle("Check installed tools and addons for updates", "New versions appear under Updates with a count in the sidebar.", s.CheckToolUpdates, v => s.CheckToolUpdates = v);
        var autoTools = Toggle("Also install updates of portable tools and addons automatically", "Runs without admin rights or installer windows; the tools keep their settings. Installer-based programs still wait for you under Updates.",
            s.AutoInstallToolUpdates, v => s.AutoInstallToolUpdates = v);
        autoTools.Margin = new Thickness(22, 0, 0, 8);
        autoTools.IsEnabled = s.CheckToolUpdates;
        checkTools.Checked += (_, _) => autoTools.IsEnabled = true;
        checkTools.Unchecked += (_, _) => autoTools.IsEnabled = false;

        var upStatus = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 2, 0, 6), TextWrapping = TextWrapping.Wrap };
        void ShowStatus() => upStatus.Text =
            up.Busy ? "Checking…" :
            up.Error != null ? "Couldn't check for WTU updates: " + up.Error :
            up.Staged != null ? $"WTU {up.Staged} is downloaded and verified. It is installed when you restart or close WTU." :
            up.Available != null ? $"WTU {up.Available} is available (you have {App.Version})." + (up.CanApply ? "" : " This copy isn't running from its WTU folder, so it can't update itself.") :
            up.LastCheck != null ? $"WTU {App.Version} is the latest version (checked {up.LastCheck:HH:mm})." : $"You have WTU {App.Version}.";
        ShowStatus();
        cu.Children.Add(upStatus);
        var upRow = new StackPanel { Orientation = Orientation.Horizontal };
        upRow.Children.Add(Button("Check now", "Look for a new WTU version and new tool versions right away.", async (b, _) =>
        {
            ((Button)b).IsEnabled = false;
            upStatus.Text = "Checking…";
            var errs = await App.Installer.CheckUpdatesAsync();
            await App.Updater.CheckAsync(download: s.AutoUpdate && up.CanApply);
            ((Button)b).IsEnabled = true;
            ShowStatus();
            int n = App.Installer.Updatable().Count;
            upStatus.Text += $"\n{(n == 0 ? "All tools are up to date." : $"{n} tool update{(n == 1 ? "" : "s")} available under Updates.")}" +
                             (errs.Count > 0 ? $" {errs.Count} check(s) failed." : "");
        }));
        if (up.Staged != null && up.CanApply)
            upRow.Children.Add(Button("Restart now", "Install the downloaded WTU version and restart.", (_, _) => MainWindow.RestartIntoUpdate(), "Btn.Primary"));
        cu.Children.Add(upRow);

        // ----- catalogs -----
        page.Children.Add(Card("Catalog sources", "WTU ships with a built-in catalog. Add the raw URL of your own catalog JSON (for example index.json in your wtu-catalog GitHub repo) to offer more tools. One URL per line.", out var c5));
        var urls = new TextBox { Text = string.Join(Environment.NewLine, s.CatalogUrls), AcceptsReturn = true, MinHeight = 64, TextWrapping = TextWrapping.NoWrap, FontFamily = Res<System.Windows.Media.FontFamily>("F.Mono"), FontSize = 12 };
        c5.Children.Add(urls);
        c5.Children.Add(Label("GitHub token (optional)", "Raises GitHub's limit from 60 to 5,000 requests per hour. A fine-grained token with no extra permissions (public read-only) is enough. Stored in Data\\settings.json."));
        var token = new PasswordBox { Password = s.GitHubToken ?? "", Padding = new Thickness(6, 5, 6, 5) };
        c5.Children.Add(token);
        var status = new TextBlock { Style = Res<Style>("T.Muted"), Margin = new Thickness(0, 6, 0, 0) };
        c5.Children.Add(Button("Save and refresh", "Save these sources and download the catalogs again.", async (b, e) =>
        {
            s.CatalogUrls = urls.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
            s.GitHubToken = string.IsNullOrWhiteSpace(token.Password) ? null : token.Password.Trim();
            s.Save();
            ((Button)b).IsEnabled = false;
            status.Text = "Refreshing…";
            await App.Catalog.RefreshAsync();
            _ = App.Search.BuildAsync();
            ((Button)b).IsEnabled = true;
            status.Text = App.Catalog.Problems.Count == 0 ? $"{App.Catalog.Tools.Count} tools in the catalog." : string.Join("\n", App.Catalog.Problems);
        }, "Btn.Primary"));
        c5.Children.Add(status);
        if (App.Catalog.Problems.Count > 0) status.Text = string.Join("\n", App.Catalog.Problems);

        // ----- uninstall -----
        page.Children.Add(Card("Remove WTU", "Unregisters WTU and, if you choose, deletes its tools and data. Programs installed with their own installers stay installed.", out var c6, "Card"));
        c6.Children.Add(Button("Uninstall WTU…", "Same as Uninstall in Settings › Apps.", (_, _) =>
        {
            if (CommandLine.UninstallSelf() == 0) Application.Current.Shutdown();
        }, "Btn.Danger"));

        page.Children.Add(new TextBlock { Text = $"WTU v{App.Version} · {App.Catalog.Tools.Count} tools in catalog · {App.Db.Items.Count} installed", Style = Res<Style>("T.Muted"), Margin = new Thickness(0, 4, 0, 0) });
        Content = scroller;
    }

    private static void SetNonAdmin(bool? value)
    {
        if (App.Settings.NonAdminMode == value) return;
        App.Settings.NonAdminMode = value;
        App.Settings.Save();
        Reload();
    }

    /// <summary>Rebuilds the main window so the sidebar badges and toggles pick up the change.</summary>
    private static void Reload()
    {
        if (Application.Current.MainWindow is not MainWindow mw) return;
        mw.NonAdminToggle.IsChecked = App.Installer.NonAdminMode;
        mw.Navigate();
    }
}
