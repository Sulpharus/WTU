using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace WTU.Ui;

/// <summary>Palette key ("Accent", "Danger" …) → brush from the active theme.</summary>
public sealed class ColorKeyToBrush : IValueConverter
{
    public static Brush Get(string key) => Application.Current.TryFindResource("B." + key) as Brush ?? Brushes.Gray;
    public object Convert(object value, Type t, object p, CultureInfo c) => Get(value as string ?? "TextMuted");
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c) => (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NullToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type t, object p, CultureInfo c) => (value != null && value is not "") ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
