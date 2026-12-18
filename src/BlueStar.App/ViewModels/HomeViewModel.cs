using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using BlueStar.Infrastructure.Instance;
using BlueStar.Infrastructure.Platforms;
using BlueStar.Infrastructure.Steam;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace BlueStar.App.ViewModels;

/// <summary>
/// Unified ViewModel for the Home Dashboard Hub (recent/active instances, direct catalog discovery & search, 1-click instance creation, active downloads, stats).
/// </summary>
public partial class HomeViewModel : ObservableObject, ISharedViewModel, IDisposable
{
    private readonly IInstanceManager _instanceManager;
    private readonly DownloadQueueManager _downloadQueueManager;
    private readonly IGameLauncher _gameLauncher;
    private readonly IDepotBoxApiClient _apiClient;
    private readonly IDepotBoxArchiveParser _archiveParser;
    private readonly IEngineDetector _engineDetector;
    private readonly ICommunityStatsService? _statsService;
    private readonly IMetadataProvider? _metadataProvider;
    private readonly INotificationService? _notificationService;
    private readonly BlueStar.Infrastructure.Storage.AppSettingsService? _settingsService;
    private readonly IBackgroundTaskService? _backgroundTaskService;
    private readonly ISteamCatalogSearchService? _catalogSearch;
    private readonly ILocalCatalogRepository? _localRepo;
    private readonly ILogger<HomeViewModel> _logger;
    private static bool _hasTriggeredSyncThisSession;
    private readonly CancellationTokenSource _cts = new();
    private bool _isDisposed;

    private readonly EventHandler? _settingsChangedHandler;
    private readonly System.Collections.Specialized.NotifyCollectionChangedEventHandler _queueCollectionChangedHandler;
    private bool _lastShowNsfw;
    private bool _lastShowDrm = true;
    private CancellationTokenSource? _instancesDebounceCts;
    private readonly object _instancesDebounceLock = new();

    [ObservableProperty]
    private string _greetingText = "Welcome to BlueStar";

    [ObservableProperty]
    private ObservableCollection<GameInstance> _recentInstances = [];

    [ObservableProperty]
    private ObservableCollection<CatalogCategory> _categories = [];

    [ObservableProperty]
    private ObservableCollection<TrendingChipItem> _trendingSuggestionChips = [];

    private void UpdateTrendingChipsFromResults(IEnumerable<SearchResult>? source)
    {
        if (source == null) return;
        var chips = new List<TrendingChipItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int rank = 1;

        foreach (var item in source)
        {
            var cleanName = GameNameSanitizer.Sanitize(item.Name, item.AppId);
            if (!string.IsNullOrWhiteSpace(cleanName) && seen.Add(cleanName))
            {
                chips.Add(TrendingChipItem.Create(cleanName, rank++));
                if (chips.Count >= 5) break;
            }
        }

        if (chips.Count > 0)
        {
            App.Current?.Dispatcher?.Invoke(() =>
            {
                TrendingSuggestionChips = new ObservableCollection<TrendingChipItem>(chips);
            });
        }
    }

    [ObservableProperty]
    private DownloadJobItem? _currentActiveDownload;

    [ObservableProperty]
    private int _totalInstancesCount;

    [ObservableProperty]
    private int _readyInstancesCount;

    [ObservableProperty]
    private bool _isLoading;

    // ── Header "+" Import Menu ──
    [ObservableProperty]
    private bool _isImportMenuOpen;

    // ── 1. Steam Import Modal ──
    [ObservableProperty]
    private bool _isSteamImportModalOpen;

    [ObservableProperty]
    private bool _isScanningSteam;

    [ObservableProperty]
    private ObservableCollection<InstalledSteamGame> _installedSteamGames = [];

    [ObservableProperty]
    private string _steamSearchQuery = string.Empty;

    [ObservableProperty]
    private string? _steamScanError;

    [ObservableProperty]
    private bool _isDuplicateSteamPromptOpen;

    [ObservableProperty]
    private InstalledSteamGame? _duplicateSteamGame;

    [ObservableProperty]
    private ObservableCollection<uint> _importedSteamAppIds = [];

    // ── 1b. Epic Games & Microsoft Store Platform Import Modal ──
    [ObservableProperty]
    private bool _isPlatformImportModalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEpicPlatformImport))]
    [NotifyPropertyChangedFor(nameof(IsMicrosoftPlatformImport))]
    private InstanceOrigin _platformImportOrigin = InstanceOrigin.EpicGames;

    public bool IsEpicPlatformImport => PlatformImportOrigin == InstanceOrigin.EpicGames;
    public bool IsMicrosoftPlatformImport => PlatformImportOrigin == InstanceOrigin.MicrosoftStore;

    [ObservableProperty]
    private bool _isScanningPlatform;

    [ObservableProperty]
    private ObservableCollection<PlatformImportGameItem> _installedPlatformGames = [];

    [ObservableProperty]
    private string _platformSearchQuery = string.Empty;

    [ObservableProperty]
    private string? _platformScanError;

    [ObservableProperty]
    private bool _isDuplicatePlatformPromptOpen;

    [ObservableProperty]
    private PlatformImportGameItem? _duplicatePlatformGame;

    // ── 2. Depot ZIP Import Modal ──
    private DepotBoxArchive? _pendingArchive;

    [ObservableProperty]
    private bool _isZipImportModalOpen;

    [ObservableProperty]
    private bool _isParsingZip;

    [ObservableProperty]
    private string? _pendingZipPath;

    [ObservableProperty]
    private string _zipGameName = string.Empty;

    [ObservableProperty]
    private uint _zipAppId;

    [ObservableProperty]
    private string _zipManifestDateFormatted = "Unknown";

    [ObservableProperty]
    private bool _isDepotsListExpanded;

    [ObservableProperty]
    private bool _isDlcsListExpanded;

    [ObservableProperty]
    private ObservableCollection<DepotPreviewItem> _previewDepots = [];

    [ObservableProperty]
    private ObservableCollection<DlcPreviewItem> _previewDlcs = [];

    [ObservableProperty]
    private string _zipInstallPath = string.Empty;

    [ObservableProperty]
    private string? _zipHeaderImageUrl;

    [ObservableProperty]
    private ObservableCollection<DepotBoxGame> _detectedZipGames = [];

    [ObservableProperty]
    private string? _zipErrorMessage;

    // ── 3. Folder Import Modal ──
    [ObservableProperty]
    private bool _isFolderImportModalOpen;

    [ObservableProperty]
    private bool _isScanningFolder;

    [ObservableProperty]
    private string _folderPath = string.Empty;

    [ObservableProperty]
    private string _folderGameName = string.Empty;

    [ObservableProperty]
    private uint _folderAppId;

    [ObservableProperty]
    private string _folderExecutablePath = string.Empty;

    [ObservableProperty]
    private EngineInfo? _folderEngine;

    [ObservableProperty]
    private string? _folderHeaderImageUrl;

    [ObservableProperty]
    private string? _folderErrorMessage;

    // ── 4. Steam Search Sub-Modal for Folder Import ──
    [ObservableProperty]
    private bool _isSteamSearchModalOpen;

    [ObservableProperty]
    private string _steamSearchStoreQuery = string.Empty;

    [ObservableProperty]
    private bool _isSearchingSteamStore;

    [ObservableProperty]
    private ObservableCollection<SteamStoreSearchItem> _steamStoreSearchResults = [];

    // ── Unified Catalog Exploration & Quick Add in Home ──
    [ObservableProperty]
    private string _catalogSearchQuery = string.Empty;

    [ObservableProperty]
    private ObservableCollection<SearchResult> _discoveredGames = [];

    [ObservableProperty]
    private bool _isSearchingCatalog;

    [ObservableProperty]
    private bool _hasSearchedCatalog;

    [ObservableProperty]
    private string? _catalogErrorMessage;

    // ── Store page detail modal (the same panel Explore opens) ──

    [ObservableProperty]
    private bool _isDetailOpen;

    [ObservableProperty]
    private SearchResult? _detailTarget;

    [ObservableProperty]
    private string? _detailUrl;

    /// <summary>
    /// Opens the store page of a catalog card inside the app.
    /// </summary>
    [RelayCommand]
    public void OpenGameDetail(SearchResult? result)
    {
        if (result is null || result.AppId == 0) return;

        DetailTarget = result;
        DetailUrl = result.StorePageUrl;
        IsDetailOpen = true;
    }

    /// <summary>Closes the store page panel.</summary>
    [RelayCommand]
    public void CloseGameDetail()
    {
        IsDetailOpen = false;
        DetailTarget = null;
        DetailUrl = null;
    }

    /// <summary>
    /// Dynamically updates the detail panel target when the user navigates inside the embedded store page.
    /// </summary>
    public async Task UpdateDetailTargetFromWebAsync(uint appId, string suggestedName, string currentUrl)
    {
        if (appId == 0) return;

        SearchResult? resolved = null;
        if (_localRepo != null)
        {
            try
            {
                var cat = await _localRepo.GetByAppIdAsync(appId, _cts.Token).ConfigureAwait(true);
                if (cat != null)
                {
                    resolved = new SearchResult
                    {
                        AppId = cat.AppId,
                        Name = !string.IsNullOrWhiteSpace(cat.Name) ? cat.Name : suggestedName,
                        StorePageUrl = currentUrl,
                        HeaderImageUrl = cat.HeaderImageUrl ?? $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg",
                        ReleaseDateText = cat.ReleaseDateText,
                        PriceText = cat.PriceText,
                        PriceCents = cat.PriceCents,
                        ReviewPercent = cat.ReviewPercent,
                        ReviewSummary = cat.ReviewPercent.HasValue ? BlueStar.Core.Helpers.RatingEngine.GetReviewSummary(cat.ReviewPercent.Value, cat.ReviewCount ?? 100) : null,
                        HasWindows = cat.HasWindows,
                        HasMac = cat.HasMac,
                        HasLinux = cat.HasLinux,
                        IsNsfw = cat.IsNsfw,
                        HasDrm = cat.HasDrm,
                        DrmName = cat.DrmName,
                        HasAntiCheat = cat.HasAntiCheat,
                        AntiCheatName = cat.AntiCheatName,
                        HasExternalLauncher = cat.HasExternalLauncher,
                        LauncherName = cat.LauncherName,
                        HasAccount = cat.HasAccount,
                        AccountName = cat.AccountName,
                        HasEula = cat.HasEula,
                        EulaName = cat.EulaName,
                        DlcCount = cat.DlcCount,
                        TagIds = cat.TagIds
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to resolve app {AppId} from local catalog in Home", appId);
            }
        }

        if (resolved is null)
        {
            resolved = new SearchResult
            {
                AppId = appId,
                Name = suggestedName,
                StorePageUrl = currentUrl,
                HeaderImageUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg"
            };
        }

        DetailTarget = resolved;
        DetailUrl = currentUrl;
    }

    /// <summary>
    /// Hands the open title over to Explore, which applies its featured tags as filters. Home has
    /// no filter panel of its own, so "similar games" belongs on the tab that does.
    /// </summary>
    [RelayCommand]
    public void FindSimilarGames(SearchResult? result)
    {
        var target = result ?? DetailTarget;
        CloseGameDetail();
        if (target is null) return;

        OnFindSimilarRequested?.Invoke(target);
    }

    public Action<string>? OnNavigateRequested { get; set; }
    public Action<string>? OnSearchInExploreRequested { get; set; }
    public Action<SearchResult>? OnFindSimilarRequested { get; set; }
    public Action<string>? OnNavigateToCategoryRequested { get; set; }
    public Action<GameInstance>? OnManageInstanceRequested { get; set; }
    public Action<GameInstance, bool>? OnManageInstanceRequestedWithUpdate { get; set; }

    public HomeViewModel(
        IInstanceManager instanceManager,
        DownloadQueueManager downloadQueueManager,
        IGameLauncher gameLauncher,
        IDepotBoxApiClient apiClient,
        IDepotBoxArchiveParser archiveParser,
        IEngineDetector engineDetector,
        ILogger<HomeViewModel> logger,
        ICommunityStatsService? statsService = null,
        IMetadataProvider? metadataProvider = null,
        INotificationService? notificationService = null,
        BlueStar.Infrastructure.Storage.AppSettingsService? settingsService = null,
        IBackgroundTaskService? backgroundTaskService = null,
        ISteamCatalogSearchService? catalogSearch = null,
        ILocalCatalogRepository? localRepo = null)
    {
        _instanceManager = instanceManager;
        _downloadQueueManager = downloadQueueManager;
        _gameLauncher = gameLauncher;
        _apiClient = apiClient;
        _archiveParser = archiveParser;
        _engineDetector = engineDetector;
        _logger = logger;
        _statsService = statsService;
        _metadataProvider = metadataProvider;
        _notificationService = notificationService;
        _settingsService = settingsService;
        _backgroundTaskService = backgroundTaskService;
        _catalogSearch = catalogSearch;
        _localRepo = localRepo;

        if (_settingsService != null)
        {
            _lastShowNsfw = _settingsService.ShowNsfwContent;
            _lastShowDrm = _settingsService.ShowDrmContent;
            _settingsChangedHandler = (_, _) =>
            {
                App.Current?.Dispatcher?.Invoke(() =>
                {
                    if (_isDisposed) return;
                    SetTimeBasedGreeting();
                    bool nextNsfw = _settingsService.ShowNsfwContent;
                    bool nextDrm = _settingsService.ShowDrmContent;
                    if (nextNsfw != _lastShowNsfw || nextDrm != _lastShowDrm)
                    {
                        _lastShowNsfw = nextNsfw;
                        _lastShowDrm = nextDrm;
                        _ = LoadCategoryFeedsAsync();
                    }
                });
            };
            _settingsService.SettingsChanged += _settingsChangedHandler;
        }

        SetTimeBasedGreeting();
        _queueCollectionChangedHandler = (_, _) =>
        {
            if (_isDisposed) return;
            UpdateActiveDownload();
        };
        _downloadQueueManager.Queue.CollectionChanged += _queueCollectionChangedHandler;
        _instanceManager.InstancesChanged += OnInstancesChanged;

        _ = LoadDashboardDataAsync();
        _ = LoadCategoryFeedsAsync();
    }

    private void OnInstancesChanged(object? sender, EventArgs e)
    {
        if (_isDisposed) return;

        CancellationTokenSource cts;
        lock (_instancesDebounceLock)
        {
            _instancesDebounceCts?.Cancel();
            _instancesDebounceCts?.Dispose();
            cts = new CancellationTokenSource();
            _instancesDebounceCts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(150, cts.Token).ConfigureAwait(false);
                if (cts.Token.IsCancellationRequested || _isDisposed) return;

                var dispatcher = App.Current?.Dispatcher;
                if (dispatcher != null)
                {
                    await dispatcher.InvokeAsync(async () =>
                    {
                        if (!_isDisposed)
                            await LoadDashboardDataAsync().ConfigureAwait(true);
                    });
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    /// <summary>
    /// Expands or collapses a category in place. The carousels live here now, so "view more"
    /// grows the grid on this page instead of handing the category over to Explore, which is a
    /// search surface and has no carousels of its own.
    /// </summary>
    [RelayCommand]
    public void ViewMoreCategory(CatalogCategory category)
    {
        if (category == null) return;
        category.IsExpanded = !category.IsExpanded;
    }

    private List<SearchResult> FilterBySettings(IEnumerable<SearchResult> source)
    {
        if (source == null) return [];
        var allowNsfw = _settingsService?.ShowNsfwContent ?? false;
        var allowDrm = _settingsService?.ShowDrmContent ?? true;

        return source.Where(item =>
            (allowNsfw || !item.IsNsfw) &&
            (allowDrm || !item.HasDrm)).ToList();
    }

    public async Task LoadCategoryFeedsAsync()
    {
        await Task.Yield();

        // 1. Initialize category shells with IsLoading=true for immediate skeleton rendering
        var catTrending = new CatalogCategory("bluestar_trending_7d", Localize("CatTrendingTitle", "Trending on BlueStar"), Localize("CatTrendingSub", "Most added to instances in the last 7 days"), "IconFlame", BlueStar.App.Services.ColourMath.ToHex(BlueStar.App.Services.AppearanceService.Map(System.Windows.Media.Color.FromRgb(0x3B, 0x82, 0xF6))), Localize("CatTrendingBadge", "LAST WEEK"))
        {
            DisplayLimit = 30
        };
        var catMostPlayed = new CatalogCategory("bluestar_most_played_alltime", Localize("CatMostAddedTitle", "Most Added in BlueStar"), Localize("CatMostAddedSub", "Titles with the most instances created of all time"), "IconTrophy", "#8B5CF6", Localize("CatMostAddedBadge", "ALL TIME"))
        {
            DisplayLimit = 30
        };
        var catSteamDbMostPlayed = new CatalogCategory("steamdb_most_played", Localize("CatMostPlayedTitle", "Most Played"), Localize("CatMostPlayedSub", "Top concurrent players in real time"), "IconUsers", "#10B981", "STEAM");
        var catSteamDbTrending = new CatalogCategory("steamdb_trending", Localize("CatTrendingGamesTitle", "Trending Games"), Localize("CatTrendingGamesSub", "Titles with highest recent activity growth"), "IconTrending", "#F59E0B", "STEAM");
        var catSteamDbTopSellers = new CatalogCategory("steamdb_top_sellers", Localize("CatTopSellersTitle", "Top Sellers & Popular"), Localize("CatTopSellersSub", "Top selling releases and deals worldwide"), "IconTag", "#EC4899", "STEAM");
        var catSteamDbTopRated = new CatalogCategory("steamdb_top_rated", Localize("CatTopRatedTitle", "Top Rated & Anticipated"), Localize("CatTopRatedSub", "Top rated by community and critics"), "IconStar", "#6366F1", "STEAM");
        Categories = new ObservableCollection<CatalogCategory>
        {
            catTrending,
            catMostPlayed,
            catSteamDbMostPlayed,
            catSteamDbTrending,
            catSteamDbTopSellers,
            catSteamDbTopRated
        };

        // Fallback default suggestions if empty
        var defaultTrendingNames = new[] { "Counter-Strike 2", "Cyberpunk 2077", "ELDEN RING", "Baldur's Gate 3", "Hades II" };
        TrendingSuggestionChips = new ObservableCollection<TrendingChipItem>(
            defaultTrendingNames.Select((name, idx) => TrendingChipItem.Create(name, idx + 1)));

        if (_statsService == null)
        {
            foreach (var c in Categories) c.IsLoading = false;
            return;
        }

        // 2. Load feeds asynchronously & progressively
        _ = Task.Run(async () =>
        {
            try
            {
                var trendingItems = await _statsService.GetTrendingBlueStarAsync().ConfigureAwait(false);
                catTrending.PoolItems = trendingItems.ToList();
                var filtered = FilterBySettings(catTrending.PoolItems);
                var initial = filtered.Take(catTrending.DisplayLimit).ToList();
                catTrending.Items = new ObservableCollection<SearchResult>(initial);
                catTrending.IsLoading = false;
                catTrending.HasMoreItems = filtered.Count > initial.Count;
                _ = EnrichResultsAsync(initial, catTrending);

                // Update search suggestion chips dynamically from top trending games
                if (filtered.Count > 0)
                {
                    UpdateTrendingChipsFromResults(filtered);
                }
            }
            catch { catTrending.IsLoading = false; }
        });

        _ = Task.Run(async () =>
        {
            try
            {
                var items = await _statsService.GetMostPlayedBlueStarAsync().ConfigureAwait(false);
                catMostPlayed.PoolItems = items.ToList();
                var filtered = FilterBySettings(catMostPlayed.PoolItems);
                var initial = filtered.Take(catMostPlayed.DisplayLimit).ToList();
                catMostPlayed.Items = new ObservableCollection<SearchResult>(initial);
                catMostPlayed.IsLoading = false;
                catMostPlayed.HasMoreItems = filtered.Count > initial.Count;
                _ = EnrichResultsAsync(initial, catMostPlayed);
            }
            catch { catMostPlayed.IsLoading = false; }
        });

        _ = Task.Run(() => LoadSteamCategoryFeedAsync(catSteamDbMostPlayed, "most_played"));
        _ = Task.Run(() => LoadSteamCategoryFeedAsync(catSteamDbTrending, "trending"));
        _ = Task.Run(() => LoadSteamCategoryFeedAsync(catSteamDbTopSellers, "top_sellers"));
        _ = Task.Run(() => LoadSteamCategoryFeedAsync(catSteamDbTopRated, "top_rated"));
    }


    private async Task LoadSteamCategoryFeedAsync(CatalogCategory cat, string type)
    {
        if (_statsService == null || cat == null) return;
        try
        {
            var items = await _statsService.GetSteamDbListAsync(type, 0, 30).ConfigureAwait(false);
            cat.PoolItems = items.ToList();
            var filtered = FilterBySettings(cat.PoolItems);

            // If some items were filtered out by tags and we have less than DisplayLimit (9 slots), fetch more from Steam
            while (filtered.Count < cat.DisplayLimit)
            {
                var offset = cat.PoolItems.Count;
                var more = await _statsService.GetSteamDbListAsync(type, offset, 25).ConfigureAwait(false);
                if (more == null || more.Count == 0) break;
                var newUnique = more.Where(m => m.AppId > 0 && !cat.PoolItems.Any(p => p.AppId == m.AppId)).ToList();
                if (newUnique.Count == 0) break;
                cat.PoolItems.AddRange(newUnique);
                filtered = FilterBySettings(cat.PoolItems);
            }

            var initial = filtered.Take(cat.DisplayLimit).ToList();
            cat.Items = new ObservableCollection<SearchResult>(initial);
            cat.IsLoading = false;
            cat.HasMoreItems = cat.PoolItems.Count > 0;
        }
        catch { cat.IsLoading = false; }
    }


    private static string Localize(string resourceKey, string fallback)
    {
        try
        {
            var app = App.Current;
            if (app != null)
            {
                if (app.Dispatcher == null || app.Dispatcher.CheckAccess())
                {
                    if (app.TryFindResource("String_" + resourceKey) is string localized && !string.IsNullOrWhiteSpace(localized))
                        return localized;
                }
                else
                {
                    var localized = app.Dispatcher.Invoke(() => app.TryFindResource("String_" + resourceKey) as string);
                    if (!string.IsNullOrWhiteSpace(localized)) return localized;
                }
            }
        }
        catch { }
        return fallback;
    }

    private void SetTimeBasedGreeting()
    {
        var hour = DateTime.Now.Hour;
        GreetingText = hour switch
        {
            >= 5 and < 12 => Localize("GreetingMorning", "Good morning"),
            >= 12 and < 18 => Localize("GreetingAfternoon", "Good afternoon"),
            _ => Localize("GreetingEvening", "Good evening")
        };
    }

    private DateTime _lastImportMenuCloseTime = DateTime.MinValue;

    partial void OnIsImportMenuOpenChanged(bool value)
    {
        if (!value) _lastImportMenuCloseTime = DateTime.Now;
    }

    [RelayCommand]
    public void ToggleImportMenu()
    {
        if (!IsImportMenuOpen && (DateTime.Now - _lastImportMenuCloseTime).TotalMilliseconds < 250) return;
        IsImportMenuOpen = !IsImportMenuOpen;
    }

    [RelayCommand]
    public void CloseImportMenu()
    {
        IsImportMenuOpen = false;
    }

    [RelayCommand]
    public async Task LoadDashboardDataAsync()
    {
        IsLoading = true;
        try
        {
            var allInstances = await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(true);
            var instances = allInstances.Select(i =>
            {
                var status = i.Status;
                if (status == InstanceStatus.NotInstalled && !string.IsNullOrWhiteSpace(i.InstallPath) && Directory.Exists(i.InstallPath))
                {
                    var cleanName = CleanName(i.Name) ?? i.Name;
                    var exes = ShortcutHelper.FindGameExecutables(i.InstallPath, cleanName);
                    bool hasDownloadedDepots = i.Depots.Count > 0 && i.Depots.All(d => d.IsDownloaded);
                    bool isDownloading = _downloadQueueManager.Queue.Any(q => q.Instance.Id == i.Id &&
                        q.JobStatus is DownloadJobStatus.Downloading or DownloadJobStatus.Queued or DownloadJobStatus.Paused);

                    if (!isDownloading && (hasDownloadedDepots || (i.Depots.Count == 0 && (exes.Count > 0 || (!string.IsNullOrWhiteSpace(i.ExecutablePath) && File.Exists(i.ExecutablePath))))))
                    {
                        status = InstanceStatus.Ready;
                        _ = _instanceManager.UpdateAsync(i with { Status = InstanceStatus.Ready }, CancellationToken.None);
                    }
                }
                else if (_gameLauncher.IsRunning(i.Id))
                {
                    status = InstanceStatus.Running;
                }
                return i with { Status = status };
            }).ToList();

            TotalInstancesCount = instances.Count;
            ReadyInstancesCount = instances.Count(i => i.Status is InstanceStatus.Ready or InstanceStatus.Running);

            // Order by LastPlayedAt descending or CreatedAt
            var sorted = instances
                .OrderByDescending(i => i.LastPlayedAt ?? DateTimeOffset.MinValue)
                .ThenByDescending(i => i.CreatedAt)
                .Take(6)
                .ToList();

            SyncRecentInstancesInPlace(RecentInstances, sorted);
            UpdateActiveDownload();

            if (_statsService != null && instances.Count > 0 && !_hasTriggeredSyncThisSession)
            {
                _hasTriggeredSyncThisSession = true;
                _ = _statsService.SyncInstancesAsync(instances, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load dashboard data");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void ClearCatalogSearch()
    {
        CatalogSearchQuery = string.Empty;
        DiscoveredGames.Clear();
        HasSearchedCatalog = false;
        CatalogErrorMessage = null;
    }

    [RelayCommand]
    public async Task QuickSearchCatalogAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        CatalogSearchQuery = query;
        await SearchCatalogAsync();
    }

    [RelayCommand]
    public void SearchInExplore()
    {
        if (string.IsNullOrWhiteSpace(CatalogSearchQuery)) return;
        OnSearchInExploreRequested?.Invoke(CatalogSearchQuery);
    }

    [RelayCommand]
    public async Task SearchCatalogAsync()
    {
        if (string.IsNullOrWhiteSpace(CatalogSearchQuery))
        {
            ClearCatalogSearch();
            return;
        }

        IsSearchingCatalog = true;
        CatalogErrorMessage = null;
        HasSearchedCatalog = true;
        DiscoveredGames.Clear();

        try
        {
            if (_catalogSearch != null)
            {
                _logger.LogInformation("Home searching Steam catalog for: {Query}", CatalogSearchQuery);
                var query = new SteamSearchQuery
                {
                    Term = CatalogSearchQuery,
                    Language = "english",
                    Start = 0,
                    Count = 12
                };
                var page = await _catalogSearch.SearchAsync(query, CancellationToken.None).ConfigureAwait(true);
                var filtered = FilterBySettings(page.Items).Take(12).ToList();
                DiscoveredGames = new ObservableCollection<SearchResult>(filtered);
                _ = EnrichResultsAsync(filtered, null, DiscoveredGames);
            }
            else
            {
                _logger.LogInformation("Home searching DepotBox for: {Query}", CatalogSearchQuery);
                var searchResults = await _apiClient.SearchGamesAsync(CatalogSearchQuery, CancellationToken.None).ConfigureAwait(true);
                var filtered = FilterBySettings(searchResults).Take(12).ToList();
                DiscoveredGames = new ObservableCollection<SearchResult>(filtered);
                _ = EnrichResultsAsync(filtered, null, DiscoveredGames);
            }
        }
        catch (UnauthorizedAccessException)
        {
            CatalogErrorMessage = Localize("CatalogMissingDepotBoxKey", "Configure your DepotBox API key in Settings to search the full catalog.");
        }
        catch (HttpRequestException ex)
        {
            CatalogErrorMessage = string.Format(Localize("ConnectionErrorFormat", "Connection error: {0}"), ex.Message);
        }
        catch (Exception ex)
        {
            CatalogErrorMessage = string.Format(Localize("SearchErrorFormat", "Search error: {0}"), ex.Message);
        }
        finally
        {
            IsSearchingCatalog = false;
        }
    }

    private async Task EnrichResultsAsync(IEnumerable<SearchResult> results, CatalogCategory? parentCategory = null, ObservableCollection<SearchResult>? targetCollection = null)
    {
        var items = results.ToList();
        var allowNsfw = _settingsService?.ShowNsfwContent ?? false;
        var allowDrm = _settingsService?.ShowDrmContent ?? true;

        await Parallel.ForEachAsync(items, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (result, ct) =>
        {
            if (_isDisposed) return;
            try
            {
                if (_metadataProvider != null && result.AppId > 0)
                {
                    await _metadataProvider.EnrichSearchResultAsync(result, ct).ConfigureAwait(false);
                }

                // If after enrichment, this game is NSFW or DRM and is part of a category carousel, replenish it
                if ((!allowNsfw && result.IsNsfw) || (!allowDrm && result.HasDrm))
                {
                    App.Current?.Dispatcher?.Invoke(() =>
                    {
                        if (parentCategory != null)
                        {
                            parentCategory.Items?.Remove(result);
                            _ = ReplenishCategoryAsync(parentCategory);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Background metadata enrichment error for AppId={AppId}", result.AppId);
            }
        }).ConfigureAwait(false);

        if (parentCategory != null && parentCategory.Id == "bluestar_trending_7d" && parentCategory.Items != null)
        {
            UpdateTrendingChipsFromResults(parentCategory.Items);
        }
    }

    private async Task ReplenishCategoryAsync(CatalogCategory category)
    {
        if (category == null || _statsService == null) return;
        var allowNsfw = _settingsService?.ShowNsfwContent ?? false;
        var allowDrm = _settingsService?.ShowDrmContent ?? true;

        var needed = category.DisplayLimit - category.Items.Count;
        if (needed <= 0) return;

        var existingIds = new HashSet<uint>(category.Items.Select(i => i.AppId));
        var candidates = category.PoolItems
            .Where(i => i.AppId > 0 && !existingIds.Contains(i.AppId))
            .Where(i => (allowNsfw || !i.IsNsfw) && (allowDrm || !i.HasDrm))
            .Take(needed)
            .ToList();

        // If it's a Steam ranking category and pool has fewer candidates than needed, fetch more from Steam Store
        if (candidates.Count < needed && IsSteamCategory(category.Id))
        {
            try
            {
                var listType = GetListTypeForCategory(category.Id);
                while (candidates.Count < needed)
                {
                    var offset = category.Items.Count + category.PoolItems.Count;
                    var more = await _statsService.GetSteamDbListAsync(listType, offset, 25).ConfigureAwait(false);
                    if (more == null || more.Count == 0) break;

                    var newUnique = more.Where(m => m.AppId > 0 && !existingIds.Contains(m.AppId) && !category.PoolItems.Any(p => p.AppId == m.AppId)).ToList();
                    if (newUnique.Count == 0) break;

                    category.PoolItems.AddRange(newUnique);

                    var extra = newUnique
                        .Where(i => (allowNsfw || !i.IsNsfw) && (allowDrm || !i.HasDrm))
                        .Take(needed - candidates.Count)
                        .ToList();

                    candidates.AddRange(extra);
                }
            }
            catch { }
        }

        if (candidates.Count > 0)
        {
            // Pre-enrich candidates before UI insertion
            await Parallel.ForEachAsync(candidates, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (candidate, ct) =>
            {
                try
                {
                    if (_metadataProvider != null && candidate.AppId > 0)
                    {
                        await _metadataProvider.EnrichSearchResultAsync(candidate, ct).ConfigureAwait(false);
                    }
                }
                catch { }
            }).ConfigureAwait(false);

            var clean = candidates.Where(i => (allowNsfw || !i.IsNsfw) && (allowDrm || !i.HasDrm)).ToList();
            if (clean.Count > 0)
            {
                App.Current?.Dispatcher?.Invoke(() =>
                {
                    foreach (var item in clean)
                    {
                        if (!category.Items.Any(i => i.AppId == item.AppId))
                        {
                            category.Items.Add(item);
                        }
                    }
                });
            }

            // If any candidate was filtered out post-enrichment, replenish again to ensure 9 slots stay full
            if (clean.Count < candidates.Count && category.Items.Count < category.DisplayLimit)
            {
                _ = ReplenishCategoryAsync(category);
            }
        }
    }

    private static bool IsSteamCategory(string categoryId)
    {
        return !string.IsNullOrWhiteSpace(categoryId) &&
               categoryId.StartsWith("steamdb_", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetListTypeForCategory(string categoryId)
    {
        if (string.IsNullOrWhiteSpace(categoryId)) return "top_sellers";
        if (categoryId.Contains("most_played", StringComparison.OrdinalIgnoreCase)) return "most_played";
        if (categoryId.Contains("trending", StringComparison.OrdinalIgnoreCase)) return "trending";
        if (categoryId.Contains("top_rated", StringComparison.OrdinalIgnoreCase)) return "top_rated";
        if (categoryId.Contains("top_sellers", StringComparison.OrdinalIgnoreCase)) return "top_sellers";
        return "top_sellers";
    }

    /// <summary>
    /// Loads more games for the given expanded category.
    /// Uses skeleton placeholder during background loading and metadata enrichment,
    /// then cleanly appends the verified games in a single UI dispatch.
    /// </summary>
    [RelayCommand]
    public async Task LoadMoreCategoryItemsAsync(CatalogCategory category)
    {
        if (category == null || category.IsLoadingMore || _statsService == null) return;
        category.IsLoadingMore = true;

        try
        {
            var allowNsfw = _settingsService?.ShowNsfwContent ?? false;
            var allowDrm = _settingsService?.ShowDrmContent ?? true;

            const int batchSize = 9;
            var existingIds = new HashSet<uint>(category.Items.Select(i => i.AppId));
            var candidates = new List<SearchResult>();

            // 1. Take unadded candidates from local PoolItems first
            var poolCandidates = category.PoolItems
                .Where(i => i.AppId > 0 && !existingIds.Contains(i.AppId))
                .Where(i => (allowNsfw || !i.IsNsfw) && (allowDrm || !i.HasDrm))
                .Take(batchSize)
                .ToList();

            candidates.AddRange(poolCandidates);

            // 2. If it's a Steam ranking category and we need more items, query Steam Store API with pagination
            if (candidates.Count < batchSize && IsSteamCategory(category.Id))
            {
                try
                {
                    var listType = GetListTypeForCategory(category.Id);
                    var offset = category.Items.Count + category.PoolItems.Count;
                    var more = await _statsService.GetSteamDbListAsync(listType, offset, 25).ConfigureAwait(false);

                    var newUnique = more
                        .Where(m => m.AppId > 0 && !existingIds.Contains(m.AppId) && !category.PoolItems.Any(p => p.AppId == m.AppId))
                        .ToList();

                    category.PoolItems.AddRange(newUnique);

                    var extra = newUnique
                        .Where(i => (allowNsfw || !i.IsNsfw) && (allowDrm || !i.HasDrm))
                        .Take(batchSize - candidates.Count)
                        .ToList();

                    candidates.AddRange(extra);
                    category.HasMoreItems = more.Count > 0;
                }
                catch { }
            }
            else if (!IsSteamCategory(category.Id))
            {
                // For BlueStar and DepotBox, HasMoreItems depends purely on authentic pool items remaining
                var remainingInPool = category.PoolItems.Count(i => i.AppId > 0 && !existingIds.Contains(i.AppId) && !candidates.Contains(i));
                category.HasMoreItems = remainingInPool > 0;
            }

            if (candidates.Count > 0)
            {
                var cleanCandidates = candidates
                    .Where(i => (allowNsfw || !i.IsNsfw) && (allowDrm || !i.HasDrm))
                    .ToList();

                if (cleanCandidates.Count > 0)
                {
                    category.DisplayLimit += cleanCandidates.Count;
                    App.Current?.Dispatcher?.Invoke(() =>
                    {
                        foreach (var item in cleanCandidates)
                        {
                            if (!category.Items.Any(i => i.AppId == item.AppId))
                            {
                                category.Items.Add(item);
                            }
                        }
                    });

                    // Non-blocking background metadata enrichment (DLCs, tags) without holding up UI
                    _ = EnrichResultsAsync(cleanCandidates, category);
                }
            }
            else if (IsSteamCategory(category.Id))
            {
                category.HasMoreItems = false;
            }
        }
        finally
        {
            category.IsLoadingMore = false;
        }
    }

    /// <summary>
    /// Direct 1-click instance creation directly from Home Discovery Hub.
    /// </summary>
    [RelayCommand]
    public async Task AddCatalogGameAsync(SearchResult result)
    {
        if (result == null) return;

        result.IsCreating = true;
        result.CreationStatus = Localize("PreparingShort", "Preparing...");
        CatalogErrorMessage = null;

        _notificationService?.ShowInfo(
            Localize("PreparingInstanceTitle", "Preparing Instance"),
            string.Format(Localize("FetchingManifestsFormat", "Fetching manifests for {0}..."), result.Name));

        if (_backgroundTaskService != null)
        {
            _backgroundTaskService.QueueTask(
                $"Downloading Depots: {result.Name}",
                result.Name,
                async (progress, ct) =>
                {
                    try
                    {
                        await ProcessAddCatalogGameInternalAsync(result, progress, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        App.Current?.Dispatcher?.Invoke(() =>
                        {
                            result.IsCreating = false;
                            result.CreationStatus = null;
                        });
                    }
                });
        }
        else
        {
            try
            {
                var dummyProgress = new Progress<BackgroundTaskProgress>();
                await ProcessAddCatalogGameInternalAsync(result, dummyProgress, CancellationToken.None).ConfigureAwait(true);
            }
            finally
            {
                result.IsCreating = false;
                result.CreationStatus = null;
            }
        }
    }

    private async Task ProcessAddCatalogGameInternalAsync(
        SearchResult result,
        IProgress<BackgroundTaskProgress> progress,
        CancellationToken ct)
    {
        progress.Report(new BackgroundTaskProgress(0, "Fetching metadata...", "Preparing"));

        var defaultRoot = !string.IsNullOrWhiteSpace(_settingsService?.DefaultDownloadDirectory)
            ? _settingsService.DefaultDownloadDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar", "games");
        var installPath = PathHelper.EnsureGameSubfolder(defaultRoot, result.Name);

        GameMetadata? meta = null;
        if (_metadataProvider != null)
        {
            try
            {
                meta = await _metadataProvider.GetMetadataAsync(result.AppId, ct).ConfigureAwait(false);
            }
            catch { }
        }

        var engine = await _engineDetector.DetectEngineAsync(installPath, ct).ConfigureAwait(false);

        // Attempt to download and parse DepotBox archive for this game
        string? archivePath = null;
        DepotBoxArchive? archive = null;
        var archivesDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BlueStar", "archives");
        Directory.CreateDirectory(archivesDir);

        progress.Report(new BackgroundTaskProgress(5, "Downloading depot archive from DepotBox...", "Downloading"));

        var dlProgress = new Progress<DownloadProgress>(p =>
        {
            var mb = p.DownloadedBytes / (1024.0 * 1024.0);
            var totalMb = p.TotalBytes > 0 ? $" / {p.TotalBytes / (1024.0 * 1024.0):F1} MB" : " MB";
            var pct = 5.0 + (p.Percentage * 0.85); // scales 5% -> 90%
            progress.Report(new BackgroundTaskProgress(
                pct,
                $"Downloading depot archive ({mb:F1}{totalMb})...",
                "Downloading"));

            App.Current?.Dispatcher?.Invoke(() =>
            {
                result.CreationStatus = string.Format(Localize("DownloadingPercentFormat", "Downloading ({0:F0}%)..."), p.Percentage);
            });
        });

        try
        {
            archivePath = await _apiClient.DownloadArchiveAsync(result.AppId, archivesDir, dlProgress, ct).ConfigureAwait(false);
            if (File.Exists(archivePath))
            {
                progress.Report(new BackgroundTaskProgress(90, "Parsing depot archive manifests...", "Parsing"));
                archive = await _archiveParser.ParseAsync(archivePath, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not pre-download DepotBox archive for {AppId}", result.AppId);
        }

        // Verify if depots exist in DepotBox for this game
        bool hasDepots = archive != null && archive.Games.Count > 0 && archive.Games.Any(g => g.Depots.Count > 0);
        if (!hasDepots)
        {
            _logger.LogWarning("No depots found in DepotBox for {Name} ({AppId})", result.Name, result.AppId);
            var noDepotsMsg = string.Format(Localize("NoDepotsFoundInDepotBoxFormat", "No depots found for \"{0}\" (AppID: {1}) in DepotBox."), result.Name, result.AppId);
            App.Current?.Dispatcher?.Invoke(() =>
            {
                CatalogErrorMessage = noDepotsMsg;
            });
            _notificationService?.ShowError(Localize("DepotsNotFoundTitle", "Depots Not Found"), noDepotsMsg);
            throw new InvalidOperationException($"No depots found for \"{result.Name}\" (AppID: {result.AppId}) in DepotBox.");
        }

        progress.Report(new BackgroundTaskProgress(94, "Configuring game instance and depots...", "Configuring"));

        // Generate unique instance name and non-colliding installation path
        var allExisting = await _instanceManager.GetAllAsync(ct).ConfigureAwait(false);
        var existingNames = allExisting.Select(i => i.Name).ToList();
        var existingPaths = allExisting.Select(i => i.InstallPath).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();

        var mainGame = archive!.Games.FirstOrDefault(g => !g.IsDlc) ?? archive.Games[0];
        var rawName = CleanName(mainGame.Name) ?? result.Name;
        var uniqueName = PathHelper.GenerateUniqueInstanceName(existingNames, rawName);
        var uniqueInstallPath = PathHelper.GenerateUniqueInstallPath(defaultRoot, uniqueName, existingPaths);

        var newInstance = new GameInstance
        {
            Name = uniqueName,
            AppId = result.AppId,
            InstallPath = uniqueInstallPath,
            SourceArchivePath = archivePath,
            Status = InstanceStatus.NotInstalled,
            Metadata = meta,
            Engine = engine,
            Depots = archive.Games.SelectMany(g => g.Depots.Select(d => new DepotInfo
            {
                DepotId = d.DepotId,
                ManifestId = d.ManifestId,
                SizeBytes = d.SizeBytes,
                DepotKey = g.DepotKey,
                Name = d.Name ?? (g.IsDlc ? $"{CleanName(g.Name)} Depot" : "Base Game Content"),
                Category = d.Category,
                Platform = d.Platform,
                Architecture = d.Architecture,
                IsSharedDepot = false
            })).DistinctBy(d => d.DepotId).ToList().AsReadOnly(),
            Dlcs = archive.Games.Where(g => g.IsDlc).Select(dlc => new DlcInfo
            {
                AppId = dlc.AppId,
                Name = CleanName(dlc.Name) ?? $"DLC {dlc.AppId}",
                Category = "DLC",
                Platform = dlc.Depots.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Platform))?.Platform ?? "Universal",
                Depots = dlc.Depots.Select(d => new DepotInfo
                {
                    DepotId = d.DepotId,
                    ManifestId = d.ManifestId,
                    SizeBytes = d.SizeBytes,
                    DepotKey = dlc.DepotKey,
                    Name = d.Name ?? $"{CleanName(dlc.Name)} Depot",
                    Category = "DLC",
                    Platform = d.Platform,
                    Architecture = d.Architecture,
                    IsSharedDepot = false
                }).ToList().AsReadOnly(),
                IsInstalled = false
            }).ToList().AsReadOnly()
        };

        var created = await _instanceManager.CreateAsync(newInstance, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(archivePath) && File.Exists(archivePath))
        {
            progress.Report(new BackgroundTaskProgress(98, "Extracting manifests...", "Extracting"));
            ExtractManifestsToInstanceStorage(archivePath, created.Id);
        }

        _logger.LogInformation("Created new instance from Home: {Id} ({Name})", created.Id, created.Name);
        _notificationService?.ShowSuccess(
            Localize("InstanceCreatedTitle", "Instance Created"),
            string.Format(Localize("InstanceCreatedConfiguredFormat", "Configured {0} with {1} depot(s)."), newInstance.Name, newInstance.Depots.Count));
        _ = _statsService?.ReportInstanceAddedAsync(created.AppId, created.Name);

        progress.Report(new BackgroundTaskProgress(100, $"Ready ({newInstance.Depots.Count} depots configured)", "Complete"));

        App.Current?.Dispatcher?.Invoke(async () =>
        {
            result.CreationStatus = Localize("ReadyShort", "Ready");
            await LoadDashboardDataAsync();
            OnManageInstanceRequested?.Invoke(created);
        });
    }

    private static void ExtractManifestsToInstanceStorage(string zipPath, Guid instanceId)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath)) return;

        try
        {
            var manifestDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "BlueStar", "instances", instanceId.ToString(), "manifests");
            Directory.CreateDirectory(manifestDir);

            using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
            {
                if (!entry.Name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)) continue;

                var dest = Path.Combine(manifestDir, entry.Name);
                using var entryStream = entry.Open();
                using var fileStream = File.Create(dest);
                entryStream.CopyTo(fileStream);
            }
        }
        catch { }
    }

    private static string? CleanName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return rawName;
        var name = rawName.Trim();
        var prefixes = new[] { "Gamename ", "Gamename", "Dlcname ", "Dlcname", "Game Name:", "Game Name ", "Game:", "Name:", "App:" };
        foreach (var p in prefixes)
        {
            if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                name = name[p.Length..].Trim();
        }
        return name;
    }

    // ═══════════════════════════════════════════════════════════════
    // MODAL 1: STEAM GAMES IMPORT
    // ═══════════════════════════════════════════════════════════════

    private readonly List<InstalledSteamGame> _allDetectedSteamGames = [];

    partial void OnSteamSearchQueryChanged(string value)
    {
        ApplySteamFilter();
    }

    private void ApplySteamFilter()
    {
        InstalledSteamGames.Clear();
        var q = SteamSearchQuery?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrWhiteSpace(q)
            ? _allDetectedSteamGames
            : _allDetectedSteamGames.Where(g => g.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || g.AppId.ToString().Contains(q));

        foreach (var g in filtered)
            InstalledSteamGames.Add(g);
    }

    [RelayCommand]
    public async Task OpenSteamImportModalAsync()
    {
        IsImportMenuOpen = false;
        IsSteamImportModalOpen = true;
        IsScanningSteam = true;
        SteamScanError = null;
        SteamSearchQuery = string.Empty;
        InstalledSteamGames.Clear();
        _allDetectedSteamGames.Clear();

        try
        {
            var games = await SteamLibraryScanner.ScanInstalledGamesAsync(CancellationToken.None).ConfigureAwait(true);
            if (games.Count == 0)
            {
                SteamScanError = Localize("SteamNoGamesFound", "No installed Steam games detected in local library folders.");
            }
            else
            {
                _allDetectedSteamGames.AddRange(games);
                ApplySteamFilter();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to scan Steam games");
            SteamScanError = string.Format(Localize("SteamScanErrorFormat", "Error scanning Steam library: {0}"), ex.Message);
        }
        finally
        {
            IsScanningSteam = false;
        }
    }

    [RelayCommand]
    public void CloseSteamImportModal()
    {
        IsSteamImportModalOpen = false;
    }

    [RelayCommand]
    public async Task ImportSteamGameAsync(InstalledSteamGame? steamGame)
    {
        if (steamGame == null) return;

        var instances = await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(true);
        if (instances.Any(i => i.AppId == steamGame.AppId))
        {
            DuplicateSteamGame = steamGame;
            IsDuplicateSteamPromptOpen = true;
            return;
        }

        await ExecuteImportSteamGameInternalAsync(steamGame);
    }

    [RelayCommand]
    public async Task ConfirmDuplicateSteamGameAsync()
    {
        var targetGame = DuplicateSteamGame;
        IsDuplicateSteamPromptOpen = false;
        DuplicateSteamGame = null;
        if (targetGame != null)
        {
            await ExecuteImportSteamGameInternalAsync(targetGame);
        }
    }

    [RelayCommand]
    public void CancelDuplicateSteamGame()
    {
        IsDuplicateSteamPromptOpen = false;
        DuplicateSteamGame = null;
    }

    private async Task ExecuteImportSteamGameInternalAsync(InstalledSteamGame steamGame)
    {
        IsLoading = true;
        try
        {
            var engine = await _engineDetector.DetectEngineAsync(steamGame.FullPath, CancellationToken.None).ConfigureAwait(true);
            var exe = _engineDetector.FindPrimaryExecutable(steamGame.FullPath, steamGame.Name);

            GameMetadata? meta = null;
            if (_metadataProvider != null && steamGame.AppId > 0)
            {
                try
                {
                    meta = await _metadataProvider.GetMetadataAsync(steamGame.AppId, CancellationToken.None).ConfigureAwait(true);
                }
                catch { }
            }

            var instance = new GameInstance
            {
                Name = steamGame.Name,
                AppId = steamGame.AppId,
                InstallPath = steamGame.FullPath,
                ExecutablePath = exe,
                Status = File.Exists(exe) ? InstanceStatus.Ready : InstanceStatus.NotInstalled,
                Metadata = meta,
                Engine = engine,
                Origin = InstanceOrigin.Steam
            };

            var created = await _instanceManager.CreateAsync(instance, CancellationToken.None).ConfigureAwait(true);

            if (!ImportedSteamAppIds.Contains(steamGame.AppId))
            {
                ImportedSteamAppIds.Add(steamGame.AppId);
            }

            _notificationService?.ShowSuccess(
                Localize("SteamGameImportedTitle", "Steam Game Imported"),
                string.Format(Localize("GameAddedToInstancesFormat", "{0} added to BlueStar instances."), created.Name));
            IsSteamImportModalOpen = false;
            await LoadDashboardDataAsync();
            OnManageInstanceRequested?.Invoke(created);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import Steam game: {Name}", steamGame.Name);
            _notificationService?.ShowError(Localize("ImportErrorTitle", "Import Error"), ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // MODAL 1b: EPIC GAMES & MICROSOFT STORE IMPORT
    // ═══════════════════════════════════════════════════════════════

    private readonly List<PlatformImportGameItem> _allDetectedPlatformGames = [];

    partial void OnPlatformSearchQueryChanged(string value)
    {
        ApplyPlatformFilter();
    }

    private void ApplyPlatformFilter()
    {
        InstalledPlatformGames.Clear();
        var q = PlatformSearchQuery?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrWhiteSpace(q)
            ? _allDetectedPlatformGames
            : _allDetectedPlatformGames.Where(g =>
                g.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                g.PlatformId.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var g in filtered)
            InstalledPlatformGames.Add(g);
    }

    [RelayCommand]
    public Task OpenEpicImportModalAsync() => OpenPlatformImportModalAsync(InstanceOrigin.EpicGames);

    [RelayCommand]
    public Task OpenMicrosoftImportModalAsync() => OpenPlatformImportModalAsync(InstanceOrigin.MicrosoftStore);

    private async Task OpenPlatformImportModalAsync(InstanceOrigin origin)
    {
        IsImportMenuOpen = false;
        PlatformImportOrigin = origin;
        IsPlatformImportModalOpen = true;
        IsScanningPlatform = true;
        PlatformScanError = null;
        PlatformSearchQuery = string.Empty;
        IsDuplicatePlatformPromptOpen = false;
        DuplicatePlatformGame = null;
        InstalledPlatformGames.Clear();
        _allDetectedPlatformGames.Clear();

        try
        {
            if (origin == InstanceOrigin.EpicGames)
            {
                var games = await EpicGamesLibraryScanner.ScanInstalledGamesAsync(CancellationToken.None).ConfigureAwait(true);
                if (games.Count == 0)
                {
                    PlatformScanError = Localize("EpicNoGamesFound", "No installed Epic Games titles detected on this PC.");
                }
                else
                {
                    var items = await Task.Run(() => games.Select(g =>
                    {
                        var icon = Helpers.ExeIconExtractor.TryExtractCachedIconPng(g.ExecutableFullPath, g.InstallLocation, g.DisplayName);
                        return new PlatformImportGameItem(
                            InstanceOrigin.EpicGames, g.AppName, g.DisplayName, g.InstallLocation, g.ExecutableFullPath, g.FormattedSize, icon, EpicGame: g);
                    }).ToList()).ConfigureAwait(true);
                    _allDetectedPlatformGames.AddRange(items);
                    ApplyPlatformFilter();
                }
            }
            else
            {
                var games = await MicrosoftStoreLibraryScanner.ScanInstalledGamesAsync(CancellationToken.None).ConfigureAwait(true);
                if (games.Count == 0)
                {
                    PlatformScanError = Localize("MicrosoftNoGamesFound", "No installed Microsoft Store / Xbox games detected on this PC.");
                }
                else
                {
                    var items = await Task.Run(() => games.Select(g =>
                    {
                        var icon = !string.IsNullOrWhiteSpace(g.LogoPath) && File.Exists(g.LogoPath)
                            ? g.LogoPath
                            : Helpers.ExeIconExtractor.TryExtractCachedIconPng(g.ExecutablePath, g.InstallLocation, g.DisplayName);
                        return new PlatformImportGameItem(
                            InstanceOrigin.MicrosoftStore, g.PackageId, g.DisplayName, g.InstallLocation, g.ExecutablePath, g.FormattedSize, icon, MicrosoftGame: g);
                    }).ToList()).ConfigureAwait(true);
                    _allDetectedPlatformGames.AddRange(items);
                    ApplyPlatformFilter();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to scan {Origin} games", origin);
            PlatformScanError = string.Format(Localize("PlatformScanErrorFormat", "Error scanning library: {0}"), ex.Message);
        }
        finally
        {
            IsScanningPlatform = false;
        }
    }

    [RelayCommand]
    public void ClosePlatformImportModal()
    {
        IsPlatformImportModalOpen = false;
    }

    [RelayCommand]
    public async Task ImportPlatformGameAsync(PlatformImportGameItem? game)
    {
        if (game == null) return;

        var instances = await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(true);
        var trimmed = game.InstallLocation.TrimEnd('\\', '/');
        if (instances.Any(i =>
            (i.Origin == game.Origin && string.Equals(i.PlatformAppId, game.PlatformId, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(i.InstallPath?.TrimEnd('\\', '/'), trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            DuplicatePlatformGame = game;
            IsDuplicatePlatformPromptOpen = true;
            return;
        }

        await ExecuteImportPlatformGameInternalAsync(game);
    }

    [RelayCommand]
    public async Task ConfirmDuplicatePlatformGameAsync()
    {
        var target = DuplicatePlatformGame;
        IsDuplicatePlatformPromptOpen = false;
        DuplicatePlatformGame = null;
        if (target != null)
        {
            await ExecuteImportPlatformGameInternalAsync(target);
        }
    }

    [RelayCommand]
    public void CancelDuplicatePlatformGame()
    {
        IsDuplicatePlatformPromptOpen = false;
        DuplicatePlatformGame = null;
    }

    private async Task ExecuteImportPlatformGameInternalAsync(PlatformImportGameItem game)
    {
        IsLoading = true;
        try
        {
            var importer = new GameImportService(_instanceManager, _engineDetector, _metadataProvider);
            GameInstance created = game.Origin == InstanceOrigin.EpicGames && game.EpicGame != null
                ? await importer.ImportEpicGameAsync(game.EpicGame, CancellationToken.None).ConfigureAwait(true)
                : await importer.ImportMicrosoftStoreGameAsync(game.MicrosoftGame!, CancellationToken.None).ConfigureAwait(true);

            if (string.IsNullOrWhiteSpace(created.CustomIconPath) && !string.IsNullOrWhiteSpace(game.LogoPath) && File.Exists(game.LogoPath))
            {
                created = created with { CustomIconPath = game.LogoPath };
                await _instanceManager.UpdateAsync(created, CancellationToken.None).ConfigureAwait(true);
            }

            if (created.AppId > 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await InstanceArtworkService.DownloadArtworkForInstanceAsync(
                            created.Id,
                            created.AppId,
                            created.HeaderImageUrl,
                            created.Metadata?.CapsuleImageUrl,
                            created.ExecutablePath,
                            created.Name,
                            CancellationToken.None).ConfigureAwait(false);
                    }
                    catch { }
                });
            }

            var platformLabel = game.Origin == InstanceOrigin.EpicGames ? "Epic Games" : "Microsoft Store";
            _notificationService?.ShowSuccess(
                string.Format(Localize("PlatformGameImportedTitleFormat", "{0} Game Imported"), platformLabel),
                string.Format(Localize("GameAddedToInstancesFormat", "{0} added to BlueStar instances."), created.Name));
            IsPlatformImportModalOpen = false;
            await LoadDashboardDataAsync();
            OnManageInstanceRequested?.Invoke(created);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import {Origin} game: {Name}", game.Origin, game.DisplayName);
            _notificationService?.ShowError(Localize("ImportErrorTitle", "Import Error"), ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // MODAL 2: DEPOT ZIP ARCHIVE IMPORT
    // ═══════════════════════════════════════════════════════════════

    [RelayCommand]
    public void OpenZipImportModal()
    {
        IsImportMenuOpen = false;
        IsZipImportModalOpen = true;
        PendingZipPath = null;
        _pendingArchive = null;
        ZipGameName = string.Empty;
        ZipAppId = 0;
        ZipManifestDateFormatted = "Unknown";
        IsDepotsListExpanded = false;
        IsDlcsListExpanded = false;
        PreviewDepots.Clear();
        PreviewDlcs.Clear();
        ZipInstallPath = string.Empty;
        ZipHeaderImageUrl = null;
        DetectedZipGames.Clear();
        ZipErrorMessage = null;
    }

    [RelayCommand]
    public void CloseZipImportModal()
    {
        IsZipImportModalOpen = false;
        PendingZipPath = null;
        _pendingArchive = null;
        DetectedZipGames.Clear();
    }

    [RelayCommand]
    public void ToggleDepotsList() => IsDepotsListExpanded = !IsDepotsListExpanded;

    [RelayCommand]
    public void ToggleDlcsList() => IsDlcsListExpanded = !IsDlcsListExpanded;

    [RelayCommand]
    public async Task BrowseZipFileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = Localize("SelectDepotZipDialogTitle", "Select DepotBox ZIP Archive"),
            Filter = "DepotBox ZIP Archives (*.zip)|*.zip|All Files (*.*)|*.*",
            Multiselect = false
        };

        if (dialog.ShowDialog() != true) return;
        await LoadZipFileAsync(dialog.FileName);
    }

    public async Task LoadZipFileAsync(string zipPath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath)) return;

        IsParsingZip = true;
        ZipErrorMessage = null;
        DetectedZipGames.Clear();

        try
        {
            var archive = await _archiveParser.ParseAsync(zipPath, CancellationToken.None).ConfigureAwait(true);
            if (archive.Games.Count == 0)
            {
                ZipErrorMessage = Localize("ZipNoGamesFound", "No games found inside the selected ZIP archive.");
                return;
            }

            PendingZipPath = zipPath;
            _pendingArchive = archive;

            foreach (var g in archive.Games)
                DetectedZipGames.Add(g);

            var mainGame = archive.Games.FirstOrDefault(g => !g.IsDlc) ?? archive.Games[0];
            ZipGameName = CleanName(mainGame.Name) ?? $"App {mainGame.AppId}";
            ZipAppId = mainGame.AppId;

            // Extract manifest date
            DateTimeOffset? manifestDate = null;
            try
            {
                using var zipStream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);
                var manifestEntry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase));
                if (manifestEntry != null && manifestEntry.LastWriteTime.Year >= 2005)
                {
                    manifestDate = manifestEntry.LastWriteTime;
                }
                else if (zip.Entries.Count > 0)
                {
                    manifestDate = zip.Entries.Max(e => e.LastWriteTime);
                }
            }
            catch { }

            ZipManifestDateFormatted = manifestDate.HasValue
                ? $"{manifestDate.Value.LocalDateTime:d MMM yyyy}"
                : "Latest Build";

            var allDepots = archive.Games
                .SelectMany(g => g.Depots.Select(d => new DepotPreviewItem(d.DepotId, g.Name ?? $"Depot {d.DepotId}", d.ManifestFileName)))
                .ToList();
            PreviewDepots = new ObservableCollection<DepotPreviewItem>(allDepots);

            var allDlcs = archive.Games
                .Where(g => g.IsDlc)
                .Select(g => new DlcPreviewItem(g.AppId, CleanName(g.Name) ?? $"DLC {g.AppId}"))
                .ToList();
            PreviewDlcs = new ObservableCollection<DlcPreviewItem>(allDlcs);

            var defaultRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "BlueStar", "games");
            ZipInstallPath = PathHelper.EnsureGameSubfolder(defaultRoot, ZipGameName);
            ZipHeaderImageUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{ZipAppId}/header.jpg";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse ZIP archive");
            ZipErrorMessage = string.Format(Localize("ZipReadErrorFormat", "Error reading ZIP archive: {0}"), ex.Message);
        }
        finally
        {
            IsParsingZip = false;
        }
    }

    [RelayCommand]
    public async Task ConfirmZipImportAsync()
    {
        if (_pendingArchive == null || string.IsNullOrWhiteSpace(PendingZipPath))
        {
            ZipErrorMessage = Localize("ZipSelectValidFirst", "Please select a valid ZIP archive first.");
            return;
        }

        IsLoading = true;
        try
        {
            var mainGame = _pendingArchive.Games.FirstOrDefault(g => !g.IsDlc) ?? _pendingArchive.Games[0];
            var finalName = string.IsNullOrWhiteSpace(ZipGameName) ? (CleanName(mainGame.Name) ?? $"App {mainGame.AppId}") : ZipGameName.Trim();
            var installPath = string.IsNullOrWhiteSpace(ZipInstallPath)
                ? PathHelper.EnsureGameSubfolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar", "games"), finalName)
                : ZipInstallPath;

            var engine = await _engineDetector.DetectEngineAsync(installPath, CancellationToken.None).ConfigureAwait(true);

            GameMetadata? meta = null;
            if (_metadataProvider != null && ZipAppId > 0)
            {
                try
                {
                    meta = await _metadataProvider.GetMetadataAsync(ZipAppId, CancellationToken.None).ConfigureAwait(true);
                }
                catch { }
            }

            var newInstance = new GameInstance
            {
                Name = finalName,
                AppId = ZipAppId,
                InstallPath = installPath,
                SourceArchivePath = PendingZipPath,
                Status = InstanceStatus.NotInstalled,
                Metadata = meta,
                Engine = engine,
                Depots = _pendingArchive.Games.SelectMany(g => g.Depots.Select(d => new DepotInfo
                {
                    DepotId = d.DepotId,
                    ManifestId = d.ManifestId,
                    SizeBytes = d.SizeBytes,
                    DepotKey = g.DepotKey,
                    Name = d.Name ?? (g.IsDlc ? $"{CleanName(g.Name)} Depot" : "Base Game Content"),
                    Category = d.Category,
                    Platform = d.Platform,
                    Architecture = d.Architecture,
                    IsSharedDepot = false
                })).DistinctBy(d => d.DepotId).ToList().AsReadOnly(),
                Dlcs = _pendingArchive.Games.Where(g => g.IsDlc).Select(dlc => new DlcInfo
                {
                    AppId = dlc.AppId,
                    Name = CleanName(dlc.Name) ?? $"DLC {dlc.AppId}",
                    Category = "DLC",
                    Platform = dlc.Depots.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Platform))?.Platform ?? "Universal",
                    Depots = dlc.Depots.Select(d => new DepotInfo
                    {
                        DepotId = d.DepotId,
                        ManifestId = d.ManifestId,
                        SizeBytes = d.SizeBytes,
                        DepotKey = dlc.DepotKey,
                        Name = d.Name ?? $"{CleanName(dlc.Name)} Depot",
                        Category = "DLC",
                        Platform = d.Platform,
                        Architecture = d.Architecture,
                        IsSharedDepot = false
                    }).ToList().AsReadOnly(),
                    IsInstalled = false
                }).ToList().AsReadOnly()
            };

            var created = await _instanceManager.CreateAsync(newInstance, CancellationToken.None).ConfigureAwait(true);
            ExtractManifestsToInstanceStorage(PendingZipPath, created.Id);

            _notificationService?.ShowSuccess(
                Localize("DepotInstanceImportedTitle", "Depot Instance Imported"),
                string.Format(Localize("DepotInstanceReadyToDownloadFormat", "{0} is ready to download and configure."), created.Name));
            IsZipImportModalOpen = false;
            await LoadDashboardDataAsync();
            OnManageInstanceRequested?.Invoke(created);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import ZIP archive");
            ZipErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // MODAL 3: EXISTING FOLDER IMPORT
    // ═══════════════════════════════════════════════════════════════

    [RelayCommand]
    public void OpenFolderImportModal()
    {
        IsImportMenuOpen = false;
        IsFolderImportModalOpen = true;
        FolderPath = string.Empty;
        FolderGameName = string.Empty;
        FolderAppId = 0;
        FolderExecutablePath = string.Empty;
        FolderEngine = null;
        FolderHeaderImageUrl = null;
        FolderErrorMessage = null;
    }

    [RelayCommand]
    public void CloseFolderImportModal()
    {
        IsFolderImportModalOpen = false;
    }

    [RelayCommand]
    public async Task BrowseFolderAsync()
    {
        var dialog = new OpenFolderDialog
        {
            Title = Localize("SelectGameFolderDialogTitle", "Select Game Folder")
        };

        if (dialog.ShowDialog() != true) return;
        await LoadFolderAsync(dialog.FolderName);
    }

    [RelayCommand]
    public void BrowseFolderExecutable()
    {
        var dialog = new OpenFileDialog
        {
            Title = Localize("SelectGameExecutableDialogTitle", "Select Game Executable"),
            Filter = "Executable Files (*.exe)|*.exe|All Files (*.*)|*.*",
            InitialDirectory = Directory.Exists(FolderPath) ? FolderPath : null
        };

        if (dialog.ShowDialog() == true)
        {
            FolderExecutablePath = dialog.FileName;
        }
    }

    // ── Steam Search Sub-Modal for Folder ──

    [RelayCommand]
    public async Task OpenSteamSearchModalAsync()
    {
        SteamSearchStoreQuery = !string.IsNullOrWhiteSpace(FolderGameName) ? FolderGameName : "";
        IsSteamSearchModalOpen = true;
        if (!string.IsNullOrWhiteSpace(SteamSearchStoreQuery))
        {
            await SearchSteamStoreAsync();
        }
    }

    [RelayCommand]
    public void CloseSteamSearchModal()
    {
        IsSteamSearchModalOpen = false;
    }

    [RelayCommand]
    public async Task SearchSteamStoreAsync()
    {
        if (string.IsNullOrWhiteSpace(SteamSearchStoreQuery) || _metadataProvider == null)
            return;

        IsSearchingSteamStore = true;
        try
        {
            var results = await _metadataProvider.SearchStoreAsync(SteamSearchStoreQuery, CancellationToken.None).ConfigureAwait(true);
            SteamStoreSearchResults = new ObservableCollection<SteamStoreSearchItem>(results);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to search Steam Store");
        }
        finally
        {
            IsSearchingSteamStore = false;
        }
    }

    [RelayCommand]
    public void SelectSteamSearchResult(SteamStoreSearchItem? item)
    {
        if (item == null) return;
        FolderAppId = item.AppId;
        FolderGameName = item.Name;
        FolderHeaderImageUrl = item.HeaderImageUrl;
        IsSteamSearchModalOpen = false;
    }

    partial void OnFolderAppIdChanged(uint value)
    {
        if (value > 0 && value != 480)
        {
            FolderHeaderImageUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{value}/header.jpg";
        }
        else
        {
            FolderHeaderImageUrl = null;
        }
    }

    public async Task LoadFolderAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

        IsScanningFolder = true;
        FolderErrorMessage = null;
        FolderPath = folder;

        try
        {
            var folderName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            FolderGameName = folderName;

            var engine = await _engineDetector.DetectEngineAsync(folder, CancellationToken.None).ConfigureAwait(true);
            FolderEngine = engine;

            var exe = _engineDetector.FindPrimaryExecutable(folder, folderName);
            FolderExecutablePath = exe ?? string.Empty;

            var detectedAppId = await PathHelper.DetectSteamAppIdFromFolderAsync(folder).ConfigureAwait(true);
            if (detectedAppId == 0 || detectedAppId == 480)
            {
                // Auto-search Steam by folderName
                if (_metadataProvider != null)
                {
                    try
                    {
                        var searchRes = await _metadataProvider.SearchStoreAsync(folderName, CancellationToken.None).ConfigureAwait(true);
                        if (searchRes.Count > 0)
                        {
                            detectedAppId = searchRes[0].AppId;
                            if (!string.IsNullOrWhiteSpace(searchRes[0].Name))
                            {
                                FolderGameName = searchRes[0].Name;
                            }
                        }
                    }
                    catch { }
                }
            }

            FolderAppId = detectedAppId;
            FolderHeaderImageUrl = detectedAppId > 0 && detectedAppId != 480
                ? $"https://cdn.cloudflare.steamstatic.com/steam/apps/{detectedAppId}/header.jpg"
                : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to inspect game folder");
            FolderErrorMessage = string.Format(Localize("FolderReadErrorFormat", "Error reading folder: {0}"), ex.Message);
        }
        finally
        {
            IsScanningFolder = false;
        }
    }

    [RelayCommand]
    public async Task ConfirmFolderImportAsync()
    {
        if (string.IsNullOrWhiteSpace(FolderPath) || !Directory.Exists(FolderPath))
        {
            FolderErrorMessage = Localize("FolderSelectValidFirst", "Please select a valid game folder first.");
            return;
        }

        if (string.IsNullOrWhiteSpace(FolderGameName))
        {
            FolderErrorMessage = Localize("FolderProvideValidName", "Please provide a valid game name.");
            return;
        }

        IsLoading = true;
        try
        {
            GameMetadata? meta = null;
            if (_metadataProvider != null && FolderAppId > 0)
            {
                try
                {
                    meta = await _metadataProvider.GetMetadataAsync(FolderAppId, CancellationToken.None).ConfigureAwait(true);
                }
                catch { }
            }

            var newInstance = new GameInstance
            {
                Name = FolderGameName.Trim(),
                AppId = FolderAppId,
                InstallPath = FolderPath,
                ExecutablePath = File.Exists(FolderExecutablePath) ? FolderExecutablePath : null,
                Engine = FolderEngine,
                Status = File.Exists(FolderExecutablePath) ? InstanceStatus.Ready : InstanceStatus.NotInstalled,
                Metadata = meta,
                Origin = InstanceOrigin.ImportedFolder
            };

            var created = await _instanceManager.CreateAsync(newInstance, CancellationToken.None).ConfigureAwait(true);
            _notificationService?.ShowSuccess(
                Localize("FolderInstanceAddedTitle", "Folder Instance Added"),
                string.Format(Localize("FolderInstanceConfiguredFormat", "{0} configured successfully."), created.Name));
            IsFolderImportModalOpen = false;
            await LoadDashboardDataAsync();
            OnManageInstanceRequested?.Invoke(created);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to confirm folder import");
            FolderErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public static void OpenSteamDb(SearchResult? result)
    {
        if (result == null || result.AppId == 0) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = result.SteamDbUrl,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void UpdateActiveDownload()
    {
        CurrentActiveDownload = _downloadQueueManager.Queue.FirstOrDefault(j => j.IsActive);
    }

    [RelayCommand]
    private void NavigateTo(string targetPage)
    {
        OnNavigateRequested?.Invoke(targetPage);
    }

    [RelayCommand]
    private void ManageInstance(GameInstance instance)
    {
        OnManageInstanceRequested?.Invoke(instance);
    }

    [RelayCommand]
    private void CheckDepotBoxUpdates(GameInstance? instance)
    {
        if (instance == null) return;
        if (instance.Origin == InstanceOrigin.Steam) return;

        if (OnManageInstanceRequestedWithUpdate != null)
        {
            OnManageInstanceRequestedWithUpdate.Invoke(instance, true);
        }
        else
        {
            OnManageInstanceRequested?.Invoke(instance);
        }
    }

    [RelayCommand]
    private async Task PlayInstanceAsync(GameInstance instance)
    {
        if (instance == null) return;
        _logger.LogInformation("Launching instance {Name} from Dashboard", instance.Name);
        var result = await _gameLauncher.LaunchAsync(instance, null, CancellationToken.None).ConfigureAwait(true);
        if (!result.Success)
        {
            _logger.LogWarning("Launch failed: {Message}", result.Message);
        }
    }

    private static void SyncRecentInstancesInPlace(
        ObservableCollection<GameInstance> collection,
        IReadOnlyList<GameInstance> target)
    {
        static bool VisualMatches(GameInstance a, GameInstance b) =>
            a.Id == b.Id
            && a.Name == b.Name
            && a.Status == b.Status
            && a.TotalPlayTime == b.TotalPlayTime
            && a.LastPlayedAt == b.LastPlayedAt
            && a.CreatedAt == b.CreatedAt
            && a.HasUpdateAvailable == b.HasUpdateAvailable
            && a.FeaturedImageUrl == b.FeaturedImageUrl
            && a.HeaderImageUrl == b.HeaderImageUrl
            && a.Origin == b.Origin;

        for (int i = 0; i < target.Count; i++)
        {
            var desired = target[i];
            if (i < collection.Count)
            {
                if (collection[i].Id == desired.Id)
                {
                    if (!VisualMatches(collection[i], desired))
                        collection[i] = desired;
                    continue;
                }

                int existingIdx = -1;
                for (int j = i + 1; j < collection.Count; j++)
                {
                    if (collection[j].Id == desired.Id)
                    {
                        existingIdx = j;
                        break;
                    }
                }

                if (existingIdx > i)
                {
                    collection.Move(existingIdx, i);
                    if (!VisualMatches(collection[i], desired))
                        collection[i] = desired;
                }
                else
                {
                    bool neededLater = false;
                    for (int k = i + 1; k < target.Count; k++)
                    {
                        if (target[k].Id == collection[i].Id)
                        {
                            neededLater = true;
                            break;
                        }
                    }

                    if (neededLater)
                        collection.Insert(i, desired);
                    else
                        collection[i] = desired;
                }
            }
            else
            {
                collection.Add(desired);
            }
        }

        while (collection.Count > target.Count)
        {
            collection.RemoveAt(collection.Count - 1);
        }
    }

    /// <summary>
    /// Releases all event subscriptions and cancels active operations.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        try
        {
            lock (_instancesDebounceLock)
            {
                _instancesDebounceCts?.Cancel();
                _instancesDebounceCts?.Dispose();
                _instancesDebounceCts = null;
            }
            _cts.Cancel();
            _cts.Dispose();
        }
        catch { }

        if (_settingsService != null && _settingsChangedHandler != null)
        {
            _settingsService.SettingsChanged -= _settingsChangedHandler;
        }

        _downloadQueueManager.Queue.CollectionChanged -= _queueCollectionChangedHandler;
        _instanceManager.InstancesChanged -= OnInstancesChanged;
    }
}
