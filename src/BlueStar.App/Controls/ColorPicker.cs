using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BlueStar.App.Services;

namespace BlueStar.App.Controls;

/// <summary>
/// HSV colour picker: saturation/value square, hue slider, hex box, old/new preview. Arrow keys move the
/// focused square or hue slider (Shift = bigger step); Esc closes the popup that hosts it.
/// Template parts: PART_Square, PART_SquareThumb, PART_Hue, PART_HueThumb (positioned in a Canvas) and PART_Hex.
/// </summary>
public sealed class ColorPicker : Control
{
    public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(
        nameof(SelectedColor), typeof(Color), typeof(ColorPicker),
        new FrameworkPropertyMetadata(Colors.White, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, e) => ((ColorPicker)d).OnColorChanged((Color)e.NewValue)));

    /// <summary>The colour the picker started with; shown next to the new one.</summary>
    public static readonly DependencyProperty OriginalColorProperty = DependencyProperty.Register(
        nameof(OriginalColor), typeof(Color), typeof(ColorPicker), new PropertyMetadata(Colors.White));

    /// <summary>The fully saturated colour of the current hue: the square's background.</summary>
    public static readonly DependencyProperty HueColorProperty = DependencyProperty.Register(
        nameof(HueColor), typeof(Color), typeof(ColorPicker), new PropertyMetadata(Colors.Red));

    private const double Step = 0.01, BigStep = 0.1;
    private FrameworkElement? _square, _squareThumb, _hue, _hueThumb;
    private TextBox? _hex;
    private bool _updating;

    static ColorPicker() => DefaultStyleKeyProperty.OverrideMetadata(typeof(ColorPicker), new FrameworkPropertyMetadata(typeof(ColorPicker)));

    public ColorPicker() => Loaded += (_, _) => { OriginalColor = SelectedColor; _square?.Focus(); };

    public Color SelectedColor { get => (Color)GetValue(SelectedColorProperty); set => SetValue(SelectedColorProperty, value); }
    public Color OriginalColor { get => (Color)GetValue(OriginalColorProperty); set => SetValue(OriginalColorProperty, value); }
    public Color HueColor { get => (Color)GetValue(HueColorProperty); private set => SetValue(HueColorProperty, value); }

    /// <summary>Degrees 0..360.</summary>
    public double Hue { get; private set; }
    public double Saturation { get; private set; }
    public double Value { get; private set; }

    public static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d + 6) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return (h, max == 0 ? 0 : d / max, max);
    }

    public static Color FromHsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = (int)(h / 60) switch { 0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x), 3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x) };
        byte B(double n) => (byte)Math.Round((n + m) * 255);
        return Color.FromRgb(B(r), B(g), B(b));
    }

    /// <summary>Applies "#RRGGBB" typed by the user; false (and the box shows the colour again) when invalid.</summary>
    public bool TryApplyHex(string? text)
    {
        if (ColourMath.ParseHex(text) is { } c) { SelectedColor = c; return true; }
        ShowHex();
        return false;
    }

    private void OnColorChanged(Color c)
    {
        if (!_updating)
        {
            var (h, s, v) = ToHsv(c);
            // Greys and black have no hue of their own: keep the one the user was on.
            if (s > 0 && v > 0) Hue = h;
            (Saturation, Value) = (s, v);
        }
        HueColor = FromHsv(Hue, 1, 1);
        ShowHex();
        PlaceThumbs();
    }

    private void SetHsv(double h, double s, double v)
    {
        (Hue, Saturation, Value) = (Math.Clamp(h, 0, 360), Math.Clamp(s, 0, 1), Math.Clamp(v, 0, 1));
        _updating = true;
        try { SelectedColor = FromHsv(Hue, Saturation, Value); }
        finally { _updating = false; }
        // SelectedColor may not have changed (greys, black): the hue and thumbs still follow the drag.
        HueColor = FromHsv(Hue, 1, 1);
        PlaceThumbs();
    }

    private void ShowHex() { if (_hex != null) _hex.Text = ColourMath.ToHex(SelectedColor); }

    private void PlaceThumbs()
    {
        Place(_square, _squareThumb, Saturation, 1 - Value);
        Place(_hue, _hueThumb, Hue / 360, 0.5);
    }

    private static void Place(FrameworkElement? track, FrameworkElement? thumb, double x, double y)
    {
        if (track == null || thumb == null) return;
        Canvas.SetLeft(thumb, x * track.ActualWidth - thumb.Width / 2);
        Canvas.SetTop(thumb, y * track.ActualHeight - thumb.Height / 2);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _square = GetTemplateChild("PART_Square") as FrameworkElement;
        _squareThumb = GetTemplateChild("PART_SquareThumb") as FrameworkElement;
        _hue = GetTemplateChild("PART_Hue") as FrameworkElement;
        _hueThumb = GetTemplateChild("PART_HueThumb") as FrameworkElement;
        _hex = GetTemplateChild("PART_Hex") as TextBox;
        Hook(_square, (x, y) => SetHsv(Hue, x, 1 - y), (dx, dy) => SetHsv(Hue, Saturation + dx, Value - dy));
        Hook(_hue, (x, _) => SetHsv(x * 360, Saturation, Value), (dx, _) => SetHsv(Hue + dx * 360, Saturation, Value));
        if (_hex != null)
        {
            _hex.LostKeyboardFocus += (_, _) => TryApplyHex(_hex.Text);
            _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) { TryApplyHex(_hex.Text); e.Handled = true; } };
        }
        ShowHex();
        PlaceThumbs();
    }

    // drag: pointer position as 0..1 fractions; key: arrow deltas as 0..1 fractions.
    private void Hook(FrameworkElement? track, Action<double, double> drag, Action<double, double> key)
    {
        if (track == null) return;
        void At(MouseEventArgs e)
        {
            var p = e.GetPosition(track);
            drag(Math.Clamp(p.X / Math.Max(1, track.ActualWidth), 0, 1), Math.Clamp(p.Y / Math.Max(1, track.ActualHeight), 0, 1));
        }
        track.Focusable = true;
        track.SizeChanged += (_, _) => PlaceThumbs();
        track.MouseLeftButtonDown += (_, e) => { track.Focus(); track.CaptureMouse(); At(e); e.Handled = true; };
        track.MouseMove += (_, e) => { if (track.IsMouseCaptured) At(e); };
        track.MouseLeftButtonUp += (_, _) => track.ReleaseMouseCapture();
        track.KeyDown += (_, e) =>
        {
            double s = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? BigStep : Step;
            switch (e.Key)
            {
                case Key.Left: key(-s, 0); break;
                case Key.Right: key(s, 0); break;
                case Key.Up: key(0, -s); break;
                case Key.Down: key(0, s); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) { CloseHostPopup(); e.Handled = true; }
    }

    private void CloseHostPopup()
    {
        for (DependencyObject? d = this; d != null; d = LogicalTreeHelper.GetParent(d))
            if (d is Popup p) { p.IsOpen = false; return; }
    }
}
