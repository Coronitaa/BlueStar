using System;
using BlueStar.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BlueStar.App.ViewModels;

public sealed partial class BigPictureCatalogPreset : ObservableObject
{
    public string Id { get; }
    public string Label { get; }
    public string? SortBy { get; }
    public int? TagId { get; }
    public int? MaxPriceCents { get; }
    public int? MaxSizeMb { get; }
    public bool ControllerFriendly { get; }
    public bool IsPersonalTag { get; }
    public bool IsDiscover { get; }

    [ObservableProperty]
    private bool _isSelected;

    public BigPictureCatalogPreset(
        string id,
        string label,
        string? sortBy,
        int? tagId = null,
        int? maxPriceCents = null,
        int? maxSizeMb = null,
        bool controllerFriendly = false,
        bool isSelected = false,
        bool isPersonalTag = false,
        bool isDiscover = false)
    {
        Id = id;
        Label = label;
        SortBy = sortBy;
        TagId = tagId;
        MaxPriceCents = maxPriceCents;
        MaxSizeMb = maxSizeMb;
        ControllerFriendly = controllerFriendly;
        _isSelected = isSelected;
        IsPersonalTag = isPersonalTag;
        IsDiscover = isDiscover;
    }
}

public sealed partial class BigPictureOskKey : ObservableObject
{
    public int Row { get; }
    public int Col { get; }
    public string Label { get; }
    public string Action { get; } // "char" | "space" | "backspace" | "clear" | "search"
    public string Value { get; }

    [ObservableProperty]
    private bool _isFocused;

    public bool IsSpecial => Action != "char";

    public BigPictureOskKey(int row, int col, string label, string action, string value = "")
    {
        Row = row;
        Col = col;
        Label = label;
        Action = action;
        Value = value;
    }
}

public sealed partial class BigPictureActionItem : ObservableObject
{
    public string Id { get; }
    public string Label { get; }
    public string? Subtitle { get; }
    public string IconKey { get; }
    public bool IsPrimary { get; }
    public bool IsDanger { get; }
    public string Tone { get; }

    [ObservableProperty]
    private bool _isFocused;

    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);

    public BigPictureActionItem(
        string id,
        string label,
        string? subtitle,
        string iconKey,
        bool isPrimary = false,
        bool isDanger = false,
        string? tone = null)
    {
        Id = id;
        Label = label;
        Subtitle = subtitle;
        IconKey = iconKey;
        IsPrimary = isPrimary;
        Tone = tone ?? (isDanger ? "Danger" : (isPrimary ? "Accent" : "Default"));
        IsDanger = isDanger || Tone == "Danger";
    }
}

public sealed partial class BigPictureCatalogItem : ObservableObject
{
    public CatalogAppItem Source { get; }

    [ObservableProperty]
    private bool _isInLibrary;

    [ObservableProperty]
    private bool _isQueued;

    public uint AppId => Source.AppId;
    public string Name => Source.Name;

    public string HeaderImageUrl => !string.IsNullOrWhiteSpace(Source.HeaderImageUrl)
        ? Source.HeaderImageUrl
        : $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{Source.AppId}/header.jpg";

    public string HeroImageUrl => $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{Source.AppId}/library_hero.jpg";

    public string CapsuleImageUrl => $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{Source.AppId}/library_600x900.jpg";

    public string? ReleaseDateText => Source.ReleaseDateText;
    public bool HasReleaseDate => !string.IsNullOrWhiteSpace(Source.ReleaseDateText);

    public int? ReviewPercent => Source.ReviewPercent;
    public bool HasReviews => Source.ReviewPercent.HasValue;

    public string FormattedReviews => Source.ReviewPercent.HasValue
        ? (Source.ReviewCount.HasValue && Source.ReviewCount.Value > 0
            ? $"{Source.ReviewPercent.Value}% ({Source.ReviewCount.Value:N0})"
            : $"{Source.ReviewPercent.Value}%")
        : string.Empty;

    public bool HasSize => Source.StorageMb is > 0;

    public string FormattedSize => Source.StorageMb switch
    {
        >= 1024 => $"{Source.StorageMb.Value / 1024.0:F1} GB",
        > 0 => $"{Source.StorageMb.Value} MB",
        _ => string.Empty
    };

    public string? FormattedPrice => !string.IsNullOrWhiteSpace(Source.PriceText)
        ? Source.PriceText
        : (Source.PriceCents == 0
            ? "Free"
            : Source.PriceCents is > 0
                ? $"${(Source.PriceCents.Value / 100.0):F2}"
                : null);

    public bool HasPrice => !string.IsNullOrWhiteSpace(FormattedPrice);
    public bool IsDeckSupported => Source.SteamDeckCompat >= 2;

    public string CompactMetaText
    {
        get
        {
            var parts = new System.Collections.Generic.List<string>(3);
            if (HasReviews) parts.Add($"{Source.ReviewPercent!.Value}%");
            if (HasSize) parts.Add(FormattedSize);
            if (HasPrice) parts.Add(FormattedPrice!);
            return string.Join(" · ", parts);
        }
    }

    public BigPictureCatalogItem(CatalogAppItem source, bool isInLibrary)
    {
        Source = source;
        _isInLibrary = isInLibrary;
    }
}

public sealed record BigPictureHintItem(
    string KeyCap,
    string Label,
    bool IsGamepad = false,
    string BadgeBgHex = "#222633",
    string BadgeBorderHex = "#4A5268",
    string BadgeFgHex = "#F4F4F8",
    bool IsCircular = false);

public sealed partial class BigPictureExploreFilterItem : ObservableObject
{
    public string Id { get; }
    public string Label { get; }
    public string Kind { get; } // "Category" | "Tag" | "Clear"
    public int? TagId { get; }
    public string? SortBy { get; }
    public int? MaxPriceCents { get; }
    public int? MaxSizeMb { get; }
    public bool ControllerFriendly { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isFocused;

    public bool IsClearAction => Kind == "Clear";

    public BigPictureExploreFilterItem(
        string id,
        string label,
        string kind,
        int? tagId = null,
        string? sortBy = null,
        int? maxPriceCents = null,
        int? maxSizeMb = null,
        bool controllerFriendly = false,
        bool isSelected = false)
    {
        Id = id;
        Label = label;
        Kind = kind;
        TagId = tagId;
        SortBy = sortBy;
        MaxPriceCents = maxPriceCents;
        MaxSizeMb = maxSizeMb;
        ControllerFriendly = controllerFriendly;
        _isSelected = isSelected;
    }
}
