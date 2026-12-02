using System.Windows.Media;
using static BlueStar.App.Services.ColourMath;

namespace BlueStar.App.Services;

/// <summary>The style, layout, colour and preset catalogs. Palettes are dark: background and surface stay under <see cref="ColourMath.MaxDarkLuminance"/>.</summary>
public static class StyleCatalog
{
    public static IReadOnlyList<ColourChoice> Colours { get; } =
    [
        new("blue", "String_BluAccentBlue", Rgb(0x1B90FF)),
        new("aqua", "String_BluAccentAqua", Rgb(0x14B8A6)),
        new("violet", "String_BluAccentViolet", Rgb(0xA78BFA)),
        new("pink", "String_BluAccentPink", Rgb(0xF472B6)),
        new("cyan", "String_BluAccentCyan", Rgb(0x22D3EE)),
        new("orange", "String_BluAccentOrange", Rgb(0xFB923C)),
        new("red", "String_BluAccentRed", Rgb(0xF87171)),
        new("gold", "String_BluAccentGold", Rgb(0xFACC15)),
        new("lime", "String_BluAccentLime", Rgb(0xA3E635)),
        new("rosegold", "String_BluAccentRoseGold", Rgb(0xE8A598)),
        new("mono", "String_BluAccentMono", Rgb(0xD4D4D8))
    ];

    private static StyleChoice S(string id, int bg, int surface, int primary, int secondary, string effect, double radius,
        double border, string? font = null, SkinSpec? skin = null) =>
        new(id, "String_BluStyle" + char.ToUpperInvariant(id[0]) + id[1..], Rgb(bg), Rgb(surface), Rgb(primary), Rgb(secondary),
            effect, radius, border, font, skin);

    private static SkinSpec K(CardFill fill = CardFill.Solid, CardBorder border = CardBorder.Thin, CardShadow shadow = CardShadow.None,
        CardCorner corner = CardCorner.Rounded, CardHeader header = CardHeader.None, CardTexture texture = CardTexture.None,
        string? motif = null) =>
        new(fill, border, shadow, corner, header, texture, motif);

    // Each style's Effect is its own id: the backdrop draws that style's illustrated scene (Controls/Scenes), and
    // its Skin.Motif is the corner/edge art of its cards (SkinMotifs). Unknown effect ids fall back to the generic effects.
    public static IReadOnlyList<StyleChoice> Styles { get; } =
    [
        S("classic", 0x0B0B0E, 0x16161B, 0x1B90FF, 0x14B8A6, "none", 1.0, 0.5),
        S("oled", 0x000000, 0x0A0A0A, 0x1B90FF, 0x14B8A6, "none", 1.0, 0.4, null, K(header: CardHeader.Underline, motif: "oled")),
        S("abyss", 0x070B14, 0x0F1626, 0x22D3EE, 0xA78BFA, "abyss", 1.0, 0.5, "rounded", K(CardFill.Glass, CardBorder.Glow, motif: "abyss")),
        S("coffee", 0x120D0A, 0x1D1511, 0xE0A060, 0xC97B4A, "coffee", 1.1, 0.5, "humanist", K(CardFill.Gradient, texture: CardTexture.Paper, motif: "coffee")),
        S("slate", 0x0F1215, 0x181D22, 0x60A5FA, 0xA3E635, "slate", 0.9, 0.6, "geometric", K(border: CardBorder.Thick, header: CardHeader.LeftBar, texture: CardTexture.Brick, motif: "slate")),
        S("aurora", 0x0A0E12, 0x141826, 0xA78BFA, 0x22D3EE, "aurora", 1.2, 0.4, "rounded", K(CardFill.Glass, header: CardHeader.TopBar, motif: "aurora")),
        S("crimson", 0x110A0C, 0x1C1013, 0xF87171, 0xE8A598, "crimson", 1.0, 0.5, "classical", K(CardFill.Gradient, CardBorder.Double, texture: CardTexture.Grain, motif: "crimson")),
        S("neon", 0x07040F, 0x120A1F, 0xFF28D2, 0x00EBFF, "neon", 1.2, 0.8, "geometric", K(CardFill.Glass, CardBorder.Neon, CardShadow.Glow, motif: "neon")),
        S("cyberpunk", 0x0A0A10, 0x14141C, 0xFFE600, 0x00BEB4, "cyberpunk", 0.5, 0.7, "condensed", K(border: CardBorder.Thin, texture: CardTexture.Scanlines, motif: "cyberpunk")),
        S("retrowave", 0x0D0716, 0x1A0F2A, 0xFF46BE, 0x783CE6, "retrowave", 0.8, 0.6, "rounded", K(CardFill.Gradient, CardBorder.Neon, texture: CardTexture.Grid, motif: "retrowave")),
        S("terminal", 0x030803, 0x0A130A, 0x3DFF72, 0x9AFFB0, "terminal", 0.25, 0.7, "mono", K(border: CardBorder.Dashed, texture: CardTexture.Scanlines, motif: "terminal")),
        S("matrix", 0x000A03, 0x051207, 0x00E54B, 0x9AFFB0, "matrix", 0.2, 0.6, "mono", K(CardFill.Glass, CardBorder.Neon, texture: CardTexture.Grain, motif: "matrix")),
        S("steampunk", 0x14100A, 0x211A10, 0xC58A3C, 0xB87333, "steampunk", 0.6, 0.7, "slab", K(CardFill.Gradient, CardBorder.Double, texture: CardTexture.Grain, motif: "steampunk")),
        S("space", 0x05060F, 0x0D1020, 0x8B9CFF, 0xC084FC, "space", 1.2, 0.4, "geometric", K(CardFill.Glass, CardBorder.Glow, texture: CardTexture.Grain, motif: "space")),
        S("blackglass", 0x08090B, 0x12141A, 0xB4C0D0, 0x7C8CA0, "blackglass", 1.5, 0.3, null, K(CardFill.Glass, motif: "blackglass")),
        S("inferno", 0x120605, 0x1F0D09, 0xFF5A1F, 0xFFB020, "inferno", 0.9, 0.6, null, K(CardFill.Gradient, CardBorder.Glow, texture: CardTexture.Grain, motif: "inferno")),
        S("blueprint", 0x061428, 0x0A1C38, 0x7DD3FC, 0xE0F2FE, "blueprint", 0.3, 1.0, "mono", K(border: CardBorder.Dashed, texture: CardTexture.Grid, motif: "blueprint")),
        S("goldluxury", 0x0B0A07, 0x17140D, 0xD4AF37, 0xE8D48A, "goldluxury", 0.7, 0.8, "classical", K(CardFill.Gradient, CardBorder.Double, texture: CardTexture.Paper, motif: "goldluxury")),
        S("vaporwave", 0x0E0A1E, 0x1A1230, 0xFF71CE, 0x01CDFE, "vaporwave", 1.0, 0.5, "rounded", K(CardFill.Gradient, CardBorder.Neon, texture: CardTexture.Scanlines, motif: "vaporwave")),
        S("frost", 0x0A1219, 0x101D27, 0x9AE0FF, 0xBFE9FF, "frost", 1.3, 0.5, "rounded", K(CardFill.Glass, texture: CardTexture.Grain, motif: "frost")),
        S("sakura", 0x140A10, 0x21131B, 0xF9A8D4, 0xFFC8DD, "sakura", 1.6, 0.4, "rounded", K(CardFill.Gradient, shadow: CardShadow.Glow, texture: CardTexture.Paper, motif: "sakura")),
        S("brutalist", 0x0A0A0A, 0x141414, 0xFFD60A, 0xFF4D4D, "brutalist", 0.0, 1.0, "condensed", K(border: CardBorder.Thick, shadow: CardShadow.Hard, header: CardHeader.LeftBar, motif: "brutalist")),
        S("holographic", 0x08091A, 0x12142A, 0x80D8FF, 0xE879F9, "holographic", 1.4, 0.4, null, K(CardFill.Glass, CardBorder.Neon, texture: CardTexture.Hex, motif: "holographic")),
        S("lavalamp", 0x12060F, 0x200C1C, 0xFF7A59, 0xC77DFF, "lavalamp", 1.6, 0.4, "rounded", K(CardFill.Gradient, shadow: CardShadow.Glow, motif: "lavalamp")),
        S("tactical", 0x0A0D0A, 0x131813, 0x9BD04A, 0xF59E0B, "tactical", 0.3, 0.9, "condensed", K(border: CardBorder.Thick, header: CardHeader.LeftBar, texture: CardTexture.Hex, motif: "tactical")),
        S("storm", 0x0A0E14, 0x131A24, 0x7FA8D6, 0x94A3B8, "storm", 0.9, 0.6, "geometric", K(CardFill.Gradient, texture: CardTexture.Grain, motif: "storm"))
    ];

    /// <summary>Layout ids double as the values <c>MainViewModel.ShellLayout</c> exposes to the XAML.</summary>
    public static IReadOnlyList<LayoutChoice> Layouts { get; } =
        new[] { "classic", "modern", "right", "wide", "top", "bottom", "bigpicture", "floating", "compact" }
            .Select(id => new LayoutChoice(id, "String_BluLayout" + char.ToUpperInvariant(id[0]) + id[1..])).ToList();

    /// <summary>Quick primary/secondary pairs.</summary>
    public static IReadOnlyList<ColourPreset> Presets { get; } =
    [
        P("sunset", 0xFF8A28, 0xFF4696), P("ocean", 0x14C8BE, 0x286EFF), P("aurora", 0x3CEB96, 0x9664FF),
        P("goldblack", 0xF0BE32, 0x5A5A66), P("bloodash", 0xC81824, 0x78787E), P("mintlilac", 0x78EBBE, 0xBEA0FF),
        P("neon", 0xFF28D2, 0x00EBFF), P("fire", 0xEB281E, 0xFFD232), P("royal", 0x8250E6, 0xFAC83C),
        P("synthwave", 0xFF46BE, 0x783CE6), P("candy", 0xFF78BE, 0x6ECDFF), P("coffee", 0x825434, 0xF0E1C3),
        P("cherrycream", 0xD21E46, 0xFFF0D7), P("toxic", 0xA0FF1E, 0x9632D2), P("rosegold", 0xE6968C, 0xF5D2AA),
        P("cyber", 0xFFE600, 0x00BEB4)
    ];

    private static ColourPreset P(string id, int primary, int secondary) =>
        new(id, "String_BluPreset" + char.ToUpperInvariant(id[0]) + id[1..], Rgb(primary), Rgb(secondary));

    /// <summary>The font family of a style's <see cref="StyleChoice.Font"/> id, using only fonts that ship with Windows 10/11.</summary>
    public static FontFamily? FontFamilyOf(string? font) => font switch
    {
        "mono" => new FontFamily("Cascadia Mono, Consolas, Courier New"),
        "serif" => new FontFamily("Georgia, Times New Roman"),
        "rounded" => new FontFamily("Segoe UI Variable Display, Nirmala UI, Segoe UI"),
        "condensed" => new FontFamily("Bahnschrift SemiCondensed, Bahnschrift, Segoe UI"),
        "humanist" => new FontFamily("Candara, Corbel, Segoe UI"),
        "slab" => new FontFamily("Rockwell, Sitka Text, Cambria, Georgia"),
        "classical" => new FontFamily("Palatino Linotype, Book Antiqua, Georgia"),
        "geometric" => new FontFamily("Bahnschrift, Segoe UI"),
        _ => null
    };
}
