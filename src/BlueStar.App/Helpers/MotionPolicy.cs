using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media.Animation;

namespace BlueStar.App.Helpers;

/// <summary>
/// One place for motion: whether it runs (Windows "animation effects" and the app's own animations setting) and the
/// durations/easing, which live in Themes/Motion.xaml so XAML and code stay in step.
/// </summary>
/// <remarks>
/// Code-driven animations ask <see cref="IsEnabled"/> every time, so they follow the setting live. The XAML hover and
/// press storyboards take their durations from Motion.xaml, which is read once at startup (<see cref="MotionDurationExtension"/>),
/// so for those the setting applies from the next start.
/// </remarks>
public static class MotionPolicy
{
    private static readonly IEasingFunction FallbackEase = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });
    private static bool _appSetting = true;

    /// <summary>False when the user turned animations off in Windows or in BlueStar's appearance settings.</summary>
    public static bool IsEnabled => SystemParameters.ClientAreaAnimation && _appSetting;

    /// <summary>Follows the app's animations setting (set at startup and whenever it changes).</summary>
    public static void SetAppSetting(bool enabled) => _appSetting = enabled;

    /// <summary>
    /// Reads the saved animations setting straight from settings.json. Needed before the first XAML dictionary is
    /// parsed, which happens before the services (and so the settings service) exist.
    /// </summary>
    public static void SeedFromSettingsFile()
    {
        try
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var path = File.Exists(Path.Combine(baseDir, ".portable"))
                ? Path.Combine(baseDir, "settings.json")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar", "settings.json");
            if (!File.Exists(path)) return;

            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (doc.RootElement.TryGetProperty("animationsEnabled", out var value) && value.ValueKind == JsonValueKind.False)
                _appSetting = false;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Unreadable settings: keep animations on, the settings service reports the real problem later.
        }
    }

    public static TimeSpan Micro => Token("DurationMicro", 100);
    public static TimeSpan Fast => Token("DurationFast", 150);
    public static TimeSpan Normal => Token("DurationNormal", 220);
    public static TimeSpan Stagger => Token("DurationStagger", 24);

    public static IEasingFunction EaseOut =>
        Application.Current?.TryFindResource("EaseOutCubic") as IEasingFunction ?? FallbackEase;

    // A zero token means motion was off when Motion.xaml was read; the fallback keeps code animations right if it is switched on later.
    private static TimeSpan Token(string key, double fallbackMs) =>
        Application.Current?.TryFindResource(key) is Duration { HasTimeSpan: true } d && d.TimeSpan > TimeSpan.Zero
            ? d.TimeSpan
            : TimeSpan.FromMilliseconds(fallbackMs);

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}

/// <summary>
/// A Motion.xaml duration in milliseconds that becomes zero (instant) when motion is off, so every hover, press and
/// toggle storyboard that uses the token stops animating without touching the styles.
/// </summary>
[MarkupExtensionReturnType(typeof(Duration))]
public sealed class MotionDurationExtension : MarkupExtension
{
    public MotionDurationExtension()
    {
    }

    public MotionDurationExtension(double ms) => Ms = ms;

    public double Ms { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Duration(TimeSpan.FromMilliseconds(MotionPolicy.IsEnabled ? Ms : 0));
}
