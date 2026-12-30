using BlueStar.App.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Instance;
using BlueStar.Infrastructure.Platforms;
using BlueStar.Infrastructure.Steam;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace BlueStar.App.ViewModels;

/// <summary>
/// ViewModel for the instance library view with search, compact dropdown filters, and unified expandable Add Instance modal.
/// </summary>
public partial class LibraryViewModel : ObservableObject, ISharedViewModel, IDisposable
{
    private readonly IInstanceManager _instanceManager;
    private readonly IDepotBoxArchiveParser _archiveParser;
    private readonly IMetadataProvider? _metadataProvider;
    private readonly IEngineDetector _engineDetector;
    private readonly IGameLauncher _gameLauncher;
    private readonly ITagsService? _tagsService;
    private readonly IDepotBoxApiClient? _depotBoxApiClient;
    private readonly IBackgroundTaskService? _backgroundTaskService;
    private readonly ISteamStatusService? _steamStatusService;
    private readonly INotificationService? _notificationService;
    private readonly ILocalizationService? _localizationService;
    private readonly BlueStar.Infrastructure.Storage.AppSettingsService? _appSettingsService;
    private readonly ILogger<LibraryViewModel> _logger;
    private readonly SynchronizationContext _uiContext;
    private readonly CancellationTokenSource _cts = new();
    private bool _isDisposed;
    private long _instancesRefreshSequence;

    [ObservableProperty]
    private int _columnCount = 0;

    [ObservableProperty]
    private int _responsiveColumnCount = 5;

    [ObservableProperty]
    private int _largeColumnCount = 3;

    // Three modes: 0 = list (default), -1 = compact grid, 3 = large cards. Older files may hold 4 or 5 (large cards).
    public int EffectiveColumnCount => ColumnCount switch { -1 => ResponsiveColumnCount, 0 => 1, _ => LargeColumnCount };
    public bool IsListLayout => ColumnCount == 0;
    public bool IsPosterGridLayout => ColumnCount == -1;
    public bool IsLargeCardLayout => ColumnCount != 0 && ColumnCount != -1;

    private static int NormalizeMode(int saved) => saved is -1 or 0 ? saved : 3;

    private static int ModeOf(string? variant) => variant switch { "compact" => -1, "list" => 0, "large" => 3, _ => int.MinValue };

    private void OnPageLayoutChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PageLayoutState.Library)) return;
        var mode = ModeOf(PageLayoutState.Current.Library);
        if (mode == int.MinValue || mode == ColumnCount) return;
        _uiContext.Post(_ => { ColumnCount = mode; _ = _appSettingsService?.SetInstancesColumnCountAsync(mode); }, null);
    }

    partial void OnColumnCountChanged(int value)
    {
        foreach (var card in FilteredInstances) card.LayoutMode = value;
        OnPropertyChanged(nameof(EffectiveColumnCount));
        OnPropertyChanged(nameof(IsCompactGrid));
        OnPropertyChanged(nameof(IsListLayout));
        OnPropertyChanged(nameof(IsPosterGridLayout));
        OnPropertyChanged(nameof(IsLargeCardLayout));
    }

    [ObservableProperty]
    private ObservableCollection<GameInstance> _instances = [];

    [ObservableProperty]
    private ObservableCollection<InstanceCardItem> _filteredInstances = [];

    [ObservableProperty]
    private string _searchFilter = string.Empty;

    // ── Dropdown Filters State ──
    [ObservableProperty]
    private string _selectedEngineFilter = "All";

    [ObservableProperty]
    private string _selectedStatusFilter = "All";

    [ObservableProperty]
    private string _selectedSort = "Recent";

    [ObservableProperty]
    private bool _isSortAscending = false;

    [ObservableProperty]
    private string _selectedGroupFilter = "All";

    [ObservableProperty]
    private bool _isSortDropdownOpen;

    [ObservableProperty]
    private bool _isGroupDropdownOpen;

    [ObservableProperty]
    private bool _isFilterDropdownOpen;

    public string SelectedSortDisplayName => SelectedSort switch
    {
        "Alphabetical" => Res("SortName", "Name"),
        "Recent" => Res("SortLastPlayed", "Last played"),
        "PlayTime" => Res("SortHoursPlayed", "Hours played"),
        "Oldest" => Res("SortDateCreated", "Date created"),
        "AlphabeticalDesc" => Res("SortDateModified", "Date modified"),
        "Loader" => Res("SortLoader", "Loader"),
        "GameVersion" => Res("SortGameVersion", "Game version"),
        _ => Res("SortName", "Name")
    };

    private static string Res(string key, string fallback) =>
        Application.Current?.TryFindResource("String_" + key) is string { Length: > 0 } text ? text : fallback;

    partial void OnFilteredInstancesChanged(ObservableCollection<InstanceCardItem> value) => OnPropertyChanged(nameof(GamesCountText));

    public string GamesCountText => string.Format(Res("GamesCount", "{0} games"), FilteredInstances.Count);

    public string SelectedGroupDisplayName => string.IsNullOrWhiteSpace(SelectedGroupFilter) || SelectedGroupFilter == "All"
        ? Res("CustomGroup", "Custom group")
        : SelectedGroupFilter;

    public bool HasActiveFilter => SelectedEngineFilter != "All" || SelectedStatusFilter != "All";

    [ObservableProperty]
    private bool _isCreateGroupOpen;

    [ObservableProperty]
    private string _newGroupName = "Group 1";

    [ObservableProperty]
    private ObservableCollection<string> _customGroups = new();

    [ObservableProperty]
    private ObservableCollection<GroupItemSelection> _groupSelectableInstances = new();

    private readonly Dictionary<string, HashSet<Guid>> _groupMemberships = new();

    public ObservableCollection<Guid> SelectedGroupInstanceIds { get; } = new();

    // ── Instance Selection & Bulk Action Mode ──
    [ObservableProperty]
    private bool _isSelectionModeActive;

    [ObservableProperty]
    private int _selectedInstancesCount;

    [ObservableProperty]
    private bool _hasSelectedInstances;

    [ObservableProperty]
    private bool _isBulkDeleteModalOpen;

    [ObservableProperty]
    private bool _isDeletingBulkInstances;

    private readonly HashSet<Guid> _selectedInstanceIds = new();

    public string SelectedInstancesCountText
    {
        get
        {
            var count = SelectedInstancesCount;
            if (Application.Current?.TryFindResource("String_SelectedInstancesCount") is string format)
            {
                try
                {
                    return string.Format(format, count);
                }
                catch
                {
                    return $"{count} selected";
                }
            }
            return $"{count} selected";
        }
    }

    public string BulkDeleteModalSubtitle
    {
        get
        {
            var count = SelectedInstancesCount;
            if (Application.Current?.TryFindResource("String_BulkDeleteModalSubtitle") is string format)
            {
                try
                {
                    return string.Format(format, count);
                }
                catch
                {
                    return $"How would you like to delete the {count} selected instances?";
                }
            }
            return $"How would you like to delete the {count} selected instances?";
        }
    }

    partial void OnIsSelectionModeActiveChanged(bool value)
    {
        if (!value)
        {
            ClearSelection();
        }
    }

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string? _errorMessage;

    // ── Unified Add Game Instance Modal State (Multi-step with Expandable Views) ──
    [ObservableProperty]
    private bool _isAddInstanceModalOpen;

    [ObservableProperty]
    private string _addModalStep = "SelectSource"; // "SelectSource", "Steam", "Zip", "Folder"

    // 1. Steam Sub-View
    [ObservableProperty]
    private bool _isScanningSteam;

    [ObservableProperty]
    private string _steamSearchQuery = string.Empty;

    [ObservableProperty]
    private string? _steamScanError;

    [ObservableProperty]
    private ObservableCollection<InstalledSteamGame> _installedSteamGames = [];

    private readonly List<InstalledSteamGame> _allDetectedSteamGames = [];

    // Steam duplicate check & imported trackers
    [ObservableProperty]
    private bool _isDuplicateSteamPromptOpen;

    [ObservableProperty]
    private InstalledSteamGame? _duplicateSteamGame;

    [ObservableProperty]
    private ObservableCollection<uint> _importedSteamAppIds = [];

    // 1b. Epic Games & Microsoft Store Platform Sub-View
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEpicPlatformImport))]
    [NotifyPropertyChangedFor(nameof(IsMicrosoftPlatformImport))]
    private InstanceOrigin _platformImportOrigin = InstanceOrigin.EpicGames;

    public bool IsEpicPlatformImport => PlatformImportOrigin == InstanceOrigin.EpicGames;
    public bool IsMicrosoftPlatformImport => PlatformImportOrigin == InstanceOrigin.MicrosoftStore;

    [ObservableProperty]
    private bool _isScanningPlatform;

    [ObservableProperty]
    private string _platformSearchQuery = string.Empty;

    [ObservableProperty]
    private string? _platformScanError;

    [ObservableProperty]
    private ObservableCollection<PlatformImportGameItem> _installedPlatformGames = [];

    private readonly List<PlatformImportGameItem> _allDetectedPlatformGames = [];

    [ObservableProperty]
    private bool _isDuplicatePlatformPromptOpen;

    [ObservableProperty]
    private PlatformImportGameItem? _duplicatePlatformGame;

    // 2. Depot ZIP Sub-View
    [ObservableProperty]
    private bool _isParsingZip;

    [ObservableProperty]
    private string? _pendingZipPath;

    [ObservableProperty]
    private string _previewGameName = string.Empty;

    [ObservableProperty]
    private uint _previewAppId;

    [ObservableProperty]
    private EngineInfo? _previewEngine;

    [ObservableProperty]
    private string _previewManifestDateFormatted = "Unknown";

    [ObservableProperty]
    private int _previewDepotsCount;

    [ObservableProperty]
    private int _previewDlcsCount;

    [ObservableProperty]
    private bool _isDepotsListExpanded;

    [ObservableProperty]
    private bool _isDlcsListExpanded;

    [ObservableProperty]
    private ObservableCollection<DepotPreviewItem> _previewDepots = [];

    [ObservableProperty]
    private ObservableCollection<DlcPreviewItem> _previewDlcs = [];

    [ObservableProperty]
    private string _previewInstallPath = string.Empty;

    [ObservableProperty]
    private string _previewHeaderImageUrl = string.Empty;

    [ObservableProperty]
    private string? _zipErrorMessage;

    private DepotBoxArchive? _pendingArchive;

    // 3. Existing Folder Sub-View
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

    // 4. Steam Search Sub-Modal for Folder Import
    [ObservableProperty]
    private bool _isSteamSearchModalOpen;

    [ObservableProperty]
    private string _steamSearchStoreQuery = string.Empty;

    [ObservableProperty]
    private bool _isSearchingSteamStore;

    [ObservableProperty]
    private ObservableCollection<SteamStoreSearchItem> _steamStoreSearchResults = [];

    // ── Steam Required for Online Modal State ──
    [ObservableProperty]
    private bool _isSteamRequiredModalOpen;

    [ObservableProperty]
    private bool _isStartingSteam;

    [ObservableProperty]
    private string? _steamLaunchStatusText;

    [ObservableProperty]
    private GameInstance? _pendingLaunchInstance;

    public Action<GameInstance>? OnManageInstanceRequested { get; set; }
    public Action<GameInstance, bool>? OnManageInstanceRequestedWithUpdate { get; set; }

    public LibraryViewModel(
        IInstanceManager instanceManager,
        IDepotBoxArchiveParser archiveParser,
        IEngineDetector engineDetector,
        IGameLauncher gameLauncher,
        ILogger<LibraryViewModel> logger,
        BlueStar.Infrastructure.Storage.AppSettingsService? appSettingsService = null,
        IMetadataProvider? metadataProvider = null,
        ITagsService? tagsService = null,
        IDepotBoxApiClient? depotBoxApiClient = null,
        IBackgroundTaskService? backgroundTaskService = null,
        ISteamStatusService? steamStatusService = null,
        INotificationService? notificationService = null,
        ILocalizationService? localizationService = null)
    {
        _instanceManager = instanceManager;
        _archiveParser = archiveParser;
        _engineDetector = engineDetector;
        _gameLauncher = gameLauncher;
        _logger = logger;
        _appSettingsService = appSettingsService;
        _metadataProvider = metadataProvider;
        _tagsService = tagsService;
        _depotBoxApiClient = depotBoxApiClient;
        _backgroundTaskService = backgroundTaskService;
        _steamStatusService = steamStatusService;
        _notificationService = notificationService;
        _localizationService = localizationService;
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();

        if (_appSettingsService != null)
        {
            ColumnCount = NormalizeMode(_appSettingsService.InstancesColumnCount);
        }
        PageLayoutState.Current.PropertyChanged += OnPageLayoutChanged;

        if (_localizationService != null)
        {
            _localizationService.LanguageChanged += OnLanguageChanged;
        }

        _gameLauncher.RunningStateChanged += OnRunningStateChanged;
        _instanceManager.InstancesChanged += OnInstancesChanged;

        _ = LoadInstancesAsync();
    }

    private void OnInstancesChanged(object? sender, EventArgs e)
    {
        if (_isDisposed) return;
        long seq = Interlocked.Increment(ref _instancesRefreshSequence);
        Action refreshAction = async () =>
        {
            if (_isDisposed) return;
            try
            {
                var all = await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(true);
                if (seq != Interlocked.Read(ref _instancesRefreshSequence)) return;
                var sanitized = all.Select(i =>
                {
                    var status = i.Status;
                    if (status != InstanceStatus.NotInstalled && _gameLauncher.IsRunning(i.Id))
                    {
                        status = InstanceStatus.Running;
                    }
                    else if (status == InstanceStatus.NotInstalled && !string.IsNullOrWhiteSpace(i.InstallPath) && Directory.Exists(i.InstallPath))
                    {
                        bool hasDepots = i.Depots.Count > 0;
                        bool allDepotsDownloaded = hasDepots && i.Depots.All(d => d.IsDownloaded);
                        bool hasExe = !string.IsNullOrWhiteSpace(i.ExecutablePath) && File.Exists(i.ExecutablePath);

                        if (allDepotsDownloaded || hasExe)
                        {
                            status = InstanceStatus.Ready;
                        }
                    }

                    return i with
                    {
                        Name = CleanName(i.Name) ?? i.Name,
                        Status = status,
                        Dlcs = i.Dlcs.Select(d => d with { Name = CleanName(d.Name) ?? d.Name }).ToList().AsReadOnly()
                    };
                }).ToList();

                Instances = new ObservableCollection<GameInstance>(sanitized);
                ApplyFilters();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to refresh instances on InstancesChanged event");
            }
        };

        if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
        {
            App.Current.Dispatcher.InvokeAsync(refreshAction);
        }
        else
        {
            _uiContext.Post(_ => refreshAction(), null);
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_isDisposed) return;
        Action action = () =>
        {
            if (_isDisposed) return;
            OnPropertyChanged(nameof(SelectedSortDisplayName));
            OnPropertyChanged(nameof(SelectedGroupDisplayName));
            OnPropertyChanged(nameof(GamesCountText));
            OnPropertyChanged(nameof(SelectedInstancesCountText));
            OnPropertyChanged(nameof(BulkDeleteModalSubtitle));
        };

        if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
        {
            App.Current.Dispatcher.Invoke(action);
        }
        else
        {
            _uiContext.Post(_ => action(), null);
        }
    }

    private void OnRunningStateChanged(object? sender, (Guid InstanceId, bool IsRunning) e)
    {
        if (_isDisposed) return;
        Action action = () =>
        {
            if (_isDisposed) return;
            var inst = Instances.FirstOrDefault(i => i.Id == e.InstanceId);
            if (inst != null)
            {
                var updated = inst with { Status = e.IsRunning ? InstanceStatus.Running : InstanceStatus.Ready };
                var idx = Instances.IndexOf(inst);
                if (idx >= 0) Instances[idx] = updated;
                ApplyFilters();
            }
        };

        if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
        {
            App.Current.Dispatcher.Invoke(action);
        }
        else
        {
            _uiContext.Post(_ => action(), null);
        }
    }

    [RelayCommand]
    public void ClearSearch()
    {
        SearchFilter = string.Empty;
    }

    partial void OnSearchFilterChanged(string value) => ApplyFilters();
    partial void OnSelectedEngineFilterChanged(string value) => ApplyFilters();
    partial void OnSelectedStatusFilterChanged(string value) => ApplyFilters();
    partial void OnSelectedGroupFilterChanged(string value) => ApplyFilters();
    partial void OnSelectedSortChanged(string value) => ApplyFilters();
    partial void OnIsSortAscendingChanged(bool value) => ApplyFilters();

    public void ApplyFilters()
    {
        var rawSearch = (SearchFilter ?? string.Empty).Trim();
        var query = Instances.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(rawSearch))
        {
            query = query.Where(i =>
                (!string.IsNullOrEmpty(i.Name) && i.Name.Contains(rawSearch, StringComparison.OrdinalIgnoreCase)) ||
                i.AppId.ToString().Contains(rawSearch, StringComparison.OrdinalIgnoreCase) ||
                (i.Engine != null && !string.IsNullOrEmpty(i.Engine.Name) && i.Engine.Name.Contains(rawSearch, StringComparison.OrdinalIgnoreCase)) ||
                (i.Engine != null && !string.IsNullOrEmpty(i.Engine.DisplayText) && i.Engine.DisplayText.Contains(rawSearch, StringComparison.OrdinalIgnoreCase)) ||
                (i.Metadata != null && !string.IsNullOrEmpty(i.Metadata.Developer) && i.Metadata.Developer.Contains(rawSearch, StringComparison.OrdinalIgnoreCase)) ||
                (i.Metadata != null && !string.IsNullOrEmpty(i.Metadata.Publisher) && i.Metadata.Publisher.Contains(rawSearch, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(i.InstallPath) && i.InstallPath.Contains(rawSearch, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(SelectedGroupFilter) && SelectedGroupFilter != "All")
        {
            if (_groupMemberships.TryGetValue(SelectedGroupFilter, out var memberIds))
            {
                query = query.Where(i => memberIds.Contains(i.Id));
            }
        }

        if (SelectedEngineFilter != "All")
        {
            query = SelectedEngineFilter switch
            {
                "Unreal" => query.Where(i => i.Engine?.Type == EngineType.UnrealEngine),
                "Unity" => query.Where(i => i.Engine?.Type == EngineType.Unity),
                "Godot" => query.Where(i => i.Engine?.Type == EngineType.Godot),
                "Source" => query.Where(i => i.Engine?.Type is EngineType.Source or EngineType.Source2),
                "Other" => query.Where(i => i.Engine?.Type is not (EngineType.UnrealEngine or EngineType.Unity or EngineType.Godot or EngineType.Source or EngineType.Source2)),
                _ => query
            };
        }

        if (SelectedStatusFilter != "All")
        {
            query = SelectedStatusFilter switch
            {
                "Ready" => query.Where(i => i.Status is InstanceStatus.Ready or InstanceStatus.Running),
                "Running" => query.Where(i => i.Status == InstanceStatus.Running),
                "Downloading" => query.Where(i => i.Status == InstanceStatus.Downloading),
                "NotInstalled" => query.Where(i => i.Status == InstanceStatus.NotInstalled),
                "UpdateAvailable" => query.Where(i => i.HasUpdateAvailable),
                _ => query
            };
        }

        // Apply Sorting with Invert Direction Support
        query = SelectedSort switch
        {
            "Alphabetical" => IsSortAscending
                ? query.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                : query.OrderByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase),

            "Recent" => IsSortAscending
                ? query.OrderBy(i => i.LastPlayedAt.HasValue)
                       .ThenBy(i => i.LastPlayedAt ?? i.CreatedAt)
                : query.OrderByDescending(i => i.LastPlayedAt.HasValue)
                       .ThenByDescending(i => i.LastPlayedAt ?? i.CreatedAt)
                       .ThenByDescending(i => i.CreatedAt),

            "PlayTime" => IsSortAscending
                ? query.OrderBy(i => i.TotalPlayTime)
                : query.OrderByDescending(i => i.TotalPlayTime),

            "Oldest" => IsSortAscending
                ? query.OrderBy(i => i.CreatedAt)
                : query.OrderByDescending(i => i.CreatedAt),

            "AlphabeticalDesc" => IsSortAscending
                ? query.OrderByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase)
                : query.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase),

            "Loader" => IsSortAscending
                ? query.OrderBy(i => i.Engine?.DisplayText ?? string.Empty)
                : query.OrderByDescending(i => i.Engine?.DisplayText ?? string.Empty),

            "GameVersion" => IsSortAscending
                ? query.OrderBy(i => i.Engine?.Version ?? i.InstalledEmulatorVersion ?? string.Empty)
                : query.OrderByDescending(i => i.Engine?.Version ?? i.InstalledEmulatorVersion ?? string.Empty),

            _ => IsSortAscending
                ? query.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                : query.OrderByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase)
        };

        var cardItems = query.Select(inst =>
        {
            var tags = _tagsService != null
                ? _tagsService.GetInstanceTags(inst, inst.HasUpdateAvailable)
                : [];
            bool isSelected = _selectedInstanceIds.Contains(inst.Id);
            return new InstanceCardItem(inst, tags, isSelected) { LayoutMode = ColumnCount };
        }).ToList();

        FilteredInstances = new ObservableCollection<InstanceCardItem>(cardItems);
        UpdateSelectionCounts();
    }

    [RelayCommand]
    public async Task LoadInstancesAsync()
    {
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var all = await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(true);
            var sanitized = all.Select(i =>
            {
                var status = i.Status;
                if (status == InstanceStatus.NotInstalled && !string.IsNullOrWhiteSpace(i.InstallPath) && Directory.Exists(i.InstallPath))
                {
                    var cleanName = CleanName(i.Name) ?? i.Name;
                    var exes = ShortcutHelper.FindGameExecutables(i.InstallPath, cleanName);
                    bool hasDepots = i.Depots.Count > 0;
                    bool allDepotsDownloaded = hasDepots && i.Depots.All(d => d.IsDownloaded);
                    bool hasExes = exes.Count > 0 || (!string.IsNullOrWhiteSpace(i.ExecutablePath) && File.Exists(i.ExecutablePath));

                    if (allDepotsDownloaded || (!hasDepots && hasExes))
                    {
                        status = InstanceStatus.Ready;
                        _ = _instanceManager.UpdateAsync(i with { Status = InstanceStatus.Ready }, CancellationToken.None);
                    }
                }
                else if (_gameLauncher.IsRunning(i.Id))
                {
                    status = InstanceStatus.Running;
                }

                return i with
                {
                    Name = CleanName(i.Name) ?? i.Name,
                    Status = status,
                    Dlcs = i.Dlcs.Select(d => d with { Name = CleanName(d.Name) ?? d.Name }).ToList().AsReadOnly()
                };
            }).ToList();

            // Display instances immediately on UI thread without blocking
            Instances = new ObservableCollection<GameInstance>(sanitized);
            ApplyFilters();
            _logger.LogInformation("Loaded {Count} instances", Instances.Count);

            // Perform engine detection and metadata enrichment in background
            _ = Task.Run(async () =>
            {
                foreach (var inst in sanitized)
                {
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(inst.InstallPath) && Directory.Exists(inst.InstallPath))
                        {
                            var engine = await _engineDetector.DetectEngineAsync(inst.InstallPath, CancellationToken.None).ConfigureAwait(false);

                            if (engine != null && engine.Type != EngineType.Generic && (inst.Engine == null || inst.Engine.Type == EngineType.Generic))
                            {
                                var updated = inst with { Engine = engine };
                                await _instanceManager.UpdateAsync(updated, CancellationToken.None).ConfigureAwait(false);

                                _uiContext.Post(_ =>
                                {
                                    var existing = Instances.FirstOrDefault(x => x.Id == inst.Id);
                                    if (existing != null)
                                    {
                                        var idx = Instances.IndexOf(existing);
                                        if (idx >= 0)
                                        {
                                            Instances[idx] = updated;
                                            ApplyFilters();
                                        }
                                    }
                                }, null);
                            }
                        }
                    }
                    catch { }
                }

                await FetchMissingMetadataAsync(sanitized).ConfigureAwait(false);
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load instances");
            ErrorMessage = string.Format(Res("LoadInstancesFailedFormat", "Failed to load instances: {0}"), ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ── Dropdown Filters Commands ──
    [RelayCommand]
    public void ToggleSortDirection()
    {
        IsSortAscending = !IsSortAscending;
    }

    private DateTime _lastSortDropdownCloseTime = DateTime.MinValue;

    partial void OnIsSortDropdownOpenChanged(bool value)
    {
        if (!value) _lastSortDropdownCloseTime = DateTime.Now;
    }

    [RelayCommand]
    public void ToggleSortDropdown()
    {
        if (!IsSortDropdownOpen && (DateTime.Now - _lastSortDropdownCloseTime).TotalMilliseconds < 200) return;

        IsSortDropdownOpen = !IsSortDropdownOpen;
        if (IsSortDropdownOpen)
        {
            IsGroupDropdownOpen = false;
            IsFilterDropdownOpen = false;
        }
    }

    [RelayCommand]
    public void CloseSortDropdown() => IsSortDropdownOpen = false;

    [RelayCommand]
    public void SelectSort(string sortKey)
    {
        SelectedSort = sortKey;
        OnPropertyChanged(nameof(SelectedSortDisplayName));
        IsSortDropdownOpen = false;
        ApplyFilters();
    }

    private DateTime _lastGroupDropdownCloseTime = DateTime.MinValue;

    partial void OnIsGroupDropdownOpenChanged(bool value)
    {
        if (!value) _lastGroupDropdownCloseTime = DateTime.Now;
    }

    [RelayCommand]
    public void ToggleGroupDropdown()
    {
        if (!IsGroupDropdownOpen && (DateTime.Now - _lastGroupDropdownCloseTime).TotalMilliseconds < 200) return;

        IsGroupDropdownOpen = !IsGroupDropdownOpen;
        if (IsGroupDropdownOpen)
        {
            IsSortDropdownOpen = false;
            IsFilterDropdownOpen = false;
        }
    }

    [RelayCommand]
    public void CloseGroupDropdown() => IsGroupDropdownOpen = false;

    [RelayCommand]
    public void SelectGroup(string groupKey)
    {
        SelectedGroupFilter = groupKey;
        OnPropertyChanged(nameof(SelectedGroupDisplayName));
        IsGroupDropdownOpen = false;
        ApplyFilters();
    }

    [RelayCommand]
    public void DeleteGroup(string groupName)
    {
        if (CustomGroups.Contains(groupName))
        {
            CustomGroups.Remove(groupName);
            _groupMemberships.Remove(groupName);
            if (SelectedGroupFilter == groupName)
            {
                SelectedGroupFilter = "All";
                OnPropertyChanged(nameof(SelectedGroupDisplayName));
            }
            ApplyFilters();
        }
    }

    private DateTime _lastFilterDropdownCloseTime = DateTime.MinValue;

    partial void OnIsFilterDropdownOpenChanged(bool value)
    {
        if (!value) _lastFilterDropdownCloseTime = DateTime.Now;
    }

    [RelayCommand]
    public void ToggleFilterDropdown()
    {
        if (!IsFilterDropdownOpen && (DateTime.Now - _lastFilterDropdownCloseTime).TotalMilliseconds < 200) return;

        IsFilterDropdownOpen = !IsFilterDropdownOpen;
        if (IsFilterDropdownOpen)
        {
            IsSortDropdownOpen = false;
            IsGroupDropdownOpen = false;
        }
    }

    [RelayCommand]
    public void CloseFilterDropdown() => IsFilterDropdownOpen = false;

    [RelayCommand]
    public void SelectEngineFilter(string engine)
    {
        SelectedEngineFilter = engine;
        OnPropertyChanged(nameof(HasActiveFilter));
        ApplyFilters();
    }

    [RelayCommand]
    public void SelectStatusFilter(string status)
    {
        SelectedStatusFilter = status;
        OnPropertyChanged(nameof(HasActiveFilter));
        ApplyFilters();
    }

    [RelayCommand]
    public void ClearFilters()
    {
        SelectedEngineFilter = "All";
        SelectedStatusFilter = "All";
        OnPropertyChanged(nameof(HasActiveFilter));
        ApplyFilters();
    }

    // ── Instance Selection & Bulk Action Commands ──
    [RelayCommand]
    public void ToggleSelectionMode()
    {
        IsSelectionModeActive = !IsSelectionModeActive;
    }

    [RelayCommand]
    public void ExitSelectionMode()
    {
        IsSelectionModeActive = false;
    }

    [RelayCommand]
    public void ClearSelection()
    {
        _selectedInstanceIds.Clear();
        foreach (var card in FilteredInstances)
        {
            card.IsSelected = false;
        }
        UpdateSelectionCounts();
    }

    [RelayCommand]
    public void ToggleInstanceSelection(object? item)
    {
        if (!IsSelectionModeActive) return;

        var card = item as InstanceCardItem;
        if (card == null) return;

        if (_selectedInstanceIds.Contains(card.Id))
        {
            _selectedInstanceIds.Remove(card.Id);
            card.IsSelected = false;
        }
        else
        {
            _selectedInstanceIds.Add(card.Id);
            card.IsSelected = true;
        }

        foreach (var c in FilteredInstances.Where(x => x.Id == card.Id))
        {
            c.IsSelected = card.IsSelected;
        }

        UpdateSelectionCounts();
    }

    private void UpdateSelectionCounts()
    {
        SelectedInstancesCount = _selectedInstanceIds.Count;
        HasSelectedInstances = SelectedInstancesCount > 0;
        OnPropertyChanged(nameof(SelectedInstancesCountText));
        OnPropertyChanged(nameof(BulkDeleteModalSubtitle));
    }

    [RelayCommand]
    public void OpenBulkDeleteModal()
    {
        if (SelectedInstancesCount > 0)
        {
            IsBulkDeleteModalOpen = true;
        }
    }

    [RelayCommand]
    public void CloseBulkDeleteModal()
    {
        if (!IsDeletingBulkInstances)
        {
            IsBulkDeleteModalOpen = false;
        }
    }

    [RelayCommand]
    public async Task ConfirmBulkDeleteInstancesAsync(string deleteFilesOption)
    {
        if (SelectedInstancesCount == 0 || IsDeletingBulkInstances) return;

        bool deleteFiles = string.Equals(deleteFilesOption, "true", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(deleteFilesOption, "with_data", StringComparison.OrdinalIgnoreCase);

        IsDeletingBulkInstances = true;
        try
        {
            var idsToDelete = _selectedInstanceIds.ToList();
            var instancesToDelete = Instances.Where(i => idsToDelete.Contains(i.Id)).ToList();

            foreach (var inst in instancesToDelete)
            {
                if (deleteFiles && !string.IsNullOrWhiteSpace(inst.InstallPath) && Directory.Exists(inst.InstallPath))
                {
                    try
                    {
                        var fullPath = Path.GetFullPath(inst.InstallPath);
                        var root = Path.GetPathRoot(fullPath);

                        // Safety guard: do not delete root of drive or short paths
                        if (!string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase) && fullPath.Length > 4)
                        {
                            _logger.LogInformation("Deleting game install directory on disk: {Path}", fullPath);
                            Directory.Delete(fullPath, recursive: true);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to delete files for instance {Name} at {Path}", inst.Name, inst.InstallPath);
                    }
                }

                try
                {
                    await _instanceManager.DeleteAsync(inst.Id, CancellationToken.None).ConfigureAwait(true);
                    _logger.LogInformation("Deleted instance {Name} ({Id}) from BlueStar (DeletedFiles={DeletedFiles})", inst.Name, inst.Id, deleteFiles);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to delete instance {Name} ({Id})", inst.Name, inst.Id);
                }
            }

            foreach (var inst in instancesToDelete)
            {
                Instances.Remove(inst);
            }

            var countDeleted = instancesToDelete.Count;
            ExitSelectionMode();
            ApplyFilters();
            IsBulkDeleteModalOpen = false;

            _notificationService?.ShowSuccess(
                Res("InstancesDeletedTitle", "Instances Deleted"),
                string.Format(Res("InstancesDeletedCountFormat", "{0} instance(s) removed successfully."), countDeleted));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed during bulk deletion of instances");
            ErrorMessage = string.Format(Res("BulkDeleteFailedFormat", "Bulk delete failed: {0}"), ex.Message);
        }
        finally
        {
            IsDeletingBulkInstances = false;
        }
    }

    public int SelectedGroupInstancesCount => GroupSelectableInstances.Count(g => g.IsSelected);
    public bool HasSelectedGroupInstances => SelectedGroupInstancesCount > 0;
    public string SelectedGroupCountText => SelectedGroupInstancesCount > 0
        ? string.Format(Res("SelectedCountFormat", "{0} selected"), SelectedGroupInstancesCount)
        : string.Empty;

    [RelayCommand]
    public void OpenCreateGroup()
    {
        NewGroupName = $"Group {CustomGroups.Count + 1}";
        GroupSelectableInstances = new ObservableCollection<GroupItemSelection>(
            Instances.Select(i => new GroupItemSelection { Instance = i, IsSelected = false }));
        IsCreateGroupOpen = true;
        IsGroupDropdownOpen = false;
        OnPropertyChanged(nameof(SelectedGroupInstancesCount));
        OnPropertyChanged(nameof(HasSelectedGroupInstances));
        OnPropertyChanged(nameof(SelectedGroupCountText));
    }

    [RelayCommand]
    public void CloseCreateGroup() => IsCreateGroupOpen = false;

    [RelayCommand]
    public void ToggleGroupItemSelection(GroupItemSelection item)
    {
        if (item != null)
        {
            item.IsSelected = !item.IsSelected;
            OnPropertyChanged(nameof(SelectedGroupInstancesCount));
            OnPropertyChanged(nameof(HasSelectedGroupInstances));
            OnPropertyChanged(nameof(SelectedGroupCountText));
        }
    }

    [RelayCommand]
    public void SaveNewGroup()
    {
        var name = (NewGroupName ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(name))
        {
            if (!CustomGroups.Contains(name))
            {
                CustomGroups.Add(name);
            }
            var selectedIds = GroupSelectableInstances.Where(x => x.IsSelected).Select(x => x.Instance.Id).ToHashSet();
            _groupMemberships[name] = selectedIds;
            SelectedGroupFilter = name;
            OnPropertyChanged(nameof(SelectedGroupDisplayName));
        }
        IsCreateGroupOpen = false;
        ApplyFilters();
    }

    // ── Unified Add Game Instance Modal Handlers ──

    public Action<string>? OnDelegateImportStep { get; set; }

    [RelayCommand]
    public void OpenAddInstanceModal(string? step = "SelectSource")
    {
        var normalized = string.IsNullOrWhiteSpace(step) ? "SelectSource" : step;
        if (normalized != "SelectSource" && OnDelegateImportStep != null)
        {
            IsAddInstanceModalOpen = false;
            IsSortDropdownOpen = false;
            IsGroupDropdownOpen = false;
            IsFilterDropdownOpen = false;
            OnDelegateImportStep(normalized);
            return;
        }

        AddModalStep = normalized;
        IsAddInstanceModalOpen = true;
        IsSortDropdownOpen = false;
        IsGroupDropdownOpen = false;
        IsFilterDropdownOpen = false;

        if (AddModalStep == "Steam")
        {
            _ = OpenSteamStepAsync();
        }
        else if (AddModalStep == "SelectSource")
        {
            ResetZipPreview();
        }
    }

    [RelayCommand]
    public void CloseAddInstanceModal()
    {
        IsAddInstanceModalOpen = false;
        AddModalStep = "SelectSource";
        ResetZipPreview();
    }

    public Action<string>? OnNavigateRequested { get; set; }

    [RelayCommand]
    public void ResetAddModal()
    {
        AddModalStep = "SelectSource";
    }

    [RelayCommand]
    public void ExplorePlatformGames()
    {
        IsAddInstanceModalOpen = false;
        OnNavigateRequested?.Invoke("Explore");
    }

    [RelayCommand]
    public void BackToAddInstanceSource()
    {
        AddModalStep = "SelectSource";
    }

    // ── 1. Steam Step ──

    partial void OnSteamSearchQueryChanged(string value) => ApplySteamFilter();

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
    public async Task OpenSteamStepAsync()
    {
        if (OnDelegateImportStep != null)
        {
            IsAddInstanceModalOpen = false;
            OnDelegateImportStep("Steam");
            return;
        }
        AddModalStep = "Steam";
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
                SteamScanError = Res("SteamNoGamesFound", "No installed Steam games detected in local library folders.");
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
            SteamScanError = string.Format(Res("SteamScanErrorFormat", "Error scanning Steam library: {0}"), ex.Message);
        }
        finally
        {
            IsScanningSteam = false;
        }
    }

    [RelayCommand]
    public async Task ImportSteamGameAsync(InstalledSteamGame? steamGame)
    {
        if (steamGame == null) return;

        // Check if duplicate instance exists
        if (Instances.Any(i => i.AppId == steamGame.AppId))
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

    /// <summary>Shared with the Linux head: engine detection, main exe, unique name, Steam metadata.</summary>
    private GameImportService Importer => new(_instanceManager, _engineDetector, _metadataProvider);

    private async Task ExecuteImportSteamGameInternalAsync(InstalledSteamGame steamGame)
    {
        IsLoading = true;
        try
        {
            var created = await Importer.ImportSteamGameAsync(steamGame, CancellationToken.None).ConfigureAwait(true);
            Instances.Add(created);
            ApplyFilters();

            if (!ImportedSteamAppIds.Contains(steamGame.AppId))
            {
                ImportedSteamAppIds.Add(steamGame.AppId);
            }

            _notificationService?.ShowSuccess(
                Res("SteamGameImportedTitle", "Steam Game Imported"),
                string.Format(Res("GameReadyInLibraryFormat", "{0} is now ready in your library!"), steamGame.Name));

            IsAddInstanceModalOpen = false;
            OnManageInstanceRequested?.Invoke(created);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import Steam game: {Name}", steamGame.Name);
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ── 1b. Epic Games & Microsoft Store Step ──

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
    public Task OpenEpicStepAsync()
    {
        if (OnDelegateImportStep != null)
        {
            IsAddInstanceModalOpen = false;
            OnDelegateImportStep("Epic");
            return Task.CompletedTask;
        }
        return OpenPlatformStepAsync(InstanceOrigin.EpicGames);
    }

    [RelayCommand]
    public Task OpenMicrosoftStepAsync()
    {
        if (OnDelegateImportStep != null)
        {
            IsAddInstanceModalOpen = false;
            OnDelegateImportStep("Microsoft");
            return Task.CompletedTask;
        }
        return OpenPlatformStepAsync(InstanceOrigin.MicrosoftStore);
    }

    private async Task OpenPlatformStepAsync(InstanceOrigin origin)
    {
        PlatformImportOrigin = origin;
        AddModalStep = "Platform";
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
                    PlatformScanError = Res("EpicNoGamesFound", "No installed Epic Games titles detected on this PC.");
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
                    PlatformScanError = Res("MicrosoftNoGamesFound", "No installed Microsoft Store / Xbox games detected on this PC.");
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
            PlatformScanError = string.Format(Res("PlatformScanErrorFormat", "Error scanning library: {0}"), ex.Message);
        }
        finally
        {
            IsScanningPlatform = false;
        }
    }

    [RelayCommand]
    public async Task ImportPlatformGameAsync(PlatformImportGameItem? game)
    {
        if (game == null) return;

        var trimmed = game.InstallLocation.TrimEnd('\\', '/');
        if (Instances.Any(i =>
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
            GameInstance created = game.Origin == InstanceOrigin.EpicGames && game.EpicGame != null
                ? await Importer.ImportEpicGameAsync(game.EpicGame, CancellationToken.None).ConfigureAwait(true)
                : await Importer.ImportMicrosoftStoreGameAsync(game.MicrosoftGame!, CancellationToken.None).ConfigureAwait(true);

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

            Instances.Add(created);
            ApplyFilters();

            var platformLabel = game.Origin == InstanceOrigin.EpicGames ? "Epic Games" : "Microsoft Store";
            _notificationService?.ShowSuccess(
                string.Format(Res("PlatformGameImportedTitleFormat", "{0} Game Imported"), platformLabel),
                string.Format(Res("GameReadyInLibraryFormat", "{0} is now ready in your library!"), created.Name));

            IsAddInstanceModalOpen = false;
            OnManageInstanceRequested?.Invoke(created);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import {Origin} game: {Name}", game.Origin, game.DisplayName);
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ── 2. Depot ZIP Step ──

    [RelayCommand]
    public void OpenZipStep()
    {
        if (OnDelegateImportStep != null)
        {
            IsAddInstanceModalOpen = false;
            OnDelegateImportStep("Zip");
            return;
        }
        AddModalStep = "Zip";
    }

    public void ResetZipPreview()
    {
        PendingZipPath = null;
        _pendingArchive = null;
        PreviewGameName = string.Empty;
        PreviewAppId = 0;
        PreviewEngine = null;
        PreviewManifestDateFormatted = "Unknown";
        PreviewDepotsCount = 0;
        PreviewDlcsCount = 0;
        IsDepotsListExpanded = false;
        IsDlcsListExpanded = false;
        PreviewDepots.Clear();
        PreviewDlcs.Clear();
        PreviewInstallPath = string.Empty;
        PreviewHeaderImageUrl = string.Empty;
        ZipErrorMessage = null;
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
            Title = Res("ImportDepotArchiveDialogTitle", "Import DepotBox Archive"),
            Filter = "ZIP Archives (*.zip)|*.zip|All Files (*.*)|*.*",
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

        try
        {
            _logger.LogInformation("Parsing DepotBox archive: {Path}", zipPath);
            var archive = await _archiveParser.ParseAsync(zipPath, CancellationToken.None).ConfigureAwait(true);
            if (archive.Games.Count == 0)
            {
                ZipErrorMessage = Res("ZipNoGamesFound", "No games found inside the selected ZIP archive.");
                return;
            }

            var mainGame = archive.Games.FirstOrDefault(g => !g.IsDlc) ?? archive.Games[0];
            var cleanMainName = CleanName(mainGame.Name) ?? $"App {mainGame.AppId}";
            var baseDir = Path.GetDirectoryName(zipPath) ?? string.Empty;

            var allExisting = await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(true);
            var existingNames = allExisting.Select(i => i.Name).ToList();
            var existingPaths = allExisting.Select(i => i.InstallPath).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();

            var uniqueName = PathHelper.GenerateUniqueInstanceName(existingNames, cleanMainName);
            var installPath = PathHelper.GenerateUniqueInstallPath(baseDir, uniqueName, existingPaths);

            var engine = await _engineDetector.DetectEngineAsync(installPath, CancellationToken.None).ConfigureAwait(true);

            // Extract manifest creation date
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

            _pendingArchive = archive;
            PendingZipPath = zipPath;
            PreviewGameName = uniqueName;
            PreviewAppId = mainGame.AppId;
            PreviewEngine = engine;
            PreviewManifestDateFormatted = manifestDate.HasValue
                ? $"{manifestDate.Value.LocalDateTime:d MMM yyyy}"
                : "Latest Build";

            var allDepots = archive.Games
                .SelectMany(g => g.Depots.Select(d => new DepotPreviewItem(d.DepotId, g.Name ?? $"Depot {d.DepotId}", d.ManifestFileName)))
                .ToList();
            PreviewDepots = new ObservableCollection<DepotPreviewItem>(allDepots);
            PreviewDepotsCount = allDepots.Count;

            var allDlcs = archive.Games
                .Where(g => g.IsDlc)
                .Select(g => new DlcPreviewItem(g.AppId, CleanName(g.Name) ?? $"DLC {g.AppId}"))
                .ToList();
            PreviewDlcs = new ObservableCollection<DlcPreviewItem>(allDlcs);
            PreviewDlcsCount = allDlcs.Count;

            PreviewInstallPath = installPath;
            PreviewHeaderImageUrl = await ResolveBannerUrlAsync(mainGame.AppId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse ZIP archive");
            ZipErrorMessage = string.Format(Res("ZipReadErrorFormat", "Error reading ZIP archive: {0}"), ex.Message);
        }
        finally
        {
            IsParsingZip = false;
        }
    }

    [RelayCommand]
    public void BrowsePreviewInstallPath()
    {
        var dialog = new OpenFolderDialog
        {
            Title = Res("SelectInstallDirDialogTitle", "Select Installation Directory"),
            InitialDirectory = Directory.Exists(PreviewInstallPath) ? PreviewInstallPath : null
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;

        // The user picks a *library root* (e.g. D:\Games), not the game folder itself.
        // Without this the game would be extracted straight into the root, mixing its files
        // with everything else already there. EnsureGameSubfolder is a no-op if the user
        // already navigated into a folder named after the game.
        var gameName = string.IsNullOrWhiteSpace(PreviewGameName) ? "Game" : PreviewGameName;
        PreviewInstallPath = PathHelper.EnsureGameSubfolder(dialog.FolderName, gameName);
    }

    [RelayCommand]
    public async Task ConfirmZipImportAsync()
    {
        if (_pendingArchive == null || string.IsNullOrWhiteSpace(PendingZipPath))
        {
            ZipErrorMessage = Res("ZipSelectValidFirst", "Please select a valid ZIP archive first.");
            return;
        }

        IsLoading = true;
        try
        {
            var instance = BuildInstanceFromArchive(_pendingArchive, PendingZipPath) with
            {
                Name = PreviewGameName,
                InstallPath = PreviewInstallPath,
                Engine = PreviewEngine
            };

            var created = await _instanceManager.CreateAsync(instance, CancellationToken.None).ConfigureAwait(true);
            ExtractManifestsToInstanceStorage(PendingZipPath, created.Id);

            Instances.Add(created);
            ApplyFilters();

            _notificationService?.ShowSuccess(
                Res("DepotInstanceImportedTitle", "Depot Instance Imported"),
                string.Format(Res("DepotInstanceReadyInLibraryFormat", "{0} is ready in your library."), created.Name));
            _logger.LogInformation("Successfully imported instance: {Name} ({AppId})", created.Name, created.AppId);
            _ = FetchMissingMetadataAsync(new List<GameInstance> { created });

            IsAddInstanceModalOpen = false;
            ResetZipPreview();
            OnManageInstanceRequested?.Invoke(created);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to confirm ZIP import");
            ZipErrorMessage = string.Format(Res("ImportFailedFormat", "Import failed: {0}"), ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ── 3. Folder Step ──

    [RelayCommand]
    public void OpenFolderStep()
    {
        if (OnDelegateImportStep != null)
        {
            IsAddInstanceModalOpen = false;
            OnDelegateImportStep("Folder");
            return;
        }
        AddModalStep = "Folder";
        FolderPath = string.Empty;
        FolderGameName = string.Empty;
        FolderAppId = 0;
        FolderExecutablePath = string.Empty;
        FolderEngine = null;
        FolderHeaderImageUrl = null;
        FolderErrorMessage = null;
    }

    [RelayCommand]
    public async Task BrowseFolderAsync()
    {
        var dialog = new OpenFolderDialog
        {
            Title = Res("SelectGameInstallFolderDialogTitle", "Select Game Installation Folder")
        };

        if (dialog.ShowDialog() != true) return;
        await LoadFolderAsync(dialog.FolderName);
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
                // Auto-search Steam by folder name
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
            _logger.LogError(ex, "Failed to inspect folder");
            FolderErrorMessage = ex.Message;
        }
        finally
        {
            IsScanningFolder = false;
        }
    }

    [RelayCommand]
    public void BrowseFolderExecutable()
    {
        var dialog = new OpenFileDialog
        {
            Title = Res("SelectGameExecutableDialogTitle", "Select Game Executable"),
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

    [RelayCommand]
    public async Task ConfirmFolderImportAsync()
    {
        if (string.IsNullOrWhiteSpace(FolderPath) || !Directory.Exists(FolderPath))
        {
            FolderErrorMessage = Res("FolderSelectValidFirst", "Please select a valid game folder first.");
            return;
        }

        IsLoading = true;
        try
        {
            // Rejects a folder already in the library; the message lands in FolderErrorMessage below.
            var created = await Importer.ImportFolderAsync(FolderPath, FolderGameName, FolderAppId, FolderExecutablePath, CancellationToken.None).ConfigureAwait(true);
            Instances.Add(created);
            ApplyFilters();

            _notificationService?.ShowSuccess(
                Res("GameFolderImportedTitle", "Game Folder Imported"),
                string.Format(Res("GameAddedToLibraryFormat", "{0} is now added to your library!"), created.Name));

            IsAddInstanceModalOpen = false;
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

    private static Task<string> ResolveBannerUrlAsync(uint appId, CancellationToken ct = default)
    {
        if (appId == 0) return Task.FromResult(string.Empty);
        return Task.FromResult($"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/header.jpg");
    }

    [RelayCommand]
    private async Task PlayInstanceAsync(object? item)
    {
        var instance = item is InstanceCardItem card ? card.Instance : item as GameInstance;
        if (instance == null) return;

        if (instance.Status == InstanceStatus.NotInstalled && instance.Origin != InstanceOrigin.Steam)
        {
            OnManageInstanceRequested?.Invoke(instance);
            return;
        }

        // Check if emulator is online and Steam is not running
        var isOnlineEmulator = (instance.EmulatorEnabled || (instance.InstalledFixLayers != null && instance.InstalledFixLayers.Count > 0)) &&
            (string.Equals(instance.EmulatorId, "refix_valve", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(instance.EmulatorId, "refix", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(instance.EmulatorId, "gamefix_online", StringComparison.OrdinalIgnoreCase) ||
             (instance.EmulatorId != null && instance.EmulatorId.Contains("online", StringComparison.OrdinalIgnoreCase)) ||
             (instance.InstalledEmulatorVersion != null && instance.InstalledEmulatorVersion.Contains("online", StringComparison.OrdinalIgnoreCase)) ||
             (instance.InstalledFixLayers != null && instance.InstalledFixLayers.Count > 0));

        if (isOnlineEmulator && _steamStatusService != null && !_steamStatusService.CurrentStatus.IsRunning)
        {
            PendingLaunchInstance = instance;
            IsSteamRequiredModalOpen = true;
            return;
        }

        await LaunchInstanceInternalAsync(instance).ConfigureAwait(true);
    }

    private static string GetResourceString(string key, string fallback)
    {
        try
        {
            if (System.Windows.Application.Current?.TryFindResource(key) is string s && !string.IsNullOrWhiteSpace(s))
                return s;
        }
        catch { }
        return fallback;
    }

    [RelayCommand]
    private async Task StartSteamAndLaunchAsync()
    {
        var inst = PendingLaunchInstance;
        if (inst == null)
        {
            IsSteamRequiredModalOpen = false;
            return;
        }

        IsStartingSteam = true;
        SteamLaunchStatusText = GetResourceString("String_SteamStartingAndWaiting", "Iniciando Steam y esperando a que cargue por completo...");

        bool steamLoaded = false;
        try
        {
            if (_steamStatusService != null)
            {
                var progress = new Progress<string>(msg =>
                {
                    SteamLaunchStatusText = msg;
                });

                steamLoaded = await _steamStatusService.LaunchAndWaitForSteamFullyLoadedAsync(
                    TimeSpan.FromSeconds(60),
                    progress,
                    CancellationToken.None).ConfigureAwait(true);
            }
            else
            {
                var steamPath = ShortcutHelper.GetSteamPath();
                if (!string.IsNullOrWhiteSpace(steamPath))
                {
                    var steamExe = Path.Combine(steamPath, "steam.exe");
                    if (File.Exists(steamExe))
                    {
                        Process.Start(new ProcessStartInfo(steamExe) { UseShellExecute = true });
                    }
                    else
                    {
                        Process.Start(new ProcessStartInfo("steam://open/main") { UseShellExecute = true });
                    }
                }
                else
                {
                    Process.Start(new ProcessStartInfo("steam://open/main") { UseShellExecute = true });
                }

                await Task.Delay(4000).ConfigureAwait(true);
                steamLoaded = true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while starting and waiting for Steam");
        }
        finally
        {
            IsStartingSteam = false;
            IsSteamRequiredModalOpen = false;
        }

        if (steamLoaded)
        {
            await LaunchInstanceInternalAsync(inst).ConfigureAwait(true);
        }
        else
        {
            _notificationService?.ShowWarning(
                GetResourceString("String_SteamRequiredModalTitle", "Steam Required"),
                GetResourceString("String_SteamNotReadyLaunch", "Steam did not finish loading in time. Make sure Steam is running before starting the game."));
        }
    }

    [RelayCommand]
    private async Task LaunchAnywayAsync()
    {
        IsSteamRequiredModalOpen = false;
        var inst = PendingLaunchInstance;
        if (inst != null)
        {
            await LaunchInstanceInternalAsync(inst).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void CloseSteamRequiredModal()
    {
        IsSteamRequiredModalOpen = false;
        PendingLaunchInstance = null;
    }

    private async Task LaunchInstanceInternalAsync(GameInstance instance)
    {
        _logger.LogInformation("Launching instance {Name}", instance.Name);
        var result = await _gameLauncher.LaunchAsync(instance, null, CancellationToken.None).ConfigureAwait(true);
        if (!result.Success)
        {
            ErrorMessage = result.Message;
        }
    }

    [RelayCommand]
    private void CheckDepotBoxUpdates(object? item)
    {
        var instance = item is InstanceCardItem card ? card.Instance : item as GameInstance;
        if (instance == null) return;
        if (instance.Origin == InstanceOrigin.Steam) return;

        if (OnManageInstanceRequestedWithUpdate != null)
        {
            OnManageInstanceRequestedWithUpdate.Invoke(instance, true);
        }
        else
        {
            ManageInstance(instance);
        }
    }

    [RelayCommand]
    private void ManageInstance(object? item)
    {
        if (IsSelectionModeActive) return;

        var instance = item is InstanceCardItem card ? card.Instance : item as GameInstance;
        if (instance != null)
        {
            OnManageInstanceRequested?.Invoke(instance);
        }
    }

    [RelayCommand]
    private void OpenFolder(object? item)
    {
        var instance = item is InstanceCardItem card ? card.Instance : item as GameInstance;
        if (instance != null && !string.IsNullOrWhiteSpace(instance.InstallPath) && Directory.Exists(instance.InstallPath))
        {
            Process.Start(new ProcessStartInfo { FileName = instance.InstallPath, UseShellExecute = true });
        }
    }

    private async Task FetchMissingMetadataAsync(List<GameInstance> list)
    {
        if (_metadataProvider is null) return;

        foreach (var instance in list)
        {
            if (instance.Metadata is not null || instance.AppId == 0) continue;

            try
            {
                var meta = await _metadataProvider.GetMetadataAsync(instance.AppId, CancellationToken.None).ConfigureAwait(false);
                if (meta is not null)
                {
                    var updated = instance with { Metadata = meta };
                    await _instanceManager.UpdateAsync(updated, CancellationToken.None).ConfigureAwait(false);

                    _uiContext.Post(_ =>
                    {
                        var idx = Instances.IndexOf(instance);
                        if (idx >= 0)
                        {
                            Instances[idx] = updated;
                            ApplyFilters();
                        }
                    }, null);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not fetch Steam metadata for AppId={AppId}", instance.AppId);
            }
        }
    }

    private static GameInstance BuildInstanceFromArchive(DepotBoxArchive archive, string zipPath)
    {
        var mainGame = archive.Games.FirstOrDefault(g => !g.IsDlc) ?? archive.Games[0];
        var cleanMainName = CleanName(mainGame.Name) ?? $"App {mainGame.AppId}";
        var baseDir = Path.GetDirectoryName(zipPath) ?? string.Empty;

        return new GameInstance
        {
            Name = cleanMainName,
            AppId = mainGame.AppId,
            InstallPath = PathHelper.EnsureGameSubfolder(baseDir, cleanMainName),
            SourceArchivePath = zipPath,
            Status = InstanceStatus.NotInstalled,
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

    [RelayCommand]
    private async Task CycleColumnCountAsync()
    {
        // Cycles: large cards (3) -> compact grid (-1) -> list (0) -> large cards
        ColumnCount = ColumnCount switch
        {
            3 => -1,
            -1 => 0,
            _ => 3
        };

        if (_appSettingsService != null)
        {
            await _appSettingsService.SetInstancesColumnCountAsync(ColumnCount).ConfigureAwait(false);
        }
    }
    /// <summary>
    /// Updates the responsive column count for the poster grid mode (-1) according to window/container width.
    /// </summary>
    public void UpdateResponsiveColumns(double availableWidth)
    {
        var width = availableWidth - ContentMargin;
        if (width <= 0) return;
        // Cards stretch to fill the row, so the count only has to keep them between these widths (~20% larger cards).
        var compact = AdaptiveColumns.Compute(width, 204, 288, 2, 12);
        var large = AdaptiveColumns.Compute(width, 408, 552, 1, 6);
        if (compact != ResponsiveColumnCount) ResponsiveColumnCount = compact;
        if (large != LargeColumnCount) LargeColumnCount = large;
        OnPropertyChanged(nameof(EffectiveColumnCount));
    }

    private const double ContentMargin = 48;

    /// <summary>True in the compact grid mode (cover-only tiles).</summary>
    public bool IsCompactGrid => ColumnCount == -1;

    /// <summary>
    /// Releases all event subscriptions and cancels active operations.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        PageLayoutState.Current.PropertyChanged -= OnPageLayoutChanged;

        try
        {
            _cts.Cancel();
            _cts.Dispose();
        }
        catch { }

        _gameLauncher.RunningStateChanged -= OnRunningStateChanged;
        _instanceManager.InstancesChanged -= OnInstancesChanged;
        if (_localizationService != null)
        {
            _localizationService.LanguageChanged -= OnLanguageChanged;
        }
    }
}

public partial class GroupItemSelection : ObservableObject
{
    public GameInstance Instance { get; init; } = null!;

    [ObservableProperty]
    private bool _isSelected;
}
