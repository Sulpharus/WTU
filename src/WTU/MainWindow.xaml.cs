using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WTU.Core;
using WTU.Theme;
using WTU.Ui;

namespace WTU;

public partial class MainWindow : Window
{
    private static bool _backgroundStarted;
    private ToolsView? _discover;

    public MainWindow()
    {
        InitializeComponent();
        LogoImage.Source = Logo.Image();
        ThemeToggle.IsChecked = ThemeManager.IsDark;
        ThemeToggle.Checked += (_, _) => SwitchTheme(true);
        ThemeToggle.Unchecked += (_, _) => SwitchTheme(false);
        NonAdminToggle.IsChecked = App.Installer.NonAdminMode;
        NonAdminToggle.Checked += (_, _) => SetNonAdmin(true);
        NonAdminToggle.Unchecked += (_, _) => SetNonAdmin(false);
        VersionText.Text = $"v{App.Version} · {App.Paths.Root}";
        VersionText.ToolTip = "WTU root folder: tools, addons, downloads and data all live here.";

        Action refresh = () => Dispatcher.BeginInvoke(RefreshBadges);
        App.Jobs.Changed += refresh;
        App.Installer.StateChanged += refresh;
        App.Updater.Changed += refresh;
        Closed += (_, _) => { App.Jobs.Changed -= refresh; App.Installer.StateChanged -= refresh; App.Updater.Changed -= refresh; };
        Loaded += (_, _) =>
        {
            RefreshBadges();
            Navigate();
            if (App.ArgValue("--snapshot") is { } snapDir) { _ = SnapshotAsync(snapDir); return; }
            if (App.HasArg("--welcome")) Welcome();
            StartBackgroundWork();
        };
        PreviewKeyDown += (_, e) =>
        {
            // Ctrl+F / Ctrl+K jump to search from anywhere
            if ((e.Key == Key.F || e.Key == Key.K) && Keyboard.Modifiers == ModifierKeys.Control)
            {
                NavDiscover.IsChecked = true;
                _discover?.FocusSearch();
                e.Handled = true;
            }
        };
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Navigate();
    }

    public void Navigate()
    {
        FrameworkElement view =
            NavInstalled.IsChecked == true ? new ToolsView(ToolsMode.Installed) :
            NavUpdates.IsChecked == true ? new ToolsView(ToolsMode.Updates) :
            NavAddons.IsChecked == true ? new ToolsView(ToolsMode.Addons) :
            NavActivity.IsChecked == true ? new ActivityView() :
            NavSettings.IsChecked == true ? new SettingsView() :
            (_discover = new ToolsView(ToolsMode.Discover));
        Host.Content = view;
    }

    public void ShowActivity() => NavActivity.IsChecked = true;

    private void RefreshBadges()
    {
        int admin = App.Jobs.WaitingForAdmin;
        AdminBadge.Visibility = admin > 0 ? Visibility.Visible : Visibility.Collapsed;
        AdminBadgeText.Text = $"⚠ {admin} admin task{(admin == 1 ? "" : "s")} waiting, click to review";
        NonAdminBadge.Visibility = App.Installer.NonAdminMode ? Visibility.Visible : Visibility.Collapsed;
        AdminText.Text = WinIntegration.IsElevated ? "Running as administrator"
            : WinIntegration.CanElevate ? "Standard rights · admin only on request"
            : "Standard account · no admin rights";

        int active = App.Jobs.Jobs.Count(j => j.IsActive);
        ActivityCount.Visibility = active > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActivityCountText.Text = active.ToString();
        int updates = App.Db.Items.Count(t => App.Installer.HasUpdate(t.Id, out _));
        UpdatesCount.Visibility = updates > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatesCountText.Text = updates.ToString();

        var u = App.Updater;
        bool show = u.Staged != null && u.CanApply;
        SelfUpdateBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SelfUpdateText.Text = $"WTU {u.Staged} is ready · restart";
    }

    private void AdminBadge_Click(object sender, MouseButtonEventArgs e) => ShowActivity();

    private void SelfUpdateBadge_Click(object sender, MouseButtonEventArgs e) => RestartIntoUpdate();

    /// <summary>Swaps in the downloaded WTU version and starts it (waits until no install job is running).</summary>
    public static void RestartIntoUpdate()
    {
        if (App.Jobs.Jobs.Any(j => j.IsActive))
        {
            Ask.Info("Jobs are running", "Wait until the installs in Activity are finished, then restart. The update is also installed automatically when you close WTU.");
            return;
        }
        try
        {
            if (!App.Updater.Apply()) return;
            SelfInstall.Relaunch(App.Paths.Exe, "--nosplash");
            Application.Current.Shutdown();
        }
        catch (Exception ex) { Ask.Error("Update failed", ex.Message); }
    }

    private void SetNonAdmin(bool on)
    {
        if (on == App.Installer.NonAdminMode) return;
        if (!on && !WinIntegration.CanElevate)
        {
            Ask.Info("Admin rights not available", "This Windows account can't get admin rights, so Non-admin mode stays on.");
            NonAdminToggle.IsChecked = true;
            return;
        }
        // Remember "automatic" when the choice matches what automatic would pick anyway.
        App.Settings.NonAdminMode = on == !WinIntegration.CanElevate ? null : on;
        App.Settings.Save();
        RefreshBadges();
        Navigate();
    }

    /// <summary>Views resolve theme resources when they are built, so a theme switch rebuilds the window.</summary>
    private void SwitchTheme(bool dark)
    {
        ThemeManager.Set(dark);
        var w = new MainWindow { Left = Left, Top = Top, Width = Width, Height = Height, WindowStartupLocation = WindowStartupLocation.Manual, WindowState = WindowState };
        w.NavDiscover.IsChecked = NavDiscover.IsChecked;
        w.NavInstalled.IsChecked = NavInstalled.IsChecked;
        w.NavUpdates.IsChecked = NavUpdates.IsChecked;
        w.NavAddons.IsChecked = NavAddons.IsChecked;
        w.NavActivity.IsChecked = NavActivity.IsChecked;
        w.NavSettings.IsChecked = NavSettings.IsChecked;
        Application.Current.MainWindow = w;
        w.Show();
        Close();
    }

    /// <summary>Catalog refresh, detection of already-installed tools, search index and update check: once per process.</summary>
    private static void StartBackgroundWork()
    {
        if (_backgroundStarted) return;
        _backgroundStarted = true;
        _ = Task.Run(async () =>
        {
            try { await App.Catalog.RefreshAsync(); } catch { }
            try { await App.Installer.DetectExternalAsync(); } catch { }
            try
            {
                // Chosen in the setup wizard but not downloaded yet: fetch it quietly.
                if (App.Settings.SemanticSearch == true && !Core.Search.Embedder.IsDownloaded(App.Paths))
                    await App.Search.DownloadModelAsync(null);
                else
                    await App.Search.BuildAsync();
            }
            catch { }
            await PeriodicUpdateCheckAsync();
        });
        // Re-check every few hours while WTU stays open.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(4) };
        timer.Tick += (_, _) => _ = Task.Run(PeriodicUpdateCheckAsync);
        timer.Start();
    }

    /// <summary>
    /// Tool/addon update check (Settings: CheckToolUpdates), optional automatic install of portable updates
    /// (AutoInstallToolUpdates), and the WTU self-update (AutoUpdate).
    /// </summary>
    private static async Task PeriodicUpdateCheckAsync()
    {
        var s = App.Settings;
        if (s.CheckToolUpdates)
        {
            try { await App.Installer.CheckUpdatesAsync(); } catch { }
            if (s.AutoInstallToolUpdates)
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var t in App.Installer.Updatable().Where(t => t.Portable))
                        if (App.Catalog.Find(t.Id) is { } m && App.Installer.Blocked(m) == null && !App.Jobs.HasActiveJob(m.Id))
                            App.Jobs.Enqueue(JobKind.Update, m, t.Scope);
                });
        }
        if (s.AutoUpdate && App.Paths.IsSetUp)
            try { await App.Updater.CheckAsync(download: App.Updater.CanApply); } catch { }
    }

    /// <summary>Debug aid: --snapshot &lt;dir&gt; renders every view to PNG (Discover also with a sample query), then exits.</summary>
    private async Task SnapshotAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        await App.Search.BuildAsync();
        var theme = ThemeManager.IsDark ? "dark" : "light";
        async Task Shot(string name)
        {
            await Task.Delay(400);
            for (int i = 0; i < 50 && ToolVisuals.RemoteIconsLoading; i++) await Task.Delay(100); // addon logos
            UpdateLayout();
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, ActualHeight)); // the window background isn't part of Content
                dc.DrawRectangle(new System.Windows.Media.VisualBrush((System.Windows.Media.Visual)Content), null, new Rect(0, 0, ((FrameworkElement)Content).ActualWidth, ((FrameworkElement)Content).ActualHeight));
            }
            rtb.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(dir, $"{theme}-{name}.png"));
            enc.Save(fs);
        }
        NavDiscover.IsChecked = true; Navigate();
        await Shot("discover");
        if (App.ArgValue("--query") is { } q && _discover != null)
        {
            _discover.SetQuery(q);
            await Task.Delay(400);
            _discover.SelectFirst();
            await Shot("search");
        }
        foreach (var (rb, name) in new[] { (NavInstalled, "installed"), (NavAddons, "addons"), (NavActivity, "activity"), (NavSettings, "settings") })
        {
            rb.IsChecked = true;
            await Shot(name);
        }
        Application.Current.Shutdown();
    }

    private void Welcome()
    {
        var reg = App.Settings.RegisteredWithWindows;
        Ask.Info("WTU is set up",
            $"WTU now lives in {App.Paths.Root}.\n\n" +
            (reg ? "You'll find it in the Start menu and Windows search (type \"WTU\"), in Settings › Apps, and via Win+R → wtu.\n\n"
                 : "Stick mode: nothing was registered with Windows. Start WTU from its folder.\n\n") +
            "Search for what you want to do (e.g. \"find big files\" or \"record my screen\") and click Install.");
    }
}
