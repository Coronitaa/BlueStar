using System.Windows;
using System.Windows.Media;
using static BlueStar.App.Controls.Scenes.K;

namespace BlueStar.App.Controls.Scenes;

/// <summary>Space, Black Glass, Inferno and Lava Lamp: big light, big shapes, slow motion.</summary>
internal static class ScenesCosmic
{
    // ---- Space ----------------------------------------------------------------------------------------------

    public static void Space(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(701);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.5)), (1, b.Bg)));
        });
        // Overscan nebula beyond all edges so Sway never exposes a cut seam along the left or bottom border.
        double padX = w * 0.03, padY = h * 0.025;
        var nebula = b.Layer(dc =>
        {
            for (var i = 0; i < 9; i++)
            {
                var c = i % 3 == 0 ? b.P : i % 3 == 1 ? b.Q : b.Mid;
                var rad = Math.Max(w, h) * (0.22 + 0.2 * r.NextDouble());
                GlowE(dc, padX + r.NextDouble() * w, padY + r.NextDouble() * h, rad, rad * (0.5 + 0.4 * r.NextDouble()), c, 0.16);
            }
        }, -padX, -padY, w + 2 * padX, h + 2 * padY, 0.35);
        b.Sway(nebula, w * 0.015, h * 0.01, 40);
        b.Still(dc =>
        {
            // a spiral galaxy far away: two arms of specks around a soft core
            var gc = new Point(w * 0.2, h * 0.24);
            var gr = h * 0.16;
            Glow(dc, gc.X, gc.Y, gr, Lit(b.Q, 0.5), 0.35);
            for (var arm = 0; arm < 2; arm++)
                for (var i = 0; i < 90; i++)
                {
                    var t = i / 90.0;
                    var a = t * 5 + arm * Math.PI;
                    var rad = gr * (0.15 + t * 0.95);
                    var x = gc.X + Math.Cos(a) * rad + (r.NextDouble() - 0.5) * 10;
                    var y = gc.Y + Math.Sin(a) * rad * 0.45 + (r.NextDouble() - 0.5) * 6;
                    dc.DrawRectangle(Br(Lit(b.P, 0.6), 0.5 * (1 - t) + 0.1), null, new Rect(x, y, 1.6, 1.6));
                }
            // a crescent moon
            var mc = new Point(w * 0.12, h * 0.70);
            var mr = h * 0.075;
            var crescent = new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(mc, mr, mr), new EllipseGeometry(new Point(mc.X + mr * 0.55, mc.Y - mr * 0.2), mr * 0.9, mr * 0.9));
            dc.DrawGeometry(Br(Lit(b.Q, 0.7), 0.9), null, crescent);
            Glow(dc, mc.X, mc.Y, mr * 3, b.Q, 0.12);
            // the big planet, cropped by the corner: bands, terminator, atmosphere
            var pc = new Point(w * 0.88, h * 1.02);
            var pr = h * 0.48;
            Glow(dc, pc.X, pc.Y, pr * 1.5, b.P, 0.22);
            var disc = new EllipseGeometry(pc, pr, pr);
            dc.DrawGeometry(Lin(new Point(0.2, 0), new Point(0.8, 1), (0, Mix(b.P, Colors.White, 0.1)), (0.55, Dim(b.P, 0.55)), (1, Dim(b.Bg, 0.8))), null, disc);
            dc.PushClip(disc);
            for (var i = 0; i < 9; i++)
            {
                var y = pc.Y - pr + pr * 0.22 * i + r.NextDouble() * 6;
                var band = new List<Point>();
                for (double x = pc.X - pr; x <= pc.X + pr; x += pr / 4) band.Add(new Point(x, y + Math.Sin(x / 60 + i) * 6));
                dc.DrawGeometry(null, Pn(i % 2 == 0 ? Lit(b.Q, 0.3) : Dim(b.P, 0.5), 5 + 6 * r.NextDouble(), 0.18), Curve(band));
            }
            dc.DrawRectangle(Lin(new Point(0.15, 0.1), new Point(1, 0.9), (0.2, A(Colors.Black, 0)), (1, A(Colors.Black, 0.6))), null, new Rect(pc.X - pr, pc.Y - pr, pr * 2, pr * 2));
            dc.Pop();
            dc.DrawGeometry(null, Pn(Lit(b.P, 0.4), 3, 0.5), disc);
            // constellation
            var star = new List<Point> { new(w * 0.55, h * 0.18), new(w * 0.62, h * 0.12), new(w * 0.69, h * 0.2), new(w * 0.75, h * 0.14), new(w * 0.8, h * 0.26) };
            dc.DrawGeometry(null, Pn(Lit(b.Q, 0.5), 1, 0.3, PenLineCap.Flat, [4, 4]), Poly(star, false, false));
            foreach (var p in star) dc.DrawGeometry(Br(Colors.White, 0.95), null, Star4(p, 7));
        });
        // three depths of stars that twinkle in turns
        for (var d = 0; d < 3; d++)
        {
            var depth = d;
            var stars = b.Layer(dc =>
            {
                var q = b.Seed(30 + depth);
                Specks(dc, q, R(0, 0, w, h), (int)(w * h / (4500 + 2500 * depth)), 0.9 + depth * 0.5, 1.6 + depth * 0.9, depth == 2 ? Lit(b.Q, 0.5) : Colors.White, 0.3, 0.95);
                if (depth == 2) Sparks(dc, q, R(0, 0, w, h), 10, 4, 8, Colors.White, 0.6, 1);
            });
            b.Pulse(stars, 0.35, 1, 2.5 + depth * 1.7);
        }
        for (var i = 0; i < 2; i++)
        {
            var shoot = b.Layer(dc => dc.DrawRectangle(Hz((0, A(Colors.White, 0)), (1, A(Colors.White, 0.95))), null, new Rect(0, 0, 150, 2)), 0, 0, 150, 6, 1);
            var (dx, dy) = (w * 0.55, h * 0.4);
            b.Tilt(shoot, Math.Atan2(dy, dx) * 180 / Math.PI, 0, 3);
            b.Passing(shoot, 11 + i * 7, w * 0.1 + w * 0.25 * i, w * 0.1 + w * 0.25 * i + dx, h * (0.05 + 0.2 * i), h * (0.05 + 0.2 * i) + dy, 0.07);
        }
        // asteroid belt crossing slowly
        b.Loop((dc, tw, th) =>
        {
            var q = b.Seed(77);
            for (var i = 0; i < 14; i++)
            {
                var s = 4 + q.NextDouble() * 12;
                var p = new Point(q.NextDouble() * tw, th * (0.2 + 0.6 * q.NextDouble()));
                var pts = new List<Point>();
                for (var k = 0; k < 7; k++) pts.Add(new Point(p.X + Math.Cos(k) * s * (0.6 + 0.5 * q.NextDouble()), p.Y + Math.Sin(k) * s * (0.6 + 0.5 * q.NextDouble())));
                Wrap(tw, 1, (ox, _) => dc.DrawGeometry(Br(Dim(b.P, 0.65), 0.9), Pn(Lit(b.P, 0.3), 0.8, 0.4), Poly(pts.Select(pt => new Point(pt.X + ox, pt.Y)).ToList())));
            }
        }, 1200, h * 0.25, -1, 0, 160, 1, 12, 0.8, h * 0.25, h * 0.35);
        b.Still(dc => Vignette(dc, w, h, 0.4));
    }

    // ---- Black Glass ----------------------------------------------------------------------------------------

    public static void BlackGlass(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(711);
        var edge = Lit(b.P, 0.4);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Lit(b.Bg, 0.06)), (1, Dim(b.Bg, 0.5))));
            // shattered facets: a jittered lattice of triangles, each a different grey, a few with a bright rim
            var cell = Math.Max(110, w / 11);
            int cols = (int)(w / cell) + 2, rows = (int)(h / cell) + 2;
            var pts = new Point[cols + 1, rows + 1];
            for (var i = 0; i <= cols; i++)
                for (var j = 0; j <= rows; j++)
                    pts[i, j] = new Point(i * cell - cell * 0.5 + (r.NextDouble() - 0.5) * cell * 0.7, j * cell - cell * 0.5 + (r.NextDouble() - 0.5) * cell * 0.7);
            for (var i = 0; i < cols; i++)
                for (var j = 0; j < rows; j++)
                {
                    foreach (var tri in new[] { new[] { pts[i, j], pts[i + 1, j], pts[i + 1, j + 1] }, new[] { pts[i, j], pts[i + 1, j + 1], pts[i, j + 1] } })
                    {
                        var lit = r.NextDouble();
                        var facing = (tri[0].X / w + (1 - tri[0].Y / h)) / 2;
                        dc.DrawGeometry(Lin(new Point(0, 0), new Point(1, 1), (0, A(Colors.White, 0.02 + 0.10 * lit * facing)), (1, A(edge, 0.01 + 0.03 * lit))), Pn(Colors.White, 0.8, 0.05 + 0.12 * lit * lit), Poly(tri));
                    }
                }
            for (var i = 0; i < 5; i++)
            {
                var sx = r.NextDouble() * w;
                dc.DrawLine(Pn(Colors.White, 1, 0.12 + 0.12 * r.NextDouble()), new Point(sx + h * 0.2, 0), new Point(sx - h * 0.1, h * (0.4 + 0.5 * r.NextDouble())));
            }
            // glossy floor: a mirrored band that fades
            dc.DrawRectangle(V((0, A(edge, 0.0)), (0.2, A(edge, 0.08)), (1, A(Colors.Black, 0.4))), null, new Rect(0, h * 0.72, w, h * 0.28));
            dc.DrawRectangle(Br(Colors.White, 0.22), null, new Rect(0, h * 0.72, w, 1));
            Glow(dc, w * 0.15, 0, w * 0.5, edge, 0.16);
            Vignette(dc, w, h, 0.5);
        });
        var s1 = b.Layer(dc => dc.DrawGeometry(Hz((0, A(Colors.White, 0)), (0.5, A(Colors.White, 0.13)), (1, A(Colors.White, 0))), null,
            Poly([new(260, 0), new(420, 0), new(160, h), new(0, h)])), -420, 0, 420, h, 0.4);
        b.Sweep(s1, 0, w + 460, 7, 5);
        var s2 = b.Layer(dc => dc.DrawGeometry(Hz((0, A(edge, 0)), (0.5, A(edge, 0.09)), (1, A(edge, 0))), null,
            Poly([new(120, 0), new(190, 0), new(70, h), new(0, h)])), -190, 0, 190, h, 0.4);
        b.Sweep(s2, w + 190, 0, 11, 3);
        b.Loop((dc, tw, th) => Wrap(tw, th, (ox, oy) => { var q = b.Seed(5); Specks(dc, q, R(ox, oy, tw, th), 24, 1, 2, Colors.White, 0.1, 0.45); }), 600, 640, 1, -1, 90, 1, 15);
    }

    // ---- Inferno --------------------------------------------------------------------------------------------

    public static void Inferno(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(721);
        var horizon = h * 0.7;
        var lava = b.Q;
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Dim(b.Bg, 0.5)), (0.55, Mix(b.Bg, b.P, 0.25)), (horizon / h, Mix(b.Bg, lava, 0.55)), (1, Dim(b.Bg, 0.5))));
            Glow(dc, w * 0.62, horizon, w * 0.55, lava, 0.4);
            // far ridge, then the volcano with a glowing crater
            dc.DrawGeometry(Br(Mix(Dim(b.Bg, 0.3), b.P, 0.16)), null, Land(Ridge(r, w, horizon, h * 0.16, w / 22, 0.8, 2.6), h));
            var vx = w * 0.62;
            var vh = h * 0.40;
            var slope = new List<Point> { new(vx - w * 0.32, horizon + 4) };
            for (var i = 1; i < 8; i++) slope.Add(new Point(vx - w * 0.32 + (w * 0.29) * i / 8.0 + (r.NextDouble() - 0.5) * 14, horizon - vh * Math.Pow(i / 8.0, 0.8) + (r.NextDouble() - 0.5) * 10));
            slope.Add(new Point(vx - w * 0.04, horizon - vh));
            slope.Add(new Point(vx - w * 0.01, horizon - vh * 0.94));
            slope.Add(new Point(vx + w * 0.01, horizon - vh * 0.97));
            slope.Add(new Point(vx + w * 0.04, horizon - vh));
            for (var i = 7; i >= 1; i--) slope.Add(new Point(vx + w * 0.32 - (w * 0.29) * i / 8.0 + (r.NextDouble() - 0.5) * 14, horizon - vh * Math.Pow(i / 8.0, 0.8) + (r.NextDouble() - 0.5) * 10));
            slope.Add(new Point(vx + w * 0.32, horizon + 4));
            var cone = Poly(slope);
            dc.DrawGeometry(V((0, Mix(Dim(b.Bg, 0.7), b.P, 0.18)), (1, Dim(b.Bg, 0.9))), null, cone);
            Glow(dc, vx, horizon - vh, w * 0.16, Lit(lava, 0.3), 0.8);
            // lava streams running down the cone
            foreach (var dx in new[] { -0.02, 0.01, 0.03 })
            {
                var pts = new List<Point>();
                var x = vx + dx * w;
                for (var i = 0; i <= 8; i++)
                {
                    pts.Add(new Point(x, horizon - vh + vh * i / 8.0 * 1.02));
                    x += (dx * 2 + (r.NextDouble() - 0.5) * 0.03) * w * 0.5;
                }
                Tube(dc, Curve(pts), Lit(lava, 0.1), 1.8, 0.8);
            }
            // plume of smoke above the crater
            for (var i = 0; i < 6; i++)
                GlowE(dc, vx + (r.NextDouble() - 0.4) * w * 0.12 * i, horizon - vh - h * 0.06 * i, w * (0.05 + 0.025 * i), h * (0.05 + 0.02 * i), Dim(b.Bg, 0.7), 0.5);
            // foreground rocks and cracked ground with lava seams
            dc.DrawGeometry(Br(Dim(b.Bg, 0.88)), null, Land(Ridge(r, w, h * 0.92, h * 0.10, w / 12, 0.9, 2), h));
            for (var i = 0; i < 9; i++)
            {
                var pts = new List<Point>();
                var x = r.NextDouble() * w;
                var y = h * (0.80 + 0.2 * r.NextDouble());
                for (var k = 0; k < 6; k++) { pts.Add(new Point(x, y)); x += (r.NextDouble() - 0.4) * 70; y += (r.NextDouble() - 0.5) * 24; }
                Tube(dc, Poly(pts, false, false), i % 2 == 0 ? lava : Lit(lava, 0.3), 1.3, 0.8);
            }
            Vignette(dc, w, h, 0.55);
        });
        var heat = b.Layer(dc => { Glow(dc, w * 0.62, h * 0.30, w * 0.5, lava, 0.25); Glow(dc, w * 0.5, h, w * 0.7, lava, 0.25); }, 0, 0, null, null, 0.25);
        b.Pulse(heat, 0.35, 1, 3.4);
        // smoke bands and embers in two depths
        b.Loop((dc, tw, th) =>
        {
            var q = b.Seed(4);
            for (var i = 0; i < 6; i++)
            {
                var x = q.NextDouble() * tw;
                var y = q.NextDouble() * th;
                Wrap(tw, th, (ox, oy) => GlowE(dc, x + ox, y + oy, tw * 0.17, th * 0.09, Dim(b.Bg, 0.7), 0.40));
            }
        }, 900, 500, -1, 0, 120, 0.4, 12, 0.7, 500, h * 0.02);
        for (var d = 0; d < 2; d++)
        {
            var depth = d;
            b.Loop((dc, tw, th) =>
            {
                var q = b.Seed(60 + depth);
                for (var i = 0; i < 24 - 8 * depth; i++)
                {
                    var s = 2 + q.NextDouble() * 3 + depth * 2;
                    var p = new Point(q.NextDouble() * tw, q.NextDouble() * th);
                    var c = q.NextDouble() < 0.5 ? b.Q : Lit(b.P, 0.3);
                    Wrap(tw, th, (ox, oy) =>
                    {
                        Glow(dc, p.X + ox, p.Y + oy, s * 3.2, c, 0.28);
                        dc.DrawGeometry(Br(Lit(c, 0.35), 0.9), null, Star4(new Point(p.X + ox, p.Y + oy), s * 0.8, 0.6));
                    });
                }
            }, 640, 720, -1, -1, 20 + d * 13, 1, 20);
        }
    }

    // ---- Lava Lamp ------------------------------------------------------------------------------------------

    public static void LavaLamp(SceneBuilder b)
    {
        double w = b.W, h = b.H;
        var r = b.Seed(731);
        b.Still(dc =>
        {
            Fill(dc, w, h, V((0, Mix(b.Bg, b.Q, 0.28)), (0.5, b.Bg), (1, Mix(b.Bg, b.P, 0.32))));
            // groovy contour waves, stacked like a 70s poster
            for (var i = 0; i < 12; i++)
            {
                var y0 = h * (0.15 + 0.07 * i);
                var pts = new List<Point>();
                for (double x = -40; x <= w + 40; x += 50) pts.Add(new Point(x, y0 + Math.Sin(x / w * 4.2 + i * 0.5) * h * 0.06));
                var curve = Curve(pts);
                dc.DrawGeometry(null, Pn(i % 2 == 0 ? b.P : b.Q, 3 + (i % 3), 0.08), curve);
            }
            // wax pools along the bottom with a wavy top
            var pool = new List<Point>();
            for (double x = -w / 7; x <= w + w / 7 * 1.5; x += w / 7) pool.Add(new Point(x, h * 0.93 + Math.Sin(x / w * 7 + 1) * h * 0.025));
            dc.DrawGeometry(V((0, A(Lit(b.P, 0.1), 0.85)), (1, A(Dim(b.P, 0.5), 0.9))), Pn(Lit(b.P, 0.4), 2, 0.4), Land(pool, h + 10, true));
            Glow(dc, w * 0.5, h * 1.05, w * 0.7, b.P, 0.35);
            Glow(dc, w * 0.5, -h * 0.05, w * 0.6, b.Q, 0.25);
            Vignette(dc, w, h, 0.35);
        });
        // blobs of wax, each a different size and shape, spread so no two are alike side by side
        (double X, double Y, double S, double Secs, int Tint)[] wax = [(0.10, 0.72, 0.46, 41, 0), (0.32, 0.22, 0.07, 23, 2), (0.55, 0.86, 0.18, 49, 1), (0.80, 0.28, 0.30, 33, 1), (0.95, 0.78, 0.10, 37, 0)];
        foreach (var (x, y, s, secs, tint) in wax)
        {
            var size = Math.Max(w, h) * s;
            var c = tint == 0 ? b.P : tint == 1 ? b.Q : Lit(b.Mid, 0.15);
            var seed = (int)(x * 100 + y * 10);
            var blob = b.Layer(dc =>
            {
                var q = b.Seed(seed);
                var pts = new List<Point>();
                var n = 8;
                var asp = 0.8 + 0.45 * q.NextDouble();
                var phase = q.NextDouble() * 6.28;
                for (var i = 0; i < n; i++)
                {
                    // lumpy, never a symmetric oval: a different aspect, a big bulge and uneven lobes per blob
                    var a = i * Math.PI * 2 / n;
                    var rad = size * 0.5 * (0.5 + 0.5 * q.NextDouble()) * (1 + 0.3 * Math.Sin(a + phase));
                    pts.Add(new Point(size * 0.7 + Math.Cos(a) * rad * asp, size * 0.8 + Math.Sin(a) * rad * 1.1 / asp));
                }
                var path = Curve(pts, true, true);
                dc.DrawGeometry(Lin(new Point(0.2, 0), new Point(0.8, 1), (0, A(Lit(c, 0.35), 0.65)), (0.6, A(c, 0.45)), (1, A(Dim(c, 0.3), 0.30))), Pn(Lit(c, 0.5), 2, 0.25), path);
                dc.DrawGeometry(Br(Colors.White, 0.12), null, Curve([new(size * 0.5, size * 0.38), new(size * 0.65, size * 0.3), new(size * 0.82, size * 0.38)]));
                Glow(dc, size * 0.6, size * 0.4, size * 0.4, Lit(c, 0.5), 0.15);
            }, w * x - size * 0.7, h * y - size * 0.8, size * 1.4, size * 1.6, 0.5);
            b.Sway(blob, size * 0.12, h * 0.18, secs);
            b.Breathe(blob, 0.9, 1.1, secs * 0.4);
            b.Rock(blob, 12, secs * 0.5);
        }
        var sparkles = b.Layer(dc => Sparks(dc, b.Seed(2), R(0, 0, w, h), 14, 4, 9, Lit(b.Q, 0.6), 0.4, 0.95));
        b.Pulse(sparkles, 0.1, 1, 3.7);
    }
}
