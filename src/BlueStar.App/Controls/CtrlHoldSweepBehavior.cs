using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BlueStar.App.ViewModels;
using BlueStar.App.Views;

namespace BlueStar.App.Controls;

public static class CtrlHoldSweepBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(CtrlHoldSweepBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached(
            "State",
            typeof(SweepState),
            typeof(CtrlHoldSweepBehavior));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Grid grid) return;

        if ((bool)e.NewValue)
        {
            var state = new SweepState(grid);
            grid.SetValue(StateProperty, state);
            grid.Loaded += state.OnLoaded;
            grid.Unloaded += state.OnUnloaded;
            if (grid.IsLoaded)
            {
                state.OnLoaded(grid, new RoutedEventArgs());
            }
        }
        else if (grid.GetValue(StateProperty) is SweepState oldState)
        {
            grid.Loaded -= oldState.OnLoaded;
            grid.Unloaded -= oldState.OnUnloaded;
            oldState.Detach();
            grid.ClearValue(StateProperty);
        }
    }

    private sealed class SweepState
    {
        private static readonly Duration EnterSweepDuration = new(TimeSpan.FromSeconds(0.5));
        private static readonly TimeSpan EnterSwapDelay = TimeSpan.FromSeconds(0.38);
        private static readonly Duration EnterSwapDuration = new(TimeSpan.FromSeconds(0.12));
        private static readonly Duration ExitSweepDuration = new(TimeSpan.FromSeconds(1.0));
        private static readonly Duration ExitSwapDuration = new(TimeSpan.FromSeconds(0.25));

        private readonly Grid _grid;
        private BrowseViewModel? _vm;
        private bool _lastCtrlHeld;

        public SweepState(Grid grid)
        {
            _grid = grid;
        }

        public void OnLoaded(object sender, RoutedEventArgs e)
        {
            var view = FindAncestor<BrowseView>(_grid);
            var vm = view?.DataContext as BrowseViewModel;
            if (!ReferenceEquals(_vm, vm))
            {
                Detach();
                _vm = vm;
                if (_vm != null)
                {
                    _vm.PropertyChanged += OnViewModelPropertyChanged;
                }
            }

            if (_vm != null)
            {
                ApplyState(_vm.IsCtrlHeld, immediate: !_vm.IsCtrlHeld && !_lastCtrlHeld);
            }
        }

        public void OnUnloaded(object sender, RoutedEventArgs e)
        {
            Detach();
        }

        public void Detach()
        {
            if (_vm != null)
            {
                _vm.PropertyChanged -= OnViewModelPropertyChanged;
                _vm = null;
            }
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(BrowseViewModel.IsCtrlHeld) || _vm == null) return;

            if (_grid.Dispatcher.CheckAccess())
            {
                ApplyState(_vm.IsCtrlHeld, immediate: false);
            }
            else
            {
                _grid.Dispatcher.InvokeAsync(() =>
                {
                    if (_vm != null) ApplyState(_vm.IsCtrlHeld, immediate: false);
                });
            }
        }

        private void ApplyState(bool isCtrlHeld, bool immediate)
        {
            if (isCtrlHeld == _lastCtrlHeld && !immediate) return;
            _lastCtrlHeld = isCtrlHeld;

            if (_grid.Children.Count < 3 ||
                _grid.Children[0] is not Border sweepBorder ||
                sweepBorder.Background is not LinearGradientBrush brush ||
                brush.GradientStops.Count < 3 ||
                _grid.Children[1] is not UIElement normalPanel ||
                _grid.Children[2] is not UIElement directPanel)
            {
                return;
            }

            if (brush.IsFrozen)
            {
                brush = brush.Clone();
                sweepBorder.Background = brush;
            }

            var stop0 = brush.GradientStops[0];
            var stop1 = brush.GradientStops[1];
            var stop2 = brush.GradientStops[2];

            if (immediate)
            {
                stop0.BeginAnimation(GradientStop.OffsetProperty, null);
                stop1.BeginAnimation(GradientStop.OffsetProperty, null);
                stop2.BeginAnimation(GradientStop.OffsetProperty, null);
                normalPanel.BeginAnimation(UIElement.OpacityProperty, null);
                directPanel.BeginAnimation(UIElement.OpacityProperty, null);

                stop0.Offset = isCtrlHeld ? 0.95 : 0.0;
                stop1.Offset = isCtrlHeld ? 1.0 : 0.0;
                stop2.Offset = isCtrlHeld ? 1.05 : 0.001;
                normalPanel.Opacity = isCtrlHeld ? 0.0 : 1.0;
                directPanel.Opacity = isCtrlHeld ? 1.0 : 0.0;
                return;
            }

            if (isCtrlHeld)
            {
                stop0.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(0.95, EnterSweepDuration));
                stop1.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(1.0, EnterSweepDuration));
                stop2.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(1.05, EnterSweepDuration));
                normalPanel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, EnterSwapDuration) { BeginTime = EnterSwapDelay });
                directPanel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, EnterSwapDuration) { BeginTime = EnterSwapDelay });
            }
            else
            {
                stop0.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(0.0, ExitSweepDuration));
                stop1.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(0.0, ExitSweepDuration));
                stop2.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(0.001, ExitSweepDuration));
                directPanel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, ExitSwapDuration));
                normalPanel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, ExitSwapDuration));
            }
        }

        private static T? FindAncestor<T>(DependencyObject? child) where T : DependencyObject
        {
            var current = child;
            while (current != null)
            {
                if (current is T match) return match;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }
    }
}
