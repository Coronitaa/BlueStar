using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BlueStar.App.Helpers;

namespace BlueStar.App.Controls;

/// <summary>
/// Light entrance motion (fade plus a few pixels of slide, opacity/transform only).
/// <c>Reveal.Enabled</c> plays it when the element loads, staggered across a burst of items and capped so a
/// big grid never animates hundreds of cards; <c>Reveal.OnShow</c> plays it each time the element becomes visible
/// (tab panels). Does nothing when motion is off (<see cref="MotionPolicy.IsEnabled"/>).
/// </summary>
public static class Reveal
{
    private const int BurstGapMs = 120;     // Loaded events closer than this belong to one burst
    private const int MaxStaggerSteps = 8;  // delay stops growing after this many items
    private const int MaxAnimatedPerBurst = 14;
    private const double SlideOffset = 8;

    private static int _burstIndex;
    private static long _lastLoadedTick;

    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(Reveal), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    public static readonly DependencyProperty OnShowProperty = DependencyProperty.RegisterAttached(
        "OnShow", typeof(bool), typeof(Reveal), new PropertyMetadata(false, OnOnShowChanged));

    public static bool GetOnShow(DependencyObject d) => (bool)d.GetValue(OnShowProperty);

    public static void SetOnShow(DependencyObject d, bool value) => d.SetValue(OnShowProperty, value);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        fe.Loaded -= OnLoaded;
        if ((bool)e.NewValue) fe.Loaded += OnLoaded;
    }

    private static void OnOnShowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el) return;
        el.IsVisibleChanged -= OnIsVisibleChanged;
        if ((bool)e.NewValue) el.IsVisibleChanged += OnIsVisibleChanged;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not UIElement el || !MotionPolicy.IsEnabled) return;

        var now = Environment.TickCount64;
        if (now - _lastLoadedTick > BurstGapMs) _burstIndex = 0;
        _lastLoadedTick = now;

        var index = _burstIndex++;
        if (index >= MaxAnimatedPerBurst) return;

        var delay = TimeSpan.FromTicks(MotionPolicy.Stagger.Ticks * Math.Min(index, MaxStaggerSteps));
        Play(el, delay, MotionPolicy.Normal);
    }

    private static void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement { IsLoaded: true } el && e.NewValue is true && MotionPolicy.IsEnabled)
            Play(el, TimeSpan.Zero, MotionPolicy.Fast);
    }

    private static void Play(UIElement el, TimeSpan delay, TimeSpan duration)
    {
        if (!el.IsVisible) return;

        var ease = MotionPolicy.EaseOut;
        var end = delay + duration;
        var story = new Storyboard();

        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > TimeSpan.Zero) fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(delay)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(el.Opacity, KeyTime.FromTimeSpan(end)) { EasingFunction = ease });
        Storyboard.SetTarget(fade, el);
        Storyboard.SetTargetProperty(fade, new PropertyPath(UIElement.OpacityProperty));
        story.Children.Add(fade);

        // Slide only on a transform we can own (none yet) or a translate that is already there (cards lift on hover).
        if (el.RenderTransform is not TranslateTransform)
        {
            if (el.RenderTransform is { } t && !ReferenceEquals(t, Transform.Identity)) { story.Begin(); return; }
            el.RenderTransform = new TranslateTransform();
        }

        var slide = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        slide.KeyFrames.Add(new DiscreteDoubleKeyFrame(SlideOffset, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > TimeSpan.Zero) slide.KeyFrames.Add(new LinearDoubleKeyFrame(SlideOffset, KeyTime.FromTimeSpan(delay)));
        slide.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(end)) { EasingFunction = ease });
        Storyboard.SetTarget(slide, el);
        Storyboard.SetTargetProperty(slide, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));
        story.Children.Add(slide);

        story.Begin();
    }
}
