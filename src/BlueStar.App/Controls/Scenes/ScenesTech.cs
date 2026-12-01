using System.Globalization;
using System.Windows;
using System.Windows.Media;
using static BlueStar.App.Controls.Scenes.K;

namespace BlueStar.App.Controls.Scenes;

/// <summary>Terminal, Matrix, Blueprint, Tactical and Holographic: screens, drafting tables and interfaces.</summary>
internal static class ScenesTech
{
    private const string Mono = "Cascadia Mono, Consolas, Courier New";

    private static void Scan(DrawingContext dc, double w, double h, double alpha)
    {
        var line = Br(Colors.Black, alpha);
        for (double y = 0; y < h; y += 3) dc.DrawRectangle(line, null, new Rect(0, y, w, 1));
    }

    // ---- Terminal -------------------------------------------------------------------------------------------

    private static readonly string[] Boot =
    [
        "[  OK  ] mounted /dev/blu0", "[  OK  ] started network manager", "[  OK  ] loaded 1428 games", "[ WARN ] cache is 14% stale",
        "[  OK  ] steam bridge online", "[  OK  ] mods: 37 enabled", "[  OK  ] depot link ready", "[  OK  ] skin engine ready",
        "[  OK  ] audio device found", "[ INFO ] idle, waiting for input"
    ];

    public static void Terminal(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(201);
        var ink = Mix(b.P, Colors.White, 0.1);
        b.Still(dc =>
        {
            Fill(dc, w, h, Rad((0, Mix(b.Bg, b.P, 0.12)), (1, Dim(b.Bg, 0.5))));
            var fs = Math.Clamp(h / 46, 11, 17);
            var y = h * 0.06;
            foreach (var l in Boot)
            {
                dc.DrawGeometry(Br(l.Contains("WARN") ? b.Q : ink, 0.30), null, Text(l, fs, Mono, new Point(w * 0.04, y)));
                y += fs * 1.45;
            }
            dc.DrawGeometry(Br(ink, 0.5), null, Text("blu@star:~$ launch --last", fs, Mono, new Point(w * 0.04, y + fs)));
            dc.DrawGeometry(Br(ink, 0.30), null, Text("loading profile .......... done", fs, Mono, new Point(w * 0.04, y + fs * 2.5)));
            // a window frame with a process table and a bar chart
            var fx = w * 0.56;
            var fy = h * 0.12;
            var fw = w * 0.38;
            var fh = h * 0.5;
            dc.DrawRectangle(Br(Dim(b.Bg, 0.3), 0.55), Pn(ink, 1.5, 0.45), new Rect(fx, fy, fw, fh));
            dc.DrawRectangle(Br(ink, 0.16), null, new Rect(fx, fy, fw, fs * 2));
            dc.DrawGeometry(Br(ink, 0.55), null, Text("┌─ sys monitor ─┐", fs, Mono, new Point(fx + 10, fy + fs * 0.45)));
            for (var i = 0; i < 6; i++)
            {
                var ry = fy + fs * 3.2 + i * fs * 1.55;
                dc.DrawGeometry(Br(ink, 0.35), null, Text($"proc{i}.exe", fs * 0.9, Mono, new Point(fx + 12, ry)));
                var len = (fw - 150) * (0.15 + 0.8 * r.NextDouble());
                dc.DrawRectangle(Br(ink, 0.07), null, new Rect(fx + 120, ry + 2, fw - 150, fs * 0.8));
                dc.DrawRectangle(Br(i == 2 ? b.Q : ink, 0.45), null, new Rect(fx + 120, ry + 2, len, fs * 0.8));
            }
            var gy = fy + fh - 12;
            for (var i = 0; i < 24; i++)
                { var bar = fh * 0.18 * (0.2 + 0.8 * r.NextDouble()); dc.DrawRectangle(Br(ink, 0.28), null, new Rect(fx + 14 + i * (fw - 28) / 24, gy - bar, (fw - 28) / 24 - 3, bar)); }
            // tree listing bottom right
            var ty = h * 0.7;
            foreach (var l in new[] { "games/", "├─ steam/", "├─ epic/", "└─ local/", "mods/", "└─ ue4ss/" })
            {
                dc.DrawGeometry(Br(ink, 0.22), null, Text(l, fs, Mono, new Point(w * 0.62, ty)));
                ty += fs * 1.4;
            }
            Scan(dc, w, h, 0.22);
            Vignette(dc, w, h, 0.65);
        });
        var cursor = b.Layer(dc => dc.DrawRectangle(Br(ink, 0.85), null, new Rect(0, 0, 10, 18)), w * 0.04 + 24 * 8.4, h * 0.06 + Math.Clamp(h / 46, 11, 17) * 1.45 * Boot.Length + Math.Clamp(h / 46, 11, 17) - 2, 10, 18, 1);
        b.Keys(cursor, 1.1, (0, 1), (0.49, 1), (0.5, 0), (0.99, 0), (1, 1));
        var roll = b.Layer(dc => dc.DrawRectangle(V((0, A(ink, 0)), (0.5, A(ink, 0.09)), (1, A(ink, 0))), null, new Rect(0, 0, w, h * 0.2)), 0, -h * 0.2, w, h * 0.2, 0.5);
        b.Sweep(roll, 0, h * 1.4, 7, 2, true);
        var flicker = b.Layer(dc => Fill(dc, w, h, Br(Colors.White, 0.018)), 0, 0, null, null, 0.2);
        b.Keys(flicker, 0.35, (0, 1), (0.3, 0.2), (0.5, 1), (0.8, 0.4), (1, 1));
    }

    // ---- Matrix ---------------------------------------------------------------------------------------------

    private static readonly string Glyphs = string.Concat(Enumerable.Range(0xFF71, 0x25).Select(i => (char)i)) + "0123456789=*+<>:";

    public static void Matrix(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var green = b.P;
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.3)), (1, Mix(b.Bg, b.P, 0.07))));
            Glow(dc, w * 0.5, h * 0.9, w * 0.7, green, 0.12);
            // giant faint glyphs for depth
            var r = b.Seed(2);
            for (var i = 0; i < 7; i++)
                dc.DrawGeometry(Br(green, 0.035), null, Text(Glyphs[r.Next(Glyphs.Length)].ToString(), h * (0.3 + 0.3 * r.NextDouble()), Mono, new Point(r.NextDouble() * w, r.NextDouble() * h * 0.8)));
        });
        var cache = new Dictionary<char, Geometry>();
        Geometry Glyph(char c, double size)
        {
            // glyph geometry is built once at a unit size and scaled by the transform
            if (!cache.TryGetValue(c, out var g)) cache[c] = g = Text(c.ToString(), 20, Mono, new Point(0, 0));
            return g;
        }
        // Two depths at one shared frame rate (far dim + near bright), with center-column dimming baked into the glyphs
        // so pages stay readable without an extra full-screen overlay layer on top of the rain.
        (double Size, double Secs, double Alpha, int Fps, double Density)[] depths = [(12, 44, 0.45, 16, 0.56), (19, 18, 0.92, 16, 0.34)];
        for (var d = 0; d < depths.Length; d++)
        {
            var (size, secs, alpha, fps, density) = depths[d];
            var depth = d;
            const double th = 640;
            b.Loop((dc, tw, _) =>
            {
                var rr = b.Seed(300 + depth);
                var cell = size * 1.15;
                var cols = (int)(tw / cell);
                var rows = (int)(th / cell);
                var s = size / 20.0;
                // Quantize brushes so we reuse a small frozen palette instead of allocating one brush per glyph.
                var headBr = Br(Lit(green, 0.7), alpha);
                var neckBr = Br(Lit(green, 0.25), 0.75 * alpha);
                var tailBrs = new Brush[6];
                for (var bi = 0; bi < tailBrs.Length; bi++)
                    tailBrs[bi] = Br(green, (0.12 + 0.63 * (bi / (double)(tailBrs.Length - 1))) * alpha);
                var dimHeadBr = Br(Lit(green, 0.7), alpha * 0.42);
                var dimNeckBr = Br(Lit(green, 0.25), 0.75 * alpha * 0.42);
                var dimTailBrs = new Brush[6];
                for (var bi = 0; bi < dimTailBrs.Length; bi++)
                    dimTailBrs[bi] = Br(green, (0.12 + 0.63 * (bi / (double)(dimTailBrs.Length - 1))) * alpha * 0.42);

                for (var col = 0; col < cols; col++)
                {
                    if (rr.NextDouble() > density) continue;
                    var u = col / (double)Math.Max(1, cols - 1);
                    var inCenter = u > 0.10 && u < 0.90;
                    var head = rr.Next(rows);
                    var len = 5 + rr.Next(rows / 2);
                    for (var i = 0; i < len; i++)
                    {
                        var row = ((head - i) % rows + rows) % rows;
                        Brush br;
                        if (i == 0) br = inCenter ? dimHeadBr : headBr;
                        else if (i == 1) br = inCenter ? dimNeckBr : neckBr;
                        else
                        {
                            var t = Math.Pow(1 - i / (double)len, 1.5);
                            var idx = Math.Clamp((int)(t * (tailBrs.Length - 1)), 0, tailBrs.Length - 1);
                            br = (inCenter ? dimTailBrs : tailBrs)[idx];
                        }
                        dc.PushTransform(new TranslateTransform(col * cell, row * cell));
                        dc.PushTransform(new ScaleTransform(s, s));
                        dc.DrawGeometry(br, null, Glyph(Glyphs[rr.Next(Glyphs.Length)], size));
                        dc.Pop();
                        dc.Pop();
                    }
                }
            }, w, th, 0, 1, secs, 1, fps);
        }
        b.Still(dc =>
        {
            Vignette(dc, w, h, 0.6);
            Scan(dc, w, h, 0.10);
        });
    }

    // ---- Blueprint ------------------------------------------------------------------------------------------

    public static void Blueprint(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var ink = Lit(b.P, 0.35);
        var white = Lit(b.Q, 0.5);
        b.Still(dc =>
        {
            Fill(dc, w, h, Rad((0, Mix(b.Bg, b.P, 0.12)), (1, Dim(b.Bg, 0.25))));
            for (double x = 0; x < w; x += 16) dc.DrawRectangle(Br(ink, x % 80 == 0 ? 0.15 : 0.055), null, new Rect(x, 0, 1, h));
            for (double y = 0; y < h; y += 16) dc.DrawRectangle(Br(ink, y % 80 == 0 ? 0.15 : 0.055), null, new Rect(0, y, w, 1));
            var line = Pn(ink, 1.3, 0.75);
            var thin = Pn(ink, 0.8, 0.5);
            var dash = Pn(ink, 1, 0.5, PenLineCap.Flat, [6, 4]);
            // gear in section view with centre lines
            var gc = new Point(w * 0.26, h * 0.40);
            var gr = h * 0.2;
            dc.DrawGeometry(null, line, Gear(gc, gr, 14, 0.12, 0, 0.0001));
            dc.DrawRectangle(null, line, new Rect(gc.X - gr * 0.16, gc.Y - gr * 0.16, gr * 0.32, gr * 0.32));
            foreach (var a in new[] { 0, 60, 120, 180, 240, 300 })
                dc.DrawRectangle(null, thin, new Rect(gc.X + Math.Cos(a * Math.PI / 180) * gr * 0.58 - 4, gc.Y + Math.Sin(a * Math.PI / 180) * gr * 0.58 - 4, 8, 8));
            dc.DrawLine(dash, new Point(gc.X - gr * 1.4, gc.Y), new Point(gc.X + gr * 1.4, gc.Y));
            dc.DrawLine(dash, new Point(gc.X, gc.Y - gr * 1.4), new Point(gc.X, gc.Y + gr * 1.4));
            Dimension(dc, thin, white, new Point(gc.X - gr * 1.12, gc.Y + gr * 1.5), new Point(gc.X + gr * 1.12, gc.Y + gr * 1.5), "Ø 142.0");
            Dimension(dc, thin, white, new Point(gc.X + gr * 1.45, gc.Y - gr * 1.12), new Point(gc.X + gr * 1.45, gc.Y + gr * 1.12), "142");
            // isometric cube wireframe with hidden edges dashed
            var cc = new Point(w * 0.66, h * 0.30);
            var s = h * 0.17;
            Point Iso(double x, double y, double z) => new(cc.X + (x - y) * s * 0.866, cc.Y + (x + y) * s * 0.5 - z * s);
            Point[] top = [Iso(0, 0, 1), Iso(1, 0, 1), Iso(1, 1, 1), Iso(0, 1, 1)];
            Point[] bot = [Iso(0, 0, 0), Iso(1, 0, 0), Iso(1, 1, 0), Iso(0, 1, 0)];
            dc.DrawGeometry(null, line, Poly(top, true, false));
            dc.DrawLine(line, top[0], bot[0]); dc.DrawLine(line, top[1], bot[1]); dc.DrawLine(line, top[3], bot[3]);
            dc.DrawLine(line, bot[0], bot[1]); dc.DrawLine(line, bot[0], bot[3]);
            dc.DrawLine(dash, top[2], bot[2]); dc.DrawLine(dash, bot[2], bot[1]); dc.DrawLine(dash, bot[2], bot[3]);
            dc.DrawLine(thin, top[0], Iso(0.5, 0.5, 1.5)); dc.DrawLine(thin, top[2], Iso(0.5, 0.5, 1.5)); // construction
            Dimension(dc, thin, white, new Point(bot[3].X - 26, bot[3].Y), new Point(top[3].X - 26, top[3].Y), "48");
            // floor plan with door swings and hatching
            var fx = w * 0.07;
            var fy = h * 0.66;
            var fw = w * 0.24;
            var fh = h * 0.24;
            dc.DrawRectangle(null, Pn(ink, 3, 0.8), new Rect(fx, fy, fw, fh));
            dc.DrawLine(Pn(ink, 3, 0.8), new Point(fx + fw * 0.45, fy), new Point(fx + fw * 0.45, fy + fh * 0.55));
            dc.DrawLine(Pn(ink, 3, 0.8), new Point(fx + fw * 0.45, fy + fh * 0.8), new Point(fx + fw * 0.45, fy + fh));
            var door = new StreamGeometry();
            using (var g = door.Open())
            {
                g.BeginFigure(new Point(fx + fw * 0.45, fy + fh * 0.55), false, false);
                g.ArcTo(new Point(fx + fw * 0.45 + fh * 0.25, fy + fh * 0.8), new Size(fh * 0.25, fh * 0.25), 0, false, SweepDirection.Clockwise, true, true);
            }
            door.Freeze();
            dc.DrawGeometry(null, thin, door);
            for (double x = fx + 6; x < fx + fw * 0.4; x += 9) dc.DrawLine(Pn(ink, 0.8, 0.28), new Point(x, fy + fh - 6), new Point(x + fh * 0.2, fy + fh * 0.65));
            Dimension(dc, thin, white, new Point(fx, fy + fh + 26), new Point(fx + fw, fy + fh + 26), "6 400");
            // protractor (half circle with ticks, never a full ring)
            var pc = new Point(w * 0.72, h * 0.86);
            var pr = h * 0.17;
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(new Point(pc.X - pr, pc.Y), false, false);
                g.ArcTo(new Point(pc.X + pr, pc.Y), new Size(pr, pr), 0, false, SweepDirection.Clockwise, true, true);
            }
            arc.Freeze();
            dc.DrawGeometry(null, line, arc);
            dc.DrawLine(line, new Point(pc.X - pr, pc.Y), new Point(pc.X + pr, pc.Y));
            for (var d = 0; d <= 180; d += 5)
            {
                var a = d * Math.PI / 180;
                var len = d % 30 == 0 ? 14 : d % 10 == 0 ? 9 : 5;
                dc.DrawLine(thin, new Point(pc.X - Math.Cos(a) * pr, pc.Y - Math.Sin(a) * pr), new Point(pc.X - Math.Cos(a) * (pr - len), pc.Y - Math.Sin(a) * (pr - len)));
            }
            // title block
            var bw = w * 0.2;
            var bh = h * 0.11;
            var bx = w - bw - 24;
            var by = h - bh - 24;
            dc.DrawRectangle(Br(b.Bg, 0.5), Pn(ink, 1.6, 0.8), new Rect(bx, by, bw, bh));
            dc.DrawLine(thin, new Point(bx, by + bh * 0.5), new Point(bx + bw, by + bh * 0.5));
            dc.DrawLine(thin, new Point(bx + bw * 0.55, by + bh * 0.5), new Point(bx + bw * 0.55, by + bh));
            var fs = Math.Clamp(h / 55, 10, 14);
            dc.DrawGeometry(Br(white, 0.8), null, Text("BLUESTAR  /  DWG-170", fs, Mono, new Point(bx + 8, by + 6), true));
            dc.DrawGeometry(Br(white, 0.55), null, Text("SCALE 1:20", fs * 0.85, Mono, new Point(bx + 8, by + bh * 0.5 + 4)));
            dc.DrawGeometry(Br(white, 0.55), null, Text("REV  A", fs * 0.85, Mono, new Point(bx + bw * 0.55 + 8, by + bh * 0.5 + 4)));
            foreach (var (x, y) in new[] { (20.0, 20.0), (w - 20, 20.0), (20.0, h - 20), (w - 20, h - 20) })
            {
                dc.DrawLine(line, new Point(x - 12, y), new Point(x + 12, y));
                dc.DrawLine(line, new Point(x, y - 12), new Point(x, y + 12));
            }
            Vignette(dc, w, h, 0.4);
        });
        var scan = b.Layer(dc => dc.DrawRectangle(Hz((0, A(white, 0)), (0.9, A(white, 0.10)), (1, A(white, 0.5))), null, new Rect(0, 0, 90, h)), -90, 0, 90, h, 0.5);
        b.Sweep(scan, 0, w + 90, 9, 3);
    }

    private static void Dimension(DrawingContext dc, Pen pen, Color text, Point a, Point c, string label)
    {
        dc.DrawLine(pen, a, c);
        var d = c - a;
        d.Normalize();
        var n = new Vector(-d.Y, d.X);
        foreach (var (p, dir) in new[] { (a, 1), (c, -1) })
        {
            dc.DrawGeometry(Br(text, 0.8), null, Poly([p, p + d * dir * 9 + n * 3, p + d * dir * 9 - n * 3]));
            dc.DrawLine(pen, p + n * 8, p - n * 8);
        }
        var mid = new Point((a.X + c.X) / 2, (a.Y + c.Y) / 2);
        dc.DrawGeometry(Br(text, 0.8), null, Text(label, 11, Mono, new Point(mid.X - label.Length * 3.2, mid.Y - 17)));
    }

    // ---- Tactical -------------------------------------------------------------------------------------------

    public static void Tactical(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(401);
        var hud = b.P;
        var warn = b.Q;
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.2)), (1, Mix(b.Bg, b.P, 0.06))));
            // terrain: flowing contour lines
            for (var i = 0; i < 26; i++)
            {
                var pts = new List<Point>();
                var y0 = h * i / 25.0;
                for (double x = -40; x <= w + 40; x += 60)
                    pts.Add(new Point(x, y0 + Math.Sin(x / w * 5 + i * 0.45) * h * 0.045 + Math.Sin(x / w * 11 - i * 0.2) * h * 0.016));
                dc.DrawGeometry(null, Pn(hud, i % 5 == 0 ? 1.6 : 0.8, i % 5 == 0 ? 0.22 : 0.10), Curve(pts));
            }
            // hexagonal sector grid, only a band of it
            var hr = 38.0;
            for (var cx = 0; cx < w / (hr * 1.5) + 1; cx++)
                for (var cy = 0; cy < h / (hr * 1.73) + 1; cy++)
                {
                    var x = cx * hr * 1.5;
                    var y = cy * hr * 1.732 + (cx % 2) * hr * 0.866;
                    if ((x / w - 0.5) * (x / w - 0.5) + (y / h - 0.5) * (y / h - 0.5) > 0.12) continue;
                    var pts = new List<Point>();
                    for (var k = 0; k < 6; k++) pts.Add(new Point(x + Math.Cos(k * Math.PI / 3) * hr * 0.96, y + Math.Sin(k * Math.PI / 3) * hr * 0.96));
                    dc.DrawGeometry(null, Pn(hud, 1, 0.12), Poly(pts, true, false));
                }
            // frame: corner brackets, rulers
            var m = 22.0;
            var br = Pn(hud, 2.5, 0.8);
            var arm = Math.Min(w, h) * 0.07;
            foreach (var (x, y, dx, dy) in new[] { (m, m, 1, 1), (w - m, m, -1, 1), (m, h - m, 1, -1), (w - m, h - m, -1, -1) })
            {
                dc.DrawLine(br, new Point(x, y), new Point(x + dx * arm, y));
                dc.DrawLine(br, new Point(x, y), new Point(x, y + dy * arm));
            }
            var tick = Pn(hud, 1, 0.35);
            for (var i = 0; i <= 60; i++)
            {
                var len = i % 10 == 0 ? 12 : i % 5 == 0 ? 8 : 4;
                dc.DrawLine(tick, new Point(w * 0.12 + i * w * 0.76 / 60, m + 8), new Point(w * 0.12 + i * w * 0.76 / 60, m + 8 + len));
                if (i % 10 == 0) dc.DrawGeometry(Br(hud, 0.55), null, Text((i * 6).ToString("000", CultureInfo.InvariantCulture), 10, Mono, new Point(w * 0.12 + i * w * 0.76 / 60 - 9, m + 24)));
            }
            for (var i = 0; i <= 40; i++)
                dc.DrawLine(tick, new Point(m + 8, h * 0.15 + i * h * 0.7 / 40), new Point(m + 8 + (i % 10 == 0 ? 12 : i % 5 == 0 ? 8 : 4), h * 0.15 + i * h * 0.7 / 40));
            // route with waypoints (squares) and target brackets
            var route = new List<Point> { new(w * 0.18, h * 0.78), new(w * 0.34, h * 0.62), new(w * 0.46, h * 0.68), new(w * 0.62, h * 0.44), new(w * 0.78, h * 0.38) };
            dc.DrawGeometry(null, Pn(hud, 1.6, 0.7, PenLineCap.Flat, [7, 5]), Poly(route, false, false));
            foreach (var p in route) dc.DrawRectangle(Br(hud, 0.9), null, new Rect(p.X - 4, p.Y - 4, 8, 8));
            var t = route[^1];
            var tp = Pn(warn, 2, 0.95);
            foreach (var (dx, dy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
            {
                dc.DrawLine(tp, new Point(t.X + dx * 26, t.Y + dy * 26), new Point(t.X + dx * 26, t.Y + dy * 14));
                dc.DrawLine(tp, new Point(t.X + dx * 26, t.Y + dy * 26), new Point(t.X + dx * 14, t.Y + dy * 26));
            }
            dc.DrawGeometry(Br(warn, 0.9), null, Text("T-01  340 m", 12, Mono, new Point(t.X + 34, t.Y - 8), true));
            dc.DrawGeometry(Br(hud, 0.6), null, Text("GRID 14N  /  ALT 212 m", 11, Mono, new Point(w * 0.12, h - 52)));
            // crosshair: four ticks around the middle, no ring
            var cc = new Point(w * 0.5, h * 0.5);
            foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                dc.DrawLine(Pn(hud, 1.5, 0.45), new Point(cc.X + dx * 22, cc.Y + dy * 22), new Point(cc.X + dx * 46, cc.Y + dy * 46));
            Vignette(dc, w, h, 0.45);
        });
        // radar sweep from the lower right corner: fan of quarter arcs + a rotating wedge
        var rr = Math.Min(w, h) * 0.34;
        b.Still(dc =>
        {
            for (var i = 1; i <= 3; i++)
            {
                var rad = rr * i / 3;
                var arc = new StreamGeometry();
                using (var g = arc.Open())
                {
                    g.BeginFigure(new Point(w - 30 - rad, h - 30), false, false);
                    g.ArcTo(new Point(w - 30, h - 30 - rad), new Size(rad, rad), 0, false, SweepDirection.Clockwise, true, true);
                }
                arc.Freeze();
                dc.DrawGeometry(null, Pn(hud, 1, 0.3), arc);
            }
            dc.DrawLine(Pn(hud, 1, 0.3), new Point(w - 30, h - 30 - rr), new Point(w - 30, h - 30));
            dc.DrawLine(Pn(hud, 1, 0.3), new Point(w - 30 - rr, h - 30), new Point(w - 30, h - 30));
        });
        var wedge = b.Layer(dc =>
        {
            var sweep = new StreamGeometry();
            using (var g = sweep.Open())
            {
                g.BeginFigure(new Point(rr, rr), true, true);
                g.LineTo(new Point(rr, 0), true, true);
                g.ArcTo(new Point(rr + rr * Math.Sin(0.5), rr - rr * Math.Cos(0.5)), new Size(rr, rr), 0, false, SweepDirection.Clockwise, true, true);
            }
            sweep.Freeze();
            dc.DrawGeometry(Lin(new Point(1, 0), new Point(0.5, 0.5), (0, A(hud, 0.0)), (1, A(hud, 0.35))), null, sweep);
            dc.DrawLine(Pn(Lit(hud, 0.4), 1.6, 0.9), new Point(rr, rr), new Point(rr, 0));
        }, w - 30 - rr, h - 30 - rr, rr * 2, rr * 2, 0.5);
        b.Spin(wedge, 6, true, 24);
        // warning marker that blinks
        var blink = b.Layer(dc => dc.DrawRectangle(Br(warn, 0.95), null, new Rect(0, 0, 10, 10)), w * 0.78 - 5, h * 0.38 - 36, 10, 10, 1);
        b.Keys(blink, 1.6, (0, 1), (0.45, 1), (0.5, 0.1), (0.95, 0.1), (1, 1));
    }

    // ---- Holographic ----------------------------------------------------------------------------------------

    public static void Holographic(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(501);
        var hues = new[] { b.P, b.Q, Hue(b.P, 90), Hue(b.Q, -90), Hue(b.P, 180) };
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.3)), (1, Mix(b.Bg, b.Q, 0.10))));
            // low-poly foil: jittered lattice split into triangles, hue follows position
            var cell = Math.Max(90, w / 14);
            var cols = (int)(w / cell) + 2;
            var rows = (int)(h / cell) + 2;
            var pts = new Point[cols + 1, rows + 1];
            for (var i = 0; i <= cols; i++)
                for (var j = 0; j <= rows; j++)
                    pts[i, j] = new Point(i * cell - cell * 0.5 + (r.NextDouble() - 0.5) * cell * 0.6, j * cell - cell * 0.5 + (r.NextDouble() - 0.5) * cell * 0.6);
            Color Foil(double u, double v) => Mix(hues[(int)Math.Floor((u * 2.2 + v * 1.6) % hues.Length + hues.Length) % hues.Length], hues[(int)Math.Floor((u * 2.2 + v * 1.6 + 1) % hues.Length + hues.Length) % hues.Length], (u * 2.2 + v * 1.6) % 1);
            var edge = Pn(Colors.White, 0.8, 0.10);
            for (var i = 0; i < cols; i++)
                for (var j = 0; j < rows; j++)
                {
                    Point a = pts[i, j], bb = pts[i + 1, j], c = pts[i + 1, j + 1], d = pts[i, j + 1];
                    var u = i / (double)cols;
                    var v = j / (double)rows;
                    dc.DrawGeometry(Br(Lit(Foil(u, v), 0.15), 0.10 + 0.26 * r.NextDouble()), edge, Poly([a, bb, c]));
                    dc.DrawGeometry(Br(Lit(Foil(u + 0.1, v), 0.15), 0.08 + 0.24 * r.NextDouble()), edge, Poly([a, c, d]));
                }
            Scan(dc, w, h, 0.12);
            Vignette(dc, w, h, 0.5);
        });
        // light sweeps across the foil: a bright slanted band and a rainbow tint
        var sheen = b.Layer(dc =>
        {
            dc.DrawGeometry(Hz((0, A(Colors.White, 0)), (0.5, A(Colors.White, 0.18)), (1, A(Colors.White, 0))), null,
                Poly([new(120, 0), new(260, 0), new(140, h), new(0, h)]));
        }, -260, 0, 260, h, 0.5);
        b.Sweep(sheen, 0, w + 280, 6.5, 4.5);
        var tint = b.Layer(dc => Fill(dc, w, h, Lin(new Point(0, 0), new Point(1, 1), (0, A(hues[0], 0.12)), (0.35, A(hues[2], 0.10)), (0.7, A(hues[1], 0.12)), (1, A(hues[3], 0.10)))), 0, 0, null, null, 0.25);
        b.Pulse(tint, 0.2, 1, 6);
        // glass shards drifting at different depths
        for (var i = 0; i < 5; i++)
        {
            var sz = h * (0.10 + 0.17 * r.NextDouble());
            var c = hues[i % hues.Length];
            var shard = b.Layer(dc =>
            {
                dc.DrawGeometry(Lin(new Point(0, 0), new Point(1, 1), (0, A(Lit(c, 0.6), 0.30)), (1, A(c, 0.06))), Pn(Lit(c, 0.7), 1.2, 0.6),
                    Poly([new(sz * 0.5, 0), new(sz, sz * 0.7), new(sz * 0.35, sz), new(0, sz * 0.3)]));
            }, w * (0.05 + 0.19 * i) + r.NextDouble() * 30, h * (0.1 + 0.55 * r.NextDouble()), sz + 2, sz + 2, 0.75);
            b.Sway(shard, 20 + 20 * r.NextDouble(), 16, 9 + 6 * r.NextDouble());
            b.Rock(shard, 6, 10 + 5 * r.NextDouble());
        }
        var glitch = b.Layer(dc =>
        {
            dc.DrawRectangle(Br(hues[1], 0.35), null, new Rect(0, h * 0.31, w * 0.4, 3));
            dc.DrawRectangle(Br(hues[0], 0.30), null, new Rect(w * 0.5, h * 0.64, w * 0.5, 2));
        });
        b.Keys(glitch, 4.3, (0, 0), (0.7, 0), (0.71, 1), (0.74, 0), (0.78, 1), (0.8, 0), (1, 0));
    }
}
