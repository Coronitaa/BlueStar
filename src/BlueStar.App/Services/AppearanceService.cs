using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.Storage;

namespace BlueStar.App.Services;

/// <summary>
/// The BLU appearance: style (with four editable colours), layout and animations. The theme's brushes stay unfrozen and
/// are referenced with StaticResource, so <see cref="ApplyLive(Appearance)"/> changes their Color in place and colours,
/// surfaces, font and layout follow at once. Corner radii are structs and are only painted at startup.
/// </summary>
public sealed class AppearanceService
{
    private static readonly string[] SlotKeys = ["primary", "secondary", "background", "surface"];

    public static IReadOnlyList<ColourChoice> Colours => StyleCatalog.Colours;
    public static IReadOnlyList<StyleChoice> Styles => StyleCatalog.Styles;
    public static IReadOnlyList<LayoutChoice> Layouts => StyleCatalog.Layouts;
    public static IReadOnlyList<ColourPreset> Presets => StyleCatalog.Presets;

    /// <summary>What everyone gets: classic style with blue and aqua, classic layout.</summary>
    public static Appearance Free { get; } = new(Colours[0], Colours[1], Styles[0], Layouts[0], Styles[0].Background, Styles[0].Surface);

    /// <summary>What this run is painted with (colours, style, effect). The layout part only says what was chosen at startup; see <see cref="LayoutId"/>.</summary>
    public static Appearance Applied { get; private set; } = Free;

    private readonly IBluMembership _membership;
    private readonly AppSettingsService _settings;
    private bool _isMember;

    public AppearanceService(IBluMembership membership, AppSettingsService settings)
    {
        _membership = membership;
        _settings = settings;
    }

    /// <summary>The layout in force now; it changes live.</summary>
    public string LayoutId { get; private set; } = Free.Layout.Id;

    public event EventHandler? LayoutChanged;

    /// <summary>Raised, only on change, by <see cref="NotifyMembership"/>.</summary>
    public event Action<bool>? MembershipChanged;

    public event EventHandler? AnimationsChanged;

    /// <summary>Tells listeners (title bar tag) whether the membership is active; raises only when the value changed since the last call.</summary>
    public void NotifyMembership(bool isActive)
    {
        if (_isMember == isActive) return;
        _isMember = isActive;
        MembershipChanged?.Invoke(isActive);
    }

    public bool AnimationsEnabled => _settings.AnimationsEnabled;

    public async Task SaveAnimationsAsync(bool enabled)
    {
        await _settings.SetAnimationsEnabledAsync(enabled).ConfigureAwait(false);
        AnimationsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The saved choices while the membership is active, otherwise the free ones. Saved choices are never cleared.</summary>
    public Appearance Effective(BluMembershipInfo membership) => Resolve(membership.IsActive);

    /// <summary>As <see cref="Effective"/>, reading the licence only when something other than free was chosen.</summary>
    public Appearance Current() => Resolve(true) == Free ? Free : Resolve(_membership.GetCurrent().IsActive);

    private Appearance Resolve(bool member)
    {
        if (!member) return Free;
        MigrateLegacy();
        var style = Pick(Styles, _settings.StyleId, Free.Style);
        var c = ResolveColours(style);
        return new(Named(c.Primary), Named(c.Secondary), style, Pick(Layouts, _settings.LayoutId, Free.Layout), c.Background, c.Surface);
    }

    // Unknown ids (older or newer files) mean free.
    private static T Pick<T>(IReadOnlyList<T> list, string? id, T free) where T : Choice =>
        list.FirstOrDefault(c => c.Id == id) ?? free;

    private static ColourChoice Named(Color c) => Colours.FirstOrDefault(x => x.Base == c) ?? new("custom", string.Empty, c);

    // The old single accent / secondary ids become overrides of the saved style, once.
    private void MigrateLegacy() => _settings.MigrateLegacyColours(
        id => Colours.FirstOrDefault(c => c.Id == id && c != Free.Primary) is { } c ? ColourMath.ToHex(c.Base) : null,
        id => Colours.FirstOrDefault(c => c.Id == id && c != Free.Secondary) is { } c ? ColourMath.ToHex(c.Base) : null);

    /// <summary>The style's four colours: defaults merged with the user's overrides, background and surface clamped dark.</summary>
    public StyleColourSet ResolveColours(StyleChoice style)
    {
        var o = OverrideOf(style.Id);
        Color Pickc(string key, string? hex, Color fallback) =>
            _live.TryGetValue((style.Id, key), out var live) ? live : ColourMath.ParseHex(hex) ?? fallback;
        return new(Pickc("primary", o?.Primary, style.Primary), Pickc("secondary", o?.Secondary, style.Secondary),
            ColourMath.ClampDark(Pickc("background", o?.Background, style.Background)), ColourMath.ClampDark(Pickc("surface", o?.Surface, style.Surface)));
    }

    public StyleColourOverride? OverrideOf(string styleId) => _settings.StyleColours.GetValueOrDefault(styleId);

    /// <summary>Saves one colour of a style ("primary", "secondary", "background" or "surface"); null clears it. Background and surface are stored clamped.</summary>
    public Task SetColourAsync(string styleId, string key, Color? colour)
    {
        _live.TryRemove((styleId, key), out _);
        var hex = colour is { } c ? ColourMath.ToHex(key is "background" or "surface" ? ColourMath.ClampDark(c) : c) : null;
        var old = OverrideOf(styleId) ?? new StyleColourOverride();
        return _settings.SetStyleColoursAsync(styleId, key switch
        {
            "primary" => old with { Primary = hex },
            "secondary" => old with { Secondary = hex },
            "background" => old with { Background = hex },
            "surface" => old with { Surface = hex },
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, $"Expected one of {string.Join(", ", SlotKeys)}")
        });
    }

    public Task ResetColoursAsync(string styleId)
    {
        foreach (var k in SlotKeys) _live.TryRemove((styleId, k), out _);
        return _settings.SetStyleColoursAsync(styleId, null);
    }

    public Task SaveStyleAsync(string id) => _settings.SetStyleAsync(id);
    public Task SaveLayoutAsync(string id) => _settings.SetLayoutAsync(id);

    /// <summary>Moves the live layout; raises <see cref="LayoutChanged"/> only when it differs.</summary>
    public void ShowLayout(string id)
    {
        if (id == LayoutId) return;
        LayoutId = id;
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Call before the first view is created: captures the theme's original colours, makes its brushes live and paints.</summary>
    public void Apply(ResourceDictionary appResources)
    {
        var theme = appResources.MergedDictionaries.First(d => d.Contains("AccentColor"));
        if (!ReferenceEquals(theme, _theme)) Capture(theme, appResources);
        var now = Current();
        StartupRadius = now.Style.Radius;
        ShowLayout(now.Layout.Id);
        ApplyLive(now);
        if (now.Style.Radius != Free.Style.Radius) ScaleRadii(theme, now.Style.Radius);
    }

    /// <summary>The corner scale this run's radii were painted with; a different one needs a restart.</summary>
    public static double StartupRadius { get; private set; } = Free.Style.Radius;

    /// <summary>Bumped by every <see cref="ApplyLive(Appearance)"/> that changed something; cached converter brushes compare it.</summary>
    public static int Generation { get; private set; }

    /// <summary>Raised on the UI thread after the live theme changed.</summary>
    public static event EventHandler? AppliedChanged;

    /// <summary>Paints the saved choices (as <see cref="Current"/> would) onto the live theme.</summary>
    public void ApplyLive(bool isMember) => ApplyLive(Resolve(isMember));

    /// <summary>
    /// Idempotent: every tracked colour is computed from its original value, never from the current one. Brushes keep
    /// their instance and only get a new Color, so StaticResource consumers follow. Does nothing before <see cref="Apply"/>.
    /// Colours of a style being edited (<see cref="ShowLive"/>) count before they are saved.
    /// </summary>
    public void ApplyLive(Appearance now)
    {
        if (_theme is not { } theme || _fontHost is not { } fontHost) return;
        var primary = ColourMath.Derive(now.Primary.Base, now.Surface);
        var secondary = ColourMath.Derive(now.Secondary.Base, now.Surface);
        var freePrimary = now.Primary == Free.Primary;
        var freeSecondary = now.Secondary == Free.Secondary;
        var surfaces = now.Background != Free.Background || now.Surface != Free.Surface || now.Style.Border != Free.Style.Border
            ? ColourMath.SurfaceTokens(now.Background, now.Surface, now.Style.Border) : null;

        foreach (var (key, original) in _original)
        {
            Color target;
            if (surfaces is not null && surfaces.TryGetValue(key, out var s)) target = s;
            else if (key is "PlayOnBrush" or "PlayHoverOnBrush" or "PlayPressedOnBrush")
                target = freeSecondary ? original : ColourMath.OnColor(key == "PlayOnBrush" ? secondary.Base : key == "PlayHoverOnBrush" ? secondary.Hover : secondary.Pressed);
            else if (key is "AccentOnBrush" or "AccentButtonTextBrush" or "AccentHoverOnBrush" or "AccentPressedOnBrush")
                target = freePrimary ? original : ColourMath.OnColor(key == "AccentHoverOnBrush" ? primary.Hover : key == "AccentPressedOnBrush" ? primary.Pressed : primary.Base);
            else if (key.StartsWith("Play", StringComparison.Ordinal)) target = freeSecondary ? original : Remap(original, AquaShades, secondary);
            else if (key.StartsWith("Accent", StringComparison.Ordinal) || key == "ActiveBorderBrush")
                target = freePrimary ? original : Remap(original, BlueShades, primary);
            else target = original; // a surface key back to the theme's own value
            Paint(theme, key, target);
        }

        var font = StyleCatalog.FontFamilyOf(now.Style.Font) ?? _originalFont;
        if (font is not null && !Equals(fontHost["MainFontFamily"], font)) fontHost["MainFontFamily"] = font;

        ApplySkin(theme, now);

        var changed = now != Applied;
        Applied = now;
        if (!changed) return;
        Generation++;
        AppliedChanged?.Invoke(this, EventArgs.Empty);
    }

    private Brush? _skinFill0, _skinBorder0;
    private (SkinSpec Skin, Color Accent, Color Secondary, Color Surface)? _skinKey;
    private ResourceDictionary? _theme;
    private ResourceDictionary? _fontHost;
    private FontFamily? _originalFont;
    private readonly Dictionary<string, Color> _original = [];
    private readonly ConcurrentDictionary<(string Style, string Key), Color> _live = new();

    /// <summary>Uses a colour of a style that is being edited before it is saved (until saved, reset or <see cref="ClearLive"/>).</summary>
    public void ShowLive(string styleId, string key, Color colour) => _live[(styleId, key)] = colour;

    public void ClearLive() => _live.Clear();

    // Remembers every colour the live theme will move, and replaces frozen brushes by unfrozen ones once, before any view
    // holds them: a StaticResource keeps the instance it found, so only changing its Color reaches the screen.
    private void Capture(ResourceDictionary theme, ResourceDictionary appResources)
    {
        _theme = theme;
        _fontHost = appResources.MergedDictionaries.FirstOrDefault(d => d.Contains("MainFontFamily")) ?? appResources;
        _originalFont = _fontHost["MainFontFamily"] as FontFamily;
        _skinFill0 = theme["SkinCardFill"] as Brush;
        _skinBorder0 = theme["SkinCardBorder"] as Brush;
        _skinKey = null;
        _original.Clear();
        Palette.Reset();
        var keys = theme.Keys.OfType<string>().Where(k => k.StartsWith("Accent", StringComparison.Ordinal)
            || k.StartsWith("Play", StringComparison.Ordinal) || k == "ActiveBorderBrush")
            .Concat(ColourMath.SurfaceTokens(Free.Background, Free.Surface, Free.Style.Border).Keys).Distinct().ToList();
        foreach (var key in keys)
        {
            switch (theme[key])
            {
                case Color c:
                    _original[key] = c;
                    break;
                case SolidColorBrush brush:
                    _original[key] = brush.Color; // the XAML FallbackValue until painted
                    break;
            }
        }
    }

    // Paints the card skin: classic puts the theme's own brush instances back (identical to before skins existed);
    // the others swap in a fill gradient, a border brush and thickness that every Card/SkinnedCard resolves with DynamicResource.
    private void ApplySkin(ResourceDictionary theme, Appearance now)
    {
        if (_skinFill0 is null || _skinBorder0 is null) return;
        var skin = now.Style.Skin;
        var key = (skin, now.Primary.Base, now.Secondary.Base, now.Surface);
        if (_skinKey == key) return;
        _skinKey = key;
        var accent = now.Primary.Base;
        theme["SkinCardFill"] = skin.Fill == CardFill.Solid ? _skinFill0 : SkinFillBrush(skin.Fill, now.Surface);
        theme["SkinCardBorder"] = skin.Border switch
        {
            CardBorder.Thin => _skinBorder0,
            CardBorder.Glow => Frozen(Color.FromArgb(0x90, accent.R, accent.G, accent.B)),
            CardBorder.Neon => Frozen(accent),
            CardBorder.None => Brushes.Transparent,
            _ => theme["StrongBorderBrush"]
        };
        theme["SkinCardBorderThickness"] = new Thickness(skin.Border switch { CardBorder.None => 0, CardBorder.Thick => 2, _ => 1 });
        SkinState.Current.Set(skin, accent, now.Surface, now.Secondary.Base);
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    internal static Brush SkinFillBrush(CardFill fill, Color surface)
    {
        var lit = ColourMath.Lerp(surface, Colors.White, fill == CardFill.Glass ? 0.09 : 0.07);
        static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        var brush = fill == CardFill.Glass
            ? new LinearGradientBrush(new GradientStopCollection
            {
                new(Alpha(lit, 0xE0), 0), new(Alpha(surface, 0xD2), 0.4), new(Alpha(surface, 0xC8), 1)
            }, 90)
            : new LinearGradientBrush(lit, surface, 90);
        brush.Freeze();
        return brush;
    }

    /// <summary>Colours of the bound theme brushes (see <see cref="ThemePalette"/>).</summary>
    public static ThemePalette Palette { get; } = new();

    private static void Paint(ResourceDictionary theme, string key, Color colour)
    {
        switch (theme[key])
        {
            case Color c when c != colour: theme[key] = colour; break;
            case SolidColorBrush: Palette[key] = colour; break;
        }
    }

    // RadiusPill stays a pill.
    private static void ScaleRadii(ResourceDictionary theme, double scale)
    {
        foreach (var key in new[] { "RadiusXs", "RadiusSm", "RadiusMd", "RadiusLg", "RadiusXl" })
            if (theme[key] is CornerRadius r)
                theme[key] = new CornerRadius(Math.Round(r.TopLeft * scale, 1));
    }

    // The theme's own shades of the free primary (blue) and secondary (aqua), in the order of Shades.
    private static readonly int[] BlueShades = [0x1B90FF, 0x3B82F6, 0x1D4ED8, 0x2563EB, 0x7CC0FF];
    private static readonly int[] AquaShades = [0x14B8A6, 0x2DD4BF, 0x0D9488];

    private static Color Remap(Color color, int[] from, Shades to)
    {
        Color[] targets = [to.Base, to.Hover, to.Pressed, to.Pressed, to.Text];
        var index = Array.IndexOf(from, color.R << 16 | color.G << 8 | color.B);
        return index < 0 ? color : Color.FromArgb(color.A, targets[index].R, targets[index].G, targets[index].B);
    }

    /// <summary>Turns one of the blue theme's accent shades into the applied primary's, keeping its alpha.</summary>
    public static Color Map(Color color) =>
        Applied.Primary == Free.Primary ? color : Remap(color, BlueShades, ColourMath.Derive(Applied.Primary.Base, Applied.Surface));

    public static Color OnColor(Color fill) => ColourMath.OnColor(fill);
    public static Shades Derive(Color baseColour, Color background) => ColourMath.Derive(baseColour, background);
    public static double Contrast(Color a, Color b) => ColourMath.Contrast(a, b);
}
