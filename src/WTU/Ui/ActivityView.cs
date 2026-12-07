using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WTU.Core;
using static WTU.Ui.ViewKit;

namespace WTU.Ui;

/// <summary>The job queue: progress, status and log of every install/update/uninstall, plus the admin batch button.</summary>
public sealed class ActivityView : UserControl
{
    private readonly StackPanel _list = new();
    private readonly Button _adminBtn;
    private readonly ContentControl _adminCallout = new();

    public ActivityView()
    {
        var page = Page("Activity", "Downloads, installs and uninstalls run here one after another. Machine-wide installs wait until you approve them together.", out var scroller);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        _adminBtn = Button("Run admin tasks", "Downloads every waiting machine-wide install, then runs all of them behind a single UAC prompt.",
            async (_, _) => await App.Jobs.RunAdminBatchAsync(), "Btn.Primary");
        row.Children.Add(_adminBtn);
        row.Children.Add(Button("Clear finished", "Remove finished, failed and cancelled entries from this list.", (_, _) => App.Jobs.ClearFinished()));
        row.Children.Add(Button("Open logs folder", App.Paths.Logs, (_, _) => WinIntegration.Open(App.Paths.Logs)));
        page.Children.Add(row);
        page.Children.Add(_adminCallout);
        page.Children.Add(_list);
        Content = scroller;

        Action changed = () => Dispatcher.BeginInvoke(Rebuild);
        Loaded += (_, _) => { App.Jobs.Changed += changed; Rebuild(); };
        Unloaded += (_, _) => App.Jobs.Changed -= changed;
    }

    private void Rebuild()
    {
        int waiting = App.Jobs.WaitingForAdmin;
        _adminBtn.Content = waiting > 0 ? $"Run {waiting} admin task{(waiting == 1 ? "" : "s")} (one prompt)" : "Run admin tasks";
        _adminBtn.IsEnabled = waiting > 0 && !App.Installer.NonAdminMode;
        _adminCallout.Content = waiting > 0
            ? Callout(App.Installer.NonAdminMode
                ? "Non-admin mode is on, so admin tasks can't run. Turn it off in the sidebar or cancel these tasks."
                : $"{waiting} install{(waiting == 1 ? "" : "s")} for all users {(waiting == 1 ? "is" : "are")} waiting. WTU downloads and verifies each installer first, then Windows asks once for admin rights.",
                "Callout.Warning")
            : null;

        _list.Children.Clear();
        if (App.Jobs.Jobs.Count == 0)
        {
            _list.Children.Add(new TextBlock { Text = "Nothing has happened yet. Install something from Discover.", Style = Res<Style>("T.Muted"), FontSize = 13 });
            return;
        }
        foreach (var j in App.Jobs.Jobs) _list.Children.Add(JobCard(j));
    }

    private static Border JobCard(Job j)
    {
        var sp = new StackPanel();
        var top = new DockPanel();
        var state = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        state.SetBinding(TextBlock.TextProperty, new Binding(nameof(Job.StateText)) { Source = j });
        state.Foreground = ColorKeyToBrush.Get(j.State switch
        {
            JobState.Done => "Success", JobState.Failed => "Danger", JobState.WaitingForAdmin => "Warning", JobState.Cancelled => "TextMuted", _ => "Accent",
        });
        DockPanel.SetDock(state, Dock.Right);
        top.Children.Add(state);
        if (j.IsActive)
        {
            var cancel = new Button { Content = "Cancel", Style = Res<Style>("Btn.Tool"), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Stop this task." };
            cancel.Click += (_, _) => App.Jobs.Cancel(j);
            DockPanel.SetDock(cancel, Dock.Right);
            top.Children.Add(cancel);
        }
        top.Children.Add(new TextBlock { Text = j.Title, Style = Res<Style>("T.H2"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(top);

        var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 8, 0, 4) };
        bar.SetBinding(ProgressBar.ValueProperty, new Binding(nameof(Job.Progress)) { Source = j });
        if (j.IsActive || j.State == JobState.Done) sp.Children.Add(bar);
        var status = new TextBlock { Style = Res<Style>("T.Muted"), FontSize = 12.5 };
        status.SetBinding(TextBlock.TextProperty, new Binding(nameof(Job.Status)) { Source = j });
        sp.Children.Add(status);

        var log = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = Res<System.Windows.Media.FontFamily>("F.Mono"), FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0),
        };
        log.SetBinding(TextBox.TextProperty, new Binding(nameof(Job.Log)) { Source = j, Mode = BindingMode.OneWay });
        sp.Children.Add(new Expander { Header = "Log", Content = log, Margin = new Thickness(0, 6, 0, 0), IsExpanded = j.State == JobState.Failed, Foreground = ColorKeyToBrush.Get("TextMuted") });

        return new Border { Style = Res<Style>("Card"), Child = sp, Margin = new Thickness(0, 0, 0, 10) };
    }
}
