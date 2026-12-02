using System.Windows.Media;

namespace BlueStar.App.Services;

/// <summary>A choice in one of the catalogs. <see cref="NameKey"/> is the localized display name.</summary>
public abstract record Choice(string Id, string NameKey);

/// <summary>A colour usable as primary (accent) or secondary (Play buttons). A user-picked colour outside the catalog has Id "custom".</summary>
public sealed record ColourChoice(string Id, string NameKey, Color Base) : Choice(Id, NameKey);

/// <summary>
/// An aspect, all dark. <see cref="Radius"/> scales the corner radii (0 square, 1 as classic, up to 1.6),
/// <see cref="Border"/> is the border emphasis 0..1, <see cref="Font"/> is null (Segoe UI), "mono", "serif", "rounded" or "condensed",
/// <see cref="Effect"/> is the backdrop effect id. The four colours are the defaults the user can override.
/// </summary>
public sealed record StyleChoice(string Id, string NameKey, Color Background, Color Surface, Color Primary, Color Secondary,
    string Effect, double Radius, double Border, string? Font, SkinSpec? Skin = null) : Choice(Id, NameKey)
{
    /// <summary>How cards and panels look in this style; classic is <see cref="SkinSpec.Plain"/>.</summary>
    public SkinSpec Skin { get; init; } = Skin ?? SkinSpec.Plain;
}

public enum CardFill { Solid, Gradient, Glass }
public enum CardBorder { Thin, None, Thick, Double, Glow, Neon, Dashed }
public enum CardShadow { None, Hard, Glow }
public enum CardCorner { Rounded, Ticks }
public enum CardHeader { None, TopBar, LeftBar, Underline }
public enum CardTexture { None, Scanlines, Grid, Grain, Halftone, Weave, Hex, Dots, Paper, Hatch, Brick }

/// <summary>
/// The card/panel traits of a style. Fill and border reach every Card through theme resources; shadow, corner ticks, header
/// accent and the double/dashed/glow lines are drawn by one cheap adorner on the big panels; texture is one app-wide overlay.
/// <see cref="Motif"/> names the illustrated corner/edge art of the style (see SkinMotifs), drawn by that same adorner.
/// </summary>
public sealed record SkinSpec(CardFill Fill = CardFill.Solid, CardBorder Border = CardBorder.Thin, CardShadow Shadow = CardShadow.None,
    CardCorner Corner = CardCorner.Rounded, CardHeader Header = CardHeader.None, CardTexture Texture = CardTexture.None,
    string? Motif = null)
{
    /// <summary>What the free classic style has: nothing to draw, nothing to repaint.</summary>
    public static SkinSpec Plain { get; } = new();

    public bool IsPlain => this == Plain;

    /// <summary>True when the adorner has something to paint on a panel.</summary>
    public bool HasOrnaments => Border is CardBorder.Double or CardBorder.Glow or CardBorder.Neon or CardBorder.Dashed
        || Shadow != CardShadow.None || Corner != CardCorner.Rounded || Header != CardHeader.None || Motif is not null;
}

/// <summary>Where the main navigation sits.</summary>
public sealed record LayoutChoice(string Id, string NameKey) : Choice(Id, NameKey);

/// <summary>A quick primary/secondary pair.</summary>
public sealed record ColourPreset(string Id, string NameKey, Color Primary, Color Secondary);

/// <summary>A colour with the shades the theme needs, all derived from the base.</summary>
public sealed record Shades(Color Base, Color Hover, Color Pressed, Color Text, Color OnBase);

/// <summary>The four colours of a style once overrides are merged and clamped.</summary>
public sealed record StyleColourSet(Color Primary, Color Secondary, Color Background, Color Surface);

/// <summary>What one run shows; <see cref="Effect"/> is the backdrop effect id of the style.</summary>
public sealed record Appearance(ColourChoice Primary, ColourChoice Secondary, StyleChoice Style, LayoutChoice Layout,
    Color Background, Color Surface)
{
    public string Effect => Style.Effect;
}
