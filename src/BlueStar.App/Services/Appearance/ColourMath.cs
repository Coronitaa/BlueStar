using System.Globalization;
using System.Windows.Media;

namespace BlueStar.App.Services;

/// <summary>Colour maths for the BLU appearance: contrast, HSL shades, clamping and the derived surface tokens.</summary>
public static class ColourMath
{
    private static readonly Color Dark = Rgb(0x09090B);
    private static readonly Color MutedText = Rgb(0x8E8E9E);

    /// <summary>Background and surface may not be brighter than this relative luminance: keeps white text above 7:1 with room to lift.</summary>
    public const double MaxDarkLuminance = 0.0125;

    /// <summary>Brush key to the share of the way from Surface to white.</summary>
    private static readonly (string Key, double Lift)[] SurfaceLifts =
    [
        ("SurfaceInputBrush", 0.025), ("SurfaceInputFocusedBrush", 0.04), ("SurfaceCardHoverBrush", 0.045),
        ("CardHoverBackgroundBrush", 0.045), ("SurfaceCardElevatedBrush", 0.06)
    ];

    public static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>The text colour drawn on <paramref name="fill"/>: white or near-black, whichever reads better.</summary>
    public static Color OnColor(Color fill) => Contrast(Colors.White, fill) >= Contrast(Dark, fill) ? Colors.White : Dark;

    /// <summary>Hover and pressed are lighter and darker; the text shade is lightened until it reads 7:1 on the background.</summary>
    public static Shades Derive(Color baseColour, Color background)
    {
        var (h, s, l) = ToHsl(baseColour);
        var text = baseColour;
        for (var lightness = l; Contrast(text, background) < 7 && lightness < 0.97; lightness += 0.02)
            text = FromHsl(h, s, lightness);
        return new(baseColour, FromHsl(h, s, Math.Min(l + 0.08, 0.95)), FromHsl(h, s, Math.Max(l - 0.10, 0.05)), text,
            OnColor(baseColour));
    }

    /// <summary>Darkens a background or surface colour that is too bright for the dark theme; colours already dark come back unchanged.</summary>
    public static Color ClampDark(Color c)
    {
        var (h, s, l) = ToHsl(c);
        if (l <= 0.22 && Luminance(c) <= MaxDarkLuminance) return c;
        l = Math.Min(l, 0.22);
        var result = FromHsl(h, s, l);
        while (Luminance(result) > MaxDarkLuminance && l > 0)
        {
            l = Math.Max(0, l - 0.01);
            result = FromHsl(h, s, l);
        }
        return result;
    }

    /// <summary>
    /// Every surface token from the two base colours. Each is darkened if needed until muted text keeps 4.5:1 on it
    /// (the borders are lines, not text backgrounds, so they are not).
    /// </summary>
    public static IReadOnlyDictionary<string, Color> SurfaceTokens(Color background, Color surface, double border)
    {
        var e = Math.Clamp(border, 0, 1);
        var tokens = new Dictionary<string, Color>
        {
            ["BaseBackgroundBrush"] = background,
            ["TopBarBackgroundBrush"] = Lerp(background, surface, 0.27),
            ["SidebarBackgroundBrush"] = Lerp(background, surface, 0.45),
            ["SurfaceCardBrush"] = surface
        };
        foreach (var (key, lift) in SurfaceLifts) tokens[key] = Lerp(surface, Colors.White, lift);
        foreach (var key in tokens.Keys.ToList()) tokens[key] = Readable(tokens[key]);
        tokens["SubtleBorderBrush"] = Lerp(surface, Colors.White, 0.04 + 0.08 * e);
        tokens["StrongBorderBrush"] = Lerp(surface, Colors.White, 0.10 + 0.16 * e);
        return tokens;
    }

    private static Color Readable(Color c)
    {
        while (Contrast(MutedText, c) < 4.5 && c != Colors.Black) c = Lerp(c, Colors.Black, 0.1);
        return c;
    }

    /// <summary>WCAG 2.x contrast ratio, 1 to 21.</summary>
    public static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    public static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    public static Color Lerp(Color from, Color to, double t)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    /// <summary>"#RRGGBB" (or "RRGGBB") to a colour; null when it is anything else.</summary>
    public static Color? ParseHex(string? text)
    {
        var hex = text?.Trim().TrimStart('#');
        if (hex is not { Length: 6 } || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return null;
        return Rgb(rgb);
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, d = max - min;
        if (d == 0) return (0, 0, l);
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h / 6, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        double Channel(double t)
        {
            t = (t % 1 + 1) % 1;
            return t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }

        byte B(double v) => (byte)Math.Round(v * 255);
        return s == 0
            ? Color.FromRgb(B(l), B(l), B(l))
            : Color.FromRgb(B(Channel(h + 1.0 / 3)), B(Channel(h)), B(Channel(h - 1.0 / 3)));
    }
}
