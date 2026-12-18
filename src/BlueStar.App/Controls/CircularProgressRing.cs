using System;
using System.Windows;
using System.Windows.Media;

namespace BlueStar.App.Controls;

/// <summary>
/// Lightweight hardware-friendly circular progress ring for compact download and task indicators.
/// </summary>
public sealed class CircularProgressRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(CircularProgressRing),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty =
        DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(CircularProgressRing),
            new FrameworkPropertyMetadata(2.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(nameof(TrackBrush), typeof(Brush), typeof(CircularProgressRing),
            new FrameworkPropertyMetadata(CreateFrozenTrackBrush(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IndicatorBrushProperty =
        DependencyProperty.Register(nameof(IndicatorBrush), typeof(Brush), typeof(CircularProgressRing),
            new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    private static Brush CreateFrozenTrackBrush()
    {
        var b = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
        b.Freeze();
        return b;
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush IndicatorBrush
    {
        get => (Brush)GetValue(IndicatorBrushProperty);
        set => SetValue(IndicatorBrushProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        double size = Math.Min(w, h);
        if (size <= 2) return;

        double thickness = Math.Clamp(StrokeThickness, 1.0, size / 2.5);
        double radius = (size - thickness) / 2.0;
        var center = new Point(w / 2.0, h / 2.0);

        if (TrackBrush != null)
        {
            var trackPen = new Pen(TrackBrush, thickness);
            if (trackPen.CanFreeze) trackPen.Freeze();
            dc.DrawEllipse(null, trackPen, center, radius, radius);
        }

        double pct = Math.Clamp(Value, 0.0, 100.0);
        if (pct <= 0.01 || IndicatorBrush == null) return;

        var indicatorPen = new Pen(IndicatorBrush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        if (indicatorPen.CanFreeze) indicatorPen.Freeze();

        if (pct >= 99.99)
        {
            dc.DrawEllipse(null, indicatorPen, center, radius, radius);
            return;
        }

        double angleRad = (pct / 100.0) * 2.0 * Math.PI;
        double startAngle = -Math.PI / 2.0;
        double endAngle = startAngle + angleRad;

        var startPt = new Point(
            center.X + radius * Math.Cos(startAngle),
            center.Y + radius * Math.Sin(startAngle));
        var endPt = new Point(
            center.X + radius * Math.Cos(endAngle),
            center.Y + radius * Math.Sin(endAngle));

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(startPt, isFilled: false, isClosed: false);
            ctx.ArcTo(endPt, new Size(radius, radius), 0, isLargeArc: angleRad > Math.PI, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, indicatorPen, geometry);
    }
}
