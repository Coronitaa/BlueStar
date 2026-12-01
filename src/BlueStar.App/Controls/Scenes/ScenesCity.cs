using System.Windows;
using System.Windows.Media;
using static BlueStar.App.Controls.Scenes.K;

namespace BlueStar.App.Controls.Scenes;

/// <summary>Neon, Cyberpunk, Retrowave, Vaporwave and Brutalist: cities, skylines and poster worlds.</summary>
internal static class ScenesCity
{
    // ---- Neon -----------------------------------------------------------------------------------------------

    public static void Neon(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(101);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.3)), (1, Mix(b.Bg, b.P, 0.07))));
            // brick wall: running bond, each brick a hair different
            double bw = 62, bh = 26;
            for (var row = 0; row * bh < h; row++)
                for (var x = -(row % 2) * bw / 2; x < w; x += bw)
                {
                    var t = r.NextDouble();
                    dc.DrawRectangle(Br(Lit(b.Bg, 0.2 + 0.3 * t), 0.10 + 0.10 * t), null, new Rect(x + 1.5, row * bh + 1.5, bw - 3, bh - 3));
                }
            // wet street at the bottom reflecting the signs
            dc.DrawRectangle(V((0, A(Colors.Black, 0)), (1, A(Colors.Black, 0.55))), null, new Rect(0, h * 0.7, w, h * 0.3));
            Glow(dc, w * 0.25, h * 0.55, w * 0.35, b.P, 0.14);
            Glow(dc, w * 0.75, h * 0.4, w * 0.32, b.Q, 0.14);
            Glow(dc, w * 0.5, h * 1.0, w * 0.6, Mix(b.P, b.Q, 0.5), 0.12);
            for (var i = 0; i < 4; i++)
            {
                var y = h * (0.05 + 0.1 * i);
                dc.DrawGeometry(null, Pn(Dim(b.Bg, 0.7), 2.2, 0.9), Curve([new(0, y), new(w * 0.3, y + h * 0.05), new(w * 0.65, y - h * 0.02), new(w, y + h * 0.04)]));
            }
        });
        // signs, each its own tube with its own stutter
        Sign(b, w * 0.08, h * 0.12, h * 0.34, h * 0.42, 14, b.P, dc => Tube(dc, Poly([new(h * 0.17, 0), new(0, h * 0.2), new(h * 0.13, h * 0.2), new(h * 0.07, h * 0.4), new(h * 0.26, h * 0.14), new(h * 0.13, h * 0.14)], true, false), b.P, 4));
        Sign(b, w * 0.60, h * 0.10, h * 0.40, h * 0.30, 19, b.Q, dc =>
        {
            for (var i = 0; i < 3; i++) Tube(dc, Poly([new(i * h * 0.12, 0), new(i * h * 0.12 + h * 0.09, h * 0.15), new(i * h * 0.12, h * 0.3)], false, false), i % 2 == 0 ? b.Q : Lit(b.Q, 0.2), 4);
        });
        Sign(b, w * 0.36, h * 0.22, h * 0.34, h * 0.34, 23, b.Mid, dc =>
        {
            var hex = Hex6(new Point(h * 0.17, h * 0.17), h * 0.16);
            Tube(dc, hex, b.Mid, 4);
            Tube(dc, Poly([new(h * 0.17, h * 0.1), new(h * 0.235, h * 0.215), new(h * 0.105, h * 0.215)], true, false), Lit(b.Mid, 0.2), 3);
        });
        Sign(b, w * 0.78, h * 0.55, h * 0.30, h * 0.30, 29, b.P, dc =>
        {
            Tube(dc, Poly([new(0, 0), new(h * 0.15, h * 0.12), new(h * 0.3, 0)], false, false), b.P, 4);
            Tube(dc, Poly([new(h * 0.15, h * 0.12), new(h * 0.15, h * 0.26)], false, false), b.P, 4);
            Tube(dc, Poly([new(h * 0.07, h * 0.27), new(h * 0.23, h * 0.27)], false, false), b.P, 4);
        });
        Sign(b, w * 0.18, h * 0.62, h * 0.55, h * 0.16, 17, b.Q, dc =>
        {
            var zig = new List<Point>();
            for (var i = 0; i <= 8; i++) zig.Add(new Point(i * h * 0.0625, i % 2 == 0 ? h * 0.02 : h * 0.13));
            Tube(dc, Poly(zig, false, false), b.Q, 4);
        });
        // cables strung along the wall
        b.Still(dc =>
        {
            Vignette(dc, w, h, 0.5);
        });
    }

    private static void Sign(SceneBuilder b, double x, double y, double sw, double sh, double secs, Color c, Action<DrawingContext> draw)
    {
        var pad = 40.0;
        var l = b.Layer(dc =>
        {
            dc.PushTransform(new TranslateTransform(pad, pad));
            draw(dc);
            dc.Pop();
        }, x - pad, y - pad, sw + pad * 2, sh + pad * 2, 1);
        b.Flicker(l, secs);
    }

    private static StreamGeometry Hex6(Point c, double r)
    {
        var pts = new List<Point>();
        for (var i = 0; i < 6; i++) pts.Add(new Point(c.X + Math.Cos(i * Math.PI / 3) * r, c.Y + Math.Sin(i * Math.PI / 3) * r));
        return Poly(pts, true, false);
    }

    // ---- Cyberpunk ------------------------------------------------------------------------------------------

    public static void Cyberpunk(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(111);
        var horizon = h * 0.84;
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.4)), (0.55, Mix(b.Bg, b.Q, 0.16)), (0.78, Mix(b.Bg, b.P, 0.28)), (1, Dim(b.Bg, 0.3))));
            Glow(dc, w * 0.5, horizon, w * 0.6, b.P, 0.25);
            // far, then mid skyline
            for (var layer = 0; layer < 3; layer++)
            {
                var tone = Mix(Dim(b.Bg, 0.1 + 0.3 * layer), b.Q, 0.16 - 0.05 * layer);
                double x = -20;
                while (x < w)
                {
                    var bw = (50 + r.NextDouble() * 90) * (1 + layer * 0.5);
                    var bh = h * (0.08 + 0.18 * r.NextDouble()) * (1 + layer * 0.45);
                    var top = horizon + layer * h * 0.04 - bh;
                    dc.DrawRectangle(Br(tone), null, new Rect(x, top, bw, h));
                    if (r.NextDouble() < 0.4) dc.DrawRectangle(Br(tone), null, new Rect(x + bw * 0.4, top - h * 0.06, 3, h * 0.06)); // antenna
                    var cell = 9 + layer * 4;
                    var lit = layer == 2 ? 0.38 : 0.24;
                    for (var wx = x + 5; wx < x + bw - cell; wx += cell)
                        for (var wy = top + 8; wy < horizon + h * 0.08; wy += cell * 1.5)
                            if (r.NextDouble() < lit)
                                dc.DrawRectangle(Br(r.NextDouble() < 0.5 ? b.P : (r.NextDouble() < 0.5 ? b.Q : Lit(b.P, 0.5)), 0.35 + 0.5 * r.NextDouble()), null, new Rect(wx, wy, cell * 0.5, cell * 0.7));
                    if (layer == 2 && r.NextDouble() < 0.5)
                        dc.DrawRectangle(Br(r.NextDouble() < 0.5 ? b.P : b.Q), null, new Rect(x + bw - 5, top + 10, 2.5, bh * 0.6)); // neon edge strip
                    x += bw + r.NextDouble() * 12;
                }
                // haze between the rows of towers
                dc.DrawRectangle(V((0, A(b.P, 0)), (1, A(Mix(b.P, b.Q, 0.3), 0.22))), null, new Rect(0, horizon - h * 0.3, w, h * 0.45));
            }
            // billboards on the nearest block
            for (var i = 0; i < 2; i++)
            {
                var bx = w * (0.18 + 0.5 * i) + r.NextDouble() * 40;
                var by = h * (0.2 + 0.1 * i);
                dc.DrawRectangle(Br(Dim(b.Bg, 0.6)), Pn(i == 0 ? b.P : b.Q, 2), new Rect(bx, by, w * 0.12, h * 0.16));
                for (var s = 0; s < 6; s++)
                    dc.DrawRectangle(Br(i == 0 ? b.P : b.Q, 0.25 + 0.5 * r.NextDouble()), null, new Rect(bx + 8, by + 10 + s * h * 0.022, (w * 0.12 - 16) * (0.3 + 0.7 * r.NextDouble()), h * 0.012));
            }
            // street: hazard stripes, wet reflection
            dc.DrawRectangle(V((0, Dim(b.Bg, 0.7)), (1, Dim(b.Bg, 0.9))), null, new Rect(0, h * 0.93, w, h));
            for (double x = -20; x < w; x += 44)
                dc.DrawGeometry(Br(b.P, 0.8), null, Poly([new(x, h - 10), new(x + 16, h - 10), new(x + 28, h), new(x + 12, h)]));
            dc.DrawRectangle(Br(Colors.Black, 0.8), null, new Rect(0, h - 10, w, 2));
        });
        // flying cars: a light streak crossing now and then
        for (var i = 0; i < 3; i++)
        {
            var y = h * (0.2 + 0.18 * i);
            var c = i == 1 ? b.Q : b.P;
            var car = b.Layer(dc =>
            {
                dc.DrawRectangle(Hz((0, A(c, 0)), (0.7, A(c, 0.5)), (1, A(Colors.White, 0.95))), null, new Rect(0, 3, 150, 3));
                Glow(dc, 148, 4.5, 14, Lit(c, 0.6), 0.8);
            }, 0, y, 160, 10, 1);
            b.Passing(car, 13 + 5 * i, -200, w + 40, 0, 0, 0.18);
        }
        var billboardGlitch = b.Layer(dc =>
        {
            for (var i = 0; i < 4; i++) dc.DrawRectangle(Br(Colors.White, 0.28), null, new Rect(w * 0.18 + 8, h * 0.2 + 12 + i * h * 0.034, w * 0.12 - 16, 2));
        });
        b.Keys(billboardGlitch, 5, (0, 0), (0.5, 0), (0.52, 1), (0.54, 0), (0.58, 1), (0.6, 0), (1, 0));
        b.Loop((dc, tw, th) =>
        {
            var q = b.Seed(5);
            for (var i = 0; i < 58; i++)
            {
                var p = new Point(q.NextDouble() * tw, q.NextDouble() * th);
                var len = 18 + q.NextDouble() * 34;
                var pen = Pn(Lit(b.Q, 0.5), 1, 0.10 + 0.22 * q.NextDouble());
                Wrap(tw, th, (ox, oy) => dc.DrawLine(pen, new Point(p.X + ox, p.Y + oy), new Point(p.X + ox - len * 0.18, p.Y + oy + len)));
            }
        }, 160, 600, -1, 1, 0.8, 1, 24);
        b.Still(dc => Vignette(dc, w, h, 0.45));
    }

    // ---- Retrowave ------------------------------------------------------------------------------------------

    public static void Retrowave(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(121);
        var horizon = h * 0.62;
        var vp = new Point(w / 2, horizon);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.4)), (0.5, Mix(b.Bg, b.Q, 0.28)), (horizon / h, Mix(b.Bg, b.P, 0.40)), (1, Dim(b.Bg, 0.3))));
            Specks(dc, r, R(0, 0, w, horizon * 0.7), (int)(w * h / 9000), 1, 2.2, Colors.White, 0.3, 0.9);
            // the sun: a disc with slats cut by the horizon
            var sr = h * 0.27;
            var sc = new Point(w / 2, horizon - sr * 0.28);
            Glow(dc, sc.X, sc.Y, sr * 2.2, b.P, 0.28);
            dc.DrawEllipse(V((0, Lit(b.Q, 0.55)), (0.5, b.P), (1, Hue(b.P, -35))), null, sc, sr, sr);
            for (var i = 0; i < 7; i++)
            {
                var y = sc.Y + sr * (0.0 + i * 0.14);
                dc.DrawRectangle(Br(Mix(Mix(b.Bg, b.P, 0.40), Colors.Black, 0.1)), null, new Rect(sc.X - sr - 2, y, sr * 2 + 4, 1.5 + i * 1.4));
            }
            // mountains with a neon rim
            foreach (var (x0, x1, hh) in new[] { (-0.05, 0.38, 0.19), (0.62, 1.05, 0.23) })
            {
                var pts = new List<Point> { new(w * x0, horizon) };
                var n = 8;
                for (var i = 1; i < n; i++) pts.Add(new Point(w * (x0 + (x1 - x0) * i / n), horizon - h * hh * (i % 2 == 1 ? 0.55 + 0.45 * r.NextDouble() : 0.2 + 0.3 * r.NextDouble())));
                pts.Add(new Point(w * x1, horizon));
                dc.DrawGeometry(Br(Dim(Mix(b.Bg, b.Q, 0.2), 0.45)), Pn(Lit(b.Q, 0.2), 1.6, 0.8), Poly(pts));
            }
            // ground and converging lines
            dc.DrawRectangle(V((0, Dim(Mix(b.Bg, b.Q, 0.25), 0.4)), (1, Dim(b.Bg, 0.5))), null, new Rect(0, horizon, w, h - horizon));
            dc.DrawRectangle(Br(b.P, 0.9), null, new Rect(0, horizon - 1, w, 2));
            Glow(dc, w / 2, horizon, w * 0.5, b.P, 0.25);
            for (var i = -14; i <= 14; i++)
                dc.DrawLine(Pn(Lit(b.Q, 0.2), 1.3, 0.55), vp, new Point(vp.X + i * w * 0.14, h));
            // palm silhouettes at the sides
            Palm(dc, w * 0.06, h * 1.02, h * 0.52, Dim(b.Bg, 0.85), 0.25);
            Palm(dc, w * 0.94, h * 1.02, h * 0.44, Dim(b.Bg, 0.85), -0.3);
        });
        // horizontal lines move toward the viewer, faster as they approach
        var ys = new List<double>();
        for (var i = 0; i < 9; i++) ys.Add(horizon + (h - horizon) * Math.Pow(i / 8.0, 2.1));
        for (var i = 0; i < 8; i++)
        {
            var line = b.Layer(dc => dc.DrawRectangle(Br(Lit(b.Q, 0.25), 0.85), null, new Rect(0, 0, w, 2.2)), 0, 0, w, 3, 1);
            var tr = new TranslateTransform(0, ys[i + 1]);
            line.RenderTransform = tr;
            var a = new System.Windows.Media.Animation.DoubleAnimation(ys[i], ys[i + 1], SceneBuilder.Secs(2.6)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
            var o = new System.Windows.Media.Animation.DoubleAnimation(0.15 + 0.07 * i, 0.15 + 0.07 * (i + 1), SceneBuilder.Secs(2.6)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
            line.Opacity = 0.2 + 0.08 * i;
            b.Anim(tr, TranslateTransform.YProperty, a, 24);
            b.Anim(line, UIElement.OpacityProperty, o, 24);
        }
        b.Still(dc => Vignette(dc, w, h, 0.4));
    }

    private static void Palm(DrawingContext dc, double x, double baseY, double height, Color c, double lean)
    {
        var top = new Point(x + lean * height * 0.3, baseY - height);
        dc.DrawGeometry(null, Pn(c, height * 0.014, 1, PenLineCap.Round), Curve([new(x, baseY), new(x + lean * height * 0.08, baseY - height * 0.5), top]));
        for (var i = 0; i < 7; i++)
        {
            var a = -Math.PI / 2 + (i - 3) * 0.5;
            var e = new Point(top.X + Math.Cos(a) * height * 0.32, top.Y + Math.Sin(a) * height * 0.22 + height * 0.1 * Math.Abs(i - 3) / 3);
            var m = new Point(top.X + Math.Cos(a) * height * 0.2, top.Y + Math.Sin(a) * height * 0.3 - height * 0.04);
            dc.DrawGeometry(null, Pn(c, height * 0.009, 1, PenLineCap.Round), Curve([top, m, e]));
        }
    }

    // ---- Vaporwave ------------------------------------------------------------------------------------------

    public static void Vaporwave(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(131);
        var horizon = h * 0.6;
        var pastelA = Lit(b.P, 0.3);
        var pastelB = Lit(b.Q, 0.25);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Mix(b.Bg, b.Q, 0.35)), (0.55, Mix(b.Bg, b.P, 0.45)), (horizon / h, Mix(b.Bg, pastelA, 0.30)), (1, Dim(b.Bg, 0.2))));
            Specks(dc, r, R(0, 0, w, horizon * 0.5), (int)(w * h / 14000), 1, 2, Colors.White, 0.3, 0.8);
            // a low pastel sun
            Glow(dc, w * 0.5, horizon, w * 0.5, pastelA, 0.4);
            // floor: perspective checkerboard
            var cols = 16;
            for (var row = 0; row < 12; row++)
            {
                double y0 = horizon + (h - horizon) * Math.Pow(row / 12.0, 1.9), y1 = horizon + (h - horizon) * Math.Pow((row + 1) / 12.0, 1.9);
                for (var c = -cols; c < cols; c++)
                {
                    if ((c + row) % 2 != 0) continue;
                    double Xs(int ci, double y) => w / 2 + ci * (y - horizon + h * 0.02) * 0.55;
                    dc.DrawGeometry(Br(Mix(b.P, b.Q, 0.5), 0.20), null, Poly([new(Xs(c, y0), y0), new(Xs(c + 1, y0), y0), new(Xs(c + 1, y1), y1), new(Xs(c, y1), y1)]));
                }
            }
            dc.DrawRectangle(Br(Colors.White, 0.5), null, new Rect(0, horizon - 1, w, 2));
            // greek columns on the horizon
            for (var i = 0; i < 3; i++)
                Column(dc, w * (0.14 + 0.07 * i) , horizon + 6, h * (0.36 - 0.07 * i), Mix(Lit(b.Q, 0.5), b.Bg, 0.25 + 0.2 * i));
            // vertical katakana-like title in pastel
            dc.DrawGeometry(Br(pastelB, 0.28), null, Text("ＶＡＰＯＲ  ＷＡＶＥ", 22, "Yu Gothic UI, MS Gothic, Segoe UI", new Point(w * 0.60, h * 0.08)));
            Vignette(dc, w, h, 0.35);
        });
        // a pyramid, a wireframe globe and a window, floating at different depths
        var pyr = b.Layer(dc =>
        {
            dc.DrawGeometry(Lin(new Point(0, 0), new Point(1, 1), (0, A(pastelA, 0.95)), (1, A(b.P, 0.9))), null, Poly([new(70, 0), new(0, 120), new(70, 150)]));
            dc.DrawGeometry(Lin(new Point(0, 0), new Point(1, 1), (0, A(pastelB, 0.95)), (1, A(b.Q, 0.9))), null, Poly([new(70, 0), new(140, 120), new(70, 150)]));
        }, w * 0.66, h * 0.16, 140, 150);
        b.Sway(pyr, 0, 14, 7);
        b.Rock(pyr, 4, 9);
        var globe = b.Layer(dc =>
        {
            var c = new Point(70, 70);
            dc.DrawEllipse(Rad((0, A(pastelB, 0.55)), (1, A(b.Q, 0.15))), Pn(pastelB, 1.5, 0.9), c, 62, 62);
            for (var i = -2; i <= 2; i++)
            {
                var half = Math.Sqrt(62 * 62 - (i * 22.0) * (i * 22.0));
                dc.DrawLine(Pn(pastelB, 1.4, 0.55), new Point(70 - half, 70 + i * 22), new Point(70 + half, 70 + i * 22));
            }
        }, w * 0.12, h * 0.12, 140, 140);
        b.Sway(globe, 0, 10, 9);
        var win = b.Layer(dc =>
        {
            Box(dc, Br(Dim(b.Bg, 0.3), 0.85), Pn(pastelA, 2), new Rect(1, 1, 238, 146), 4);
            Box(dc, Hz((0, A(b.P, 1)), (1, A(b.Q, 1))), null, new Rect(3, 3, 234, 22), 3);
            for (var i = 0; i < 3; i++) dc.DrawRectangle(Br(Colors.White, 0.85), null, new Rect(236 - 18 - i * 16, 8, 11, 11));
            for (var i = 0; i < 5; i++) dc.DrawRectangle(Br(i % 2 == 0 ? pastelA : pastelB, 0.45), null, new Rect(14, 38 + i * 20, 210 * (0.35 + 0.13 * ((i * 3) % 5)), 9));
        }, w * 0.70, h * 0.52, 240, 150);
        b.Sway(win, 8, 6, 12);
        var sparkle = b.Layer(dc => Sparks(dc, b.Seed(4), R(0, 0, w, horizon), 12, 6, 12, Colors.White, 0.5, 0.95));
        b.Pulse(sparkle, 0.15, 1, 2.2);
    }

    private static void Column(DrawingContext dc, double cx, double baseY, double h, Color c)
    {
        var w = h * 0.2;
        dc.DrawRectangle(Br(c, 0.92), null, new Rect(cx - w * 0.7, baseY - h * 0.05, w * 1.4, h * 0.05));
        dc.DrawRectangle(Br(c, 0.92), null, new Rect(cx - w * 0.5, baseY - h * 0.93, w, h * 0.88));
        dc.DrawRectangle(Br(c, 0.92), null, new Rect(cx - w * 0.7, baseY - h, w * 1.4, h * 0.07));
        for (var i = 0; i < 4; i++)
            dc.DrawRectangle(Br(Colors.Black, 0.14), null, new Rect(cx - w * 0.38 + i * w * 0.25, baseY - h * 0.92, 2, h * 0.86));
    }

    // ---- Brutalist ------------------------------------------------------------------------------------------

    public static void Brutalist(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(141);
        var concrete = Mix(b.Bg, Colors.White, 0.08);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Lit(b.Bg, 0.05)), (1, Dim(b.Bg, 0.2))));
            // formwork seams of the concrete wall
            for (double x = 0; x < w; x += w / 7) dc.DrawRectangle(Br(Colors.Black, 0.28), null, new Rect(x, 0, 2, h));
            for (double y = h / 4; y < h; y += h / 4) dc.DrawRectangle(Br(Colors.Black, 0.22), null, new Rect(0, y, w, 2));
            Specks(dc, r, R(0, 0, w, h), (int)(w * h / 500), 1, 2.2, Colors.White, 0.04, 0.16);
            Specks(dc, r, R(0, 0, w, h), (int)(w * h / 700), 1, 2.6, Colors.Black, 0.1, 0.3);
            // oversized outline title, cropped by the window
            dc.DrawGeometry(null, Pn(Lit(concrete, 0.25), 2, 0.35), Text("BLUESTAR", h * 0.36, "Bahnschrift, Impact, Segoe UI", new Point(-w * 0.02, h * 0.52), true));
        });
        // cut-paper slabs, each with a hard shadow
        b.Still(dc =>
        {
            // diagonal stripe field and a stair of blocks, like a printed poster
            for (double x = w * 0.5; x < w * 0.95; x += 26)
                dc.DrawGeometry(Br(b.P, 0.13), null, Poly([new(x, h * 0.78), new(x + 12, h * 0.78), new(x + 12 + h * 0.3, h * 0.48), new(x + h * 0.3, h * 0.48)]));
            for (var i = 0; i < 5; i++)
                dc.DrawRectangle(Br(Lit(concrete, 0.15 + 0.06 * i), 0.9), Pn(Colors.Black, 3), new Rect(w * 0.46 + i * w * 0.05, h * 0.9 - (i + 1) * h * 0.06, w * 0.05, (i + 1) * h * 0.06 - 4));
            // a big arrow and index numerals
            dc.DrawGeometry(Br(Colors.Black, 0.75), null, Poly([new(w * 0.32, h * 0.52), new(w * 0.4, h * 0.52), new(w * 0.4, h * 0.48), new(w * 0.46, h * 0.555), new(w * 0.4, h * 0.63), new(w * 0.4, h * 0.59), new(w * 0.32, h * 0.59)]));
            dc.DrawGeometry(Br(b.P, 0.9), null, Text("01", h * 0.16, "Bahnschrift, Impact, Segoe UI", new Point(w * 0.06, h * 0.08), true));
            dc.DrawGeometry(Br(Colors.White, 0.35), null, Text("BLOCK  A-17", h * 0.03, "Bahnschrift, Consolas", new Point(w * 0.06, h * 0.27), true));
        });
        Slab(b, w * 0.05, h * 0.62, w * 0.24, h * 0.22, b.Q, 0, 17);
        Slab(b, w * 0.70, h * 0.10, w * 0.20, w * 0.20, b.P, 0, 21);
        Slab(b, w * 0.42, h * 0.08, w * 0.12, h * 0.34, Lit(concrete, 0.55), 2, 25);
        // hazard band scrolling along the bottom
        b.Loop((dc, tw, th) =>
        {
            dc.DrawRectangle(Br(Colors.Black), null, new Rect(0, 0, tw, th));
            for (double x = -th; x < tw + th; x += 36) dc.DrawGeometry(Br(b.P), null, Poly([new(x, th), new(x + 18, th), new(x + 18 + th, 0), new(x + th, 0)]));
        }, 72, 26, 1, 0, 6, 1, 15, 1, 26, h - 26);
        b.Still(dc =>
        {
            dc.DrawRectangle(Br(Colors.Black), null, new Rect(0, h - 30, w, 4));
            // registration marks and a cross grid
            foreach (var (x, y) in new[] { (w * 0.03, h * 0.05), (w * 0.97, h * 0.05), (w * 0.03, h * 0.9), (w * 0.97, h * 0.9) })
            {
                dc.DrawLine(Pn(Colors.Black, 3), new Point(x - 14, y), new Point(x + 14, y));
                dc.DrawLine(Pn(Colors.Black, 3), new Point(x, y - 14), new Point(x, y + 14));
            }
            Vignette(dc, w, h, 0.3);
        });
    }

    private static void Slab(SceneBuilder b, double x, double y, double sw, double sh, Color c, double sway, double secs)
    {
        var l = b.Layer(dc =>
        {
            dc.DrawRectangle(Br(Colors.Black), null, new Rect(12, 12, sw, sh));
            dc.DrawRectangle(Br(c, 0.95), Pn(Colors.Black, 4), new Rect(2, 2, sw, sh));
            dc.DrawRectangle(Br(Colors.Black, 0.22), null, new Rect(6, 6 + sh * 0.55, sw - 8, sh * 0.45 - 4));
        }, x, y, sw + 16, sh + 16, 1);
        if (sway > 0) b.Sway(l, 0, 8, secs);
    }
}
