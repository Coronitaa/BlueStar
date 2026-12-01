using System.Windows;
using System.Windows.Media.Animation;
using BlueStar.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace BlueStar.App.Helpers;

/// <summary>
/// One place for code-driven motion: whether it runs (Windows "animation effects" and the app's own animations
/// setting) and the durations/easing, read from Themes/Motion.xaml so XAML and code stay in step.
/// </summary>
public static class MotionPolicy
{
    private static readonly IEasingFunction FallbackEase = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });

    /// <summary>False when the user turned animations off in Windows or in BlueStar's appearance settings.</summary>
    public static bool IsEnabled =>
        SystemParameters.ClientAreaAnimation &&
        (App.Services?.GetService<AppSettingsService>()?.AnimationsEnabled ?? true);

    public static TimeSpan Micro => Token("DurationMicro", 100);
    public static TimeSpan Fast => Token("DurationFast", 150);
    public static TimeSpan Normal => Token("DurationNormal", 220);
    public static TimeSpan Stagger => Token("DurationStagger", 24);

    public static IEasingFunction EaseOut =>
        Application.Current?.TryFindResource("EaseOutCubic") as IEasingFunction ?? FallbackEase;

    private static TimeSpan Token(string key, double fallbackMs) =>
        Application.Current?.TryFindResource(key) is Duration { HasTimeSpan: true } d
            ? d.TimeSpan
            : TimeSpan.FromMilliseconds(fallbackMs);

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
