using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace BlueStar.App.Controls.Scenes;

/// <summary>
/// Drawing toolkit of the illustrated backdrops and card ornaments: frozen brushes, pens and geometries, seeded
/// silhouettes (ridges, gears, flakes, petals, bolts) and soft glows. Nothing here allocates per frame - scenes call it once
/// while they build and keep the frozen result.
/// </summary>
internal static class K
{
    public static Color A(Color c, double alpha) => Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), c.R, c.G, c.B);

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Clamp(a.R + (b.R - a.R) * t, 0, 255), (byte)Math.Clamp(a.G + (b.G - a.G) * t, 0, 255), (byte)Math.Clamp(a.B + (b.B - a.B) * t, 0, 255));

    public static Color Lit(Color c, double t) => Mix(c, Colors.White, t);
    public static Color Dim(Color c, double t) => Mix(c, Colors.Black, t);
    public static Color Hex(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>Rotates the hue by <paramref name="deg"/> (keeps saturation and value).</summary>
    public static Color Hue(Color c, double deg)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        double h = d == 0 ? 0 : max == r ? ((g - b) / d + 6) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h = ((h * 60 + deg) % 360 + 360) % 360;
        double s = max == 0 ? 0 : d / max;
        double C = max * s, X = C * (1 - Math.Abs(h / 60 % 2 - 1)), m = max - C;
        var (rr, gg, bb) = (int)(h / 60) switch { 0 => (C, X, 0.0), 1 => (X, C, 0.0), 2 => (0.0, C, X), 3 => (0.0, X, C), 4 => (X, 0.0, C), _ => (C, 0.0, X) };
        return Color.FromRgb((byte)((rr + m) * 255), (byte)((gg + m) * 255), (byte)((bb + m) * 255));
    }

    /// <summary>A neon tube: wide halo, tube body, hot core.</summary>
    public static void Tube(DrawingContext dc, Geometry g, Color c, double width = 4, double alpha = 1)
    {
        dc.DrawGeometry(null, Pn(c, width * 4.5, 0.10 * alpha, PenLineCap.Round), g);
        dc.DrawGeometry(null, Pn(c, width * 2, 0.28 * alpha, PenLineCap.Round), g);
        dc.DrawGeometry(null, Pn(c, width, 0.95 * alpha, PenLineCap.Round), g);
        dc.DrawGeometry(null, Pn(Lit(c, 0.75), width * 0.4, 0.9 * alpha, PenLineCap.Round), g);
    }

    public static T Fz<T>(T f) where T : Freezable
    {
        if (f.CanFreeze) f.Freeze();
        return f;
    }

    public static SolidColorBrush Br(Color c, double alpha = 1) => Fz(new SolidColorBrush(alpha >= 1 ? c : A(c, alpha)));

    public static Pen Pn(Color c, double w, double alpha = 1, PenLineCap cap = PenLineCap.Flat, double[]? dash = null) =>
        Fz(new Pen(Br(c, alpha), w)
        {
            StartLineCap = cap, EndLineCap = cap, LineJoin = PenLineJoin.Round,
            DashStyle = dash is null ? DashStyles.Solid : new DashStyle(dash, 0)
        });

    /// <summary>Vertical gradient, offsets 0 (top) to 1 (bottom).</summary>
    public static LinearGradientBrush V(params (double At, Color C)[] stops) => Lin(new Point(0, 0), new Point(0, 1), stops);

    public static LinearGradientBrush Hz(params (double At, Color C)[] stops) => Lin(new Point(0, 0), new Point(1, 0), stops);

    public static LinearGradientBrush Lin(Point s, Point e, params (double At, Color C)[] stops)
    {
        var b = new LinearGradientBrush { StartPoint = s, EndPoint = e };
        foreach (var (at, c) in stops) b.GradientStops.Add(new GradientStop(c, at));
        return Fz(b);
    }

    public static RadialGradientBrush Rad(params (double At, Color C)[] stops)
    {
        var b = new RadialGradientBrush();
        foreach (var (at, c) in stops) b.GradientStops.Add(new GradientStop(c, at));
        return Fz(b);
    }

    private static readonly Dictionary<(Color, int), RadialGradientBrush> GlowBrushes = [];

    /// <summary>A soft radial light: <paramref name="c"/> at the centre fading out at <paramref name="r"/>.</summary>
    public static void Glow(DrawingContext dc, double x, double y, double r, Color c, double alpha) => GlowE(dc, x, y, r, r, c, alpha);

    public static void GlowE(DrawingContext dc, double x, double y, double rx, double ry, Color c, double alpha)
    {
        var key = (c, (int)(alpha * 1000));
        if (!GlowBrushes.TryGetValue(key, out var b))
        {
            if (GlowBrushes.Count > 400) GlowBrushes.Clear();
            GlowBrushes[key] = b = Rad((0, A(c, alpha)), (0.45, A(c, alpha * 0.4)), (1, A(c, 0)));
        }
        dc.DrawEllipse(b, null, new Point(x, y), rx, ry);
    }

    // ---- geometry -------------------------------------------------------------------------------------------

    public static StreamGeometry Poly(IReadOnlyList<Point> pts, bool closed = true, bool filled = true)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(pts[0], filled, closed);
            c.PolyLineTo(pts.Skip(1).ToList(), true, true);
        }
        return Fz(g);
    }

    /// <summary>A smooth curve through the points (quadratic segments between midpoints).</summary>
    public static StreamGeometry Curve(IReadOnlyList<Point> pts, bool closed = false, bool filled = false)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            if (pts.Count < 3)
            {
                c.BeginFigure(pts[0], filled, closed);
                c.LineTo(pts[^1], true, true);
            }
            else if (closed)
            {
                c.BeginFigure(Mid(pts[^1], pts[0], true), filled, true);
                for (var i = 0; i < pts.Count; i++) c.QuadraticBezierTo(pts[i], Mid(pts[i], pts[(i + 1) % pts.Count], true), true, true);
            }
            else
            {
                c.BeginFigure(pts[0], filled, false);
                for (var i = 1; i < pts.Count - 1; i++) c.QuadraticBezierTo(pts[i], Mid(pts[i], pts[i + 1], true), true, true);
                c.LineTo(pts[^1], true, true);
            }
        }
        return Fz(g);
    }

    private static Point Mid(Point a, Point b, bool really) => really ? new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2) : a;

    /// <summary>Hills / mountains: jittered height samples every <paramref name="step"/> px, summed with two slow waves.</summary>
    public static List<Point> Ridge(Random rnd, double w, double y, double amp, double step, double rough = 0.5, double waves = 2)
    {
        var pts = new List<Point>();
        var p1 = rnd.NextDouble() * 6.28;
        var p2 = rnd.NextDouble() * 6.28;
        for (double x = -step; x <= w + step * 1.5; x += step)
        {
            var wave = Math.Sin(x / w * 3.14 * waves + p1) * 0.55 + Math.Sin(x / w * 3.14 * waves * 2.3 + p2) * 0.3;
            pts.Add(new Point(x, y - amp * (0.5 + 0.5 * wave) - (rnd.NextDouble() - 0.5) * amp * rough));
        }
        return pts;
    }

    /// <summary>Closes a ridge down to <paramref name="bottom"/>; angular (mountains) or smooth (hills).</summary>
    public static StreamGeometry Land(List<Point> top, double bottom, bool smooth = false)
    {
        var all = new List<Point>(top) { new(top[^1].X, bottom), new(top[0].X, bottom) };
        if (!smooth) return Poly(all);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(top[0], true, true);
            for (var i = 1; i < top.Count - 1; i++) c.QuadraticBezierTo(top[i], Mid(top[i], top[i + 1], true), true, true);
            c.LineTo(top[^1], true, true);
            c.LineTo(new Point(top[^1].X, bottom), true, true);
            c.LineTo(new Point(top[0].X, bottom), true, true);
        }
        return Fz(g);
    }

    public static StreamGeometry Star4(Point c, double r, double waist = 0.16)
    {
        var w = r * waist;
        return Poly([new(c.X, c.Y - r), new(c.X + w, c.Y - w), new(c.X + r, c.Y), new(c.X + w, c.Y + w),
            new(c.X, c.Y + r), new(c.X - w, c.Y + w), new(c.X - r, c.Y), new(c.X - w, c.Y - w)]);
    }

    /// <summary>A six-armed frost crystal with side barbs (stroke only).</summary>
    public static StreamGeometry Flake(Point c, double r, bool barbs = true)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (var i = 0; i < 6; i++)
            {
                var a = i * Math.PI / 3;
                var (s, co) = (Math.Sin(a), Math.Cos(a));
                ctx.BeginFigure(c, false, false);
                ctx.LineTo(new Point(c.X + co * r, c.Y + s * r), true, false);
                if (!barbs) continue;
                foreach (var f in new[] { 0.45, 0.72 })
                {
                    var b = new Point(c.X + co * r * f, c.Y + s * r * f);
                    foreach (var side in new[] { -1, 1 })
                    {
                        var a2 = a + side * 0.9;
                        ctx.BeginFigure(b, false, false);
                        ctx.LineTo(new Point(b.X + Math.Cos(a2) * r * 0.26 * (1.2 - f * 0.5), b.Y + Math.Sin(a2) * r * 0.26 * (1.2 - f * 0.5)), true, false);
                    }
                }
            }
        }
        return Fz(g);
    }

    /// <summary>A leaf/petal with its base at <paramref name="at"/>, pointing along <paramref name="angle"/> (radians).</summary>
    public static StreamGeometry Petal(Point at, double len, double wid, double angle, double notch = 0.12)
    {
        Point T(double u, double v) => new(at.X + Math.Cos(angle) * u - Math.Sin(angle) * v, at.Y + Math.Sin(angle) * u + Math.Cos(angle) * v);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(T(0, 0), true, true);
            c.BezierTo(T(len * 0.2, -wid), T(len * 0.85, -wid * 0.9), T(len * (1 - notch), -wid * 0.18), true, true);
            c.LineTo(T(len, 0), true, true);
            c.LineTo(T(len * (1 - notch), wid * 0.18), true, true);
            c.BezierTo(T(len * 0.85, wid * 0.9), T(len * 0.2, wid), T(0, 0), true, true);
        }
        return Fz(g);
    }

    /// <summary>A jagged lightning path between two points.</summary>
    public static StreamGeometry Bolt(Random rnd, Point a, Point b, int segs, double jitter, bool filled = false)
    {
        var pts = new List<Point> { a };
        for (var i = 1; i < segs; i++)
        {
            var t = (double)i / segs;
            pts.Add(new Point(a.X + (b.X - a.X) * t + (rnd.NextDouble() - 0.5) * jitter, a.Y + (b.Y - a.Y) * t + (rnd.NextDouble() - 0.5) * jitter * 0.3));
        }
        pts.Add(b);
        return Poly(pts, false, filled);
    }

    /// <summary>A toothed ring (outer teeth, a window cut out) plus hexagonal hub and spokes, in one geometry.</summary>
    public static Geometry Gear(Point c, double r, int teeth, double depth = 0.14, int spokes = 5, double hole = 0.7)
    {
        var outer = new List<Point>();
        var n = teeth * 4;
        for (var i = 0; i < n; i++)
        {
            var a = Math.PI * 2 * i / n - Math.PI / 2;
            var rr = i % 4 is 1 or 2 ? r * (1 + depth) : r;
            outer.Add(new Point(c.X + Math.Cos(a) * rr, c.Y + Math.Sin(a) * rr));
        }
        var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        var ring = new GeometryGroup { FillRule = FillRule.EvenOdd };
        ring.Children.Add(Poly(outer));
        ring.Children.Add(new EllipseGeometry(c, r * hole, r * hole));
        g.Children.Add(ring);
        var hub = new List<Point>();
        for (var i = 0; i < 6; i++) hub.Add(new Point(c.X + Math.Cos(i * Math.PI / 3) * r * 0.2, c.Y + Math.Sin(i * Math.PI / 3) * r * 0.2));
        g.Children.Add(Poly(hub));
        for (var i = 0; i < spokes; i++)
        {
            var a = Math.PI * 2 * i / spokes;
            var d = new Vector(Math.Cos(a), Math.Sin(a));
            var n2 = new Vector(-d.Y, d.X) * r * 0.045;
            Point P(double u, Vector side) => new(c.X + d.X * u + side.X, c.Y + d.Y * u + side.Y);
            g.Children.Add(Poly([P(r * 0.1, -n2), P(r * hole + 1, -n2), P(r * hole + 1, n2), P(r * 0.1, n2)]));
        }
        return Fz(g);
    }

    private static readonly Dictionary<string, Typeface> Faces = [];

    public static Geometry Text(string s, double size, string family, Point at, bool bold = false)
    {
        var key = family + bold;
        if (!Faces.TryGetValue(key, out var face))
            Faces[key] = face = new Typeface(new FontFamily(family), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1.0);
        return Fz(ft.BuildGeometry(at));
    }

    // ---- scattered detail -----------------------------------------------------------------------------------

    /// <summary>Tiny square specks (never dots: no paired circles in any backdrop).</summary>
    public static void Specks(DrawingContext dc, Random rnd, Rect area, int n, double minSize, double maxSize, Color c, double aMin, double aMax)
    {
        for (var i = 0; i < n; i++)
        {
            var s = minSize + rnd.NextDouble() * (maxSize - minSize);
            var a = aMin + rnd.NextDouble() * (aMax - aMin);
            dc.DrawRectangle(Br(c, a), null, new Rect(area.X + rnd.NextDouble() * area.Width, area.Y + rnd.NextDouble() * area.Height, s, s));
        }
    }

    public static void Sparks(DrawingContext dc, Random rnd, Rect area, int n, double minR, double maxR, Color c, double aMin, double aMax)
    {
        for (var i = 0; i < n; i++)
        {
            var r = minR + rnd.NextDouble() * (maxR - minR);
            var p = new Point(area.X + rnd.NextDouble() * area.Width, area.Y + rnd.NextDouble() * area.Height);
            dc.DrawGeometry(Br(c, aMin + rnd.NextDouble() * (aMax - aMin)), null, Star4(p, r));
        }
    }

    /// <summary>Runs <paramref name="at"/> at the nine tile offsets so art crossing a tile edge continues on the other side.</summary>
    public static void Wrap(double tw, double th, Action<double, double> at)
    {
        for (var ix = -1; ix <= 1; ix++)
            for (var iy = -1; iy <= 1; iy++) at(ix * tw, iy * th);
    }

    public static Rect R(double x, double y, double w, double h) => new(x, y, Math.Max(0, w), Math.Max(0, h));

    /// <summary>Fills the whole area with the vertical gradient.</summary>
    public static void Fill(DrawingContext dc, double w, double h, Brush b) => dc.DrawRectangle(b, null, new Rect(0, 0, w, h));

    /// <summary>Darkens the borders so the scene never fights the panels at the edge.</summary>
    public static void Vignette(DrawingContext dc, double w, double h, double alpha) =>
        dc.DrawRectangle(Rad((0.55, A(Colors.Black, 0)), (1, A(Colors.Black, alpha))), null, new Rect(-w * 0.1, -h * 0.1, w * 1.2, h * 1.2));

    /// <summary>A rectangle with the 4-6 px corner the app uses everywhere (never a pill).</summary>
    public static void Box(DrawingContext dc, Brush? fill, Pen? pen, Rect r, double radius = 4) => dc.DrawRoundedRectangle(fill, pen, r, radius, radius);
}
