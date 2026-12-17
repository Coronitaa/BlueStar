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
    private long _lastNavKeyTickMs;
    private Point _lastMousePt = new(-100, -100);
    private bool _isClosingAnimated;

    public BigPictureWindow(BigPictureViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        BindAdaptiveResources();
        vm.OnExitRequested = RequestAnimatedClose;
        vm.OnScrollToSectionRequested = ScrollToSection;
        vm.OnScrollItemIntoViewRequested = ScrollItemIntoView;
        vm.OnScrollPopularCarouselRequested = idx => ScrollHorizontalContainerToIndex(PopularNewListBox, idx);
        vm.PropertyChanged += OnViewModelPropertyChanged;

        Loaded += async (_, _) =>
        {
            ApplyAdaptiveColors(immediate: true);
            AnimateWindowEntrance();
            await vm.InitializeAsync().ConfigureAwait(true);
        };
        Closed += (_, _) =>
        {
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
                Dispatcher.BeginInvoke(AnimateActiveOverlayEntrance);
            else
                AnimateActiveOverlayEntrance();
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
            AnimateElementPop(InstanceDrawerBorder, InstanceDrawerTranslate, fromX: _vm.UsesRightDrawer ? 36 : 0, fromY: _vm.UsesBottomSheet ? 32 : 12);
        else if (_vm.IsCatalogSheetOpen)
            AnimateElementPop(CatalogSheetBorder, CatalogSheetTranslate, fromY: 16);
        else if (_vm.IsVirtualKeyboardOpen)
            AnimateElementPop(OskBorder, OskTranslate, fromY: 28);
    }

    private void AnimateElementPop(UIElement target, TranslateTransform? translate, double fromX = 0, double fromY = 0)
    {
        if (!_vm.BackdropAnimated || !MotionPolicy.IsEnabled)
        {
            target.Opacity = 1.0;
            if (translate != null) { translate.X = 0; translate.Y = 0; }
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(185);
        target.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
        if (translate != null)
        {
            if (Math.Abs(fromX) > 0.1)
                translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0.0, dur) { EasingFunction = ease });
            if (Math.Abs(fromY) > 0.1)
                translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0.0, dur) { EasingFunction = ease });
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
                ScrollHorizontalContainerToIndex(lb, index);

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
        var innerSv = FindVisualChild<ScrollViewer>(lb);
        if (innerSv == null) return;

        FrameworkElement? container = lb.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        double targetX;
        if (container != null && container.ActualWidth > 0)
        {
            double relX = container.TranslatePoint(new Point(0, 0), innerSv).X;
            targetX = innerSv.HorizontalOffset + relX - Math.Max(24, (innerSv.ViewportWidth - container.ActualWidth) * 0.35);
        }
        else
        {
            targetX = Math.Max(0, index * 220.0 - 120.0);
        }

        targetX = Math.Clamp(targetX, 0, Math.Max(0, innerSv.ScrollableWidth));
        if (!_vm.BackdropAnimated || !MotionPolicy.IsEnabled || !IsVisible)
        {
            innerSv.BeginAnimation(AnimatedHorizontalOffsetProperty, null);
            innerSv.ScrollToHorizontalOffset(targetX);
            return;
        }

        var anim = new DoubleAnimation(innerSv.HorizontalOffset, targetX, TimeSpan.FromMilliseconds(210))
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
            MainScrollViewer.BeginAnimation(AnimatedVerticalOffsetProperty, null);
            MainScrollViewer.ScrollToVerticalOffset(clamped);
            return;
        }

        var anim = new DoubleAnimation(MainScrollViewer.VerticalOffset, clamped, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        MainScrollViewer.BeginAnimation(AnimatedVerticalOffsetProperty, anim);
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
    }

    private void OnMainScrollViewerPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        MainScrollViewer.BeginAnimation(AnimatedVerticalOffsetProperty, null);
    }

    private void OnNestedListBoxPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        MainScrollViewer.BeginAnimation(AnimatedVerticalOffsetProperty, null);
        var wheelArgs = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = MouseWheelEvent,
            Source = sender
        };
        MainScrollViewer.RaiseEvent(wheelArgs);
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
        if (Math.Abs(pt.X - _lastMousePt.X) > 16 || Math.Abs(pt.Y - _lastMousePt.Y) > 16)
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

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        _vm.NotifyKeyboardOrMouseInput();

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
                if (!_vm.HasOverlay && _vm.SelectedGame != null)
                    _vm.OpenInstanceDrawerCommand.Execute(null);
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
