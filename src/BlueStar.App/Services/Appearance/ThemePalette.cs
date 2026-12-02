using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace BlueStar.App.Services;

/// <summary>
/// The live colour of every repaintable theme brush. Themes/Colors.xaml binds those brushes' Color here: styles keep
/// the brush instance they resolved when the XAML loaded, and WPF freezes resource Freezables it can freeze, so a
/// bound brush (unfreezable, same instance everywhere) is what lets StaticResource consumers repaint live.
/// Until a key is painted the binding uses its FallbackValue, the free theme's colour.
/// </summary>
public sealed class ThemePalette : INotifyPropertyChanged
{
    private readonly Dictionary<string, Color> _colours = [];

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Back to the XAML fallbacks (the free theme); <see cref="AppearanceService"/> reads originals after this.</summary>
    public void Reset()
    {
        if (_colours.Count == 0) return;
        _colours.Clear();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
    }

    public object this[string key]
    {
        get => _colours.TryGetValue(key, out var c) ? c : DependencyProperty.UnsetValue;
        set
        {
            if (value is not Color colour) return;
            if (_colours.TryGetValue(key, out var old) && old == colour) return;
            _colours[key] = colour;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        }
    }
}
