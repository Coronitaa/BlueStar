using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BlueStar.App.Services;
using BlueStar.Core.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

/// <summary>One choice in the BLU card: a colour, a style or a layout, with the colours its preview shows.</summary>
public sealed class AppearanceOption : ObservableObject
{
    private readonly Func<string> _name;
    private readonly Action<AppearanceOption> _chosen;
    private bool _isSelected;
    private bool _isLocked;
    private readonly SkinSpec? _skin;

    public AppearanceOption(Choice choice, bool isFree, Func<string> name, Action<AppearanceOption> chosen,
        Color? primary = null, Color? background = null, Color? surface = null, Color? secondary = null)
    {
        Id = choice.Id;
        _skin = (choice as StyleChoice)?.Skin;
        IsFree = isFree;
        _name = name;
        _chosen = chosen;
        ShowColours(primary, background, surface, secondary);
        ChooseCommand = new RelayCommand(() => _chosen(this));
    }

    public string Id { get; }
    public string Name => _name();
    public bool IsFree { get; }

    /// <summary>The swatch fill (colours) or the preview's primary (styles); null for layouts.</summary>
    public Brush? Brush { get; private set; }
    public Brush? PreviewBackground { get; private set; }
    public Brush? PreviewSurface { get; private set; }
    public Brush? PreviewSecondary { get; private set; }

    /// <summary>Repaints the preview, e.g. after the user overrode one of the style's colours.</summary>
    public void ShowColours(Color? primary, Color? background, Color? surface, Color? secondary)
    {
        Brush = Frozen(primary);
        PreviewBackground = Frozen(background);
        PreviewSurface = Frozen(surface);
        PreviewSecondary = Frozen(secondary);
        ShowSkin(primary, surface);
        OnPropertyChanged(string.Empty);
    }

    // The mini card of a style preview wears the style's skin (fill, border, corners, header accent, texture).
    public Brush? PreviewCardFill { get; private set; }
    public Brush? PreviewCardBorder { get; private set; }
    public Thickness PreviewCardThickness { get; private set; } = new(0);
    public CornerRadius PreviewCardCorner { get; private set; } = new(4);
    public Brush? PreviewInnerBorder { get; private set; }
    public Brush? PreviewAccent { get; private set; }
    public Brush? PreviewTexture { get; private set; }
    public Visibility PreviewTopBar { get; private set; } = Visibility.Collapsed;
    public Visibility PreviewLeftBar { get; private set; } = Visibility.Collapsed;
    public Visibility PreviewUnderline { get; private set; } = Visibility.Collapsed;

    private void ShowSkin(Color? primary, Color? surface)
    {
        if (_skin is not { } skin || primary is not { } p || surface is not { } s)
        {
            PreviewCardFill = PreviewSurface;
            return;
        }
        static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        PreviewCardFill = skin.Fill == CardFill.Solid ? PreviewSurface : AppearanceService.SkinFillBrush(skin.Fill, s);
        PreviewCardBorder = skin.Border switch
        {
            CardBorder.Glow => Solid(Alpha(p, 0x90)),
            CardBorder.Neon => Solid(p),
            CardBorder.Thin or CardBorder.None => Solid(ColourMath.Lerp(s, Colors.White, 0.1)),
            _ => Solid(ColourMath.Lerp(s, Colors.White, 0.26))
        };
        PreviewCardThickness = skin.Shadow == CardShadow.Hard ? new Thickness(1, 1, 3, 3)
            : new Thickness(skin.Border switch { CardBorder.None => 0, CardBorder.Thick => 2, _ => 1 });
        PreviewCardCorner = new CornerRadius(skin.Corner == CardCorner.Ticks ? 1 : 4);
        PreviewInnerBorder = skin.Border is CardBorder.Double or CardBorder.Dashed ? Solid(Alpha(p, 0x80)) : null;
        PreviewAccent = Solid(p);
        PreviewTexture = SkinTextures.Create(skin.Texture, p);
        PreviewTopBar = skin.Header == CardHeader.TopBar ? Visibility.Visible : Visibility.Collapsed;
        PreviewLeftBar = skin.Header == CardHeader.LeftBar ? Visibility.Visible : Visibility.Collapsed;
        PreviewUnderline = skin.Header == CardHeader.Underline ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Not free and no active membership.</summary>
    public bool IsLocked
    {
        get => _isLocked;
        private set => SetProperty(ref _isLocked, value);
    }

    public ICommand ChooseCommand { get; }

    // Read-only for bindings: the radio buttons choose through ChooseCommand, so a locked tile never stays checked.
    public bool IsSelected => _isSelected;

    /// <summary>Moves the selection indicator without choosing anything.</summary>
    public void Show(bool selected, bool member)
    {
        SetProperty(ref _isSelected, selected, nameof(IsSelected));
        IsLocked = !IsFree && !member;
    }

    public void Relocalize() => OnPropertyChanged(nameof(Name));

    private static Brush? Frozen(Color? color)
    {
        if (color is not { } c) return null;
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }
}

/// <summary>One of the four editable colours of the selected style. Setting <see cref="Color"/> or <see cref="Hex"/> saves after a short pause.</summary>
public sealed class ColourSlot : ObservableObject
{
    private readonly Func<string> _name;
    private readonly Action<ColourSlot> _edited;
    private Color _color;
    private bool _isOverridden;

    public ColourSlot(string key, Func<string> name, Action<ColourSlot> edited, Action<ColourSlot> reset)
    {
        Key = key;
        _name = name;
        _edited = edited;
        ResetCommand = new RelayCommand(() => reset(this));
    }

    /// <summary>"primary", "secondary", "background" or "surface".</summary>
    public string Key { get; }
    public string Name => _name();

    public Color Color
    {
        get => _color;
        set
        {
            if (!SetProperty(ref _color, value)) return;
            OnPropertyChanged(nameof(Hex));
            _edited(this);
        }
    }

    /// <summary>"#RRGGBB". Invalid text is ignored and the field goes back to the current colour.</summary>
    public string Hex
    {
        get => ColourMath.ToHex(_color);
        set
        {
            if (ColourMath.ParseHex(value) is { } c) Color = c;
            else OnPropertyChanged();
        }
    }

    public bool IsOverridden
    {
        get => _isOverridden;
        private set => SetProperty(ref _isOverridden, value);
    }

    public ICommand ResetCommand { get; }

    /// <summary>Shows a saved value without counting as an edit.</summary>
    internal void Show(Color color, bool overridden)
    {
        SetProperty(ref _color, color, nameof(Color));
        OnPropertyChanged(nameof(Hex));
        IsOverridden = overridden;
    }

    internal void Relocalize() => OnPropertyChanged(nameof(Name));
}

/// <summary>A quick primary/secondary pair for the selected style.</summary>
public sealed class PresetItem
{
    private readonly Func<string> _name;

    public PresetItem(ColourPreset preset, Func<string> name, Action<ColourPreset> apply)
    {
        Id = preset.Id;
        Primary = preset.Primary;
        Secondary = preset.Secondary;
        PrimaryBrush = Freeze(preset.Primary);
        SecondaryBrush = Freeze(preset.Secondary);
        _name = name;
        ApplyCommand = new RelayCommand(() => apply(preset));
    }

    public string Id { get; }
    public string Name => _name();
    public Color Primary { get; }
    public Color Secondary { get; }
    public Brush PrimaryBrush { get; }
    public Brush SecondaryBrush { get; }
    public ICommand ApplyCommand { get; }

    private static Brush Freeze(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }
}
