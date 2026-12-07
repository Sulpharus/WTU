using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace WTU.Ui;

/// <summary>
/// Builds clean, consistent dialogs in code: a title, an intro, labelled fields (each with a tooltip),
/// a validation line and OK/Cancel. Every editing dialog in the app is one of these.
/// </summary>
public class FormDialog : Window
{
    private readonly StackPanel _fields = new();
    private readonly TextBlock _error = new() { Foreground = ColorKeyToBrush.Get("Danger"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    protected readonly Button OkButton;
    public Func<string?>? Validate { get; set; }

    public FormDialog(string title, string? intro = null, string okText = "OK", bool danger = false, double width = 460)
    {
        Style = (Style)Application.Current.FindResource("Win.Dialog");
        Title = title;
        Owner = Application.Current.MainWindow is { IsLoaded: true } mw ? mw : null;
        // Not settable from a style (plain CLR property), so it is set here.
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(22, 18, 22, 18), Width = width };

        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("T.H2"), FontSize = 17 });
        if (intro != null)
            header.Children.Add(new TextBlock { Text = intro, Style = (Style)FindResource("T.Muted"), FontSize = 12.5, Margin = new Thickness(0, 6, 0, 4) });
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        OkButton = new Button { Content = okText, IsDefault = true, MinWidth = 90, Style = (Style)FindResource(danger ? "Btn.Danger" : "Btn.Primary") };
        OkButton.Click += (_, _) => TryAccept();
        buttons.Children.Add(cancel);
        buttons.Children.Add(OkButton);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        DockPanel.SetDock(_error, Dock.Bottom);
        root.Children.Add(_error);

        root.Children.Add(new ScrollViewer { Content = _fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 620 });
        Content = root;
    }

    private void TryAccept()
    {
        var err = Validate?.Invoke();
        if (err != null)
        {
            _error.Text = err;
            _error.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }

    public void ShowError(string? err)
    {
        _error.Text = err ?? "";
        _error.Visibility = string.IsNullOrEmpty(err) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddLabel(string label, string? tip)
    {
        var t = new TextBlock { Text = label, Style = (Style)FindResource("T.Label") };
        if (tip != null) { t.ToolTip = tip; t.Text = label + "  ⓘ"; t.Cursor = System.Windows.Input.Cursors.Help; }
        _fields.Children.Add(t);
    }

    public TextBox AddText(string label, string tip, string value = "")
    {
        AddLabel(label, tip);
        var tb = new TextBox { Text = value, ToolTip = tip };
        _fields.Children.Add(tb);
        return tb;
    }

    public ComboBox AddCombo<T>(string label, string tip, IEnumerable<T> items, T? selected, Func<T, string>? display = null)
    {
        AddLabel(label, tip);
        var cb = new ComboBox { ToolTip = tip };
        foreach (var i in items)
            cb.Items.Add(new ComboBoxItem { Content = display != null ? display(i) : i?.ToString(), Tag = i });
        foreach (ComboBoxItem ci in cb.Items) if (Equals(ci.Tag, selected)) cb.SelectedItem = ci;
        if (cb.SelectedIndex < 0 && cb.Items.Count > 0) cb.SelectedIndex = 0;
        _fields.Children.Add(cb);
        return cb;
    }

    public static T? Selected<T>(ComboBox cb) => cb.SelectedItem is ComboBoxItem { Tag: T t } ? t : default;

    public static void SetItemTooltips<T>(ComboBox cb, Func<T, string> tip)
    {
        foreach (ComboBoxItem ci in cb.Items) if (ci.Tag is T t) ci.ToolTip = tip(t);
    }

    public CheckBox AddCheck(string text, string tip, bool value = false)
    {
        var c = new CheckBox { Content = text, IsChecked = value, ToolTip = tip, Margin = new Thickness(0, 6, 0, 0) };
        _fields.Children.Add(c);
        return c;
    }

    public RadioButton AddRadio(string text, string tip, string group, bool value = false)
    {
        var r = new RadioButton { Content = text, GroupName = group, IsChecked = value, ToolTip = tip };
        _fields.Children.Add(r);
        return r;
    }

    public TextBlock AddInfo(string text, string calloutStyle = "Callout.Info")
    {
        var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        _fields.Children.Add(new Border { Style = (Style)FindResource(calloutStyle), Child = tb, Margin = new Thickness(0, 10, 0, 0) });
        return tb;
    }

    public TextBlock AddMuted(string text)
    {
        var tb = new TextBlock { Text = text, Style = (Style)FindResource("T.Muted"), Margin = new Thickness(0, 4, 0, 0) };
        _fields.Children.Add(tb);
        return tb;
    }

    public void AddSection(string title)
    {
        _fields.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("T.H2"), FontSize = 13.5, Margin = new Thickness(0, 16, 0, 0) });
    }

    public void AddElement(UIElement e) => _fields.Children.Add(e);
}

/// <summary>Reusable message boxes in the app's style.</summary>
public static class Ask
{
    public static bool Confirm(string title, string text, string okText = "Continue", bool danger = false)
    {
        var d = new FormDialog(title, null, okText, danger);
        d.AddMuted(text).FontSize = 13;
        return d.ShowDialog() == true;
    }

    public static void Info(string title, string text)
    {
        var d = new FormDialog(title, null, "OK");
        d.AddMuted(text).FontSize = 13;
        d.ShowDialog();
    }

    public static void Error(string title, string text)
    {
        var d = new FormDialog(title, null, "OK");
        d.AddInfo(text, "Callout.Danger");
        d.ShowDialog();
    }

}

/// <summary>Runs work on a background thread with a progress bar and a live log. Optional cancel.</summary>
public sealed class ProgressDialog : Window
{
    private readonly ProgressBar _bar = new() { Height = 8, Minimum = 0, Maximum = 1, IsIndeterminate = true, Margin = new Thickness(0, 12, 0, 4) };
    private readonly TextBlock _status = new() { Style = (Style)Application.Current.FindResource("T.Muted") };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, Height = 220, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = (FontFamily)Application.Current.FindResource("F.Mono"), FontSize = 11.5, Margin = new Thickness(0, 10, 0, 0),
    };
    private readonly Button _button = new() { Content = "Cancel", MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
    private readonly CancellationTokenSource _cts = new();
    private bool _done;
    public Exception? Error { get; private set; }

    private ProgressDialog(string title, bool cancellable)
    {
        Style = (Style)Application.Current.FindResource("Win.Dialog");
        Title = title;
        Owner = Application.Current.MainWindow is { IsLoaded: true } mw ? mw : null;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Width = 560 };
        sp.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("T.H2"), FontSize = 17 });
        sp.Children.Add(_bar);
        sp.Children.Add(_status);
        sp.Children.Add(_log);
        sp.Children.Add(_button);
        Content = sp;
        _button.IsEnabled = cancellable;
        _button.ToolTip = cancellable ? "Stops after the current step." : "This operation cannot be safely interrupted.";
        _button.Click += (_, _) =>
        {
            if (_done) { Close(); return; }
            _cts.Cancel();
            _button.IsEnabled = false;
            _status.Text = "Cancelling…";
        };
        Closing += (_, e) => { if (!_done) e.Cancel = true; };
    }

    public void AppendLog(string line) => Dispatcher.BeginInvoke(() =>
    {
        _log.AppendText(line + Environment.NewLine);
        _log.ScrollToEnd();
    });

    /// <summary>Shows the dialog and runs <paramref name="work"/>. Returns true on success.</summary>
    public static bool Run(string title, bool cancellable, Action<ProgressDialog, IProgress<JobProgress>, CancellationToken> work)
    {
        var d = new ProgressDialog(title, cancellable);
        var progress = new Progress<JobProgress>(p =>
        {
            d._bar.IsIndeterminate = false;
            d._bar.Value = p.Fraction;
            d._status.Text = p.Status;
        });
        d.Loaded += async (_, _) =>
        {
            try
            {
                await Task.Run(() => work(d, progress, d._cts.Token));
                d._status.Text = "Done.";
                d._status.Foreground = ColorKeyToBrush.Get("Success");
            }
            catch (OperationCanceledException)
            {
                d.Error = new OperationCanceledException();
                d._status.Text = "Cancelled.";
                d._status.Foreground = ColorKeyToBrush.Get("Warning");
            }
            catch (Exception ex)
            {
                d.Error = ex;
                d.AppendLog("ERROR: " + ex.Message);
                d._status.Text = "Failed: " + ex.Message;
                d._status.Foreground = ColorKeyToBrush.Get("Danger");
            }
            d._done = true;
            d._bar.IsIndeterminate = false;
            d._bar.Value = d.Error == null ? 1 : d._bar.Value;
            d._button.Content = "Close";
            d._button.IsEnabled = true;
            d._button.Style = (Style)d.FindResource("Btn.Primary");
        };
        d.ShowDialog();
        return d.Error == null;
    }
}

/// <summary>Progress report for long-running jobs.</summary>
public readonly record struct JobProgress(double Fraction, string Status);
