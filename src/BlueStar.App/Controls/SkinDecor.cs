using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using BlueStar.App.Services;

namespace BlueStar.App.Controls;

/// <summary>
/// Opt-in card ornaments (<c>SkinDecor.Enabled</c>, set by the SkinnedCard style): while the active skin has ornaments, one
/// adorner per panel draws the double/dashed/glow lines, hard shadow, corner ticks and header accent with frozen pens - no
/// effects, no per-frame work. Under the plain classic skin no adorner exists at all. Hooks live from Loaded to Unloaded.
/// </summary>
public static class SkinDecor
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SkinDecor), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    /// <summary>Opt-out, inherited: no adorner for cards inside modal overlays / popups (their adorners outlive the collapsed modal).</summary>
    public static readonly DependencyProperty SuppressProperty = DependencyProperty.RegisterAttached(
        "Suppress", typeof(bool), typeof(SkinDecor),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, OnSuppressChanged));

    public static bool GetSuppress(DependencyObject d) => (bool)d.GetValue(SuppressProperty);
    public static void SetSuppress(DependencyObject d, bool value) => d.SetValue(SuppressProperty, value);

    private static void OnSuppressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Border b && Hooks.TryGetValue(b, out var hook)) hook.Refresh();
    }

    private static readonly ConditionalWeakTable<Border, Hook> Hooks = new();

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border) return;
        if ((bool)e.NewValue)
        {
            if (Hooks.TryGetValue(border, out _)) return;
            var hook = new Hook(border);
            Hooks.Add(border, hook);
            hook.Attach();
        }
        else if (Hooks.TryGetValue(border, out var old))
        {
            old.Detach();
            Hooks.Remove(border);
        }
    }

    /// <summary>Number of live adorners (tests check nothing leaks).</summary>
    public static int LiveAdorners => Volatile.Read(ref _live);
    private static int _live;

    private sealed class Hook(Border border)
    {
        private SkinAdorner? _adorner;
        private bool _subscribed;

        public void Attach()
        {
            border.Loaded += OnLoaded;
            border.Unloaded += OnUnloaded;
            border.IsVisibleChanged += OnVisible;
            if (border.IsLoaded) OnLoaded(border, new RoutedEventArgs());
        }

        public void Detach()
        {
            border.Loaded -= OnLoaded;
            border.Unloaded -= OnUnloaded;
            border.IsVisibleChanged -= OnVisible;
            Release();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!_subscribed)
            {
                SkinState.Current.PropertyChanged += OnState;
                _subscribed = true;
            }
            Sync();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e) => Release();

        private void OnVisible(object sender, DependencyPropertyChangedEventArgs e) => Refresh();

        public void Refresh() { if (_subscribed) Sync(); }

        private void Release()
        {
            if (_subscribed)
            {
                SkinState.Current.PropertyChanged -= OnState;
                _subscribed = false;
            }
            Remove();
        }

        private void OnState(object? sender, PropertyChangedEventArgs e) => Sync();

        private void Sync()
        {
            if (SkinState.Current.Kit is null || GetSuppress(border) || !border.IsVisible) { Remove(); return; }
            if (_adorner is null && AdornerLayer.GetAdornerLayer(border) is { } layer)
            {
                _adorner = new SkinAdorner(border);
                layer.Add(_adorner);
                Interlocked.Increment(ref _live);
            }
            _adorner?.InvalidateVisual();
        }

        private void Remove()
        {
            if (_adorner is null) return;
            AdornerLayer.GetAdornerLayer(border)?.Remove(_adorner);
            _adorner = null;
            Interlocked.Decrement(ref _live);
        }
    }

    private sealed class SkinAdorner : Adorner
    {
        private const double Tick = 8;
        private readonly Border _border;

        public SkinAdorner(Border border) : base(border)
        {
            _border = border;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var state = SkinState.Current;
            if (state.Kit is not { } k) return;
            var skin = state.Skin;
            double w = _border.ActualWidth, h = _border.ActualHeight;
            if (w < 24 || h < 24) return;
            var r = _border.CornerRadius.TopLeft;
            var full = new Rect(0, 0, w, h);

            if (skin.Shadow == CardShadow.Hard)
            {
                dc.DrawRectangle(k.Hard, null, new Rect(2, h - 3, w - 2, 3));
                dc.DrawRectangle(k.Hard, null, new Rect(w - 3, 2, 3, h - 5));
            }
            var rings = skin.Border is CardBorder.Glow or CardBorder.Neon || skin.Shadow == CardShadow.Glow;
            if (rings)
            {
                dc.DrawRoundedRectangle(null, k.Glow1, Inflate(full, 1.5), r + 1.5, r + 1.5);
                if (skin.Border == CardBorder.Glow || skin.Shadow == CardShadow.Glow)
                    dc.DrawRoundedRectangle(null, k.Glow2, Inflate(full, 3.5), r + 3.5, r + 3.5);
            }
            if (skin.Border is CardBorder.Double or CardBorder.Dashed)
            {
                var inner = Inflate(full, -3.5);
                var ri = Math.Max(0, r - 3);
                dc.DrawRoundedRectangle(null, skin.Border == CardBorder.Double ? k.Inner : k.Dash, inner, ri, ri);
            }
            DrawHeader(dc, skin.Header, k, w, h, r);
            if (skin.Corner == CardCorner.Ticks) DrawTicks(dc, k.Tick, w, h);
            k.Motif?.Invoke(dc, w, h, r, k.Palette);
        }

        private static Rect Inflate(Rect rect, double by) => new(rect.X - by, rect.Y - by, rect.Width + 2 * by, rect.Height + 2 * by);

        private static void DrawHeader(DrawingContext dc, CardHeader header, SkinKit k, double w, double h, double r)
        {
            var inset = r; // the bar spans the straight part of the edge, never the rounded corner
            switch (header)
            {
                case CardHeader.TopBar: dc.DrawRectangle(k.Bar, null, new Rect(inset, 0, w - 2 * inset, 2)); break;
                case CardHeader.LeftBar: dc.DrawRectangle(k.Bar, null, new Rect(0, inset, 2, h - 2 * inset)); break;
                case CardHeader.Underline: dc.DrawRectangle(k.Bar, null, new Rect(inset, h - 2, w - 2 * inset, 2)); break;
            }
        }

        private static void DrawTicks(DrawingContext dc, Pen pen, double w, double h)
        {
            const double o = 1;
            foreach (var (x, y, dx, dy) in new[] { (o, o, 1, 1), (w - o, o, -1, 1), (o, h - o, 1, -1), (w - o, h - o, -1, -1) })
            {
                dc.DrawLine(pen, new Point(x, y), new Point(x + dx * Tick, y));
                dc.DrawLine(pen, new Point(x, y), new Point(x, y + dy * Tick));
            }
        }
    }
}

/// <summary>One window-wide, hit-test-free layer that tiles the skin's texture over the app. Nothing is drawn for no texture.</summary>
public sealed class SkinTextureOverlay : FrameworkElement
{
    public SkinTextureOverlay()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => { SkinState.Current.PropertyChanged += OnState; InvalidateVisual(); };
        Unloaded += (_, _) => SkinState.Current.PropertyChanged -= OnState;
    }

    private void OnState(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        if (SkinState.Current.TextureBrush is { } brush) dc.DrawRectangle(brush, null, new Rect(0, 0, ActualWidth, ActualHeight));
    }
}
