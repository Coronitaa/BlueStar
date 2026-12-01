using System;
using System.Collections.Generic;
using BlueStar.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BlueStar.App.ViewModels;

/// <summary>
/// Display item representing an instance card in the Library view with dynamically calculated tags and state badges.
/// </summary>
public partial class InstanceCardItem : ObservableObject
{
    public GameInstance Instance { get; }
    public IReadOnlyList<GameTag> Tags { get; }

    public Guid Id => Instance.Id;
    public string Name => Instance.Name;
    public uint AppId => Instance.AppId;
    public string HeaderImageUrl => Instance.HeaderImageUrl;
    public string CapsuleImageUrl => Instance.CapsuleImageUrl;
    public InstanceStatus Status => Instance.Status;
    public EngineInfo? Engine => Instance.Engine;
    public string InstallPath => Instance.InstallPath;

    public bool IsDepotBoxBacked => Instance.Origin == InstanceOrigin.DepotBox || Instance.IsDepotBoxAssociated;
    public bool IsNotInstalled => Instance.Status == InstanceStatus.NotInstalled && !Instance.IsExternalPlatformGame;
    public bool IsSteamGame => Instance.IsSteamGame;
    public bool IsEpicGame => Instance.IsEpicGame;
    public bool IsMicrosoftStoreGame => Instance.IsMicrosoftStoreGame;
    public bool IsImportedFolder => Instance.IsImportedFolder;
    public bool IsPlatformInstallMissing => Instance.IsPlatformInstallMissing;
    public bool HasUpdateAvailable => Instance.HasUpdateAvailable;
    public string? UpdateDescription => Instance.UpdateDescription;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>The library's view mode (3 large cards, -1 compact grid, 0 list). Carried by the item so its template is right the moment it is built.</summary>
    [ObservableProperty]
    private int _layoutMode = 3;

    public InstanceCardItem(GameInstance instance, IReadOnlyList<GameTag> tags, bool isSelected = false)
    {
        Instance = instance ?? throw new ArgumentNullException(nameof(instance));
        Tags = tags ?? [];
        IsSelected = isSelected;
    }
}
