using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using BlueStar.App.Controls.Scenes;

namespace BlueStar.App.Controls;

/// <summary>
/// Themed animated backdrop. Every effect is a few prebuilt, frozen tile drawings (cached per effect + colours) or
/// gradient blobs; motion is only Translate/Rotate/Opacity DoubleAnimations on those layers (no per-frame CPU work).
/// Animations run only while loaded, visible, the host window is not minimized, <see cref="IsAnimated"/> is true and
/// the OS has client-area animations on; otherwise a static frame is shown.
/// </summary>
public sealed class ThemeBackdrop : FrameworkElement
{
    /// <summary>The generic effects (kept for unknown ids) plus one illustrated scene per style.</summary>
    public static readonly string[] EffectIds =
        { "none", "glow", "stars", "scanlines", "grid", "rain", "embers", "snow", "bubbles", "aurora", "noise" };

    /// <summary>Every effect id the control draws: the generic ones and the style scenes.</summary>
    public static IEnumerable<string> AllEffectIds => EffectIds.Concat(SceneCatalog.Ids).Distinct();

    public static new readonly DependencyProperty EffectProperty = Reg("Effect", typeof(string), "none");
    public static readonly DependencyProperty PrimaryProperty = Reg("Primary", typeof(Color), Color.FromRgb(0xA7, 0x8B, 0xFA));
    public static readonly DependencyProperty SecondaryProperty = Reg("Secondary", typeof(Color), Color.FromRgb(0x22, 0xD3, 0xEE));
    /// <summary>Base fill colour under the effect.</summary>
    public static readonly DependencyProperty BackgroundProperty = Reg("Background", typeof(Color), Color.FromRgb(0x0B, 0x0B, 0x0E));
    public static readonly DependencyProperty IsAnimatedProperty = DependencyProperty.Register(
        nameof(IsAnimated), typeof(bool), typeof(ThemeBackdrop),
        new PropertyMetadata(true, (d, _) => ((ThemeBackdrop)d).UpdateRunning()));

    private static DependencyProperty Reg(string name, Type type, object def) =>
        DependencyProperty.Register(name, type, typeof(ThemeBackdrop),
            new PropertyMetadata(def, (d, _) => ((ThemeBackdrop)d).MarkDirty()));

    public new string Effect { get => (string)GetValue(EffectProperty); set => SetValue(EffectProperty, value); }
    public Color Primary { get => (Color)GetValue(PrimaryProperty); set => SetValue(PrimaryProperty, value); }
    public Color Secondary { get => (Color)GetValue(SecondaryProperty); set => SetValue(SecondaryProperty, value); }
    public Color Background { get => (Color)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public bool IsAnimated { get => (bool)GetValue(IsAnimatedProperty); set => SetValue(IsAnimatedProperty, value); }

    /// <summary>True while animation clocks are active.</summary>
    public bool IsRunning { get; private set; }

    private readonly Canvas _root = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly List<(IAnimatable Target, DependencyProperty Prop, AnimationTimeline Anim)> _anims = new();
    private Window? _window;
    private bool _loaded;
    private bool _dirty = true;
    private Size _built;
    private Size _size;
    private readonly List<Rectangle> _fill = new(); // full-size layers, resized in place while the window is being dragged
    private readonly DispatcherTimer _resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public ThemeBackdrop()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        AddVisualChild(_root);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); _built = _size; Rebuild(_size); };
        _throttle.Tick += OnThrottleTick;
        IsVisibleChanged += (_, _) => UpdateRunning();
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _root;

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);

    protected override Size ArrangeOverride(Size finalSize)
    {
        _size = finalSize;
        if (_dirty || _fill.Count == 0)
        {
            _dirty = false;
            _resizeTimer.Stop();
            _built = finalSize;
            Rebuild(finalSize);
        }
        else if (finalSize != _built)
        {
            // Live resize: stretch the full-size layers now, rebuild (and restart the clocks) once it settles.
            foreach (var r in _fill) { r.Width = finalSize.Width; r.Height = finalSize.Height; }
            if (_sceneActive && _built.Width > 0 && _built.Height > 0)
                _root.RenderTransform = new ScaleTransform(finalSize.Width / _built.Width, finalSize.Height / _built.Height);
            _resizeTimer.Stop();
            _resizeTimer.Start();
        }
        _root.Measure(finalSize);
        _root.Arrange(new Rect(finalSize));
        return finalSize;
    }

    // Throttled to ~5 rebuilds a second: a colour drag changes Primary/Secondary/Background every few ms.
    private readonly DispatcherTimer _throttle = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _pendingDirty;

    private void MarkDirty()
    {
        if (_throttle.IsEnabled) { _pendingDirty = true; return; }
        _dirty = true;
        InvalidateArrange();
        _throttle.Start();
    }

    private void OnThrottleTick(object? sender, EventArgs e)
    {
        if (!_pendingDirty) { _throttle.Stop(); return; }
        _pendingDirty = false;
        _dirty = true;
        InvalidateArrange();
    }

    // ---- lifecycle ----

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        DetachWindow();
        _window = Window.GetWindow(this);
        if (_window != null)
        {
            _window.StateChanged += OnWindowStateChanged;
            _window.Activated += OnWindowStateChanged;
            _window.Deactivated += OnWindowStateChanged;
        }
        UpdateRunning();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _resizeTimer.Stop();
        _throttle.Stop();
        _dirty |= _pendingDirty;
        _pendingDirty = false;
        DetachWindow();
        UpdateRunning();
    }

    private void DetachWindow()
    {
        if (_window != null)
        {
            _window.StateChanged -= OnWindowStateChanged;
            _window.Activated -= OnWindowStateChanged;
            _window.Deactivated -= OnWindowStateChanged;
        }
        _window = null;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateRunning();

    private void UpdateRunning()
    {
        bool should = _anims.Count > 0 && IsAnimated && _loaded && IsVisible
            && SystemParameters.ClientAreaAnimation
            // Ambient only: idle while BlueStar is in the background (e.g. a game is running).
            && (_window == null || (_window.WindowState != WindowState.Minimized && _window.IsActive));
        if (should == IsRunning) return;
        IsRunning = should;
        foreach (var (target, prop, anim) in _anims)
            target.BeginAnimation(prop, should ? anim : null);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        MarkDirty(); // the scenes' bitmaps are rasterised at the screen's pixel density
    }

    private void Rebuild(Size s)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        RebuildCore(s);
        // A scene takes tens of milliseconds to draw: while a colour is being dragged, rebuild at most every ~4 build times.
        var ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _throttle.Interval = TimeSpan.FromMilliseconds(Math.Clamp(ms * 4, 200, 1500));
    }

    private void RebuildCore(Size s)
    {
        foreach (var (target, prop, _) in _anims) target.BeginAnimation(prop, null);
        _anims.Clear();
        IsRunning = false;
        _root.Children.Clear();
        _root.RenderTransform = null;
        _sceneActive = false;
        _fill.Clear();
        if (s.Width < 1 || s.Height < 1) return;

        AddFill(new Rectangle { Fill = Solid(Background), Width = s.Width, Height = s.Height });
        var id = Effect?.ToLowerInvariant() ?? "none";
        if (SceneCatalog.TryGet(id, out var scene)) BuildScene(scene, s);
        else BuildEffect(id, s.Width, s.Height, Primary, Secondary);
        UpdateRunning();
    }

    // ---- illustrated scenes ----

    private void BuildScene(Action<SceneBuilder> scene, Size s)
    {
        _root.RenderTransform = null;
        var b = new SceneBuilder(s.Width, s.Height, Background, Primary, Secondary, VisualTreeHelper.GetDpi(this).DpiScaleX);
        scene(b);
        b.Finish();
        foreach (var layer in b.Layers) _root.Children.Add(layer);
        _anims.AddRange(b.Anims);
        _sceneActive = true;
    }

    private bool _sceneActive;

    // ---- effects ----

    private void BuildEffect(string effect, double w, double h, Color p, Color q)
    {
        var rnd = new Random(1337);
        switch (effect)
        {
            case "glow":
            {
                double d = Math.Max(w, h) * 0.95;
                Blob(d, p, 0.22, 0.2 * w, 0.25 * h, rnd, 0.10 * w, 0.08 * h, 34, 41);
                Blob(d, q, 0.15, 0.8 * w, 0.8 * h, rnd, 0.10 * w, 0.08 * h, 29, 37);
                break;
            }
            case "bubbles":
            {
                // A lava lamp: five lumpy blobs of different sizes, staggered so no two sit side by side.
                double m = Math.Max(w, h);
                (double X, double Y, double Size, double Tall, int Tint, double Alpha, double Drift, double Secs)[] lamp =
                {
                    (0.14, 0.78, 0.58, 1.30, 0, 0.17, 0.10, 47), (0.86, 0.30, 0.42, 1.15, 1, 0.16, 0.12, 39),
                    (0.50, 0.18, 0.30, 1.00, 2, 0.13, 0.09, 53), (0.58, 0.92, 0.50, 1.25, 1, 0.15, 0.08, 61),
                    (0.30, 0.34, 0.22, 1.40, 0, 0.12, 0.13, 35),
                };
                foreach (var l in lamp)
                    Lava(m * l.Size, l.Tall, l.Tint == 0 ? p : l.Tint == 1 ? q : Mix(p, q, 0.5), l.Alpha, l.X * w, l.Y * h, l.Drift * h, l.Secs, rnd);
                break;
            }
            case "aurora":
                Aurora(w, h, p, q, rnd);
                break;
            case "stars":
                Tile("stars-far", w, h, 360, 360, 0.9, p, q, StarsTile(360, 360, 70, 0.5, 1.0, 0.25, 0.6, 11, p), t => Loop(t, TranslateTransform.XProperty, 360, 90));
                var near = Tile("stars-near", w, h, 420, 420, 1.0, p, q, StarsTile(420, 420, 28, 1.0, 1.7, 0.45, 0.9, 12, q), t => Loop(t, TranslateTransform.XProperty, 420, 45));
                Pulse(near, 0.55, 1.0, 3.5, rnd);
                break;
            case "scanlines":
            {
                var lines = Tile("scan", w, h, 4, 4, 1.0, p, q, ScanTile(p), null);
                _ = lines;
                double bandH = h * 0.28;
                var band = new Rectangle { Width = w, Height = bandH, Fill = Frozen(Vert(Color.FromArgb(0, p.R, p.G, p.B), A(p, 0.07))) };
                var tt = new TranslateTransform(0, -bandH);
                band.RenderTransform = tt;
                Add(band, 0, 0);
                Anim(tt, TranslateTransform.YProperty, new DoubleAnimation(-bandH, h, Secs(7)) { RepeatBehavior = RepeatBehavior.Forever });
                var flicker = new DoubleAnimationUsingKeyFrames { Duration = Secs(3.1), RepeatBehavior = RepeatBehavior.Forever };
                flicker.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0)));
                flicker.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.90)));
                flicker.KeyFrames.Add(new LinearDoubleKeyFrame(0.82, KeyTime.FromPercent(0.93)));
                flicker.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.96)));
                flicker.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromPercent(0.98)));
                flicker.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)));
                Anim(_root.Children[^2], UIElement.OpacityProperty, flicker);
                break;
            }
            case "grid":
            {
                Tile("grid", w, h, 48, 48, 1.0, p, q, GridTile(p, q), t => Loop(t, TranslateTransform.YProperty, 48, 5));
                var fade = new LinearGradientBrush(A(Background, 0.95), A(Background, 0), new Point(0, 0), new Point(0, 1));
                Add(new Rectangle { Width = w, Height = h * 0.5, Fill = Frozen(fade) }, 0, 0);
                break;
            }
            case "rain":
                Tile("rain-a", w, h, 364, 544, 0.60, p, q, RainTile(26, 14, 34, 16, 21, p), t => Loop(t, TranslateTransform.YProperty, 544, 11));
                Tile("rain-b", w, h, 336, 432, 0.28, p, q, RainTile(24, 14, 27, 16, 22, p), t => Loop(t, TranslateTransform.YProperty, 432, 17));
                break;
            case "embers":
                Tile("embers-a", w, h, 480, 720, 0.95, p, q, SparkTile(480, 720, 26, 1.0, 2.2, 31, p, q, 1.0),
                    t => { Loop(t, TranslateTransform.YProperty, -720, 17); Sway(t, TranslateTransform.XProperty, 24, 6, rnd); });
                Tile("embers-b", w, h, 360, 540, 0.5, p, q, SparkTile(360, 540, 22, 0.6, 1.3, 32, p, q, 0.8),
                    t => { Loop(t, TranslateTransform.YProperty, -540, 28); Sway(t, TranslateTransform.XProperty, 14, 8, rnd); });
                break;
            case "snow":
                Tile("snow-a", w, h, 400, 500, 0.9, p, q, FlakeTile(400, 500, 34, 1.4, 3.0, 41, p),
                    t => { Loop(t, TranslateTransform.YProperty, 500, 24); Sway(t, TranslateTransform.XProperty, 22, 7, rnd); });
                Tile("snow-b", w, h, 320, 400, 0.55, p, q, FlakeTile(320, 400, 40, 0.7, 1.5, 42, p),
                    t => { Loop(t, TranslateTransform.YProperty, 400, 38); Sway(t, TranslateTransform.XProperty, 12, 9, rnd); });
                break;
            case "noise":
                Noise(w, h, rnd);
                break;
        }
    }

    private void Aurora(double w, double h, Color p, Color q, Random rnd)
    {
        (Color c, double top, double angle, double alpha)[] bands =
        {
            (p, 0.10, -6, 0.20), (q, 0.30, -2, 0.16), (Mix(p, q, 0.5), 0.50, 4, 0.14),
        };
        foreach (var (c, top, angle, alpha) in bands)
        {
            double bh = h * 0.34;
            var rot = new RotateTransform(angle);
            var tr = new TranslateTransform();
            var tg = new TransformGroup();
            tg.Children.Add(rot);
            tg.Children.Add(tr);
            var band = new Rectangle
            {
                Width = w * 1.5, Height = bh, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = tg,
                Fill = Frozen(Vert(Color.FromArgb(0, c.R, c.G, c.B), A(c, alpha))),
            };
            Add(band, -0.25 * w, top * h);
            Anim(rot, RotateTransform.AngleProperty, SwayAnim(angle - 3, angle + 3, 14 + rnd.NextDouble() * 6, rnd));
            Anim(tr, TranslateTransform.XProperty, SwayAnim(-0.08 * w, 0.08 * w, 18 + rnd.NextDouble() * 8, rnd));
            Anim(tr, TranslateTransform.YProperty, SwayAnim(-0.03 * h, 0.03 * h, 12 + rnd.NextDouble() * 6, rnd));
            Pulse(band, 0.55, 1.0, 8 + rnd.NextDouble() * 4, rnd);
        }
    }

    private void Noise(double w, double h, Random rnd)
    {
        var brush = new ImageBrush(NoiseBitmap)
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, NoiseSize, NoiseSize), ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill,
        };
        var tt = new TranslateTransform();
        brush.Transform = tt;
        var rect = new Rectangle { Width = w, Height = h, Fill = Cached(brush) };
        RenderOptions.SetBitmapScalingMode(rect, BitmapScalingMode.NearestNeighbor);
        AddFill(rect);
        foreach (var prop in new[] { TranslateTransform.XProperty, TranslateTransform.YProperty })
        {
            var kf = new DoubleAnimationUsingKeyFrames { Duration = Secs(1), RepeatBehavior = RepeatBehavior.Forever };
            for (int i = 0; i < 8; i++)
                kf.KeyFrames.Add(new DiscreteDoubleKeyFrame(rnd.Next(NoiseSize), KeyTime.FromPercent(i / 8.0)));
            Anim(tt, prop, kf);
        }
    }

    // ---- layer helpers ----

    private void AddFill(Rectangle r)
    {
        _fill.Add(r);
        Add(r, 0, 0);
    }

    // Lets the GPU keep the rasterised brush instead of re-rendering its vector content every frame.
    private static T Cached<T>(T brush) where T : Brush
    {
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        RenderOptions.SetCacheInvalidationThresholdMinimum(brush, 0.5);
        RenderOptions.SetCacheInvalidationThresholdMaximum(brush, 2);
        return brush;
    }

    private void Add(FrameworkElement e, double left, double top)
    {
        Canvas.SetLeft(e, left);
        Canvas.SetTop(e, top);
        _root.Children.Add(e);
    }

    private Rectangle Tile(string key, double w, double h, double tw, double th, double opacity, Color p, Color q,
        Drawing drawing, Action<TranslateTransform>? animate)
    {
        _ = (key, p, q);
        var tt = new TranslateTransform();
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, tw, th), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, tw, th), ViewboxUnits = BrushMappingMode.Absolute, Transform = tt,
        };
        var rect = new Rectangle { Width = w, Height = h, Fill = Cached(brush), Opacity = opacity };
        AddFill(rect);
        animate?.Invoke(tt);
        return rect;
    }

    private void Blob(double d, Color c, double alpha, double cx, double cy, Random rnd, double ampX, double ampY, double secX, double secY)
    {
        var brush = new RadialGradientBrush(new GradientStopCollection
        {
            new GradientStop(A(c, alpha), 0), new GradientStop(A(c, alpha * 0.45), 0.45), new GradientStop(A(c, 0), 1),
        });
        var tt = new TranslateTransform();
        Add(new Ellipse { Width = d, Height = d, Fill = Frozen(Cached(brush)), RenderTransform = tt }, cx - d / 2, cy - d / 2);
        Sway(tt, TranslateTransform.XProperty, ampX, secX, rnd);
        Sway(tt, TranslateTransform.YProperty, ampY, secY, rnd);
    }

    // One lava blob = three overlapping soft ellipses (lumpy outline), drifting up and down while it breathes.
    private void Lava(double d, double tall, Color c, double alpha, double cx, double cy, double drift, double secs, Random rnd)
    {
        var group = new Canvas { Width = d, Height = d * tall, IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5, 0.5) };
        (double X, double Y, double W, double H)[] lumps = { (0, 0.05, 1.0, 0.8), (0.18, 0.40, 0.72, 0.6), (-0.06, 0.55, 0.55, 0.45) };
        foreach (var (x, y, wr, hr) in lumps)
        {
            var brush = new RadialGradientBrush(new GradientStopCollection
            {
                new GradientStop(A(c, alpha), 0), new GradientStop(A(c, alpha * 0.6), 0.5), new GradientStop(A(c, 0), 1),
            });
            var e = new Ellipse { Width = d * wr, Height = d * tall * hr, Fill = Frozen(Cached(brush)) };
            Canvas.SetLeft(e, d * x);
            Canvas.SetTop(e, d * tall * y);
            group.Children.Add(e);
        }

        var scale = new ScaleTransform(1, 1);
        var move = new TranslateTransform();
        group.RenderTransform = new TransformGroup { Children = { scale, move } };
        Add(group, cx - d / 2, cy - d * tall / 2);
        Anim(move, TranslateTransform.YProperty, SwayAnim(-drift, drift, secs, rnd));
        Anim(move, TranslateTransform.XProperty, SwayAnim(-0.02 * d, 0.02 * d, secs * 0.7, rnd));
        Anim(scale, ScaleTransform.ScaleXProperty, SwayAnim(0.92, 1.08, secs * 0.45, rnd));
        Anim(scale, ScaleTransform.ScaleYProperty, SwayAnim(0.95, 1.07, secs * 0.6, rnd));
    }

    /// <summary>Slow ambient motion does not need 60 fps; 24 fps keeps the render thread mostly idle.</summary>
    private const int FrameRate = 24;

    private void Anim(IAnimatable target, DependencyProperty prop, AnimationTimeline anim)
    {
        Timeline.SetDesiredFrameRate(anim, FrameRate);
        _anims.Add((target, prop, anim));
    }

    private void Loop(TranslateTransform t, DependencyProperty prop, double to, double secs) =>
        Anim(t, prop, new DoubleAnimation(0, to, Secs(secs)) { RepeatBehavior = RepeatBehavior.Forever });

    private void Sway(TranslateTransform t, DependencyProperty prop, double amp, double secs, Random rnd) =>
        Anim(t, prop, SwayAnim(-amp, amp, secs, rnd));

    private void Pulse(UIElement e, double from, double to, double secs, Random rnd) =>
        Anim(e, UIElement.OpacityProperty, SwayAnim(from, to, secs, rnd));

    private static DoubleAnimation SwayAnim(double from, double to, double secs, Random rnd) => new(from, to, Secs(secs))
    {
        AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
        BeginTime = TimeSpan.FromSeconds(-rnd.NextDouble() * secs * 2),
    };

    private static Duration Secs(double s) => new(TimeSpan.FromSeconds(s));

    // ---- tile drawings (cached, frozen) ----

    private static readonly ConcurrentDictionary<string, Drawing> Cache = new();

    private static Drawing Build(string key, double tw, double th, Action<DrawingContext> draw)
    {
        if (Cache.Count > 96) Cache.Clear();
        return Cache.GetOrAdd(key, _ =>
        {
            var dg = new DrawingGroup();
            using (var dc = dg.Open())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, tw, th)); // fixes the tile bounds
                draw(dc);
            }
            dg.Freeze();
            return dg;
        });
    }

    private static string K(string name, params Color[] c) => name + "|" + string.Join("|", c.Select(x => x.ToString(CultureInfo.InvariantCulture)));

    private static Drawing StarsTile(double tw, double th, int n, double rMin, double rMax, double aMin, double aMax, int seed, Color tint) =>
        Build(K($"stars{tw}{n}{seed}", tint), tw, th, dc =>
        {
            var rnd = new Random(seed);
            for (int i = 0; i < n; i++)
            {
                double r = rMin + rnd.NextDouble() * (rMax - rMin), a = aMin + rnd.NextDouble() * (aMax - aMin);
                var pt = new Point(4 + rnd.NextDouble() * (tw - 8), 4 + rnd.NextDouble() * (th - 8));
                var c = Mix(Colors.White, tint, rnd.NextDouble() < 0.35 ? 0.55 : 0.1);
                if (r > 1.2) dc.DrawEllipse(Frozen(Soft(c, a * 0.35)), null, pt, r * 3, r * 3);
                dc.DrawEllipse(Solid(A(c, a)), null, pt, r, r);
            }
        });

    private static Drawing ScanTile(Color p) => Build(K("scan", p), 4, 4, dc =>
    {
        dc.DrawRectangle(Solid(A(Mix(p, Colors.White, 0.3), 0.07)), null, new Rect(0, 0, 4, 1));
        dc.DrawRectangle(Solid(A(Colors.Black, 0.25)), null, new Rect(0, 2, 4, 1));
    });

    private static Drawing GridTile(Color p, Color q) => Build(K("grid", p, q), 48, 48, dc =>
    {
        var line = Solid(A(p, 0.17));
        dc.DrawRectangle(line, null, new Rect(0, 0, 1, 48));
        dc.DrawRectangle(line, null, new Rect(0, 0, 48, 1));
        dc.DrawEllipse(Solid(A(q, 0.30)), null, new Point(0.5, 0.5), 1.4, 1.4);
    });

    private static readonly string Glyphs =
        string.Concat(Enumerable.Range(0xFF71, 0x2D).Select(i => (char)i)) + "0123456789:=*+<>";

    private static Drawing RainTile(int cols, double colW, int rows, double step, int seed, Color c) =>
        Build(K($"rain{cols}{seed}", c), cols * colW, rows * step, dc =>
        {
            var rnd = new Random(seed);
            var face = new Typeface(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            for (int col = 0; col < cols; col++)
            {
                int head = rnd.Next(rows), len = 6 + rnd.Next(10);
                for (int i = 0; i < len; i++)
                {
                    int row = ((head - i) % rows + rows) % rows;
                    double a = i == 0 ? 0.9 : 0.55 * Math.Pow(1 - i / (double)len, 1.6);
                    var color = i == 0 ? Mix(c, Colors.White, 0.6) : c;
                    var ft = new FormattedText(Glyphs[rnd.Next(Glyphs.Length)].ToString(), CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, face, step * 0.8, Frozen(Solid(A(color, a))), 1.0);
                    dc.DrawText(ft, new Point(col * colW + 1, row * step));
                }
            }
        });

    private static Drawing SparkTile(double tw, double th, int n, double rMin, double rMax, int seed, Color p, Color q, double alpha) =>
        Build(K($"spark{tw}{n}{seed}", p, q), tw, th, dc =>
        {
            var rnd = new Random(seed);
            for (int i = 0; i < n; i++)
            {
                double r = rMin + rnd.NextDouble() * (rMax - rMin), a = alpha * (0.45 + rnd.NextDouble() * 0.5), g = r * 4;
                var pt = new Point(g + rnd.NextDouble() * (tw - 2 * g), g + rnd.NextDouble() * (th - 2 * g));
                var c = Mix(p, q, rnd.NextDouble() * 0.4);
                dc.DrawEllipse(Frozen(Soft(c, a * 0.5)), null, pt, g, g);
                dc.DrawEllipse(Solid(A(Mix(c, Colors.White, 0.5), a)), null, pt, r, r);
            }
        });

    private static Drawing FlakeTile(double tw, double th, int n, double rMin, double rMax, int seed, Color tint) =>
        Build(K($"flake{tw}{n}{seed}", tint), tw, th, dc =>
        {
            var rnd = new Random(seed);
            for (int i = 0; i < n; i++)
            {
                double r = rMin + rnd.NextDouble() * (rMax - rMin), a = 0.3 + rnd.NextDouble() * 0.45;
                var pt = new Point(r + 2 + rnd.NextDouble() * (tw - 2 * r - 4), r + 2 + rnd.NextDouble() * (th - 2 * r - 4));
                var c = Mix(Colors.White, tint, 0.18);
                dc.DrawEllipse(r > 1.8 ? Frozen(Soft(c, a)) : Solid(A(c, a)), null, pt, r, r);
            }
        });

    private const int NoiseSize = 192;

    private static readonly Lazy<BitmapSource> NoiseLazy = new(() =>
    {
        var rnd = new Random(99);
        var px = new byte[NoiseSize * NoiseSize * 4];
        for (int i = 0; i < NoiseSize * NoiseSize; i++)
        {
            int a = rnd.Next(0, 22), g = rnd.Next(2) == 0 ? 255 : 0;
            px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = (byte)(g * a / 255); // premultiplied
            px[i * 4 + 3] = (byte)a;
        }
        var bs = BitmapSource.Create(NoiseSize, NoiseSize, 96, 96, PixelFormats.Pbgra32, null, px, NoiseSize * 4);
        bs.Freeze();
        return bs;
    });

    private static BitmapSource NoiseBitmap => NoiseLazy.Value;

    // ---- colour / brush helpers ----

    private static Color A(Color c, double alpha) => Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), c.R, c.G, c.B);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static SolidColorBrush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    private static RadialGradientBrush Soft(Color c, double alpha) =>
        new(A(c, alpha), A(c, 0));

    private static LinearGradientBrush Vert(Color edge, Color mid) => new(new GradientStopCollection
    {
        new GradientStop(edge, 0), new GradientStop(mid, 0.5), new GradientStop(edge, 1),
    }, 90);
}
