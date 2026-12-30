using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using BlueStar.App.Services;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using BlueStar.Infrastructure.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

/// <summary>
/// Standalone 10-foot Big Picture experience, free of BLU membership gates for gameplay/browsing.
/// Unified single-page vertical scroll (Recent -> Installed -> Explore Popular New &amp; Catalog)
/// with 5 BLU layout styles (Horizon Morph default, Steam Editorial, Morph in Place, Spotlight Minimal, Console Dock),
/// Smart Explore tags, circular activity rings, and pertinent-only instance details.
/// </summary>
public partial class BigPictureViewModel : ObservableObject, IDisposable
{
    private const int CatalogPageSize = 24;
    private static readonly Color ReferenceDarkSurface = Color.FromRgb(0x12, 0x14, 0x1C);

    private static readonly IReadOnlyDictionary<int, string> FallbackTagNames = new Dictionary<int, string>
    {
        [19] = "Action",
        [21] = "Adventure",
        [122] = "RPG",
        [492] = "Indie",
        [493] = "Early Access",
        [597] = "Casual",
        [599] = "Simulation",
        [699] = "Racing",
        [9] = "Strategy",
        [1625] = "Platformer",
        [1662] = "Survival",
        [1664] = "Puzzle",
        [1667] = "Horror",
        [1685] = "Co-op",
        [1695] = "Open World",
        [1697] = "Third Person",
        [1702] = "Crafting",
        [1716] = "Roguelike",
        [1774] = "Shooter",
        [3810] = "Sandbox",
        [3839] = "First-Person",
        [3843] = "Online Co-Op",
        [3859] = "Multiplayer",
        [4136] = "Funny",
        [4166] = "Atmospheric",
        [4182] = "Singleplayer",
        [7481] = "Controller"
    };

    private static readonly int[] DiscoveryTagPool = [1716, 1625, 1695, 1774, 1667, 599, 699, 9, 1685, 122, 492, 19, 21];

    private readonly IInstanceManager _instanceManager;
    private readonly IGameLauncher _gameLauncher;
    private readonly DownloadQueueManager _downloadQueueManager;
    private readonly IReFixProfileSaveService? _refixProfiles;
    private readonly IGamepadInputService? _gamepad;
    private readonly ILocalizationService? _localizationService;
    private readonly IBackgroundTaskService? _backgroundTasks;
    private readonly ILocalCatalogRepository? _localCatalog;
    private readonly ISteamCatalogSearchService? _steamCatalogSearch;
    private readonly BrowseViewModel? _browseViewModel;
    private readonly AppearanceService? _appearanceService;
    private readonly AppSettingsService? _appSettings;
    private readonly IBluMembership? _bluMembership;
    private readonly ISteamTagCatalogService? _tagCatalog;
    private readonly IModManagerRegistry? _modManagerRegistry;
    private readonly SynchronizationContext? _uiContext;
    private readonly CancellationTokenSource _cts = new();

    private List<GameInstance> _allGames = [];
    private HashSet<uint> _libraryAppIds = [];
    private IReadOnlyDictionary<int, SteamTag>? _cachedTagCatalog;
    private readonly List<DownloadJobItem> _trackedDownloads = [];
    private readonly List<BackgroundTaskItem> _trackedTasks = [];
    private CancellationTokenSource? _morphCts;
    private CancellationTokenSource? _catalogCts;
    private CancellationTokenSource? _detailsCts;
    private int _catalogOffset;
    private int _discoveryCursor;
    private int _pendingRepeatNav;
    private bool _disposed;
    private long _libraryReloadSequence;

    public bool IsWindowActive { get; set; } = true;

    // ── Unified Collections ────────────────────────────────────────────────────
    public ObservableCollection<GameInstance> Games { get; } = [];
    public ObservableCollection<GameInstance> RecentGames { get; } = [];
    public ObservableCollection<GameInstance> InstalledGames { get; } = [];
    public ObservableCollection<DownloadJobItem> Downloads => _downloadQueueManager.Queue;
    public ObservableCollection<BackgroundTaskItem> BackgroundTasks { get; } = [];
    public ObservableCollection<ReFixProfileInfo> Profiles { get; } = [];
    public ObservableCollection<BigPictureCatalogPreset> CatalogPresets { get; } = [];
    public ObservableCollection<BigPictureExploreFilterItem> ExploreCategoryOptions { get; } = [];
    public ObservableCollection<BigPictureExploreFilterItem> ExploreTagOptions { get; } = [];
    private readonly List<BigPictureExploreFilterItem> _exploreDrawerFlatItems = [];
    private readonly HashSet<int> _selectedExploreTagIds = [];
    private string _selectedExploreCategoryId = "all";
    public ObservableCollection<BigPictureCatalogItem> PopularNewItems { get; } = [];
    public ObservableCollection<BigPictureCatalogItem> CatalogItems { get; } = [];
    public ObservableCollection<BigPictureActionItem> InstanceActions { get; } = [];
    public ObservableCollection<BigPictureActionItem> CatalogSheetActions { get; } = [];
    public ObservableCollection<BigPictureOskKey> OskKeys { get; } = [];
    public ObservableCollection<BigPictureHintItem> NavigationHints { get; } = [];

    public int[] RecentSkeletonSlots { get; } = [0, 1, 2, 3, 4, 5];
    public int[] InstalledSkeletonSlots { get; } = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
    public int[] PopularSkeletonSlots { get; } = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14];
    public int[] CatalogSkeletonSlots { get; } = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];

    // ── BLU Layout Variant (All 5 Packs) ───────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHorizonLayout))]
    [NotifyPropertyChangedFor(nameof(IsSteamLayout))]
    [NotifyPropertyChangedFor(nameof(IsInlineLayout))]
    [NotifyPropertyChangedFor(nameof(IsSpotlightLayout))]
    [NotifyPropertyChangedFor(nameof(IsDockLayout))]
    [NotifyPropertyChangedFor(nameof(UsesDualRings))]
    [NotifyPropertyChangedFor(nameof(UsesSingleRing))]
    [NotifyPropertyChangedFor(nameof(ShowsTopJumpTabs))]
    [NotifyPropertyChangedFor(nameof(UsesInlineShelfLayout))]
    [NotifyPropertyChangedFor(nameof(IsMorphRecentEnabled))]
    [NotifyPropertyChangedFor(nameof(ShowsHeroStage))]
    [NotifyPropertyChangedFor(nameof(UsesRightDrawer))]
    [NotifyPropertyChangedFor(nameof(UsesCenterModal))]
    [NotifyPropertyChangedFor(nameof(UsesBottomSheet))]
    private string _activeLayoutId = PageLayoutState.Current.BigPicture;

    public bool IsHorizonLayout => ActiveLayoutId == "horizon";
    public bool IsSteamLayout => ActiveLayoutId == "steam";
    public bool IsInlineLayout => ActiveLayoutId == "inline";
    public bool IsSpotlightLayout => ActiveLayoutId == "spotlight";
    public bool IsDockLayout => ActiveLayoutId == "dock";

    public bool UsesDualRings => ActiveLayoutId is "horizon" or "inline" or "dock";
    public bool UsesSingleRing => ActiveLayoutId is "steam" or "spotlight";
    public bool ShowsTopJumpTabs => ActiveLayoutId is "horizon" or "steam" or "inline";
    public bool UsesInlineShelfLayout => ActiveLayoutId == "inline";
    public bool IsMorphRecentEnabled => ActiveLayoutId is "horizon" or "inline";
    public bool ShowsHeroStage => ActiveLayoutId is "horizon" or "steam" or "dock";
    public bool UsesRightDrawer => ActiveLayoutId is "horizon" or "dock";
    public bool UsesCenterModal => ActiveLayoutId is "steam" or "inline";
    public bool UsesBottomSheet => ActiveLayoutId == "spotlight";

    [ObservableProperty]
    private bool _isHeroCollapsed;

    [ObservableProperty]
    private string _activeScrollSection = "recent"; // "recent" | "installed" | "explore"

    // ── Focus & Selection State ────────────────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveFocusTitle))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusSubtitle))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusStatusText))]
    [NotifyPropertyChangedFor(nameof(HasActiveHeroContent))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusIsOwned))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusHasPrimaryAction))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusPrimaryLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusPrimaryIconKey))]
    [NotifyPropertyChangedFor(nameof(ContextDrawerTooltip))]
    [NotifyPropertyChangedFor(nameof(ShowContextDrawerActiveDot))]
    private string _activeFocusZone = "Recent"; // "Recent" | "Installed" | "PopularNew" | "Catalog"

    partial void OnActiveFocusZoneChanged(string value) => RebuildNavigationHints();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGame))]
    [NotifyPropertyChangedFor(nameof(SelectedGamePlayActionLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedGamePlayIconKey))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusTitle))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusSubtitle))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusStatusText))]
    [NotifyPropertyChangedFor(nameof(HasActiveHeroContent))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusIsOwned))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusHasPrimaryAction))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusPrimaryLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusPrimaryIconKey))]
    [NotifyPropertyChangedFor(nameof(ContextDrawerTooltip))]
    [NotifyPropertyChangedFor(nameof(ShowContextDrawerActiveDot))]
    private GameInstance? _selectedGame;

    public bool HasSelectedGame => SelectedGame != null;

    [ObservableProperty]
    private int _selectedIndex;

    [ObservableProperty]
    private int _selectedRecentIndex;

    [ObservableProperty]
    private int _selectedInstalledIndex = -1;

    [ObservableProperty]
    private int _selectedPopularNewIndex = -1;

    [ObservableProperty]
    private int _selectedCatalogIndex = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedCatalogItem))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusTitle))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusSubtitle))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusStatusText))]
    [NotifyPropertyChangedFor(nameof(HasActiveHeroContent))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusIsOwned))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusHasPrimaryAction))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusPrimaryLabel))]
    private BigPictureCatalogItem? _selectedCatalogItem;

    public bool HasSelectedCatalogItem => SelectedCatalogItem != null;

    public bool HasRecentGames => RecentGames.Count > 0;
    public bool HasInstalledGames => InstalledGames.Count > 0;
    public bool ShowRecentSection => !IsLibraryLoading && RecentGames.Count > 0;
    public bool ShowInstalledSection => !IsLibraryLoading && InstalledGames.Count > 0;
    public bool IsLibraryEmpty => !IsLibraryLoading && _allGames.Count == 0;
    public bool HasPopularNewItems => PopularNewItems.Count > 0;
    public int PopularNewCarouselColumns => Math.Max(1, (int)Math.Ceiling(PopularNewItems.Count / 3.0));
    public string InstallNowLabel => L("String_BigPictureInstallNowBtn", "Install Now");
    public string InLibraryLabel => L("String_BigPictureInLibraryBadge", "In Library");
    public string PopularNewCarouselStatusText => PopularNewItems.Count > 0
        ? $"{(SelectedPopularNewIndex >= 0 ? SelectedPopularNewIndex + 1 : 1)} / {PopularNewItems.Count}"
        : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibraryEmpty))]
    [NotifyPropertyChangedFor(nameof(ShowRecentSection))]
    [NotifyPropertyChangedFor(nameof(ShowInstalledSection))]
    private bool _isLibraryLoading = true;

    [ObservableProperty]
    private bool _isGamepadMode;

    [ObservableProperty]
    private bool _isControllerConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlayStationController))]
    [NotifyPropertyChangedFor(nameof(ShutdownHoldButtonPrompt))]
    private GamepadControllerType _activeControllerType = GamepadControllerType.Generic;

    public bool IsPlayStationController => ActiveControllerType == GamepadControllerType.PlayStation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedGamePlayActionLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedGamePlayIconKey))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusPrimaryLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusPrimaryIconKey))]
    private bool _isSelectedGameRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedGamePlayActionLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedGamePlayIconKey))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusPrimaryLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveFocusPrimaryIconKey))]
    [NotifyPropertyChangedFor(nameof(IsPlayActionEnabled))]
    private bool _isSelectedGameLaunching;

    [ObservableProperty]
    private string _playFeedbackState = "Idle"; // "Idle" | "Launching" | "Running" | "Stopping" | "Error"

    public bool IsPlayActionEnabled => !IsSelectedGameLaunching;

    public bool HasActiveHeroContent => ActiveFocusZone is "PopularNew" or "Catalog"
        ? SelectedCatalogItem != null || SelectedGame != null
        : SelectedGame != null || SelectedCatalogItem != null;

    public string ActiveFocusTitle => ActiveFocusZone is "PopularNew" or "Catalog"
        ? (SelectedCatalogItem?.Name ?? SelectedGame?.Name ?? string.Empty)
        : (SelectedGame?.Name ?? SelectedCatalogItem?.Name ?? string.Empty);

    public string ActiveFocusStatusText => ActiveFocusZone is "PopularNew" or "Catalog" && SelectedCatalogItem != null
        ? (SelectedCatalogItem.IsInLibrary ? L("String_BigPictureInLibraryBadge", "In Library") : L("String_BigPictureSecExplore", "Explore"))
        : SelectedGameStatusText;

    public string ActiveFocusSubtitle
    {
        get
        {
            if (ActiveFocusZone is "PopularNew" or "Catalog" && SelectedCatalogItem != null)
            {
                var cat = new List<string>(4);
                if (SelectedCatalogItem.HasReleaseDate && !string.IsNullOrWhiteSpace(SelectedCatalogItem.ReleaseDateText)) cat.Add(SelectedCatalogItem.ReleaseDateText);
                if (SelectedCatalogItem.HasReviews && !string.IsNullOrWhiteSpace(SelectedCatalogItem.FormattedReviews)) cat.Add(SelectedCatalogItem.FormattedReviews);
                if (SelectedCatalogItem.HasSize && !string.IsNullOrWhiteSpace(SelectedCatalogItem.FormattedSize)) cat.Add(SelectedCatalogItem.FormattedSize);
                if (SelectedCatalogItem.HasPrice && !string.IsNullOrWhiteSpace(SelectedCatalogItem.FormattedPrice)) cat.Add(SelectedCatalogItem.FormattedPrice);
                return string.Join(" \u00B7 ", cat);
            }

            if (SelectedGame == null) return string.Empty;
            var meta = new List<string>(4);
            if (HasImportedPlatform && !string.IsNullOrWhiteSpace(ImportedPlatformName)) meta.Add(ImportedPlatformName);
            if (HasPlayTime && !string.IsNullOrWhiteSpace(SelectedGamePlayTimeText)) meta.Add(SelectedGamePlayTimeText);
            if (HasEmulatorInfo && !string.IsNullOrWhiteSpace(EmulatorInfoText)) meta.Add(EmulatorInfoText);
            if (HasEngineInfo && !string.IsNullOrWhiteSpace(SelectedGameEngineText)) meta.Add(SelectedGameEngineText);
            return string.Join(" \u00B7 ", meta);
        }
    }

    public bool ActiveFocusIsOwned => ActiveFocusZone is "Recent" or "Installed" && SelectedGame != null;
    public bool ActiveFocusHasPrimaryAction => ActiveFocusIsOwned || SelectedCatalogItem != null;
    public bool HasActiveExploreFilters => _selectedExploreTagIds.Count > 0 || _selectedExploreCategoryId != "all";
    public int ActiveExploreFilterCount => _selectedExploreTagIds.Count + (_selectedExploreCategoryId != "all" ? 1 : 0);
    public bool ShowContextDrawerActiveDot => !ActiveFocusIsOwned && HasActiveExploreFilters;
    public string ContextDrawerTooltip => ActiveFocusIsOwned
        ? L("String_BigPictureDrawerTitle", "Game Instance")
        : L("String_BigPictureExploreFiltersTitle", "Categories & Tags");
    public string ActiveFocusPrimaryLabel => ActiveFocusIsOwned
        ? SelectedGamePlayActionLabel
        : L("String_BigPictureInstallNowBtn", "Install Now");
    public string ActiveFocusPrimaryIconKey => ActiveFocusIsOwned
        ? SelectedGamePlayIconKey
        : "IconDownload";

    // Kept for backward compatibility with existing tests and navigation APIs
    [ObservableProperty]
    private string _activeSection = "Library";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverlay))]
    [NotifyPropertyChangedFor(nameof(IsInstanceDrawerOpen))]
    [NotifyPropertyChangedFor(nameof(IsExploreFilterDrawerOpen))]
    [NotifyPropertyChangedFor(nameof(IsCatalogSheetOpen))]
    [NotifyPropertyChangedFor(nameof(IsVirtualKeyboardOpen))]
    [NotifyPropertyChangedFor(nameof(IsPowerMenuOpen))]
    [NotifyPropertyChangedFor(nameof(IsPowerMenuListVisible))]
    [NotifyPropertyChangedFor(nameof(ControllerHintsText))]
    private string _activeOverlay = "None"; // "None" | "InstanceDrawer" | "ExploreFilterDrawer" | "CatalogSheet" | "VirtualKeyboard" | "PowerMenu"

    public bool HasOverlay => ActiveOverlay != "None";
    public bool IsInstanceDrawerOpen => ActiveOverlay == "InstanceDrawer";
    public bool IsExploreFilterDrawerOpen => ActiveOverlay == "ExploreFilterDrawer";
    public bool IsCatalogSheetOpen => ActiveOverlay == "CatalogSheet";
    public bool IsVirtualKeyboardOpen => ActiveOverlay == "VirtualKeyboard";
    public bool IsPowerMenuOpen => ActiveOverlay == "PowerMenu";

    [ObservableProperty]
    private string _activeProfileBadgeText = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    // ── Pertinent-Only Rich Instance Details ───────────────────────────────────
    [ObservableProperty] private bool _hasImportedPlatform;
    [ObservableProperty] private string _importedPlatformIconKey = "IconFolder";
    [ObservableProperty] private string _importedPlatformName = string.Empty;

    [ObservableProperty] private bool _hasPlayTime;
    [ObservableProperty] private string _selectedGamePlayTimeText = string.Empty;

    [ObservableProperty] private bool _hasLastPlayed;
    [ObservableProperty] private string _selectedGameLastPlayedText = string.Empty;

    [ObservableProperty] private bool _hasEngineInfo;
    [ObservableProperty] private string _selectedGameEngineText = string.Empty;

    [ObservableProperty] private bool _hasEmulatorInfo;
    [ObservableProperty] private string _emulatorInfoText = string.Empty;

    [ObservableProperty] private bool _hasActiveDlcs;
    [ObservableProperty] private string _activeDlcsText = string.Empty;

    [ObservableProperty] private bool _hasActiveMods;
    [ObservableProperty] private string _activeModsText = string.Empty;

    [ObservableProperty] private string _selectedGameStatusText = string.Empty;

    public string SelectedGamePlayActionLabel
    {
        get
        {
            if (IsSelectedGameLaunching)
                return L("String_BigPictureLaunchingBtn", "Launching...");
            if (IsSelectedGameRunning)
                return L("String_StopProcess", "Stop");
            return SelectedGame?.Status == InstanceStatus.NotInstalled
                ? L("String_BigPictureInstallBtn", "Install")
                : L("String_BigPicturePlayBtn", "Play");
        }
    }

    public string SelectedGamePlayIconKey
    {
        get
        {
            if (IsSelectedGameRunning)
                return "IconStop";
            if (IsSelectedGameLaunching)
                return "IconRefresh";
            return SelectedGame?.Status == InstanceStatus.NotInstalled
                ? "IconDownload"
                : "IconPlay";
        }
    }

    // ── Adaptive Morph & BLU Theme Integration ─────────────────────────────────
    public Appearance Backdrop => AppearanceService.Applied;
    public bool BackdropAnimated => _appearanceService?.AnimationsEnabled ?? true;

    [ObservableProperty]
    private Color _adaptiveWashColor = Color.FromArgb(0, 0, 0, 0);

    [ObservableProperty]
    private Color _adaptiveAccentColor = AppearanceService.Applied.Primary.Base;

    [ObservableProperty]
    private Color _adaptiveOnAccentColor = ColourMath.OnColor(AppearanceService.Applied.Primary.Base);

    [ObservableProperty]
    private string? _activeHeroArtworkUrl;

    // ── Circular Activity Rings & Popover ──────────────────────────────────────
    [ObservableProperty] private bool _isActivityDropdownOpen;
    [ObservableProperty] private bool _hasActiveDownload;
    [ObservableProperty] private int _activeDownloadCount;
    [ObservableProperty] private double _compactDownloadProgress;
    [ObservableProperty] private string _compactDownloadPercentText = "0%";
    [ObservableProperty] private string _compactDownloadTitle = string.Empty;
    [ObservableProperty] private string _compactDownloadSpeedText = string.Empty;

    [ObservableProperty] private bool _hasActiveBackgroundTask;
    [ObservableProperty] private int _activeBackgroundTaskCount;
    [ObservableProperty] private double _compactTaskProgress;
    [ObservableProperty] private string _compactTaskTitle = string.Empty;
    [ObservableProperty] private string _compactTaskStep = string.Empty;

    [ObservableProperty] private bool _hasAnyActivity;
    [ObservableProperty] private int _activeActivityCount;
    [ObservableProperty] private double _combinedActivityProgress;

    public bool HasAnyDownloads => Downloads.Count > 0;
    public bool HasAnyBackgroundTasks => BackgroundTasks.Count > 0;

    [ObservableProperty] private int _selectedDownloadIndex;
    [ObservableProperty] private int _selectedTaskIndex;

    // ── Explore, Smart Tags, Similar & OSK ─────────────────────────────────────
    [ObservableProperty] private string _catalogSearchTerm = string.Empty;
    [ObservableProperty] private string _oskBuffer = string.Empty;
    [ObservableProperty] private int _oskRow;
    [ObservableProperty] private int _oskCol;
    [ObservableProperty] private int _selectedPresetIndex;
    [ObservableProperty] private int _installedGridColumns = 5;
    [ObservableProperty] private int _popularNewGridColumns = 3;
    [ObservableProperty] private int _catalogGridColumns = 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPopularSkeletons))]
    [NotifyPropertyChangedFor(nameof(ShowCatalogSkeletons))]
    private bool _isCatalogLoading;

    public bool ShowPopularSkeletons => IsCatalogLoading && PopularNewItems.Count == 0;
    public bool ShowCatalogSkeletons => IsCatalogLoading && CatalogItems.Count == 0;

    [ObservableProperty] private bool _isCatalogEmpty;
    [ObservableProperty] private string? _catalogErrorMessage;
    [ObservableProperty] private bool _hasCatalogError;
    [ObservableProperty] private int _catalogTotalCount;
    [ObservableProperty] private bool _canLoadMoreCatalog;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSimilarFilter))]
    [NotifyPropertyChangedFor(nameof(SimilarBannerText))]
    private GameInstance? _similarSourceGame;

    public bool HasSimilarFilter => SimilarSourceGame != null;
    public string SimilarBannerText => SimilarSourceGame != null
        ? string.Format(L("String_BigPictureSimilarToFormat", "Similar to {0}"), SimilarSourceGame.Name)
        : string.Empty;

    public bool HasCatalogSearchTerm => !string.IsNullOrWhiteSpace(CatalogSearchTerm);

    [ObservableProperty] private int _selectedInstanceActionIndex;
    [ObservableProperty] private int _selectedExploreFilterIndex;
    [ObservableProperty] private int _selectedCatalogSheetActionIndex;
    [ObservableProperty] private int _selectedPowerMenuActionIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPowerMenuListVisible))]
    [NotifyPropertyChangedFor(nameof(IsShutdownConfirmArmed))]
    private bool _isShutdownConfirmOpen;

    public bool IsShutdownConfirmArmed => IsShutdownConfirmOpen;
    public bool IsPowerMenuListVisible => IsPowerMenuOpen && !IsShutdownConfirmOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShutdownHoldProgressFraction))]
    [NotifyPropertyChangedFor(nameof(ShutdownHoldPercentText))]
    [NotifyPropertyChangedFor(nameof(HasShutdownHoldProgress))]
    private double _shutdownHoldProgress;

    [ObservableProperty]
    private bool _isShutdownHoldActive;

    public double ShutdownHoldProgressFraction => Math.Clamp(ShutdownHoldProgress / 100.0, 0.0, 1.0);
    public bool HasShutdownHoldProgress => ShutdownHoldProgress > 0.5;
    public string ShutdownHoldPercentText => $"{ShutdownHoldProgress:F0}%";

    public string ShutdownHoldButtonPrompt
    {
        get
        {
            if (IsGamepadMode)
            {
                return IsPlayStationController
                    ? L("String_BigPictureHoldConfirmPs", "Hold Cross to Shut Down")
                    : L("String_BigPictureHoldConfirmXbox", "Hold A to Shut Down");
            }
            return L("String_BigPictureHoldConfirmMouseKey", "Hold Click or Enter to Shut Down");
        }
    }

    public ObservableCollection<BigPictureActionItem> PowerMenuActions { get; } = [];

    public string ControllerHintsText => ActiveOverlay switch
    {
        "VirtualKeyboard" => L("String_BigPictureHintsOsk", "D-Pad / Arrows move · A / Enter type · X backspace · Y space · Start search · B / Esc close"),
        "InstanceDrawer" => L("String_BigPictureHintsDrawer", "Up/Down select action · A / Enter confirm · B / Esc close"),
        "ExploreFilterDrawer" => L("String_BigPictureHintsDrawer", "Up/Down select · A / Enter toggle · B / Esc close"),
        "CatalogSheet" => L("String_BigPictureHintsSheet", "Up/Down select · A / Enter confirm · B / Esc close"),
        "PowerMenu" => L("String_BigPictureHintsPower", "Up/Down select · Enter confirm · Esc back"),
        _ => L("String_BigPictureHintsUnified", "Arrows navigate · Enter play/install · X instance · Y search · D activity · Q/E jump block · Esc close")
    };

    // ── Host Callbacks ─────────────────────────────────────────────────────────
    public Action? OnExitRequested { get; set; }
    public Action? OnOpenDesktopSettingsRequested { get; set; }
    public Action? OnShutdownPcRequested { get; set; }
    public Action<GameInstance>? OnOpenDesktopInstanceRequested { get; set; }
    public Action<string>? OnScrollToSectionRequested { get; set; }
    public Action<string, int>? OnScrollItemIntoViewRequested { get; set; }
    public Action<int>? OnScrollPopularCarouselRequested { get; set; }

    public BigPictureViewModel(
        IInstanceManager instanceManager,
        IGameLauncher gameLauncher,
        DownloadQueueManager downloadQueueManager,
        IReFixProfileSaveService? refixProfiles = null,
        IGamepadInputService? gamepad = null,
        ILocalizationService? localizationService = null,
        IBackgroundTaskService? backgroundTasks = null,
        ILocalCatalogRepository? localCatalog = null,
        ISteamCatalogSearchService? steamCatalogSearch = null,
        BrowseViewModel? browseViewModel = null,
        AppearanceService? appearanceService = null,
        AppSettingsService? appSettings = null,
        IBluMembership? bluMembership = null,
        ISteamTagCatalogService? tagCatalog = null,
        IModManagerRegistry? modManagerRegistry = null)
    {
        _instanceManager = instanceManager ?? throw new ArgumentNullException(nameof(instanceManager));
        _gameLauncher = gameLauncher ?? throw new ArgumentNullException(nameof(gameLauncher));
        _downloadQueueManager = downloadQueueManager ?? throw new ArgumentNullException(nameof(downloadQueueManager));
        _refixProfiles = refixProfiles;
        _gamepad = gamepad;
        _localizationService = localizationService;
        _backgroundTasks = backgroundTasks;
        _localCatalog = localCatalog;
        _steamCatalogSearch = steamCatalogSearch;
        _browseViewModel = browseViewModel;
        _appearanceService = appearanceService;
        _appSettings = appSettings;
        _bluMembership = bluMembership;
        _tagCatalog = tagCatalog;
        _modManagerRegistry = modManagerRegistry;
        _uiContext = SynchronizationContext.Current;
        _activeProfileBadgeText = L("String_UiDefault", "Default");

        BuildCatalogPresets([]);
        BuildOnScreenKeyboard();

        _downloadQueueManager.Queue.CollectionChanged += OnDownloadsCollectionChanged;
        HookDownloadItems();

        if (_backgroundTasks != null)
        {
            _backgroundTasks.TasksChanged += OnBackgroundTasksChanged;
            SyncBackgroundTasks();
        }

        _instanceManager.InstancesChanged += OnInstancesChanged;
        _gameLauncher.RunningStateChanged += OnGameRunningStateChanged;
        AppearanceService.AppliedChanged += OnAppearanceAppliedChanged;
        PageLayoutState.Current.PropertyChanged += OnPageLayoutStateChanged;

        if (_gamepad != null)
        {
            _isControllerConnected = _gamepad.IsControllerConnected;
            _activeControllerType = _gamepad.ActiveControllerType;
            _isGamepadMode = false;
            _gamepad.ButtonPressed += OnGamepadButtonPressed;
            _gamepad.ButtonReleased += OnGamepadButtonReleased;
            _gamepad.InputActivityDetected += OnGamepadInputActivity;
            _gamepad.ConnectionChanged += OnGamepadConnectionChanged;
            _gamepad.ControllerTypeChanged += OnGamepadControllerTypeChanged;
            _gamepad.Start();
        }

        RebuildNavigationHints();
        RefreshAdaptiveColorsForCurrentFocus();
        RefreshCompactStatus();
    }

    partial void OnActiveOverlayChanged(string value) => RebuildNavigationHints();
    partial void OnIsGamepadModeChanged(bool value)
    {
        OnPropertyChanged(nameof(ShutdownHoldButtonPrompt));
        RebuildNavigationHints();
    }
    partial void OnActiveControllerTypeChanged(GamepadControllerType value) => RebuildNavigationHints();

    public void NotifyKeyboardOrMouseInput()
    {
        if (IsGamepadMode)
            IsGamepadMode = false;
    }

    private void OnGamepadConnectionChanged(object? sender, bool connected)
    {
        PostToUi(() =>
        {
            if (_disposed) return;
            IsControllerConnected = connected;
            if (connected) IsGamepadMode = true;
        });
    }

    private void OnGamepadControllerTypeChanged(object? sender, GamepadControllerType controllerType)
    {
        PostToUi(() =>
        {
            if (_disposed) return;
            ActiveControllerType = controllerType;
        });
    }

    private void OnGamepadInputActivity(object? sender, EventArgs e)
    {
        if (IsGamepadMode && IsControllerConnected) return;
        PostToUi(() =>
        {
            if (_disposed) return;
            IsControllerConnected = true;
            if (!IsGamepadMode) IsGamepadMode = true;
        });
    }

    private static BigPictureHintItem MakeHint(string keyCap, string label, bool isGamepad, string tone = "neutral", bool circular = false)
    {
        return tone switch
        {
            // Authentic face-button & semantic key colors
            "ps_cross"    => new(keyCap, label, isGamepad, "#1E3A5F", "#60A5FA", "#7DD3FC", true),
            "ps_circle"   => new(keyCap, label, isGamepad, "#4C1D24", "#F87171", "#FCA5A5", true),
            "ps_square"   => new(keyCap, label, isGamepad, "#4A1D4E", "#E879F9", "#F5D0FE", true),
            "ps_triangle" => new(keyCap, label, isGamepad, "#134E4A", "#34D399", "#6EE7B7", true),
            "xb_a"        => new(keyCap, label, isGamepad, "#15803D", "#4ADE80", "#FFFFFF", true),
            "xb_b"        => new(keyCap, label, isGamepad, "#B91C1C", "#F87171", "#FFFFFF", true),
            "xb_x"        => new(keyCap, label, isGamepad, "#1D4ED8", "#60A5FA", "#FFFFFF", true),
            "xb_y"        => new(keyCap, label, isGamepad, "#B45309", "#FBBF24", "#FFFBEB", true),
            "kb_confirm"  => new(keyCap, label, isGamepad, "#172E4F", "#3B82F6", "#DBEAFE", circular),
            "kb_back"     => new(keyCap, label, isGamepad, "#3A1C22", "#EF4444", "#FECACA", circular),
            "kb_info"     => new(keyCap, label, isGamepad, "#1E2A45", "#60A5FA", "#DBEAFE", circular),
            "kb_warn"     => new(keyCap, label, isGamepad, "#3B2C16", "#F59E0B", "#FEF3C7", circular),
            "danger"      => new(keyCap, label, isGamepad, "#7F1D1D", "#EF4444", "#FECACA", circular),
            _             => new(keyCap, label, isGamepad, "#232630", "#525A70", "#F4F4F8", circular)
        };
    }

    private void RebuildNavigationHints()
    {
        NavigationHints.Clear();
        bool pad = IsGamepadMode;
        bool ps = IsPlayStationController;

        switch (ActiveOverlay)
        {
            case "VirtualKeyboard":
                if (pad && ps)
                {
                    NavigationHints.Add(MakeHint("D-Pad", L("String_BigPictureHintMove", "Move"), true));
                    NavigationHints.Add(MakeHint("✕", L("String_BigPictureHintLetter", "Type"), true, "ps_cross"));
                    NavigationHints.Add(MakeHint("□", L("String_BigPictureHintDelete", "Backspace"), true, "ps_square"));
                    NavigationHints.Add(MakeHint("△", L("String_BigPictureHintSpace", "Space"), true, "ps_triangle"));
                    NavigationHints.Add(MakeHint("Options", L("String_BigPictureOskSearch", "Search"), true));
                    NavigationHints.Add(MakeHint("○", L("String_BigPictureHintClose", "Close"), true, "ps_circle"));
                }
                else if (pad)
                {
                    NavigationHints.Add(MakeHint("D-Pad", L("String_BigPictureHintMove", "Move"), true));
                    NavigationHints.Add(MakeHint("A", L("String_BigPictureHintLetter", "Type"), true, "xb_a"));
                    NavigationHints.Add(MakeHint("X", L("String_BigPictureHintDelete", "Backspace"), true, "xb_x"));
                    NavigationHints.Add(MakeHint("Y", L("String_BigPictureHintSpace", "Space"), true, "xb_y"));
                    NavigationHints.Add(MakeHint("Start", L("String_BigPictureOskSearch", "Search"), true));
                    NavigationHints.Add(MakeHint("B", L("String_BigPictureHintClose", "Close"), true, "xb_b"));
                }
                else
                {
                    NavigationHints.Add(MakeHint("Type", L("String_BigPictureHintType", "Type text"), false));
                    NavigationHints.Add(MakeHint("Enter", L("String_BigPictureOskSearch", "Search"), false, "kb_confirm"));
                    NavigationHints.Add(MakeHint("Backspace", L("String_BigPictureHintDelete", "Backspace"), false, "kb_warn"));
                    NavigationHints.Add(MakeHint("Esc", L("String_BigPictureHintClose", "Close"), false, "kb_back"));
                }
                break;

            case "PowerMenu" when IsShutdownConfirmOpen:
                if (pad && ps)
                {
                    NavigationHints.Add(MakeHint("Hold ✕", L("String_BigPictureHintHoldConfirm", "Hold to shut down"), true, "danger"));
                    NavigationHints.Add(MakeHint("○", L("String_BigPictureHoldCancel", "Cancel"), true, "ps_circle"));
                }
                else if (pad)
                {
                    NavigationHints.Add(MakeHint("Hold A", L("String_BigPictureHintHoldConfirm", "Hold to shut down"), true, "danger"));
                    NavigationHints.Add(MakeHint("B", L("String_BigPictureHoldCancel", "Cancel"), true, "xb_b"));
                }
                else
                {
                    NavigationHints.Add(MakeHint("Hold Enter", L("String_BigPictureHintHoldConfirm", "Hold to shut down"), false, "danger"));
                    NavigationHints.Add(MakeHint("Esc", L("String_BigPictureHoldCancel", "Cancel"), false, "kb_back"));
                }
                break;

            case "InstanceDrawer":
            case "ExploreFilterDrawer":
            case "CatalogSheet":
            case "PowerMenu":
                if (pad && ps)
                {
                    NavigationHints.Add(MakeHint("D-Pad", L("String_BigPictureHintChoose", "Select"), true));
                    NavigationHints.Add(MakeHint("✕", ActiveOverlay == "ExploreFilterDrawer"
                        ? L("String_BigPictureHintToggle", "Toggle")
                        : L("String_BigPictureHintConfirm", "Confirm"), true, "ps_cross"));
                    NavigationHints.Add(MakeHint("○", L("String_BigPictureHintClose", "Close"), true, "ps_circle"));
                }
                else if (pad)
                {
                    NavigationHints.Add(MakeHint("D-Pad", L("String_BigPictureHintChoose", "Select"), true));
                    NavigationHints.Add(MakeHint("A", ActiveOverlay == "ExploreFilterDrawer"
                        ? L("String_BigPictureHintToggle", "Toggle")
                        : L("String_BigPictureHintConfirm", "Confirm"), true, "xb_a"));
                    NavigationHints.Add(MakeHint("B", L("String_BigPictureHintClose", "Close"), true, "xb_b"));
                }
                else
                {
                    NavigationHints.Add(MakeHint("↑↓", L("String_BigPictureHintChoose", "Select"), false));
                    NavigationHints.Add(MakeHint("Enter", ActiveOverlay == "ExploreFilterDrawer"
                        ? L("String_BigPictureHintToggle", "Toggle")
                        : L("String_BigPictureHintConfirm", "Confirm"), false, "kb_confirm"));
                    NavigationHints.Add(MakeHint("Esc", L("String_BigPictureHintClose", "Close"), false, "kb_back"));
                }
                break;

            default:
                string contextHintLabel = ActiveFocusIsOwned
                    ? L("String_BigPictureHintInstance", "Instance")
                    : L("String_BigPictureHintFilters", "Filters");
                if (pad && ps)
                {
                    NavigationHints.Add(MakeHint("L / D-Pad", L("String_BigPictureHintNavigate", "Navigate"), true));
                    NavigationHints.Add(MakeHint("✕", L("String_BigPictureHintPlayInstall", "Play / Install"), true, "ps_cross"));
                    NavigationHints.Add(MakeHint("□", contextHintLabel, true, "ps_square"));
                    NavigationHints.Add(MakeHint("△", L("String_BigPictureHintSearch", "Search"), true, "ps_triangle"));
                    NavigationHints.Add(MakeHint("L1 / R1", L("String_BigPictureHintSection", "Section"), true));
                    NavigationHints.Add(MakeHint("Create", L("String_BigPictureHintActivity", "Activity"), true));
                    NavigationHints.Add(MakeHint("○", L("String_BigPictureHintBack", "Back / Exit"), true, "ps_circle"));
                }
                else if (pad)
                {
                    NavigationHints.Add(MakeHint("LS / D-Pad", L("String_BigPictureHintNavigate", "Navigate"), true));
                    NavigationHints.Add(MakeHint("A", L("String_BigPictureHintPlayInstall", "Play / Install"), true, "xb_a"));
                    NavigationHints.Add(MakeHint("X", contextHintLabel, true, "xb_x"));
                    NavigationHints.Add(MakeHint("Y", L("String_BigPictureHintSearch", "Search"), true, "xb_y"));
                    NavigationHints.Add(MakeHint("LB / RB", L("String_BigPictureHintSection", "Section"), true));
                    NavigationHints.Add(MakeHint("View", L("String_BigPictureHintActivity", "Activity"), true));
                    NavigationHints.Add(MakeHint("B", L("String_BigPictureHintBack", "Back / Exit"), true, "xb_b"));
                }
                else
                {
                    NavigationHints.Add(MakeHint("↑↓←→", L("String_BigPictureHintNavigate", "Navigate"), false));
                    NavigationHints.Add(MakeHint("Enter", L("String_BigPictureHintPlayInstall", "Play / Install"), false, "kb_confirm"));
                    NavigationHints.Add(MakeHint("X", contextHintLabel, false, "kb_info"));
                    NavigationHints.Add(MakeHint("Y", L("String_BigPictureHintSearch", "Search"), false, "kb_warn"));
                    NavigationHints.Add(MakeHint("Q / E", L("String_BigPictureHintSection", "Section"), false));
                    NavigationHints.Add(MakeHint("D", L("String_BigPictureHintActivity", "Activity"), false));
                    NavigationHints.Add(MakeHint("Esc", L("String_BigPictureHintBack", "Back / Exit"), false, "kb_back"));
                }
                break;
        }
    }

    // ── Initialization ─────────────────────────────────────────────────────────
    public async Task InitializeAsync()
    {
        await ReloadLibraryAsync().ConfigureAwait(true);

        if (_refixProfiles != null)
        {
            try
            {
                var profs = await _refixProfiles.GetProfilesAsync(_cts.Token).ConfigureAwait(true);
                Profiles.Clear();
                foreach (var p in profs) Profiles.Add(p);
                await RefreshActiveProfileBadgeAsync().ConfigureAwait(true);
            }
            catch { }
        }

        await BuildSmartExploreTagsAsync().ConfigureAwait(true);
        await LoadExploreFeedAsync(reset: true).ConfigureAwait(true);
    }

    private async Task ReloadLibraryAsync()
    {
        long seq = Interlocked.Increment(ref _libraryReloadSequence);
        var all = await _instanceManager.GetAllAsync(_cts.Token).ConfigureAwait(false);
        void Apply()
        {
            // Older reload finishing last must not restore pre-install snapshots.
            if (_disposed || seq != Interlocked.Read(ref _libraryReloadSequence)) return;
            IsLibraryLoading = false;
            var prevId = SelectedGame?.Id;
            _allGames = all.ToList();
            _libraryAppIds = all.Where(g => g.AppId > 0).Select(g => g.AppId).ToHashSet();

            var orderedAll = all
                .OrderByDescending(i => i.LastPlayedAt.HasValue)
                .ThenByDescending(i => i.LastPlayedAt ?? DateTimeOffset.MinValue)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Games.Clear();
            foreach (var g in orderedAll) Games.Add(g);

            // Recientes: played games first (up to 8); if none played yet, top 6 installed games
            var recentSlice = orderedAll.Any(g => g.LastPlayedAt.HasValue)
                ? orderedAll.Where(g => g.LastPlayedAt.HasValue).Take(8).ToList()
                : orderedAll.Take(6).ToList();

            var recentIds = recentSlice.Select(g => g.Id).ToHashSet();
            var restInstalled = orderedAll
                .Where(g => !recentIds.Contains(g.Id))
                .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            RecentGames.Clear();
            foreach (var g in recentSlice) RecentGames.Add(g);

            InstalledGames.Clear();
            foreach (var g in restInstalled) InstalledGames.Add(g);

            OnPropertyChanged(nameof(HasRecentGames));
            OnPropertyChanged(nameof(HasInstalledGames));
            OnPropertyChanged(nameof(ShowRecentSection));
            OnPropertyChanged(nameof(ShowInstalledSection));
            OnPropertyChanged(nameof(IsLibraryEmpty));

            if (Games.Count > 0)
            {
                int gIdx = prevId.HasValue ? orderedAll.FindIndex(g => g.Id == prevId.Value) : 0;
                if (gIdx < 0) gIdx = 0;
                SelectedIndex = gIdx;
                SelectedGame = Games[gIdx];
                SyncZoneIndicesFromSelectedGame();
                RefreshSelectedInstanceDetails(SelectedGame);
            }
            else
            {
                SelectedIndex = -1;
                SelectedRecentIndex = -1;
                SelectedInstalledIndex = -1;
                SelectedGame = null;
                RefreshSelectedInstanceDetails(null);
            }

            foreach (var c in PopularNewItems) c.IsInLibrary = _libraryAppIds.Contains(c.AppId);
            foreach (var c in CatalogItems) c.IsInLibrary = _libraryAppIds.Contains(c.AppId);
        }

        await PostToUiAsync(Apply).ConfigureAwait(false);
    }

    private void SyncZoneIndicesFromSelectedGame()
    {
        if (SelectedGame == null) return;
        int rIdx = RecentGames.IndexOf(SelectedGame);
        if (rIdx >= 0)
        {
            ActiveFocusZone = "Recent";
            SelectedRecentIndex = rIdx;
            SelectedInstalledIndex = -1;
            return;
        }
        int iIdx = InstalledGames.IndexOf(SelectedGame);
        if (iIdx >= 0)
        {
            ActiveFocusZone = "Installed";
            SelectedInstalledIndex = iIdx;
            SelectedRecentIndex = -1;
        }
    }

    partial void OnSelectedIndexChanged(int value)
    {
        if (Games.Count == 0)
        {
            SelectedGame = null;
            return;
        }
        int idx = Math.Clamp(value, 0, Games.Count - 1);
        if (idx != value)
        {
            SelectedIndex = idx;
            return;
        }
        SelectedGame = Games[idx];
        SyncZoneIndicesFromSelectedGame();
        _ = RefreshActiveProfileBadgeAsync();
        RefreshSelectedInstanceDetails(SelectedGame);
        RefreshAdaptiveColorsForCurrentFocus();
    }

    partial void OnSelectedRecentIndexChanged(int value)
    {
        if (value < 0 || value >= RecentGames.Count) return;
        ActiveFocusZone = "Recent";
        SelectedInstalledIndex = -1;
        SelectedPopularNewIndex = -1;
        SelectedCatalogIndex = -1;
        var g = RecentGames[value];
        if (!ReferenceEquals(SelectedGame, g))
        {
            SelectedGame = g;
            int gIdx = Games.IndexOf(g);
            if (gIdx >= 0) _selectedIndex = gIdx;
            OnPropertyChanged(nameof(SelectedIndex));
            _ = RefreshActiveProfileBadgeAsync();
            RefreshSelectedInstanceDetails(g);
        }
        RefreshAdaptiveColorsForCurrentFocus();
        OnScrollItemIntoViewRequested?.Invoke("Recent", value);
    }

    partial void OnSelectedInstalledIndexChanged(int value)
    {
        if (value < 0 || value >= InstalledGames.Count) return;
        ActiveFocusZone = "Installed";
        SelectedRecentIndex = -1;
        SelectedPopularNewIndex = -1;
        SelectedCatalogIndex = -1;
        var g = InstalledGames[value];
        if (!ReferenceEquals(SelectedGame, g))
        {
            SelectedGame = g;
            int gIdx = Games.IndexOf(g);
            if (gIdx >= 0) _selectedIndex = gIdx;
            OnPropertyChanged(nameof(SelectedIndex));
            _ = RefreshActiveProfileBadgeAsync();
            RefreshSelectedInstanceDetails(g);
        }
        RefreshAdaptiveColorsForCurrentFocus();
        OnScrollItemIntoViewRequested?.Invoke("Installed", value);
    }

    partial void OnSelectedPopularNewIndexChanged(int value)
    {
        if (value < 0 || value >= PopularNewItems.Count) return;
        ActiveFocusZone = "PopularNew";
        SelectedRecentIndex = -1;
        SelectedInstalledIndex = -1;
        SelectedCatalogIndex = -1;
        SelectedCatalogItem = PopularNewItems[value];
        OnPropertyChanged(nameof(PopularNewCarouselStatusText));
        RefreshAdaptiveColorsForCurrentFocus();
        OnScrollItemIntoViewRequested?.Invoke("PopularNew", value);
    }

    partial void OnSelectedCatalogIndexChanged(int value)
    {
        if (value < 0 || value >= CatalogItems.Count) return;
        ActiveFocusZone = "Catalog";
        SelectedRecentIndex = -1;
        SelectedInstalledIndex = -1;
        SelectedPopularNewIndex = -1;
        SelectedCatalogItem = CatalogItems[value];
        RefreshAdaptiveColorsForCurrentFocus();
        OnScrollItemIntoViewRequested?.Invoke("Catalog", value);

        if (CanLoadMoreCatalog && !IsCatalogLoading && value >= CatalogItems.Count - Math.Max(4, CatalogGridColumns))
        {
            _ = LoadMoreCatalogAsync();
        }
    }

    // ── Smart Explore Tags + Similar Games + Feed ──────────────────────────────
    public async Task BuildSmartExploreTagsAsync()
    {
        var frequentTags = new List<(int TagId, string Name)>();
        var counts = new Dictionary<int, int>();

        if (_tagCatalog != null && _cachedTagCatalog == null)
        {
            try
            {
                using var tagCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                tagCts.CancelAfter(1500);
                _cachedTagCatalog = await _tagCatalog.GetCatalogAsync(tagCts.Token).ConfigureAwait(false);
            }
            catch { }
        }

        if (_localCatalog != null)
        {
            var ownedAppIds = _allGames.Where(g => g.AppId > 0).Select(g => g.AppId).Distinct().ToList();
            if (ownedAppIds.Count > 0)
            {
                try
                {
                    var (ownedCatalogItems, _, _) = await _localCatalog.QueryAsync(new LocalCatalogQuery
                    {
                        RestrictToAppIds = ownedAppIds,
                        Limit = ownedAppIds.Count
                    }, _cts.Token).ConfigureAwait(false);

                    foreach (var item in ownedCatalogItems)
                    {
                        foreach (var tid in item.TagIds.Distinct())
                        {
                            if (tid is 4182 or 7481) continue;
                            counts[tid] = counts.TryGetValue(tid, out var c) ? c + 1 : 1;
                        }
                    }
                }
                catch { }
            }
        }

        // Also infer frequented tags directly from loaded GameInstance Metadata (StoreTags / Genres)
        if (counts.Count < 4)
        {
            var nameToId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in FallbackTagNames) nameToId[kv.Value] = kv.Key;
            if (_cachedTagCatalog != null)
            {
                foreach (var kv in _cachedTagCatalog)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Value.Name)) nameToId[kv.Value.Name] = kv.Key;
                    if (!string.IsNullOrWhiteSpace(kv.Value.CanonicalName)) nameToId[kv.Value.CanonicalName] = kv.Key;
                }
            }

            foreach (var game in _allGames)
            {
                var meta = game.Metadata;
                if (meta == null) continue;
                var labels = meta.StoreTags.Count > 0 ? meta.StoreTags : meta.Genres;
                foreach (var lbl in labels.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (nameToId.TryGetValue(lbl, out var tid) && tid is not (4182 or 7481))
                        counts[tid] = counts.TryGetValue(tid, out var c) ? c + 1 : 1;
                }
            }
        }

        foreach (var kv in counts.OrderByDescending(k => k.Value).Take(4))
        {
            string? name = null;
            if (_cachedTagCatalog != null && _cachedTagCatalog.TryGetValue(kv.Key, out var steamTag))
                name = steamTag.Name;
            else if (FallbackTagNames.TryGetValue(kv.Key, out var fb))
                name = fb;

            if (!string.IsNullOrWhiteSpace(name))
                frequentTags.Add((kv.Key, name));
        }

        await PostToUiAsync(() => BuildCatalogPresets(frequentTags)).ConfigureAwait(false);
    }

    private void BuildCatalogPresets(IReadOnlyList<(int TagId, string Name)> frequentTags)
    {
        var prevSelectedId = CatalogPresets.FirstOrDefault(p => p.IsSelected)?.Id ?? "all";
        CatalogPresets.Clear();

        CatalogPresets.Add(new("all", L("String_BigPicturePresetPopular", "Popular"), "reviewcount",
            isSelected: prevSelectedId == "all"));

        foreach (var (tid, name) in frequentTags)
        {
            string chipId = $"tag_{tid}";
            CatalogPresets.Add(new(chipId, name, "reviewcount", tagId: tid,
                isPersonalTag: true, isSelected: prevSelectedId == chipId));
        }

        CatalogPresets.Add(new("free", L("String_BigPicturePresetFree", "Free"), "reviewcount",
            maxPriceCents: 0, isSelected: prevSelectedId == "free"));
        CatalogPresets.Add(new("compact", L("String_BigPicturePresetCompact", "Under 5 GB"), "reviews",
            maxSizeMb: 5120, isSelected: prevSelectedId == "compact"));
        CatalogPresets.Add(new("deck", L("String_BigPicturePresetController", "Controller & Deck"), "reviews",
            controllerFriendly: true, isSelected: prevSelectedId == "deck"));
        CatalogPresets.Add(new("discover", L("String_BigPictureDiscoverTag", "Discover"), "reviews",
            isDiscover: true, isSelected: false));

        if (!CatalogPresets.Any(p => p.IsSelected))
        {
            CatalogPresets[0].IsSelected = true;
            SelectedPresetIndex = 0;
        }
        else
        {
            for (int i = 0; i < CatalogPresets.Count; i++)
            {
                if (CatalogPresets[i].IsSelected) { SelectedPresetIndex = i; break; }
            }
        }
    }

    [RelayCommand]
    public async Task SelectCatalogPresetAsync(BigPictureCatalogPreset? preset)
    {
        if (preset == null) return;
        if (preset.IsDiscover)
        {
            await DiscoverRandomTagAsync().ConfigureAwait(true);
            return;
        }

        SimilarSourceGame = null;
        if (preset.TagId.HasValue)
        {
            _selectedExploreCategoryId = "all";
            _selectedExploreTagIds.Clear();
            _selectedExploreTagIds.Add(preset.TagId.Value);
        }
        else
        {
            _selectedExploreCategoryId = preset.Id;
            _selectedExploreTagIds.Clear();
        }

        for (int i = 0; i < CatalogPresets.Count; i++)
        {
            bool match = ReferenceEquals(CatalogPresets[i], preset) || CatalogPresets[i].Id == preset.Id;
            CatalogPresets[i].IsSelected = match;
            if (match) SelectedPresetIndex = i;
        }
        NotifyExploreFilterState();
        await LoadExploreFeedAsync(reset: true).ConfigureAwait(true);
    }

    private void NotifyExploreFilterState()
    {
        OnPropertyChanged(nameof(HasActiveExploreFilters));
        OnPropertyChanged(nameof(ActiveExploreFilterCount));
        OnPropertyChanged(nameof(ShowContextDrawerActiveDot));
    }

    [RelayCommand]
    public async Task DiscoverRandomTagAsync()
    {
        var shownTagIds = CatalogPresets.Where(p => p.TagId.HasValue).Select(p => p.TagId!.Value).ToHashSet();
        int chosenId = 0;
        string? chosenName = null;

        if (_tagCatalog != null)
        {
            try
            {
                var randomTag = await _tagCatalog.GetRandomAsync("genres", shownTagIds, _cts.Token).ConfigureAwait(true);
                if (randomTag != null)
                {
                    chosenId = randomTag.TagId;
                    chosenName = randomTag.Name;
                }
            }
            catch { }
        }

        if (chosenId == 0)
        {
            for (int attempt = 0; attempt < DiscoveryTagPool.Length; attempt++)
            {
                int cand = DiscoveryTagPool[(_discoveryCursor + attempt) % DiscoveryTagPool.Length];
                if (!shownTagIds.Contains(cand) || attempt == DiscoveryTagPool.Length - 1)
                {
                    chosenId = cand;
                    _discoveryCursor = (_discoveryCursor + attempt + 1) % DiscoveryTagPool.Length;
                    break;
                }
            }
            chosenName = FallbackTagNames.GetValueOrDefault(chosenId, "Action");
        }

        SimilarSourceGame = null;
        string chipId = $"tag_{chosenId}";
        var existing = CatalogPresets.FirstOrDefault(p => p.Id == chipId);
        if (existing == null)
        {
            int insertIdx = Math.Max(1, CatalogPresets.Count - 1);
            existing = new BigPictureCatalogPreset(chipId, chosenName ?? "Action", "reviews", tagId: chosenId, isPersonalTag: true);
            CatalogPresets.Insert(insertIdx, existing);
        }

        for (int i = 0; i < CatalogPresets.Count; i++)
        {
            bool match = ReferenceEquals(CatalogPresets[i], existing);
            CatalogPresets[i].IsSelected = match;
            if (match) SelectedPresetIndex = i;
        }

        StatusMessage = chosenName ?? string.Empty;
        await LoadExploreFeedAsync(reset: true).ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task FindSimilarToGameAsync(GameInstance? game = null)
    {
        var target = game ?? SelectedGame;
        if (target == null || target.AppId == 0) return;

        ActiveOverlay = "None";
        SimilarSourceGame = target;
        CatalogSearchTerm = string.Empty;
        OnPropertyChanged(nameof(HasCatalogSearchTerm));

        IReadOnlyList<int> targetTags = [];
        if (_localCatalog != null)
        {
            try
            {
                var meta = await _localCatalog.GetByAppIdAsync(target.AppId, _cts.Token).ConfigureAwait(true);
                if (meta != null && meta.TagIds.Count > 0)
                {
                    targetTags = meta.TagIds.Where(t => t != 4182).Take(3).ToList();
                }
            }
            catch { }
        }

        _catalogCts?.Cancel();
        _catalogCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _catalogCts = cts;

        IsCatalogLoading = true;
        OnPropertyChanged(nameof(ShowPopularSkeletons));
        OnPropertyChanged(nameof(ShowCatalogSkeletons));
        HasCatalogError = false;
        CatalogErrorMessage = null;
        IsCatalogEmpty = false;
        PopularNewItems.Clear();
        OnPropertyChanged(nameof(HasPopularNewItems));
        CatalogItems.Clear();

        try
        {
            IReadOnlyList<CatalogAppItem> loaded = [];
            if (_localCatalog != null && targetTags.Count > 0)
            {
                var (items, _, _) = await _localCatalog.QueryAsync(new LocalCatalogQuery
                {
                    IncludedTagIds = targetTags,
                    AppTypes = SteamStoreFacets.AppTypeGames,
                    HideAdult = true,
                    Released = true,
                    SortBy = "reviews",
                    Descending = true,
                    Limit = CatalogPageSize
                }, cts.Token).ConfigureAwait(true);
                loaded = items.Where(x => x.AppId != target.AppId).ToList();
            }
            else if (_steamCatalogSearch != null)
            {
                var page = await _steamCatalogSearch.SearchAsync(new SteamSearchQuery
                {
                    Term = target.Name,
                    SortBy = "Reviews_DESC",
                    Count = CatalogPageSize
                }, cts.Token).ConfigureAwait(true);
                loaded = page.Items.Where(x => x.AppId != target.AppId).Select(MapSearchResult).ToList();
            }

            if (cts.IsCancellationRequested || _disposed) return;

            foreach (var item in loaded)
                CatalogItems.Add(new BigPictureCatalogItem(item, _libraryAppIds.Contains(item.AppId)));

            IsCatalogEmpty = CatalogItems.Count == 0;
            CanLoadMoreCatalog = false;
            CatalogTotalCount = CatalogItems.Count;

            if (CatalogItems.Count > 0)
                SelectedCatalogIndex = 0;

            ActiveScrollSection = "explore";
            OnScrollToSectionRequested?.Invoke("explore");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            HasCatalogError = true;
            CatalogErrorMessage = string.Format(L("String_BigPictureCatalogErrorFormat", "Could not load catalog: {0}"), ex.Message);
            IsCatalogEmpty = true;
        }
        finally
        {
            if (!cts.IsCancellationRequested)
            {
                IsCatalogLoading = false;
                OnPropertyChanged(nameof(ShowPopularSkeletons));
                OnPropertyChanged(nameof(ShowCatalogSkeletons));
            }
        }
    }

    [RelayCommand]
    public async Task ClearSimilarFilterAsync()
    {
        SimilarSourceGame = null;
        await LoadExploreFeedAsync(reset: true).ConfigureAwait(true);
    }

    [RelayCommand]
    public Task RetryCatalogAsync() => LoadExploreFeedAsync(reset: true);

    [RelayCommand]
    public Task LoadMoreCatalogAsync() => LoadExploreFeedAsync(reset: false);

    [RelayCommand]
    public Task ClearCatalogSearchAsync()
    {
        CatalogSearchTerm = string.Empty;
        OskBuffer = string.Empty;
        OnPropertyChanged(nameof(HasCatalogSearchTerm));
        return LoadExploreFeedAsync(reset: true);
    }

    public Task LoadCatalogAsync(bool reset) => LoadExploreFeedAsync(reset);

    public async Task LoadExploreFeedAsync(bool reset)
    {
        _catalogCts?.Cancel();
        _catalogCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _catalogCts = cts;

        if (reset)
        {
            _catalogOffset = 0;
            PopularNewItems.Clear();
            CatalogItems.Clear();
            SelectedPopularNewIndex = -1;
            SelectedCatalogIndex = -1;
            OnPropertyChanged(nameof(HasPopularNewItems));
            OnPropertyChanged(nameof(PopularNewCarouselStatusText));
        }

        IsCatalogLoading = true;
        OnPropertyChanged(nameof(ShowPopularSkeletons));
        OnPropertyChanged(nameof(ShowCatalogSkeletons));
        HasCatalogError = false;
        CatalogErrorMessage = null;
        IsCatalogEmpty = false;

        try
        {
            var preset = SelectedPresetIndex >= 0 && SelectedPresetIndex < CatalogPresets.Count
                ? CatalogPresets[SelectedPresetIndex]
                : CatalogPresets[0];

            var effectiveCategory = _selectedExploreCategoryId;
            var (catSortBy, catMaxPrice, catMaxSize, catController) = effectiveCategory switch
            {
                "toprated" => ("reviews", preset.MaxPriceCents, preset.MaxSizeMb, preset.ControllerFriendly),
                "new" => ("released", (int?)null, (int?)null, false),
                "free" => ("reviewcount", (int?)0, (int?)null, false),
                "compact" => ("reviews", (int?)null, (int?)5120, false),
                "deck" => ("reviews", (int?)null, (int?)null, true),
                _ => (preset.SortBy ?? "reviewcount", preset.MaxPriceCents, preset.MaxSizeMb, preset.ControllerFriendly)
            };

            var term = string.IsNullOrWhiteSpace(CatalogSearchTerm) ? null : CatalogSearchTerm.Trim();
            bool showPopularNewRow = reset && term == null && SimilarSourceGame == null && !HasActiveExploreFilters && preset.Id == "all";

            var popularAppIds = new HashSet<uint>();
            if (showPopularNewRow && _localCatalog != null)
            {
                long ninetyDaysAgo = DateTimeOffset.UtcNow.AddDays(-180).ToUnixTimeSeconds();
                var (popItems, _, _) = await _localCatalog.QueryAsync(new LocalCatalogQuery
                {
                    AppTypes = SteamStoreFacets.AppTypeGames,
                    MinRatingPercent = 72,
                    MinReleaseDateUtc = ninetyDaysAgo,
                    HideAdult = true,
                    Released = true,
                    SortBy = "reviewcount",
                    Descending = true,
                    Limit = 24
                }, cts.Token).ConfigureAwait(true);

                if (popItems.Count == 0)
                {
                    var (fallbackPop, _, _) = await _localCatalog.QueryAsync(new LocalCatalogQuery
                    {
                        AppTypes = SteamStoreFacets.AppTypeGames,
                        HideAdult = true,
                        Released = true,
                        SortBy = "released",
                        Descending = true,
                        Limit = 24
                    }, cts.Token).ConfigureAwait(true);
                    popItems = fallbackPop;
                }

                if (cts.IsCancellationRequested || _disposed) return;

                foreach (var p in popItems)
                {
                    popularAppIds.Add(p.AppId);
                    PopularNewItems.Add(new BigPictureCatalogItem(p, _libraryAppIds.Contains(p.AppId)));
                }
            }
            else if (showPopularNewRow && _steamCatalogSearch != null)
            {
                var popPage = await _steamCatalogSearch.SearchAsync(new SteamSearchQuery
                {
                    SortBy = "Released_DESC",
                    Count = 24
                }, cts.Token).ConfigureAwait(true);

                if (cts.IsCancellationRequested || _disposed) return;

                foreach (var sr in popPage.Items)
                {
                    popularAppIds.Add(sr.AppId);
                    PopularNewItems.Add(new BigPictureCatalogItem(MapSearchResult(sr), _libraryAppIds.Contains(sr.AppId)));
                }
            }

            OnPropertyChanged(nameof(HasPopularNewItems));
            OnPropertyChanged(nameof(PopularNewCarouselColumns));
            OnPropertyChanged(nameof(PopularNewCarouselStatusText));
            OnPropertyChanged(nameof(ShowPopularSkeletons));

            IReadOnlyList<CatalogAppItem> loadedItems = [];
            int totalCount = 0;

            if (_localCatalog != null)
            {
                var includeTags = new List<int>(_selectedExploreTagIds);
                if (includeTags.Count == 0 && preset.TagId.HasValue)
                    includeTags.Add(preset.TagId.Value);
                if (catController && !includeTags.Contains(7481))
                    includeTags.Add(7481);

                var query = new LocalCatalogQuery
                {
                    Term = term,
                    IncludedTagIds = includeTags.Count > 0 ? includeTags : null,
                    AppTypes = SteamStoreFacets.AppTypeGames,
                    MaxPriceCents = catMaxPrice,
                    MaxSizeMb = catMaxSize,
                    HideAdult = true,
                    Released = true,
                    SortBy = catSortBy,
                    Descending = true,
                    Offset = _catalogOffset,
                    Limit = CatalogPageSize
                };

                var (items, total, _) = await _localCatalog.QueryAsync(query, cts.Token).ConfigureAwait(true);
                loadedItems = items;
                totalCount = total;
            }

            if (loadedItems.Count == 0 && _steamCatalogSearch != null && _catalogOffset == 0)
            {
                var steamPage = await _steamCatalogSearch.SearchAsync(new SteamSearchQuery
                {
                    Term = term,
                    SortBy = preset.SortBy == "released" ? "Released_DESC" : "Reviews_DESC",
                    Start = 0,
                    Count = CatalogPageSize
                }, cts.Token).ConfigureAwait(true);

                loadedItems = steamPage.Items.Select(MapSearchResult).ToList();
                totalCount = steamPage.TotalCount;
            }

            if (cts.IsCancellationRequested || _disposed) return;

            foreach (var item in loadedItems)
            {
                if (popularAppIds.Contains(item.AppId)) continue;
                CatalogItems.Add(new BigPictureCatalogItem(item, _libraryAppIds.Contains(item.AppId)));
            }

            _catalogOffset += loadedItems.Count;
            CatalogTotalCount = totalCount;
            CanLoadMoreCatalog = loadedItems.Count >= CatalogPageSize && _catalogOffset < totalCount;
            IsCatalogEmpty = PopularNewItems.Count == 0 && CatalogItems.Count == 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            HasCatalogError = true;
            CatalogErrorMessage = string.Format(L("String_BigPictureCatalogErrorFormat", "Could not load catalog: {0}"), ex.Message);
            IsCatalogEmpty = PopularNewItems.Count == 0 && CatalogItems.Count == 0;
        }
        finally
        {
            if (!cts.IsCancellationRequested)
            {
                IsCatalogLoading = false;
                OnPropertyChanged(nameof(ShowPopularSkeletons));
                OnPropertyChanged(nameof(ShowCatalogSkeletons));
            }
        }
    }

    private static CatalogAppItem MapSearchResult(SearchResult sr) => new()
    {
        AppId = sr.AppId,
        Name = sr.Name,
        HeaderImageUrl = sr.HeaderImageUrl,
        AppType = sr.AppType,
        PriceCents = sr.PriceCents,
        ReleaseDateUtc = sr.ReleaseDateUtc,
        HasWindows = sr.HasWindows,
        HasLinux = sr.HasLinux,
        HasMac = sr.HasMac,
        DlcCount = sr.DlcCount,
        StorageMb = sr.EstimatedSizeBytes is > 0 ? (int)(sr.EstimatedSizeBytes.Value / (1024L * 1024L)) : null
    };

    // ── Pertinent-Only Rich Instance Details ───────────────────────────────────
    public void RefreshSelectedInstanceDetails(GameInstance? game)
    {
        _detailsCts?.Cancel();
        _detailsCts?.Dispose();
        _detailsCts = null;

        if (game == null)
        {
            HasImportedPlatform = false;
            ImportedPlatformName = string.Empty;
            HasPlayTime = false;
            SelectedGamePlayTimeText = string.Empty;
            HasLastPlayed = false;
            SelectedGameLastPlayedText = string.Empty;
            HasEngineInfo = false;
            SelectedGameEngineText = string.Empty;
            HasEmulatorInfo = false;
            EmulatorInfoText = string.Empty;
            HasActiveDlcs = false;
            ActiveDlcsText = string.Empty;
            HasActiveMods = false;
            ActiveModsText = string.Empty;
            SelectedGameStatusText = string.Empty;
            IsSelectedGameRunning = false;
            PlayFeedbackState = IsSelectedGameLaunching ? "Launching" : "Idle";
            return;
        }

        // 1. Imported Platform (hide if native DepotBox / not imported)
        switch (game.Origin)
        {
            case InstanceOrigin.Steam:
                HasImportedPlatform = true;
                ImportedPlatformIconKey = "IconSteam";
                ImportedPlatformName = "Steam";
                break;
            case InstanceOrigin.EpicGames:
                HasImportedPlatform = true;
                ImportedPlatformIconKey = "IconEpicGames";
                ImportedPlatformName = "Epic Games";
                break;
            case InstanceOrigin.MicrosoftStore:
                HasImportedPlatform = true;
                ImportedPlatformIconKey = "IconMicrosoftStore";
                ImportedPlatformName = "Microsoft Store";
                break;
            case InstanceOrigin.ImportedFolder:
                HasImportedPlatform = true;
                ImportedPlatformIconKey = "IconFolder";
                ImportedPlatformName = L("String_BigPictureOriginLocal", "Local Folder");
                break;
            default:
                HasImportedPlatform = false;
                ImportedPlatformIconKey = "IconFolder";
                ImportedPlatformName = string.Empty;
                break;
        }

        // 2. Playtime & Last Played (hide if never played / < 1m)
        HasPlayTime = game.TotalPlayTime >= TimeSpan.FromMinutes(1);
        SelectedGamePlayTimeText = HasPlayTime ? FormatPlayTime(game.TotalPlayTime) : string.Empty;

        HasLastPlayed = game.LastPlayedAt.HasValue;
        SelectedGameLastPlayedText = game.LastPlayedAt is { } dt ? dt.ToLocalTime().ToString("d") : string.Empty;

        // 3. Engine (hide if unknown/generic)
        var engName = game.Engine?.Name;
        HasEngineInfo = !string.IsNullOrWhiteSpace(engName) &&
                        !engName.Equals("Generic", StringComparison.OrdinalIgnoreCase) &&
                        !engName.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
        SelectedGameEngineText = HasEngineInfo ? engName! : string.Empty;

        // 4. Emulator name + version (hide if no emulator active/configured)
        bool hasEmu = game.EmulatorEnabled ||
                      !string.IsNullOrWhiteSpace(game.EmulatorId) ||
                      !string.IsNullOrWhiteSpace(game.InstalledEmulatorVersion);
        if (hasEmu)
        {
            string emuName = game.EmulatorId switch
            {
                "refix_goldberg" or "refix" => "ReFix",
                "goldberg" => "Goldberg",
                "onlinefix" => "OnlineFix",
                _ when !string.IsNullOrWhiteSpace(game.EmulatorId) => game.EmulatorId,
                _ => "ReFix"
            };
            string ver = !string.IsNullOrWhiteSpace(game.InstalledEmulatorVersion)
                ? $" v{game.InstalledEmulatorVersion.TrimStart('v', 'V')}"
                : string.Empty;
            HasEmulatorInfo = true;
            EmulatorInfoText = $"{emuName}{ver}";
        }
        else
        {
            HasEmulatorInfo = false;
            EmulatorInfoText = string.Empty;
        }

        // 5. Active DLCs (hide if 0)
        int activeDlcs = game.DlcUnlockerInstalled
            ? (game.UnlockedDlcIds.Count > 0 ? game.UnlockedDlcIds.Count : game.Dlcs.Count)
            : game.Dlcs.Count(d => d.IsInstalled);
        HasActiveDlcs = activeDlcs > 0;
        ActiveDlcsText = activeDlcs > 0 ? activeDlcs.ToString() : string.Empty;

        // 6. Status text + live running feedback sync
        bool isRunningNow = _gameLauncher.IsRunning(game.Id);
        IsSelectedGameRunning = isRunningNow;
        PlayFeedbackState = IsSelectedGameLaunching ? "Launching" : (isRunningNow ? "Running" : "Idle");

        SelectedGameStatusText = IsSelectedGameLaunching
            ? L("String_BigPictureStatusLaunching", "Launching...")
            : isRunningNow
                ? L("String_BigPictureStatusRunning", "Running")
                : game.HasUpdateAvailable
                    ? L("String_BigPictureStatusUpdate", "Update Available")
                    : game.Status switch
                    {
                        InstanceStatus.Ready => L("String_BigPictureStatusReady", "Ready to Play"),
                        InstanceStatus.Running => L("String_BigPictureStatusReady", "Ready to Play"),
                        InstanceStatus.Downloading => L("String_BigPictureStatusDownloading", "Downloading"),
                        InstanceStatus.Updating => L("String_BigPictureStatusUpdating", "Updating"),
                        InstanceStatus.NotInstalled => L("String_BigPictureStatusNotInstalled", "Not Installed"),
                        _ => game.Status.ToString()
                    };

        // 7. Active Mods / Mod Loader / Native Mod Support (async check, hidden if none & unsupported)
        HasActiveMods = false;
        ActiveModsText = string.Empty;
        OnPropertyChanged(nameof(ActiveFocusSubtitle));
        OnPropertyChanged(nameof(ActiveFocusStatusText));
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _detailsCts = cts;
        _ = LoadPertinentModInfoAsync(game, cts.Token);
    }

    private async Task LoadPertinentModInfoAsync(GameInstance game, CancellationToken ct)
    {
        try
        {
            // Debounce disk checks while quickly sliding across cards
            await Task.Delay(55, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || _disposed) return;

            int activeModCount = 0;
            bool supportsNativeMods = false;
            string? detectedLoader = null;

            await Task.Run(async () =>
            {
                if (!string.IsNullOrWhiteSpace(game.InstallPath) && Directory.Exists(game.InstallPath))
                {
                    if (Directory.Exists(Path.Combine(game.InstallPath, "BepInEx")))
                        detectedLoader = "BepInEx";
                    else if (Directory.Exists(Path.Combine(game.InstallPath, "ue4ss")) ||
                             Directory.Exists(Path.Combine(game.InstallPath, "Binaries", "Win64", "ue4ss")))
                        detectedLoader = "UE4SS";
                }

                if (_modManagerRegistry != null)
                {
                    var mgr = _modManagerRegistry.GetManagerForInstance(game);
                    if (mgr != null)
                    {
                        if (!mgr.Id.Equals("generic", StringComparison.OrdinalIgnoreCase))
                            supportsNativeMods = true;

                        var mods = await mgr.GetInstalledModsAsync(game, ct).ConfigureAwait(false);
                        activeModCount = mods.Count(m => m.IsEnabled);
                    }
                }
            }, ct).ConfigureAwait(false);

            if (ct.IsCancellationRequested || _disposed) return;

            PostToUi(() =>
            {
                if (ct.IsCancellationRequested || _disposed || SelectedGame?.Id != game.Id) return;

                if (activeModCount > 0)
                {
                    HasActiveMods = true;
                    ActiveModsText = string.Format(L("String_BigPictureModsCountFormat", "{0} active"), activeModCount);
                }
                else if (!string.IsNullOrWhiteSpace(detectedLoader))
                {
                    HasActiveMods = true;
                    ActiveModsText = string.Format(L("String_BigPictureModsLoaderFormat", "{0} (0 mods)"), detectedLoader);
                }
                else if (supportsNativeMods)
                {
                    HasActiveMods = true;
                    ActiveModsText = L("String_BigPictureModsSupported", "Supported (0 active)");
                }
                else
                {
                    HasActiveMods = false;
                    ActiveModsText = string.Empty;
                }
            });
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    // ── Adaptive Morph Color Engine ────────────────────────────────────────────
    private void RefreshAdaptiveColorsForCurrentFocus()
    {
        string? url = ActiveFocusZone is "PopularNew" or "Catalog"
            ? SelectedCatalogItem?.HeroImageUrl ?? SelectedCatalogItem?.HeaderImageUrl
            : SelectedGame?.FeaturedImageUrl;
        uint appId = ActiveFocusZone is "PopularNew" or "Catalog"
            ? SelectedCatalogItem?.AppId ?? 0
            : SelectedGame?.AppId ?? 0;

        ActiveHeroArtworkUrl = url;
        var bluPrimary = AppearanceService.Applied.Primary.Base;

        if (string.IsNullOrWhiteSpace(url))
        {
            AdaptiveWashColor = Color.FromArgb(0x52, bluPrimary.R, bluPrimary.G, bluPrimary.B);
            AdaptiveAccentColor = bluPrimary;
            AdaptiveOnAccentColor = ColourMath.OnColor(bluPrimary);
            return;
        }

        _morphCts?.Cancel();
        _morphCts?.Dispose();
        var cts = new CancellationTokenSource();
        _morphCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(110, cts.Token).ConfigureAwait(false);
                var dominant = ImageCacheService.Instance.GetDominantDarkColor(url, appId);
                if (!dominant.HasValue)
                {
                    await ImageCacheService.Instance.LoadImageAsync(url, appId, null, cts.Token).ConfigureAwait(false);
                    if (cts.IsCancellationRequested || _disposed) return;
                    dominant = ImageCacheService.Instance.GetDominantDarkColor(url, appId);
                }

                Color accent = dominant.HasValue
                    ? DeriveContrastSafeAccent(dominant.Value, bluPrimary)
                    : bluPrimary;
                Color wash = Color.FromArgb(0x6E, accent.R, accent.G, accent.B);

                var onAccent = ColourMath.OnColor(accent);
                PostToUi(() =>
                {
                    if (cts.IsCancellationRequested || _disposed) return;
                    AdaptiveWashColor = wash;
                    AdaptiveAccentColor = accent;
                    AdaptiveOnAccentColor = onAccent;
                });
            }
            catch (OperationCanceledException) { }
            catch { }
        }, cts.Token);
    }

    public static Color DeriveContrastSafeAccent(Color dominantDark, Color fallbackAccent)
    {
        double r = Math.Clamp((dominantDark.R - 10) / 0.28 / 255.0, 0, 1);
        double g = Math.Clamp((dominantDark.G - 10) / 0.28 / 255.0, 0, 1);
        double b = Math.Clamp((dominantDark.B - 14) / 0.28 / 255.0, 0, 1);

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;

        if (d < 0.08)
            return fallbackAccent;

        double l = (max + min) / 2.0;
        double s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        s = Math.Clamp(Math.Max(s, 0.55), 0.45, 0.88);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h /= 6.0;

        Color candidate = HslToRgb(h, s, 0.58);
        for (double testL = 0.56; testL <= 0.84; testL += 0.03)
        {
            candidate = HslToRgb(h, s, testL);
            if (ColourMath.Contrast(candidate, ReferenceDarkSurface) >= 4.5 &&
                ColourMath.Contrast(ColourMath.OnColor(candidate), candidate) >= 4.5)
                break;
        }
        return candidate;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        double Channel(double t)
        {
            t = (t % 1 + 1) % 1;
            return t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }
        byte B(double v) => (byte)Math.Round(Math.Clamp(v * 255, 0, 255));
        return Color.FromRgb(B(Channel(h + 1.0 / 3)), B(Channel(h)), B(Channel(h - 1.0 / 3)));
    }

    // ── Unified Keyboard & Gamepad Navigation ──────────────────────────────────
    [RelayCommand]
    public void MoveLeft() => MoveLeftInternal(allowWrap: true);

    private void MoveLeftInternal(bool allowWrap)
    {
        if (ActiveOverlay == "VirtualKeyboard") { MoveOsk(0, -1); return; }
        if (ActiveOverlay == "ExploreFilterDrawer") { StepExploreFilterFocus(-1); return; }
        if (HasOverlay) return;

        switch (ActiveFocusZone)
        {
            case "Recent" when RecentGames.Count > 0:
                if (SelectedRecentIndex > 0) SelectedRecentIndex--;
                else if (allowWrap) SelectedRecentIndex = RecentGames.Count - 1;
                break;
            case "Installed" when InstalledGames.Count > 0:
                if (SelectedInstalledIndex > 0) SelectedInstalledIndex--;
                else if (allowWrap) SelectedInstalledIndex = InstalledGames.Count - 1;
                break;
            case "PopularNew" when PopularNewItems.Count > 0:
                if (SelectedPopularNewIndex > 0) SelectedPopularNewIndex--;
                else if (allowWrap) SelectedPopularNewIndex = PopularNewItems.Count - 1;
                break;
            case "Catalog" when CatalogItems.Count > 0:
                if (SelectedCatalogIndex > 0) SelectedCatalogIndex--;
                else if (allowWrap) SelectedCatalogIndex = CatalogItems.Count - 1;
                break;
        }
    }

    [RelayCommand]
    public void MoveRight() => MoveRightInternal(allowWrap: true);

    private void MoveRightInternal(bool allowWrap)
    {
        if (ActiveOverlay == "VirtualKeyboard") { MoveOsk(0, 1); return; }
        if (ActiveOverlay == "ExploreFilterDrawer") { StepExploreFilterFocus(1); return; }
        if (HasOverlay) return;

        switch (ActiveFocusZone)
        {
            case "Recent" when RecentGames.Count > 0:
                if (SelectedRecentIndex < RecentGames.Count - 1) SelectedRecentIndex++;
                else if (allowWrap) SelectedRecentIndex = 0;
                break;
            case "Installed" when InstalledGames.Count > 0:
                if (SelectedInstalledIndex < InstalledGames.Count - 1) SelectedInstalledIndex++;
                else if (allowWrap) SelectedInstalledIndex = 0;
                break;
            case "PopularNew" when PopularNewItems.Count > 0:
                if (SelectedPopularNewIndex < PopularNewItems.Count - 1) SelectedPopularNewIndex++;
                else if (allowWrap) SelectedPopularNewIndex = 0;
                break;
            case "Catalog" when CatalogItems.Count > 0:
                if (SelectedCatalogIndex < CatalogItems.Count - 1) SelectedCatalogIndex++;
                else if (allowWrap) SelectedCatalogIndex = 0;
                break;
        }
    }

    [RelayCommand]
    public void MoveUp()
    {
        switch (ActiveOverlay)
        {
            case "VirtualKeyboard": MoveOsk(-1, 0); return;
            case "InstanceDrawer":
                if (InstanceActions.Count > 0)
                    SetFocusedAction(InstanceActions, SelectedInstanceActionIndex > 0 ? SelectedInstanceActionIndex - 1 : InstanceActions.Count - 1, v => SelectedInstanceActionIndex = v);
                return;
            case "ExploreFilterDrawer":
                StepExploreFilterFocus(-1);
                return;
            case "CatalogSheet":
                if (CatalogSheetActions.Count > 0)
                    SetFocusedAction(CatalogSheetActions, SelectedCatalogSheetActionIndex > 0 ? SelectedCatalogSheetActionIndex - 1 : CatalogSheetActions.Count - 1, v => SelectedCatalogSheetActionIndex = v);
                return;
            case "PowerMenu":
                if (PowerMenuActions.Count > 0)
                    SetFocusedAction(PowerMenuActions, SelectedPowerMenuActionIndex > 0 ? SelectedPowerMenuActionIndex - 1 : PowerMenuActions.Count - 1, v => SelectedPowerMenuActionIndex = v);
                return;
        }

        if (ActiveFocusZone == "Catalog")
        {
            if (SelectedCatalogIndex >= CatalogGridColumns)
            {
                SelectedCatalogIndex -= CatalogGridColumns;
                return;
            }
            if (PopularNewItems.Count > 0) { SelectedPopularNewIndex = 0; return; }
            if (InstalledGames.Count > 0) { SelectedInstalledIndex = 0; OnScrollToSectionRequested?.Invoke("installed"); return; }
            if (RecentGames.Count > 0) { SelectedRecentIndex = 0; OnScrollToSectionRequested?.Invoke("recent"); return; }
        }
        else if (ActiveFocusZone == "PopularNew")
        {
            int cols = PopularNewCarouselColumns;
            if (SelectedPopularNewIndex >= cols)
            {
                SelectedPopularNewIndex -= cols;
                return;
            }
            if (InstalledGames.Count > 0) { SelectedInstalledIndex = 0; OnScrollToSectionRequested?.Invoke("installed"); return; }
            if (RecentGames.Count > 0) { SelectedRecentIndex = 0; OnScrollToSectionRequested?.Invoke("recent"); }
        }
        else if (ActiveFocusZone == "Installed")
        {
            if (SelectedInstalledIndex >= InstalledGridColumns)
            {
                SelectedInstalledIndex -= InstalledGridColumns;
                return;
            }
            if (RecentGames.Count > 0) { SelectedRecentIndex = 0; OnScrollToSectionRequested?.Invoke("recent"); }
        }
    }

    [RelayCommand]
    public void ScrollPopularCarouselLeft()
    {
        if (PopularNewItems.Count == 0) return;
        int cur = SelectedPopularNewIndex >= 0 ? SelectedPopularNewIndex : 0;
        int next = Math.Max(0, cur - 3);
        SelectedPopularNewIndex = next;
        OnScrollPopularCarouselRequested?.Invoke(next);
    }

    [RelayCommand]
    public void ScrollPopularCarouselRight()
    {
        if (PopularNewItems.Count == 0) return;
        int cur = SelectedPopularNewIndex >= 0 ? SelectedPopularNewIndex : 0;
        int next = Math.Min(PopularNewItems.Count - 1, cur + 3);
        SelectedPopularNewIndex = next;
        OnScrollPopularCarouselRequested?.Invoke(next);
    }

    [RelayCommand]
    public void MoveDown()
    {
        switch (ActiveOverlay)
        {
            case "VirtualKeyboard": MoveOsk(1, 0); return;
            case "InstanceDrawer":
                if (InstanceActions.Count > 0)
                    SetFocusedAction(InstanceActions, (SelectedInstanceActionIndex + 1) % InstanceActions.Count, v => SelectedInstanceActionIndex = v);
                return;
            case "ExploreFilterDrawer":
                StepExploreFilterFocus(1);
                return;
            case "CatalogSheet":
                if (CatalogSheetActions.Count > 0)
                    SetFocusedAction(CatalogSheetActions, (SelectedCatalogSheetActionIndex + 1) % CatalogSheetActions.Count, v => SelectedCatalogSheetActionIndex = v);
                return;
            case "PowerMenu":
                if (PowerMenuActions.Count > 0)
                    SetFocusedAction(PowerMenuActions, (SelectedPowerMenuActionIndex + 1) % PowerMenuActions.Count, v => SelectedPowerMenuActionIndex = v);
                return;
        }

        if (ActiveFocusZone == "Recent")
        {
            if (InstalledGames.Count > 0) { SelectedInstalledIndex = 0; OnScrollToSectionRequested?.Invoke("installed"); return; }
            if (PopularNewItems.Count > 0) { SelectedPopularNewIndex = 0; OnScrollToSectionRequested?.Invoke("explore"); return; }
            if (CatalogItems.Count > 0) { SelectedCatalogIndex = 0; OnScrollToSectionRequested?.Invoke("explore"); }
        }
        else if (ActiveFocusZone == "Installed")
        {
            int next = SelectedInstalledIndex + InstalledGridColumns;
            if (next < InstalledGames.Count) { SelectedInstalledIndex = next; return; }
            if (PopularNewItems.Count > 0) { SelectedPopularNewIndex = 0; OnScrollToSectionRequested?.Invoke("explore"); return; }
            if (CatalogItems.Count > 0) { SelectedCatalogIndex = 0; OnScrollToSectionRequested?.Invoke("explore"); }
        }
        else if (ActiveFocusZone == "PopularNew")
        {
            int cols = PopularNewCarouselColumns;
            int next = SelectedPopularNewIndex + cols;
            if (next < PopularNewItems.Count) { SelectedPopularNewIndex = next; return; }
            if (CatalogItems.Count > 0) { SelectedCatalogIndex = 0; }
        }
        else if (ActiveFocusZone == "Catalog")
        {
            int next = SelectedCatalogIndex + CatalogGridColumns;
            if (next < CatalogItems.Count) SelectedCatalogIndex = next;
        }
    }

    [RelayCommand]
    public void JumpToBlock(string section)
    {
        ActiveOverlay = "None";
        IsActivityDropdownOpen = false;
        ActiveScrollSection = section;
        if (section == "recent" && RecentGames.Count > 0)
        {
            ActiveFocusZone = "Recent";
            SelectedRecentIndex = Math.Max(0, SelectedRecentIndex);
        }
        else if (section == "installed" && InstalledGames.Count > 0)
        {
            ActiveFocusZone = "Installed";
            SelectedInstalledIndex = Math.Max(0, SelectedInstalledIndex);
        }
        else if (section == "explore")
        {
            if (PopularNewItems.Count > 0)
            {
                ActiveFocusZone = "PopularNew";
                SelectedPopularNewIndex = Math.Max(0, SelectedPopularNewIndex);
            }
            else if (CatalogItems.Count > 0)
            {
                ActiveFocusZone = "Catalog";
                SelectedCatalogIndex = Math.Max(0, SelectedCatalogIndex);
            }
            else
            {
                ActiveFocusZone = "Catalog";
            }
        }
        OnScrollToSectionRequested?.Invoke(section);
    }

    [RelayCommand]
    public void NextSection()
    {
        string next = ActiveScrollSection switch
        {
            "recent" => InstalledGames.Count > 0 ? "installed" : "explore",
            "installed" => "explore",
            _ => "recent"
        };
        JumpToBlock(next);
    }

    [RelayCommand]
    public void PreviousSection()
    {
        string prev = ActiveScrollSection switch
        {
            "explore" => InstalledGames.Count > 0 ? "installed" : "recent",
            "installed" => "recent",
            _ => "explore"
        };
        JumpToBlock(prev);
    }

    // Compatibility commands kept for existing unit tests
    [RelayCommand]
    public void ToggleSection()
    {
        ActiveSection = ActiveSection == "Library" ? "Downloads" : "Library";
    }

    [RelayCommand]
    public void SelectSection(string section)
    {
        ActiveSection = section;
        if (section == "Catalog" || section == "Explore") JumpToBlock("explore");
        else if (section == "Library") JumpToBlock("recent");
        else if (section == "Downloads") IsActivityDropdownOpen = true;
    }

    [RelayCommand]
    public void ToggleActivityDropdown()
    {
        IsActivityDropdownOpen = !IsActivityDropdownOpen;
    }

    // ── Primary Activation (A / Enter) ─────────────────────────────────────────
    [RelayCommand]
    public async Task ActivatePrimaryAsync()
    {
        switch (ActiveOverlay)
        {
            case "VirtualKeyboard":
                await ActivateFocusedOskKeyAsync().ConfigureAwait(true);
                return;
            case "InstanceDrawer":
                await ExecuteInstanceActionAsync(SelectedInstanceActionIndex).ConfigureAwait(true);
                return;
            case "ExploreFilterDrawer":
                if (SelectedExploreFilterIndex >= 0 && SelectedExploreFilterIndex < _exploreDrawerFlatItems.Count)
                    await ToggleExploreFilterItemAsync(_exploreDrawerFlatItems[SelectedExploreFilterIndex]).ConfigureAwait(true);
                return;
            case "CatalogSheet":
                await ExecuteCatalogSheetActionAsync(SelectedCatalogSheetActionIndex).ConfigureAwait(true);
                return;
            case "PowerMenu":
                if (SelectedPowerMenuActionIndex >= 0 && SelectedPowerMenuActionIndex < PowerMenuActions.Count)
                    ExecutePowerMenuAction(PowerMenuActions[SelectedPowerMenuActionIndex]);
                return;
        }

        if (ActiveFocusZone is "PopularNew" or "Catalog" && SelectedCatalogItem != null)
        {
            OpenCatalogSheet(SelectedCatalogItem);
            return;
        }

        await LaunchSelectedAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task LaunchSelectedAsync()
    {
        if (ActiveSection == "Downloads")
        {
            await PauseOrResumeSelectedDownloadAsync().ConfigureAwait(true);
            return;
        }

        if (SelectedGame == null || IsSelectedGameLaunching) return;

        if (_gameLauncher.IsRunning(SelectedGame.Id) || IsSelectedGameRunning)
        {
            IsSelectedGameLaunching = true;
            PlayFeedbackState = "Stopping";
            StatusMessage = string.Format(L("String_BigPictureStoppingFormat", "Stopping {0}..."), SelectedGame.Name);
            if (IsInstanceDrawerOpen) BuildInstanceActions();

            try
            {
                await _gameLauncher.KillAsync(SelectedGame.Id).ConfigureAwait(true);
                IsSelectedGameRunning = _gameLauncher.IsRunning(SelectedGame.Id);
                PlayFeedbackState = IsSelectedGameRunning ? "Running" : "Idle";
                StatusMessage = L("String_BigPictureStoppedMsg", "Game stopped");
            }
            finally
            {
                IsSelectedGameLaunching = false;
                RefreshSelectedInstanceDetails(SelectedGame);
                if (IsInstanceDrawerOpen) BuildInstanceActions();
            }
            return;
        }

        if (SelectedGame.Status == InstanceStatus.NotInstalled)
        {
            StatusMessage = string.Format(L("String_BigPictureStartingDownloadFormat", "Starting download for {0}…"), SelectedGame.Name);
            await _downloadQueueManager.StartDownloadAsync(SelectedGame).ConfigureAwait(true);
            return;
        }

        IsSelectedGameLaunching = true;
        PlayFeedbackState = "Launching";
        StatusMessage = string.Format(L("String_LaunchingGameFormat", "Launching {0}..."), SelectedGame.Name);
        SelectedGameStatusText = L("String_BigPictureStatusLaunching", "Launching...");
        OnPropertyChanged(nameof(ActiveFocusStatusText));
        if (IsInstanceDrawerOpen) BuildInstanceActions();

        try
        {
            var res = await _gameLauncher.LaunchAsync(SelectedGame, null, _cts.Token).ConfigureAwait(true);
            bool runningNow = _gameLauncher.IsRunning(SelectedGame.Id);
            IsSelectedGameRunning = runningNow;
            PlayFeedbackState = res.Success ? (runningNow ? "Running" : "Idle") : "Error";
            StatusMessage = res.Success
                ? string.Format(L("String_BigPictureRunningFormat", "Running: {0}"), SelectedGame.Name)
                : res.Message;
        }
        finally
        {
            IsSelectedGameLaunching = false;
            RefreshSelectedInstanceDetails(SelectedGame);
            if (IsInstanceDrawerOpen) BuildInstanceActions();
        }
    }

    [RelayCommand]
    public async Task CycleReFixProfileAsync()
    {
        if (_refixProfiles == null || SelectedGame == null || Profiles.Count == 0) return;

        var currentId = await _refixProfiles.GetActiveProfileForGameAsync(SelectedGame.Name, SelectedGame.ExecutablePath, _cts.Token).ConfigureAwait(true);
        int curIdx = -1;
        for (int i = 0; i < Profiles.Count; i++)
        {
            if (string.Equals(Profiles[i].Id, currentId, StringComparison.OrdinalIgnoreCase))
            {
                curIdx = i;
                break;
            }
        }
        var next = Profiles[(curIdx + 1) % Profiles.Count];
        await _refixProfiles.SetActiveProfileForGameAsync(SelectedGame.AppId, SelectedGame.Name, SelectedGame.ExecutablePath, next.Id, _cts.Token).ConfigureAwait(true);
        ActiveProfileBadgeText = next.Name;
        StatusMessage = string.Format(L("String_ReFixProfileSwitchedFormat", "Active profile for this game: {0}"), next.Name);

        if (IsInstanceDrawerOpen)
            BuildInstanceActions();
    }

    // ── Context Drawer (Instance on Library / Filters & Tags on Explore) ──────
    [RelayCommand]
    public void OpenContextDrawer()
    {
        if (ActiveFocusIsOwned && SelectedGame != null)
        {
            OpenInstanceDrawer();
            return;
        }
        OpenExploreFilterDrawer();
    }

    [RelayCommand]
    public void OpenExploreFilterDrawer()
    {
        BuildExploreFilterDrawerOptions();
        IsActivityDropdownOpen = false;
        ActiveOverlay = "ExploreFilterDrawer";
    }

    private void BuildExploreFilterDrawerOptions()
    {
        ExploreCategoryOptions.Clear();
        ExploreTagOptions.Clear();
        _exploreDrawerFlatItems.Clear();

        var categories = new (string Id, string Label, string SortBy, int? MaxPrice, int? MaxSize, bool Controller)[]
        {
            ("all", L("String_BigPicturePresetPopular", "Popular"), "reviewcount", null, null, false),
            ("toprated", L("String_BigPicturePresetTopRated", "Top Rated"), "reviews", null, null, false),
            ("new", L("String_BigPicturePresetNew", "New Releases"), "released", null, null, false),
            ("free", L("String_BigPicturePresetFree", "Free"), "reviewcount", 0, null, false),
            ("compact", L("String_BigPicturePresetCompact", "Under 5 GB"), "reviews", null, 5120, false),
            ("deck", L("String_BigPicturePresetController", "Controller & Deck"), "reviews", null, null, true)
        };

        foreach (var c in categories)
        {
            var item = new BigPictureExploreFilterItem(
                c.Id,
                c.Label,
                "Category",
                sortBy: c.SortBy,
                maxPriceCents: c.MaxPrice,
                maxSizeMb: c.MaxSize,
                controllerFriendly: c.Controller,
                isSelected: string.Equals(_selectedExploreCategoryId, c.Id, StringComparison.OrdinalIgnoreCase));
            ExploreCategoryOptions.Add(item);
            _exploreDrawerFlatItems.Add(item);
        }

        // Put user's personal frequented tags first, then curate from cached catalog or fallback tags
        var addedTagIds = new HashSet<int>();
        foreach (var preset in CatalogPresets)
        {
            if (preset.TagId.HasValue && addedTagIds.Add(preset.TagId.Value))
            {
                var tagItem = new BigPictureExploreFilterItem(
                    $"tag_{preset.TagId.Value}",
                    preset.Label,
                    "Tag",
                    tagId: preset.TagId.Value,
                    isSelected: _selectedExploreTagIds.Contains(preset.TagId.Value));
                ExploreTagOptions.Add(tagItem);
                _exploreDrawerFlatItems.Add(tagItem);
            }
        }

        if (_cachedTagCatalog != null)
        {
            foreach (var kv in _cachedTagCatalog.OrderBy(k => k.Value.Name))
            {
                if (ExploreTagOptions.Count >= 22) break;
                if (string.IsNullOrWhiteSpace(kv.Value.Name) || kv.Key is 4182) continue;
                if (addedTagIds.Add(kv.Key))
                {
                    var tagItem = new BigPictureExploreFilterItem(
                        $"tag_{kv.Key}",
                        kv.Value.Name,
                        "Tag",
                        tagId: kv.Key,
                        isSelected: _selectedExploreTagIds.Contains(kv.Key));
                    ExploreTagOptions.Add(tagItem);
                    _exploreDrawerFlatItems.Add(tagItem);
                }
            }
        }

        foreach (var kv in FallbackTagNames)
        {
            if (ExploreTagOptions.Count >= 22) break;
            if (kv.Key == 4182 || !addedTagIds.Add(kv.Key)) continue;
            var tagItem = new BigPictureExploreFilterItem(
                $"tag_{kv.Key}",
                kv.Value,
                "Tag",
                tagId: kv.Key,
                isSelected: _selectedExploreTagIds.Contains(kv.Key));
            ExploreTagOptions.Add(tagItem);
            _exploreDrawerFlatItems.Add(tagItem);
        }

        if (HasActiveExploreFilters)
        {
            _exploreDrawerFlatItems.Add(new BigPictureExploreFilterItem(
                "clear",
                L("String_BigPictureExploreClearFilters", "Clear All Filters"),
                "Clear"));
        }

        int focusIdx = _exploreDrawerFlatItems.Count > 0 ? Math.Clamp(SelectedExploreFilterIndex, 0, _exploreDrawerFlatItems.Count - 1) : 0;
        ApplyExploreFilterFocus(focusIdx);
    }

    private void StepExploreFilterFocus(int delta)
    {
        if (_exploreDrawerFlatItems.Count == 0) return;
        int next = SelectedExploreFilterIndex + delta;
        if (next < 0) next = _exploreDrawerFlatItems.Count - 1;
        else if (next >= _exploreDrawerFlatItems.Count) next = 0;
        ApplyExploreFilterFocus(next);
    }

    private void ApplyExploreFilterFocus(int index)
    {
        SelectedExploreFilterIndex = index;
        for (int i = 0; i < _exploreDrawerFlatItems.Count; i++)
            _exploreDrawerFlatItems[i].IsFocused = i == index;
    }

    [RelayCommand]
    public async Task ToggleExploreFilterItemAsync(BigPictureExploreFilterItem? item)
    {
        if (item == null) return;

        if (item.Kind == "Clear")
        {
            await ClearExploreFiltersAsync().ConfigureAwait(true);
            return;
        }

        SimilarSourceGame = null;
        if (item.Kind == "Category")
        {
            _selectedExploreCategoryId = item.Id;
            foreach (var c in ExploreCategoryOptions)
                c.IsSelected = c.Id == item.Id;
            for (int i = 0; i < CatalogPresets.Count; i++)
            {
                bool match = CatalogPresets[i].Id == item.Id;
                CatalogPresets[i].IsSelected = match;
                if (match) SelectedPresetIndex = i;
            }
            if (!CatalogPresets.Any(p => p.IsSelected) && CatalogPresets.Count > 0)
            {
                CatalogPresets[0].IsSelected = true;
                SelectedPresetIndex = 0;
            }
        }
        else if (item.Kind == "Tag" && item.TagId.HasValue)
        {
            if (!_selectedExploreTagIds.Remove(item.TagId.Value))
                _selectedExploreTagIds.Add(item.TagId.Value);

            item.IsSelected = _selectedExploreTagIds.Contains(item.TagId.Value);
        }

        NotifyExploreFilterState();
        RebuildNavigationHints();
        await LoadExploreFeedAsync(reset: true).ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task ClearExploreFiltersAsync()
    {
        _selectedExploreCategoryId = "all";
        _selectedExploreTagIds.Clear();
        SimilarSourceGame = null;
        for (int i = 0; i < CatalogPresets.Count; i++)
        {
            bool match = i == 0;
            CatalogPresets[i].IsSelected = match;
            if (match) SelectedPresetIndex = 0;
        }
        NotifyExploreFilterState();
        BuildExploreFilterDrawerOptions();
        RebuildNavigationHints();
        await LoadExploreFeedAsync(reset: true).ConfigureAwait(true);
    }

    // ── Simplified Instance Drawer / Modal / Sheet ─────────────────────────────
    [RelayCommand]
    public void OpenInstanceDrawer()
    {
        if (SelectedGame == null) return;
        RefreshSelectedInstanceDetails(SelectedGame);
        BuildInstanceActions();
        SelectedInstanceActionIndex = 0;
        IsActivityDropdownOpen = false;
        ActiveOverlay = "InstanceDrawer";
    }

    private void BuildInstanceActions()
    {
        InstanceActions.Clear();
        if (SelectedGame == null) return;

        string playTone = IsSelectedGameRunning
            ? "Danger"
            : (IsSelectedGameLaunching ? "Warning" : "Success");

        InstanceActions.Add(new("play",
            SelectedGamePlayActionLabel,
            SelectedGameStatusText,
            SelectedGamePlayIconKey,
            isPrimary: true,
            isDanger: IsSelectedGameRunning,
            tone: playTone));

        if (SelectedGame.AppId > 0)
        {
            InstanceActions.Add(new("similar",
                L("String_BigPictureFindSimilar", "Find Similar"),
                null,
                "IconSimilar",
                tone: "Info"));
        }

        if (_refixProfiles != null && Profiles.Count > 0)
        {
            InstanceActions.Add(new("profile",
                L("String_BigPictureDrawerSwitchProfile", "Switch ReFix Profile"),
                string.IsNullOrWhiteSpace(ActiveProfileBadgeText) ? L("String_UiDefault", "Default") : ActiveProfileBadgeText,
                "IconRefresh",
                tone: "Accent"));
        }

        if (SelectedGame.HasUpdateAvailable)
        {
            InstanceActions.Add(new("update",
                L("String_BigPictureDrawerUpdateGame", "Update Game"),
                SelectedGame.UpdateDescription ?? L("String_BigPictureStatusUpdate", "Update Available"),
                "IconDownload",
                tone: "Warning"));
        }

        if (!string.IsNullOrWhiteSpace(SelectedGame.InstallPath) && Directory.Exists(SelectedGame.InstallPath))
        {
            InstanceActions.Add(new("folder",
                L("String_BigPictureDrawerOpenFolder", "Open Install Folder"),
                null,
                "IconFolder",
                tone: "Default"));
        }

        if (OnOpenDesktopInstanceRequested != null)
        {
            InstanceActions.Add(new("desktop",
                L("String_BigPictureDrawerFullView", "Open Full Instance View"),
                null,
                "IconSettings",
                tone: "Default"));
        }

        SetFocusedAction(InstanceActions, Math.Clamp(SelectedInstanceActionIndex, 0, Math.Max(0, InstanceActions.Count - 1)), v => SelectedInstanceActionIndex = v);
    }

    [RelayCommand]
    public async Task ExecuteInstanceActionByIdAsync(string actionId)
    {
        int idx = -1;
        for (int i = 0; i < InstanceActions.Count; i++)
        {
            if (InstanceActions[i].Id == actionId) { idx = i; break; }
        }
        if (idx >= 0) await ExecuteInstanceActionAsync(idx).ConfigureAwait(true);
    }

    public async Task ExecuteInstanceActionAsync(int index)
    {
        if (index < 0 || index >= InstanceActions.Count || SelectedGame == null) return;
        var action = InstanceActions[index];
        switch (action.Id)
        {
            case "play":
                ActiveOverlay = "None";
                await LaunchSelectedAsync().ConfigureAwait(true);
                break;
            case "similar":
                await FindSimilarToGameAsync(SelectedGame).ConfigureAwait(true);
                break;
            case "profile":
                await CycleReFixProfileAsync().ConfigureAwait(true);
                break;
            case "update":
                ActiveOverlay = "None";
                StatusMessage = string.Format(L("String_BigPictureStartingDownloadFormat", "Starting download for {0}…"), SelectedGame.Name);
                await _downloadQueueManager.StartDownloadAsync(SelectedGame).ConfigureAwait(true);
                break;
            case "folder":
                try
                {
                    if (!string.IsNullOrWhiteSpace(SelectedGame.InstallPath) && Directory.Exists(SelectedGame.InstallPath))
                    {
                        Process.Start(new ProcessStartInfo { FileName = SelectedGame.InstallPath, UseShellExecute = true });
                    }
                }
                catch { }
                break;
            case "desktop":
                var target = SelectedGame;
                ActiveOverlay = "None";
                OnOpenDesktopInstanceRequested?.Invoke(target);
                break;
        }
    }

    // ── Catalog Install Sheet ──────────────────────────────────────────────────
    [RelayCommand]
    public void OpenCatalogSheet(BigPictureCatalogItem? item)
    {
        if (item == null) return;
        SelectedCatalogItem = item;
        BuildCatalogSheetActions(item);
        SelectedCatalogSheetActionIndex = 0;
        IsActivityDropdownOpen = false;
        ActiveOverlay = "CatalogSheet";
    }

    private void BuildCatalogSheetActions(BigPictureCatalogItem item)
    {
        CatalogSheetActions.Clear();
        if (item.IsInLibrary)
        {
            CatalogSheetActions.Add(new("play_existing",
                L("String_BigPicturePlayBtn", "Play"),
                L("String_BigPictureInLibraryBadge", "In Library"),
                "IconPlay",
                isPrimary: true));
            CatalogSheetActions.Add(new("view_in_library",
                L("String_BigPictureSheetGoToLibrary", "View in Library"),
                null,
                "IconGamepad"));
        }
        else
        {
            CatalogSheetActions.Add(new("install_now",
                L("String_BigPictureInstallNowBtn", "Install Now"),
                item.HasSize ? item.FormattedSize : L("String_BigPictureInstallNowDesc", "Configure depots and start download"),
                "IconDownload",
                isPrimary: true));
            CatalogSheetActions.Add(new("add_only",
                L("String_BigPictureAddToLibraryBtn", "Add to Library Only"),
                L("String_BigPictureAddToLibraryDesc", "Configure instance without downloading yet"),
                "IconPlus"));
        }

        SetFocusedAction(CatalogSheetActions, 0, v => SelectedCatalogSheetActionIndex = v);
    }

    [RelayCommand]
    public async Task ExecuteCatalogSheetActionByIdAsync(string actionId)
    {
        int idx = -1;
        for (int i = 0; i < CatalogSheetActions.Count; i++)
        {
            if (CatalogSheetActions[i].Id == actionId) { idx = i; break; }
        }
        if (idx >= 0) await ExecuteCatalogSheetActionAsync(idx).ConfigureAwait(true);
    }

    public async Task ExecuteCatalogSheetActionAsync(int index)
    {
        if (index < 0 || index >= CatalogSheetActions.Count || SelectedCatalogItem == null) return;
        var item = SelectedCatalogItem;
        var action = CatalogSheetActions[index];

        switch (action.Id)
        {
            case "play_existing":
                var existing = _allGames.FirstOrDefault(g => g.AppId == item.AppId);
                ActiveOverlay = "None";
                if (existing != null)
                {
                    SelectedGame = existing;
                    await LaunchSelectedAsync().ConfigureAwait(true);
                }
                break;

            case "view_in_library":
                var match = _allGames.FirstOrDefault(g => g.AppId == item.AppId);
                ActiveOverlay = "None";
                if (match != null)
                {
                    SelectedGame = match;
                    SyncZoneIndicesFromSelectedGame();
                    OnScrollToSectionRequested?.Invoke(ActiveFocusZone == "Recent" ? "recent" : "installed");
                }
                break;

            case "install_now":
                item.IsQueued = true;
                ActiveOverlay = "None";
                StatusMessage = string.Format(L("String_BigPicturePreparingInstallFormat", "Preparing install for {0}…"), item.Name);
                if (_browseViewModel != null)
                {
                    await _browseViewModel.DirectInstallCatalogItemAsync(item.Source, directInstall: true).ConfigureAwait(true);
                }
                break;

            case "add_only":
                ActiveOverlay = "None";
                StatusMessage = string.Format(L("String_BigPictureAddingFormat", "Adding {0} to library…"), item.Name);
                if (_browseViewModel != null)
                {
                    await _browseViewModel.DirectInstallCatalogItemAsync(item.Source, directInstall: false).ConfigureAwait(true);
                }
                break;
        }
    }

    // ── Built-In Gamepad On-Screen Keyboard (OSK) ──────────────────────────────
    private void BuildOnScreenKeyboard()
    {
        OskKeys.Clear();
        string[][] rows =
        [
            ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"],
            ["Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P"],
            ["A", "S", "D", "F", "G", "H", "J", "K", "L", "⌫"],
            ["Z", "X", "C", "V", "B", "N", "M", "Space", "Clear", "Search"]
        ];

        for (int r = 0; r < rows.Length; r++)
        {
            for (int c = 0; c < rows[r].Length; c++)
            {
                string label = rows[r][c];
                string action = label switch
                {
                    "⌫" => "backspace",
                    "Space" => "space",
                    "Clear" => "clear",
                    "Search" => "search",
                    _ => "char"
                };
                string displayLabel = label switch
                {
                    "Space" => L("String_BigPictureOskSpace", "Space"),
                    "Clear" => L("String_BigPictureOskClear", "Clear"),
                    "Search" => L("String_BigPictureOskSearch", "Search"),
                    _ => label
                };
                OskKeys.Add(new BigPictureOskKey(r, c, displayLabel, action, action == "char" ? label : string.Empty));
            }
        }
        UpdateOskFocus(0, 0);
    }

    [RelayCommand]
    public void OpenVirtualKeyboard()
    {
        IsActivityDropdownOpen = false;
        OskBuffer = CatalogSearchTerm;
        UpdateOskFocus(1, 0);
        ActiveOverlay = "VirtualKeyboard";
        OnScrollToSectionRequested?.Invoke("explore");
    }

    public void MoveOsk(int dRow, int dCol)
    {
        int newRow = (OskRow + dRow + 4) % 4;
        int newCol = (OskCol + dCol + 10) % 10;
        UpdateOskFocus(newRow, newCol);
    }

    private void UpdateOskFocus(int row, int col)
    {
        OskRow = row;
        OskCol = col;
        foreach (var k in OskKeys) k.IsFocused = k.Row == row && k.Col == col;
    }

    [RelayCommand]
    public async Task ActivateOskKeyAsync(BigPictureOskKey? key)
    {
        if (key == null) return;
        UpdateOskFocus(key.Row, key.Col);
        await ApplyOskKeyAsync(key).ConfigureAwait(true);
    }

    private async Task ActivateFocusedOskKeyAsync()
    {
        var focused = OskKeys.FirstOrDefault(k => k.Row == OskRow && k.Col == OskCol);
        if (focused != null)
            await ApplyOskKeyAsync(focused).ConfigureAwait(true);
    }

    private async Task ApplyOskKeyAsync(BigPictureOskKey key)
    {
        switch (key.Action)
        {
            case "char":
                OskBuffer += key.Value.ToLowerInvariant();
                break;
            case "space":
                if (OskBuffer.Length > 0 && !OskBuffer.EndsWith(' '))
                    OskBuffer += " ";
                break;
            case "backspace":
                OskBackspace();
                break;
            case "clear":
                OskBuffer = string.Empty;
                break;
            case "search":
                await SubmitOskSearchAsync().ConfigureAwait(true);
                break;
        }
    }

    public void TypeCharacterFromPhysicalKeyboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (ActiveOverlay == "VirtualKeyboard")
        {
            OskBuffer += text;
        }
        else if (ActiveOverlay == "None")
        {
            OskBuffer = CatalogSearchTerm + text;
            ActiveOverlay = "VirtualKeyboard";
        }
    }

    public void OskBackspace()
    {
        if (OskBuffer.Length > 0)
            OskBuffer = OskBuffer[..^1];
    }

    [RelayCommand]
    public async Task SubmitOskSearchAsync()
    {
        CatalogSearchTerm = OskBuffer.Trim();
        OnPropertyChanged(nameof(HasCatalogSearchTerm));
        ActiveOverlay = "None";
        await LoadExploreFeedAsync(reset: true).ConfigureAwait(true);
        OnScrollToSectionRequested?.Invoke("explore");
    }

    // ── Circular Activity Rings, Downloads & Background Tasks ──────────────────
    [RelayCommand]
    public async Task PauseOrResumeDownloadAsync(DownloadJobItem? job)
    {
        if (job == null) return;
        if (job.CanPause) await _downloadQueueManager.PauseAsync(job.Instance.Id).ConfigureAwait(true);
        else if (job.CanResume) await _downloadQueueManager.ResumeAsync(job.Instance.Id).ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task CancelDownloadAsync(DownloadJobItem? job)
    {
        if (job == null || !job.CanCancel) return;
        await _downloadQueueManager.CancelAsync(job.Instance.Id).ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task PauseOrResumeSelectedDownloadAsync()
    {
        if (Downloads.Count == 0) return;
        int idx = Math.Clamp(SelectedDownloadIndex, 0, Downloads.Count - 1);
        await PauseOrResumeDownloadAsync(Downloads[idx]).ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task CancelSelectedDownloadAsync()
    {
        if (Downloads.Count == 0) return;
        int idx = Math.Clamp(SelectedDownloadIndex, 0, Downloads.Count - 1);
        await CancelDownloadAsync(Downloads[idx]).ConfigureAwait(true);
    }

    [RelayCommand]
    public void CancelTaskItem(BackgroundTaskItem? task)
    {
        if (_backgroundTasks != null && task != null && task.IsActive && task.CanCancel)
            _backgroundTasks.CancelTask(task.Id);
    }

    [RelayCommand]
    public void ClearCompletedTasks() => _backgroundTasks?.ClearCompleted();

    private void OnDownloadsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        PostToUi(() =>
        {
            HookDownloadItems();
            OnPropertyChanged(nameof(HasAnyDownloads));
            RefreshCompactStatus();
        });
    }

    private void HookDownloadItems()
    {
        foreach (var item in _trackedDownloads)
            item.PropertyChanged -= OnDownloadItemPropertyChanged;
        _trackedDownloads.Clear();

        foreach (var item in Downloads)
        {
            item.PropertyChanged += OnDownloadItemPropertyChanged;
            _trackedDownloads.Add(item);
        }
    }

    private void OnDownloadItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadJobItem.Percentage) or nameof(DownloadJobItem.SpeedBytesPerSec) or nameof(DownloadJobItem.JobStatus) or nameof(DownloadJobItem.StatusMessage))
        {
            PostToUi(RefreshCompactStatus);
        }
    }

    private void OnBackgroundTasksChanged(object? sender, EventArgs e) => PostToUi(SyncBackgroundTasks);

    private void SyncBackgroundTasks()
    {
        if (_disposed || _backgroundTasks == null) return;

        foreach (var t in _trackedTasks)
            t.PropertyChanged -= OnTaskItemPropertyChanged;
        _trackedTasks.Clear();
        BackgroundTasks.Clear();

        foreach (var t in _backgroundTasks.Tasks)
        {
            BackgroundTasks.Add(t);
            t.PropertyChanged += OnTaskItemPropertyChanged;
            _trackedTasks.Add(t);
        }

        OnPropertyChanged(nameof(HasAnyBackgroundTasks));
        RefreshCompactStatus();
    }

    private void OnTaskItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BackgroundTaskItem.ProgressPercentage) or nameof(BackgroundTaskItem.Status) or nameof(BackgroundTaskItem.CurrentStepMessage))
        {
            PostToUi(RefreshCompactStatus);
        }
    }

    private void RefreshCompactStatus()
    {
        var activeDls = Downloads.Where(d => d.IsActive).ToList();
        ActiveDownloadCount = activeDls.Count;
        HasActiveDownload = activeDls.Count > 0;
        var primaryDl = activeDls.FirstOrDefault() ?? Downloads.FirstOrDefault(d => d.IsPaused);
        if (primaryDl != null)
        {
            CompactDownloadTitle = primaryDl.Instance?.Name ?? L("String_BigPictureTabDownloads", "Downloads");
            CompactDownloadProgress = Math.Clamp(primaryDl.Percentage, 0, 100);
            CompactDownloadPercentText = $"{CompactDownloadProgress:F0}%";
            CompactDownloadSpeedText = primaryDl.IsPaused ? L("String_Paused", "Paused") : primaryDl.FormattedSpeed;
        }
        else
        {
            CompactDownloadTitle = string.Empty;
            CompactDownloadProgress = 0;
            CompactDownloadPercentText = "0%";
            CompactDownloadSpeedText = string.Empty;
        }

        var activeTasks = BackgroundTasks.Where(t => t.IsActive).ToList();
        ActiveBackgroundTaskCount = activeTasks.Count;
        HasActiveBackgroundTask = activeTasks.Count > 0;
        var primaryTask = activeTasks.FirstOrDefault();
        if (primaryTask != null)
        {
            CompactTaskTitle = primaryTask.InstanceName ?? primaryTask.Title;
            CompactTaskProgress = Math.Clamp(primaryTask.ProgressPercentage, 0, 100);
            CompactTaskStep = string.IsNullOrWhiteSpace(primaryTask.CurrentStepMessage)
                ? $"{CompactTaskProgress:F0}%"
                : primaryTask.CurrentStepMessage;
        }
        else
        {
            CompactTaskTitle = string.Empty;
            CompactTaskProgress = 0;
            CompactTaskStep = string.Empty;
        }

        ActiveActivityCount = ActiveDownloadCount + ActiveBackgroundTaskCount;
        HasAnyActivity = ActiveActivityCount > 0 || HasAnyDownloads || HasAnyBackgroundTasks;

        int sources = (HasActiveDownload ? 1 : 0) + (HasActiveBackgroundTask ? 1 : 0);
        CombinedActivityProgress = sources > 0
            ? ((HasActiveDownload ? CompactDownloadProgress : 0) + (HasActiveBackgroundTask ? CompactTaskProgress : 0)) / sources
            : 0;
    }

    // ── Overlay & Exit Navigation ──────────────────────────────────────────────
    [RelayCommand]
    public void CloseOverlay()
    {
        IsShutdownConfirmOpen = false;
        IsShutdownHoldActive = false;
        ShutdownHoldProgress = 0;
        ActiveOverlay = "None";
        IsActivityDropdownOpen = false;
    }

    [RelayCommand]
    public void BackOrExit()
    {
        if (IsActivityDropdownOpen) { IsActivityDropdownOpen = false; return; }
        if (ActiveOverlay == "PowerMenu")
        {
            if (IsShutdownConfirmOpen)
            {
                CancelShutdownConfirm();
                return;
            }
            ActiveOverlay = "None";
            return;
        }
        if (ActiveOverlay != "None") { ActiveOverlay = "None"; return; }
        OpenPowerMenu();
    }

    [RelayCommand]
    public void OpenPowerMenu()
    {
        IsActivityDropdownOpen = false;
        IsShutdownConfirmOpen = false;
        IsShutdownHoldActive = false;
        ShutdownHoldProgress = 0;
        RebuildPowerMenuActions(focusIndex: 0);
        ActiveOverlay = "PowerMenu";
    }

    [RelayCommand]
    public void CancelShutdownConfirm()
    {
        IsShutdownHoldActive = false;
        ShutdownHoldProgress = 0;
        IsShutdownConfirmOpen = false;
        RebuildNavigationHints();
        RebuildPowerMenuActions(focusIndex: PowerMenuActions.Count > 0 ? PowerMenuActions.Count - 1 : 0);
    }

    public void SetShutdownHoldActive(bool active)
    {
        bool next = active && IsPowerMenuOpen && IsShutdownConfirmOpen;
        if (IsShutdownHoldActive == next) return;
        IsShutdownHoldActive = next;
    }

    public bool StepShutdownHold(double deltaMs)
    {
        if (_disposed || !IsPowerMenuOpen || !IsShutdownConfirmOpen)
        {
            IsShutdownHoldActive = false;
            if (ShutdownHoldProgress > 0) ShutdownHoldProgress = 0;
            return false;
        }

        double clampedDelta = Math.Clamp(deltaMs, 0.0, 2000.0);
        if (IsShutdownHoldActive)
        {
            double next = Math.Min(100.0, ShutdownHoldProgress + (clampedDelta / 1500.0) * 100.0);
            ShutdownHoldProgress = next;
            if (next >= 100.0)
            {
                CloseOverlay();
                OnShutdownPcRequested?.Invoke();
                return true;
            }
        }
        else if (ShutdownHoldProgress > 0.0)
        {
            ShutdownHoldProgress = Math.Max(0.0, ShutdownHoldProgress - (clampedDelta / 350.0) * 100.0);
        }

        return false;
    }

    [RelayCommand]
    public void ExecutePowerMenuAction(BigPictureActionItem? item)
    {
        if (item == null) return;
        ExecutePowerMenuActionById(item.Id);
    }

    [RelayCommand]
    public void ExecutePowerMenuActionById(string? id)
    {
        switch (id)
        {
            case "back":
                CloseOverlay();
                break;
            case "settings":
                CloseOverlay();
                OnOpenDesktopSettingsRequested?.Invoke();
                break;
            case "exit":
                CloseOverlay();
                ExitBigPicture();
                break;
            case "shutdown":
                IsShutdownHoldActive = false;
                ShutdownHoldProgress = 0;
                IsShutdownConfirmOpen = true;
                OnPropertyChanged(nameof(ShutdownHoldButtonPrompt));
                RebuildNavigationHints();
                break;
        }
    }

    private void RebuildPowerMenuActions(int focusIndex)
    {
        PowerMenuActions.Clear();
        PowerMenuActions.Add(new("back",
            L("String_BigPicturePowerBack", "Return to Big Picture"),
            L("String_BigPicturePowerBackDesc", "Continue browsing your library"),
            "IconArrowLeft",
            isPrimary: true,
            tone: "Accent"));
        PowerMenuActions.Add(new("settings",
            L("String_BigPicturePowerSettings", "Settings"),
            L("String_BigPicturePowerSettingsDesc", "Open BlueStar desktop settings"),
            "IconSettings",
            tone: "Info"));
        PowerMenuActions.Add(new("exit",
            L("String_BigPicturePowerExit", "Exit Big Picture"),
            L("String_BigPicturePowerExitDesc", "Return to BlueStar desktop mode"),
            "IconExit",
            tone: "Warning"));
        PowerMenuActions.Add(new("shutdown",
            L("String_BigPicturePowerShutdown", "Shut Down PC"),
            L("String_BigPicturePowerShutdownDesc", "Close apps and power off this computer"),
            "IconPower",
            isDanger: true,
            tone: "Danger"));

        int clamped = PowerMenuActions.Count > 0 ? Math.Clamp(focusIndex, 0, PowerMenuActions.Count - 1) : 0;
        SetFocusedAction(PowerMenuActions, clamped, v => SelectedPowerMenuActionIndex = v);
    }

    [RelayCommand]
    public void ExitBigPicture() => OnExitRequested?.Invoke();

    // ── Controller & Event Plumbing ────────────────────────────────────────────
    private void OnGamepadButtonPressed(object? sender, GamepadButtonEventArgs e)
    {
        if (_disposed || !IsWindowActive) return;

        bool isRepeatNav = e.IsRepeat && e.Button is GamepadButton.DPadUp or GamepadButton.DPadDown or GamepadButton.DPadLeft or GamepadButton.DPadRight;
        if (isRepeatNav && _uiContext != null && !ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            if (Interlocked.CompareExchange(ref _pendingRepeatNav, 1, 0) != 0)
                return;
        }
        else
        {
            isRepeatNav = false;
        }

        PostToUi(() =>
        {
            if (isRepeatNav)
                Interlocked.Exchange(ref _pendingRepeatNav, 0);

            if (_disposed || !IsWindowActive) return;
            IsControllerConnected = true;
            if (!IsGamepadMode) IsGamepadMode = true;

            if (ActiveOverlay == "VirtualKeyboard")
            {
                switch (e.Button)
                {
                    case GamepadButton.DPadUp: MoveOsk(-1, 0); break;
                    case GamepadButton.DPadDown: MoveOsk(1, 0); break;
                    case GamepadButton.DPadLeft: MoveOsk(0, -1); break;
                    case GamepadButton.DPadRight: MoveOsk(0, 1); break;
                    case GamepadButton.A: _ = ActivateFocusedOskKeyAsync(); break;
                    case GamepadButton.X: OskBackspace(); break;
                    case GamepadButton.Y:
                        if (OskBuffer.Length > 0 && !OskBuffer.EndsWith(' ')) OskBuffer += " ";
                        break;
                    case GamepadButton.Start: _ = SubmitOskSearchAsync(); break;
                    case GamepadButton.B: ActiveOverlay = "None"; break;
                }
                return;
            }

            if (ActiveOverlay == "PowerMenu" && IsShutdownConfirmOpen)
            {
                switch (e.Button)
                {
                    case GamepadButton.A: SetShutdownHoldActive(true); break;
                    case GamepadButton.B: CancelShutdownConfirm(); break;
                    case GamepadButton.Start: CloseOverlay(); break;
                }
                return;
            }

            switch (e.Button)
            {
                case GamepadButton.DPadUp: MoveUp(); break;
                case GamepadButton.DPadDown: MoveDown(); break;
                case GamepadButton.DPadLeft: MoveLeftInternal(allowWrap: !e.IsRepeat); break;
                case GamepadButton.DPadRight: MoveRightInternal(allowWrap: !e.IsRepeat); break;
                case GamepadButton.LeftShoulder: PreviousSection(); break;
                case GamepadButton.RightShoulder: NextSection(); break;
                case GamepadButton.A: _ = ActivatePrimaryAsync(); break;
                case GamepadButton.B: BackOrExit(); break;
                case GamepadButton.X:
                    if (!HasOverlay) OpenContextDrawer();
                    break;
                case GamepadButton.Y:
                    if (!HasOverlay) OpenVirtualKeyboard();
                    break;
                case GamepadButton.Back:
                    ToggleActivityDropdown();
                    break;
                case GamepadButton.Start:
                    if (ActiveOverlay == "PowerMenu") CloseOverlay();
                    else if (!HasOverlay) OpenPowerMenu();
                    break;
            }
        });
    }

    private void OnGamepadButtonReleased(object? sender, GamepadButtonEventArgs e)
    {
        if (e.Button != GamepadButton.A) return;
        PostToUi(() =>
        {
            if (!_disposed && IsShutdownHoldActive)
                SetShutdownHoldActive(false);
        });
    }

    private void OnGameRunningStateChanged(object? sender, (Guid InstanceId, bool IsRunning) e)
    {
        PostToUi(() =>
        {
            if (_disposed || SelectedGame?.Id != e.InstanceId) return;
            IsSelectedGameLaunching = false;
            IsSelectedGameRunning = e.IsRunning;
            PlayFeedbackState = e.IsRunning ? "Running" : "Idle";
            RefreshSelectedInstanceDetails(SelectedGame);
            if (IsInstanceDrawerOpen) BuildInstanceActions();
        });
    }

    private async Task RefreshActiveProfileBadgeAsync()
    {
        if (_refixProfiles == null || SelectedGame == null)
        {
            ActiveProfileBadgeText = string.Empty;
            return;
        }

        try
        {
            var id = await _refixProfiles.GetActiveProfileForGameAsync(SelectedGame.Name, SelectedGame.ExecutablePath, _cts.Token).ConfigureAwait(true);
            var matched = Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            ActiveProfileBadgeText = matched?.Name ?? string.Empty;
        }
        catch { }
    }

    private void OnInstancesChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
            _ = ReloadLibraryAsync();
    }

    private void OnAppearanceAppliedChanged(object? sender, EventArgs e)
    {
        PostToUi(() =>
        {
            OnPropertyChanged(nameof(Backdrop));
            OnPropertyChanged(nameof(BackdropAnimated));
            RefreshAdaptiveColorsForCurrentFocus();
        });
    }

    private void OnPageLayoutStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(PageLayoutState.BigPicture))
        {
            PostToUi(() => ActiveLayoutId = PageLayoutState.Current.BigPicture);
        }
    }

    private static void SetFocusedAction(ObservableCollection<BigPictureActionItem> items, int focusedIndex, Action<int> setIdx)
    {
        setIdx(focusedIndex);
        for (int i = 0; i < items.Count; i++)
            items[i].IsFocused = i == focusedIndex;
    }

    private string L(string key, string fallback) => _localizationService?.GetString(key, fallback) ?? fallback;

    private static string FormatPlayTime(TimeSpan ts)
    {
        if (ts.TotalMinutes < 1) return "0m";
        if (ts.TotalHours < 1) return $"{(int)ts.TotalMinutes}m";
        return $"{ts.TotalHours:F1}h";
    }

    private void PostToUi(Action action)
    {
        if (_disposed) return;
        if (_uiContext != null)
        {
            if (ReferenceEquals(SynchronizationContext.Current, _uiContext))
                action();
            else
                _uiContext.Post(_ => { if (!_disposed) action(); }, null);
            return;
        }

        action();
    }

    private Task PostToUiAsync(Action action)
    {
        if (_disposed) return Task.CompletedTask;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        PostToUi(() =>
        {
            try
            {
                if (!_disposed) action();
                tcs.TrySetResult(true);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _downloadQueueManager.Queue.CollectionChanged -= OnDownloadsCollectionChanged;
        foreach (var item in _trackedDownloads)
            item.PropertyChanged -= OnDownloadItemPropertyChanged;
        _trackedDownloads.Clear();

        if (_backgroundTasks != null)
            _backgroundTasks.TasksChanged -= OnBackgroundTasksChanged;
        foreach (var t in _trackedTasks)
            t.PropertyChanged -= OnTaskItemPropertyChanged;
        _trackedTasks.Clear();

        _instanceManager.InstancesChanged -= OnInstancesChanged;
        _gameLauncher.RunningStateChanged -= OnGameRunningStateChanged;
        AppearanceService.AppliedChanged -= OnAppearanceAppliedChanged;
        PageLayoutState.Current.PropertyChanged -= OnPageLayoutStateChanged;

        if (_gamepad != null)
        {
            _gamepad.ButtonPressed -= OnGamepadButtonPressed;
            _gamepad.ButtonReleased -= OnGamepadButtonReleased;
            _gamepad.InputActivityDetected -= OnGamepadInputActivity;
            _gamepad.ConnectionChanged -= OnGamepadConnectionChanged;
            _gamepad.ControllerTypeChanged -= OnGamepadControllerTypeChanged;
        }

        _morphCts?.Cancel();
        _morphCts?.Dispose();
        _catalogCts?.Cancel();
        _catalogCts?.Dispose();
        _detailsCts?.Cancel();
        _detailsCts?.Dispose();
        _cts.Cancel();
        _cts.Dispose();
    }
}
