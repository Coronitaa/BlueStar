using System.Windows;
using System.Windows.Media;
using static BlueStar.App.Controls.Scenes.K;

namespace BlueStar.App.Controls.Scenes;

/// <summary>Coffee, Steampunk, Gold Luxury, Crimson and Slate: rooms and materials with a warm, crafted feel.</summary>
internal static class ScenesWorlds
{
    // ---- Coffee ---------------------------------------------------------------------------------------------

    public static void Coffee(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(601);
        var wood = Mix(b.Bg, b.P, 0.10);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.2)), (1, Mix(b.Bg, b.P, 0.12))));
            // wall of planks with grain
            var pw = Math.Max(70, w / 12);
            for (double x = 0; x < w; x += pw)
            {
                dc.DrawRectangle(Br(Lit(wood, r.NextDouble() * 0.3), 0.25 + 0.2 * r.NextDouble()), null, new Rect(x, 0, pw, h));
                dc.DrawRectangle(Br(Colors.Black, 0.45), null, new Rect(x, 0, 2, h));
                for (var g = 0; g < 14; g++)
                    dc.DrawRectangle(Br(Lit(b.P, 0.2), 0.03 + 0.05 * r.NextDouble()), null, new Rect(x + 6 + r.NextDouble() * (pw - 12), r.NextDouble() * h, 1, h * (0.1 + 0.3 * r.NextDouble())));
            }
            // shelf with mugs, a pot and jars
            var sy = h * 0.34;
            dc.DrawRectangle(Br(Dim(wood, 0.5)), null, new Rect(w * 0.04, sy, w * 0.42, 10));
            dc.DrawRectangle(Br(Colors.Black, 0.35), null, new Rect(w * 0.04, sy + 10, w * 0.42, 5));
            var x0 = w * 0.07;
            foreach (var (kind, size) in new[] { (0, 0.9), (1, 1.0), (0, 0.75), (2, 1.1), (1, 0.8), (0, 1.0) })
            {
                var s = h * 0.06 * size;
                var tone = Mix(Dim(b.Bg, 0.3), b.P, 0.25 + 0.2 * r.NextDouble());
                if (kind == 0) Mug(dc, x0, sy, s, tone);
                else if (kind == 1) Jar(dc, x0, sy, s, tone);
                else Pot(dc, x0, sy, s * 1.2, tone);
                x0 += s * 1.55;
            }
            // pendant lamps with light cones, three heights
            foreach (var (fx, drop, sc) in new[] { (0.62, 0.20, 1.0), (0.78, 0.11, 0.8), (0.90, 0.27, 1.15) })
            {
                var x = w * fx;
                var lw = h * 0.10 * sc;
                dc.DrawRectangle(Br(Dim(wood, 0.6)), null, new Rect(x - 1, 0, 2, h * drop));
                dc.DrawGeometry(V((0, A(Lit(b.P, 0.5), 0.40)), (1, A(b.P, 0.0))), null,
                    Poly([new(x - lw * 0.5, h * drop + lw * 0.45), new(x + lw * 0.5, h * drop + lw * 0.45), new(x + lw * 1.6, h * (drop + 0.5)), new(x - lw * 1.6, h * (drop + 0.5))]));
                Glow(dc, x, h * drop + lw * 0.6, lw * 2.4, b.P, 0.40);
                dc.DrawGeometry(Br(Mix(Dim(b.Bg, 0.4), b.P, 0.3)), null, Poly([new(x - lw * 0.15, h * drop), new(x + lw * 0.15, h * drop), new(x + lw * 0.5, h * drop + lw * 0.45), new(x - lw * 0.5, h * drop + lw * 0.45)]));
                dc.DrawRectangle(Br(Lit(b.P, 0.7), 0.95), null, new Rect(x - lw * 0.38, h * drop + lw * 0.42, lw * 0.76, 3));
            }
            // a table with a cup and saucer
            var ty = h * 0.84;
            dc.DrawRectangle(V((0, A(Lit(wood, 0.15), 1)), (1, A(Dim(wood, 0.6), 1))), null, new Rect(0, ty, w, h - ty));
            dc.DrawRectangle(Br(Lit(b.P, 0.5), 0.35), null, new Rect(0, ty, w, 2));
            var cx = w * 0.70;
            Mug(dc, cx, ty, h * 0.10, Mix(Lit(b.Bg, 0.4), b.P, 0.35));
            dc.DrawRectangle(Br(Mix(Lit(b.Bg, 0.4), b.P, 0.35)), null, new Rect(cx - h * 0.09, ty - 3, h * 0.18, 4));
            // coffee-ring stains: open arcs
            for (var i = 0; i < 3; i++)
            {
                var sx = w * (0.12 + 0.3 * i) + r.NextDouble() * 20;
                var rad = h * (0.025 + 0.02 * r.NextDouble());
                var arc = new StreamGeometry();
                using (var g = arc.Open())
                {
                    var a0 = r.NextDouble() * 3;
                    g.BeginFigure(new Point(sx + Math.Cos(a0) * rad, ty + h * 0.07 + Math.Sin(a0) * rad * 0.4), false, false);
                    g.ArcTo(new Point(sx + Math.Cos(a0 + 4.2) * rad, ty + h * 0.07 + Math.Sin(a0 + 4.2) * rad * 0.4), new Size(rad, rad * 0.4), 0, true, SweepDirection.Clockwise, true, true);
                }
                arc.Freeze();
                dc.DrawGeometry(null, Pn(Dim(b.Bg, 0.6), 2, 0.5), arc);
            }
            Vignette(dc, w, h, 0.55);
        });
        // steam curling from the cup
        for (var i = 0; i < 3; i++)
        {
            var sh = h * 0.28;
            var steam = b.Layer(dc =>
            {
                var pts = new List<Point>();
                for (var k = 0; k <= 9; k++) pts.Add(new Point(30 + Math.Sin(k * 0.9 + i) * (6 + k * 2.4), sh - k * sh / 9));
                dc.DrawGeometry(null, Pn(Lit(b.P, 0.8), 5 - i, 0.20, PenLineCap.Round), Curve(pts));
            }, w * 0.70 - 30 + (i - 1) * 16, h * 0.84 - h * 0.1 - sh, 60, sh, 0.75);
            b.Sway(steam, 8, 10, 4 + i * 1.3);
            b.Pulse(steam, 0.2, 1, 3 + i);
        }
        b.Loop((dc, tw, th) => Wrap(tw, th, (ox, oy) => { var q = b.Seed(9); Specks(dc, q, R(ox, oy, tw, th), 26, 1.2, 2.6, Lit(b.P, 0.6), 0.2, 0.6); }), 520, 600, 0, -1, 50, 1, 15);
    }

    private static void Mug(DrawingContext dc, double x, double baseY, double s, Color c)
    {
        dc.DrawRectangle(Br(c), null, new Rect(x, baseY - s, s * 0.85, s));
        var handle = new StreamGeometry();
        using (var g = handle.Open())
        {
            g.BeginFigure(new Point(x + s * 0.85, baseY - s * 0.8), false, false);
            g.BezierTo(new Point(x + s * 1.3, baseY - s * 0.85), new Point(x + s * 1.3, baseY - s * 0.2), new Point(x + s * 0.85, baseY - s * 0.2), true, true);
        }
        handle.Freeze();
        dc.DrawGeometry(null, Pn(c, s * 0.12), handle);
        dc.DrawRectangle(Br(Colors.Black, 0.25), null, new Rect(x, baseY - s * 0.85, s * 0.85, 2));
    }

    private static void Jar(DrawingContext dc, double x, double baseY, double s, Color c)
    {
        dc.DrawRectangle(Br(c, 0.9), null, new Rect(x, baseY - s * 1.1, s * 0.8, s * 1.1));
        dc.DrawRectangle(Br(Lit(c, 0.2)), null, new Rect(x - s * 0.04, baseY - s * 1.25, s * 0.88, s * 0.15));
        dc.DrawRectangle(Br(Colors.Black, 0.2), null, new Rect(x + s * 0.1, baseY - s * 0.75, s * 0.6, s * 0.4));
    }

    private static void Pot(DrawingContext dc, double x, double baseY, double s, Color c)
    {
        dc.DrawGeometry(Br(c), null, Poly([new(x + s * 0.1, baseY), new(x + s * 0.7, baseY), new(x + s * 0.6, baseY - s * 0.9), new(x + s * 0.2, baseY - s * 0.9)]));
        dc.DrawGeometry(Br(Lit(c, 0.15)), null, Poly([new(x + s * 0.15, baseY - s * 0.9), new(x + s * 0.65, baseY - s * 0.9), new(x + s * 0.5, baseY - s * 1.1), new(x + s * 0.3, baseY - s * 1.1)]));
        dc.DrawLine(Pn(c, s * 0.08), new Point(x + s * 0.7, baseY - s * 0.7), new Point(x + s * 0.95, baseY - s * 0.5));
    }

    // ---- Steampunk ------------------------------------------------------------------------------------------

    public static void Steampunk(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(611);
        var brass = b.P;
        var copper = b.Q;
        var iron = Mix(Dim(b.Bg, 0.1), b.P, 0.10);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.2)), (1, Mix(b.Bg, b.P, 0.10))));
            // riveted wall plates
            var pw = w / 5;
            var ph = h / 3;
            for (var i = 0; i < 5; i++)
                for (var j = 0; j < 3; j++)
                {
                    var rect = new Rect(i * pw + 3, j * ph + 3, pw - 6, ph - 6);
                    Box(dc, Br(Lit(iron, 0.03 + 0.08 * r.NextDouble()), 0.7), Pn(Dim(b.Bg, 0.7), 2), rect, 3);
                    dc.DrawLine(Pn(Lit(brass, 0.2), 1, 0.12), new Point(rect.Left + 3, rect.Top + 2), new Point(rect.Right - 3, rect.Top + 2));
                    foreach (var (bx, by) in new[] { (rect.Left + 10, rect.Top + 10), (rect.Right - 10, rect.Top + 10), (rect.Left + 10, rect.Bottom - 10), (rect.Right - 10, rect.Bottom - 10) })
                        Bolt(dc, bx, by, 4.5, brass);
                }
            // pipes: a horizontal run with flanges, a vertical drop and an elbow
            // kept to the top edge and the right gutter, clear of the page's content band
            Pipe(dc, 0, h * 0.005, w, h * 0.03, true, copper);
            Pipe(dc, w - h * 0.05, h * 0.005, h * 0.03, h * 0.5, false, copper);
            Pipe(dc, w * 0.12, h * 0.82, w * 0.88, h * 0.035, true, brass);
            for (var i = 0; i < 4; i++)
                dc.DrawRectangle(Br(Dim(brass, 0.45)), Pn(Dim(b.Bg, 0.7), 1.5), new Rect(w * (0.1 + 0.15 * i), h * 0.005 - 3, 12, h * 0.03 + 6));
            // pressure gauge: half dial with ticks and a needle (not a full ring)
            var gc = new Point(w * 0.82, h * 0.42);
            var gr = h * 0.13;
            var dial = new StreamGeometry();
            using (var g = dial.Open())
            {
                g.BeginFigure(new Point(gc.X - gr, gc.Y), true, true);
                g.ArcTo(new Point(gc.X + gr, gc.Y), new Size(gr, gr), 0, false, SweepDirection.Clockwise, true, true);
            }
            dial.Freeze();
            dc.DrawGeometry(Br(Mix(b.Bg, Colors.White, 0.1)), Pn(brass, 5), dial);
            dc.DrawRectangle(Br(brass), null, new Rect(gc.X - gr - 5, gc.Y, gr * 2 + 10, 10));
            for (var d = 0; d <= 180; d += 15)
            {
                var a = d * Math.PI / 180;
                dc.DrawLine(Pn(Lit(brass, 0.4), d % 45 == 0 ? 2 : 1, 0.85), new Point(gc.X - Math.Cos(a) * gr * 0.9, gc.Y - Math.Sin(a) * gr * 0.9), new Point(gc.X - Math.Cos(a) * gr * 0.72, gc.Y - Math.Sin(a) * gr * 0.72));
            }
            Glow(dc, w * 0.5, h * 1.05, w * 0.6, copper, 0.28);
            Vignette(dc, w, h, 0.5);
        });
        var needle = b.Layer(dc => dc.DrawLine(Pn(Lit(copper, 0.5), 2.5, 1, PenLineCap.Round), new Point(60, 60), new Point(60, 12)), w * 0.82 - 60, h * 0.42 - 60, 120, 60, 1);
        b.Pivot(needle, 60, 60);
        b.Rock(needle, 38, 3.4);
        // gears: a meshing train, neighbours turning opposite ways at speeds inverse to their teeth
        (double X, double Y, double R, int Teeth, bool Cw)[] train = [(0.10, 0.42, 0.24, 18, true), (0.28, 0.76, 0.13, 10, false), (0.94, 0.98, 0.27, 20, false), (0.50, 0.58, 0.10, 8, true), (0.70, 0.10, 0.15, 12, true)];
        foreach (var (fx, fy, fr, teeth, cw) in train)
        {
            var rad = h * fr;
            var size = rad * 2.4;
            var gear = b.Layer(dc =>
            {
                var g = Gear(new Point(size / 2, size / 2), rad, teeth, 0.13, 6, 0.68);
                dc.DrawGeometry(Lin(new Point(0, 0), new Point(1, 1), (0, A(Lit(brass, 0.25), 0.45)), (1, A(Dim(copper, 0.4), 0.45))), Pn(Dim(b.Bg, 0.7), 2.5), g);
                dc.DrawGeometry(null, Pn(Lit(brass, 0.4), 1, 0.4), g);
            }, w * fx - size / 2, h * fy - size / 2, size, size, 0.75);
            b.Spin(gear, 1.0 * teeth * 4.2, cw);
        }
        // steam puffs rising
        b.Loop((dc, tw, th) =>
        {
            var q = b.Seed(7);
            for (var i = 0; i < 7; i++)
            {
                var rad = 24 + q.NextDouble() * 60;
                var x = q.NextDouble() * tw;
                var y = q.NextDouble() * th;
                Wrap(tw, th, (ox, oy) => Glow(dc, x + ox, y + oy, rad, Lit(copper, 0.7), 0.10 + 0.08 * q.NextDouble()));
            }
        }, 640, 720, 0, -1, 22, 0.5, 15);
    }

    private static void Bolt(DrawingContext dc, double x, double y, double s, Color c)
    {
        var pts = new List<Point>();
        for (var i = 0; i < 6; i++) pts.Add(new Point(x + Math.Cos(i * Math.PI / 3) * s, y + Math.Sin(i * Math.PI / 3) * s));
        dc.DrawGeometry(Br(Dim(c, 0.2)), Pn(Colors.Black, 1, 0.5), Poly(pts));
        dc.DrawLine(Pn(Lit(c, 0.6), 1, 0.6), new Point(x - s * 0.5, y - s * 0.3), new Point(x + s * 0.2, y - s * 0.6));
    }

    private static void Pipe(DrawingContext dc, double x, double y, double w, double h, bool horizontal, Color c)
    {
        var rect = new Rect(x, y, w, h);
        Brush fill = horizontal
            ? V((0, Dim(c, 0.55)), (0.3, Lit(c, 0.15)), (0.55, c), (1, Dim(c, 0.65)))
            : Hz((0, Dim(c, 0.55)), (0.3, Lit(c, 0.15)), (0.55, c), (1, Dim(c, 0.65)));
        dc.DrawRectangle(fill, Pn(Colors.Black, 1.5, 0.6), rect);
        var step = Math.Max(h, 60);
        for (var t = step; t < (horizontal ? w : h); t += step)
            dc.DrawRectangle(Br(Dim(c, 0.4)), null, horizontal ? new Rect(x + t, y - 3, 6, h + 6) : new Rect(x - 3, y + t, w + 6, 6));
    }

    // ---- Gold Luxury ----------------------------------------------------------------------------------------

    public static void GoldLuxury(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(621);
        var gold = b.P;
        var pale = b.Q;
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.2)), (0.6, b.Bg), (1, Mix(b.Bg, gold, 0.16))));
            // sunburst fan from the bottom centre
            var c = new Point(w / 2, h * 1.05);
            var len = Math.Max(w, h) * 1.4;
            for (var i = -24; i < 24; i++)
            {
                var a0 = -Math.PI / 2 + i * 0.065;
                var a1 = a0 + 0.032;
                dc.DrawGeometry(V((0, A(gold, 0.0)), (1, A(gold, 0.13 + 0.05 * (i % 2)))), null,
                    Poly([c, new(c.X + Math.Cos(a0) * len, c.Y + Math.Sin(a0) * len), new(c.X + Math.Cos(a1) * len, c.Y + Math.Sin(a1) * len)]));
            }
            // diamond lattice, faint
            var cell = 64.0;
            var pen = Pn(gold, 1, 0.07);
            for (double x = -h; x < w + h; x += cell)
            {
                dc.DrawLine(pen, new Point(x, 0), new Point(x + h, h));
                dc.DrawLine(pen, new Point(x, h), new Point(x + h, 0));
            }
            // scale pattern along the bottom: overlapping arcs
            var sr = 42.0;
            for (var row = 0; row < 3; row++)
                for (var x = -sr + (row % 2) * sr; x < w + sr; x += sr * 2)
                {
                    var arc = new StreamGeometry();
                    using (var g = arc.Open())
                    {
                        g.BeginFigure(new Point(x - sr, h - row * sr * 0.55), false, false);
                        g.ArcTo(new Point(x + sr, h - row * sr * 0.55), new Size(sr, sr), 0, false, SweepDirection.Counterclockwise, true, true);
                    }
                    arc.Freeze();
                    dc.DrawGeometry(null, Pn(gold, 1.4, 0.35 - row * 0.08), arc);
                }
            // pilasters with stepped capitals
            foreach (var fx in new[] { 0.035, 0.965 })
            {
                var x = w * fx;
                dc.DrawRectangle(Hz((0, A(gold, 0.05)), (0.5, A(gold, 0.35)), (1, A(gold, 0.05))), Pn(gold, 1, 0.5), new Rect(x - 18, 0, 36, h));
                for (var i = 0; i < 3; i++) dc.DrawRectangle(Br(gold, 0.6), null, new Rect(x - 18 - i * 5, i * 10, 36 + i * 10, 5));
            }
            // top border: nested chevrons
            for (double x = 60; x < w - 60; x += 36)
                for (var k = 0; k < 3; k++)
                    dc.DrawGeometry(null, Pn(gold, 1.3, 0.55 - k * 0.15), Poly([new(x, 10 + k * 7), new(x + 18, 24 + k * 7), new(x + 36, 10 + k * 7)], false, false));
            Vignette(dc, w, h, 0.5);
        });
        var sheen = b.Layer(dc => dc.DrawGeometry(Hz((0, A(Lit(gold, 0.6), 0)), (0.5, A(Lit(pale, 0.5), 0.22)), (1, A(gold, 0))), null,
            Poly([new(130, 0), new(270, 0), new(140, h), new(0, h)])), -270, 0, 270, h, 0.5);
        b.Sweep(sheen, 0, w + 300, 5.5, 5.5);
        var glints = b.Layer(dc => Sparks(dc, b.Seed(12), R(40, 30, w - 80, h - 60), 22, 5, 11, Lit(gold, 0.55), 0.55, 1));
        b.Pulse(glints, 0.1, 1, 3.2);
        var glow = b.Layer(dc => Glow(dc, w / 2, h, w * 0.5, gold, 0.22), 0, 0, null, null, 0.25);
        b.Pulse(glow, 0.45, 1, 7);
    }

    // ---- Crimson --------------------------------------------------------------------------------------------

    public static void Crimson(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(631);
        var velvet = Mix(Dim(b.Bg, 0.1), b.P, 0.32);
        var trim = b.Q;
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.4)), (1, Mix(b.Bg, b.P, 0.10))));
            // stage floor
            var fy = h * 0.82;
            dc.DrawRectangle(V((0, A(Mix(Dim(b.Bg, 0.3), b.P, 0.1), 1)), (1, A(Dim(b.Bg, 0.6), 1))), null, new Rect(0, fy, w, h - fy));
            for (double x = 0; x < w; x += 80) dc.DrawLine(Pn(Colors.Black, 1.5, 0.4), new Point(x, fy), new Point(x + (x - w / 2) * 0.6, h));
            // spotlight cone and its pool on the stage
            dc.DrawGeometry(V((0, A(Lit(trim, 0.6), 0.30)), (1, A(trim, 0.02))), null, Poly([new(w * 0.46, 0), new(w * 0.54, 0), new(w * 0.72, fy + 20), new(w * 0.28, fy + 20)]));
            GlowE(dc, w / 2, fy + h * 0.05, w * 0.28, h * 0.06, Lit(trim, 0.5), 0.40);
            // side curtains: folds of velvet
            foreach (var side in new[] { 0, 1 })
            {
                var cw = w * 0.22;
                var x0 = side == 0 ? 0 : w - cw;
                var fold = cw / 6;
                for (var i = 0; i < 6; i++)
                {
                    var fx = x0 + i * fold;
                    dc.DrawRectangle(Hz((0, A(Dim(velvet, 0.55), 1)), (0.35, A(Lit(velvet, 0.15 + 0.1 * (i % 2)), 1)), (1, A(Dim(velvet, 0.5), 1))), null, new Rect(fx, 0, fold + 1, h));
                }
                // hem tapering toward the middle, gold tassel line
                dc.DrawRectangle(Br(Dim(velvet, 0.6)), null, new Rect(side == 0 ? 0 : w - cw, h * 0.86, cw, h * 0.14));
                dc.DrawRectangle(Br(trim, 0.7), null, new Rect(side == 0 ? 0 : w - cw, h * 0.86, cw, 3));
                for (var t = 0; t < cw; t += 7) dc.DrawRectangle(Br(trim, 0.55), null, new Rect(x0 + t, h * 0.86 + 3, 2, 14));
            }
            // valance: a row of swags
            var vh = h * 0.12;
            var n = 6;
            for (var i = 0; i < n; i++)
            {
                var x = w * i / n;
                var sw = w / n;
                var swag = new StreamGeometry();
                using (var g = swag.Open())
                {
                    g.BeginFigure(new Point(x, 0), true, true);
                    g.LineTo(new Point(x + sw, 0), true, true);
                    g.LineTo(new Point(x + sw, vh * 0.4), true, true);
                    g.QuadraticBezierTo(new Point(x + sw / 2, vh * 1.7), new Point(x, vh * 0.4), true, true);
                }
                swag.Freeze();
                dc.DrawGeometry(Hz((0, A(Dim(velvet, 0.5), 1)), (0.5, A(Lit(velvet, 0.18), 1)), (1, A(Dim(velvet, 0.5), 1))), Pn(trim, 1.5, 0.7), swag);
            }
            dc.DrawRectangle(Br(trim, 0.85), null, new Rect(0, vh * 0.3 - 3, w, 4));
            Vignette(dc, w, h, 0.55);
        });
        var beam = b.Layer(dc => dc.DrawGeometry(V((0, A(Lit(trim, 0.7), 0.16)), (1, A(trim, 0))), null, Poly([new(w * 0.47, 0), new(w * 0.53, 0), new(w * 0.62, h * 0.85), new(w * 0.38, h * 0.85)])), 0, 0, null, null, 0.5);
        b.Pulse(beam, 0.55, 1, 5);
        b.Sway(beam, w * 0.015, 0, 9);
        b.Loop((dc, tw, th) => Wrap(tw, th, (ox, oy) => { var q = b.Seed(3); Specks(dc, q, R(ox, oy, tw, th), 34, 1.2, 2.5, Lit(trim, 0.7), 0.25, 0.7); }), w * 0.5, 600, 0, -1, 60, 1, 12);
        foreach (var side in new[] { 0, 1 })
        {
            var cw = w * 0.22;
            var sway = b.Layer(dc => dc.DrawRectangle(Br(Colors.Black, 0.12), null, new Rect(side == 0 ? cw * 0.9 : 0, 0, cw * 0.1, h)), side == 0 ? 0 : w - cw, 0, cw, h, 0.25);
            b.Pulse(sway, 0.2, 1, 6 + side);
        }
    }

    // ---- Slate ----------------------------------------------------------------------------------------------

    public static void Slate(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(641);
        var vein = b.P;
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Lit(b.Bg, 0.03)), (1, Dim(b.Bg, 0.3))));
            // irregular slate tiles in offset courses, each with a bevel
            var courseH = h / 7;
            for (var row = -1; row < 8; row++)
            {
                var x = -r.NextDouble() * 120;
                while (x < w)
                {
                    var tw = 120 + r.NextDouble() * 160;
                    var y = row * courseH;
                    var j = () => (r.NextDouble() - 0.5) * 6;
                    var q = new List<Point> { new(x + j(), y + j()), new(x + tw + j(), y + j()), new(x + tw + j(), y + courseH + j()), new(x + j(), y + courseH + j()) };
                    var tone = Lit(b.Bg, 0.05 + 0.20 * r.NextDouble());
                    dc.DrawGeometry(Lin(new Point(0, 0), new Point(1, 1), (0, A(Lit(tone, 0.12), 1)), (1, A(Dim(tone, 0.25), 1))), Pn(Colors.Black, 2, 0.7), Poly(q));
                    dc.DrawLine(Pn(Colors.White, 1.2, 0.12), q[0] + new Vector(2, 2), q[1] + new Vector(-2, 2));
                    dc.DrawLine(Pn(Colors.White, 1.2, 0.08), q[0] + new Vector(2, 2), q[3] + new Vector(2, -2));
                    // chisel scratches
                    for (var s = 0; s < 3; s++)
                    {
                        var sx = x + 10 + r.NextDouble() * (tw - 20);
                        var sy = y + 10 + r.NextDouble() * (courseH - 20);
                        dc.DrawLine(Pn(Colors.White, 1, 0.05 + 0.05 * r.NextDouble()), new Point(sx, sy), new Point(sx + 20 + r.NextDouble() * 40, sy + 4 + r.NextDouble() * 10));
                    }
                    x += tw;
                }
            }
            // mineral veins: thin glowing cracks
            for (var i = 0; i < 4; i++)
            {
                var pts = new List<Point>();
                var x = r.NextDouble() * w;
                var y = -10.0;
                while (y < h)
                {
                    pts.Add(new Point(x, y));
                    x += (r.NextDouble() - 0.5) * 70;
                    y += 28 + r.NextDouble() * 40;
                }
                if (pts.Count < 3) continue;
                var g = Poly(pts, false, false);
                dc.DrawGeometry(null, Pn(vein, 5, 0.08, PenLineCap.Round), g);
                dc.DrawGeometry(null, Pn(Lit(vein, 0.3), 1.4, 0.6, PenLineCap.Round), g);
            }
            Vignette(dc, w, h, 0.6);
        });
        var sheen = b.Layer(dc => dc.DrawGeometry(Hz((0, A(Colors.White, 0)), (0.5, A(Lit(vein, 0.7), 0.11)), (1, A(Colors.White, 0))), null,
            Poly([new(170, 0), new(330, 0), new(160, h), new(0, h)])), -330, 0, 330, h, 0.4);
        b.Sweep(sheen, 0, w + 360, 10, 6);
        var pulse = b.Layer(dc => Glow(dc, w * 0.5, h * 0.5, Math.Max(w, h) * 0.5, vein, 0.07), 0, 0, null, null, 0.2);
        b.Pulse(pulse, 0.2, 1, 8);
        b.Loop((dc, tw, th) => Wrap(tw, th, (ox, oy) => { var q = b.Seed(8); Specks(dc, q, R(ox, oy, tw, th), 20, 1, 2, Colors.White, 0.1, 0.35); }), 480, 540, 1, 0, 70, 1, 15);
    }
}
