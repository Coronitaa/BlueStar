using System;
using System.Collections.Generic;
using BlueStar.Core.Helpers;

namespace BlueStar.Core.Models;

/// <summary>
/// Represents a managed game instance.
/// </summary>
public record GameInstance
{
    /// <summary>
    /// Gets or sets the unique identifier for the game instance.
    /// </summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the name of the game.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets or sets the application identifier for the game.
    /// </summary>
    public uint AppId { get; init; }

    /// <summary>
    /// Gets or sets the installation path of the game.
    /// </summary>
    public required string InstallPath { get; init; }

    /// <summary>
    /// Gets or sets the schema version of the instance. Default is 1.
    /// </summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>
    /// Gets or sets the date and time when the instance was created.
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Gets or sets the date and time when the instance was last updated.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Gets or sets the list of depots associated with the game instance.
    /// </summary>
    public IReadOnlyList<DepotInfo> Depots { get; init; } = [];

    /// <summary>
    /// Gets or sets the list of DLCs associated with the game instance.
    /// </summary>
    public IReadOnlyList<DlcInfo> Dlcs { get; init; } = [];

    /// <summary>
    /// Gets or sets the metadata associated with the game.
    /// </summary>
    public GameMetadata? Metadata { get; init; }

    /// <summary>
    /// Gets the current status of the game instance.
    /// </summary>
    public InstanceStatus Status { get; init; } = InstanceStatus.NotInstalled;

    /// <summary>
    /// Gets or sets the path to the original DepotBox ZIP archive, if imported from one.
    /// Used to extract .manifest files before downloading.
    /// </summary>
    public string? SourceArchivePath { get; init; }

    /// <summary>
    /// Gets or sets the detected or configured game engine for this instance.
    /// </summary>
    public EngineInfo? Engine { get; init; }

    /// <summary>
    /// Gets or sets the relative or absolute path to the main game executable.
    /// </summary>
    public string? ExecutablePath { get; init; }

    /// <summary>
    /// Gets or sets custom launch command line arguments for the game.
    /// </summary>
    public string? LaunchArguments { get; init; }

    /// <summary>
    /// Gets or sets the date and time when the game was last played.
    /// </summary>
    public DateTimeOffset? LastPlayedAt { get; init; }

    /// <summary>
    /// Gets or sets the accumulated play time for this instance.
    /// </summary>
    public TimeSpan TotalPlayTime { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// Gets or sets whether an emulator is enabled for this instance.
    /// </summary>
    public bool EmulatorEnabled { get; init; }

    /// <summary>
    /// Gets or sets the ID of the configured emulator (e.g., "refix", "smokeapi").
    /// </summary>
    public string? EmulatorId { get; init; }

    /// <summary>
    /// Gets or sets the deployed version of the emulator (e.g., "1.0", "1.1").
    /// </summary>
    public string? InstalledEmulatorVersion { get; init; }

    /// <summary>
    /// Gets or sets whether a game update / newer build is available for this instance.
    /// </summary>
    public bool HasUpdateAvailable { get; init; }

    /// <summary>
    /// Gets or sets details about the available update.
    /// </summary>
    public string? UpdateDescription { get; init; }

    /// <summary>
    /// Gets or sets whether automatic update checking is disabled for this instance.
    /// When true, BlueStar will not query Steam/DepotBox for newer builds for this game,
    /// will not raise <see cref="HasUpdateAvailable"/>, and will not show update badges.
    /// The user can still trigger a manual check from the instance detail view.
    /// </summary>
    public bool DisableUpdateChecks { get; init; } = false;

    /// <summary>
    /// Gets or sets whether automatic bulk emulator updates (like ReFix updates) are disabled for this instance.
    /// </summary>
    public bool DisableEmulatorUpdates { get; init; } = false;

    /// <summary>
    /// If true, uses the deploy script bundled with the specific emulator version instead of BlueStar's standard deploy script.
    /// </summary>
    public bool UseVersionDeployScript { get; init; } = false;

    /// <summary>
    /// Gets or sets whether to force install all DLCs even if none are explicitly listed.
    /// </summary>
    public bool ForceInstallAllDlcs { get; init; } = false;

    /// <summary>
    /// Gets or sets the origin and management type of this instance.
    /// Default is DepotBox for backward compatibility with pre-1.3 instances.
    /// </summary>
    public InstanceOrigin Origin { get; init; } = InstanceOrigin.DepotBox;

    /// <summary>
    /// Gets or sets the build identifier currently active/installed on this instance (e.g. "15961492").
    /// </summary>
    public string? ActiveBuildId { get; init; }

    /// <summary>
    /// Gets or sets the branch currently active/installed on this instance (e.g. "public").
    /// </summary>
    public string? ActiveBranch { get; init; }

    /// <summary>
    /// Gets or sets the map of DepotId -> installed ManifestId for differential update detection.
    /// </summary>
    public IReadOnlyDictionary<uint, ulong> InstalledManifestMap { get; init; } = new Dictionary<uint, ulong>();

    /// <summary>
    /// Gets or sets the release or creation date of the currently installed build/patch.
    /// </summary>
    public DateTimeOffset? InstalledVersionDate { get; init; }


    /// <summary>
    /// Gets or sets whether an imported folder instance has been successfully associated with a manifest provider.
    /// </summary>
    public bool IsDepotBoxAssociated { get; init; } = false;

    /// <summary>
    /// Platform-specific identifier for external platform instances (e.g. Epic AppName or Microsoft Store PackageFamilyName/IdentityName).
    /// </summary>
    public string? PlatformAppId { get; init; }

    /// <summary>
    /// Gets or sets whether a background verification check detected that this external platform game is no longer installed on its platform.
    /// </summary>
    public bool IsPlatformInstallMissing { get; init; } = false;

    /// <summary>
    /// Gets or sets whether a DLC unlocker (SmokeAPI/CreamAPI) is installed for this instance.
    /// </summary>
    public bool DlcUnlockerInstalled { get; init; } = false;

    /// <summary>
    /// Gets or sets the DLC unlocker method to use for this instance ("SmokeAPI" or "CreamAPI"). Default is "SmokeAPI".
    /// </summary>
    public string DlcUnlockerMethod { get; init; } = "SmokeAPI";

    /// <summary>
    /// Gets or sets whether to create a Desktop shortcut upon completion of the game download.
    /// </summary>
    public bool PendingCreateDesktopShortcut { get; init; } = false;

    /// <summary>
    /// Gets or sets whether to create a Start Menu shortcut upon completion of the game download.
    /// </summary>
    public bool PendingCreateStartMenuShortcut { get; init; } = false;

    /// <summary>
    /// Gets or sets whether to create a Steam shortcut upon completion of the game download.
    /// </summary>
    public bool PendingCreateSteamShortcut { get; init; } = false;

    /// <summary>
    /// Gets or sets whether advanced build options are enabled for this instance.
    /// </summary>
    public bool EnableAdvancedBuildOptions { get; init; } = false;

    /// <summary>
    /// Gets or sets the list of DLC AppIDs that are actively unlocked.
    /// </summary>
    public IReadOnlyList<uint> UnlockedDlcIds { get; init; } = [];

    /// <summary>
    /// Gets or sets the builds this instance has had installed, newest first.
    /// Populated by the update flow right before <see cref="InstalledManifestMap"/> is overwritten,
    /// and used to offer a rollback to a previous version from cached manifests.
    /// Capped to the most recent few entries.
    /// </summary>
    public IReadOnlyList<InstalledBuildSnapshot> BuildHistory { get; init; } = [];

    /// <summary>
    /// Gets or sets the custom manifest configurations the user saved for this game — the
    /// "Save without downloading" presets shown as chips in the Version tab's Custom mode.
    /// Newest first.
    /// </summary>
    public IReadOnlyList<InstalledBuildSnapshot> SavedCustomBuilds { get; init; } = [];

    /// <summary>
    /// Gets or sets whether the installed build is pinned to a specific version and should not be
    /// offered for update (set by the "Recommended" and "Previous version" download modes).
    /// </summary>
    public bool IsBuildPinned { get; init; } = false;

    /// <summary>
    /// Gets or sets whether this instance is mid-way through a game update and still has to have its
    /// emulator / DLC unlocker redeployed once the new depot files finish downloading.
    /// Set by the update flow before the download is enqueued, cleared once the redeploy succeeds.
    /// </summary>
    public bool AwaitingPostUpdateRedeploy { get; init; } = false;

    /// <summary>
    /// Gets or sets the emulator option id that must be redeployed after the pending game update
    /// completes (null when no emulator was installed before the update).
    /// </summary>
    public string? PendingRedeployEmulatorId { get; init; }

    /// <summary>
    /// Gets or sets whether the DLC unlocker must be reinstalled after the pending game update completes.
    /// </summary>
    public bool PendingRedeployDlcUnlocker { get; init; } = false;

    /// <summary>
    /// Gets or sets the fix layer ids that must be redeployed after the pending game update completes.
    /// </summary>
    public IReadOnlyList<string> PendingRedeployFixLayerIds { get; init; } = [];

    /// <summary>
    /// Gets or sets the admin install preset whose mods and custom emulator are deployed after the download completes.
    /// </summary>
    public string? PendingAdminPresetId { get; init; }

    /// <summary>
    /// ReFix catalog mods every ReFix deploy of this game installs, from the admin preset it was installed with.
    /// Null lets ReFix pick (the first catalog mod that matches the game); empty installs none.
    /// </summary>
    public IReadOnlyList<string>? ReFixModIds { get; init; }

    /// <summary>
    /// Gets or sets the specific game fix ID to download and deploy automatically after download completes.
    /// </summary>
    public string? PendingRedeployGameFixId { get; init; }

    /// <summary>
    /// Gets or sets the active fix and emulator layers installed on this instance.
    /// Supports multi-layer composition (e.g. BYPASS + HYPERVISOR + ONLINEFIX).
    /// </summary>
    public IReadOnlyList<FixLayerInfo> InstalledFixLayers { get; init; } = [];

    /// <summary>
    /// Gets whether this instance was imported from a local Steam installation.
    /// </summary>
    public bool IsSteamGame => Origin == InstanceOrigin.Steam ||
        (Origin == InstanceOrigin.DepotBox && !IsDepotBoxAssociated && !string.IsNullOrEmpty(InstallPath) &&
         (InstallPath.Contains(@"steamapps\common", StringComparison.OrdinalIgnoreCase) || InstallPath.Contains("steamapps/common", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Gets whether this instance was imported from a local Epic Games installation.
    /// </summary>
    public bool IsEpicGame => Origin == InstanceOrigin.EpicGames;

    /// <summary>
    /// Gets whether this instance was imported from a local Microsoft Store / Xbox installation.
    /// </summary>
    public bool IsMicrosoftStoreGame => Origin == InstanceOrigin.MicrosoftStore;

    /// <summary>
    /// Gets whether this instance is managed by an external platform (Steam, Epic Games, or Microsoft Store).
    /// </summary>
    public bool IsExternalPlatformGame => Origin is InstanceOrigin.Steam or InstanceOrigin.EpicGames or InstanceOrigin.MicrosoftStore;

    /// <summary>
    /// Gets whether this instance was imported from a folder.
    /// </summary>
    public bool IsImportedFolder => Origin == InstanceOrigin.ImportedFolder ||
        (Origin == InstanceOrigin.DepotBox && Depots.Count == 0 && string.IsNullOrEmpty(SourceArchivePath) && !IsSteamGame);

    /// <summary>
    /// Gets whether depot files and manifest downloads can be managed for this instance.
    /// </summary>
    public bool CanManageDepots => !IsExternalPlatformGame;

    /// <summary>
    /// Gets or sets a custom banner image path or URL for this instance (displayed inside the instance detail view).
    /// </summary>
    public string? CustomBannerPath { get; init; }

    /// <summary>
    /// Gets or sets a custom grid banner image path or URL for this instance (displayed in the library grid).
    /// </summary>
    public string? CustomGridBannerPath { get; init; }

    /// <summary>
    /// Gets or sets a custom icon or logo image path or URL for this instance (displayed in sidebar recent navigation tabs and shortcuts).
    /// </summary>
    public string? CustomIconPath { get; init; }

    /// <summary>
    /// Custom emulator username override for ReFix and OnlineFix (.ini configuration).
    /// </summary>
    public string? CustomEmulatorUsername { get; init; }

    /// <summary>
    /// Custom emulator SteamID64 override for ReFix and OnlineFix (.ini configuration).
    /// </summary>
    public string? CustomEmulatorSteamId { get; init; }

    /// <summary>Linux only: per-instance Wine/Proton overrides on top of the global compat settings.</summary>
    public CompatSettings? CompatOverride { get; init; }

    /// <summary>Linux only: the Wine prefix this instance runs in, saved on first launch.</summary>
    public string? CompatPrefixPath { get; init; }

    /// <summary>Source transport used to acquire or update this instance (Steam depots or hybrid direct HTTP archive).</summary>
    public AdminSourceKind SourceKind { get; init; } = AdminSourceKind.SteamDepot;

    /// <summary>Selected admin preset identifier when installed from the admin catalog.</summary>
    public string? AdminPresetId { get; init; }

    /// <summary>HTTPS URL when <see cref="SourceKind"/> is <see cref="AdminSourceKind.DirectArchive"/>.</summary>
    public string? DirectSourceUrl { get; init; }

    /// <summary>Optional SHA-256 hex digest pinned for a direct archive download.</summary>
    public string? DirectSourceSha256 { get; init; }

    /// <summary>Admin-declared build/version label for a direct archive instance.</summary>
    public string? DirectSourceVersion { get; init; }

    /// <summary>Declared uncompressed/archive byte size when known.</summary>
    public long? DirectSourceSizeBytes { get; init; }

    /// <summary>
    /// Gets the Steam header or custom grid banner image URL/path for this game instance in the library grid.
    /// Prefers CustomGridBannerPath or local header artwork, then falls back to Steam metadata.
    /// Does not depend on CustomBannerPath (Instance Banner).
    /// </summary>
    public string HeaderImageUrl
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(CustomGridBannerPath))
                return CustomGridBannerPath;

            var localHeader = BlueStar.Core.Helpers.InstanceArtworkService.GetArtworkFilePath(Id, SteamArtworkType.Header);
            if (!string.IsNullOrWhiteSpace(localHeader) && System.IO.File.Exists(localHeader))
                return localHeader;

            return !string.IsNullOrWhiteSpace(Metadata?.HeaderImageUrl)
                ? Metadata.HeaderImageUrl
                : (AppId > 0 ? $"https://cdn.cloudflare.steamstatic.com/steam/apps/{AppId}/capsule_616x353.jpg" : string.Empty);
        }
    }

    /// <summary>
    /// Widest artwork for large banners: the instance banner or hero saved locally, then Steam's library_hero (1920x620),
    /// then <see cref="HeaderImageUrl"/>.
    /// </summary>
    public string FeaturedImageUrl
    {
        get
        {
            // Hero first (3840x1240 / 1920x620); the 460x215 instance banner only when no hero exists.
            var hero = BlueStar.Core.Helpers.InstanceArtworkService.GetArtworkFilePath(Id, SteamArtworkType.Hero);
            if (!string.IsNullOrWhiteSpace(hero) && System.IO.File.Exists(hero))
                return hero;

            if (AppId > 0)
                return $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{AppId}/library_hero.jpg";

            if (!string.IsNullOrWhiteSpace(CustomBannerPath) && System.IO.File.Exists(CustomBannerPath))
                return CustomBannerPath;

            var banner = BlueStar.Core.Helpers.InstanceArtworkService.GetArtworkFilePath(Id, SteamArtworkType.InstanceBanner);
            return !string.IsNullOrWhiteSpace(banner) && System.IO.File.Exists(banner) ? banner : HeaderImageUrl;
        }
    }

    /// <summary>
    /// Gets the Steam vertical capsule (poster 600x900) or local capsule artwork path for this game instance in the poster library grid.
    /// Prefers local capsule artwork, then falls back to Steam CDN library_600x900, Metadata.CapsuleImageUrl, or HeaderImageUrl.
    /// </summary>
    public string CapsuleImageUrl
    {
        get
        {
            var localCapsule = BlueStar.Core.Helpers.InstanceArtworkService.GetArtworkFilePath(Id, SteamArtworkType.Capsule);
            if (!string.IsNullOrWhiteSpace(localCapsule) && System.IO.File.Exists(localCapsule))
                return localCapsule;

            if (AppId > 0)
                return $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{AppId}/library_600x900.jpg";

            if (!string.IsNullOrWhiteSpace(Metadata?.CapsuleImageUrl))
                return Metadata.CapsuleImageUrl;

            return HeaderImageUrl;
        }
    }

    /// <summary>
    /// Gets the logo or icon to display for this instance in the sidebar recent navigation tabs.
    /// Prefers CustomIconPath, then local instance_logo / icon artwork, then falls back to HeaderImageUrl.
    /// </summary>
    public string NavLogoUrl
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(CustomIconPath))
                return CustomIconPath;

            var localLogo = BlueStar.Core.Helpers.InstanceArtworkService.GetArtworkFilePath(Id, SteamArtworkType.InstanceLogo)
                         ?? BlueStar.Core.Helpers.InstanceArtworkService.GetArtworkFilePath(Id, SteamArtworkType.Icon);
            if (!string.IsNullOrWhiteSpace(localLogo) && System.IO.File.Exists(localLogo))
                return localLogo;

            return HeaderImageUrl;
        }
    }
}

