using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BlueStar.App.Helpers;
using BlueStar.App.ViewModels;

namespace BlueStar.App.Views;

public partial class BigPictureWindow : Window
{
    public static readonly DependencyProperty AdaptiveAccentColorValueProperty =
        DependencyProperty.Register(nameof(AdaptiveAccentColorValue), typeof(Color), typeof(BigPictureWindow),
            new PropertyMetadata(Color.FromRgb(0x1B, 0x90, 0xFF)));

    public static readonly DependencyProperty AdaptiveOnAccentColorValueProperty =
        DependencyProperty.Register(nameof(AdaptiveOnAccentColorValue), typeof(Color), typeof(BigPictureWindow),
            new PropertyMetadata(Color.FromRgb(0x09, 0x09, 0x0B)));

    public static readonly DependencyProperty AdaptiveWashColorValueProperty =
        DependencyProperty.Register(nameof(AdaptiveWashColorValue), typeof(Color), typeof(BigPictureWindow),
            new PropertyMetadata(Color.FromArgb(0x52, 0x1B, 0x90, 0xFF)));

    public static readonly DependencyProperty AdaptiveWashMidColorValueProperty =
        DependencyProperty.Register(nameof(AdaptiveWashMidColorValue), typeof(Color), typeof(BigPictureWindow),
            new PropertyMetadata(Color.FromArgb(0x22, 0x1B, 0x90, 0xFF)));

    public static readonly DependencyProperty AnimatedVerticalOffsetProperty =
        DependencyProperty.RegisterAttached("AnimatedVerticalOffset", typeof(double), typeof(BigPictureWindow),
            new PropertyMetadata(0.0, OnAnimatedVerticalOffsetChanged));

    public static readonly DependencyProperty AnimatedHorizontalOffsetProperty =
        DependencyProperty.RegisterAttached("AnimatedHorizontalOffset", typeof(double), typeof(BigPictureWindow),
            new PropertyMetadata(0.0, OnAnimatedHorizontalOffsetChanged));

    private static void OnAnimatedVerticalOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScrollViewer sv)
            sv.ScrollToVerticalOffset((double)e.NewValue);
    }

    private static void OnAnimatedHorizontalOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScrollViewer sv)
            sv.ScrollToHorizontalOffset((double)e.NewValue);
    }

    public Color AdaptiveAccentColorValue
    {
        get => (Color)GetValue(AdaptiveAccentColorValueProperty);
        set => SetValue(AdaptiveAccentColorValueProperty, value);
    }

    public Color AdaptiveOnAccentColorValue
    {
        get => (Color)GetValue(AdaptiveOnAccentColorValueProperty);
        set => SetValue(AdaptiveOnAccentColorValueProperty, value);
    }

    public Color AdaptiveWashColorValue
    {
        get => (Color)GetValue(AdaptiveWashColorValueProperty);
        set => SetValue(AdaptiveWashColorValueProperty, value);
    }

    public Color AdaptiveWashMidColorValue
    {
        get => (Color)GetValue(AdaptiveWashMidColorValueProperty);
        set => SetValue(AdaptiveWashMidColorValueProperty, value);
    }

    private readonly BigPictureViewModel _vm;
    private readonly System.Windows.Threading.DispatcherTimer _popularAutoScrollTimer;
    private readonly System.Windows.Threading.DispatcherTimer _popularResumeTimer;
    private readonly System.Windows.Threading.DispatcherTimer _shutdownHoldTimer;
    private long _lastShutdownTickMs;
    private bool _isPopularHovered;
    private bool _isPopularInteractionPause;
    private bool _isPopularFocusPaused;
    private bool _suppressExploreFocusPause;
    private bool _isPopularInViewport;
    private long _lastNavKeyTickMs;
    private Point _lastMousePt = new(-100, -100);
    private bool _hasInitialMousePt;
    private bool _isClosingAnimated;

    public BigPictureWindow(BigPictureViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        BindAdaptiveResources();

        _popularAutoScrollTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(25)
        };
        _popularAutoScrollTimer.Tick += OnPopularAutoScrollTick;

        _popularResumeTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(1600)
        };
        _popularResumeTimer.Tick += (_, _) =>
        {
            _popularResumeTimer.Stop();
            _isPopularInteractionPause = false;
            EvaluatePopularAutoScroll();
        };

        _shutdownHoldTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _shutdownHoldTimer.Tick += OnShutdownHoldTick;

        vm.OnExitRequested = RequestAnimatedClose;
        vm.OnScrollToSectionRequested = ScrollToSection;
        vm.OnScrollItemIntoViewRequested = ScrollItemIntoView;
        vm.OnScrollPopularCarouselRequested = idx => ScrollHorizontalContainerToIndex(PopularNewListBox, idx);
        vm.PropertyChanged += OnViewModelPropertyChanged;

        StateChanged += (_, _) => EvaluatePopularAutoScroll();
        SizeChanged += (_, _) => UpdatePopularViewportState();
        IsVisibleChanged += (_, _) => EvaluatePopularAutoScroll();
        Activated += (_, _) => _vm.IsWindowActive = true;
        Deactivated += (_, _) =>
        {
            _vm.IsWindowActive = false;
            _vm.SetShutdownHoldActive(false);
        };

        Loaded += async (_, _) =>
        {
            ApplyAdaptiveColors(immediate: true);
            AnimateWindowEntrance();
            await vm.InitializeAsync().ConfigureAwait(true);
            UpdatePopularViewportState();
        };
        Closed += (_, _) =>
        {
            _popularAutoScrollTimer.Stop();
            _popularResumeTimer.Stop();
            _shutdownHoldTimer.Stop();
            vm.OnScrollToSectionRequested = null;
            vm.OnScrollItemIntoViewRequested = null;
            vm.OnScrollPopularCarouselRequested = null;
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            vm.Dispose();
        };
    }

    private void AnimateWindowEntrance()
    {
        if (!_vm.BackdropAnimated || !MotionPolicy.IsEnabled)
        {
            RootShellGrid.Opacity = 1.0;
            RootScale.ScaleX = 1.0;
            RootScale.ScaleY = 1.0;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(220);
        RootShellGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.965, 1.0, dur) { EasingFunction = ease });
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.965, 1.0, dur) { EasingFunction = ease });
    }

    private void RequestAnimatedClose()
    {
        if (_isClosingAnimated) return;
        _isClosingAnimated = true;

        if (!_vm.BackdropAnimated || !MotionPolicy.IsEnabled || !IsVisible)
        {
            Close();
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var dur = TimeSpan.FromMilliseconds(160);
        var opAnim = new DoubleAnimation(1.0, 0.0, dur) { EasingFunction = ease };
        opAnim.Completed += (_, _) =>
        {
            try { Close(); } catch { }
        };
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 0.97, dur) { EasingFunction = ease });
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 0.97, dur) { EasingFunction = ease });
        RootShellGrid.BeginAnimation(OpacityProperty, opAnim);
    }

    private void BindAdaptiveResources()
    {
        var accentBrush = new SolidColorBrush();
        BindingOperations.SetBinding(accentBrush, SolidColorBrush.ColorProperty,
            new Binding(nameof(AdaptiveAccentColorValue)) { Source = this });
        Resources["BpAdaptiveAccentBrush"] = accentBrush;

        var onAccentBrush = new SolidColorBrush();
        BindingOperations.SetBinding(onAccentBrush, SolidColorBrush.ColorProperty,
            new Binding(nameof(AdaptiveOnAccentColorValue)) { Source = this });
        Resources["BpAdaptiveOnAccentBrush"] = onAccentBrush;

        var glowStop0 = new GradientStop { Offset = 0.0 };
        BindingOperations.SetBinding(glowStop0, GradientStop.ColorProperty,
            new Binding(nameof(AdaptiveWashColorValue)) { Source = this });

        var glowStop1 = new GradientStop { Offset = 0.45 };
        BindingOperations.SetBinding(glowStop1, GradientStop.ColorProperty,
            new Binding(nameof(AdaptiveWashMidColorValue)) { Source = this });

        AdaptiveWashOverlay.Background = new RadialGradientBrush(
            new GradientStopCollection
            {
                glowStop0,
                glowStop1,
                new GradientStop(Color.FromArgb(0, 0x07, 0x09, 0x0E), 0.85)
            })
        {
            Center = new Point(0.74, 0.08),
            GradientOrigin = new Point(0.74, 0.08),
            RadiusX = 0.88,
            RadiusY = 0.58
        };
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BigPictureViewModel.AdaptiveWashColor)
            or nameof(BigPictureViewModel.AdaptiveAccentColor)
            or nameof(BigPictureViewModel.AdaptiveOnAccentColor))
        {
            if (!Dispatcher.CheckAccess())
                Dispatcher.BeginInvoke(() => ApplyAdaptiveColors(immediate: false));
            else
                ApplyAdaptiveColors(immediate: false);
        }
        else if (e.PropertyName == nameof(BigPictureViewModel.ActiveHeroArtworkUrl))
        {
            if (!Dispatcher.CheckAccess())
                Dispatcher.BeginInvoke(AnimateHeroBackdropFade);
            else
                AnimateHeroBackdropFade();
        }
        else if (e.PropertyName == nameof(BigPictureViewModel.ActiveOverlay))
        {
            if (!Dispatcher.CheckAccess())
                Dispatcher.BeginInvoke(() =>
                {
                    AnimateActiveOverlayEntrance();
                    EvaluatePopularAutoScroll();
                });
            else
            {
                AnimateActiveOverlayEntrance();
                EvaluatePopularAutoScroll();
            }
        }
        else if (e.PropertyName is nameof(BigPictureViewModel.ActiveFocusZone) or nameof(BigPictureViewModel.HasPopularNewItems))
        {
            if (!Dispatcher.CheckAccess())
                Dispatcher.BeginInvoke(() =>
                {
                    if (_vm.ActiveFocusZone != "PopularNew")
                    {
                        _isPopularFocusPaused = false;
                        if (!_isPopularHovered) _isPopularInteractionPause = false;
                    }
                    UpdatePopularViewportState();
                });
            else
            {
                if (_vm.ActiveFocusZone != "PopularNew")
                {
                    _isPopularFocusPaused = false;
                    if (!_isPopularHovered) _isPopularInteractionPause = false;
                }
                UpdatePopularViewportState();
            }
        }
        else if (e.PropertyName is nameof(BigPictureViewModel.IsShutdownHoldActive) or nameof(BigPictureViewModel.IsShutdownConfirmOpen))
        {
            if (!Dispatcher.CheckAccess())
                Dispatcher.BeginInvoke(UpdateShutdownHoldTimer);
            else
                UpdateShutdownHoldTimer();
        }
        else if (e.PropertyName == nameof(BigPictureViewModel.IsActivityDropdownOpen) && _vm.IsActivityDropdownOpen)
        {
            if (!Dispatcher.CheckAccess())
                Dispatcher.BeginInvoke(() => AnimateElementPop(ActivityPopoverBorder, ActivityPopoverTranslate, fromY: -12));
            else
                AnimateElementPop(ActivityPopoverBorder, ActivityPopoverTranslate, fromY: -12);
        }
    }

    private void AnimateActiveOverlayEntrance()
    {
        if (_vm.IsInstanceDrawerOpen)
        {
            double fromX = _vm.UsesRightDrawer ? 48 : 0;
            double fromY = _vm.UsesRightDrawer ? 0 : (_vm.UsesBottomSheet ? 36 : 14);
            AnimateElementPop(InstanceDrawerBorder, InstanceDrawerTranslate, fromX: fromX, fromY: fromY);
        }
        else if (_vm.IsExploreFilterDrawerOpen)
        {
            double fromX = _vm.UsesRightDrawer ? 48 : 0;
            double fromY = _vm.UsesRightDrawer ? 0 : (_vm.UsesBottomSheet ? 36 : 14);
            AnimateElementPop(ExploreFilterDrawerBorder, ExploreFilterDrawerTranslate, fromX: fromX, fromY: fromY);
        }
        else if (_vm.IsCatalogSheetOpen)
        {
            AnimateElementPop(CatalogSheetBorder, CatalogSheetTranslate, fromY: 16);
        }
        else if (_vm.IsVirtualKeyboardOpen)
        {
            AnimateElementPop(OskBorder, OskTranslate, fromY: 28);
        }
        else if (_vm.IsPowerMenuOpen)
        {
            AnimateElementPop(PowerMenuBorder, PowerMenuTranslate, fromY: 16);
        }
    }

    private void AnimateElementPop(UIElement target, TranslateTransform? translate, double fromX = 0, double fromY = 0)
    {
        if (!_vm.BackdropAnimated || !MotionPolicy.IsEnabled)
        {
            target.Opacity = 1.0;
            if (translate != null)
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.X = 0;
                translate.Y = 0;
            }
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(185);
        target.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
        if (translate != null)
        {
            if (Math.Abs(fromX) > 0.1)
            {
                translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0.0, dur) { EasingFunction = ease });
            }
            else
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                translate.X = 0;
            }

            if (Math.Abs(fromY) > 0.1)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0.0, dur) { EasingFunction = ease });
            }
            else
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 0;
            }
        }
    }

    internal void ApplyAdaptiveColors(bool immediate)
    {
        var washTarget = _vm.AdaptiveWashColor == Color.FromArgb(0, 0, 0, 0)
            ? Color.FromArgb(0x48, _vm.AdaptiveAccentColor.R, _vm.AdaptiveAccentColor.G, _vm.AdaptiveAccentColor.B)
            : _vm.AdaptiveWashColor;
        var washMidTarget = Color.FromArgb((byte)(washTarget.A * 0.42), washTarget.R, washTarget.G, washTarget.B);

        var accentTarget = _vm.AdaptiveAccentColor;
        var onAccentTarget = _vm.AdaptiveOnAccentColor;

        bool animate = !immediate && _vm.BackdropAnimated && MotionPolicy.IsEnabled;
        var duration = animate ? TimeSpan.FromMilliseconds(220) : TimeSpan.Zero;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        AnimateAdaptiveProperty(AdaptiveWashColorValueProperty, washTarget, duration, ease, animate);
        AnimateAdaptiveProperty(AdaptiveWashMidColorValueProperty, washMidTarget, duration, ease, animate);
        AnimateAdaptiveProperty(AdaptiveAccentColorValueProperty, accentTarget, duration, ease, animate);
        AnimateAdaptiveProperty(AdaptiveOnAccentColorValueProperty, onAccentTarget, duration, ease, animate);
    }

    private void AnimateAdaptiveProperty(DependencyProperty dp, Color target, TimeSpan duration, IEasingFunction ease, bool animate)
    {
        if (animate)
        {
            BeginAnimation(dp, new ColorAnimation(target, duration) { EasingFunction = ease });
        }
        else
        {
            BeginAnimation(dp, null);
            SetValue(dp, target);
        }
    }

    private void AnimateHeroBackdropFade()
    {
        if (!_vm.BackdropAnimated || !MotionPolicy.IsEnabled)
        {
            HeroBackdropViewbox.Opacity = 0.46;
            return;
        }
        var anim = new DoubleAnimation(0.24, 0.46, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        HeroBackdropViewbox.BeginAnimation(OpacityProperty, anim);
    }

    private void ScrollToSection(string section)
    {
        if (section == "explore")
            _suppressExploreFocusPause = true;

        FrameworkElement? target = section switch
        {
            "installed" => SecInstalled.Visibility == Visibility.Visible ? SecInstalled : SecRecent,
            "explore" => SecExplore,
            _ => null
        };

        if (section == "recent" || target == null)
        {
            SmoothScrollVerticalTo(0);
            return;
        }

        double topY = target.TranslatePoint(new Point(0, 0), MainScrollViewer).Y + MainScrollViewer.VerticalOffset - 12;
        SmoothScrollVerticalTo(Math.Max(0, topY));
    }

    private void ScrollItemIntoView(string zone, int index)
    {
        if (index < 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_vm.HasOverlay) return;

            ListBox? lb = zone switch
            {
                "Recent" => RecentListBox,
                "Installed" => InstalledListBox,
                "PopularNew" => PopularNewListBox,
                "Catalog" => CatalogGridListBox,
                _ => null
            };
            if (lb == null) return;

            if (zone is "Recent" or "PopularNew")
            {
                if (zone == "PopularNew")
                {
                    if (_suppressExploreFocusPause)
                    {
                        _suppressExploreFocusPause = false;
                    }
                    else
                    {
                        _isPopularFocusPaused = true;
                        ScrollHorizontalContainerToIndex(lb, index);
                    }
                }
                else
                {
                    ScrollHorizontalContainerToIndex(lb, index);
                }
            }

            if (zone == "Recent")
            {
                SmoothScrollVerticalTo(0);
                return;
            }

            FrameworkElement? targetEl = lb.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
            if (targetEl == null && zone == "PopularNew")
                targetEl = SecExplore;

            if (targetEl == null) return;

            try
            {
                var relTop = targetEl.TranslatePoint(new Point(0, 0), MainScrollViewer).Y;
                double elHeight = Math.Max(targetEl.ActualHeight, 180);
                double viewportH = MainScrollViewer.ViewportHeight;
                if (viewportH <= 0) return;

                double curOffset = MainScrollViewer.VerticalOffset;
                double margin = 96;
                if (relTop < margin)
                {
                    SmoothScrollVerticalTo(Math.Max(0, curOffset + relTop - margin));
                }
                else if (relTop + elHeight > viewportH - margin)
                {
                    SmoothScrollVerticalTo(Math.Max(0, curOffset + (relTop + elHeight - viewportH + margin)));
                }
            }
            catch { }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ScrollHorizontalContainerToIndex(ListBox lb, int index)
    {
        if (ReferenceEquals(lb, PopularNewListBox))
            _popularAutoScrollTimer.Stop();

        var innerSv = FindVisualChild<ScrollViewer>(lb);
        if (innerSv == null) return;

        lb.UpdateLayout();
        FrameworkElement? container = lb.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        double targetX;
        if (container != null && container.ActualWidth > 0 && innerSv.ViewportWidth > 0)
        {
            double relLeft = container.TranslatePoint(new Point(0, 0), innerSv).X;
            double relRight = relLeft + container.ActualWidth;
            const double pad = 28.0;

            if (relLeft < pad)
                targetX = innerSv.HorizontalOffset + relLeft - pad;
            else if (relRight > innerSv.ViewportWidth - pad)
                targetX = innerSv.HorizontalOffset + (relRight - innerSv.ViewportWidth + pad);
            else
                targetX = innerSv.HorizontalOffset;
        }
        else
        {
            targetX = Math.Max(0, index * 450.0 - 140.0);
        }

        targetX = Math.Clamp(targetX, 0, Math.Max(0, innerSv.ScrollableWidth));
        if (Math.Abs(targetX - innerSv.HorizontalOffset) < 1.0)
            return;

        if (!_vm.BackdropAnimated || !MotionPolicy.IsEnabled || !IsVisible)
        {
            DetachHorizontalAnimation(innerSv);
            innerSv.ScrollToHorizontalOffset(targetX);
            return;
        }

        var anim = new DoubleAnimation(innerSv.HorizontalOffset, targetX, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        innerSv.BeginAnimation(AnimatedHorizontalOffsetProperty, anim);
    }

    private void SmoothScrollVerticalTo(double targetY)
    {
        double clamped = Math.Clamp(targetY, 0, Math.Max(0, MainScrollViewer.ScrollableHeight));
        if (!_vm.BackdropAnimated || !MotionPolicy.IsEnabled || !IsVisible)
        {
            DetachVerticalAnimation(MainScrollViewer);
            MainScrollViewer.ScrollToVerticalOffset(clamped);
            return;
        }

        var anim = new DoubleAnimation(MainScrollViewer.VerticalOffset, clamped, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        MainScrollViewer.BeginAnimation(AnimatedVerticalOffsetProperty, anim);
    }

    private static void DetachHorizontalAnimation(ScrollViewer sv)
    {
        double current = sv.HorizontalOffset;
        sv.SetValue(AnimatedHorizontalOffsetProperty, current);
        sv.BeginAnimation(AnimatedHorizontalOffsetProperty, null);
        sv.ScrollToHorizontalOffset(current);
    }

    private static void DetachVerticalAnimation(ScrollViewer sv)
    {
        double current = sv.VerticalOffset;
        sv.SetValue(AnimatedVerticalOffsetProperty, current);
        sv.BeginAnimation(AnimatedVerticalOffsetProperty, null);
        sv.ScrollToVerticalOffset(current);
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) return typed;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private void OnMainScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        double offset = e.VerticalOffset;
        _vm.IsHeroCollapsed = offset > 80;

        double installedY = SecInstalled.Visibility == Visibility.Visible
            ? SecInstalled.TranslatePoint(new Point(0, 0), MainScrollViewer).Y
            : double.MaxValue;
        double exploreY = SecExplore.TranslatePoint(new Point(0, 0), MainScrollViewer).Y;

        if (exploreY <= 150)
            _vm.ActiveScrollSection = "explore";
        else if (installedY <= 150)
            _vm.ActiveScrollSection = "installed";
        else
            _vm.ActiveScrollSection = "recent";

        UpdatePopularViewportState();
    }

    private void UpdatePopularViewportState()
    {
        if (!IsLoaded || PopularCarouselContainer == null || MainScrollViewer.ActualHeight <= 0)
        {
            _isPopularInViewport = false;
            EvaluatePopularAutoScroll();
            return;
        }

        try
        {
            if (PopularCarouselContainer.Visibility != Visibility.Visible || !_vm.HasPopularNewItems)
            {
                _isPopularInViewport = false;
                EvaluatePopularAutoScroll();
                return;
            }

            var topLeft = PopularCarouselContainer.TranslatePoint(new Point(0, 0), MainScrollViewer);
            double h = Math.Max(PopularCarouselContainer.ActualHeight, 234);
            _isPopularInViewport = (topLeft.Y + h) > 0 && topLeft.Y < MainScrollViewer.ActualHeight;
        }
        catch
        {
            _isPopularInViewport = false;
        }

        EvaluatePopularAutoScroll();
    }

    private void EvaluatePopularAutoScroll()
    {
        bool shouldRun = IsLoaded
            && IsVisible
            && WindowState != WindowState.Minimized
            && !_isClosingAnimated
            && !_vm.HasOverlay
            && _vm.HasPopularNewItems
            && _vm.PopularNewItems.Count > 1
            && _isPopularInViewport
            && !_isPopularHovered
            && !_isPopularInteractionPause
            && !_isPopularFocusPaused;

        if (shouldRun)
        {
            var innerSv = FindVisualChild<ScrollViewer>(PopularNewListBox);
            if (innerSv != null)
                DetachHorizontalAnimation(innerSv);
            if (!_popularAutoScrollTimer.IsEnabled)
                _popularAutoScrollTimer.Start();
        }
        else if (_popularAutoScrollTimer.IsEnabled)
        {
            _popularAutoScrollTimer.Stop();
        }
    }

    private void OnPopularAutoScrollTick(object? sender, EventArgs e)
    {
        var innerSv = FindVisualChild<ScrollViewer>(PopularNewListBox);
        if (innerSv == null || innerSv.ScrollableWidth <= 0) return;

        double next = innerSv.HorizontalOffset + 0.85;
        if (next >= innerSv.ScrollableWidth)
            next = 0;

        innerSv.ScrollToHorizontalOffset(next);
    }

    private void OnPopularCarouselMouseEnter(object sender, MouseEventArgs e)
    {
        _isPopularHovered = true;
        _popularResumeTimer.Stop();
        EvaluatePopularAutoScroll();
    }

    private void OnPopularCarouselMouseLeave(object sender, MouseEventArgs e)
    {
        _isPopularHovered = false;
        if (!_isPopularFocusPaused)
        {
            _popularResumeTimer.Stop();
            _popularResumeTimer.Start();
        }
    }

    private void OnPopularPrevClick(object sender, RoutedEventArgs e)
    {
        StepPopularCarousel(-1);
    }

    private void OnPopularNextClick(object sender, RoutedEventArgs e)
    {
        StepPopularCarousel(1);
    }

    private void StepPopularCarousel(int direction)
    {
        _isPopularInteractionPause = true;
        _popularAutoScrollTimer.Stop();
        _popularResumeTimer.Stop();

        var innerSv = FindVisualChild<ScrollViewer>(PopularNewListBox);
        if (innerSv == null) return;

        double target = Math.Clamp(innerSv.HorizontalOffset + (direction * 450.0), 0, Math.Max(0, innerSv.ScrollableWidth));
        if (_vm.BackdropAnimated && MotionPolicy.IsEnabled && IsVisible)
        {
            var anim = new DoubleAnimation(innerSv.HorizontalOffset, target, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            innerSv.BeginAnimation(AnimatedHorizontalOffsetProperty, anim);
        }
        else
        {
            innerSv.ScrollToHorizontalOffset(target);
        }

        if (!_isPopularHovered && !_isPopularFocusPaused)
            _popularResumeTimer.Start();
    }

    private void OnMainScrollViewerPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_vm.HasOverlay) return;
        _vm.NotifyKeyboardOrMouseInput();
        DetachVerticalAnimation(MainScrollViewer);
        double step = -e.Delta * 0.75;
        double next = Math.Clamp(MainScrollViewer.VerticalOffset + step, 0, Math.Max(0, MainScrollViewer.ScrollableHeight));
        MainScrollViewer.ScrollToVerticalOffset(next);
        e.Handled = true;
    }

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _vm.NotifyKeyboardOrMouseInput();
    }

    private void OnListBoxSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Scrolling is driven smoothly by OnScrollItemIntoViewRequested to avoid WPF ScrollIntoView jumps.
    }

    private void OnInstalledGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0)
            _vm.InstalledGridColumns = Math.Clamp((int)(e.NewSize.Width / 235.0), 4, 7);
    }

    private void OnPopularNewGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0)
            _vm.PopularNewGridColumns = Math.Clamp((int)(e.NewSize.Width / 460.0), 2, 3);
    }

    private void OnCatalogGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0)
            _vm.CatalogGridColumns = Math.Clamp((int)(e.NewSize.Width / 330.0), 2, 5);
    }

    private void OnOwnedCardDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedGame != null)
            _vm.LaunchSelectedCommand.Execute(null);
    }

    private void OnExploreCardDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedCatalogItem != null)
            _vm.OpenCatalogSheetCommand.Execute(_vm.SelectedCatalogItem);
    }

    private void OnOverlayScrimMouseDown(object sender, MouseButtonEventArgs e)
    {
        _vm.CloseOverlayCommand.Execute(null);
    }

    private void OnWindowPreviewMouseMove(object sender, MouseEventArgs e)
    {
        var pt = e.GetPosition(this);
        if (!_hasInitialMousePt)
        {
            _lastMousePt = pt;
            _hasInitialMousePt = true;
            return;
        }
        if (Math.Abs(pt.X - _lastMousePt.X) > 24 || Math.Abs(pt.Y - _lastMousePt.Y) > 24)
        {
            _lastMousePt = pt;
            _vm.NotifyKeyboardOrMouseInput();
        }
    }

    private void OnWindowPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        if (_vm.IsVirtualKeyboardOpen)
        {
            _vm.NotifyKeyboardOrMouseInput();
            _vm.TypeCharacterFromPhysicalKeyboard(e.Text);
            e.Handled = true;
        }
    }

    private void UpdateShutdownHoldTimer()
    {
        bool needTimer = _vm.IsPowerMenuOpen && _vm.IsShutdownConfirmOpen && (_vm.IsShutdownHoldActive || _vm.ShutdownHoldProgress > 0.0);
        if (needTimer)
        {
            if (!_shutdownHoldTimer.IsEnabled)
            {
                _lastShutdownTickMs = Environment.TickCount64;
                _shutdownHoldTimer.Start();
            }
        }
        else if (_shutdownHoldTimer.IsEnabled)
        {
            _shutdownHoldTimer.Stop();
        }
    }

    private void OnShutdownHoldTick(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        long dt = Math.Max(0, now - _lastShutdownTickMs);
        _lastShutdownTickMs = now;
        _vm.StepShutdownHold(dt);
        if (!_vm.IsShutdownHoldActive && _vm.ShutdownHoldProgress <= 0.0)
            _shutdownHoldTimer.Stop();
    }

    private void OnShutdownHoldMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement el) el.CaptureMouse();
        _vm.NotifyKeyboardOrMouseInput();
        _vm.SetShutdownHoldActive(true);
        e.Handled = true;
    }

    private void OnShutdownHoldMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement el && el.IsMouseCaptured) el.ReleaseMouseCapture();
        _vm.SetShutdownHoldActive(false);
        e.Handled = true;
    }

    private void OnShutdownHoldMouseLeave(object sender, MouseEventArgs e)
    {
        if (Mouse.LeftButton != MouseButtonState.Pressed)
            _vm.SetShutdownHoldActive(false);
    }

    private void OnShutdownHoldLostCapture(object sender, MouseEventArgs e)
    {
        _vm.SetShutdownHoldActive(false);
    }

    private void OnWindowPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_vm.IsPowerMenuOpen && _vm.IsShutdownConfirmOpen && e.Key is Key.Enter or Key.Space)
        {
            _vm.SetShutdownHoldActive(false);
            e.Handled = true;
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        _vm.NotifyKeyboardOrMouseInput();

        if (_vm.IsPowerMenuOpen && _vm.IsShutdownConfirmOpen)
        {
            if (e.Key is Key.Enter or Key.Space)
            {
                if (!e.IsRepeat) _vm.SetShutdownHoldActive(true);
                e.Handled = true;
                return;
            }
            if (e.Key is Key.Escape or Key.Back)
            {
                _vm.CancelShutdownConfirmCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (_vm.IsVirtualKeyboardOpen)
        {
            switch (e.Key)
            {
                case Key.Left:
                    if (CanAcceptNavKey(e)) _vm.MoveLeftCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Right:
                    if (CanAcceptNavKey(e)) _vm.MoveRightCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Up:
                    if (CanAcceptNavKey(e)) _vm.MoveUpCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Down:
                    if (CanAcceptNavKey(e)) _vm.MoveDownCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    _ = _vm.SubmitOskSearchAsync();
                    e.Handled = true;
                    break;
                case Key.Space:
                    _vm.TypeCharacterFromPhysicalKeyboard(" ");
                    e.Handled = true;
                    break;
                case Key.Back:
                    _vm.OskBackspace();
                    e.Handled = true;
                    break;
                case Key.Escape:
                    _vm.CloseOverlayCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                if (CanAcceptNavKey(e)) _vm.MoveLeftCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Right:
                if (CanAcceptNavKey(e)) _vm.MoveRightCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Up:
                if (CanAcceptNavKey(e)) _vm.MoveUpCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Down:
                if (CanAcceptNavKey(e)) _vm.MoveDownCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter:
                _vm.ActivatePrimaryCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.X:
            case Key.I:
                if (!_vm.HasOverlay)
                    _vm.OpenContextDrawerCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Y:
            case Key.F:
                if (!_vm.HasOverlay)
                    _vm.OpenVirtualKeyboardCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.D:
                if (!_vm.HasOverlay)
                    _vm.ToggleActivityDropdownCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Q:
                _vm.PreviousSectionCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.E:
                _vm.NextSectionCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
            case Key.Back:
                _vm.BackOrExitCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private bool CanAcceptNavKey(KeyEventArgs e)
    {
        long now = Environment.TickCount64;
        if (e.IsRepeat && now - _lastNavKeyTickMs < 75)
            return false;
        _lastNavKeyTickMs = now;
        return true;
    }
}
