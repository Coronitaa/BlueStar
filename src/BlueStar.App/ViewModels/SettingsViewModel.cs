using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Helpers;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace BlueStar.App.ViewModels;

public sealed class DownloadServerOptionItem
{
    public int CellId { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string RegionGroup { get; init; } = string.Empty;

    public override string ToString() => DisplayName;
}

/// <summary>
/// ViewModel for application settings with authentication hierarchy and storage management.
/// </summary>
public partial class SettingsViewModel : ObservableObject, ISharedViewModel
{
    private readonly IDepotBoxAuthService _authService;
    private readonly IDepotBoxApiClient _apiClient;
    private readonly INotificationService _notificationService;
    private readonly AppSettingsService _appSettings;
    private readonly ILocalizationService _localizationService;
    private string L(string key, string fallback) => _localizationService?.GetString(key, fallback) ?? fallback;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly IDebugLogService _debugLogService;
    private readonly IInstanceManager? _instanceManager;
    private readonly ICacheService? _cacheService;
    private readonly IUpdateService? _updateService;

    /// <summary>The BLU membership card; null only when the host registers no BLU services.</summary>
    public BluCardViewModel? Blu { get; }

    /// <summary>Per-section page variants shown in the BLU card (null in tests that don't wire it).</summary>
    public PageLayoutsViewModel? PageLayouts { get; }

    [ObservableProperty]
    private bool _isCheckingForUpdates;

    partial void OnIsCheckingForUpdatesChanged(bool value)
    {
        CheckOrInstallUpdateCommand.NotifyCanExecuteChanged();
    }

    public bool CanCheckOrInstallUpdate => !IsCheckingForUpdates;

    [ObservableProperty]
    private bool _hasUpdateAvailable;

    [ObservableProperty]
    private bool _isContentFiltersExpanded;

    [ObservableProperty]
    private bool _isDownloadsCleanupExpanded;

    [ObservableProperty]
    private string? _availableUpdateVersion;

    [ObservableProperty]
    private UpdateInfo? _availableUpdateInfo;

    [ObservableProperty]
    private string _updateButtonText = "Check for updates";

    public Action<string>? OnNavigateRequested { get; set; }

    public System.Collections.ObjectModel.ObservableCollection<string> LanguageOptions { get; } =
    [
        "English",
        "Español (Latinoamérica)"
    ];

    [ObservableProperty]
    private string _selectedLanguageOption = "English";

    [ObservableProperty]
    private bool _isRestartLanguageModalOpen;

    partial void OnSelectedLanguageOptionChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var targetCode = value.Contains("Español", StringComparison.OrdinalIgnoreCase) ? "es" : "en";
        if (_localizationService.CurrentLanguage != targetCode)
        {
            _localizationService.SetLanguage(targetCode);
            InitializeDownloadServerOptions();
            IsRestartLanguageModalOpen = true;
        }
    }

    [RelayCommand]
    public void CloseRestartLanguageModal()
    {
        IsRestartLanguageModalOpen = false;
    }

    [RelayCommand]
    public void RestartApp()
    {
        try
        {
            var appPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(appPath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = appPath,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to restart application automatically");
        }

        System.Windows.Application.Current?.Shutdown();
    }

    [ObservableProperty]
    private string _appVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.8.1";

    [ObservableProperty]
    private string _defaultApiUrl = "https://depotbox.lol";

    [ObservableProperty]
    private string _defaultApiKey = string.Empty;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private bool _hasCustomKey;

    [ObservableProperty]
    private string _authStatusMessage = string.Empty;

    [ObservableProperty]
    private string? _connectionTestResult;

    [ObservableProperty]
    private bool _isTestingConnection;

    partial void OnIsTestingConnectionChanged(bool value)
    {
        TestConnectionCommand.NotifyCanExecuteChanged();
    }

    public bool CanTestConnection => !IsTestingConnection;

    /// <summary>CurseForge, Nexus Mods and mod.io keys, each with its own personal override.</summary>
    public ObservableCollection<ModApiKeyItemViewModel> ModApiKeys { get; } = [];

    /// <summary>The Hubcap Manifest key card; null when the client is not available.</summary>
    public HubcapKeyItemViewModel? Hubcap { get; }

    [ObservableProperty]
    private string _instanceRoot = string.Empty;

    [ObservableProperty]
    private string _defaultDownloadDirectory = string.Empty;

    partial void OnDefaultDownloadDirectoryChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            _ = _appSettings.SetDefaultDownloadDirectoryAsync(value);
        }
    }

    public ObservableCollection<DownloadServerOptionItem> DownloadServerOptions { get; } = [];

    [ObservableProperty]
    private DownloadServerOptionItem? _selectedDownloadServerOption;

    [ObservableProperty]
    private bool _isCustomServerSelected;

    [ObservableProperty]
    private string _customDownloadServerCellIdText = string.Empty;

    private bool _isUpdatingServerInternally;

    partial void OnSelectedDownloadServerOptionChanged(DownloadServerOptionItem? value)
    {
        if (value == null || _isUpdatingServerInternally) return;

        if (value.CellId == -1)
        {
            IsCustomServerSelected = true;
            if (int.TryParse(CustomDownloadServerCellIdText, out var id) && id >= 0)
            {
                _ = _appSettings.SetDownloadServerCellIdAsync(id);
            }
        }
        else
        {
            IsCustomServerSelected = false;
            _ = _appSettings.SetDownloadServerCellIdAsync(value.CellId);
            _notificationService.ShowSuccess(
                _localizationService.CurrentLanguage == "es" ? "Servidor de Descarga Actualizado" : "Download Server Updated",
                _localizationService.CurrentLanguage == "es"
                    ? $"Servidor de descarga configurado:\n{value.DisplayName}"
                    : $"Download server set to:\n{value.DisplayName}");
        }
    }

    partial void OnCustomDownloadServerCellIdTextChanged(string value)
    {
        if (_isUpdatingServerInternally) return;
        if (IsCustomServerSelected && int.TryParse(value, out var id) && id >= 0)
        {
            _ = _appSettings.SetDownloadServerCellIdAsync(id);
        }
    }

    public void InitializeDownloadServerOptions()
    {
        _isUpdatingServerInternally = true;
        try
        {
            DownloadServerOptions.Clear();
            var currentLang = _localizationService.CurrentLanguage ?? "en";
            bool isEs = currentLang.StartsWith("es", StringComparison.OrdinalIgnoreCase);

            foreach (var entry in SteamDownloadServerCatalog.Entries)
            {
                DownloadServerOptions.Add(new DownloadServerOptionItem
                {
                    CellId = entry.CellId,
                    DisplayName = isEs ? entry.NameEs : entry.NameEn,
                    RegionGroup = entry.RegionGroup
                });
            }

            var customItem = new DownloadServerOptionItem
            {
                CellId = -1,
                DisplayName = isEs ? "Personalizado (Ingresar Cell ID)..." : "Custom (Enter Cell ID)...",
                RegionGroup = "Custom"
            };
            DownloadServerOptions.Add(customItem);

            var savedCellId = _appSettings.DownloadServerCellId;
            var matched = DownloadServerOptions.FirstOrDefault(o => o.CellId == savedCellId);
            if (matched != null)
            {
                SelectedDownloadServerOption = matched;
                IsCustomServerSelected = false;
            }
            else if (savedCellId > 0)
            {
                SelectedDownloadServerOption = customItem;
                IsCustomServerSelected = true;
                CustomDownloadServerCellIdText = savedCellId.ToString();
            }
            else
            {
                SelectedDownloadServerOption = DownloadServerOptions.FirstOrDefault();
                IsCustomServerSelected = false;
            }
        }
        finally
        {
            _isUpdatingServerInternally = false;
        }
    }

    [ObservableProperty]
    private bool _deleteDepotsAfterInstall = true;

    partial void OnDeleteDepotsAfterInstallChanged(bool value)
    {
        _ = _appSettings.SetDeleteDepotsAfterInstallAsync(value);
    }

    [ObservableProperty]
    private int _maxDownloadSpeedKbps;

    partial void OnMaxDownloadSpeedKbpsChanged(int value)
    {
        if (_isInitializingDownloadPrefs) return;
        _ = _appSettings.SetMaxDownloadSpeedKbpsAsync(Math.Max(0, value));
    }

    [ObservableProperty]
    private bool _downloadScheduleEnabled;

    partial void OnDownloadScheduleEnabledChanged(bool value)
    {
        if (_isInitializingDownloadPrefs) return;
        _ = _appSettings.SetDownloadScheduleAsync(value, DownloadScheduleStartHour * 60, DownloadScheduleEndHour * 60);
    }

    [ObservableProperty]
    private int _downloadScheduleStartHour;

    partial void OnDownloadScheduleStartHourChanged(int value)
    {
        if (_isInitializingDownloadPrefs) return;
        _ = _appSettings.SetDownloadScheduleAsync(DownloadScheduleEnabled, Math.Clamp(value, 0, 23) * 60, Math.Clamp(DownloadScheduleEndHour, 0, 23) * 60);
    }

    [ObservableProperty]
    private int _downloadScheduleEndHour = 6;

    partial void OnDownloadScheduleEndHourChanged(int value)
    {
        if (_isInitializingDownloadPrefs) return;
        _ = _appSettings.SetDownloadScheduleAsync(DownloadScheduleEnabled, Math.Clamp(DownloadScheduleStartHour, 0, 23) * 60, Math.Clamp(value, 0, 23) * 60);
    }

    [ObservableProperty]
    private bool _pauseDownloadsWhilePlaying = true;

    partial void OnPauseDownloadsWhilePlayingChanged(bool value)
    {
        if (_isInitializingDownloadPrefs) return;
        _ = _appSettings.SetPauseDownloadsWhilePlayingAsync(value);
    }

    public sealed record PowerActionOption(string Value, string DisplayName);

    public System.Collections.ObjectModel.ObservableCollection<PowerActionOption> PostDownloadPowerOptions { get; } = [];

    [ObservableProperty]
    private PowerActionOption? _selectedPostDownloadPowerOption;

    partial void OnSelectedPostDownloadPowerOptionChanged(PowerActionOption? value)
    {
        if (_isInitializingDownloadPrefs || value == null) return;
        _ = _appSettings.SetPostDownloadPowerActionAsync(value.Value);
    }

    private bool _isInitializingDownloadPrefs;

    private void InitializeDownloadSchedulerAndLimits()
    {
        _isInitializingDownloadPrefs = true;
        try
        {
            MaxDownloadSpeedKbps = _appSettings.MaxDownloadSpeedKbps;
            DownloadScheduleEnabled = _appSettings.DownloadScheduleEnabled;
            DownloadScheduleStartHour = _appSettings.DownloadScheduleStartMinute / 60;
            DownloadScheduleEndHour = _appSettings.DownloadScheduleEndMinute / 60;
            PauseDownloadsWhilePlaying = _appSettings.PauseDownloadsWhilePlaying;

            PostDownloadPowerOptions.Clear();
            PostDownloadPowerOptions.Add(new("none", L("String_PowerActionNone", "Do nothing")));
            PostDownloadPowerOptions.Add(new("sleep", L("String_PowerActionSleep", "Put PC to sleep (60s countdown)")));
            PostDownloadPowerOptions.Add(new("shutdown", L("String_PowerActionShutdown", "Shut down PC (60s countdown)")));
            SelectedPostDownloadPowerOption = PostDownloadPowerOptions.FirstOrDefault(o =>
                string.Equals(o.Value, _appSettings.PostDownloadPowerAction, StringComparison.OrdinalIgnoreCase))
                ?? PostDownloadPowerOptions[0];
        }
        finally
        {
            _isInitializingDownloadPrefs = false;
        }
    }

    [ObservableProperty]
    private bool _showNsfwContent;

    partial void OnShowNsfwContentChanged(bool value)
    {
        _ = _appSettings.SetShowNsfwContentAsync(value);
    }

    [ObservableProperty]
    private bool _showDrmContent = true;

    partial void OnShowDrmContentChanged(bool value)
    {
        _ = _appSettings.SetShowDrmContentAsync(value);
    }

    [ObservableProperty]
    private bool _checkSystemRequirementsOnStartup = true;

    partial void OnCheckSystemRequirementsOnStartupChanged(bool value)
    {
        _ = _appSettings.SetCheckSystemRequirementsOnStartupAsync(value);
    }

    [ObservableProperty]
    private bool _enableDebugSystem;

    partial void OnEnableDebugSystemChanged(bool value)
    {
        _ = _appSettings.SetEnableDebugSystemAsync(value);
    }

    [ObservableProperty]
    private bool _enableBigPicture;

    partial void OnEnableBigPictureChanged(bool value)
    {
        _ = _appSettings.SetEnableBigPictureAsync(value);
    }

    [ObservableProperty]
    private bool _enableCommunityTelemetry;

    partial void OnEnableCommunityTelemetryChanged(bool value)
    {
        _ = _appSettings.SetEnableCommunityTelemetryAsync(value);
    }

    public ObservableCollection<SortOptionItem> ExploreStoreListOptions { get; } = [];
    public ObservableCollection<SortOptionItem> ExploreSortOptions { get; } = [];
    public ObservableCollection<SortOptionItem> ExploreSortDirectionOptions { get; } = [];

    [ObservableProperty]
    private SortOptionItem? _selectedExploreStoreList;

    partial void OnSelectedExploreStoreListChanged(SortOptionItem? value)
    {
        if (value != null && !_suppressExploreOptionUpdates)
        {
            _ = _appSettings.SetDefaultExploreStoreListAsync(value.Value);
        }
    }

    [ObservableProperty]
    private SortOptionItem? _selectedExploreSort;

    partial void OnSelectedExploreSortChanged(SortOptionItem? value)
    {
        if (value != null && !_suppressExploreOptionUpdates)
        {
            _ = _appSettings.SetDefaultExploreSortAsync(value.Value);
        }
    }

    [ObservableProperty]
    private SortOptionItem? _selectedExploreSortDirection;

    partial void OnSelectedExploreSortDirectionChanged(SortOptionItem? value)
    {
        if (value != null && !_suppressExploreOptionUpdates)
        {
            _ = _appSettings.SetDefaultExploreSortDescendingAsync(value.Value == "desc");
        }
    }

    private bool _suppressExploreOptionUpdates;

    [ObservableProperty]
    private string? _diagnosticStatusMessage;

    [ObservableProperty]
    private string? _lastDiagnosticFilePath;

    [ObservableProperty]
    private bool _isGeneratingReport;

    partial void OnIsGeneratingReportChanged(bool value)
    {
        GenerateDiagnosticReportCommand.NotifyCanExecuteChanged();
    }

    public bool CanGenerateDiagnosticReport => !IsGeneratingReport;

    // ── System Prerequisites in Settings ──
    private readonly IPrerequisiteService? _prerequisiteService;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallAllRequirementsCommand))]
    private System.Collections.ObjectModel.ObservableCollection<PrerequisiteItem> _systemPrerequisites = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanRequirementsCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallAllRequirementsCommand))]
    private bool _isScanningRequirements;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanRequirementsCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallAllRequirementsCommand))]
    private bool _isInstallingRequirements;

    public bool CanScanRequirements => !IsScanningRequirements && !IsInstallingRequirements;
    public bool CanInstallAllRequirements => !IsInstallingRequirements && !IsScanningRequirements && HasMissingRequirements;

    [ObservableProperty]
    private string _installRequirementsStatusText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallAllRequirementsCommand))]
    private bool _hasMissingRequirements;

    [ObservableProperty]
    private int _missingRequirementsCount;

    [ObservableProperty]
    private bool _isClearCacheModalOpen;

    [ObservableProperty]
    private bool _includePreviousManifests;

    [ObservableProperty]
    private bool _isClearingCache;

    partial void OnIsClearingCacheChanged(bool value)
    {
        ConfirmClearCacheCommand.NotifyCanExecuteChanged();
    }

    public bool CanConfirmClearCache => !IsClearingCache;

    [ObservableProperty]
    private string? _clearCacheResult;

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsViewModel"/> class.
    /// </summary>
    public SettingsViewModel(
        IDepotBoxAuthService authService,
        IDepotBoxApiClient apiClient,
        INotificationService notificationService,
        AppSettingsService appSettings,
        ILocalizationService localizationService,
        ILogger<SettingsViewModel> logger,
        IPrerequisiteService? prerequisiteService = null,
        IDebugLogService? debugLogService = null,
        IInstanceManager? instanceManager = null,
        ICacheService? cacheService = null,
        IUpdateService? updateService = null,
        IModApiKeyService? modApiKeyService = null,
        IBluMembership? bluMembership = null,
        IBluActivation? bluActivation = null,
        BlueStar.App.Services.AppearanceService? appearance = null,
        PageLayoutsViewModel? pageLayouts = null,
        IHubcapApiClient? hubcapApiClient = null)
    {
        PageLayouts = pageLayouts;
        if (hubcapApiClient != null)
            Hubcap = new HubcapKeyItemViewModel(hubcapApiClient, localizationService, logger);
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));
        _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _prerequisiteService = prerequisiteService;
        _debugLogService = debugLogService ?? new BlueStar.Infrastructure.Services.DebugLogService(_appSettings);
        _instanceManager = instanceManager;
        _cacheService = cacheService;
        _updateService = updateService;
        if (bluMembership != null && bluActivation != null)
            Blu = new BluCardViewModel(bluMembership, bluActivation, localizationService,
                appearance ?? new BlueStar.App.Services.AppearanceService(bluMembership, appSettings));
        if (Blu is not null && pageLayouts is not null) Blu.SectionsRequested += pageLayouts.Open;

        _selectedLanguageOption = _localizationService.CurrentLanguage == "es" ? "Español (Latinoamérica)" : "English";
        _updateButtonText = _localizationService.CurrentLanguage == "es" ? "Buscar actualizaciones" : "Check for updates";

        DeleteDepotsAfterInstall = _appSettings.DeleteDepotsAfterInstall;
        InitializeDownloadServerOptions();
        InitializeDownloadSchedulerAndLimits();
        ShowNsfwContent = _appSettings.ShowNsfwContent;
        ShowDrmContent = _appSettings.ShowDrmContent;
        EnableDebugSystem = _appSettings.EnableDebugSystem;
        EnableBigPicture = _appSettings.EnableBigPicture;
        EnableCommunityTelemetry = _appSettings.EnableCommunityTelemetry;
        CheckSystemRequirementsOnStartup = _appSettings.CheckSystemRequirementsOnStartup;

        DefaultApiUrl = _appSettings.DefaultApiUrl;
        DefaultApiKey = _appSettings.UserDefaultApiKey ?? string.Empty;
        DefaultDownloadDirectory = _appSettings.DefaultDownloadDirectory;

        InstanceRoot = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BlueStar", "instances");

        if (modApiKeyService != null)
        {
            ModApiKeys.Add(new ModApiKeyItemViewModel(ModApiProvider.CurseForge, "CurseForge", "String_ModApiKeyCurseForgeDesc",
                "https://console.curseforge.com/", modApiKeyService, _localizationService, _notificationService, _logger));
            ModApiKeys.Add(new ModApiKeyItemViewModel(ModApiProvider.NexusMods, "Nexus Mods", "String_ModApiKeyNexusDesc",
                "https://next.nexusmods.com/settings/api-keys", modApiKeyService, _localizationService, _notificationService, _logger));
            ModApiKeys.Add(new ModApiKeyItemViewModel(ModApiProvider.Thunderstore, "Thunderstore", "String_ModApiKeyThunderstoreDesc",
                "https://thunderstore.io/settings/teams/", modApiKeyService, _localizationService, _notificationService, _logger));
        }

        PopulateDefaultExploreOptions();
        _localizationService.LanguageChanged += (_, _) =>
        {
            App.Current?.Dispatcher?.Invoke(() =>
            {
                PopulateDefaultExploreOptions();
                Blu?.Relocalize();
                _ = ScanRequirementsAsync();
            });
        };

        _ = LoadSettingsAsync();
        _ = ScanRequirementsAsync();
    }

    private void PopulateDefaultExploreOptions()
    {
        _suppressExploreOptionUpdates = true;
        try
        {
            var currentStoreList = SelectedExploreStoreList?.Value ?? _appSettings.DefaultExploreStoreList;
            var currentSort = SelectedExploreSort?.Value ?? _appSettings.DefaultExploreSort;
            var currentDescending = SelectedExploreSortDirection != null
                ? SelectedExploreSortDirection.Value == "desc"
                : _appSettings.DefaultExploreSortDescending;

            ExploreStoreListOptions.Clear();
            ExploreStoreListOptions.Add(new SortOptionItem("popularnew", _localizationService.GetString("String_Facet_StoreList_popularnew", "Popular new releases")));
            ExploreStoreListOptions.Add(new SortOptionItem(string.Empty, _localizationService.GetString("String_StoreListNone", "Whole catalog")));
            ExploreStoreListOptions.Add(new SortOptionItem("globaltopsellers", _localizationService.GetString("String_Facet_StoreList_globaltopsellers", "Top sellers")));
            ExploreStoreListOptions.Add(new SortOptionItem("comingsoon", _localizationService.GetString("String_Facet_StoreList_comingsoon", "Coming soon")));

            ExploreSortOptions.Clear();
            ExploreSortOptions.Add(new SortOptionItem("Reviews", _localizationService.GetString("String_Sort_Reviews", "User reviews")));
            ExploreSortOptions.Add(new SortOptionItem("Released", _localizationService.GetString("String_Sort_Released", "Release date")));
            ExploreSortOptions.Add(new SortOptionItem("Name", _localizationService.GetString("String_Sort_Name", "Name")));
            ExploreSortOptions.Add(new SortOptionItem("Price", _localizationService.GetString("String_Sort_Price", "Price")));
            ExploreSortOptions.Add(new SortOptionItem("DeckCompatDate", _localizationService.GetString("String_Sort_DeckCompatDate", "Steam Deck review date")));
            ExploreSortOptions.Add(new SortOptionItem(SteamStoreFacets.SortDownloads, _localizationService.GetString("String_Sort_Downloads", "Downloads")));
            ExploreSortOptions.Add(new SortOptionItem(string.Empty, _localizationService.GetString("String_SortNone", "No particular order")));

            ExploreSortDirectionOptions.Clear();
            ExploreSortDirectionOptions.Add(new SortOptionItem("desc", _localizationService.GetString("String_SortDescending", "Descending (Highest first)")));
            ExploreSortDirectionOptions.Add(new SortOptionItem("asc", _localizationService.GetString("String_SortAscending", "Ascending (Lowest first)")));

            SelectedExploreStoreList = ExploreStoreListOptions.FirstOrDefault(o => o.Value == currentStoreList)
                                       ?? ExploreStoreListOptions.FirstOrDefault();

            SelectedExploreSort = ExploreSortOptions.FirstOrDefault(o => o.Value == currentSort)
                                   ?? ExploreSortOptions.FirstOrDefault();

            var targetDirCode = currentDescending ? "desc" : "asc";
            SelectedExploreSortDirection = ExploreSortDirectionOptions.FirstOrDefault(o => o.Value == targetDirCode)
                                            ?? ExploreSortDirectionOptions.FirstOrDefault();
        }
        finally
        {
            _suppressExploreOptionUpdates = false;
        }
    }

    private async Task LoadSettingsAsync()
    {
        try
        {
            DefaultApiUrl = _appSettings.DefaultApiUrl;
            DefaultApiKey = _appSettings.UserDefaultApiKey ?? string.Empty;

            var customKey = await _authService.GetCustomApiKeyAsync(CancellationToken.None).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(customKey))
            {
                ApiKey = customKey;
                HasCustomKey = true;
                AuthStatusMessage = L("String_BackendPersonalKeyActive", "🔑 Personal Key active: Overriding backend default API configuration.");
            }
            else
            {
                HasCustomKey = false;
                AuthStatusMessage = L("String_BackendBuiltInActive", "🌐 Built-in backend API active and operational. Personal API key is optional.");
            }

            foreach (var item in ModApiKeys)
            {
                await item.LoadAsync().ConfigureAwait(true);
            }

            if (Hubcap != null) await Hubcap.LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load settings");
        }
    }

    /// <summary>
    /// Saves the Default Backend API configuration.
    /// </summary>
    [RelayCommand]
    private async Task SaveDefaultApiAsync()
    {
        try
        {
            await _appSettings.SetDefaultApiUrlAsync(DefaultApiUrl).ConfigureAwait(true);
            await _appSettings.SetDefaultApiKeyAsync(DefaultApiKey).ConfigureAwait(true);
            _notificationService.ShowSuccess(
                L("String_BackendApiUpdatedTitle", "Backend API Updated"),
                L("String_BackendApiUpdatedDesc", "Default API settings were saved successfully."));
            ConnectionTestResult = L("String_BackendApiUpdatedStatus", "✅ Default API configuration updated.");
        }
        catch (Exception ex)
        {
            _notificationService.ShowError(L("String_ConfigErrorTitle", "Configuration Error"), ex.Message);
        }
    }

    /// <summary>
    /// Saves the Personal DepotBox API key override to secure storage.
    /// </summary>
    [RelayCommand]
    private async Task SaveApiKeyAsync()
    {
        try
        {
            await _authService.SetCustomApiKeyAsync(ApiKey, CancellationToken.None).ConfigureAwait(true);
            HasCustomKey = !string.IsNullOrWhiteSpace(ApiKey);
            AuthStatusMessage = HasCustomKey
                ? L("String_BackendPersonalKeyActive", "🔑 Personal Key active: Overriding backend default API configuration.")
                : L("String_BackendNoPersonalOverride", "🌐 No personal override: Using built-in default backend API.");

            ConnectionTestResult = L("String_PersonalKeySavedStatus", "✅ Personal key saved as active override.");
            _notificationService.ShowSuccess(
                L("String_SettingsSavedTitle", "Settings Saved"),
                L("String_PersonalKeyUpdatedDesc", "Personal API key updated in secure storage."));
            _logger.LogInformation("DepotBox personal API key saved");
        }
        catch (Exception ex)
        {
            ConnectionTestResult = string.Format(L("String_FailedToSaveFormat", "❌ Failed to save: {0}"), ex.Message);
            _notificationService.ShowError(
                L("String_ConfigErrorTitle", "Configuration Error"),
                string.Format(L("String_CouldNotSaveKeyFormat", "Could not save key: {0}"), ex.Message));
            _logger.LogError(ex, "Failed to save API key");
        }
    }

    /// <summary>
    /// Clears the personal API key override.
    /// </summary>
    [RelayCommand]
    private async Task ClearApiKeyAsync()
    {
        try
        {
            ApiKey = string.Empty;
            await _authService.ClearCustomApiKeyAsync(CancellationToken.None).ConfigureAwait(true);
            HasCustomKey = false;
            AuthStatusMessage = L("String_BackendOverrideRemovedStatus", "🌐 Personal override removed: Using built-in default backend API.");
            ConnectionTestResult = L("String_OverrideRemovedStatusInfo", "ℹ Personal override removed. Using built-in default API.");
            _notificationService.ShowInfo(
                L("String_OverrideRemovedTitle", "Override Removed"),
                L("String_OverrideRemovedDesc", "Reverted to built-in default backend API."));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clear API key");
        }
    }

    /// <summary>
    /// Tests the DepotBox API connection with the effective active key.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanTestConnection))]
    private async Task TestConnectionAsync()
    {
        IsTestingConnection = true;
        ConnectionTestResult = null;

        try
        {
            // Save key first if user typed a personal override
            if (!string.IsNullOrWhiteSpace(ApiKey))
            {
                await _authService.SetCustomApiKeyAsync(ApiKey, CancellationToken.None).ConfigureAwait(true);
                HasCustomKey = true;
            }

            // Test with a simple availability check
            var isAvailable = await _apiClient.CheckAvailabilityAsync(730, CancellationToken.None).ConfigureAwait(true);
            ConnectionTestResult = L("String_DepotBoxConnectedStatus", "✅ Connection successful! DepotBox API is responsive and online.");
            _notificationService.ShowSuccess(
                L("String_DepotBoxConnectedTitle", "DepotBox Connected"),
                L("String_DepotBoxConnectedDesc", "Connection test to DepotBox API succeeded."));
            _logger.LogInformation("DepotBox API connection test passed");
        }
        catch (UnauthorizedAccessException)
        {
            ConnectionTestResult = L("String_InvalidApiKeyStatus", "❌ Invalid API key or unauthorized access (401).");
            _notificationService.ShowError(
                L("String_AuthErrorTitle", "Authentication Error"),
                L("String_InvalidApiKeyDesc", "The current API key is invalid."));
        }
        catch (HttpRequestException ex)
        {
            ConnectionTestResult = string.Format(L("String_DepotBoxConnectionErrorStatusFormat", "❌ Connection error with DepotBox backend: {0}"), ex.Message);
            _notificationService.ShowError(L("String_ConnectionErrorTitle", "Connection Error"), ex.Message);
        }
        catch (Exception ex)
        {
            ConnectionTestResult = $"❌ Error: {ex.Message}";
            _notificationService.ShowError(L("String_TestErrorTitle", "Test Error"), ex.Message);
        }
        finally
        {
            IsTestingConnection = false;
        }
    }

    /// <summary>
    /// Opens an OpenFolderDialog to select the default game downloads and installs directory.
    /// </summary>
    [RelayCommand]
    private async Task BrowseDownloadDirectoryAsync()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = L("String_SelectDefaultDownloadDirDialogTitle", "Select Default Game Downloads & Installation Directory"),
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(DefaultDownloadDirectory) && System.IO.Directory.Exists(DefaultDownloadDirectory))
        {
            dialog.InitialDirectory = DefaultDownloadDirectory;
        }

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            DefaultDownloadDirectory = dialog.FolderName;
            await _appSettings.SetDefaultDownloadDirectoryAsync(dialog.FolderName).ConfigureAwait(true);
            _notificationService.ShowSuccess(
                L("String_DirectoryUpdatedTitle", "Directory Updated"),
                string.Format(L("String_DirectoryUpdatedDescFormat", "Default download location set to:\n{0}"), dialog.FolderName));
        }
    }

    /// <summary>
    /// Opens the default downloads folder in Windows File Explorer.
    /// </summary>
    [RelayCommand]
    private void OpenDownloadDirectory()
    {
        try
        {
            var dir = DefaultDownloadDirectory;
            if (string.IsNullOrWhiteSpace(dir))
                dir = InstanceRoot;

            if (!System.IO.Directory.Exists(dir))
            {
                System.IO.Directory.CreateDirectory(dir);
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open download directory in Explorer");
        }
    }

    /// <summary>
    /// Scans the system requirements.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanScanRequirements))]
    public async Task ScanRequirementsAsync()
    {
        if (_prerequisiteService == null) return;

        IsScanningRequirements = true;
        try
        {
            var items = await _prerequisiteService.DetectSystemPrerequisitesAsync(CancellationToken.None).ConfigureAwait(true);
            SystemPrerequisites = new System.Collections.ObjectModel.ObservableCollection<PrerequisiteItem>(items);

            var missing = items.Where(i => i.IsMissingEssential).ToList();
            MissingRequirementsCount = missing.Count;
            HasMissingRequirements = missing.Count > 0;
        }
        catch { }
        finally
        {
            IsScanningRequirements = false;
        }
    }

    /// <summary>
    /// Installs a specific prerequisite from Settings.
    /// </summary>
    [RelayCommand]
    public async Task InstallPrerequisiteAsync(PrerequisiteItem? item)
    {
        if (item == null || _prerequisiteService == null || IsInstallingRequirements) return;

        var isSpanish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("es", StringComparison.OrdinalIgnoreCase);
        IsInstallingRequirements = true;
        InstallRequirementsStatusText = isSpanish ? $"Instalando {item.Name}..." : $"Installing {item.Name}...";
        try
        {
            var progress = new Progress<string>(msg => InstallRequirementsStatusText = msg);
            var success = await _prerequisiteService.InstallPrerequisiteAsync(item, progress, CancellationToken.None).ConfigureAwait(true);
            if (success)
            {
                _notificationService.ShowSuccess(
                    isSpanish ? "Requisito Instalado" : "Prerequisite Installed",
                    isSpanish ? $"{item.Name} se instaló correctamente." : $"{item.Name} installed successfully.");
            }
            else
            {
                _notificationService.ShowError(
                    isSpanish ? "Instalación Incompleta" : "Installation Incomplete",
                    isSpanish ? $"No se pudo instalar {item.Name}." : $"Could not install {item.Name}.");
            }
            await ScanRequirementsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _notificationService.ShowError(isSpanish ? "Error de Instalación" : "Installation Error", ex.Message);
        }
        finally
        {
            IsInstallingRequirements = false;
            InstallRequirementsStatusText = string.Empty;
        }
    }

    /// <summary>
    /// Installs all missing prerequisites from Settings.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanInstallAllRequirements))]
    public async Task InstallAllRequirementsAsync()
    {
        if (_prerequisiteService == null || IsInstallingRequirements || SystemPrerequisites.Count == 0) return;

        var isSpanish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("es", StringComparison.OrdinalIgnoreCase);
        var missing = SystemPrerequisites.Where(i => i.Status != PrerequisiteStatus.InstalledInSystem && i.Status != PrerequisiteStatus.InstalledSuccess).ToList();
        if (missing.Count == 0)
        {
            _notificationService.ShowInfo(
                isSpanish ? "Sistema Actualizado" : "System Up to Date",
                isSpanish ? "Todos los requisitos esenciales del sistema ya están instalados." : "All essential requirements are already installed.");
            return;
        }

        IsInstallingRequirements = true;
        try
        {
            var progress = new Progress<string>(msg => InstallRequirementsStatusText = msg);
            int installed = await _prerequisiteService.InstallAllPrerequisitesAsync(missing, progress, CancellationToken.None).ConfigureAwait(true);
            _notificationService.ShowSuccess(
                isSpanish ? "Requisitos Actualizados" : "System Requirements Updated",
                isSpanish ? $"{installed} requisito(s) configurado(s) correctamente." : $"{installed} requirement(s) configured successfully.");
            await ScanRequirementsAsync().ConfigureAwait(true);

            if (!HasMissingRequirements)
            {
                InstallRequirementsStatusText = isSpanish
                    ? "¡Todos los requisitos fueron verificados correctamente!"
                    : "All requirements verified successfully!";
            }
        }
        catch (Exception ex)
        {
            _notificationService.ShowError(isSpanish ? "Error de Instalación" : "Installation Error", ex.Message);
        }
        finally
        {
            IsInstallingRequirements = false;
        }
    }

    /// <summary>
    /// Opens an external URL in the default browser.
    /// </summary>
    [RelayCommand]
    private void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open URL: {Url}", url);
        }
    }

    private static Views.DebugConsoleWindow? _activeConsoleWindow;

    /// <summary>
    /// Opens or brings to front the live Debug Console window.
    /// </summary>
    [RelayCommand]
    private void OpenDebugConsole()
    {
        try
        {
            if (_activeConsoleWindow != null && _activeConsoleWindow.IsLoaded)
            {
                if (_activeConsoleWindow.WindowState == System.Windows.WindowState.Minimized)
                {
                    _activeConsoleWindow.WindowState = System.Windows.WindowState.Normal;
                }
                _activeConsoleWindow.Activate();
                _activeConsoleWindow.Focus();
                return;
            }

            var vm = new DebugConsoleViewModel(_debugLogService, _notificationService);

            _activeConsoleWindow = new Views.DebugConsoleWindow(vm)
            {
                // Owned by the main window, so it rides its minimise and restore and goes away
                // with it. An unowned tool window is what used to outlive a closed app.
                Owner = System.Windows.Application.Current?.MainWindow
            };

            _activeConsoleWindow.Closed += (s, e) => _activeConsoleWindow = null;
            _activeConsoleWindow.Show();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open debug console window");
            _notificationService.ShowError(
                L("String_ConsoleErrorTitle", "Console Error"),
                string.Format(L("String_CouldNotOpenConsoleFormat", "Could not open debug console: {0}"), ex.Message));
        }
    }

    /// <summary>
    /// Generates a structured diagnostic log report for GitHub issues and troubleshooting.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGenerateDiagnosticReport))]
    private async Task GenerateDiagnosticReportAsync()
    {
        if (IsGeneratingReport) return;

        IsGeneratingReport = true;
        DiagnosticStatusMessage = L("String_DiagnosticGenerating", "Generating the diagnostic log...");

        try
        {
            var filePath = await _debugLogService.GenerateDiagnosticReportAsync(CancellationToken.None).ConfigureAwait(true);
            var fileName = System.IO.Path.GetFileName(filePath);

            LastDiagnosticFilePath = filePath;
            DiagnosticStatusMessage = string.Format(L("String_DiagnosticGeneratedStatusFormat", "✅ Diagnostic log generated: {0}"), fileName);

            try
            {
                System.Windows.Clipboard.SetDataObject(filePath, true);
            }
            catch { }

            _notificationService.ShowSuccess(
                L("String_DiagnosticGeneratedTitle", "Diagnostic Generated"),
                string.Format(L("String_DiagnosticGeneratedFormat", "Diagnostic file ready for GitHub:\n{0}\n(Path copied to the clipboard)"), fileName));
        }
        catch (Exception ex)
        {
            DiagnosticStatusMessage = $"❌ Error: {ex.Message}";
            _notificationService.ShowError(L("String_DiagnosticFailedTitle", "Could not generate the diagnostic"), ex.Message);
            _logger.LogError(ex, "Failed to generate diagnostic report");
        }
        finally
        {
            IsGeneratingReport = false;
        }
    }

    /// <summary>
    /// Opens the logs directory in Windows Explorer.
    /// </summary>
    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            var path = _debugLogService.LogsDirectoryPath;
            if (!System.IO.Directory.Exists(path))
            {
                System.IO.Directory.CreateDirectory(path);
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open logs directory in Explorer");
        }
    }

    /// <summary>
    /// Copies the generated diagnostic file path to clipboard.
    /// </summary>
    [RelayCommand]
    private void CopyDiagnosticPath()
    {
        if (string.IsNullOrWhiteSpace(LastDiagnosticFilePath)) return;
        try
        {
            System.Windows.Clipboard.SetDataObject(LastDiagnosticFilePath, true);
            _notificationService.ShowInfo(L("String_PathCopiedTitle", "Path Copied"), L("String_PathCopiedMessage", "File path copied to the clipboard."));
        }
        catch { }
    }

    [RelayCommand]
    public void OpenClearCacheModal()
    {
        IncludePreviousManifests = false;
        ClearCacheResult = null;
        IsClearCacheModalOpen = true;
    }

    [RelayCommand]
    public void CloseClearCacheModal()
    {
        if (!IsClearingCache)
        {
            IsClearCacheModalOpen = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirmClearCache))]
    public async Task ConfirmClearCacheAsync()
    {
        IsClearingCache = true;
        ClearCacheResult = null;

        try
        {
            // 1. Get installed instances to preserve their banners & manifests
            IReadOnlyList<GameInstance> installedInstances = [];
            if (_instanceManager != null)
            {
                var all = await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(true);
                installedInstances = all
                    .Where(i => i.Status != InstanceStatus.NotInstalled ||
                                (!string.IsNullOrWhiteSpace(i.InstallPath) && Directory.Exists(i.InstallPath)))
                    .ToList();
            }

            // 2. Clear image cache EXCEPT banners of installed instances
            await Task.Run(() =>
            {
                BlueStar.App.Services.ImageCacheService.Instance.ClearCacheExceptInstalled(installedInstances);
            });

            // 3. Clear FileCacheService (API / query caches)
            if (_cacheService != null)
            {
                await _cacheService.ClearAsync(CancellationToken.None).ConfigureAwait(true);
            }

            // 4. If requested, delete manifests from previous versions
            if (IncludePreviousManifests)
            {
                await Task.Run(() =>
                {
                    try
                    {
                        var activeManifestKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var inst in installedInstances)
                        {
                            foreach (var depot in inst.Depots)
                            {
                                if (depot.ManifestId > 0)
                                {
                                    activeManifestKeys.Add($"{depot.DepotId}_{depot.ManifestId}.manifest");
                                }
                            }
                        }

                        var manifestCacheDir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            "BlueStar", "cache", "manifests");

                        if (Directory.Exists(manifestCacheDir))
                        {
                            var manifestFiles = Directory.GetFiles(manifestCacheDir, "*.manifest", SearchOption.AllDirectories);
                            foreach (var mf in manifestFiles)
                            {
                                var fileName = Path.GetFileName(mf);
                                if (!activeManifestKeys.Contains(fileName))
                                {
                                    try { File.Delete(mf); } catch { }
                                }
                            }

                            foreach (var subDir in Directory.GetDirectories(manifestCacheDir))
                            {
                                try
                                {
                                    if (Directory.GetFiles(subDir).Length == 0 && Directory.GetDirectories(subDir).Length == 0)
                                    {
                                        Directory.Delete(subDir, recursive: false);
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Error while cleaning previous manifests from cache");
                    }
                });
            }

            ClearCacheResult = L("String_CacheClearedStatus", "✅ Cache cleared.");
            _notificationService.ShowSuccess(
                L("String_CacheClearedTitle", "Cache Cleared"),
                L("String_CacheClearedMessage", "The app cache was cleared. The banners of your installed games were kept."));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clear application cache");
            ClearCacheResult = $"❌ Error: {ex.Message}";
        }
        finally
        {
            IsClearingCache = false;
            IsClearCacheModalOpen = false;
        }
    }

    // ── Wipe User Data / Wipe All BlueStar Data (Clean Reset) ───────────────

    [ObservableProperty]
    private bool _isWipeDataModalOpen;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmWipeDataCommand))]
    private bool _isWipingData;

    [ObservableProperty]
    private string _wipeModalTitle = string.Empty;

    [ObservableProperty]
    private string _wipeModalDescription = string.Empty;

    private bool _wipeAllBlueStarDataMode;

    private bool CanConfirmWipeData() => !IsWipingData;

    [RelayCommand]
    public void OpenWipeUserDataModal()
    {
        _wipeAllBlueStarDataMode = false;
        WipeModalTitle = L("String_WipeUserDataTitle", "Delete All User Data");
        WipeModalDescription = L("String_WipeUserDataConfirmDesc",
            "This will permanently remove your BlueStar user settings, library database, download history, API keys, and save backups. Game folders installed outside AppData will NOT be deleted. Restart BlueStar afterwards to start fresh.");
        IsWipeDataModalOpen = true;
    }

    [RelayCommand]
    public void OpenWipeBlueStarDataModal()
    {
        _wipeAllBlueStarDataMode = true;
        WipeModalTitle = L("String_WipeBlueStarDataTitle", "Wipe All BlueStar Data (Clean Reset)");
        WipeModalDescription = L("String_WipeBlueStarDataConfirmDesc",
            "This will wipe all BlueStar data in AppData and LocalAppData (depotkeys, manifests, catalog cache, deprecated configs, tools, logs, and user settings) to ensure a 100% clean installation with no leftovers from older versions. Your game folders will NOT be deleted. Restart BlueStar afterwards.");
        IsWipeDataModalOpen = true;
    }

    [RelayCommand]
    public void CloseWipeDataModal()
    {
        if (!IsWipingData)
            IsWipeDataModalOpen = false;
    }

    [RelayCommand(CanExecute = nameof(CanConfirmWipeData))]
    public async Task ConfirmWipeDataAsync()
    {
        IsWipingData = true;
        ClearCacheResult = null;

        try
        {
            var wipeAll = _wipeAllBlueStarDataMode;
            await Task.Run(() =>
            {
                try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { }

                var appDataRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar");
                var localAppDataRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueStar");

                if (!wipeAll)
                {
                    // Delete user-specific data only (preserve caches, tools, catalog, and games folder)
                    string[] userFiles =
                    [
                        "settings.json",
                        "bluestar.db", "bluestar.db-wal", "bluestar.db-shm",
                        "download_history.json",
                        "user_votes.json",
                        "contributor_id.txt",
                        "startup-state.json"
                    ];
                    string[] userDirs = ["instances", "save-backups", "secure", "fix_backups"];

                    foreach (var f in userFiles)
                    {
                        var p = Path.Combine(appDataRoot, f);
                        TryDeleteFile(p);
                    }
                    foreach (var d in userDirs)
                    {
                        var p = Path.Combine(appDataRoot, d);
                        TryDeleteDirectory(p);
                    }
                }
                else
                {
                    // Full clean reset of all BlueStar data (depotkeys, manifests, deprecated configs, tools, catalog, caches, user data)
                    // Never delete "games" subfolder in case the user placed game installations there.
                    if (Directory.Exists(appDataRoot))
                    {
                        foreach (var file in Directory.GetFiles(appDataRoot))
                            TryDeleteFile(file);

                        foreach (var dir in Directory.GetDirectories(appDataRoot))
                        {
                            if (string.Equals(Path.GetFileName(dir), "games", StringComparison.OrdinalIgnoreCase))
                                continue;
                            TryDeleteDirectory(dir);
                        }
                    }

                    if (Directory.Exists(localAppDataRoot))
                    {
                        foreach (var file in Directory.GetFiles(localAppDataRoot))
                            TryDeleteFile(file);

                        foreach (var dir in Directory.GetDirectories(localAppDataRoot))
                            TryDeleteDirectory(dir);
                    }
                }
            }).ConfigureAwait(true);

            if (_cacheService != null)
            {
                try { await _cacheService.ClearAsync(CancellationToken.None).ConfigureAwait(true); } catch { }
            }

            ClearCacheResult = wipeAll
                ? L("String_WipeBlueStarDataDone", "✅ All BlueStar data wiped. Please restart BlueStar to initialize cleanly.")
                : L("String_WipeUserDataDone", "✅ User data deleted. Please restart BlueStar to apply a clean session.");

            _notificationService.ShowSuccess(
                WipeModalTitle,
                ClearCacheResult);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to wipe BlueStar data (wipeAll={WipeAll})", _wipeAllBlueStarDataMode);
            ClearCacheResult = $"❌ Error: {ex.Message}";
        }
        finally
        {
            IsWipingData = false;
            IsWipeDataModalOpen = false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort file-by-file cleanup if a log/lock file is held open by the current process
            try
            {
                foreach (var f in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                    TryDeleteFile(f);
            }
            catch { }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckOrInstallUpdate))]
    public async Task CheckOrInstallUpdateAsync()
    {
        if (_updateService == null) return;

        if (_updateService.IsPackaged)
        {
            if (HasUpdateAvailable)
            {
                _updateService.OpenStoreForUpdates();
                return;
            }

            try
            {
                IsCheckingForUpdates = true;
                UpdateButtonText = _localizationService.CurrentLanguage == "es" ? "Buscando..." : "Checking...";
                var update = await _updateService.CheckForUpdatesAsync(CancellationToken.None, forceRefresh: true).ConfigureAwait(true);
                if (update != null)
                {
                    HasUpdateAvailable = true;
                    AvailableUpdateInfo = update;
                    AvailableUpdateVersion = update.Version;
                    UpdateButtonText = _localizationService.CurrentLanguage == "es" ? "Actualizar en Store" : "Update in Store";
                    _notificationService.ShowInfo(
                        _localizationService.CurrentLanguage == "es" ? "Actualización Encontrada" : "Update Found",
                        _localizationService.CurrentLanguage == "es" ? $"BlueStar v{update.Version} está disponible en la Microsoft Store." : $"BlueStar v{update.Version} is available on the Microsoft Store.");
                }
                else
                {
                    HasUpdateAvailable = false;
                    UpdateButtonText = _localizationService.CurrentLanguage == "es" ? "Buscar actualizaciones" : "Check for updates";
                    _notificationService.ShowInfo(
                        _localizationService.CurrentLanguage == "es" ? "Sin Actualizaciones" : "No Updates Found",
                        _localizationService.CurrentLanguage == "es" ? "Estás ejecutando la versión más reciente de BlueStar." : "You are running the latest version of BlueStar.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking for BlueStar updates");
                _notificationService.ShowError(L("String_UpdateCheckFailedTitle", "Update Check Failed"), ex.Message);
                UpdateButtonText = _localizationService.CurrentLanguage == "es" ? "Buscar actualizaciones" : "Check for updates";
            }
            finally
            {
                IsCheckingForUpdates = false;
            }
            return;
        }

        if (HasUpdateAvailable && AvailableUpdateInfo != null)
        {
            try
            {
                UpdateButtonText = _localizationService.CurrentLanguage == "es" ? "Instalando..." : "Installing...";
                IsCheckingForUpdates = true;
                _notificationService.ShowInfo(
                    _localizationService.CurrentLanguage == "es" ? "Descargando Actualización" : "Downloading Update",
                    _localizationService.CurrentLanguage == "es" ? $"Descargando BlueStar v{AvailableUpdateInfo.Version}..." : $"Downloading BlueStar v{AvailableUpdateInfo.Version}...");
                var filePath = await _updateService.DownloadUpdateAsync(AvailableUpdateInfo, null, CancellationToken.None).ConfigureAwait(true);
                await _updateService.ApplyUpdateAsync(filePath, CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                IsCheckingForUpdates = false;
                UpdateButtonText = _localizationService.CurrentLanguage == "es" ? "Instalar actualización" : "Install update";
                _notificationService.ShowError(L("String_UpdateFailedTitle", "Update Failed"), ex.Message);
            }
            return;
        }

        try
        {
            IsCheckingForUpdates = true;
            UpdateButtonText = _localizationService.CurrentLanguage == "es" ? "Buscando..." : "Checking...";
            var update = await _updateService.CheckForUpdatesAsync(CancellationToken.None, forceRefresh: true).ConfigureAwait(true);
            if (update != null)
            {
                HasUpdateAvailable = true;
                AvailableUpdateInfo = update;
                AvailableUpdateVersion = update.Version;
                UpdateButtonText = _localizationService.CurrentLanguage == "es" ? $"Instalar v{update.Version}" : $"Install v{update.Version}";
                _notificationService.ShowInfo(
                    _localizationService.CurrentLanguage == "es" ? "Actualización Encontrada" : "Update Found",
                    _localizationService.CurrentLanguage == "es" ? $"BlueStar v{update.Version} está disponible para instalar." : $"BlueStar v{update.Version} is available to install.");
            }
            else
            {
                HasUpdateAvailable = false;
                UpdateButtonText = _localizationService.CurrentLanguage == "es" ? "Buscar actualizaciones" : "Check for updates";
                _notificationService.ShowInfo(
                    _localizationService.CurrentLanguage == "es" ? "Sin Actualizaciones" : "No Updates Found",
                    _localizationService.CurrentLanguage == "es" ? "Estás ejecutando la versión más reciente de BlueStar." : "You are running the latest version of BlueStar.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking for BlueStar updates");
            _notificationService.ShowError(L("String_UpdateCheckFailedTitle", "Update Check Failed"), ex.Message);
            UpdateButtonText = _localizationService.CurrentLanguage == "es" ? "Buscar actualizaciones" : "Check for updates";
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }
}
