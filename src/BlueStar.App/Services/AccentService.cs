using System.Windows;
using System.Windows.Media;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.Storage;

namespace BlueStar.App.Services;

/// <summary>An accent colour: its solid shades, the light shade for text, and the text drawn on top of it.</summary>
public sealed record AccentPreset(string Id, string NameKey, Color Base, Color Hover, Color Pressed, Color Text, Color OnAccent);

/// <summary>
/// The BLU accent colour. The theme's brushes are frozen and referenced with StaticResource, so the colour is painted
/// once at startup, before any view exists; a later change shows after a restart.
/// </summary>
public sealed class AccentService
{
    /// <summary>The first one is the free blue, exactly as in Themes/Colors.xaml.</summary>
    public static IReadOnlyList<AccentPreset> Presets { get; } =
    [
        new("blue", "String_BluAccentBlue", Rgb(0x1B90FF), Rgb(0x3B82F6), Rgb(0x1D4ED8), Rgb(0x7CC0FF), Colors.White),
        Colour("violet", "String_BluAccentViolet", 0xA78BFA, 0xC4B5FD, 0x9B7BF7),
        Colour("pink", "String_BluAccentPink", 0xF472B6, 0xF9A8D4, 0xEC68AC),
        Colour("cyan", "String_BluAccentCyan", 0x22D3EE, 0x67E8F9, 0x06B6D4),
        Colour("orange", "String_BluAccentOrange", 0xFB923C, 0xFDBA74, 0xF07F2A)
    ];

    public static AccentPreset Default => Presets[0];

    /// <summary>The preset this run is painted with.</summary>
    public static AccentPreset Applied { get; private set; } = Presets[0];

    private readonly IBluMembership _membership;
    private readonly AppSettingsService _settings;

    public AccentService(IBluMembership membership, AppSettingsService settings)
    {
        _membership = membership;
        _settings = settings;
    }

    private AccentPreset Saved => Presets.FirstOrDefault(p => p.Id == _settings.AccentId) ?? Default;

    /// <summary>The saved choice while the membership is active, otherwise blue. The choice itself is never cleared.</summary>
    public AccentPreset Effective(BluMembershipInfo membership) => membership.IsActive ? Saved : Default;

    /// <summary>As <see cref="Effective"/>, reading the licence only when something other than blue was chosen.</summary>
    public AccentPreset Current() => Saved == Default ? Default : Effective(_membership.GetCurrent());

    public Task SaveAsync(AccentPreset preset) => _settings.SetAccentAsync(preset.Id);

    /// <summary>Call before the first view is created. With blue nothing is touched.</summary>
    public void Apply(ResourceDictionary appResources)
    {
        Applied = Current();
        if (Applied == Default) return;

        var theme = appResources.MergedDictionaries.First(d => d.Contains("AccentColor"));
        var keys = theme.Keys.OfType<string>()
            .Where(k => k.StartsWith("Accent", StringComparison.Ordinal) || k == "ActiveBorderBrush")
            .ToList();
        foreach (var key in keys)
        {
            theme[key] = theme[key] switch
            {
                Color color => Map(color),
                SolidColorBrush brush => Frozen(Map(brush.Color)),
                var other => other
            };
        }

        theme["AccentOnBrush"] = Frozen(Applied.OnAccent);
        theme["AccentButtonTextBrush"] = Frozen(Applied.OnAccent);
    }

    /// <summary>Turns one of the blue theme's accent shades into the applied preset's, keeping its alpha.</summary>
    public static Color Map(Color color)
    {
        if (Applied == Default) return color;

        Color? shade = (color.R << 16 | color.G << 8 | color.B) switch
        {
            0x1B90FF => Applied.Base,
            0x3B82F6 => Applied.Hover,
            0x1D4ED8 or 0x2563EB => Applied.Pressed,
            0x7CC0FF => Applied.Text,
            _ => null
        };
        return shade is { } s ? Color.FromArgb(color.A, s.R, s.G, s.B) : color;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    // The colour presets are light, so dark text reads on every shade; their hover shade doubles as the text shade.
    private static AccentPreset Colour(string id, string nameKey, int main, int hover, int pressed) =>
        new(id, nameKey, Rgb(main), Rgb(hover), Rgb(pressed), Rgb(hover), Rgb(0x09090B));
}
