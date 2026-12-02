using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace BlueStar.App.Views;

/// <summary>
/// Settings view for application configuration.
/// </summary>
public partial class SettingsView : UserControl
{
    /// <summary>
    /// Initializes the settings view.
    /// </summary>
    public SettingsView()
    {
        InitializeComponent();
        Loaded += OnFirstLoaded;
    }

    // BLU is the page hero: open by default (Refresh first so IsMember is current).
    private void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;
        if (DataContext is ViewModels.SettingsViewModel { Blu: { } blu }) { blu.Refresh(); blu.IsExpanded = true; }
    }

    /// <summary>WPF only flips a popup at the screen edge, so open the colour picker upward when it would run past the bottom of the window.</summary>
    private void OnColourPickerOpened(object? sender, EventArgs e)
    {
        if (sender is not Popup { PlacementTarget: FrameworkElement swatch, Child: FrameworkElement picker } popup
            || Window.GetWindow(swatch) is not { } window) return;
        picker.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var below = window.ActualHeight - swatch.TranslatePoint(new Point(0, swatch.ActualHeight), window).Y;
        var opensUp = below < picker.DesiredSize.Height + 6;
        popup.Placement = opensUp ? PlacementMode.Top : PlacementMode.Bottom;
        popup.VerticalOffset = opensUp ? -6 : 6;
    }
}
