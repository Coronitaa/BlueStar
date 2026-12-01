using System.Windows;
using System.Windows.Media;
using BlueStar.App.Controls.Scenes;
using static BlueStar.App.Controls.Scenes.K;

namespace BlueStar.App.Services;

/// <summary>The colours a skin motif paints with: the style's accent, its second colour and the card surface.</summary>
internal sealed record MotifPalette(Color Accent, Color Secondary, Color Surface);

/// <summary>Draws one motif on a card of the given size (corner radius <paramref name="r"/>). Stays within the first ~24 px of the edges so it never covers content.</summary>
internal delegate void MotifDraw(DrawingContext dc, double w, double h, double r, MotifPalette p);

/// <summary>
/// The illustrated corner and edge art of each style's cards, one small drawing per style (ids = style ids). Drawn by the
/// skin adorner only when a layout changes, from tiny geometries; nothing here animates.
/// </summary>
internal static partial class SkinMotifs
{
    private static readonly Dictionary<string, MotifDraw> Table = Build();

    public static MotifDraw? Get(string? id) => id is not null && Table.TryGetValue(id, out var d) ? d : null;

    public static IEnumerable<string> Ids => Table.Keys;

    private static Dictionary<string, MotifDraw> Build() => new()
    {
        ["oled"] = Oled, ["abyss"] = Abyss, ["coffee"] = Coffee, ["slate"] = Slate, ["aurora"] = Aurora, ["crimson"] = Crimson,
        ["neon"] = Neon, ["cyberpunk"] = Cyber, ["retrowave"] = Retro, ["terminal"] = Terminal, ["matrix"] = Matrix,
        ["steampunk"] = Steam, ["space"] = Space, ["blackglass"] = Glass, ["inferno"] = Inferno, ["blueprint"] = Blueprint,
        ["goldluxury"] = Gold, ["vaporwave"] = Vapor, ["frost"] = Frost, ["sakura"] = Sakura, ["brutalist"] = Brutal,
        ["holographic"] = Holo, ["lavalamp"] = Lava, ["tactical"] = Tactical, ["storm"] = Storm,
    };

    /// <summary>Runs <paramref name="topLeft"/> at the top-left corner and mirrored at the corners selected by <paramref name="mask"/> (1 TL, 2 TR, 4 BL, 8 BR).</summary>
    private static void Each(DrawingContext dc, double w, double h, Action topLeft, int mask = 15)
    {
        if ((mask & 1) != 0) topLeft();
        foreach (var (bit, m) in new[] { (2, new Matrix(-1, 0, 0, 1, w, 0)), (4, new Matrix(1, 0, 0, -1, 0, h)), (8, new Matrix(-1, 0, 0, -1, w, h)) })
        {
            if ((mask & bit) == 0) continue;
            dc.PushTransform(new MatrixTransform(m));
            topLeft();
            dc.Pop();
        }
    }

    private static Point P(double x, double y) => new(x, y);

    private static void Line(DrawingContext dc, Color c, double width, double alpha, params Point[] pts) =>
        dc.DrawGeometry(null, Pn(c, width, alpha, PenLineCap.Round), Poly(pts, false, false));

    private static void Hex(DrawingContext dc, double x, double y, double s, Color c, double alpha)
    {
        var pts = new List<Point>();
        for (var i = 0; i < 6; i++) pts.Add(P(x + Math.Cos(i * Math.PI / 3) * s, y + Math.Sin(i * Math.PI / 3) * s));
        dc.DrawGeometry(Br(c, alpha), Pn(Colors.Black, 1, alpha * 0.5), Poly(pts));
    }

    // ---- motifs ---------------------------------------------------------------------------------------------

    private static void Oled(DrawingContext dc, double w, double h, double r, MotifPalette p) =>
        Each(dc, w, h, () => Line(dc, p.Accent, 1, 0.55, P(1, 12), P(1, 1), P(12, 1)), 9);

    private static void Abyss(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        var wave = new List<Point>();
        for (double x = r; x <= w - r; x += 6) wave.Add(P(x, h - 3 + Math.Sin(x / 11) * 1.6));
        if (wave.Count > 2) dc.DrawGeometry(null, Pn(p.Accent, 1.2, 0.35), Curve(wave));
        // light rays fanning from the top left
        for (var i = 0; i < 3; i++)
            dc.DrawGeometry(V((0, A(Lit(p.Accent, 0.4), 0.14)), (1, A(p.Accent, 0))), null, Poly([P(10 + i * 14, 0), P(16 + i * 14, 0), P(44 + i * 20, 34), P(30 + i * 20, 34)]));
        // kelp at the bottom right
        for (var i = 0; i < 3; i++)
        {
            var x = w - 10 - i * 7;
            dc.DrawGeometry(null, Pn(Mix(p.Secondary, Colors.Black, 0.3), 2, 0.5, PenLineCap.Round), Curve([P(x, h), P(x - 4 + i, h - 10), P(x + 3, h - 20 - i * 3), P(x - 2, h - 30 - i * 4)]));
        }
    }

    private static void Coffee(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        // leather stitching and corner tabs
        dc.DrawRoundedRectangle(null, Pn(p.Secondary, 1, 0.45, PenLineCap.Flat, [4, 3]), new Rect(6, 6, w - 12, h - 12), 3, 3);
        Each(dc, w, h, () => dc.DrawGeometry(Br(Dim(p.Accent, 0.4), 0.5), null, Poly([P(0, 0), P(20, 0), P(0, 20)])), 9);
        Each(dc, w, h, () => dc.DrawLine(Pn(Lit(p.Accent, 0.3), 1, 0.4), P(2, 17), P(17, 2)), 9);
    }

    private static void Slate(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        dc.DrawLine(Pn(Colors.White, 1, 0.10), P(r, 1), P(w - r, 1));
        dc.DrawLine(Pn(Colors.White, 1, 0.07), P(1, r), P(1, h - r));
        dc.DrawLine(Pn(Colors.Black, 1.5, 0.35), P(r, h - 1), P(w - r, h - 1));
        dc.DrawLine(Pn(Colors.Black, 1.5, 0.35), P(w - 1, r), P(w - 1, h - r));
        Each(dc, w, h, () => Line(dc, p.Accent, 1, 0.5, P(0, 14), P(14, 0)), 15);
        Hex(dc, 11, 11, 3.5, p.Accent, 0.7);
        Hex(dc, w - 11, h - 11, 3.5, p.Accent, 0.7);
    }

    private static void Aurora(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        var brushes = new Brush[12];
        for (var i = 0; i < 12; i++)
        {
            var c = Mix(p.Accent, p.Secondary, i / 11.0);
            brushes[i] = V((0, A(c, 0.7)), (1, A(c, 0)));
        }
        var x0 = r; // start where the straight edge starts, so the rays never leave the rounded corner
        for (var x = x0; x < w - x0; x += 4)
        {
            var u = x / w;
            var len = 7 + 12 * Math.Abs(Math.Sin(u * 9 + 1)) * (0.6 + 0.4 * Math.Sin(u * 3));
            dc.DrawRectangle(brushes[Math.Clamp((int)(u * 12), 0, 11)], null, new Rect(x, 0, 3, len));
        }
    }

    private static void Crimson(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        var gold = p.Secondary;
        dc.DrawRoundedRectangle(null, Pn(gold, 1, 0.45), new Rect(4, 4, w - 8, h - 8), Math.Max(0, r - 3), Math.Max(0, r - 3));
        for (double x = r + 6; x < w - r - 14; x += 14)
        {
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(P(x, 0), false, false);
                g.ArcTo(P(x + 14, 0), new Size(7, 6), 0, false, SweepDirection.Counterclockwise, true, true);
            }
            arc.Freeze();
            dc.DrawGeometry(null, Pn(gold, 1, 0.4), arc);
        }
        Each(dc, w, h, () => dc.DrawGeometry(null, Pn(gold, 1.6, 0.8, PenLineCap.Round), Curve([P(3, 24), P(3, 10), P(10, 3), P(24, 3), P(24, 8), P(16, 8), P(10, 14), P(10, 20)])), 15);
    }

    private static void Neon(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        Each(dc, w, h, () => Tube(dc, Poly([P(1.5, 18), P(1.5, 6), P(6, 1.5), P(18, 1.5)], false, false), p.Accent, 1.6, 0.9), 15);
        Tube(dc, Poly([P(w - 30, 1.5), P(w - 22, 9)], false, false), p.Secondary, 1.2, 0.7);
    }

    private static void Cyber(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        dc.DrawRectangle(Br(p.Accent), null, new Rect(10, 0, 30, 3));
        dc.DrawRectangle(Br(p.Accent, 0.4), null, new Rect(44, 0, 8, 3));
        dc.DrawLine(Pn(p.Accent, 1.5, 0.9), P(w - 20, h), P(w, h - 20));
        dc.DrawLine(Pn(p.Accent, 1, 0.5), P(w - 26, h), P(w, h - 26));
        // trace with nodes at the bottom left
        var tr = Poly([P(0, h - 22), P(8, h - 22), P(14, h - 16), P(14, h - 6), P(24, h - 6)], false, false);
        dc.DrawGeometry(null, Pn(p.Secondary, 1, 0.55), tr);
        dc.DrawRectangle(Br(p.Secondary, 0.9), null, new Rect(22, h - 8, 4, 4));
        for (var i = 0; i < 4; i++)
            dc.DrawGeometry(Br(p.Accent, 0.7), null, Poly([P(w - 56 + i * 8, 0), P(w - 48 + i * 8, 0), P(w - 52 + i * 8, 6)]));
    }

    private static void Retro(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        var g = Hz((0, A(p.Secondary, 0.9)), (1, A(p.Accent, 0.9)));
        for (var i = 0; i < 4; i++) dc.DrawRectangle(g, null, new Rect(w - 12 - (46 - i * 9), 4 + i * 4, 46 - i * 9, 1.2 + i * 0.8));
        for (var i = 0; i < 5; i++) dc.DrawLine(Pn(p.Secondary, 1, 0.35), P(0, h), P(i * 7, h - 28));
        dc.DrawLine(Pn(p.Accent, 1, 0.5), P(0, h - 1), P(36, h - 1));
    }

    private static void Terminal(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        Each(dc, w, h, () => { dc.DrawLine(Pn(p.Accent, 1, 0.8), P(3, 0), P(3, 9)); dc.DrawLine(Pn(p.Accent, 1, 0.8), P(0, 3), P(9, 3)); }, 15);
        Line(dc, p.Accent, 1.2, 0.55, P(10, 6), P(14, 9), P(10, 12));
        dc.DrawRectangle(Br(p.Accent, 0.55), null, new Rect(w - 18, h - 14, 8, 10));
    }

    private static void Matrix(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        foreach (var (x, n) in new[] { (w - 14.0, 7), (w - 26.0, 4), (w - 38.0, 5) })
            for (var i = 0; i < n; i++)
                dc.DrawRectangle(Br(i == n - 1 ? Lit(p.Accent, 0.7) : p.Accent, i == n - 1 ? 0.95 : 0.15 + 0.6 * i / n), null, new Rect(x, 2 + i * 5.5, 3, 4));
        foreach (var (y, n) in new[] { (h - 14.0, 5), (h - 24.0, 3) })
            for (var i = 0; i < n; i++)
                dc.DrawRectangle(Br(p.Accent, 0.12 + 0.5 * i / n), null, new Rect(3 + i * 5.5, y, 4, 3));
    }

    private static void Steam(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        Each(dc, w, h, () => dc.DrawGeometry(Br(p.Accent, 0.30), Pn(Dim(p.Accent, 0.4), 1, 0.7), Poly([P(0, 0), P(24, 0), P(0, 24)])), 15);
        Each(dc, w, h, () => Hex(dc, 6.5, 6.5, 3.2, Lit(p.Accent, 0.2), 0.95), 15);
        // a partial cog peeking from the top right
        dc.PushClip(new RectangleGeometry(new Rect(w - 40, 0, 40, 18)));
        dc.DrawGeometry(Br(p.Secondary, 0.32), Pn(Dim(p.Secondary, 0.3), 1, 0.7), Gear(P(w - 22, 4), 12, 9, 0.2, 0, 0.0001));
        dc.Pop();
    }

    private static void Space(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        dc.DrawGeometry(Br(Colors.White, 0.9), null, Star4(P(w - 14, 12), 7));
        dc.DrawGeometry(Br(Lit(p.Secondary, 0.5), 0.8), null, Star4(P(w - 30, 22), 4));
        dc.DrawGeometry(Br(Colors.White, 0.7), null, Star4(P(14, h - 14), 6));
        dc.DrawGeometry(Br(Colors.White, 0.5), null, Star4(P(w - 18, h - 20), 3));
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(P(34, 0), false, false);
            g.ArcTo(P(0, 34), new Size(34, 34), 0, false, SweepDirection.Counterclockwise, true, true);
        }
        arc.Freeze();
        dc.DrawGeometry(null, Pn(p.Accent, 1, 0.35, PenLineCap.Flat, [3, 3]), arc);
    }

    private static void Glass(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        dc.DrawGeometry(Lin(P(0, 0), P(1, 1), (0, A(Colors.White, 0.07)), (1, A(Colors.White, 0))), null, Poly([P(r, 0), P(w * 0.55, 0), P(w * 0.3, h * 0.5), P(0, h * 0.5), P(0, r)]));
        dc.DrawLine(Pn(Colors.White, 1, 0.22), P(r, 0.5), P(w - r, 0.5));
        dc.DrawLine(Pn(Colors.White, 1, 0.10), P(w * 0.62, 0), P(w * 0.4, h));
        dc.DrawLine(Pn(Colors.Black, 2, 0.45), P(r, h - 1), P(w - r, h - 1));
    }

    private static void Inferno(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        var flame = V((0, A(p.Secondary, 0)), (1, A(p.Accent, 0.6)));
        var i = 0;
        for (var x = r; x < w - r - 8; x += 9, i++)
        {
            var fh = 4 + 7 * Math.Abs(Math.Sin(i * 1.7)) + 3 * (i % 3);
            dc.DrawGeometry(flame, null, Poly([P(x, h), P(x + 4.5, h - fh), P(x + 9, h)]));
        }
        Tube(dc, Poly([P(1, 20), P(5, 13), P(3, 8), P(9, 3)], false, false), Lit(p.Secondary, 0.1), 1.2, 0.85);
    }

    private static void Blueprint(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        Each(dc, w, h, () =>
        {
            dc.DrawLine(Pn(p.Accent, 1, 0.8), P(0, 7), P(14, 7));
            dc.DrawLine(Pn(p.Accent, 1, 0.8), P(7, 0), P(7, 14));
        }, 15);
        var y = 4.5;
        dc.DrawLine(Pn(p.Secondary, 1, 0.4), P(24, y), P(w - 24, y));
        foreach (var (x, d) in new[] { (24.0, 1), (w - 24, -1) })
        {
            dc.DrawGeometry(Br(p.Secondary, 0.6), null, Poly([P(x, y), P(x + d * 7, y - 2.5), P(x + d * 7, y + 2.5)]));
            dc.DrawLine(Pn(p.Secondary, 1, 0.4), P(x, y - 4), P(x, y + 4));
        }
    }

    private static void Gold(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        Each(dc, w, h, () =>
        {
            Line(dc, p.Accent, 1.4, 0.9, P(2, 28), P(2, 2), P(28, 2));
            Line(dc, p.Accent, 1, 0.6, P(7, 20), P(7, 7), P(20, 7));
            for (var i = 0; i < 5; i++)
            {
                var a = (15 + i * 15) * Math.PI / 180;
                dc.DrawLine(Pn(p.Secondary, 1, 0.5), P(12, 12), P(12 + Math.Cos(a) * 14, 12 + Math.Sin(a) * 14));
            }
            dc.DrawGeometry(Br(p.Accent, 0.9), null, Poly([P(12, 9), P(15, 12), P(12, 15), P(9, 12)]));
        }, 15);
    }

    private static void Vapor(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        for (var i = 0; i < 3; i++)
            dc.DrawRectangle(Br(i == 0 ? p.Secondary : i == 1 ? p.Accent : Colors.White, 0.9), null, new Rect(w - 30 + i * 8, 5, 5, 5));
        dc.DrawRectangle(Hz((0, A(p.Accent, 0.9)), (1, A(p.Secondary, 0.9))), null, new Rect(0, 0, w * 0.5, 2));
        for (var i = 0; i < 4; i++)
            dc.DrawRectangle(Br(i % 2 == 0 ? p.Accent : p.Secondary, 0.55), null, new Rect(6 + i * 5, h - 8 - (i % 2) * 5, 5, 5));
    }

    private static void Frost(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        var ice = Lit(p.Accent, 0.4);
        var fill = V((0, A(ice, 0.55)), (1, A(ice, 0)));
        var i = 0;
        for (var x = r + 4; x < w - r - 8; x += 11 + (i % 3) * 3, i++)
            dc.DrawGeometry(fill, null, Poly([P(x, 0), P(x + 5, 0), P(x + 2.5, 4 + 11 * ((i * 7 % 5) / 4.0))]));
        dc.DrawGeometry(null, Pn(ice, 1, 0.5), Flake(P(8, 8), 20));
        dc.DrawGeometry(null, Pn(ice, 1, 0.4), Flake(P(w - 6, h - 6), 16));
    }

    private static void Sakura(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        var wood = Mix(Colors.Black, p.Accent, 0.28);
        // petals and twig stay inside the card, clear of the border line
        dc.PushClip(new RectangleGeometry(new Rect(3, 3, Math.Max(0, w - 6), Math.Max(0, h - 6)), Math.Max(0, r - 3), Math.Max(0, r - 3)));
        dc.DrawGeometry(null, Pn(wood, 2.2, 0.9, PenLineCap.Round), Curve([P(w - 4, 10), P(w - 22, 14), P(w - 44, 26)]));
        dc.DrawGeometry(null, Pn(wood, 1.4, 0.9, PenLineCap.Round), Curve([P(w - 22, 14), P(w - 30, 9)]));
        foreach (var (x, y, s, rot) in new[] { (w - 24.0, 15.0, 7.0, 0.2), (w - 44.0, 26.0, 6.0, 1.1), (w - 32.0, 10.0, 5.0, 2.0) })
        {
            for (var i = 0; i < 5; i++)
                dc.DrawGeometry(Br(Lit(p.Accent, 0.2), 0.9), null, Petal(P(x, y), s, s * 0.62, rot + i * 1.2566, 0.28));
        }
        for (var i = 0; i < 3; i++)
            dc.DrawGeometry(Br(p.Accent, 0.45), null, Petal(P(14 + i * 11, h - 14 - (i % 2) * 6), 7, 3.6, 0.6 + i));
        dc.Pop();
    }

    private static void Brutal(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        dc.DrawRectangle(Br(Colors.Black), null, new Rect(0, 0, 18, 18));
        dc.DrawGeometry(Br(p.Accent), null, Poly([P(0, 0), P(12, 0), P(0, 12)]));
        for (var i = 0; i < 4; i++)
            dc.DrawGeometry(Br(Colors.Black, 0.85), null, Poly([P(w - 52 + i * 12, h), P(w - 46 + i * 12, h), P(w - 40 + i * 12, h - 6), P(w - 46 + i * 12, h - 6)]));
    }

    private static void Holo(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        dc.DrawRectangle(Hz((0, A(p.Accent, 0.9)), (0.35, A(Hue(p.Accent, 90), 0.8)), (0.7, A(p.Secondary, 0.9)), (1, A(Hue(p.Secondary, -90), 0.8))), null, new Rect(r, 0, w - 2 * r, 2));
        foreach (var (x, y, dx, dy) in new[] { (w, 0.0, -1, 1), (0.0, h, 1, -1) })
        {
            dc.DrawGeometry(Lin(P(0, 0), P(1, 1), (0, A(Lit(p.Accent, 0.5), 0.55)), (1, A(p.Secondary, 0.18))), Pn(Colors.White, 1, 0.35),
                Poly([P(x, y), P(x + dx * 24, y), P(x, y + dy * 24)]));
            dc.DrawLine(Pn(Colors.White, 1, 0.3), P(x + dx * 6, y + dy * 18), P(x + dx * 18, y + dy * 6));
        }
    }

    private static void Lava(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        GlowE(dc, 0, 0, 56, 40, p.Accent, 0.28);
        GlowE(dc, w, h, 56, 40, p.Secondary, 0.26);
        var wave = new List<Point>();
        for (double x = r; x <= w - r; x += 8) wave.Add(P(x, h - 2 + Math.Sin(x / 14) * 1.6));
        if (wave.Count > 2) dc.DrawGeometry(null, Pn(p.Accent, 1.5, 0.35), Curve(wave));
    }

    private static void Tactical(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        Each(dc, w, h, () => { Line(dc, p.Accent, 2, 0.9, P(1, 20), P(1, 1), P(20, 1)); dc.DrawLine(Pn(p.Accent, 1, 0.6), P(6, 6), P(11, 6)); }, 15);
        for (var i = 0; i < 18; i++)
            dc.DrawLine(Pn(p.Accent, 1, 0.28), P(w / 2 - 36 + i * 4, 1), P(w / 2 - 36 + i * 4, i % 5 == 0 ? 8 : 4));
        dc.DrawRectangle(Br(p.Secondary, 0.9), null, new Rect(w - 18, h - 18, 6, 6));
        dc.DrawLine(Pn(p.Secondary, 1, 0.5), P(w - 15, h - 22), P(w - 15, h - 3));
    }

    private static void Storm(DrawingContext dc, double w, double h, double r, MotifPalette p)
    {
        dc.DrawRectangle(V((0, A(p.Accent, 0.14)), (1, A(p.Accent, 0))), null, new Rect(r, 0, w - 2 * r, 24));
        Line(dc, Lit(p.Accent, 0.5), 1.4, 0.6, P(w - 22, 3), P(w - 17, 10), P(w - 21, 10), P(w - 14, 20));
        for (var i = 0; i < 3; i++)
            dc.DrawLine(Pn(p.Accent, 1, 0.3), P(8 + i * 7, 5 + (i % 2) * 4), P(5 + i * 7, 15 + (i % 2) * 4));
        dc.DrawLine(Pn(p.Secondary, 1, 0.3), P(r, h - 1), P(w - r, h - 1));
    }
}
