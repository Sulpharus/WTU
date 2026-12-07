using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WTU.Ui;
using Path = System.Windows.Shapes.Path;

namespace WTU;

/// <summary>
/// ~2.65 s intro: the squircle pops in, four tiles fly in from the corners and snap into the 2×2 grid, the top-right
/// tile flips over to reveal the wrench, a pulse ring and a shine sweep follow, then "WTU" rises in letter by letter.
/// Click or any key skips it. Raises <see cref="Finished"/> once.
/// </summary>
public sealed class SplashWindow : Window
{
    public event Action? Finished;
    private bool _done;
    private Storyboard? _sb;
    private readonly Grid _root = new() { Margin = new Thickness(24), RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Canvas _logo = new() { Width = Logo.Size, Height = Logo.Size };
    private readonly Border _progress = new() { HorizontalAlignment = HorizontalAlignment.Left, Width = 0, CornerRadius = new CornerRadius(1.5) };
    private readonly List<(UIElement el, string path, double? from, double to, double begin, double dur, IEasingFunction? ease)> _anims = [];

    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static readonly IEasingFunction InOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
    private static readonly IEasingFunction In = new CubicEase { EasingMode = EasingMode.EaseIn };
    private static IEasingFunction Back(double a = 0.45) => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = a };

    public SplashWindow()
    {
        Title = "WTU - Windows Toolbox Ultimate";
        Width = 600; Height = 400;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true; Topmost = true; Opacity = 0; Cursor = System.Windows.Input.Cursors.Hand;
        ToolTip = "Click to skip";
        FontFamily = (FontFamily)Application.Current.FindResource("F.Ui");
        Icon = Logo.Image();
        Build();
        Content = _root;
        Loaded += (_, _) => Play();
        MouseLeftButtonUp += (_, _) => Skip();
        KeyUp += (_, _) => Skip();
    }

    // ---------------- scene ----------------

    private void Build()
    {
        _root.RenderTransform = new ScaleTransform(0.96, 0.96);
        var card = new Border
        {
            CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            Background = new LinearGradientBrush(Color.FromRgb(0x24, 0x2C, 0x40), Color.FromRgb(0x12, 0x16, 0x20), new Point(0, 0), new Point(0.4, 1)),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.45, Color = Colors.Black },
        };
        _root.Children.Add(card);

        // soft glow behind the logo
        var glow = new Ellipse
        {
            Width = 360, Height = 260, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 0), Opacity = 0,
            Fill = new RadialGradientBrush(Color.FromArgb(0x66, 0x5B, 0x5B, 0xF0), Color.FromArgb(0x00, 0x5B, 0x5B, 0xF0)),
        };
        _root.Children.Add(glow);
        Anim(glow, "Opacity", 0, 1, 0.2, 0.9);

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -14, 0, 0) };
        _root.Children.Add(stack);

        // ----- logo, built from the same geometry as the icon -----
        var logoBox = new Viewbox { Width = 150, Height = 150, Child = _logo, ClipToBounds = false };
        stack.Children.Add(logoBox);
        var center = new Point(Logo.Size / 2, Logo.Size / 2);
        var squircleGeo = new RectangleGeometry(Logo.Squircle, Logo.SquircleRadius, Logo.SquircleRadius);

        // pulse ring (behind)
        var ring = new Ellipse
        {
            Width = 240, Height = 240, Stroke = new SolidColorBrush(Color.FromRgb(0x8B, 0x9C, 0xFF)), StrokeThickness = 4, Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(0.7, 0.7),
        };
        Canvas.SetLeft(ring, 8); Canvas.SetTop(ring, 8);
        _logo.Children.Add(ring);

        var squircle = new Path { Data = squircleGeo, Fill = Logo.BackgroundBrush(), Opacity = 0 };
        squircle.RenderTransform = new TransformGroup { Children = { new ScaleTransform(0.4, 0.4, center.X, center.Y), new RotateTransform(-14, center.X, center.Y) } };
        _logo.Children.Add(squircle);
        var highlight = new Path { Data = squircleGeo, Fill = Logo.HighlightBrush(), Opacity = 0 };
        _logo.Children.Add(highlight);

        // shine sweep, clipped to the squircle
        var shineHost = new Canvas { Width = Logo.Size, Height = Logo.Size, Clip = squircleGeo };
        var shine = new Rectangle
        {
            Width = 90, Height = 420, Opacity = 0,
            Fill = new LinearGradientBrush([new GradientStop(Color.FromArgb(0, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0x70, 255, 255, 255), 0.5), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1)], 0),
            RenderTransform = new TransformGroup { Children = { new RotateTransform(25), new TranslateTransform(-200, -80) } },
        };
        shineHost.Children.Add(shine);

        // tiles: 0, 2, 3 white; 1 starts white and flips to the amber wrench tile
        var corners = new[] { new Vector(-190, -170), new Vector(200, -180), new Vector(-200, 190), new Vector(190, 200) };
        var spins = new[] { -110.0, 95, 120, -100 };
        Path? whiteAccent = null;
        for (int i = 0; i < 4; i++)
        {
            var r = Logo.TileRect(i);
            var tc = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            var tile = new Path { Data = new RectangleGeometry(r, Logo.TileRadius, Logo.TileRadius), Fill = Logo.TileBrush(), Opacity = 0 };
            tile.RenderTransform = new TransformGroup
            {
                Children =
                {
                    new ScaleTransform(0.3, 0.3, tc.X, tc.Y),        // 0
                    new RotateTransform(spins[i], tc.X, tc.Y),      // 1
                    new TranslateTransform(corners[i].X, corners[i].Y), // 2
                    new ScaleTransform(1, 1, tc.X, tc.Y),           // 3: flip
                },
            };
            _logo.Children.Add(tile);
            double b = 0.32 + i * 0.09;
            Anim(tile, "Opacity", 0, 1, b, 0.18);
            Anim(tile, "RenderTransform.Children[0].ScaleX", 0.3, 1, b, 0.55, Back(0.35));
            Anim(tile, "RenderTransform.Children[0].ScaleY", 0.3, 1, b, 0.55, Back(0.35));
            Anim(tile, "RenderTransform.Children[1].Angle", spins[i], 0, b, 0.55, Out);
            Anim(tile, "RenderTransform.Children[2].X", corners[i].X, 0, b, 0.55, Back(0.6));
            Anim(tile, "RenderTransform.Children[2].Y", corners[i].Y, 0, b, 0.55, Back(0.6));
            if (i == Logo.AccentTile) whiteAccent = tile;
        }

        // the accent tile (amber + wrench), revealed by the flip
        var ar = Logo.TileRect(Logo.AccentTile);
        var ac = new Point(ar.X + ar.Width / 2, ar.Y + ar.Height / 2);
        var accent = new Canvas { Width = Logo.Size, Height = Logo.Size, RenderTransform = new ScaleTransform(0, 1, ac.X, ac.Y) };
        accent.Children.Add(new Path { Data = new RectangleGeometry(ar, Logo.TileRadius, Logo.TileRadius), Fill = Logo.AccentBrush() });
        var wrench = new Path { Data = Logo.Wrench(ar), Fill = Logo.WrenchBrush(), RenderTransform = new RotateTransform(-35, ac.X, ac.Y) };
        accent.Children.Add(wrench);
        _logo.Children.Add(accent);
        _logo.Children.Add(shineHost);

        // 0.00 squircle pops in with a twist
        Anim(squircle, "Opacity", 0, 1, 0.05, 0.25);
        Anim(squircle, "RenderTransform.Children[0].ScaleX", 0.4, 1, 0.05, 0.55, Back(0.5));
        Anim(squircle, "RenderTransform.Children[0].ScaleY", 0.4, 1, 0.05, 0.55, Back(0.5));
        Anim(squircle, "RenderTransform.Children[1].Angle", -14, 0, 0.05, 0.6, Out);
        Anim(highlight, "Opacity", 0, 1, 0.35, 0.4);
        // 0.98 flip: white tile folds away, the amber wrench tile unfolds
        Anim(whiteAccent!, "RenderTransform.Children[3].ScaleX", null, 0, 0.98, 0.12, In);
        Anim(accent, "RenderTransform.ScaleX", 0, 1, 1.10, 0.22, Back(0.8));
        Anim(wrench, "RenderTransform.Angle", -35, 0, 1.12, 0.45, new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 4 });
        // 1.20 pulse ring + shine
        Anim(ring, "Opacity", 0, 0.7, 1.20, 0.08);
        Anim(ring, "RenderTransform.ScaleX", 0.7, 1.55, 1.20, 0.75, Out);
        Anim(ring, "RenderTransform.ScaleY", 0.7, 1.55, 1.20, 0.75, Out);
        Anim(ring, "Opacity", null, 0, 1.40, 0.55, Out);
        Anim(shine, "Opacity", 0, 1, 1.35, 0.05);
        Anim(shine, "RenderTransform.Children[1].X", -200, 330, 1.35, 0.7, InOut);

        // ----- titles -----
        var letters = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) };
        string word = "WTU";
        for (int i = 0; i < word.Length; i++)
        {
            var t = new TextBlock
            {
                Text = word[i].ToString(), FontSize = 38, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Opacity = 0,
                Margin = new Thickness(1.5, 0, 1.5, 0), RenderTransform = new TranslateTransform(0, 18),
            };
            letters.Children.Add(t);
            double b = 1.22 + i * 0.08;
            Anim(t, "Opacity", 0, 1, b, 0.3);
            Anim(t, "RenderTransform.Y", 18, 0, b, 0.45, Back(0.9));
        }
        stack.Children.Add(letters);

        var sub = new TextBlock
        {
            Text = "WINDOWS TOOLBOX ULTIMATE", Foreground = new SolidColorBrush(Color.FromRgb(0xA9, 0xB4, 0xC6)), FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), Opacity = 0, RenderTransform = new TranslateTransform(0, 10),
        };
        stack.Children.Add(sub);
        Anim(sub, "Opacity", 0, 1, 1.50, 0.4);
        Anim(sub, "RenderTransform.Y", 10, 0, 1.50, 0.45);
        // letter-spacing look: widen the subtitle as it appears
        sub.LayoutTransform = new ScaleTransform(0.92, 1);
        Anim(sub, "LayoutTransform.ScaleX", 0.92, 1, 1.50, 0.6, Out);

        var tag = new TextBlock
        {
            Text = "Every tool you need. One place.", Foreground = new SolidColorBrush(Color.FromRgb(0x6F, 0x7B, 0x8F)), FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0), Opacity = 0,
        };
        stack.Children.Add(tag);
        Anim(tag, "Opacity", 0, 1, 1.75, 0.4);

        // progress hairline
        var track = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom, Height = 3, Margin = new Thickness(44, 0, 44, 26), CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)), Child = _progress,
        };
        _progress.Background = new LinearGradientBrush(Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0x8B, 0x5C, 0xF6), 0);
        _root.Children.Add(track);
        Anim(_progress, "Width", 0, 600 - 48 - 88, 0.10, 2.15, InOut);
    }

    private void Anim(UIElement el, string path, double? from, double to, double begin, double dur, IEasingFunction? ease = null) =>
        _anims.Add((el, path, from, to, begin, dur, ease));

    // ---------------- playback ----------------

    private void Play()
    {
        var sb = _sb = new Storyboard();
        void Add(DependencyObject target, string path, double? from, double to, double beginS, double durS, IEasingFunction? ease)
        {
            var a = new DoubleAnimation { To = to, BeginTime = TimeSpan.FromSeconds(beginS), Duration = TimeSpan.FromSeconds(durS), EasingFunction = ease ?? Out };
            if (from is { } f) a.From = f;
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, new PropertyPath(path));
            sb.Children.Add(a);
        }
        // window in / out
        Add(this, "Opacity", 0, 1, 0, 0.25, Out);
        Add(_root, "RenderTransform.ScaleX", 0.96, 1, 0, 0.45, Out);
        Add(_root, "RenderTransform.ScaleY", 0.96, 1, 0, 0.45, Out);
        foreach (var a in _anims) Add(a.el, a.path, a.from, a.to, a.begin, a.dur, a.ease);
        Add(this, "Opacity", null, 0, 2.30, 0.35, InOut);
        Add(_root, "RenderTransform.ScaleX", null, 1.03, 2.30, 0.35, InOut);
        Add(_root, "RenderTransform.ScaleY", null, 1.03, 2.30, 0.35, InOut);

        sb.Completed += (_, _) => Finish();
        sb.Begin(this, true);

        // Debug aid: --splash-frames <dir> renders the animation every 0.1 s to PNGs, then exits.
        if (App.ArgValue("--splash-frames") is { } dir) RenderFrames(sb, dir);
    }

    private void RenderFrames(Storyboard sb, string dir)
    {
        Directory.CreateDirectory(dir);
        _done = true; // never continue into the app from a frame dump
        sb.Pause(this);
        for (int ms = 0; ms <= 2700; ms += 100)
        {
            sb.SeekAlignedToLastTick(this, TimeSpan.FromMilliseconds(ms), TimeSeekOrigin.BeginTime);
            _root.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF5, 0xF6, 0xF8)), null, new Rect(0, 0, ActualWidth, ActualHeight));
                dc.PushOpacity(Opacity);
                dc.DrawRectangle(new VisualBrush(_root), null, new Rect(0, 0, ActualWidth, ActualHeight));
            }
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(System.IO.Path.Combine(dir, $"frame-{ms:0000}.png"));
            enc.Save(fs);
        }
        Application.Current.Shutdown();
    }

    private void Skip()
    {
        if (_done) return;
        _sb?.Stop(this);
        Finish();
    }

    private void Finish()
    {
        if (_done) return;
        _done = true;
        Finished?.Invoke();
    }
}
