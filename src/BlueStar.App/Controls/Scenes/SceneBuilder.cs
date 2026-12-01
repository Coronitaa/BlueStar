using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace BlueStar.App.Controls.Scenes;

/// <summary>
/// What a scene draws with. Static art is merged into as few bitmap-cached layers as possible; each moving layer is one
/// bitmap-cached image whose Translate / Rotate / Opacity is animated (the GPU re-composes the cached bitmap, the CPU
/// never redraws it). Layers keep their order: <see cref="Still"/> content stays behind the next animated layer.
/// </summary>
internal sealed class SceneBuilder
{
    public double W { get; }
    public double H { get; }
    public Color Bg { get; }
    public Color P { get; }
    public Color Q { get; }
    public Random Rnd { get; }

    /// <summary>Layers bottom to top.</summary>
    public List<UIElement> Layers { get; } = [];

    public List<(IAnimatable Target, DependencyProperty Prop, AnimationTimeline Anim)> Anims { get; } = [];

    private readonly double _dpi;
    private readonly List<Action<DrawingContext>> _pending = [];
    private readonly Dictionary<UIElement, (TranslateTransform T, RotateTransform R, ScaleTransform S)> _xf = [];

    public SceneBuilder(double w, double h, Color bg, Color p, Color q, double dpi, int seed = 7)
    {
        (W, H, Bg, P, Q, _dpi, Rnd) = (w, h, bg, p, q, Math.Max(1, dpi), new Random(seed));
    }

    /// <summary>The mix of both accents, the colour of things that belong to neither.</summary>
    public Color Mid => K.Mix(P, Q, 0.5);

    /// <summary>A fresh generator for a piece of art: same seed, same drawing, every rebuild.</summary>
    public Random Seed(int s) => new(s);

    // ---- layers ---------------------------------------------------------------------------------------------

    /// <summary>Static art behind everything added later (merged with neighbours into one cached bitmap).</summary>
    public void Still(Action<DrawingContext> draw) => _pending.Add(draw);

    private void Flush()
    {
        if (_pending.Count == 0) return;
        var all = _pending.ToArray();
        _pending.Clear();
        Layers.Add(MakeImage(dc => { foreach (var d in all) d(dc); }, 0, 0, W, H, 1));
    }

    /// <summary>Called by the host when the scene is complete.</summary>
    public void Finish() => Flush();

    /// <summary>
    /// Art is rasterised once, here, into a frozen bitmap: an Image of a vector drawing (even with a BitmapCache) is re-rendered
    /// by WPF while it animates, a bitmap is only re-composed by the GPU.
    /// </summary>
    private BitmapSource Raster(Drawing drawing, double w, double h, double scale)
    {
        var k = _dpi * scale;
        var rtb = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(w * k)), Math.Max(1, (int)Math.Ceiling(h * k)), 96 * k, 96 * k, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) dc.DrawDrawing(drawing);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static DrawingGroup Group(Action<DrawingContext> draw, double w, double h)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // pins the bounds
            draw(dc);
        }
        group.ClipGeometry = new RectangleGeometry(new Rect(0, 0, w, h));
        group.Freeze();
        return group;
    }

    private Image MakeImage(Action<DrawingContext> draw, double x, double y, double w, double h, double scale)
    {
        var img = new Image { Source = Raster(Group(draw, w, h), w, h, scale), Width = w, Height = h, Stretch = Stretch.Fill, IsHitTestVisible = false };
        Canvas.SetLeft(img, x);
        Canvas.SetTop(img, y);
        return img;
    }

    /// <summary>An animated layer at (x, y) of its own size. <paramref name="scale"/> below 1 caches soft art at lower resolution.</summary>
    public Image Layer(Action<DrawingContext> draw, double x = 0, double y = 0, double? w = null, double? h = null, double scale = 1)
    {
        Flush();
        var img = MakeImage(draw, x, y, w ?? W, h ?? H, scale);
        Layers.Add(img);
        return img;
    }

    /// <summary>
    /// A layer that loops: one pre-rasterised tile, tiled by the GPU over the window plus one tile, scrolling endlessly by
    /// <paramref name="vx"/>/<paramref name="vy"/> tiles (-1, 0 or 1). The tile art must wrap at its edges.
    /// </summary>
    public FrameworkElement Loop(Action<DrawingContext, double, double> drawTile, double tileW, double tileH, int vx, int vy, double secs,
        double scale = 1, int fps = 24, double opacity = 1, double? height = null, double top = 0)
    {
        Flush();
        var tile = Raster(Group(dc => drawTile(dc, tileW, tileH), tileW, tileH), tileW, tileH, scale);
        var cols = (int)Math.Ceiling(W / tileW) + (vx == 0 ? 0 : 1);
        var rows = (int)Math.Ceiling((height ?? H) / tileH) + (vy == 0 ? 0 : 1);
        var lw = cols * tileW;
        var lh = height ?? rows * tileH;
        UIElement layer;
        // When only a few tiles cover the viewport (e.g. Matrix strips or wide rain tiles), direct Image quads avoid ImageBrush tiling overhead.
        if (cols * rows <= 6 && height == null)
        {
            var canvas = new Canvas { Width = lw, Height = lh, Opacity = opacity, IsHitTestVisible = false };
            for (var r = 0; r < rows; r++)
                for (var c = 0; c < cols; c++)
                {
                    var img = new Image { Source = tile, Width = tileW, Height = tileH, Stretch = Stretch.Fill, IsHitTestVisible = false };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.LowQuality);
                    Canvas.SetLeft(img, c * tileW);
                    Canvas.SetTop(img, r * tileH);
                    canvas.Children.Add(img);
                }
            layer = canvas;
        }
        else
        {
            var brush = new ImageBrush(tile)
            {
                TileMode = TileMode.Tile, Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, tileW, tileH)
            };
            RenderOptions.SetCachingHint(brush, CachingHint.Cache);
            brush.Freeze();
            var rect = new System.Windows.Shapes.Rectangle { Width = lw, Height = lh, Fill = brush, Opacity = opacity, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(rect, BitmapScalingMode.LowQuality);
            layer = rect;
        }
        Canvas.SetLeft(layer, vx > 0 ? -tileW : 0);
        Canvas.SetTop(layer, (vy > 0 ? -tileH : 0) + top);
        Layers.Add(layer);
        var t = Xf(layer).T;
        if (vx != 0) Anim(t, TranslateTransform.XProperty, new DoubleAnimation(0, vx * tileW, Secs(secs)) { RepeatBehavior = RepeatBehavior.Forever }, fps);
        if (vy != 0) Anim(t, TranslateTransform.YProperty, new DoubleAnimation(0, vy * tileH, Secs(secs)) { RepeatBehavior = RepeatBehavior.Forever }, fps);
        return (FrameworkElement)layer;
    }

    // ---- motion ---------------------------------------------------------------------------------------------

    private (TranslateTransform T, RotateTransform R, ScaleTransform S) Xf(UIElement e)
    {
        if (_xf.TryGetValue(e, out var x)) return x;
        x = (new TranslateTransform(), new RotateTransform(), new ScaleTransform());
        var g = new TransformGroup();
        g.Children.Add(x.S);
        g.Children.Add(x.R);
        g.Children.Add(x.T);
        e.RenderTransform = g;
        e.RenderTransformOrigin = new Point(0.5, 0.5);
        _xf[e] = x;
        return x;
    }

    /// <summary>Rotation pivot in layer pixels (default: the layer's centre).</summary>
    public void Pivot(UIElement e, double x, double y)
    {
        Xf(e);
        e.RenderTransformOrigin = new Point(0, 0);
        var (_, r, s) = _xf[e];
        r.CenterX = s.CenterX = x;
        r.CenterY = s.CenterY = y;
    }

    /// <summary>A fixed rotation about (px, py) in layer pixels (a streak that moves along a slope).</summary>
    public void Tilt(UIElement e, double deg, double px, double py)
    {
        Pivot(e, px, py);
        _xf[e].R.Angle = deg;
    }

    public static Duration Secs(double s) => new(TimeSpan.FromSeconds(s));

    public void Anim(IAnimatable target, DependencyProperty prop, AnimationTimeline anim, int fps = 20)
    {
        Timeline.SetDesiredFrameRate(anim, fps);
        Anims.Add((target, prop, anim));
    }

    private DoubleAnimation Ease(double from, double to, double secs) => new(from, to, Secs(secs))
    {
        AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        BeginTime = TimeSpan.FromSeconds(-Rnd.NextDouble() * secs * 2)
    };

    /// <summary>Slow back-and-forth drift in pixels.</summary>
    public void Sway(UIElement e, double ax, double ay, double secs, int fps = 20)
    {
        var t = Xf(e).T;
        if (ax != 0) Anim(t, TranslateTransform.XProperty, Ease(-ax, ax, secs), fps);
        if (ay != 0) Anim(t, TranslateTransform.YProperty, Ease(-ay, ay, secs * 1.17), fps);
    }

    /// <summary>Opacity breathing between two values.</summary>
    public void Pulse(UIElement e, double from, double to, double secs, int fps = 12) =>
        Anim(e, UIElement.OpacityProperty, Ease(from, to, secs), fps);

    /// <summary>Rocking of ±<paramref name="deg"/> around the pivot.</summary>
    public void Rock(UIElement e, double deg, double secs, int fps = 20) =>
        Anim(Xf(e).R, RotateTransform.AngleProperty, Ease(-deg, deg, secs), fps);

    /// <summary>Endless rotation.</summary>
    public void Spin(UIElement e, double secs, bool clockwise = true, int fps = 20) =>
        Anim(Xf(e).R, RotateTransform.AngleProperty,
            new DoubleAnimation(0, clockwise ? 360 : -360, Secs(secs)) { RepeatBehavior = RepeatBehavior.Forever }, fps);

    /// <summary>Breathing size (scale around the pivot).</summary>
    public void Breathe(UIElement e, double from, double to, double secs, int fps = 15)
    {
        var s = Xf(e).S;
        Anim(s, ScaleTransform.ScaleXProperty, Ease(from, to, secs), fps);
        Anim(s, ScaleTransform.ScaleYProperty, Ease(from, to, secs * 1.2), fps);
    }

    /// <summary>One slow pass of the layer across the window (light sweeps): from -dx to +dx over <paramref name="secs"/>, resting offscreen between passes.</summary>
    public void Sweep(UIElement e, double from, double to, double secs, double restSecs, bool vertical = false, int fps = 24)
    {
        var anim = new DoubleAnimationUsingKeyFrames { Duration = Secs(secs + restSecs), RepeatBehavior = RepeatBehavior.Forever };
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromPercent(0)));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(to, KeyTime.FromPercent(secs / (secs + restSecs))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(to, KeyTime.FromPercent(1)));
        Anim(Xf(e).T, vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty, anim, fps);
    }

    /// <summary>Opacity keyframes: (percent of the period, opacity) pairs.</summary>
    public void Keys(UIElement e, double secs, params (double At, double Opacity)[] keys) => KeysAt(e, secs, Rnd.NextDouble() * secs, 24, keys);

    /// <summary>As <see cref="Keys"/> with an explicit phase (seconds into the period), so several layers can flash together.</summary>
    public void KeysAt(UIElement e, double secs, double phase, int fps, params (double At, double Opacity)[] keys)
    {
        var anim = new DoubleAnimationUsingKeyFrames { Duration = Secs(secs), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-phase) };
        foreach (var (at, o) in keys) anim.KeyFrames.Add(new LinearDoubleKeyFrame(o, KeyTime.FromPercent(at)));
        e.Opacity = keys[0].Opacity;
        Anim(e, UIElement.OpacityProperty, anim, fps);
    }

    /// <summary>A neon tube that stutters now and then.</summary>
    public void Flicker(UIElement e, double secs) =>
        Keys(e, secs, (0, 1), (0.60, 1), (0.62, 0.35), (0.64, 1), (0.66, 0.5), (0.68, 1), (0.9, 1), (0.92, 0.7), (0.94, 1), (1, 1));

    /// <summary>Mostly dark; a burst of flashes once per period (lightning).</summary>
    public void Flash(UIElement e, double secs, double phase = -1, int fps = 24)
    {
        e.Opacity = 0; // the still frame (animations off, minimised) never shows a bolt
        KeysAt(e, secs, phase < 0 ? Rnd.NextDouble() * secs : phase, fps, (0, 0), (0.70, 0), (0.705, 1), (0.72, 0.15), (0.735, 0.85), (0.77, 0), (1, 0));
    }

    /// <summary>The element starts invisible and is shown on a repeating pulse (shooting stars).</summary>
    public void Passing(UIElement e, double secs, double fromX, double toX, double fromY, double toY, double portion = 0.08)
    {
        var t = Xf(e).T;
        e.Opacity = 0;
        var o = new DoubleAnimationUsingKeyFrames { Duration = Secs(secs), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-Rnd.NextDouble() * secs) };
        o.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        o.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(portion * 0.2)));
        o.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(portion)));
        o.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        var begin = o.BeginTime;
        Anim(e, UIElement.OpacityProperty, o, 24);
        foreach (var (prop, a, b) in new[] { (TranslateTransform.XProperty, fromX, toX), (TranslateTransform.YProperty, fromY, toY) })
        {
            var m = new DoubleAnimationUsingKeyFrames { Duration = Secs(secs), RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin };
            m.KeyFrames.Add(new LinearDoubleKeyFrame(a, KeyTime.FromPercent(0)));
            m.KeyFrames.Add(new LinearDoubleKeyFrame(b, KeyTime.FromPercent(portion)));
            m.KeyFrames.Add(new LinearDoubleKeyFrame(b, KeyTime.FromPercent(1)));
            Anim(t, prop, m, 24);
        }
    }
}
