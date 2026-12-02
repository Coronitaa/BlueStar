using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace BlueStar.App.Services;

/// <summary>
/// The skin in force right now, plus the frozen pens and brushes the card adorner and the texture overlay paint with.
/// Views bind to the singleton <see cref="Current"/> (it exists before the service runs, holding the plain classic skin);
/// <see cref="Set"/> raises <see cref="PropertyChanged"/> only when something visible changed.
/// </summary>
public sealed class SkinState : INotifyPropertyChanged
{
    public static SkinState Current { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public SkinSpec Skin { get; private set; } = SkinSpec.Plain;
    public Color Accent { get; private set; } = Color.FromRgb(0x1B, 0x90, 0xFF);
    public Color Surface { get; private set; } = Color.FromRgb(0x16, 0x16, 0x1B);
    public Color Secondary { get; private set; } = Color.FromRgb(0x14, 0xB8, 0xA6);

    /// <summary>Pens and brushes of <see cref="Skin"/>; null while the skin has no ornaments.</summary>
    public SkinKit? Kit { get; private set; }

    /// <summary>The tiled overlay brush of the texture; null for none. One frozen instance per texture and accent.</summary>
    public Brush? TextureBrush { get; private set; }

    /// <summary>Bumped on every visible change; painters compare it.</summary>
    public int Generation { get; private set; }

    /// <summary>Returns true when the state changed.</summary>
    public bool Set(SkinSpec skin, Color accent, Color surface, Color? secondary = null)
    {
        var second = secondary ?? Secondary;
        if (skin == Skin && accent == Accent && surface == Surface && second == Secondary) return false;
        var textureChanged = skin.Texture != Skin.Texture || accent != Accent;
        Skin = skin;
        Accent = accent;
        Surface = surface;
        Secondary = second;
        Kit = skin.HasOrnaments ? SkinKit.Build(skin, accent, second, surface) : null;
        if (textureChanged) TextureBrush = SkinTextures.Create(skin.Texture, accent);
        Generation++;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        return true;
    }
}

/// <summary>Frozen drawing tools of one skin and accent.</summary>
public sealed class SkinKit
{
    public required Pen Line { get; init; }
    public required Pen Inner { get; init; }
    public required Pen Glow1 { get; init; }
    public required Pen Glow2 { get; init; }
    public required Pen Dash { get; init; }
    public required Pen Tick { get; init; }
    public required Brush Bar { get; init; }
    public required Brush Hard { get; init; }

    /// <summary>The illustrated art of the skin's motif and the colours it paints with; null without a motif.</summary>
    internal MotifDraw? Motif { get; private init; }
    internal MotifPalette Palette { get; private init; } = new(Colors.White, Colors.White, Colors.Black);

    internal static SkinKit Build(SkinSpec skin, Color accent, Color secondary, Color surface)
    {
        static Pen P(Color c, double w, DashStyle? dash = null)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            var p = new Pen(b, w) { DashStyle = dash ?? DashStyles.Solid, StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
            p.Freeze();
            return p;
        }
        static Brush B(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
        static Color A(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        var hard = skin.Shadow == CardShadow.Hard ? Color.FromArgb(0xE0, 0, 0, 0) : A(accent, 0x30);
        return new SkinKit
        {
            Line = P(accent, 1),
            Inner = P(A(accent, 0x70), 1),
            Glow1 = P(A(accent, 0x38), 2),
            Glow2 = P(A(accent, 0x16), 2),
            Dash = P(A(accent, 0xA0), 1, new DashStyle([3, 3], 0)),
            Tick = P(accent, 2),
            Bar = B(accent),
            Hard = B(hard),
            Motif = SkinMotifs.Get(skin.Motif),
            Palette = new MotifPalette(accent, secondary, surface)
        };
    }
}

/// <summary>Tiled overlay textures: tiny, frozen, shared by the whole window, never animated.</summary>
internal static class SkinTextures
{
    public static Brush? Create(CardTexture texture, Color accent)
    {
        if (texture == CardTexture.None) return null;
        var group = new DrawingGroup();
        var tile = texture switch
        {
            CardTexture.Scanlines => new Size(4, 3),
            CardTexture.Grid => new Size(28, 28),
            CardTexture.Grain => new Size(64, 64),
            CardTexture.Weave => new Size(8, 8),
            CardTexture.Hex => new Size(30, 17.32),
            CardTexture.Dots => new Size(12, 12),
            CardTexture.Paper => new Size(128, 128),
            CardTexture.Hatch => new Size(8, 8),
            CardTexture.Brick => new Size(48, 24),
            _ => new Size(8, 8)
        };
        var tinted = texture is CardTexture.Grid or CardTexture.Hex or CardTexture.Dots or CardTexture.Brick;
        var ink = new SolidColorBrush(tinted
            ? Color.FromArgb(texture == CardTexture.Grid ? (byte)0x12 : (byte)0x14, accent.R, accent.G, accent.B)
            : texture == CardTexture.Scanlines ? Color.FromArgb(0x20, 0, 0, 0)
            : texture == CardTexture.Weave ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x10, 255, 255, 255));
        ink.Freeze();
        void Dot(double x, double y, double w, double h) => group.Children.Add(new GeometryDrawing(ink, null, new RectangleGeometry(new Rect(x, y, w, h))));
        void Seg(double x0, double y0, double x1, double y1)
        {
            var pen = new Pen(ink, 1);
            pen.Freeze();
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(x0, y0), new Point(x1, y1))));
        }
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(tile))));
        switch (texture)
        {
            case CardTexture.Scanlines: Dot(0, 0, tile.Width, 1); break;
            case CardTexture.Grid: Dot(0, 0, tile.Width, 1); Dot(0, 0, 1, tile.Height); break;
            case CardTexture.Halftone: Dot(0, 0, 2, 2); Dot(4, 4, 2, 2); break; // diagonal lattice of tiny squares
            case CardTexture.Weave: Dot(0, 0, 4, 4); Dot(4, 4, 4, 4); break; // carbon-fibre checks
            case CardTexture.Dots: Dot(5, 5, 2, 2); break;
            case CardTexture.Hatch: Seg(0, 8, 8, 0); break;
            case CardTexture.Hex: // honeycomb: three strokes per cell
                Seg(0, 8.66, 7.5, 0); Seg(7.5, 0, 22.5, 0); Seg(22.5, 0, 30, 8.66); Seg(30, 8.66, 22.5, 17.32); Seg(0, 8.66, 7.5, 17.32); break;
            case CardTexture.Brick:
                Dot(0, 0, tile.Width, 1); Dot(0, 12, tile.Width, 1); Dot(0, 0, 1, 12); Dot(24, 12, 1, 12); break;
            case CardTexture.Paper: // fibres: uniform 128x128 tile wrapped across boundaries so no gaps or grid seams appear
            {
                var seed = 777u;
                for (var i = 0; i < 72; i++)
                {
                    seed = seed * 1664525u + 1013904223u;
                    double x = (seed >> 8) & 127, y = (seed >> 16) & 127;
                    double dx = ((seed >> 4) & 7) + 4, dy = (int)((seed >> 12) & 3) - 1;
                    for (var ox = -128; ox <= 128; ox += 128)
                        for (var oy = -128; oy <= 128; oy += 128)
                        {
                            double sx = x + ox, sy = y + oy, ex = sx + dx, ey = sy + dy;
                            if (Math.Max(sx, ex) >= 0 && Math.Min(sx, ex) <= 128 && Math.Max(sy, ey) >= 0 && Math.Min(sy, ey) <= 128)
                                Seg(sx + 0.5, sy + 0.5, ex + 0.5, ey + 0.5);
                        }
                }
                break;
            }
            default: // grain: fixed pseudo-random specks
                var s2 = 12345u;
                for (var i = 0; i < 48; i++)
                {
                    s2 = s2 * 1664525u + 1013904223u;
                    Dot(s2 >> 8 & 63, s2 >> 16 & 63, 1, 1);
                }
                break;
        }
        group.Freeze();
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(tile), ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(tile)
        };
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        RenderOptions.SetCacheInvalidationThresholdMinimum(brush, 0.5);
        RenderOptions.SetCacheInvalidationThresholdMaximum(brush, 2);
        brush.Freeze();
        return brush;
    }
}
