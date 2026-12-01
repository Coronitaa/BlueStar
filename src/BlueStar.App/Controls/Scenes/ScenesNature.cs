using System.Windows;
using System.Windows.Media;
using static BlueStar.App.Controls.Scenes.K;

namespace BlueStar.App.Controls.Scenes;

/// <summary>Aurora, Abyss, Frost, Sakura and Storm: landscapes with layered silhouettes and weather.</summary>
internal static class ScenesNature
{
    private static StreamGeometry Pine(double x, double baseY, double h, double wRatio = 0.34)
    {
        var w = h * wRatio;
        var pts = new List<Point> { new(x, baseY - h) };
        for (var t = 0; t < 4; t++)
        {
            var y = baseY - h + h * (0.22 + t * 0.24);
            var half = w * (0.38 + t * 0.19);
            pts.Add(new Point(x + half * 0.55, y - h * 0.02));
            pts.Add(new Point(x + half, y + h * 0.06));
        }
        pts.Add(new Point(x + w * 0.08, baseY));
        pts.Add(new Point(x - w * 0.08, baseY));
        for (var t = 3; t >= 0; t--)
        {
            var y = baseY - h + h * (0.22 + t * 0.24);
            var half = w * (0.38 + t * 0.19);
            pts.Add(new Point(x - half, y + h * 0.06));
            pts.Add(new Point(x - half * 0.55, y - h * 0.02));
        }
        return Poly(pts);
    }

    private static void Forest(DrawingContext dc, Random r, double w, double baseY, double minH, double maxH, Brush fill, double step)
    {
        for (var x = -step; x < w + step; x += step * (0.6 + r.NextDouble() * 0.8))
            dc.DrawGeometry(fill, null, Pine(x, baseY + 2, minH + r.NextDouble() * (maxH - minH)));
    }

    // ---- Aurora ---------------------------------------------------------------------------------------------

    public static void Aurora(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(11);
        var horizon = h * 0.78;
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.35)), (0.55, Mix(b.Bg, b.P, 0.07)), (0.78, Mix(b.Bg, b.Q, 0.16)), (1, b.Bg)));
            Specks(dc, r, R(0, 0, w, horizon * 0.8), (int)(w * h / 7000), 0.8, 2.0, Colors.White, 0.2, 0.85);
            Sparks(dc, r, R(0, 0, w, horizon * 0.6), (int)(w / 160), 3, 7, Lit(b.Q, 0.7), 0.4, 0.9);
            Glow(dc, w * 0.5, horizon, w * 0.55, b.Q, 0.20);
        });
        for (var i = 0; i < 3; i++)
        {
            var c = i == 0 ? b.P : i == 1 ? b.Q : b.Mid;
            var cw = w * 1.3;
            var ch = h * 0.62;
            var layer = b.Layer(dc => Curtain(dc, r, cw, ch, c, i), -0.15 * w, h * (0.03 + 0.06 * i), cw, ch, 0.5);
            b.Sway(layer, w * 0.05, h * 0.012, 16 + i * 5);
            b.Pulse(layer, 0.45, 1, 6 + i * 3);
        }
        b.Still(dc =>
        {
            // ridges back to front, then the lake and a pine line
            var far = Ridge(r, w, horizon - h * 0.02, h * 0.16, w / 26, 0.7, 2.4);
            dc.DrawGeometry(Br(Mix(b.Bg, b.Q, 0.18)), null, Land(far, h));
            var mid = Ridge(r, w, horizon + h * 0.01, h * 0.10, w / 34, 0.5, 3.1);
            dc.DrawGeometry(Br(Mix(Dim(b.Bg, 0.3), b.P, 0.07)), null, Land(mid, h));
            Forest(dc, r, w, horizon + h * 0.02, h * 0.05, h * 0.11, Br(Dim(b.Bg, 0.65)), w / 60);
            var lake = V((0, Mix(Dim(b.Bg, 0.3), b.Q, 0.20)), (1, Dim(b.Bg, 0.5)));
            dc.DrawRectangle(lake, null, new Rect(0, horizon + h * 0.04, w, h));
            for (var i = 0; i < 26; i++)
            {
                var y = horizon + h * 0.06 + r.NextDouble() * h * 0.2;
                var len = w * (0.04 + r.NextDouble() * 0.14);
                var x = r.NextDouble() * w;
                dc.DrawRectangle(Br(i % 2 == 0 ? b.P : b.Q, 0.07 + r.NextDouble() * 0.12), null, new Rect(x, y, len, 1.5));
            }
            Glow(dc, w * 0.5, horizon + h * 0.09, w * 0.4, b.P, 0.10);
            Forest(dc, r, w, h + 4, h * 0.07, h * 0.15, Br(Dim(b.Bg, 0.82)), w / 30);
            Vignette(dc, w, h, 0.45);
        });
    }

    private static void Curtain(DrawingContext dc, Random r, double w, double h, Color c, int seed)
    {
        // eight strengths of the same ray, so no ray needs an opacity group (those are very slow to rasterise)
        var rays = new Brush[8];
        for (var i = 0; i < rays.Length; i++)
        {
            var k = (i + 1) / 8.0;
            rays[i] = V((0, A(c, 0)), (0.55, A(c, 0.22 * k)), (0.9, A(c, 0.62 * k)), (1, A(c, 0)));
        }
        var ph = seed * 1.7;
        for (double x = 0; x < w; x += 5)
        {
            var u = x / w;
            var crest = h * (0.66 + 0.16 * Math.Sin(u * 5.2 + ph) + 0.06 * Math.Sin(u * 13 + ph * 2));
            var len = h * (0.30 + 0.12 * Math.Sin(u * 9 + ph * 1.3) * Math.Sin(u * 3.1 + ph) + 0.06 * r.NextDouble());
            var strength = 0.35 + 0.65 * Math.Abs(Math.Sin(u * 21 + ph)) * (0.7 + 0.3 * r.NextDouble());
            dc.DrawRectangle(rays[Math.Clamp((int)(strength * 8), 0, 7)], null, new Rect(x, crest - len, 4, len));
        }
    }

    // ---- Abyss ----------------------------------------------------------------------------------------------

    public static void Abyss(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(21);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Mix(b.Bg, b.P, 0.30)), (0.35, Mix(b.Bg, b.P, 0.10)), (1, Dim(b.Bg, 0.6))));
            Glow(dc, w * 0.55, -h * 0.1, w * 0.7, Lit(b.P, 0.3), 0.30);
        });
        var rays = b.Layer(dc =>
        {
            for (var i = 0; i < 7; i++)
            {
                var x = w * (0.05 + 0.15 * i) + r.NextDouble() * w * 0.05;
                var top = w * (0.02 + 0.03 * r.NextDouble());
                var bot = w * (0.10 + 0.08 * r.NextDouble());
                var lean = h * 0.22;
                dc.DrawGeometry(V((0, A(Lit(b.P, 0.5), 0.20)), (1, A(b.P, 0))), null,
                    Poly([new(x, 0), new(x + top, 0), new(x + bot + lean, h * 0.9), new(x - bot + lean, h * 0.9)]));
            }
        }, 0, 0, null, null, 0.5);
        b.Sway(rays, w * 0.02, 0, 11);
        b.Pulse(rays, 0.5, 1, 8);

        // far silhouettes: a ridge of rocks and a slow whale-like shadow drifting would add noise; keep rocks + coral.
        b.Still(dc =>
        {
            var far = Ridge(r, w, h * 0.93, h * 0.12, w / 18, 0.9, 2.2);
            dc.DrawGeometry(V((0, Mix(Dim(b.Bg, 0.4), b.P, 0.12)), (1, Dim(b.Bg, 0.7))), null, Land(far, h));
            var near = Ridge(r, w, h * 1.0, h * 0.10, w / 14, 1.0, 1.7);
            dc.DrawGeometry(Br(Dim(b.Bg, 0.82)), null, Land(near, h));
            // branching coral, each a single stroke with forks
            for (var i = 0; i < 9; i++)
            {
                var x = w * (0.04 + 0.11 * i) + r.NextDouble() * 30;
                Coral(dc, r, x, h + 4, h * (0.08 + 0.10 * r.NextDouble()), i % 2 == 0 ? b.Q : b.P, 4);
            }
        });
        // kelp: each cluster is a small layer that rocks about its root
        for (var i = 0; i < 6; i++)
        {
            var kh = h * (0.22 + 0.2 * r.NextDouble());
            var kw = kh * 0.4;
            var x = w * (0.02 + 0.17 * i) + r.NextDouble() * w * 0.05;
            var seed = i;
            var k = b.Layer(dc =>
            {
                for (var s = 0; s < 4; s++)
                {
                    var rr = b.Seed(seed * 10 + s);
                    var pts = new List<Point>();
                    var x0 = kw * (0.2 + 0.2 * s);
                    for (var j = 0; j <= 8; j++) pts.Add(new Point(x0 + Math.Sin(j * 0.9 + s) * kw * 0.12 * j / 3, kh - kh * j / 8.0));
                    dc.DrawGeometry(null, Pn(Mix(Dim(b.Bg, 0.5), b.Q, 0.28), 3 + rr.NextDouble() * 3, 0.9, PenLineCap.Round), Curve(pts));
                }
            }, x, h - kh + 2, kw, kh, 0.75);
            b.Pivot(k, kw * 0.5, kh);
            b.Rock(k, 3 + 3 * r.NextDouble(), 5 + 3 * r.NextDouble());
        }
        // two jellyfish of different size, far apart
        Jelly(b, r, w * 0.2, h * 0.34, h * 0.20, b.P);
        Jelly(b, r, w * 0.78, h * 0.55, h * 0.11, b.Q);
        // marine snow and bubbles rising
        b.Loop((dc, tw, th) =>
        {
            var rr = b.Seed(5);
            Wrap(tw, th, (ox, oy) => { var rs = b.Seed(5); Specks(dc, rs, R(ox, oy, tw, th), 70, 1, 2.4, Lit(b.P, 0.7), 0.15, 0.55); });
            var placed = new List<Point>();
            for (var i = 0; i < 9; i++)
            {
                var rad = 4 + rr.NextDouble() * 12;
                var p = new Point(rr.NextDouble() * tw, rr.NextDouble() * th);
                if (placed.Any(q => (q - p).Length < 160)) continue;
                placed.Add(p);
                Wrap(tw, th, (ox, oy) => dc.DrawEllipse(null, Pn(Lit(b.P, 0.6), 1.2, 0.5), new Point(p.X + ox, p.Y + oy), rad, rad));
            }
        }, 700, 800, 0, -1, 38, 1);
        b.Still(dc => Vignette(dc, w, h, 0.4));
    }

    private static void Coral(DrawingContext dc, Random r, double x, double y, double len, Color c, int depth)
    {
        var col = Mix(Dim(c, 0.55), Colors.Black, 0.2);
        void Branch(Point p, double ang, double l, double wd, int d)
        {
            var e = new Point(p.X + Math.Cos(ang) * l, p.Y + Math.Sin(ang) * l);
            var mid = new Point((p.X + e.X) / 2 + (r.NextDouble() - 0.5) * l * 0.2, (p.Y + e.Y) / 2);
            dc.DrawGeometry(null, Pn(col, wd, 0.95, PenLineCap.Round), Curve([p, mid, e]));
            if (d <= 0) return;
            Branch(e, ang - 0.5 - r.NextDouble() * 0.3, l * 0.68, wd * 0.7, d - 1);
            Branch(e, ang + 0.5 + r.NextDouble() * 0.3, l * 0.68, wd * 0.7, d - 1);
        }
        Branch(new Point(x, y), -Math.PI / 2, len, 5, depth - 1);
    }

    private static void Jelly(SceneBuilder b, Random r, double cx, double cy, double size, Color c)
    {
        var w = size * 1.6;
        var h = size * 3.2;
        var j = b.Layer(dc =>
        {
            var bell = new StreamGeometry();
            using (var g = bell.Open())
            {
                g.BeginFigure(new Point(w * 0.1, size * 1.1), true, true);
                g.BezierTo(new Point(w * 0.1, -size * 0.1), new Point(w * 0.9, -size * 0.1), new Point(w * 0.9, size * 1.1), true, true);
                g.QuadraticBezierTo(new Point(w * 0.5, size * 0.85), new Point(w * 0.1, size * 1.1), true, true);
            }
            bell.Freeze();
            dc.DrawGeometry(Rad((0, A(Lit(c, 0.5), 0.55)), (1, A(c, 0.12))), Pn(Lit(c, 0.3), 1.5, 0.55), bell);
            for (var i = 0; i < 6; i++)
            {
                var x = w * (0.2 + 0.12 * i);
                var pts = new List<Point>();
                for (var k = 0; k <= 7; k++) pts.Add(new Point(x + Math.Sin(k * 1.1 + i) * size * 0.12, size * 1.05 + k * (h - size * 1.1) / 7));
                dc.DrawGeometry(null, Pn(c, 1.6, 0.35 + 0.1 * (i % 3)), Curve(pts));
            }
            Glow(dc, w / 2, size * 0.6, w * 0.48, c, 0.18);
        }, cx - w / 2, cy - h / 2, w, h, 0.75);
        b.Sway(j, size * 0.25, size * 0.9, 9 + 4 * r.NextDouble());
        b.Breathe(j, 0.94, 1.04, 3.2 + r.NextDouble());
    }

    // ---- Frost ----------------------------------------------------------------------------------------------

    public static void Frost(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(31);
        var ice = Lit(b.P, 0.55);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Mix(b.Bg, b.P, 0.16)), (0.6, b.Bg), (1, Mix(b.Bg, b.P, 0.10))));
            Glow(dc, w * 0.82, h * 0.16, h * 0.55, ice, 0.22);
            dc.DrawEllipse(Br(Lit(b.P, 0.85), 0.9), null, new Point(w * 0.82, h * 0.16), h * 0.055, h * 0.055); // the pale sun
            for (var i = 0; i < 14; i++)
            {
                var rad = h * (0.05 + 0.14 * r.NextDouble());
                dc.DrawGeometry(null, Pn(ice, 1.2, 0.06 + 0.07 * r.NextDouble()), Flake(new Point(r.NextDouble() * w, r.NextDouble() * h), rad));
            }
            // snow-capped pines along the lower edge
            var far = Ridge(r, w, h * 0.80, h * 0.12, w / 24, 0.5, 2);
            dc.DrawGeometry(Br(Mix(b.Bg, b.P, 0.22), 0.8), null, Land(far, h));
            Forest(dc, r, w, h * 0.92, h * 0.07, h * 0.13, Br(Mix(Dim(b.Bg, 0.3), b.P, 0.08)), w / 40);
            dc.DrawRectangle(V((0, A(ice, 0.0)), (1, A(ice, 0.55))), null, new Rect(0, h * 0.88, w, h * 0.12));
            // icicles hang from the top edge
            for (double x = 0; x < w; x += 10 + r.NextDouble() * 26)
            {
                var len = h * (0.015 + 0.06 * Math.Pow(r.NextDouble(), 2.2));
                var wd = 5 + r.NextDouble() * 7;
                dc.DrawGeometry(V((0, A(ice, 0.55)), (1, A(ice, 0.05))), null, Poly([new(x, 0), new(x + wd, 0), new(x + wd * 0.5, len)]));
            }
            // frost growing in from the corners
            // snow banked along the bottom edge
            for (var i = 0; i < 6; i++)
                dc.DrawGeometry(V((0, A(Colors.White, 0.28)), (1, A(ice, 0.05))), null, Land(Ridge(r, w, h * 0.985, h * 0.05, w / 8, 0.3, 1.3), h, true));
        });
        b.Loop((dc, tw, th) =>
        {
            var rs = b.Seed(2);
            Wrap(tw, th, (ox, oy) => { var q = b.Seed(2); Specks(dc, q, R(ox, oy, tw, th), 44, 1.5, 3.4, Colors.White, 0.35, 0.8); });
            Wrap(tw, th, (ox, oy) => { var q = b.Seed(3); for (var i = 0; i < 4; i++) dc.DrawGeometry(null, Pn(Colors.White, 1, 0.6), Flake(new Point(q.NextDouble() * tw + ox, q.NextDouble() * th + oy), 5 + q.NextDouble() * 6)); });
        }, 480, 520, -1, 1, 28, 1);
        b.Loop((dc, tw, th) => Wrap(tw, th, (ox, oy) => { var q = b.Seed(4); Specks(dc, q, R(ox, oy, tw, th), 70, 0.9, 1.8, Colors.White, 0.25, 0.55); }), 360, 400, 1, 1, 46, 0.75);
        var glints = b.Layer(dc => Sparks(dc, b.Seed(9), R(0, 0, w, h * 0.8), 16, 5, 10, Colors.White, 0.5, 0.9), 0, 0, null, null, 1);
        b.Pulse(glints, 0.1, 1, 2.6);
        b.Still(dc => Vignette(dc, w, h, 0.35));
    }

    // ---- Sakura ---------------------------------------------------------------------------------------------

    public static void Sakura(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(41);
        var pink = Lit(b.P, 0.25);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.3)), (0.55, Mix(b.Bg, b.P, 0.10)), (0.85, Mix(b.Bg, b.P, 0.28)), (1, Mix(b.Bg, b.Q, 0.22))));
            var moon = new Point(w * 0.72, h * 0.28);
            Glow(dc, moon.X, moon.Y, h * 0.7, pink, 0.22);
            dc.DrawEllipse(Br(Lit(b.Q, 0.55), 0.92), null, moon, h * 0.12, h * 0.12);
            Specks(dc, r, R(0, 0, w, h * 0.5), (int)(w * h / 12000), 1, 2, Colors.White, 0.15, 0.55);
            // ink-wash mountains, back to front, each lighter in the haze
            for (var i = 0; i < 3; i++)
            {
                var y = h * (0.62 + 0.07 * i);
                var top = Ridge(r, w, y, h * (0.22 - 0.04 * i), w / (14 + 5 * i), 0.6, 2 + i);
                dc.DrawGeometry(Br(Mix(Dim(b.Bg, 0.2 + 0.25 * i), b.P, 0.14 - 0.03 * i), 0.92), null, Land(top, h, true));
                dc.DrawRectangle(V((0, A(pink, 0)), (1, A(pink, 0.10))), null, new Rect(0, y - h * 0.05, w, h * 0.12));
            }
            Pagoda(dc, w * 0.16, h * 0.77, h * 0.30, Dim(b.Bg, 0.7));
            Torii(dc, w * 0.4, h * 0.88, h * 0.16, Mix(Dim(b.Bg, 0.6), b.P, 0.18));
            var hill = Ridge(r, w, h * 0.93, h * 0.08, w / 8, 0.3, 1.5);
            dc.DrawGeometry(Br(Dim(b.Bg, 0.8)), null, Land(hill, h, true));
        });
        // the blossoming branch from the top right, swaying a little
        var bw = w * 0.62;
        var bh = h * 0.78;
        var branch = b.Layer(dc => Branch(dc, b, bw, bh), w - bw, 0, bw, bh, 0.75);
        b.Pivot(branch, bw, 0);
        b.Rock(branch, 0.8, 7);
        var mist = b.Layer(dc =>
        {
            for (var i = 0; i < 4; i++) GlowE(dc, w * (0.15 + 0.25 * i), h * (0.64 + 0.04 * (i % 2)), w * 0.22, h * 0.05, pink, 0.13);
        }, 0, 0, null, null, 0.4);
        b.Sway(mist, w * 0.05, 0, 17);
        // petals: three depths falling and drifting left
        for (var d = 0; d < 3; d++)
        {
            var depth = d;
            b.Loop((dc, tw, th) =>
            {
                Wrap(tw, th, (ox, oy) =>
                {
                    var q = b.Seed(60 + depth);
                    for (var i = 0; i < 9 - depth; i++)
                    {
                        var len = 9 + depth * 6 + q.NextDouble() * 6;
                        dc.DrawGeometry(Br(Mix(pink, Colors.White, q.NextDouble() * 0.4), 0.45 + 0.1 * depth + q.NextDouble() * 0.2), null,
                            Petal(new Point(q.NextDouble() * tw + ox, q.NextDouble() * th + oy), len, len * 0.5, q.NextDouble() * 6.28));
                    }
                });
            }, 520, 560, -1, 1, 20 + d * 9, 1, 20);
        }
        b.Still(dc => Vignette(dc, w, h, 0.4));
    }

    private static void Torii(DrawingContext dc, double cx, double baseY, double h, Color c)
    {
        var w = h * 1.1;
        var f = Br(c);
        dc.DrawRectangle(f, null, new Rect(cx - w * 0.38, baseY - h, h * 0.075, h));
        dc.DrawRectangle(f, null, new Rect(cx + w * 0.38 - h * 0.075, baseY - h, h * 0.075, h));
        dc.DrawRectangle(f, null, new Rect(cx - w * 0.44, baseY - h * 0.72, w * 0.88, h * 0.06));
        dc.DrawGeometry(f, null, Poly([new(cx - w * 0.62, baseY - h * 1.0), new(cx - w * 0.42, baseY - h * 1.07), new(cx + w * 0.42, baseY - h * 1.07),
            new(cx + w * 0.62, baseY - h * 1.0), new(cx + w * 0.5, baseY - h * 0.92), new(cx - w * 0.5, baseY - h * 0.92)]));
    }

    private static void Pagoda(DrawingContext dc, double cx, double baseY, double h, Color c)
    {
        var f = Br(c);
        var tier = h / 5.5;
        for (var i = 0; i < 5; i++)
        {
            var y = baseY - tier * (i + 1) * 1.05;
            var half = tier * (1.65 - i * 0.22);
            dc.DrawRectangle(f, null, new Rect(cx - half * 0.55, y + tier * 0.28, half * 1.1, tier * 0.78));
            dc.DrawGeometry(f, null, Poly([new(cx - half * 1.25, y + tier * 0.42), new(cx - half * 0.9, y + tier * 0.34), new(cx - half * 0.3, y), new(cx + half * 0.3, y),
                new(cx + half * 0.9, y + tier * 0.34), new(cx + half * 1.25, y + tier * 0.42), new(cx + half * 0.8, y + tier * 0.5), new(cx - half * 0.8, y + tier * 0.5)]));
        }
        dc.DrawRectangle(f, null, new Rect(cx - 1.5, baseY - h * 1.12, 3, h * 0.2));
    }

    private static void Branch(DrawingContext dc, SceneBuilder b, double w, double h)
    {
        var r = b.Seed(77);
        var wood = Mix(Dim(b.Bg, 0.5), b.P, 0.12);
        var tips = new List<Point>();
        void Twig(Point p, double ang, double len, double wd, int depth)
        {
            var e = new Point(p.X + Math.Cos(ang) * len, p.Y + Math.Sin(ang) * len);
            var m = new Point((p.X + e.X) / 2 + (r.NextDouble() - 0.5) * len * 0.3, (p.Y + e.Y) / 2 + (r.NextDouble() - 0.5) * len * 0.3);
            dc.DrawGeometry(null, Pn(wood, wd, 1, PenLineCap.Round), Curve([p, m, e]));
            if (depth == 0) { tips.Add(e); return; }
            Twig(e, ang + 0.35 + r.NextDouble() * 0.3, len * 0.72, wd * 0.7, depth - 1);
            Twig(e, ang - 0.35 - r.NextDouble() * 0.3, len * 0.66, wd * 0.62, depth - 1);
            if (depth == 2) tips.Add(m);
        }
        Twig(new Point(w + 10, -10), Math.PI * 0.80, w * 0.30, 9, 4);
        Twig(new Point(w * 0.8, h * 0.08), Math.PI * 0.58, w * 0.16, 4, 3);
        foreach (var p in tips)
            for (var k = 0; k < 2; k++)
                Blossom(dc, b, new Point(p.X + (r.NextDouble() - 0.5) * 24, p.Y + (r.NextDouble() - 0.5) * 24), 11 + r.NextDouble() * 12, r);
    }

    private static void Blossom(DrawingContext dc, SceneBuilder b, Point c, double size, Random r)
    {
        var rot = r.NextDouble() * 6.28;
        var col = Mix(Lit(b.P, 0.35), Colors.White, r.NextDouble() * 0.25);
        for (var i = 0; i < 5; i++)
            dc.DrawGeometry(Br(col, 0.85), Pn(Mix(b.P, Colors.White, 0.1), 0.6, 0.6), Petal(c, size, size * 0.62, rot + i * 1.2566, 0.28));
        for (var i = 0; i < 5; i++)
        {
            var a = rot + i * 1.2566 + 0.6;
            dc.DrawLine(Pn(b.Q, 1, 0.8), c, new Point(c.X + Math.Cos(a) * size * 0.32, c.Y + Math.Sin(a) * size * 0.32));
        }
    }

    // ---- Storm ----------------------------------------------------------------------------------------------

    public static void Storm(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(51);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.35)), (0.5, Mix(b.Bg, b.P, 0.06)), (0.85, Mix(Dim(b.Bg, 0.1), b.P, 0.16)), (1, b.Bg)));
            // distant sea with a lighthouse
            var sea = h * 0.80;
            dc.DrawRectangle(V((0, A(b.P, 0.20)), (1, A(Dim(b.Bg, 0.5), 0.9))), null, new Rect(0, sea, w, h - sea));
            for (var i = 0; i < 38; i++)
            {
                var y = sea + 4 + Math.Pow(r.NextDouble(), 1.6) * (h - sea);
                dc.DrawRectangle(Br(Lit(b.P, 0.4), 0.05 + 0.2 * (y - sea) / (h - sea)), null, new Rect(r.NextDouble() * w, y, w * (0.02 + 0.07 * r.NextDouble()), 1.3));
            }
            var cliffs = Ridge(r, w, sea + h * 0.03, h * 0.10, w / 10, 0.5, 1.2);
            dc.DrawGeometry(Br(Dim(b.Bg, 0.75)), null, Land(cliffs, h, true));
            var lx = w * 0.84;
            var ly = sea - h * 0.04;
            var lh = h * 0.2;
            var tower = Br(Dim(b.Bg, 0.8));
            dc.DrawGeometry(tower, null, Poly([new(lx - lh * 0.1, ly), new(lx + lh * 0.1, ly), new(lx + lh * 0.065, ly - lh), new(lx - lh * 0.065, ly - lh)]));
            dc.DrawRectangle(tower, null, new Rect(lx - lh * 0.1, ly - lh - lh * 0.1, lh * 0.2, lh * 0.1));
            dc.DrawGeometry(tower, null, Poly([new(lx - lh * 0.11, ly - lh - lh * 0.1), new(lx, ly - lh * 1.3), new(lx + lh * 0.11, ly - lh - lh * 0.1)]));
            Glow(dc, lx, ly - lh * 1.1, lh * 0.5, Lit(b.Q, 0.5), 0.5);
            dc.DrawGeometry(V((0, A(Lit(b.Q, 0.6), 0.28)), (1, A(Lit(b.Q, 0.6), 0))), null,
                Poly([new(lx, ly - lh * 1.1), new(lx - w * 0.5, ly - lh * 1.35), new(lx - w * 0.5, ly - lh * 0.85)]));
            Forest(dc, r, w, h + 3, h * 0.05, h * 0.11, Br(Dim(b.Bg, 0.85)), w / 22);
        });
        // lightning: the sky and the bolt flash together
        var flashSky = b.Layer(dc => Fill(dc, w, h, V((0, A(Lit(b.Q, 0.7), 0.28)), (1, A(Lit(b.Q, 0.7), 0.04)))), 0, 0, null, null, 0.25);
        var bx = w * (0.18 + 0.4 * r.NextDouble());
        var bolt = b.Layer(dc =>
        {
            var g = Bolt(b.Seed(3), new Point(bx, 0), new Point(bx + w * 0.05, h * 0.72), 11, w * 0.07);
            var g2 = Bolt(b.Seed(8), new Point(bx + w * 0.012, h * 0.3), new Point(bx - w * 0.06, h * 0.6), 6, w * 0.05);
            foreach (var gg in new[] { g, g2 })
            {
                dc.DrawGeometry(null, Pn(Lit(b.Q, 0.4), 9, 0.15, PenLineCap.Round), gg);
                dc.DrawGeometry(null, Pn(Lit(b.Q, 0.6), 4, 0.35, PenLineCap.Round), gg);
                dc.DrawGeometry(null, Pn(Colors.White, 1.6, 0.95, PenLineCap.Round), gg);
            }
        }, 0, 0, null, null, 1);
        b.Flash(flashSky, 11, 3, 5);
        b.Flash(bolt, 11, 3, 5);
        // clouds: two slow bands in front of the sky
        for (var d = 0; d < 2; d++)
        {
            var depth = d;
            b.Loop((dc, tw, th) =>
            {
                var q = b.Seed(90 + depth);
                for (var i = 0; i < 9; i++)
                {
                    var (cx, cy, rx, ry) = (q.NextDouble() * tw, th * (0.3 + 0.4 * q.NextDouble()), tw * (0.10 + 0.12 * q.NextDouble()), th * (0.14 + 0.14 * q.NextDouble()));
                    Wrap(tw, 1, (ox, _) => GlowE(dc, cx + ox, cy, rx, ry, Mix(Dim(b.Bg, 0.5), b.P, 0.12 + 0.08 * depth), 0.55 - 0.1 * depth));
                }
            }, 900, h * (0.34 - 0.08 * d), -1, 0, 130 - 50 * d, 0.5, 5, 1, h * (0.34 - 0.08 * d), h * 0.1 * d);
        }
        // rain, two depths
        for (var d = 0; d < 2; d++)
        {
            var depth = d;
            b.Loop((dc, tw, th) =>
            {
                var q = b.Seed(120 + depth);
                for (var i = 0; i < 34 - 10 * depth; i++)
                {
                    var p = new Point(q.NextDouble() * tw, q.NextDouble() * th);
                    var len = 26 + q.NextDouble() * 34 + 12 * depth; // long streaks: at 8 fps they still read as one falling line
                    var pen = Pn(Lit(b.P, 0.55), 1 + 0.3 * depth, 0.06 + 0.10 * depth + 0.10 * q.NextDouble());
                    Wrap(tw, th, (ox, oy) => dc.DrawLine(pen, new Point(p.X + ox, p.Y + oy), new Point(p.X + ox - len * 0.23, p.Y + oy + len)));
                }
            }, 120, 512, -1, 1, 1.4 - 0.3 * d, 1, 5);
        }
        b.Still(dc => Vignette(dc, w, h, 0.5));
    }
}
