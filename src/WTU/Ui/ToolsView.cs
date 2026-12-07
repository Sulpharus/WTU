using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WTU.Core;
using WTU.Core.Search;
using static WTU.Ui.ViewKit;

namespace WTU.Ui;

public enum ToolsMode { Discover, Installed, Updates, Addons }

/// <summary>
/// Discover / Installed / Updates / Addons: a search box, filter chips, result cards and a detail panel.
/// Rebuilt from the singletons whenever the catalog, installed state, jobs or search index change.
/// </summary>
public sealed class ToolsView : UserControl
{
    private readonly ToolsMode _mode;
    private readonly TextBox _search = new() { Style = Res<Style>("Search.Box") };
    private readonly StackPanel _results = new();
    private readonly TextBlock _count = new() { Style = Res<Style>("T.Muted"), Margin = new Thickness(0, 2, 0, 8) };
    private readonly ContentControl _detailHost = new();
    private readonly Border _detail;
    private readonly ContentControl _banner = new();
    private readonly ToggleButton _chipPortable = Chip("Portable", "Only tools that run from WTU's folder without installing.");
    private readonly ToggleButton _chipNonPortable = Chip("Non-portable", "Only tools installed with their official installer.");
    private readonly ToggleButton _chipNoAdmin = Chip("No admin", "Only tools that install and run without admin rights.");
    private readonly ToggleButton _chipInstalled = Chip("Installed", "Only tools already on this PC.");
    private readonly ToggleButton _chipUnavailable = Chip("Show unavailable", "Also list tools that need admin rights (they can't be installed in Non-admin mode).");
    private readonly ComboBox _category = new() { MinWidth = 170, Margin = new Thickness(0, 0, 6, 6), ToolTip = "Filter by category" };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private ToolManifest? _selected;
    private string? _lastCategories;

    public ToolsView(ToolsMode mode)
    {
        _mode = mode;
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // ----- left: header, search, filters, results -----
        var left = new DockPanel { Margin = new Thickness(24, 18, 16, 0) };
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        var (title, subtitle) = mode switch
        {
            ToolsMode.Installed => ("Installed", "Tools installed through WTU, and catalog tools already on this PC."),
            ToolsMode.Updates => ("Updates", "Newer versions of your installed tools. Portable tools keep their settings when updated."),
            ToolsMode.Addons => ("Addons", "Your own tools, installed straight from GitHub repositories."),
            _ => ("Discover", "Describe what you want to do. WTU finds the right tool and installs it from its official source."),
        };
        header.Children.Add(new TextBlock { Text = title, Style = Res<Style>("T.H1") });
        header.Children.Add(new TextBlock { Text = subtitle, Style = Res<Style>("T.Muted"), FontSize = 13, Margin = new Thickness(0, 4, 0, 14) });

        if (mode == ToolsMode.Updates)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            var check = Button("Check for updates", "Asks each tool's source for its latest version (GitHub answers are cached).", async (s, _) =>
            {
                var b = (Button)s; b.IsEnabled = false; b.Content = "Checking…";
                var errors = await App.Installer.CheckUpdatesAsync();
                b.IsEnabled = true; b.Content = "Check for updates";
                if (errors.Count > 0) Ask.Error("Some checks failed", string.Join("\n", errors));
            });
            var all = Button("Update all", "Queues an update for every tool with a newer version.", (_, _) =>
            {
                foreach (var t in App.Db.Items.Where(t => App.Installer.HasUpdate(t.Id, out _)))
                    if (App.Catalog.Find(t.Id) is { } m && !App.Jobs.HasActiveJob(m.Id)) StartInstall(m, t.Scope, JobKind.Update);
            }, "Btn.Primary");
            row.Children.Add(check); row.Children.Add(all);
            header.Children.Add(row);
        }
        if (mode == ToolsMode.Addons)
        {
            header.Children.Add(Button("Add addon from GitHub…", "Install one of your own tools from a GitHub repository that contains a wtu-addon.json.", (_, _) => AddAddon(), "Btn.Primary"));
            header.Children.Add(Callout(
                "An addon is any GitHub repo with a wtu-addon.json in its root, for example:\n" +
                "{ \"name\": \"My Tool\", \"description\": \"What it does\", \"tags\": [\"…\"],\n" +
                "  \"source\": { \"assetPattern\": \"^MyTool-.*\\\\.zip$\" }, \"install\": { \"launch\": \"MyTool.exe\" } }\n" +
                "WTU installs the latest release asset (or the source zip when no pattern is given) into Addons\\<id>, adds a Start Menu shortcut and lists it in Settings › Apps.",
                "Callout.Info"));
            ((Border)header.Children[^1]).Margin = new Thickness(0, 10, 0, 12);
        }
        if (mode != ToolsMode.Updates)
        {
            _search.Tag = mode == ToolsMode.Discover ? "Describe what you want to do…  e.g. \"find what fills my disk\"" : "Filter…";
            _search.Margin = new Thickness(0, 0, 0, 10);
            _search.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
            _search.KeyDown += (_, e) => { if (e.Key == Key.Escape) _search.Clear(); };
            header.Children.Add(_search);
        }
        header.Children.Add(_banner);
        if (mode is ToolsMode.Discover or ToolsMode.Addons)
        {
            var chips = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
            chips.Children.Add(_category);
            foreach (var c in new[] { _chipPortable, _chipNonPortable, _chipNoAdmin, _chipInstalled, _chipUnavailable })
            {
                c.Checked += (_, _) => Refresh();
                c.Unchecked += (_, _) => Refresh();
                chips.Children.Add(c);
            }
            _category.SelectionChanged += (_, _) => Refresh();
            header.Children.Add(chips);
        }
        header.Children.Add(_count);
        left.Children.Add(header);
        left.Children.Add(new ScrollViewer { Content = _results, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 16) });
        root.Children.Add(left);

        // ----- right: detail panel -----
        _detail = new Border
        {
            Width = 390, Background = ColorKeyToBrush.Get("Surface"), BorderBrush = ColorKeyToBrush.Get("Border"),
            BorderThickness = new Thickness(1, 0, 0, 0), Visibility = Visibility.Collapsed, Child = _detailHost,
        };
        Grid.SetColumn(_detail, 1);
        root.Children.Add(_detail);
        Content = root;

        // ----- live updates -----
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
        Action changed = () => Dispatcher.BeginInvoke(Refresh);
        Loaded += (_, _) =>
        {
            App.Catalog.Changed += changed; App.Installer.StateChanged += changed; App.Db.Changed += changed;
            App.Search.StatusChanged += changed; App.Jobs.Changed += changed;
            Refresh();
            if (mode == ToolsMode.Discover) FocusSearch();
        };
        Unloaded += (_, _) =>
        {
            App.Catalog.Changed -= changed; App.Installer.StateChanged -= changed; App.Db.Changed -= changed;
            App.Search.StatusChanged -= changed; App.Jobs.Changed -= changed;
        };
    }

    public void SetQuery(string q) { _search.Text = q; Refresh(); }

    public void SelectFirst()
    {
        if (_results.Children.Count == 0 || _results.Children[0] is not Border { Tag: string id } || App.Catalog.Find(id) is not { } m) return;
        _selected = m;
        ShowDetail(m);
        HighlightSelection();
    }

    public void FocusSearch() => Dispatcher.BeginInvoke(() => { _search.Focus(); Keyboard.Focus(_search); }, DispatcherPriority.Input);

    private static ToggleButton Chip(string text, string tip) => new() { Content = text, ToolTip = tip, Style = Res<Style>("Chip") };

    // ---------------- data ----------------

    private List<ToolManifest> Pool()
    {
        var inst = App.Installer;
        IEnumerable<ToolManifest> pool = _mode switch
        {
            ToolsMode.Installed => InstalledManifests(),
            ToolsMode.Updates => InstalledManifests().Where(m => inst.HasUpdate(m.Id, out _)),
            ToolsMode.Addons => App.Catalog.Tools.Where(m => m.IsAddon),
            _ => App.Catalog.Tools,
        };
        if (_mode is ToolsMode.Discover or ToolsMode.Addons)
        {
            if (inst.NonAdminMode && _chipUnavailable.IsChecked != true) pool = pool.Where(m => !m.NeedsAdmin || inst.StateOf(m.Id) != null);
            bool p = _chipPortable.IsChecked == true, np = _chipNonPortable.IsChecked == true;
            if (p != np) pool = pool.Where(m => m.IsPortable == p);
            if (_chipNoAdmin.IsChecked == true) pool = pool.Where(m => !m.NeedsAdmin);
            if (_chipInstalled.IsChecked == true) pool = pool.Where(m => inst.StateOf(m.Id) != null);
            if (_category.SelectedItem is ComboBoxItem { Tag: string cat }) pool = pool.Where(m => m.Category == cat);
        }
        return pool.ToList();
    }

    /// <summary>Installed tools as manifests; a tool whose manifest left the catalog gets a minimal stand-in.</summary>
    private static IEnumerable<ToolManifest> InstalledManifests()
    {
        var ids = App.Db.Items.Select(t => t.Id).Concat(App.Installer.External.Keys).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            if (App.Catalog.Find(id) is { } m) { yield return m; continue; }
            var t = App.Installer.StateOf(id)!;
            yield return new ToolManifest
            {
                Id = t.Id, Name = t.Name, Description = "No longer in any catalog. WTU can still open and uninstall it.",
                Install = new InstallSpec { Kind = t.Kind, Scopes = [t.Scope] }, Category = "Other",
            };
        }
    }

    private void Refresh()
    {
        RefreshCategories();
        RefreshBanner();
        var pool = Pool();
        var hits = App.Search.Query(_search.Text, pool);
        _results.Children.Clear();
        foreach (var h in hits) _results.Children.Add(Card(h));

        bool query = _search.Text.Trim().Length > 0;
        _count.Text = hits.Count switch
        {
            0 when _mode == ToolsMode.Updates => "Everything is up to date.",
            0 when _mode == ToolsMode.Installed && !query => "Nothing installed yet. Find tools under Discover.",
            0 when _mode == ToolsMode.Addons && !query => "No addons yet. Add one of your GitHub repositories above.",
            0 => "No matching tools." + (App.Search.SemanticReady ? "" : " Try other words, or turn on smart search."),
            _ => $"{hits.Count} tool{(hits.Count == 1 ? "" : "s")}" + (query ? (App.Search.SemanticReady ? " · ranked by smart search" : " · keyword search") : ""),
        };
        if (_selected != null)
        {
            var again = App.Catalog.Find(_selected.Id) ?? pool.FirstOrDefault(m => m.Id == _selected.Id);
            if (again != null) ShowDetail(again); else CloseDetail();
        }
    }

    private void RefreshCategories()
    {
        if (_mode is not (ToolsMode.Discover or ToolsMode.Addons)) return;
        var cats = App.Catalog.Tools.Where(m => _mode != ToolsMode.Addons || m.IsAddon).Select(m => m.Category).Distinct().OrderBy(c => c).ToList();
        var key = string.Join("|", cats);
        if (key == _lastCategories) return;
        _lastCategories = key;
        var sel = (_category.SelectedItem as ComboBoxItem)?.Tag as string;
        _category.Items.Clear();
        _category.Items.Add(new ComboBoxItem { Content = "All categories", Tag = null });
        foreach (var c in cats) _category.Items.Add(new ComboBoxItem { Content = c, Tag = c });
        _category.SelectedItem = _category.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, sel)) ?? _category.Items[0];
    }

    private void RefreshBanner()
    {
        _banner.Content = null;
        if (_mode != ToolsMode.Discover) return;
        var s = App.Settings;
        bool downloaded = Embedder.IsDownloaded(App.Paths);
        if (s.SemanticSearch == false || (s.SemanticSearch == true && downloaded && App.Search.SemanticError == null)) return;

        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        var row = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Right);
        if (App.Search.Downloading)
            text.Text = "Downloading the smart search model… Keyword search is used until it's ready.";
        else if (App.Search.SemanticError != null)
            text.Text = "Smart search couldn't start: " + App.Search.SemanticError + " Keyword search is used instead.";
        else
        {
            text.Text = "Turn on smart search to find tools by describing what you want to do (\"make a bootable stick\", \"see what's running\"). " +
                        $"WTU downloads a small language model ({Embedder.ApproxDownloadBytes / 1_000_000} MB) that runs locally; your searches never leave this PC.";
            buttons.Children.Add(Button("Turn on", "Download the model into Data\\models and build the search index.", (_, _) => EnableSmartSearch(), "Btn.Primary"));
            buttons.Children.Add(Button("Not now", "Keep keyword search. You can turn smart search on later in Settings.", (_, _) =>
            {
                s.SemanticSearch = false; s.Save(); Refresh();
            }));
        }
        row.Children.Add(buttons);
        row.Children.Add(text);
        _banner.Content = new Border { Style = Res<Style>("Callout.Info"), Child = row, Margin = new Thickness(0, 0, 0, 10) };
    }

    public static void EnableSmartSearch()
    {
        ProgressDialog.Run("Turning on smart search", true, (d, p, ct) =>
        {
            d.AppendLog($"Downloading {Embedder.ModelName} from Hugging Face…");
            App.Search.DownloadModelAsync(new Progress<double>(f => p.Report(new JobProgress(f * 0.9, $"Downloading model… {f:P0}"))), ct).GetAwaiter().GetResult();
            p.Report(new JobProgress(1, "Index built."));
            d.AppendLog(App.Search.SemanticError == null ? "Smart search is on." : "Error: " + App.Search.SemanticError);
        });
    }

    // ---------------- cards ----------------

    private Border Card(SearchHit hit)
    {
        var m = hit.Tool;
        var state = App.Installer.StateOf(m.Id);
        App.Installer.HasUpdate(m.Id, out var latest);
        bool hasUpdate = latest != null && App.Installer.HasUpdate(m.Id, out _);

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = ToolVisuals.Icon(m, state, 44);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        g.Children.Add(icon);

        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new TextBlock { TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        nameRow.Inlines.Add(new System.Windows.Documents.Run(m.Name) { FontSize = 14.5, FontWeight = FontWeights.SemiBold });
        if (m.Publisher != null) nameRow.Inlines.Add(new System.Windows.Documents.Run("   " + m.Publisher) { Foreground = ColorKeyToBrush.Get("TextMuted"), FontSize = 12 });
        mid.Children.Add(nameRow);
        mid.Children.Add(new TextBlock
        {
            Text = m.Description, Style = Res<Style>("T.Muted"), FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0),
            MaxHeight = 36, TextTrimming = TextTrimming.WordEllipsis,
        });
        mid.Children.Add(ToolVisuals.Badges(m, state, hasUpdate ? latest : null));
        Grid.SetColumn(mid, 1);
        g.Children.Add(mid);

        var action = PrimaryAction(m, state, hasUpdate);
        action.VerticalAlignment = VerticalAlignment.Center;
        action.Margin = new Thickness(12, 0, 0, 0);
        action.MinWidth = 92;
        Grid.SetColumn(action, 2);
        g.Children.Add(action);

        bool blocked = state == null && App.Installer.Blocked(m) != null;
        var card = new Border
        {
            Style = Res<Style>("Card"), Child = g, Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.Hand,
            Padding = new Thickness(14, 12, 14, 12), Opacity = blocked ? 0.6 : 1,
        };
        if (_selected?.Id == m.Id) { card.BorderBrush = ColorKeyToBrush.Get("Accent"); card.BorderThickness = new Thickness(1.5); }
        card.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not System.Windows.Controls.Button) { _selected = m; ShowDetail(m); HighlightSelection(); } };
        card.Tag = m.Id;
        return card;
    }

    private void HighlightSelection()
    {
        foreach (Border b in _results.Children)
        {
            bool sel = Equals(b.Tag, _selected?.Id);
            b.BorderBrush = ColorKeyToBrush.Get(sel ? "Accent" : "Border");
            b.BorderThickness = new Thickness(sel ? 1.5 : 1);
        }
    }

    private Button PrimaryAction(ToolManifest m, InstalledTool? state, bool hasUpdate)
    {
        if (App.Jobs.HasActiveJob(m.Id))
            return new Button { Content = "Working…", IsEnabled = false, Style = Res<Style>("Btn.Base"), ToolTip = "See Activity for progress." };
        if (state == null)
        {
            if (App.Installer.Blocked(m) is { } why)
                return new Button { Content = "Unavailable", IsEnabled = false, Style = Res<Style>("Btn.Base"), ToolTip = why };
            return Button("Install", InstallTip(m), (_, _) => StartInstall(m, App.Installer.DefaultScope(m), JobKind.Install), "Btn.Primary");
        }
        if (hasUpdate && App.Installer.Blocked(m) == null)
            return Button("Update", "Install the newer version.", (_, _) => StartInstall(m, state.Scope, JobKind.Update), "Btn.Primary");
        if (state.LaunchPath != null)
            return Button("Open", state.RunAsAdmin ? "Start it (asks for admin rights)." : "Start it.", (_, _) => Launch(state));
        return Button("Details", "Show details.", (_, _) => { _selected = m; ShowDetail(m); HighlightSelection(); });
    }

    private static string InstallTip(ToolManifest m) => m.IsPortable
        ? $"Download from its official source into {App.Paths.ToolDir(m.Id, m.IsAddon)}."
        : m.SupportsUserScope ? "Run the official installer silently, just for you (no admin rights)."
        : "Run the official installer silently for all users. Needs admin rights: approve all waiting admin tasks with one prompt.";

    // ---------------- detail panel ----------------

    private void CloseDetail()
    {
        _selected = null;
        _detail.Visibility = Visibility.Collapsed;
        HighlightSelection();
    }

    private void ShowDetail(ToolManifest m)
    {
        var inst = App.Installer;
        var state = inst.StateOf(m.Id);
        bool hasUpdate = inst.HasUpdate(m.Id, out var latest);
        var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 22) };

        var close = new Button { Content = "", FontFamily = ToolVisuals.IconFont, Style = Res<Style>("Btn.Tool"), HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Close", Margin = new Thickness(0, -6, -10, 0) };
        close.Click += (_, _) => CloseDetail();
        sp.Children.Add(close);

        var head = new DockPanel();
        var icon = ToolVisuals.Icon(m, state, 60);
        icon.Margin = new Thickness(0, 0, 14, 0);
        head.Children.Add(icon);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = m.Name, Style = Res<Style>("T.H1"), FontSize = 20 });
        if (m.Publisher != null) names.Children.Add(new TextBlock { Text = m.Publisher, Style = Res<Style>("T.Muted"), FontSize = 12.5 });
        head.Children.Add(names);
        sp.Children.Add(head);
        var badges = ToolVisuals.Badges(m, state, hasUpdate ? latest : null);
        badges.Margin = new Thickness(0, 10, 0, 0);
        sp.Children.Add(badges);
        sp.Children.Add(new TextBlock { Text = m.Description, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 12, 0, 12) });

        if (state == null && inst.Blocked(m) is { } why) sp.Children.Add(Callout(why, "Callout.Warning"));

        // --- actions ---
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        RadioButton? userScope = null, machineScope = null;
        if (App.Jobs.HasActiveJob(m.Id))
            actions.Children.Add(Button("See progress", "Open Activity.", (_, _) => (Application.Current.MainWindow as MainWindow)?.ShowActivity()));
        else if (state == null && inst.Blocked(m) == null)
        {
            var scopes = inst.AllowedScopes(m).ToList();
            if (scopes.Count > 1)
            {
                sp.Children.Add(Label("Install for"));
                userScope = new RadioButton { Content = "Just me (no admin rights needed)", GroupName = "scope" + m.Id, IsChecked = true, ToolTip = "Installs into your user profile." };
                machineScope = new RadioButton { Content = "All users (needs admin, one prompt)", GroupName = "scope" + m.Id, ToolTip = "Installs into Program Files. Waits in Activity until you approve all admin tasks with one UAC prompt." };
                sp.Children.Add(userScope); sp.Children.Add(machineScope);
            }
            actions.Children.Add(Button("Install", InstallTip(m), (_, _) =>
                StartInstall(m, machineScope?.IsChecked == true ? "machine" : inst.DefaultScope(m), JobKind.Install), "Btn.Primary"));
        }
        if (state != null && !App.Jobs.HasActiveJob(m.Id))
        {
            if (hasUpdate && inst.Blocked(m) == null) actions.Children.Add(Button("Update to " + latest, "Install the newer version.", (_, _) => StartInstall(m, state.Scope, JobKind.Update), "Btn.Primary"));
            if (state.LaunchPath != null) actions.Children.Add(Button("Open", "Start it.", (_, _) => Launch(state), hasUpdate ? "Btn.Base" : "Btn.Primary"));
            if (!state.External && !state.Portable && inst.Blocked(m) == null && App.Catalog.Find(m.Id) != null)
                actions.Children.Add(Button("Reinstall", "Run the installer again (repairs a broken install).", (_, _) => StartInstall(m, state.Scope, JobKind.Update)));
            bool canRemove = !(state.MachineWide && inst.NonAdminMode) && (state.Portable || state.UninstallCommand != null || state.QuietUninstallCommand != null || state.WingetId != null);
            var un = Button("Uninstall", canRemove ? (state.Portable ? "Delete its folder, shortcut and Settings › Apps entry." : "Run its own uninstaller" + (state.MachineWide ? " (needs admin)." : ".")) :
                                   "Installed for all users; removing it needs admin rights (Non-admin mode is on).", (_, _) => Uninstall(state), "Btn.Danger");
            un.IsEnabled = canRemove;
            actions.Children.Add(un);
        }
        sp.Children.Add(actions);

        // --- facts ---
        sp.Children.Add(new TextBlock { Text = "Details", Style = Res<Style>("T.H2"), FontSize = 13.5, Margin = new Thickness(0, 12, 0, 4) });
        var facts = new Grid();
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        void Fact(string k, string? v, string? tip = null)
        {
            if (string.IsNullOrWhiteSpace(v)) return;
            int r = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var kt = new TextBlock { Text = k, Style = Res<Style>("T.Label"), Margin = new Thickness(0, 5, 8, 0) };
            var vt = new TextBlock { Text = v, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), ToolTip = tip };
            Grid.SetRow(kt, r); Grid.SetRow(vt, r); Grid.SetColumn(vt, 1);
            facts.Children.Add(kt); facts.Children.Add(vt);
        }
        Fact("Type", m.IsPortable ? (m.IsAddon ? "Addon (portable)" : "Portable: runs from WTU's folder") : m.Install.Kind switch
        {
            InstallKind.Msi => "Non-portable: MSI installer",
            InstallKind.Winget => "Non-portable: installed via winget",
            _ => "Non-portable: official installer",
        });
        Fact("Source", m.Source.Type switch
        {
            SourceType.Github => "GitHub releases · " + m.Source.Repo,
            SourceType.Url => "Official download · " + (Uri.TryCreate(m.Source.Url, UriKind.Absolute, out var u) ? u.Host : m.Source.Url),
            _ => "winget · " + m.Source.WingetId,
        }, m.Source.Url);
        Fact("Admin rights", m.InstallNeedsAdmin ? "Needed to install" : m.Install.RunAsAdmin ? "Needed to run" : m.SupportsMachineScope ? "Only for an all-users install" : "Not needed");
        Fact("Verified", m.Sha256 != null || m.Source.Type == SourceType.Github ? "SHA-256 checked after download" : "No published checksum");
        Fact("Category", m.Category);
        Fact("License", m.License);
        Fact("Installed", state == null ? null : $"{state.Version ?? "unknown version"}{(state.External ? " (not by WTU)" : "")}" + (state.Scope == "machine" ? " · all users" : " · just you"));
        Fact("Latest", latest);
        Fact("Location", state?.InstallDir ?? (state == null && m.IsPortable ? App.Paths.ToolDir(m.Id, m.IsAddon) : null));
        Fact("Catalog", m.Origin switch { "remote" => "Your catalog", "addon" => "Addon repository", _ => "Built-in catalog" });
        sp.Children.Add(facts);

        var links = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (m.Homepage != null) links.Children.Add(Button("Homepage", m.Homepage, (_, _) => WinIntegration.Open(m.Homepage)));
        if (state?.InstallDir is { } dir && Directory.Exists(dir)) links.Children.Add(Button("Open folder", dir, (_, _) => WinIntegration.Open(dir)));
        if (m.IsAddon && m.Source.Repo is { } repo && App.Settings.AddonRepos.Contains(repo, StringComparer.OrdinalIgnoreCase))
            links.Children.Add(Button("Remove repo", "Stop listing this addon repository (an installed addon stays installed).", (_, _) =>
            {
                App.Settings.AddonRepos.RemoveAll(r => r.Equals(repo, StringComparison.OrdinalIgnoreCase));
                App.Settings.Save();
                App.Catalog.LoadOffline();
                _ = App.Search.BuildAsync();
            }));
        sp.Children.Add(links);

        _detailHost.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _detail.Visibility = Visibility.Visible;
    }

    // ---------------- actions ----------------

    private static void StartInstall(ToolManifest m, string scope, JobKind kind)
    {
        var job = App.Jobs.Enqueue(kind, m, scope);
        if (job.State == JobState.WaitingForAdmin)
            Ask.Info("Waiting for admin approval",
                $"{m.Name} will be installed for all users, which needs admin rights.\n\n" +
                "It waits in Activity together with any other admin tasks. Click \"Run admin tasks\" there to approve all of them with a single prompt.");
    }

    private static void Launch(InstalledTool t)
    {
        try { App.Installer.Launch(t); }
        catch (Exception ex) { Ask.Error("Can't start " + t.Name, ex.Message); }
    }

    private static void Uninstall(InstalledTool t)
    {
        var text = t.Portable
            ? $"This deletes {t.InstallDir} (including the tool's own settings in that folder), its Start Menu shortcut and its Settings › Apps entry."
            : $"This runs {t.Name}'s own uninstaller{(t.MachineWide ? " with admin rights (one prompt)" : "")}.";
        if (!Ask.Confirm($"Uninstall {t.Name}?", text, "Uninstall", danger: true)) return;
        App.Jobs.EnqueueUninstall(t);
    }

    private static void AddAddon()
    {
        var d = new FormDialog("Add addon from GitHub", "Paste a repository (owner/repo or a github.com link). Its root must contain a wtu-addon.json.", "Add");
        var box = d.AddText("Repository", "For example  yourname/my-tool  or  https://github.com/yourname/my-tool");
        d.Validate = () =>
        {
            try { Catalog.NormalizeRepo(box.Text); return null; }
            catch (Exception ex) { return ex.Message; }
        };
        if (d.ShowDialog() != true) return;
        var repo = Catalog.NormalizeRepo(box.Text);
        ToolManifest? found = null;
        bool ok = ProgressDialog.Run("Checking " + repo, false, (pd, p, ct) =>
        {
            pd.AppendLog($"Reading wtu-addon.json from {repo}…");
            found = App.Catalog.ProbeAddonAsync(repo, ct).GetAwaiter().GetResult();
            pd.AppendLog($"Found addon \"{found.Name}\" ({found.Id}).");
        });
        if (!ok || found == null) return;
        if (!App.Settings.AddonRepos.Contains(repo, StringComparer.OrdinalIgnoreCase)) App.Settings.AddonRepos.Add(repo);
        App.Settings.Save();
        App.Catalog.LoadOffline();
        _ = App.Search.BuildAsync();
    }
}
