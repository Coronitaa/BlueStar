using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace BlueStar.App.Converters;

/// <summary>Visible when the bound variant id is one of the "|"-separated ids in the parameter; prefix "!" negates ("!panel|compact").</summary>
public sealed class VariantVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var p = parameter as string ?? "";
        var negate = p.StartsWith('!');
        var hit = Array.IndexOf((negate ? p[1..] : p).Split('|'), value as string) >= 0;
        return hit != negate ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A number per variant: parameter "compact:0.8;immersive:1.2"; 1 for any other variant.</summary>
public sealed class VariantNumberConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        foreach (var pair in (parameter as string ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split(':');
            if (kv.Length == 2 && kv[0] == value as string && double.TryParse(kv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
                return n;
        }
        return 1.0;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
