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

    /// <summary>Pens and brushes of <see cref="Skin"/>; null while the skin has no ornaments.</summary>
    public SkinKit? Kit { get; private set; }

    /// <summary>The tiled overlay brush of the texture; null for none. One frozen instance per texture and accent.</summary>
    public Brush? TextureBrush { get; private set; }

    /// <summary>Bumped on every visible change; painters compare it.</summary>
    public int Generation { get; private set; }

    /// <summary>Returns true when the state changed.</summary>
    public bool Set(SkinSpec skin, Color accent, Color surface)
    {
        if (skin == Skin && accent == Accent && surface == Surface) return false;
        var textureChanged = skin.Texture != Skin.Texture || accent != Accent;
        Skin = skin;
        Accent = accent;
        Surface = surface;
        Kit = skin.HasOrnaments ? SkinKit.Build(skin, accent) : null;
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

    internal static SkinKit Build(SkinSpec skin, Color accent)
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
            Hard = B(hard)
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
            _ => new Size(8, 8)
        };
        var ink = new SolidColorBrush(texture == CardTexture.Grid
            ? Color.FromArgb(0x12, accent.R, accent.G, accent.B)
            : texture == CardTexture.Scanlines ? Color.FromArgb(0x20, 0, 0, 0) : Color.FromArgb(0x10, 255, 255, 255));
        ink.Freeze();
        void Dot(double x, double y, double w, double h) => group.Children.Add(new GeometryDrawing(ink, null, new RectangleGeometry(new Rect(x, y, w, h))));
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(tile))));
        switch (texture)
        {
            case CardTexture.Scanlines: Dot(0, 0, tile.Width, 1); break;
            case CardTexture.Grid: Dot(0, 0, tile.Width, 1); Dot(0, 0, 1, tile.Height); break;
            case CardTexture.Halftone: Dot(0, 0, 2, 2); Dot(4, 4, 2, 2); break; // diagonal lattice of tiny squares
            default: // grain: fixed pseudo-random specks
                var seed = 12345u;
                for (var i = 0; i < 48; i++)
                {
                    seed = seed * 1664525u + 1013904223u;
                    Dot(seed >> 8 & 63, seed >> 16 & 63, 1, 1);
                }
                break;
        }
        group.Freeze();
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(tile), ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(tile)
        };
        brush.Freeze();
        return brush;
    }
}
