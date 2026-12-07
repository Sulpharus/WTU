using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WTU.Ui;

/// <summary>
/// The WTU logo, drawn in code on a 256×256 grid: a blue→violet squircle holding a 2×2 grid of tiles
/// (a nod to Windows); the top-right tile is amber and carries a wrench (the toolbox).
/// The same geometry feeds the sidebar logo, the splash animation and the generated app.ico.
/// </summary>
public static class Logo
{
    public const double Size = 256;
    public static readonly Rect Squircle = new(8, 8, 240, 240);
    public const double SquircleRadius = 58;
    public const double Tile = 68, Gap = 14, TileRadius = 15;
    public static readonly double Origin = (Size - (2 * Tile + Gap)) / 2;

    /// <summary>Tile rectangles: 0 = top-left, 1 = top-right (accent), 2 = bottom-left, 3 = bottom-right.</summary>
    public static Rect TileRect(int i) => new(Origin + (i % 2) * (Tile + Gap), Origin + (i / 2) * (Tile + Gap), Tile, Tile);

    public const int AccentTile = 1;

    public static Brush BackgroundBrush() => Freeze(new LinearGradientBrush(
        [new GradientStop(Color.FromRgb(0x3B, 0x82, 0xF6), 0), new GradientStop(Color.FromRgb(0x6D, 0x28, 0xD9), 1)],
        new Point(0, 0), new Point(1, 1)));

    public static Brush HighlightBrush() => Freeze(new RadialGradientBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF), Color.FromArgb(0, 0xFF, 0xFF, 0xFF))
    { Center = new Point(0.25, 0.15), GradientOrigin = new Point(0.25, 0.15), RadiusX = 0.8, RadiusY = 0.6 });

    public static Brush TileBrush() => Freeze(new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)));

    public static Brush AccentBrush() => Freeze(new LinearGradientBrush(
        [new GradientStop(Color.FromRgb(0xFD, 0xC2, 0x4F), 0), new GradientStop(Color.FromRgb(0xF5, 0x8A, 0x0B), 1)],
        new Point(0, 0), new Point(1, 1)));

    public static Brush WrenchBrush() => Freeze(new SolidColorBrush(Colors.White));

    /// <summary>A wrench lying diagonally (handle bottom-left, open jaw top-right), fitted into <paramref name="tile"/>.</summary>
    public static Geometry Wrench(Rect tile)
    {
        // Built along the x axis (0..100, centred on y = 0), then rotated -45° into the tile.
        var handle = new RectangleGeometry(new Rect(0, -10, 72, 20), 10, 10);
        var head = new EllipseGeometry(new Point(78, 0), 24, 24);
        var jaw = new RectangleGeometry(new Rect(76, -9, 40, 18), 2, 2);
        var hole = new EllipseGeometry(new Point(10, 0), 3.6, 3.6);
        Geometry g = Geometry.Combine(Geometry.Combine(handle, head, GeometryCombineMode.Union, null),
                                      jaw, GeometryCombineMode.Exclude, null);
        g = Geometry.Combine(g, hole, GeometryCombineMode.Exclude, null);
        double s = tile.Width / 100 * 0.9;
        var tg = new TransformGroup();
        tg.Children.Add(new TranslateTransform(-50, 0));
        tg.Children.Add(new ScaleTransform(s, s));
        tg.Children.Add(new RotateTransform(-45));
        tg.Children.Add(new TranslateTransform(tile.X + tile.Width / 2, tile.Y + tile.Height / 2));
        var pg = PathGeometry.CreateFromGeometry(g);
        pg.Transform = tg;
        var flat = pg.GetFlattenedPathGeometry();
        flat.Freeze();
        return flat;
    }

    /// <summary>The full logo. <paramref name="detailed"/> = false drops the wrench/highlight for 16–24 px.</summary>
    public static Drawing Create(bool detailed = true)
    {
        var dg = new DrawingGroup();
        dg.Children.Add(new GeometryDrawing(BackgroundBrush(), null, new RectangleGeometry(Squircle, SquircleRadius, SquircleRadius)));
        if (detailed)
            dg.Children.Add(new GeometryDrawing(HighlightBrush(), null, new RectangleGeometry(Squircle, SquircleRadius, SquircleRadius)));
        double r = detailed ? TileRadius : 10;
        for (int i = 0; i < 4; i++)
        {
            var rect = TileRect(i);
            if (!detailed) rect.Inflate(4, 4); // chunkier tiles read better at 16 px
            dg.Children.Add(new GeometryDrawing(i == AccentTile ? AccentBrush() : TileBrush(), null, new RectangleGeometry(rect, r, r)));
        }
        if (detailed)
            dg.Children.Add(new GeometryDrawing(WrenchBrush(), null, Wrench(TileRect(AccentTile))));
        // keep the full 256×256 bounds so it scales predictably
        dg.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, Size, Size))));
        dg.Freeze();
        return dg;
    }

    public static DrawingImage Image(bool detailed = true)
    {
        var img = new DrawingImage(Create(detailed));
        img.Freeze();
        return img;
    }

    public static byte[] RenderPng(int px)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(px / Size, px / Size));
            dc.DrawDrawing(Create(detailed: px > 24));
        }
        var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>--render-icon &lt;dir&gt;: writes app.ico (16–256 px, PNG entries) and logo-256.png into dir.</summary>
    public static void RenderIcon(string dir)
    {
        Directory.CreateDirectory(dir);
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
        var pngs = sizes.Select(RenderPng).ToList();
        using (var fs = File.Create(Path.Combine(dir, "app.ico")))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(pngs[i].Length); w.Write(offset);
                offset += pngs[i].Length;
            }
            foreach (var p in pngs) w.Write(p);
        }
        File.WriteAllBytes(Path.Combine(dir, "logo-256.png"), pngs[^1]);
        File.WriteAllBytes(Path.Combine(dir, "logo-32.png"), RenderPng(32));
        File.WriteAllBytes(Path.Combine(dir, "logo-16.png"), RenderPng(16));
    }

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}
