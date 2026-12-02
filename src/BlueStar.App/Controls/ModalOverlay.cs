using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace BlueStar.App.Controls;

/// <summary>
/// A reusable modal overlay control that manages the visual lifecycle (fade-in/fade-out,
/// scale entrance/exit, hit-testing, backdrop clicking, and Escape-key closing) without
/// abrupt visibility cutoffs.
/// </summary>
[TemplatePart(Name = PartRoot, Type = typeof(Grid))]
[TemplatePart(Name = PartBackdrop, Type = typeof(FrameworkElement))]
[TemplatePart(Name = PartContentHolder, Type = typeof(FrameworkElement))]
public class ModalOverlay : ContentControl
{
    public const string PartRoot = "PART_Root";
    public const string PartBackdrop = "PART_Backdrop";
    public const string PartContentHolder = "PART_ContentHolder";

    private static readonly List<ModalOverlay> ActiveModals = new();

    private FrameworkElement? _root;
    private FrameworkElement? _backdrop;
    private FrameworkElement? _contentHolder;
    private ScaleTransform? _scaleTransform;
    private Window? _parentWindow;
    private int _animationToken;
    private bool _pendingOpenTransition;

    static ModalOverlay()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(ModalOverlay),
            new FrameworkPropertyMetadata(typeof(ModalOverlay)));
    }

    public ModalOverlay()
    {
        SetResourceReference(StyleProperty, typeof(ModalOverlay));
        SkinDecor.SetSuppress(this, true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    #region Dependency Properties

    public static readonly DependencyProperty IsOpenProperty =
        DependencyProperty.Register(
            nameof(IsOpen),
            typeof(bool),
            typeof(ModalOverlay),
            new FrameworkPropertyMetadata(
                false,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnIsOpenChanged));

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public static readonly DependencyProperty BackdropBrushProperty =
        DependencyProperty.Register(
            nameof(BackdropBrush),
            typeof(Brush),
            typeof(ModalOverlay),
            new PropertyMetadata(new SolidColorBrush(Color.FromArgb(0xB3, 0x00, 0x00, 0x00))));

    public Brush BackdropBrush
    {
        get => (Brush)GetValue(BackdropBrushProperty);
        set => SetValue(BackdropBrushProperty, value);
    }

    public static readonly DependencyProperty CloseCommandProperty =
        DependencyProperty.Register(
            nameof(CloseCommand),
            typeof(ICommand),
            typeof(ModalOverlay),
            new PropertyMetadata(null));

    public ICommand? CloseCommand
    {
        get => (ICommand?)GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    public static readonly DependencyProperty CloseCommandParameterProperty =
        DependencyProperty.Register(
            nameof(CloseCommandParameter),
            typeof(object),
            typeof(ModalOverlay),
            new PropertyMetadata(null));

    public object? CloseCommandParameter
    {
        get => GetValue(CloseCommandParameterProperty);
        set => SetValue(CloseCommandParameterProperty, value);
    }

    public static readonly DependencyProperty CloseOnBackdropClickProperty =
        DependencyProperty.Register(
            nameof(CloseOnBackdropClick),
            typeof(bool),
            typeof(ModalOverlay),
            new PropertyMetadata(true));

    public bool CloseOnBackdropClick
    {
        get => (bool)GetValue(CloseOnBackdropClickProperty);
        set => SetValue(CloseOnBackdropClickProperty, value);
    }

    public static readonly DependencyProperty CloseOnEscapeProperty =
        DependencyProperty.Register(
            nameof(CloseOnEscape),
            typeof(bool),
            typeof(ModalOverlay),
            new PropertyMetadata(true));

    public bool CloseOnEscape
    {
        get => (bool)GetValue(CloseOnEscapeProperty);
        set => SetValue(CloseOnEscapeProperty, value);
    }

    public static readonly DependencyProperty AnimateScaleProperty =
        DependencyProperty.Register(
            nameof(AnimateScale),
            typeof(bool),
            typeof(ModalOverlay),
            new PropertyMetadata(true));

    public bool AnimateScale
    {
        get => (bool)GetValue(AnimateScaleProperty);
        set => SetValue(AnimateScaleProperty, value);
    }

    #endregion

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        if (_backdrop != null)
        {
            _backdrop.MouseLeftButtonDown -= OnBackdropMouseLeftButtonDown;
        }

        if (_root != null)
        {
            _root.MouseLeftButtonDown -= OnRootMouseLeftButtonDown;
        }

        _root = GetTemplateChild(PartRoot) as FrameworkElement;
        if (_root != null)
        {
            _root.MouseLeftButtonDown += OnRootMouseLeftButtonDown;
        }

        _backdrop = GetTemplateChild(PartBackdrop) as FrameworkElement;
        _contentHolder = GetTemplateChild(PartContentHolder) as FrameworkElement;

        if (_backdrop != null)
        {
            _backdrop.MouseLeftButtonDown += OnBackdropMouseLeftButtonDown;
        }

        if (_contentHolder != null)
        {
            // Always assign a fresh, unfrozen ScaleTransform
            double initialScale = AnimateScale ? 0.96 : 1.0;
            _scaleTransform = new ScaleTransform(initialScale, initialScale);
            _contentHolder.RenderTransform = _scaleTransform;
            _contentHolder.RenderTransformOrigin = new Point(0.5, 0.5);
        }

        if (_backdrop != null)
        {
            _backdrop.Opacity = 0.0;
        }
        if (_contentHolder != null)
        {
            _contentHolder.Opacity = 0.0;
        }

        if (!IsOpen)
        {
            ApplyInitialState();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _parentWindow = Window.GetWindow(this);
        if (_parentWindow != null)
        {
            _parentWindow.PreviewKeyDown -= OnWindowPreviewKeyDown;
            _parentWindow.PreviewKeyDown += OnWindowPreviewKeyDown;
        }

        if (IsOpen)
        {
            if (!ActiveModals.Contains(this))
            {
                ActiveModals.Add(this);
            }

            if (_pendingOpenTransition || _backdrop?.Opacity == 0.0)
            {
                _pendingOpenTransition = false;
                UpdateVisualState(useTransitions: true);
            }
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_parentWindow != null)
        {
            _parentWindow.PreviewKeyDown -= OnWindowPreviewKeyDown;
            _parentWindow = null;
        }

        ActiveModals.Remove(this);
    }

    private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ModalOverlay overlay)
        {
            bool isOpen = (bool)e.NewValue;
            if (isOpen)
            {
                if (!ActiveModals.Contains(overlay))
                {
                    ActiveModals.Add(overlay);
                }

                overlay.Visibility = Visibility.Visible;
                overlay.IsHitTestVisible = true;

                if (overlay._backdrop == null || overlay._contentHolder == null)
                {
                    overlay.ApplyTemplate();
                }

                overlay.SetHwndHostsVisibility(Visibility.Hidden);

                if (overlay.IsLoaded)
                {
                    // Dispatch to ensure the first layout pass has arranged the newly visible template
                    overlay.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
                    {
                        if (overlay.IsOpen)
                        {
                            overlay.UpdateVisualState(useTransitions: true);
                        }
                    });
                }
                else
                {
                    overlay._pendingOpenTransition = true;
                    overlay.UpdateVisualState(useTransitions: false);
                }
            }
            else
            {
                ActiveModals.Remove(overlay);
                overlay._pendingOpenTransition = false;
                overlay.IsHitTestVisible = false;
                overlay.SetHwndHostsVisibility(Visibility.Hidden);
                overlay.UpdateVisualState(useTransitions: overlay.IsLoaded);
            }
        }
    }

    private void ApplyInitialState()
    {
        if (IsOpen)
        {
            Visibility = Visibility.Visible;
            IsHitTestVisible = true;
            SetHwndHostsVisibility(Visibility.Visible);
            if (_backdrop != null)
            {
                _backdrop.BeginAnimation(OpacityProperty, null);
                _backdrop.Opacity = 1.0;
            }
            if (_contentHolder != null)
            {
                _contentHolder.BeginAnimation(OpacityProperty, null);
                _contentHolder.Opacity = 1.0;
            }
            if (_scaleTransform != null)
            {
                _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _scaleTransform.ScaleX = 1.0;
                _scaleTransform.ScaleY = 1.0;
            }
        }
        else
        {
            Visibility = Visibility.Collapsed;
            IsHitTestVisible = false;
            SetHwndHostsVisibility(Visibility.Hidden);
            if (_backdrop != null)
            {
                _backdrop.BeginAnimation(OpacityProperty, null);
                _backdrop.Opacity = 0.0;
            }
            if (_contentHolder != null)
            {
                _contentHolder.BeginAnimation(OpacityProperty, null);
                _contentHolder.Opacity = 0.0;
            }
            if (_scaleTransform != null)
            {
                _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                double initialScale = AnimateScale ? 0.96 : 1.0;
                _scaleTransform.ScaleX = initialScale;
                _scaleTransform.ScaleY = initialScale;
            }
        }
    }

    private void UpdateVisualState(bool useTransitions)
    {
        if (_backdrop == null || _contentHolder == null)
        {
            ApplyInitialState();
            return;
        }

        _animationToken++;
        int currentToken = _animationToken;
        useTransitions &= BlueStar.App.Helpers.MotionPolicy.IsEnabled;

        var easeOut = BlueStar.App.Helpers.MotionPolicy.EaseOut;

        if (IsOpen)
        {
            Visibility = Visibility.Visible;
            IsHitTestVisible = true;

            if (!useTransitions)
            {
                ApplyInitialState();
                return;
            }

            // Keep HwndHosts (e.g. WebView2) hidden during entrance transition so it doesn't punch through
            SetHwndHostsVisibility(Visibility.Hidden);

            var duration = BlueStar.App.Helpers.MotionPolicy.Normal;

            var backdropAnim = new DoubleAnimation(1.0, duration) { EasingFunction = easeOut };
            var contentOpacityAnim = new DoubleAnimation(1.0, duration) { EasingFunction = easeOut };

            contentOpacityAnim.Completed += (s, e) =>
            {
                if (currentToken == _animationToken && IsOpen)
                {
                    SetHwndHostsVisibility(Visibility.Visible);
                }
            };

            _backdrop.BeginAnimation(OpacityProperty, backdropAnim);
            _contentHolder.BeginAnimation(OpacityProperty, contentOpacityAnim);

            if (_scaleTransform != null)
            {
                if (AnimateScale)
                {
                    var scaleXAnim = new DoubleAnimation(1.0, duration) { EasingFunction = easeOut };
                    var scaleYAnim = new DoubleAnimation(1.0, duration) { EasingFunction = easeOut };
                    _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim);
                    _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim);
                }
                else
                {
                    _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    _scaleTransform.ScaleX = 1.0;
                    _scaleTransform.ScaleY = 1.0;
                }
            }

            _contentHolder.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
        else
        {
            IsHitTestVisible = false;

            // Immediately hide any hosted HWNDs (e.g. WebView2) so they don't linger or cut through the fade out
            SetHwndHostsVisibility(Visibility.Hidden);

            if (!useTransitions)
            {
                ApplyInitialState();
                return;
            }

            var duration = BlueStar.App.Helpers.MotionPolicy.Fast;

            var backdropAnim = new DoubleAnimation(0.0, duration) { EasingFunction = easeOut };
            var contentOpacityAnim = new DoubleAnimation(0.0, duration) { EasingFunction = easeOut };

            contentOpacityAnim.Completed += (s, e) =>
            {
                if (currentToken == _animationToken && !IsOpen)
                {
                    Visibility = Visibility.Collapsed;
                }
            };

            _backdrop.BeginAnimation(OpacityProperty, backdropAnim);
            _contentHolder.BeginAnimation(OpacityProperty, contentOpacityAnim);

            if (_scaleTransform != null)
            {
                if (AnimateScale)
                {
                    var scaleXAnim = new DoubleAnimation(0.96, duration) { EasingFunction = easeOut };
                    var scaleYAnim = new DoubleAnimation(0.96, duration) { EasingFunction = easeOut };
                    _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim);
                    _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim);
                }
                else
                {
                    _scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    _scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    _scaleTransform.ScaleX = 1.0;
                    _scaleTransform.ScaleY = 1.0;
                }
            }
        }
    }

    private void SetHwndHostsVisibility(Visibility visibility)
    {
        if (_contentHolder == null) return;
        var list = new List<System.Windows.Interop.HwndHost>();
        FindHwndHosts(_contentHolder, list);
        foreach (var host in list)
        {
            if (host.Visibility != visibility)
            {
                host.Visibility = visibility;
            }
        }
    }

    private static void FindHwndHosts(DependencyObject parent, List<System.Windows.Interop.HwndHost> results)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is System.Windows.Interop.HwndHost host)
            {
                results.Add(host);
            }
            FindHwndHosts(child, results);
        }
    }

    private void OnBackdropMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (CloseOnBackdropClick && IsOpen)
        {
            RequestClose();
            e.Handled = true;
        }
    }

    private void OnRootMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (CloseOnBackdropClick && IsOpen)
        {
            if (IsInsideContentHolder(e.OriginalSource as DependencyObject))
            {
                return;
            }
            RequestClose();
            e.Handled = true;
        }
    }

    private bool IsInsideContentHolder(DependencyObject? dep)
    {
        if (dep == null || _contentHolder == null) return false;
        DependencyObject? current = dep;
        while (current != null)
        {
            if (current == _contentHolder) return true;
            current = (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsOpen && CloseOnEscape)
        {
            // Only topmost active modal handles Escape
            if (ActiveModals.Count > 0 && ActiveModals[^1] == this)
            {
                RequestClose();
                e.Handled = true;
            }
        }
    }

    public void RequestClose()
    {
        if (CloseCommand != null && CloseCommand.CanExecute(CloseCommandParameter))
        {
            CloseCommand.Execute(CloseCommandParameter);
        }
        else
        {
            SetCurrentValue(IsOpenProperty, false);
        }
    }
}
