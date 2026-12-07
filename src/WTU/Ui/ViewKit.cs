using System.Windows;
using System.Windows.Controls;

namespace WTU.Ui;

/// <summary>Small helpers for views built in code so they share the same look.</summary>
public static class ViewKit
{
    public static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    public static StackPanel Page(string title, string subtitle, out ScrollViewer scroller)
    {
        var sp = new StackPanel { Margin = new Thickness(24, 18, 24, 24), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Left };
        sp.Children.Add(new TextBlock { Text = title, Style = Res<Style>("T.H1") });
        sp.Children.Add(new TextBlock { Text = subtitle, Style = Res<Style>("T.Muted"), FontSize = 13, Margin = new Thickness(0, 4, 0, 14) });
        scroller = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return sp;
    }

    public static Border Card(string title, string text, out StackPanel body, string? style = null)
    {
        body = new StackPanel();
        body.Children.Add(new TextBlock { Text = title, Style = Res<Style>("T.H2") });
        if (!string.IsNullOrEmpty(text))
            body.Children.Add(new TextBlock { Text = text, Style = Res<Style>("T.Muted"), FontSize = 12.5, Margin = new Thickness(0, 4, 0, 8) });
        return new Border { Style = Res<Style>(style ?? "Card"), Child = body, Margin = new Thickness(0, 0, 0, 12) };
    }

    public static Border Callout(string text, string style)
    {
        return new Border { Style = Res<Style>(style), Margin = new Thickness(0, 0, 0, 12), Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 } };
    }

    public static Button Button(string text, string tip, RoutedEventHandler click, string style = "Btn.Base")
    {
        var b = new Button { Content = text, ToolTip = tip, Style = Res<Style>(style), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 8, 0) };
        b.Click += click;
        return b;
    }

    public static Grid Row(params UIElement[] items)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        for (int i = 0; i < items.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(items[i], i);
            if (i > 0 && items[i] is FrameworkElement fe) fe.Margin = new Thickness(8, 0, 0, 0);
            g.Children.Add(items[i]);
        }
        return g;
    }

    public static TextBlock Label(string text, string? tip = null) =>
        new() { Text = tip == null ? text : text + "  ⓘ", ToolTip = tip, Style = Res<Style>("T.Label") };

}
