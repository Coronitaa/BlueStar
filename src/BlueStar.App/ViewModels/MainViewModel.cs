using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BlueStar.App.Views;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BlueStar.App.ViewModels;

/// <summary>
/// Main window ViewModel controlling AppShell navigation, active downloads, real-time Steam status, and toast notifications.
/// </summary>
public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly DownloadQueueManager _downloadQueueManager;
    private readonly ISteamStatusService _steamStatusService;
    private readonly INotificationService _notificationService;
    private readonly IUpdateService _updateService;
    private readonly IInstanceManager _instanceManager;
    private readonly IGameLauncher? _gameLauncher;
    private readonly IDepotBoxApiClient? _apiClient;
    private readonly IBackgroundTaskService _backgroundTaskService;
    private readonly ICommunityStatsService? _statsService;
    private readonly IGamepadInputService? _gamepad;
    private readonly SynchronizationContext _uiContext;
    private readonly CancellationTokenSource _cts = new();
    private BigPictureWindow? _activeBigPictureWindow;
    private bool _isDisposed;

    private readonly System.Collections.Specialized.NotifyCollectionChangedEventHandler _queueCollectionChangedHandler;
    private readonly EventHandler _queueChangedHandler;
    private readonly EventHandler<SteamStatus> _steamStatusChangedHandler;
    private readonly EventHandler _tasksChangedHandler;
    private readonly EventHandler _instancesChangedHandler;
    private readonly EventHandler<(Guid InstanceId, bool IsRunning)>? _runningStateChangedHandler;

    public IBackgroundTaskService BackgroundTaskService => _backgroundTaskService;

    [ObservableProperty]
    private bool _hasActiveTasks;

    [ObservableProperty]
    private int _activeTasksCount;

    [ObservableProperty]
    private string _backgroundTaskStatusText = string.Empty;

    [ObservableProperty]
    private double _totalTasksProgressPercentage;

    [ObservableProperty]
    private bool _hasMultipleActiveTasks;

    [ObservableProperty]
    private System.Collections.ObjectModel.ObservableCollection<BackgroundTaskItem> _activeBackgroundTasks = new();

    [ObservableProperty]
    private bool _isTasksFlyoutOpen;

    [ObservableProperty]
    private string? _currentInstanceTitle;

    public System.Collections.ObjectModel.ReadOnlyObservableCollection<NotificationItem> Notifications => _notificationService.Notifications;

    [ObservableProperty]
    private UserControl? _currentView;

    /// <summary>The Explore page, built once and reused. See <see cref="GetExploreView"/>.</summary>
    private BrowseView? _exploreView;

    partial void OnCurrentViewChanged(UserControl? oldValue, UserControl? newValue)
    {
        if (oldValue?.DataContext is ISharedViewModel) return;

        if (oldValue?.DataContext is IDisposable oldDisposable && !ReferenceEquals(oldDisposable, newValue?.DataContext))
        {
            try
            {
                oldDisposable.Dispose();
            }
            catch { }
        }
    }

    [ObservableProperty]
    private string? _selectedNavigation = "Home";

    private string _currentlyLoadedPage = string.Empty;

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private int _activeDownloadsCount;

    [ObservableProperty]
    private bool _hasActiveDownloads;

    [ObservableProperty]
    private int _pausedDownloadsCount;

    [ObservableProperty]
    private bool _hasPausedDownloads;

    [ObservableProperty]
    private bool _hasNonDownloadOperation;

    [ObservableProperty]
    private int _totalPendingDownloadsCount;

    [ObservableProperty]
    private bool _hasPendingOrActiveDownloads;

    // ── App Startup Loading State ──
    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _startupStatusText = "Starting BlueStar...";

    // ── Sidebar State & Recent Shortcuts ──
    [ObservableProperty]
    private System.Collections.ObjectModel.ObservableCollection<GameInstance> _recentShortcuts = new();

    [ObservableProperty]
    private Guid? _selectedRecentInstanceId;

    [ObservableProperty]
    private bool _isSidebarImportMenuOpen;

    // ── Live Downloads Tracker ──
    [ObservableProperty]
    private string _downloadsButtonText = "Downloads";

    [ObservableProperty]
    private bool _hasMultipleActiveDownloads;

    // ── Steam Live Status ──
    [ObservableProperty]
    private bool _isSteamRunning;

    [ObservableProperty]
    private string _steamPersonaName = string.Empty;

    [ObservableProperty]
    private string _steamStatusText = "Steam: Checking...";

    [ObservableProperty]
    private string _steamTooltipText = "Steam client status";

    // ── App Update Available State ──
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateBannerVisible))]
    private bool _isAppUpdateAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateBannerVisible))]
    private bool _isUpdateBannerDismissed;

    [ObservableProperty]
    private bool _installUpdateAfterDownloadsPending;

    public bool IsUpdateBannerVisible => IsAppUpdateAvailable && !IsUpdateBannerDismissed;

    [ObservableProperty]
    private string _activeSpeedPillText = string.Empty;

    [ObservableProperty]
    private bool _isActiveSpeedPillVisible;

    public System.Collections.ObjectModel.ObservableCollection<GameInstance> InstalledQuickList { get; } = [];

    [ObservableProperty]
    private string _installedCountBadgeText = "0";

    public CommandPaletteViewModel CommandPalette { get; } = new();

    [ObservableProperty]
    private string _appUpdateVersion = string.Empty;

    [ObservableProperty]
    private string _appUpdateButtonText = string.Empty;

    [ObservableProperty]
    private string _appUpdateTooltipText = string.Empty;

    [ObservableProperty]
    private UpdateInfo? _availableAppUpdate;

    private readonly IMetadataProvider? _metadataProvider;
    private readonly IPrerequisiteService? _prerequisiteService;
    private readonly BlueStar.Infrastructure.Storage.AppSettingsService? _appSettings;
    private readonly INexusModsService? _nexusModsService;

    // ── System Requirements State ──
    [ObservableProperty]
    private bool _isSystemRequirementsModalOpen;

    [ObservableProperty]
    private System.Collections.ObjectModel.ObservableCollection<PrerequisiteItem> _systemPrerequisites = [];

    [ObservableProperty]
    private bool _isScanningSystemPrerequisites;

    [ObservableProperty]
    private bool _isInstallingSystemPrerequisites;

    [ObservableProperty]
    private string _systemPrerequisitesInstallStatusText = string.Empty;

    [ObservableProperty]
    private bool _checkRequirementsOnStartup = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MissingRequirementsSummaryText))]
    private int _missingPrerequisitesCount;

    [ObservableProperty]
    private bool _hasMissingRequirements;

    public string MissingRequirementsSummaryText
    {
        get
        {
            var isSpanish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("es", StringComparison.OrdinalIgnoreCase);
            var format = System.Windows.Application.Current?.TryFindResource("String_MissingPrereqsCountFormat") as string;
            if (string.IsNullOrWhiteSpace(format))
            {
                format = isSpanish ? "Componentes requeridos faltantes ({0})" : "Missing prerequisite components ({0})";
            }
            return string.Format(format, MissingPrerequisitesCount);
        }
    }

    partial void OnCheckRequirementsOnStartupChanged(bool value)
    {
        if (_appSettings != null)
        {
            _ = _appSettings.SetCheckSystemRequirementsOnStartupAsync(value);
        }
    }

    private readonly ILocalizationService? _localizationService;
    private readonly BlueStar.App.Services.AppearanceService? _appearance;

    /// <summary>Where the navigation sits: "classic", "right", "wide" or "top". Changes live from the BLU card.</summary>
    public string ShellLayout => _appearance?.LayoutId ?? BlueStar.App.Services.AppearanceService.Free.Layout.Id;

    /// <summary>Nav is a bar along the top or bottom (top, bottom, theater): items flow horizontally.</summary>
    public bool IsShellHorizontal => ShellLayout is "top" or "bottom" or "theater";

    /// <summary>Nav is a column on the left (classic, wide, floating, compact); the title-bar brand sits above it.</summary>
    public bool HasLeftNav => !(IsShellHorizontal || ShellLayout == "right");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGamepadBigPictureCue))]
    private bool _isBluMember;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGamepadBigPictureCue))]
    private bool _isBigPictureEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGamepadBigPictureCue))]
    [NotifyPropertyChangedFor(nameof(BigPictureCueKeyLabel))]
    private bool _isGamepadConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BigPictureCueKeyLabel))]
    private GamepadControllerType _activeGamepadType = GamepadControllerType.Generic;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBigPictureHoldActive))]
    [NotifyPropertyChangedFor(nameof(BigPictureHoldFillOpacity))]
    private double _bigPictureHoldProgress;

    private bool _isKeyboardBigPictureHoldActive;
    private bool _keyboardBigPictureHoldFired;

    public bool IsBigPictureHoldActive => BigPictureHoldProgress > 0.01;
    public double BigPictureHoldFillOpacity => Math.Clamp((BigPictureHoldProgress / 100.0) * 0.55, 0.0, 0.55);
    public bool ShowGamepadBigPictureCue => IsBigPictureEnabled;
    public bool IsKeyboardBigPictureHoldActive => _isKeyboardBigPictureHoldActive;
    public bool IsBigPictureWindowOpen => _activeBigPictureWindow != null;
    public string BigPictureCueKeyLabel => !IsGamepadConnected
        ? "Home"
        : (ActiveGamepadType == GamepadControllerType.PlayStation ? "Create" : "Select");

    private IReadOnlyList<GameInstance> _cachedPaletteInstances = [];

    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(ShellLayout));
        OnPropertyChanged(nameof(IsShellHorizontal));
        OnPropertyChanged(nameof(HasLeftNav));
    }

    private void OnMembershipChanged(bool isActive) => _uiContext.Post(_ => IsBluMember = isActive, null);

    /// <summary>What the shell backdrop paints now; it follows the live appearance.</summary>
    public BlueStar.App.Services.Appearance Backdrop => BlueStar.App.Services.AppearanceService.Applied;

    /// <summary>The backdrop animates unless the user turned animations off (free for everyone).</summary>
    public bool BackdropAnimated => _appearance?.AnimationsEnabled ?? true;

    private void OnAppliedChanged(object? sender, EventArgs e) =>
        _uiContext.Post(_ => OnPropertyChanged(nameof(Backdrop)), null);

    private void OnAnimationsChanged(object? sender, EventArgs e) =>
        _uiContext.Post(_ => OnPropertyChanged(nameof(BackdropAnimated)), null);

    public MainViewModel(
        DownloadQueueManager downloadQueueManager,
        ISteamStatusService steamStatusService,
        INotificationService notificationService,
        IUpdateService updateService,
        IInstanceManager instanceManager,
        IBackgroundTaskService backgroundTaskService,
        IGameLauncher? gameLauncher = null,
        IDepotBoxApiClient? apiClient = null,
        IMetadataProvider? metadataProvider = null,
        IPrerequisiteService? prerequisiteService = null,
        BlueStar.Infrastructure.Storage.AppSettingsService? appSettings = null,
        ICommunityStatsService? statsService = null,
        INexusModsService? nexusModsService = null,
        ILocalizationService? localizationService = null,
        BlueStar.App.Services.AppearanceService? appearance = null,
        BlueStar.Core.Interfaces.IBluMembership? membership = null,
        IGamepadInputService? gamepad = null)
    {
        _downloadQueueManager = downloadQueueManager;
        _steamStatusService = steamStatusService;
        _notificationService = notificationService;
        _updateService = updateService;
        _instanceManager = instanceManager;
        _backgroundTaskService = backgroundTaskService;
        _gameLauncher = gameLauncher;
        _apiClient = apiClient;
        _metadataProvider = metadataProvider;
        _prerequisiteService = prerequisiteService;
        _appSettings = appSettings;
        _statsService = statsService;
        _nexusModsService = nexusModsService;
        _localizationService = localizationService;
        _appearance = appearance;
        _gamepad = gamepad;
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        if (_appearance != null)
        {
            _appearance.LayoutChanged += OnLayoutChanged;
            _appearance.MembershipChanged += OnMembershipChanged;
            _appearance.AnimationsChanged += OnAnimationsChanged;
            BlueStar.App.Services.AppearanceService.AppliedChanged += OnAppliedChanged;
        }
        try { IsBluMember = membership?.GetCurrent().IsActive ?? false; }
        catch (Exception ex)
        {
            App.Services.GetService<ILogger<MainViewModel>>()?.LogWarning(ex, "Could not read the BLU membership");
            IsBluMember = false;
        }
        // The baseline of the change events: otherwise the first "lapsed" after startup would look like no change.
        _appearance?.NotifyMembership(IsBluMember);

        if (_appSettings != null)
        {
            CheckRequirementsOnStartup = _appSettings.CheckSystemRequirementsOnStartup;
            IsBigPictureEnabled = true;
            _appSettings.SettingsChanged += (_, _) => _uiContext.Post(_ =>
            {
                IsBigPictureEnabled = true;
            }, null);
        }

        if (_localizationService != null)
        {
            _localizationService.LanguageChanged += (_, _) =>
            {
                _uiContext.Post(_ =>
                {
                    OnPropertyChanged(nameof(MissingRequirementsSummaryText));
                    RefreshAppUpdateTexts();
                    _ = ScanSystemRequirementsAsync(autoPromptModal: false);
                }, null);
            };
        }

        _queueCollectionChangedHandler = (_, _) => _uiContext.Post(_ => UpdateDownloadStats(), null);
        _queueChangedHandler = (_, _) => _uiContext.Post(_ => UpdateDownloadStats(), null);
        _steamStatusChangedHandler = OnSteamStatusChanged;
        _tasksChangedHandler = (_, _) => _uiContext.Post(_ => UpdateBackgroundTaskStats(), null);
        _instancesChangedHandler = (_, _) => ScheduleRefreshRecentShortcuts();

        _downloadQueueManager.Queue.CollectionChanged += _queueCollectionChangedHandler;
        _downloadQueueManager.QueueChanged += _queueChangedHandler;
        _steamStatusService.StatusChanged += _steamStatusChangedHandler;
        _backgroundTaskService.TasksChanged += _tasksChangedHandler;
        _instanceManager.InstancesChanged += _instancesChangedHandler;

        if (_gameLauncher != null)
        {
            _runningStateChangedHandler = (_, _) => _ = RefreshRecentShortcutsAsync();
            _gameLauncher.RunningStateChanged += _runningStateChangedHandler;
        }

        if (_gamepad != null)
        {
            IsGamepadConnected = _gamepad.IsControllerConnected;
            ActiveGamepadType = _gamepad.ActiveControllerType;
            _gamepad.ConnectionChanged += OnGamepadConnectionChanged;
            _gamepad.ControllerTypeChanged += OnGamepadControllerTypeChanged;
            _gamepad.BigPictureHoldProgressChanged += OnGamepadHoldProgressChanged;
            _gamepad.BigPictureHoldCompleted += OnGamepadHoldCompleted;
            _gamepad.Start();
        }

        // Initialize state
        UpdateDownloadStats();
        UpdateSteamProperties(_steamStatusService.CurrentStatus);

        // Default navigation landing page is Home Dashboard
        Navigate("Home");

        CommandPalette.Configure(
            BuildCommandPaletteItems,
            q =>
            {
                Navigate("Explore");
                var (_, bvm) = GetExploreView();
                bvm.SearchQuery = q;
            },
            L);

        // Handle initial startup loading & update check
        _ = InitializeStartupAsync();
    }

    private async Task InitializeStartupAsync()
    {
        try
        {
            StartupStatusText = "Loading local instances and manifests...";
            await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(true);

            StartupStatusText = "Analyzing system requirements...";
            await ScanSystemRequirementsAsync(autoPromptModal: true).ConfigureAwait(true);

            StartupStatusText = "Ready!";

            // Trigger smooth exit transition
            IsLoading = false;
            await RefreshRecentShortcutsAsync().ConfigureAwait(false);

            // Queue community games preloading in bottom-right taskbar
            QueueCommunityGamesLoadingBackgroundTask();

            // Queue background game updates check in bottom-right task bar
            QueueGameUpdatesCheckBackgroundTask();

            // Queue background platform installation verification (Steam, Epic Games, Microsoft Store)
            QueuePlatformInstallVerificationBackgroundTask();
        }
        catch
        {
            IsLoading = false;
        }

        await CheckAppUpdatesOnStartupAsync().ConfigureAwait(true);
    }

    private void QueueCommunityGamesLoadingBackgroundTask()
    {
        if (_statsService == null) return;

        _backgroundTaskService.QueueTask(
            "Loading Community Games",
            "Community Feeds",
            async (progress, ct) =>
            {
                progress.Report(new BlueStar.Core.Models.BackgroundTaskProgress(10, "Fetching community feeds...", "Downloading"));
                await _statsService.PreloadBlueStarFeedsAsync(ct).ConfigureAwait(false);
                progress.Report(new BlueStar.Core.Models.BackgroundTaskProgress(100, "Community games loaded.", "Complete"));
            });
    }

    [RelayCommand]
    public void ToggleSteam()
    {
        if (IsSteamRunning)
        {
            _steamStatusService.BringSteamToFront();
        }
        else
        {
            _steamStatusService.LaunchSteamHidden();
        }
    }

    [RelayCommand]
    public async Task UpdateAppAsync()
    {
        var pendingPath = BlueStar.Infrastructure.Update.GitHubUpdateService.GetPendingUpdateFilePath();
        if (!string.IsNullOrWhiteSpace(pendingPath))
        {
            await _updateService.ApplyUpdateAsync(pendingPath, CancellationToken.None).ConfigureAwait(true);
            return;
        }

        if (AvailableAppUpdate != null)
        {
            if (_updateService.IsPackaged)
            {
                _updateService.OpenStoreForUpdates();
            }
            else
            {
                await DownloadAndPromptUpdateAsync(AvailableAppUpdate).ConfigureAwait(true);
            }
        }
    }

    private bool _appUpdateDownloaded;

    private string L(string key, string fallback) => _localizationService?.GetString(key, fallback) ?? fallback;

    /// <summary>Update button and tooltip in the current UI language (also re-run when the language changes).</summary>
    private void RefreshAppUpdateTexts()
    {
        if (string.IsNullOrEmpty(AppUpdateVersion) && !_appUpdateDownloaded) return;
        AppUpdateButtonText = string.IsNullOrEmpty(AppUpdateVersion)
            ? L("String_AppUpdateButton", "Update")
            : string.Format(L("String_AppUpdateButtonFormat", "Update to {0}"), AppUpdateVersion);
        AppUpdateTooltipText = _appUpdateDownloaded
            ? L("String_AppUpdateReadyTooltip", "Update ready to install. Click to restart and update.")
            : string.Format(L("String_AppUpdateAvailableTooltipFormat", "BlueStar {0} is available. Click to update."), AppUpdateVersion);
    }

    private async Task CheckAppUpdatesOnStartupAsync()
    {
        // 1. Check if a downloaded update from a previous session is pending
        var pendingPath = BlueStar.Infrastructure.Update.GitHubUpdateService.GetPendingUpdateFilePath();
        if (!string.IsNullOrWhiteSpace(pendingPath))
        {
            var fileName = Path.GetFileNameWithoutExtension(pendingPath);
            var match = Regex.Match(fileName, @"\d+(\.\d+)+");
            var pendingVer = match.Success ? match.Value : string.Empty;

            IsAppUpdateAvailable = true;
            AppUpdateVersion = pendingVer;
            _appUpdateDownloaded = true;
            RefreshAppUpdateTexts();

            _notificationService.ShowInfo(
                L("String_AppUpdateReadyTitle", "Update Ready"),
                L("String_AppUpdateReadyMessage", "A newer version of BlueStar was downloaded and is ready to install."),
                duration: TimeSpan.FromSeconds(30),
                actionText: L("String_AppUpdateNow", "Update Now"),
                action: () =>
                {
                    _ = _updateService.ApplyUpdateAsync(pendingPath, CancellationToken.None);
                });
            return;
        }

        // 2. Check for new versions from GitHub repository
        try
        {
            await Task.Delay(2000); // Allow initial UI render
            var update = await _updateService.CheckForUpdatesAsync(CancellationToken.None).ConfigureAwait(true);
            if (update != null)
            {
                AvailableAppUpdate = update;
                AppUpdateVersion = update.Version;
                _appUpdateDownloaded = false;
                RefreshAppUpdateTexts();
                IsAppUpdateAvailable = true;

                if (_updateService.IsPackaged)
                {
                    _notificationService.ShowInfo(
                        L("String_AppUpdateNewTitle", "New BlueStar Version"),
                        string.Format(L("String_AppUpdateStoreMessageFormat", "BlueStar v{0} is available on the Microsoft Store."), update.Version),
                        duration: TimeSpan.FromSeconds(30),
                        actionText: L("String_AppUpdateInStore", "Update in Store"),
                        action: () =>
                        {
                            _updateService.OpenStoreForUpdates();
                        });
                }
                else
                {
                    _notificationService.ShowInfo(
                        L("String_AppUpdateNewTitle", "New BlueStar Version"),
                        string.Format(L("String_AppUpdateAvailableMessageFormat", "BlueStar v{0} is available."), update.Version),
                        duration: TimeSpan.FromSeconds(25),
                        actionText: L("String_AppUpdateDownload", "Download"),
                        action: () =>
                        {
                            _ = DownloadAndPromptUpdateAsync(update);
                        });
                }
            }
        }
        catch { }
    }

    private async Task DownloadAndPromptUpdateAsync(UpdateInfo update)
    {
        _notificationService.ShowInfo(
            L("String_AppUpdateDownloadingTitle", "Downloading Update"),
            string.Format(L("String_AppUpdateDownloadingMessageFormat", "Downloading BlueStar v{0} in the background..."), update.Version));
        try
        {
            var installerPath = await _updateService.DownloadUpdateAsync(update, null, CancellationToken.None).ConfigureAwait(true);
            _notificationService.ShowSuccess(
                L("String_AppUpdateReadyTitle", "Update Ready"),
                string.Format(L("String_AppUpdateDownloadedMessageFormat", "BlueStar v{0} downloaded successfully. Click to restart and update."), update.Version),
                duration: TimeSpan.FromSeconds(40),
                actionText: L("String_AppUpdateButton", "Update"),
                action: () =>
                {
                    _ = _updateService.ApplyUpdateAsync(installerPath, CancellationToken.None);
                });
        }
        catch (Exception ex)
        {
            _notificationService.ShowError(L("String_AppUpdateDownloadFailedTitle", "Failed to Download Update"), ex.Message);
        }
    }

    private void QueueGameUpdatesCheckBackgroundTask()
    {
        if (_metadataProvider is not BlueStar.Infrastructure.Metadata.SteamStoreApiClient steamClient)
            return;

        _backgroundTaskService.QueueTask(
            "Game Updates Check",
            "Library Instances",
            async (progress, ct) =>
            {
                var instances = (await _instanceManager.GetAllAsync(ct).ConfigureAwait(false)).ToList();
                if (instances.Count == 0)
                {
                    progress.Report(new BlueStar.Core.Models.BackgroundTaskProgress(100, "No installed games to scan.", "Complete"));
                    return;
                }

                int checkedCount = 0;
                int updatesFound = 0;
                int skippedCount = 0;
                for (int i = 0; i < instances.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    var inst = instances[i];
                    var pct = (double)i / instances.Count * 100.0;

                    // Per-instance opt-out (Instance -> Settings -> Disable Update Checks).
                    if (inst.DisableUpdateChecks)
                    {
                        skippedCount++;
                        progress.Report(new BlueStar.Core.Models.BackgroundTaskProgress(pct, $"Skipping {inst.Name} (update checks disabled)...", "Analyzing"));
                        continue;
                    }

                    progress.Report(new BlueStar.Core.Models.BackgroundTaskProgress(pct, $"Checking {inst.Name} ({i + 1}/{instances.Count})...", "Analyzing"));

                    try
                    {
                        var (status, desc) = await BlueStar.Infrastructure.Services.GameUpdateDetectionHelper.CheckInstanceUpdateAsync(inst, steamClient, ct).ConfigureAwait(false);
                        if (status == UpdateCheckStatus.UpdateAvailable)
                        {
                            if (!inst.HasUpdateAvailable || !string.Equals(inst.UpdateDescription, desc, StringComparison.Ordinal))
                            {
                                var updated = inst with
                                {
                                    HasUpdateAvailable = true,
                                    UpdateDescription = desc
                                };
                                await _instanceManager.UpdateAsync(updated, ct).ConfigureAwait(false);
                            }
                            updatesFound++;
                        }
                        else if (status == UpdateCheckStatus.UpToDate)
                        {
                            if (inst.HasUpdateAvailable || inst.UpdateDescription != null)
                            {
                                var updated = inst with
                                {
                                    HasUpdateAvailable = false,
                                    UpdateDescription = null
                                };
                                await _instanceManager.UpdateAsync(updated, ct).ConfigureAwait(false);
                            }
                        }
                        // When status is UpdateCheckStatus.Unknown, preserve existing known state
                    }
                    catch { }

                    checkedCount++;
                }

                var skippedNote = skippedCount > 0 ? $" ({skippedCount} skipped - update checks disabled)" : string.Empty;
                var finalMessage = updatesFound > 0
                    ? $"Scan complete: {updatesFound} update(s) detected across {checkedCount} games.{skippedNote}"
                    : $"Scan complete: All {checkedCount} games are up to date.{skippedNote}";
                progress.Report(new BlueStar.Core.Models.BackgroundTaskProgress(100, finalMessage, "Complete"));
            });
    }

    private void QueuePlatformInstallVerificationBackgroundTask()
    {
        _backgroundTaskService.QueueTask(
            "Platform Install Verification",
            "Steam / Epic / Microsoft Store",
            async (progress, ct) =>
            {
                var instances = (await _instanceManager.GetAllAsync(ct).ConfigureAwait(false))
                    .Where(i => i.IsExternalPlatformGame)
                    .ToList();

                if (instances.Count == 0)
                {
                    progress.Report(new BlueStar.Core.Models.BackgroundTaskProgress(100, "No external platform instances to verify.", "Complete"));
                    return;
                }

                int missingCount = 0;
                for (int i = 0; i < instances.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    var inst = instances[i];
                    var pct = (double)i / instances.Count * 100.0;
                    progress.Report(new BlueStar.Core.Models.BackgroundTaskProgress(pct, $"Verifying {inst.Name} ({i + 1}/{instances.Count})...", "Verifying"));

                    try
                    {
                        var isPresent = await BlueStar.Infrastructure.Platforms.PlatformInstallVerificationService
                            .IsPlatformInstallPresentAsync(inst, ct)
                            .ConfigureAwait(false);

                        if (!isPresent)
                            missingCount++;

                        var targetMissing = !isPresent;
                        var targetStatus = targetMissing
                            ? BlueStar.Core.Models.InstanceStatus.NotInstalled
                            : (inst.Status == BlueStar.Core.Models.InstanceStatus.NotInstalled &&
                               !string.IsNullOrWhiteSpace(inst.ExecutablePath) &&
                               File.Exists(inst.ExecutablePath)
                                ? BlueStar.Core.Models.InstanceStatus.Ready
                                : inst.Status);

                        if (inst.IsPlatformInstallMissing != targetMissing || inst.Status != targetStatus)
                        {
                            var updated = inst with
                            {
                                IsPlatformInstallMissing = targetMissing,
                                Status = targetStatus
                            };
                            await _instanceManager.UpdateAsync(updated, ct).ConfigureAwait(false);
                        }
                    }
                    catch { }
                }

                var finalMessage = missingCount > 0
                    ? $"Verification complete: {missingCount} platform game(s) no longer installed."
                    : $"Verification complete: All {instances.Count} platform game(s) verified.";
                progress.Report(new BlueStar.Core.Models.BackgroundTaskProgress(100, finalMessage, "Complete"));
            });
    }

    private void OnSteamStatusChanged(object? sender, SteamStatus status)
    {
        _uiContext.Post(_ => UpdateSteamProperties(status), null);
    }

    private void UpdateSteamProperties(SteamStatus status)
    {
        IsSteamRunning = status.IsRunning;
        SteamPersonaName = status.DisplayName;
        SteamStatusText = status.StatusText;

        if (status.IsRunning)
        {
            var idText = status.SteamId64.HasValue ? $" (ID: {status.SteamId64})" : "";
            SteamTooltipText = string.Format(L("String_SteamTooltipConnectedFormat", "Steam connected ({0}{1})\nClick to bring Steam to the front."), status.DisplayName, idText);
        }
        else
        {
            SteamTooltipText = L("String_SteamTooltipDisconnected", "Steam is not connected\nClick to start Steam in the system tray.");
        }
    }

    private readonly System.Collections.Generic.Dictionary<DownloadJobItem, System.ComponentModel.PropertyChangedEventHandler> _subscribedJobs = new();

    private void UpdateDownloadStats()
    {
        // 1. Remove jobs that are no longer in the queue
        var currentQueueJobs = _downloadQueueManager.Queue.ToHashSet();
        var jobsToRemove = _subscribedJobs.Keys.Where(j => !currentQueueJobs.Contains(j)).ToList();
        foreach (var job in jobsToRemove)
        {
            if (_subscribedJobs.Remove(job, out var handler))
            {
                job.PropertyChanged -= handler;
            }
        }

        // 2. Subscribe to any new jobs for live progress and speed
        foreach (var job in _downloadQueueManager.Queue)
        {
            if (!_subscribedJobs.ContainsKey(job))
            {
                System.ComponentModel.PropertyChangedEventHandler handler = (s, e) =>
                {
                    if (e.PropertyName is nameof(DownloadJobItem.Percentage) or nameof(DownloadJobItem.SpeedBytesPerSec) or nameof(DownloadJobItem.JobStatus) or nameof(DownloadJobItem.Phase) or nameof(DownloadJobItem.OperationPhase))
                    {
                        _uiContext.Post(_ => UpdateDownloadStats(), null);
                    }
                };
                _subscribedJobs[job] = handler;
                job.PropertyChanged += handler;
            }
        }

        var activeDownloadingJobs = _downloadQueueManager.Queue.Where(j => j.JobStatus == DownloadJobStatus.Downloading).ToList();
        var pausedJobs = _downloadQueueManager.Queue.Where(j => j.JobStatus == DownloadJobStatus.Paused).ToList();
        var queuedJobs = _downloadQueueManager.Queue.Where(j => j.JobStatus == DownloadJobStatus.Queued).ToList();
        var pendingOrActiveJobs = _downloadQueueManager.Queue.Where(j => j.JobStatus is DownloadJobStatus.Downloading or DownloadJobStatus.Queued or DownloadJobStatus.Paused).ToList();

        var totalJobs = _downloadQueueManager.Queue.Count;
        var completedJobs = _downloadQueueManager.Queue.Count(j => j.IsCompleted);

        var activeCount = activeDownloadingJobs.Count;
        var pausedCount = pausedJobs.Count;
        var totalPendingCount = pendingOrActiveJobs.Count;

        ActiveDownloadsCount = activeCount;
        PausedDownloadsCount = pausedCount;
        TotalPendingDownloadsCount = totalPendingCount;

        HasActiveDownloads = activeCount > 0;
        HasPausedDownloads = pausedCount > 0 && activeCount == 0;
        HasNonDownloadOperation = activeDownloadingJobs.Any(j => j.IsNonDownloadOperation);
        HasPendingOrActiveDownloads = totalPendingCount > 0;
        HasMultipleActiveDownloads = activeCount > 1;

        if (totalPendingCount == 0)
        {
            DownloadsButtonText = "Downloads";
            ActiveSpeedPillText = string.Empty;
            IsActiveSpeedPillVisible = false;
            StatusText = totalJobs > 0 && completedJobs == totalJobs ? "All downloads completed" : "Ready";
            if (InstallUpdateAfterDownloadsPending && AvailableAppUpdate != null)
            {
                InstallUpdateAfterDownloadsPending = false;
                _ = DownloadAndPromptUpdateAsync(AvailableAppUpdate);
            }
        }
        else if (activeCount == 1)
        {
            var singleJob = activeDownloadingJobs[0];
            var gameName = singleJob.Instance?.Name ?? "Game";
            var pct = singleJob.Percentage;
            // Outside the download phase the speed slot shows the operation instead
            // (Validando / Instalando), and the % tracks that operation.
            var detail = singleJob.OperationLabel;
            ActiveSpeedPillText = detail;
            IsActiveSpeedPillVisible = true;
            DownloadsButtonText = $"{gameName} ({pct:F0}%) • {detail}";
            StatusText = $"{singleJob.FriendlyPhase} {gameName} ({pct:F0}%) • {detail}";
        }
        else if (activeCount > 1)
        {
            var totalSpeed = activeDownloadingJobs.Sum(j => j.SpeedBytesPerSec);
            var formattedSpeed = FormatSpeed(totalSpeed);
            ActiveSpeedPillText = formattedSpeed;
            IsActiveSpeedPillVisible = true;
            DownloadsButtonText = $"Downloads ({completedJobs}/{totalJobs}) • {formattedSpeed}";
            StatusText = $"{activeCount} downloads active ({completedJobs}/{totalJobs} completed) • {formattedSpeed}";
        }
        else if (pausedCount > 0)
        {
            ActiveSpeedPillText = string.Empty;
            IsActiveSpeedPillVisible = false;
            DownloadsButtonText = "Downloads: Paused";
            StatusText = pausedCount == 1 ? "1 download paused in queue" : $"{pausedCount} downloads paused in queue";
        }
        else
        {
            ActiveSpeedPillText = string.Empty;
            IsActiveSpeedPillVisible = false;
            DownloadsButtonText = "Downloads: Queued";
            StatusText = queuedJobs.Count == 1 ? "1 download queued" : $"{queuedJobs.Count} downloads queued";
        }
    }

    private static string FormatSpeed(double bytesPerSec)
    {
        return bytesPerSec switch
        {
            > 1024 * 1024 * 1024 => $"{bytesPerSec / (1024.0 * 1024.0 * 1024.0):F1} GB/s",
            > 1024 * 1024 => $"{bytesPerSec / (1024.0 * 1024.0):F1} MB/s",
            > 1024 => $"{bytesPerSec / 1024.0:F1} KB/s",
            > 0 => $"{bytesPerSec:F0} B/s",
            _ => "0 KB/s"
        };
    }

    /// <summary>
    /// Dismisses a notification by its ID.
    /// </summary>
    [RelayCommand]
    public void DismissNotification(Guid id)
    {
        _notificationService.Dismiss(id);
    }

    #region Navigation & History (Mouse 4 & 5 Support)

    private const int MaxHistoryDepth = 30;
    private readonly Stack<NavigationEntry> _backStack = new();
    private readonly Stack<NavigationEntry> _forwardStack = new();
    private bool _isNavigatingHistory;

    private sealed record NavigationEntry(
        string Page,
        object? Parameter = null,
        string? CategoryId = null,
        string? Tab = null,
        double ScrollOffset = 0);

    public bool CanGoBack => _backStack.Count > 0;
    public bool CanGoForward => _forwardStack.Count > 0;

    private void PushNavigation(string page, object? parameter = null, string? categoryId = null)
    {
        if (_isNavigatingHistory) return;

        var current = GetCurrentNavigationEntry();
        if (current != null)
        {
            _backStack.Push(current);
            if (_backStack.Count > MaxHistoryDepth)
            {
                var temp = _backStack.ToArray();
                _backStack.Clear();
                for (int i = Math.Min(temp.Length - 1, MaxHistoryDepth - 1); i >= 0; i--)
                {
                    _backStack.Push(temp[i]);
                }
            }
            _forwardStack.Clear();
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(CanGoForward));
            GoBackCommand.NotifyCanExecuteChanged();
            GoForwardCommand.NotifyCanExecuteChanged();
        }
    }

    private NavigationEntry? GetCurrentNavigationEntry()
    {
        string page = SelectedNavigation ?? "Home";
        object? param = null;
        string? categoryId = null;
        string? tab = null;
        double scrollOffset = 0;

        if (CurrentView is UserControl uc)
        {
            var sv = FindMainScrollViewer(uc);
            if (sv != null)
            {
                scrollOffset = sv.VerticalOffset;
            }
        }

        if (CurrentView is InstanceDetailView && CurrentView.DataContext is InstanceDetailViewModel idvm && idvm.Instance != null)
        {
            page = "InstanceDetail";
            param = idvm.Instance;
            tab = idvm.SelectedTab;
            return new NavigationEntry(page, param, categoryId, tab, scrollOffset);
        }

        if (!string.IsNullOrWhiteSpace(SelectedNavigation))
        {
            return new NavigationEntry(SelectedNavigation, param, categoryId, tab, scrollOffset);
        }

        if (!string.IsNullOrWhiteSpace(_currentlyLoadedPage))
        {
            return new NavigationEntry(_currentlyLoadedPage, param, categoryId, tab, scrollOffset);
        }

        return null;
    }

    private static ScrollViewer? FindMainScrollViewer(DependencyObject? root)
    {
        if (root == null) return null;
        if (root is ScrollViewer sv) return sv;

        if (root is ContentControl cc && cc.Content is DependencyObject contentDep)
        {
            var foundInContent = FindMainScrollViewer(contentDep);
            if (foundInContent != null) return foundInContent;
        }

        if (root is Panel panel)
        {
            foreach (UIElement child in panel.Children)
            {
                var found = FindMainScrollViewer(child);
                if (found != null) return found;
            }
        }

        try
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var found = FindMainScrollViewer(child);
                if (found != null) return found;
            }
        }
        catch { }

        return null;
    }

    [RelayCommand]
    public void GoBack()
    {
        if (_backStack.Count == 0) return;

        var current = GetCurrentNavigationEntry();
        var prev = _backStack.Pop();
        if (current != null)
        {
            _forwardStack.Push(current);
        }

        _isNavigatingHistory = true;
        try
        {
            ApplyNavigationEntry(prev);
        }
        finally
        {
            _isNavigatingHistory = false;
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(CanGoForward));
            GoBackCommand.NotifyCanExecuteChanged();
            GoForwardCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    public void GoForward()
    {
        if (_forwardStack.Count == 0) return;

        var current = GetCurrentNavigationEntry();
        var next = _forwardStack.Pop();
        if (current != null)
        {
            _backStack.Push(current);
        }

        _isNavigatingHistory = true;
        try
        {
            ApplyNavigationEntry(next);
        }
        finally
        {
            _isNavigatingHistory = false;
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(CanGoForward));
            GoBackCommand.NotifyCanExecuteChanged();
            GoForwardCommand.NotifyCanExecuteChanged();
        }
    }

    private void ApplyNavigationEntry(NavigationEntry entry)
    {
        if (entry.Page == "InstanceDetail")
        {
            var inst = entry.Parameter as GameInstance;
            if (inst == null && SelectedRecentInstanceId.HasValue)
            {
                try
                {
                    inst = _instanceManager.GetByIdAsync(SelectedRecentInstanceId.Value, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch { }
            }

            if (inst != null)
            {
                SelectedRecentInstanceId = inst.Id;
                SelectedNavigation = null;
                CurrentInstanceTitle = inst.Name;
                _currentlyLoadedPage = "InstanceDetail";
                var (view, vm) = GetInstanceDetailView();
                CurrentView = view;
                if (!string.IsNullOrWhiteSpace(entry.Tab))
                {
                    vm.BeginLoadInstance(inst, autoCheckDepotUpdates: false, initialTab: entry.Tab);
                }
                else
                {
                    vm.BeginLoadInstance(inst, autoCheckDepotUpdates: false);
                }
            }
        }
        else if (entry.Page == "ExploreCategory" && !string.IsNullOrWhiteSpace(entry.CategoryId))
        {
            SelectedRecentInstanceId = null;
            CurrentInstanceTitle = null;
            SelectedNavigation = "Explore";
            _currentlyLoadedPage = "Explore";
            var (view, vm) = GetExploreView();
            CurrentView = view;
            vm.ExpandCategory(entry.CategoryId);
        }
        else
        {
            SelectedRecentInstanceId = null;
            CurrentInstanceTitle = null;
            SelectedNavigation = entry.Page;
            _currentlyLoadedPage = entry.Page;

            UserControl? targetView = entry.Page switch
            {
                "Home" => GetHomeView(),
                "Library" or "Instances" => GetLibraryView().View,
                "Browse" or "Explore" => GetExploreView().View,
                "Downloads" => GetDownloadsView().View,
                "Settings" => GetSettingsView(),
                _ => null
            };

            if (targetView != null)
            {
                CurrentView = targetView;

                if (entry.Page == "Home")
                {
                    _ = HomeViewModel.LoadDashboardDataAsync();
                }
                else if (entry.Page is "Library" or "Instances")
                {
                    _ = GetLibraryView().ViewModel.LoadInstancesAsync();
                }
            }
        }

        if (entry.ScrollOffset > 0)
        {
            App.Current?.Dispatcher?.InvokeAsync(() =>
            {
                if (CurrentView is UserControl uc)
                {
                    var sv = FindMainScrollViewer(uc);
                    sv?.ScrollToVerticalOffset(entry.ScrollOffset);
                }
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    #endregion

    private HomeViewModel? _homeViewModel;
    public HomeViewModel HomeViewModel => _homeViewModel ??= CreateHomeViewModel();

    private HomeViewModel CreateHomeViewModel()
    {
        var vm = App.Services.GetRequiredService<HomeViewModel>();
        vm.OnNavigateRequested = Navigate;
        vm.OnSearchInExploreRequested = SearchInExplore;
        vm.OnNavigateToCategoryRequested = NavigateToExploreCategory;
        vm.OnFindSimilarRequested = OpenSimilarInExplore;
        vm.OnManageInstanceRequested = OpenInstanceDetail;
        vm.OnManageInstanceRequestedWithUpdate = (inst, autoCheck) => OpenInstanceDetail(inst, autoCheckUpdates: autoCheck);
        return vm;
    }

    private HomeView? _homeView;
    private HomeView GetHomeView() => _homeView ??= new HomeView { DataContext = HomeViewModel };

    private LibraryView? _libraryView;
    private LibraryViewModel? _libraryViewModel;
    private (LibraryView View, LibraryViewModel ViewModel) GetLibraryView()
    {
        if (_libraryView == null)
        {
            _libraryViewModel = App.Services.GetRequiredService<LibraryViewModel>();
            _libraryViewModel.OnManageInstanceRequested = OpenInstanceDetail;
            _libraryViewModel.OnManageInstanceRequestedWithUpdate = (inst, autoCheck) => OpenInstanceDetail(inst, autoCheckUpdates: autoCheck);
            _libraryViewModel.OnNavigateRequested = Navigate;
            _libraryViewModel.OnDelegateImportStep = step =>
            {
                switch (step)
                {
                    case "Steam": _ = HomeViewModel.OpenSteamImportModalAsync(); break;
                    case "Epic": _ = HomeViewModel.OpenEpicImportModalAsync(); break;
                    case "Microsoft": _ = HomeViewModel.OpenMicrosoftImportModalAsync(); break;
                    case "Zip": HomeViewModel.OpenZipImportModal(); break;
                    case "Folder": HomeViewModel.OpenFolderImportModal(); break;
                }
            };
            _libraryView = new LibraryView { DataContext = _libraryViewModel };
        }
        return (_libraryView, _libraryViewModel!);
    }

    private DownloadsView? _downloadsView;
    private DownloadsViewModel? _downloadsViewModel;
    private (DownloadsView View, DownloadsViewModel ViewModel) GetDownloadsView()
    {
        if (_downloadsView == null)
        {
            _downloadsViewModel = App.Services.GetRequiredService<DownloadsViewModel>();
            _downloadsViewModel.OnOpenInstanceRequested = OpenInstanceDetail;
            _downloadsViewModel.OnOpenSettingsRequested = NavigateToSettingsDownloads;
            _downloadsView = new DownloadsView { DataContext = _downloadsViewModel };
        }
        return (_downloadsView, _downloadsViewModel!);
    }

    private SettingsView? _settingsView;
    private SettingsViewModel? _settingsViewModel;
    private SettingsView GetSettingsView()
    {
        if (_settingsView == null)
        {
            _settingsViewModel = App.Services.GetRequiredService<SettingsViewModel>();
            _settingsView = new SettingsView { DataContext = _settingsViewModel };
        }
        return _settingsView;
    }

    private InstanceDetailView? _instanceDetailView;
    private InstanceDetailViewModel? _instanceDetailViewModel;
    private (InstanceDetailView View, InstanceDetailViewModel ViewModel) GetInstanceDetailView()
    {
        if (_instanceDetailView == null)
        {
            _instanceDetailViewModel = App.Services.GetRequiredService<InstanceDetailViewModel>();
            _instanceDetailViewModel.OnNavigateBack = () =>
            {
                if (CanGoBack) GoBack();
                else Navigate("Library");
            };
            _instanceDetailViewModel.OnOpenBluRequested = NavigateToSettingsBlu;
            _instanceDetailViewModel.OnFindSimilarRequested = OpenSimilarInExplore;
            _instanceDetailViewModel.OnOpenTagRequested = OpenTagInExplore;
            _instanceDetailView = new InstanceDetailView { DataContext = _instanceDetailViewModel };
        }
        return (_instanceDetailView, _instanceDetailViewModel!);
    }

    /// <summary>
    /// Navigates to the specified view.
    /// </summary>
    /// <param name="page">The target page identifier.</param>
    [RelayCommand]
    public void Navigate(string page)
    {
        if (_currentlyLoadedPage == page && SelectedRecentInstanceId == null) return;

        SelectedRecentInstanceId = null;
        CurrentInstanceTitle = null;
        PushNavigation(page);
        SelectedNavigation = page;
        _currentlyLoadedPage = page;

        if (page == "Home")
        {
            CurrentView = GetHomeView();
            _ = HomeViewModel.LoadDashboardDataAsync();
            return;
        }

        if (page is "Library" or "Instances")
        {
            var (view, vm) = GetLibraryView();
            CurrentView = view;
            _ = vm.LoadInstancesAsync();
            return;
        }

        if (page is "Browse" or "Explore")
        {
            CurrentView = GetExploreView().View;
            return;
        }

        if (page == "Downloads")
        {
            CurrentView = GetDownloadsView().View;
            return;
        }

        if (page == "Settings")
        {
            CurrentView = GetSettingsView();
            if (CurrentView?.DataContext is SettingsViewModel { Blu: { } blu })
                blu.IsExpanded = false;
            return;
        }

        CurrentView = page switch
        {
            _ => CurrentView
        };
    }

    /// <summary>
    /// Opens the instance dashboard for a specific game instance.
    /// </summary>
    /// <summary>
    /// Handles an incoming <c>bluestar://</c> deep link (e.g. <c>bluestar://explore/{appId}</c> from the website).
    /// </summary>
    public async Task HandleBlueStarUrlAsync(string url)
    {
        var target = BlueStar.Core.Helpers.BlueStarUriParser.TryParse(url);
        if (target == null) return;

        if (target.Action == BlueStar.Core.Helpers.BlueStarLinkAction.InstanceOrExploreGame)
        {
            var instances = await _instanceManager.GetAllAsync().ConfigureAwait(true);
            var existing = instances.FirstOrDefault(i => i.AppId == target.AppId);
            if (existing != null)
            {
                OpenInstanceDetail(existing);
                return;
            }
        }

        Navigate("Explore");
        await GetExploreView().ViewModel.OpenGameByAppIdAsync(target.AppId).ConfigureAwait(true);
    }

    /// <summary>
    /// Handles an incoming nxm:// URL, finding the matching installed game instance,
    /// opening its detail view, and triggering the mod download and installation.
    /// </summary>
    public async Task HandleNxmUrlAsync(string nxmUrl)
    {
        if (string.IsNullOrWhiteSpace(nxmUrl)) return;
        if (_nexusModsService == null || !_nexusModsService.CanHandleNxmUrl(nxmUrl))
        {
            _notificationService.ShowWarning("Nexus Mods", L("String_NexusInvalidLink", "The link is not a valid Nexus Mods nxm:// link."));
            return;
        }

        var link = _nexusModsService.ParseNxmUrl(nxmUrl);
        if (link == null)
        {
            _notificationService.ShowWarning("Nexus Mods", L("String_NexusUnreadableLink", "Could not read the Nexus Mods nxm:// link."));
            return;
        }

        var instances = await _instanceManager.GetAllAsync().ConfigureAwait(true);
        GameInstance? targetInstance = null;

        // If the current view is already the detail view of the matching game, use it
        if (CurrentView is InstanceDetailView && CurrentView.DataContext is InstanceDetailViewModel currentIdvm && currentIdvm.Instance != null)
        {
            var currentDomain = await _nexusModsService.ResolveGameDomainAsync(currentIdvm.Instance).ConfigureAwait(true);
            if (string.Equals(currentDomain, link.GameDomain, StringComparison.OrdinalIgnoreCase))
            {
                targetInstance = currentIdvm.Instance;
                if (!currentIdvm.ModsTab.RefreshMembership()) { NavigateToSettingsBlu(); return; }
                currentIdvm.SelectedTab = "Mods";
                _ = currentIdvm.InstallNxmUrlAsync(nxmUrl);
                return;
            }
        }

        foreach (var inst in instances)
        {
            var domain = await _nexusModsService.ResolveGameDomainAsync(inst).ConfigureAwait(true);
            if (string.Equals(domain, link.GameDomain, StringComparison.OrdinalIgnoreCase))
            {
                targetInstance = inst;
                break;
            }
        }

        if (targetInstance == null)
        {
            _notificationService.ShowWarning("Nexus Mods", string.Format(L("String_NexusNoInstanceFormat", "Got a Nexus Mods download for '{0}', but no installed instance of that game was found."), link.GameDomain));
            return;
        }

        OpenInstanceDetail(targetInstance);
        if (CurrentView is InstanceDetailView detailView && detailView.DataContext is InstanceDetailViewModel idvm)
        {
            if (!idvm.ModsTab.RefreshMembership()) { NavigateToSettingsBlu(); return; }
            idvm.SelectedTab = "Mods";
            _ = idvm.InstallNxmUrlAsync(nxmUrl);
        }
    }

    public void OpenInstanceDetail(GameInstance instance) => OpenInstanceDetail(instance, autoCheckUpdates: false);

    /// <summary>
    /// Opens the instance dashboard for a specific game instance, optionally auto-checking DepotBox for updates.
    /// </summary>
    public void OpenInstanceDetail(GameInstance instance, bool autoCheckUpdates)
    {
        if (instance == null) return;
        PushNavigation("InstanceDetail", instance);
        SelectedRecentInstanceId = instance.Id;
        CurrentInstanceTitle = instance.Name;
        SelectedNavigation = null;
        _currentlyLoadedPage = "InstanceDetail";
        var (view, vm) = GetInstanceDetailView();
        CurrentView = view;
        vm.BeginLoadInstance(instance, autoCheckDepotUpdates: autoCheckUpdates);
    }

    public void SearchInExplore(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        Navigate("Explore");
        var vm = GetExploreView().ViewModel;
        vm.SearchQuery = query;
        _ = vm.RunSearchAsync();
    }

    /// <summary>
    /// Switches to Explore and filters it by the featured tags of the given title, which is what
    /// "similar games" means. Home shows the store panel but has no filter panel of its own.
    /// </summary>
    public void OpenSimilarInExplore(SearchResult target)
    {
        if (target is null) return;

        Navigate("Explore");

        // Resolving the tags may need a round trip to the store page, so this is deliberately
        // not awaited: Explore is already on screen and fills in when the answer arrives.
        _ = GetExploreView().ViewModel.FindSimilarAsync(target);
    }

    /// <summary>
    /// Switches to Explore and filters it by the given store tag name.
    /// </summary>
    public void OpenTagInExplore(string tagName)
    {
        if (string.IsNullOrWhiteSpace(tagName)) return;

        Navigate("Explore");
        _ = GetExploreView().ViewModel.FilterByTag(tagName);
    }

    /// <summary>
    /// Navigates to the Explore tab, auto-expanding the requested category vertical grid.
    /// </summary>
    public void NavigateToExploreCategory(string categoryId)
    {
        CurrentInstanceTitle = null;
        PushNavigation("ExploreCategory", null, categoryId);
        SelectedNavigation = "Explore";
        _currentlyLoadedPage = "Explore";
        var (view, vm) = GetExploreView();
        CurrentView = view;
        vm.ExpandCategory(categoryId);
    }

    /// <summary>
    /// Returns the one Explore page, building it the first time it is asked for.
    /// </summary>
    /// <remarks>
    /// Both the view and its ViewModel are kept. A new <see cref="BrowseView"/> would re-create
    /// every card and re-run the filter panel's layout, which is most of what the window was
    /// doing while it appeared to hang on the way back into Explore.
    /// </remarks>
    private (BrowseView View, BrowseViewModel ViewModel) GetExploreView()
    {
        if (_exploreView is null)
        {
            var vm = App.Services.GetRequiredService<BrowseViewModel>();
            vm.OnManageInstanceRequested = OpenInstanceDetail;
            vm.OnNavigateToSettingsPreferencesRequested = NavigateToSettingsContentFilters;

            _exploreView = new BrowseView { DataContext = vm };
        }

        return (_exploreView, (BrowseViewModel)_exploreView.DataContext);
    }

    private DateTime _lastSidebarImportMenuCloseTime = DateTime.MinValue;

    partial void OnIsSidebarImportMenuOpenChanged(bool value)
    {
        if (!value) _lastSidebarImportMenuCloseTime = DateTime.Now;
    }

    [RelayCommand]
    public void ToggleSidebarImportMenu()
    {
        if (!IsSidebarImportMenuOpen && (DateTime.Now - _lastSidebarImportMenuCloseTime).TotalMilliseconds < 250) return;
        IsSidebarImportMenuOpen = !IsSidebarImportMenuOpen;
    }

    [RelayCommand]
    public void CloseSidebarImportMenu() => IsSidebarImportMenuOpen = false;

    public void NavigateToSettingsBlu()
    {
        Navigate("Settings");
        if (CurrentView?.DataContext is SettingsViewModel { Blu: { } blu }) blu.IsExpanded = true;
    }

    public void NavigateToSettingsDownloads()
    {
        Navigate("Settings");
        if (CurrentView?.DataContext is SettingsViewModel settingsVm)
        {
            settingsVm.IsDownloadsCleanupExpanded = true;
        }
    }

    public void NavigateToSettingsContentFilters()
    {
        Navigate("Settings");
        if (CurrentView?.DataContext is SettingsViewModel settingsVm)
        {
            settingsVm.IsContentFiltersExpanded = true;
        }
    }

    [RelayCommand]
    public void OpenDownloads() => Navigate("Downloads");

    [RelayCommand]
    public void OpenRecentShortcut(GameInstance instance)
    {
        if (instance == null || SelectedRecentInstanceId == instance.Id) return;
        OpenInstanceDetail(instance);
    }

    [RelayCommand]
    public async Task SidebarImportSteamAsync()
    {
        IsSidebarImportMenuOpen = false;
        await HomeViewModel.OpenSteamImportModalAsync();
    }

    [RelayCommand]
    public async Task SidebarImportEpicAsync()
    {
        IsSidebarImportMenuOpen = false;
        await HomeViewModel.OpenEpicImportModalAsync();
    }

    [RelayCommand]
    public async Task SidebarImportMicrosoftAsync()
    {
        IsSidebarImportMenuOpen = false;
        await HomeViewModel.OpenMicrosoftImportModalAsync();
    }

    [RelayCommand]
    public void SidebarImportZip()
    {
        IsSidebarImportMenuOpen = false;
        HomeViewModel.OpenZipImportModal();
    }

    [RelayCommand]
    public void SidebarImportFolder()
    {
        IsSidebarImportMenuOpen = false;
        HomeViewModel.OpenFolderImportModal();
    }

    private void UpdateBackgroundTaskStats()
    {
        var allActive = _backgroundTaskService.Tasks.Where(t => t.IsActive).ToList();

        ActiveTasksCount = allActive.Count;
        HasActiveTasks = allActive.Count > 0;
        HasMultipleActiveTasks = allActive.Count > 1;

        if (allActive.Count == 0)
        {
            BackgroundTaskStatusText = "No active tasks";
            TotalTasksProgressPercentage = 0;
            ActiveBackgroundTasks.Clear();
            if (IsTasksFlyoutOpen)
            {
                IsTasksFlyoutOpen = false;
            }
        }
        else
        {
            var avg = allActive.Average(t => t.ProgressPercentage);
            TotalTasksProgressPercentage = Math.Clamp(avg, 0, 100);

            if (allActive.Count == 1)
            {
                var item = allActive[0];
                BackgroundTaskStatusText = $"{item.Title} ({item.ProgressPercentage:F0}%)";
            }
            else
            {
                BackgroundTaskStatusText = $"{allActive.Count} tasks ({TotalTasksProgressPercentage:F0}%)";
            }

            // Sync ActiveBackgroundTasks collection so UI updates cleanly
            var toRemove = ActiveBackgroundTasks.Where(t => !allActive.Any(a => a.Id == t.Id)).ToList();
            foreach (var rem in toRemove) ActiveBackgroundTasks.Remove(rem);

            foreach (var act in allActive)
            {
                var existing = ActiveBackgroundTasks.FirstOrDefault(t => t.Id == act.Id);
                if (existing != null)
                {
                    existing.ProgressPercentage = act.ProgressPercentage;
                    existing.CurrentStepMessage = act.CurrentStepMessage;
                    existing.Status = act.Status;
                }
                else
                {
                    ActiveBackgroundTasks.Add(act);
                }
            }
        }
    }

    [RelayCommand]
    public void ToggleTasksFlyout()
    {
        IsTasksFlyoutOpen = !IsTasksFlyoutOpen;
    }

    [RelayCommand]
    public void CloseTasksFlyout()
    {
        IsTasksFlyoutOpen = false;
    }

    [RelayCommand]
    public void CancelBackgroundTask(Guid taskId)
    {
        _backgroundTaskService.CancelTask(taskId);
    }

    [RelayCommand]
    public void ClearCompletedTasks()
    {
        _backgroundTaskService.ClearCompleted();
    }

    private IReadOnlyList<GameInstance> _allRecentShortcutCandidates = [];
    private int _recentShortcutsCapacity = 5;
    private CancellationTokenSource? _refreshShortcutsDebounceCts;
    private readonly object _refreshShortcutsLock = new();
    private long _refreshShortcutsSequence;

    public static int CalculateNavRecentCapacity(double scrollViewportExtent, bool isHorizontal)
    {
        // Inside ShellNavScroll:
        // Margin(8) + 3 nav buttons(3*48=144) + 2 dividers(2*13=26) + "+" button(44) = 222px
        // Reserve 1 full button slot (48px) of breathing space between "+" and Settings gear -> 270px total overhead
        const double FixedOverheadPx = 222.0;
        const double ReservedGapOneButtonPx = 48.0;
        const double SlotSizePx = 48.0;
        if (scrollViewportExtent <= FixedOverheadPx + ReservedGapOneButtonPx) return 0;
        int fit = (int)Math.Floor((scrollViewportExtent - FixedOverheadPx - ReservedGapOneButtonPx) / SlotSizePx);
        return isHorizontal ? Math.Clamp(fit, 0, 12) : Math.Max(0, fit);
    }

    public void UpdateRecentShortcutsCapacity(int capacity)
    {
        int clamped = Math.Max(0, capacity);
        if (_recentShortcutsCapacity == clamped) return;
        _recentShortcutsCapacity = clamped;
        PostGamepadToUi(ApplyVisibleRecentShortcuts);
    }

    private void ScheduleRefreshRecentShortcuts()
    {
        if (_isDisposed) return;

        CancellationTokenSource cts;
        lock (_refreshShortcutsLock)
        {
            _refreshShortcutsDebounceCts?.Cancel();
            _refreshShortcutsDebounceCts?.Dispose();
            cts = new CancellationTokenSource();
            _refreshShortcutsDebounceCts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(150, cts.Token).ConfigureAwait(false);
                if (!cts.Token.IsCancellationRequested && !_isDisposed)
                    await RefreshRecentShortcutsAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    private void ApplyVisibleRecentShortcuts()
    {
        if (_isDisposed) return;
        var target = _allRecentShortcutCandidates.Take(_recentShortcutsCapacity).ToList();
        SyncInstanceCollectionInPlace(
            RecentShortcuts,
            target,
            // Status/depots must be part of the match: GameInstance is an immutable
            // snapshot, so ignoring them kept the pre-install "NotInstalled" object in
            // the sidebar (and opened the detail on "Install") until app restart.
            static (a, b) => a.Id == b.Id && a.Name == b.Name && a.NavLogoUrl == b.NavLogoUrl
                && a.Status == b.Status
                && a.Depots.Count(d => d.IsDownloaded) == b.Depots.Count(d => d.IsDownloaded));
    }

    private static void SyncInstanceCollectionInPlace(
        System.Collections.ObjectModel.ObservableCollection<GameInstance> collection,
        IReadOnlyList<GameInstance> target,
        Func<GameInstance, GameInstance, bool> isVisualMatch)
    {
        if (collection.Count == target.Count)
        {
            bool identical = true;
            for (int i = 0; i < target.Count; i++)
            {
                if (!isVisualMatch(collection[i], target[i]))
                {
                    identical = false;
                    break;
                }
            }
            if (identical) return;
        }

        for (int i = 0; i < target.Count; i++)
        {
            var desired = target[i];
            if (i < collection.Count)
            {
                if (collection[i].Id == desired.Id)
                {
                    if (!isVisualMatch(collection[i], desired))
                    {
                        collection[i] = desired;
                    }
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
                    if (!isVisualMatch(collection[i], desired))
                    {
                        collection[i] = desired;
                    }
                }
                else
                {
                    bool currentStillNeededLater = false;
                    for (int k = i + 1; k < target.Count; k++)
                    {
                        if (target[k].Id == collection[i].Id)
                        {
                            currentStillNeededLater = true;
                            break;
                        }
                    }

                    if (currentStillNeededLater)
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

    public async Task RefreshRecentShortcutsAsync()
    {
        if (_isDisposed) return;
        long seq = Interlocked.Increment(ref _refreshShortcutsSequence);
        try
        {
            var instances = await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(false);
            var orderedRecent = instances
                .OrderByDescending(i => i.LastPlayedAt.HasValue)
                .ThenByDescending(i => i.LastPlayedAt ?? i.CreatedAt)
                .ToList();

            var readyAll = instances.Where(i => i.Status == InstanceStatus.Ready || i.Status == InstanceStatus.Running)
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var readyTop = readyAll.Take(12).ToList();

            _uiContext.Post(_ =>
            {
                if (_isDisposed || seq != Interlocked.Read(ref _refreshShortcutsSequence)) return;
                _allRecentShortcutCandidates = orderedRecent;
                ApplyVisibleRecentShortcuts();
                SyncInstanceCollectionInPlace(
                    InstalledQuickList,
                    readyTop,
                    static (a, b) => a.Id == b.Id && a.Name == b.Name && a.Status == b.Status && a.NavLogoUrl == b.NavLogoUrl);
                InstalledCountBadgeText = readyAll.Count.ToString(CultureInfo.InvariantCulture);
            }, null);
        }
        catch { }
    }

    [RelayCommand]
    public void OpenCommandPalette()
    {
        CommandPalette.Open();
        _ = RefreshCommandPaletteInstancesAsync();
    }

    private async Task RefreshCommandPaletteInstancesAsync()
    {
        try
        {
            var instances = await _instanceManager.GetAllAsync(CancellationToken.None).ConfigureAwait(false);
            _cachedPaletteInstances = instances;
            _uiContext.Post(_ =>
            {
                if (CommandPalette.IsOpen)
                {
                    CommandPalette.UpdateItems(BuildCommandPaletteItems());
                }
            }, null);
        }
        catch { }
    }

    private void PostGamepadToUi(Action action)
    {
        var disp = Application.Current?.Dispatcher;
        if (disp != null && !disp.HasShutdownStarted && !disp.HasShutdownFinished && disp.Thread.IsAlive)
        {
            if (disp.CheckAccess()) action();
            else disp.BeginInvoke(action);
            return;
        }
        _uiContext.Post(_ => action(), null);
    }

    private void OnGamepadConnectionChanged(object? sender, bool connected) =>
        PostGamepadToUi(() =>
        {
            if (!_isDisposed) IsGamepadConnected = connected;
        });

    private void OnGamepadControllerTypeChanged(object? sender, GamepadControllerType type) =>
        PostGamepadToUi(() =>
        {
            if (!_isDisposed) ActiveGamepadType = type;
        });

    private void OnGamepadHoldProgressChanged(object? sender, double progress) =>
        PostGamepadToUi(() =>
        {
            if (_isDisposed || _activeBigPictureWindow != null)
            {
                BigPictureHoldProgress = 0;
                return;
            }
            BigPictureHoldProgress = Math.Clamp(progress * 100.0, 0.0, 100.0);
        });

    private void OnGamepadHoldCompleted(object? sender, EventArgs e) =>
        PostGamepadToUi(() =>
        {
            if (_isDisposed || _activeBigPictureWindow != null || !IsBigPictureEnabled) return;
            BigPictureHoldProgress = 0;
            OpenBigPicture(launchedFromGamepad: true);
        });

    public void SetKeyboardBigPictureHoldActive(bool active)
    {
        if (_isDisposed) return;
        if (!active)
        {
            _isKeyboardBigPictureHoldActive = false;
            _keyboardBigPictureHoldFired = false;
            return;
        }

        if (!IsBigPictureEnabled || _activeBigPictureWindow != null)
            return;

        _isKeyboardBigPictureHoldActive = true;
    }

    public bool StepKeyboardBigPictureHold(double deltaMs)
    {
        if (_isDisposed || !IsBigPictureEnabled || _activeBigPictureWindow != null)
        {
            _isKeyboardBigPictureHoldActive = false;
            _keyboardBigPictureHoldFired = false;
            if (BigPictureHoldProgress > 0) BigPictureHoldProgress = 0;
            return false;
        }

        double clampedDelta = Math.Clamp(deltaMs, 0.0, 2000.0);
        if (_isKeyboardBigPictureHoldActive)
        {
            double next = Math.Min(100.0, BigPictureHoldProgress + (clampedDelta / 1000.0) * 100.0);
            BigPictureHoldProgress = next;
            if (next >= 100.0 && !_keyboardBigPictureHoldFired)
            {
                _keyboardBigPictureHoldFired = true;
                _isKeyboardBigPictureHoldActive = false;
                BigPictureHoldProgress = 0;
                OpenBigPicture(launchedFromGamepad: false);
                return true;
            }
        }
        else if (BigPictureHoldProgress > 0.0)
        {
            BigPictureHoldProgress = Math.Max(0.0, BigPictureHoldProgress - (clampedDelta / 320.0) * 100.0);
        }

        return false;
    }

    [RelayCommand]
    public void OpenBigPicture() => OpenBigPicture(launchedFromGamepad: false);

    private void OpenBigPicture(bool launchedFromGamepad)
    {
        if (!IsBigPictureEnabled) return;
        try
        {
            if (_activeBigPictureWindow != null)
            {
                _activeBigPictureWindow.Activate();
                return;
            }
            var vm = App.Services.GetRequiredService<BigPictureViewModel>();
            if (launchedFromGamepad)
                vm.IsGamepadMode = true;
            var win = new BigPictureWindow(vm);
            _activeBigPictureWindow = win;
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_activeBigPictureWindow, win))
                    _activeBigPictureWindow = null;
                BigPictureHoldProgress = 0;
            };
            vm.OnOpenDesktopInstanceRequested = inst =>
            {
                win.Close();
                if (inst != null) OpenInstanceDetail(inst);
            };
            vm.OnOpenDesktopSettingsRequested = () =>
            {
                win.Close();
                Navigate("Settings");
            };
            vm.OnShutdownPcRequested = () =>
            {
                win.Close();
                try
                {
                    if (OperatingSystem.IsWindows())
                        Process.Start(new ProcessStartInfo("shutdown", "/s /t 5") { CreateNoWindow = true, UseShellExecute = false });
                }
                catch (Exception ex)
                {
                    App.Services.GetService<ILogger<MainViewModel>>()?.LogError(ex, "Could not initiate PC shutdown");
                }
            };
            if (Application.Current?.MainWindow != null) win.Owner = Application.Current.MainWindow;
            win.Show();
        }
        catch (Exception ex)
        {
            App.Services.GetService<ILogger<MainViewModel>>()?.LogError(ex, "Could not launch Big Picture window");
        }
    }

    [RelayCommand]
    public void InstallUpdateNow()
    {
        if (AvailableAppUpdate != null)
        {
            _ = DownloadAndPromptUpdateAsync(AvailableAppUpdate);
        }
    }

    [RelayCommand]
    public void InstallUpdateAfterDownloads()
    {
        if (!HasPendingOrActiveDownloads)
        {
            InstallUpdateNow();
            return;
        }
        InstallUpdateAfterDownloadsPending = true;
        IsUpdateBannerDismissed = true;
    }

    [RelayCommand]
    public void DismissUpdateBanner() => IsUpdateBannerDismissed = true;

    private System.Collections.Generic.IReadOnlyList<CommandPaletteItem> BuildCommandPaletteItems()
    {
        var catNav = L("String_PaletteCatNavigate", "Navigate");
        var catAction = L("String_PaletteCatAction", "Action");
        var catLibrary = L("String_TitleLibrary", "Library");
        var list = new System.Collections.Generic.List<CommandPaletteItem>
        {
            new("nav_home", L("String_NavDashboard", "Home"), L("String_TitleDashboard", "Dashboard"), catNav, "IconHome", () => Navigate("Home"), IconColorHex: "#38BDF8"),
            new("nav_explore", L("String_NavExplore", "Explore"), L("String_TitleExplore", "Catalog & Search"), catNav, "IconExplore", () => Navigate("Explore"), IconColorHex: "#A78BFA"),
            new("nav_library", catLibrary, L("String_PaletteNavLibraryDesc", "Installed games & instances"), catNav, "IconGamepad", () => Navigate("Library"), IconColorHex: "#34D399"),
            new("nav_downloads", L("String_TitleDownloads", "Downloads"), L("String_DownloadsSubtitle", "Queue & speed monitor"), catNav, "IconDownload", () => Navigate("Downloads"), IconColorHex: "#2DD4BF"),
            new("nav_settings", L("String_NavSettings", "Settings"), L("String_TitleSettings", "Preferences & BLU"), catNav, "IconSettings", () => Navigate("Settings"), IconColorHex: "#F59E0B"),
        };

        if (IsBigPictureEnabled)
        {
            list.Add(new("act_bigpicture", L("String_PaletteBigPictureTitle", "Big Picture Mode"), L("String_PaletteFullscreenDesc", "Fullscreen controller mode"), catAction, "IconMonitor", OpenBigPicture, IconColorHex: "#F472B6"));
        }

        list.Add(new("act_pause", L("String_PauseAllDownloadsBtn", "Pause all downloads"), L("String_TitleDownloads", "Downloads"), catAction, "IconPause", () =>
        {
            foreach (var j in _downloadQueueManager.Queue.Where(q => q.CanPause).ToList())
                _ = _downloadQueueManager.PauseAsync(j.Instance.Id);
        }, IconColorHex: "#FB7185"));

        try
        {
            var instances = _cachedPaletteInstances;
            foreach (var inst in instances.OrderByDescending(i => i.LastPlayedAt ?? i.CreatedAt))
            {
                var captured = inst;
                var statusLabel = captured.Status switch
                {
                    InstanceStatus.Ready => L("String_ReadyToPlay", "Installed"),
                    InstanceStatus.Downloading => L("String_StatusDownloading", "Downloading"),
                    InstanceStatus.Updating => L("String_StatusUpdating", "Updating"),
                    InstanceStatus.Error => L("String_StatusError", "Error"),
                    _ => L("String_StatusNotInstalled", "Not installed")
                };
                list.Add(new CommandPaletteItem(
                    $"inst_{captured.Id}",
                    captured.Name,
                    statusLabel,
                    catLibrary,
                    "IconGamepad",
                    () => OpenInstanceDetail(captured),
                    ImageUrl: !string.IsNullOrWhiteSpace(captured.NavLogoUrl)
                        ? captured.NavLogoUrl
                        : captured.HeaderImageUrl));
            }
        }
        catch { }

        return list;
    }

    #region System Requirements Management

    /// <summary>
    /// Scans the host system to verify if all essential and recommended BlueStar requirements are installed.
    /// </summary>
    [RelayCommand]
    public async Task ScanSystemRequirementsAsync() => await ScanSystemRequirementsAsync(autoPromptModal: false).ConfigureAwait(true);

    /// <summary>
    /// Scans the host system for prerequisites, optionally auto-opening the modal if missing items are found.
    /// </summary>
    public async Task ScanSystemRequirementsAsync(bool autoPromptModal = false)
    {
        if (_prerequisiteService == null) return;

        IsScanningSystemPrerequisites = true;
        try
        {
            var items = await _prerequisiteService.DetectSystemPrerequisitesAsync(CancellationToken.None).ConfigureAwait(true);
            
            _uiContext.Post(_ =>
            {
                SystemPrerequisites.Clear();
                foreach (var item in items)
                {
                    SystemPrerequisites.Add(item);
                }

                var missing = items.Where(i => i.IsMissingEssential).ToList();
                MissingPrerequisitesCount = missing.Count;
                HasMissingRequirements = missing.Count > 0;

                if (HasMissingRequirements && autoPromptModal && (_appSettings?.CheckSystemRequirementsOnStartup ?? true))
                {
                    IsSystemRequirementsModalOpen = true;
                }
            }, null);
        }
        catch { }
        finally
        {
            _uiContext.Post(_ => IsScanningSystemPrerequisites = false, null);
        }
    }

    /// <summary>
    /// Opens the System Requirements modal dialog.
    /// </summary>
    [RelayCommand]
    public void OpenSystemRequirementsModal()
    {
        _ = ScanSystemRequirementsAsync(autoPromptModal: false);
        IsSystemRequirementsModalOpen = true;
    }

    /// <summary>
    /// Closes the System Requirements modal dialog.
    /// </summary>
    [RelayCommand]
    public void CloseSystemRequirementsModal()
    {
        IsSystemRequirementsModalOpen = false;
    }

    /// <summary>
    /// Installs a specific system prerequisite item.
    /// </summary>
    [RelayCommand]
    public async Task InstallSystemPrerequisiteAsync(PrerequisiteItem? item)
    {
        if (item == null || _prerequisiteService == null || IsInstallingSystemPrerequisites) return;

        var isSpanish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("es", StringComparison.OrdinalIgnoreCase);
        IsInstallingSystemPrerequisites = true;
        SystemPrerequisitesInstallStatusText = isSpanish ? $"Instalando {item.Name}..." : $"Installing {item.Name}...";
        try
        {
            var progress = new Progress<string>(msg => SystemPrerequisitesInstallStatusText = msg);
            var success = await _prerequisiteService.InstallPrerequisiteAsync(item, progress, CancellationToken.None).ConfigureAwait(true);
            if (success)
            {
                _notificationService.ShowSuccess(
                    isSpanish ? "Requisito Instalado" : "Prerequisite Installed",
                    isSpanish ? $"{item.Name} se instaló correctamente." : $"{item.Name} was installed successfully.");
            }
            else
            {
                _notificationService.ShowError(
                    isSpanish ? "Instalación Incompleta" : "Installation Incomplete",
                    isSpanish ? $"No se pudo completar la instalación de {item.Name}." : $"Could not complete installation of {item.Name}.");
            }
            await ScanSystemRequirementsAsync(autoPromptModal: false).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _notificationService.ShowError(isSpanish ? "Error de Instalación" : "Installation Error", ex.Message);
        }
        finally
        {
            IsInstallingSystemPrerequisites = false;
            SystemPrerequisitesInstallStatusText = string.Empty;
        }
    }

    /// <summary>
    /// Installs all missing system prerequisites in 1-click.
    /// </summary>
    [RelayCommand]
    public async Task InstallAllSystemPrerequisitesAsync()
    {
        if (_prerequisiteService == null || IsInstallingSystemPrerequisites || SystemPrerequisites.Count == 0) return;

        var isSpanish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("es", StringComparison.OrdinalIgnoreCase);
        var missing = SystemPrerequisites.Where(i => i.Status != PrerequisiteStatus.InstalledInSystem && i.Status != PrerequisiteStatus.InstalledSuccess).ToList();
        if (missing.Count == 0)
        {
            _notificationService.ShowInfo(
                isSpanish ? "Sistema Actualizado" : "System Up to Date",
                isSpanish ? "Todos los requisitos esenciales del sistema ya están instalados." : "All essential system requirements are already installed.");
            return;
        }

        IsInstallingSystemPrerequisites = true;
        try
        {
            var progress = new Progress<string>(msg => SystemPrerequisitesInstallStatusText = msg);
            int installed = await _prerequisiteService.InstallAllPrerequisitesAsync(missing, progress, CancellationToken.None).ConfigureAwait(true);
            _notificationService.ShowSuccess(
                isSpanish ? "Requisitos Actualizados" : "System Requirements Updated",
                isSpanish ? $"{installed} requisito(s) configurado(s) correctamente." : $"{installed} requirement(s) configured successfully.");
            await ScanSystemRequirementsAsync(autoPromptModal: false).ConfigureAwait(true);

            if (!HasMissingRequirements)
            {
                SystemPrerequisitesInstallStatusText = isSpanish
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
            IsInstallingSystemPrerequisites = false;
        }
    }

    #endregion

    private static TView CreateView<TView, TViewModel>()
        where TView : UserControl, new()
        where TViewModel : class
    {
        var view = new TView();
        var vm = App.Services.GetRequiredService<TViewModel>();
        view.DataContext = vm;
        return view;
    }

    /// <summary>
    /// Releases all event subscriptions and cancels running background operations.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        if (_gamepad != null)
        {
            _gamepad.ConnectionChanged -= OnGamepadConnectionChanged;
            _gamepad.ControllerTypeChanged -= OnGamepadControllerTypeChanged;
            _gamepad.BigPictureHoldProgressChanged -= OnGamepadHoldProgressChanged;
            _gamepad.BigPictureHoldCompleted -= OnGamepadHoldCompleted;
        }
        if (_appearance != null)
        {
            _appearance.LayoutChanged -= OnLayoutChanged;
            _appearance.MembershipChanged -= OnMembershipChanged;
            _appearance.AnimationsChanged -= OnAnimationsChanged;
            BlueStar.App.Services.AppearanceService.AppliedChanged -= OnAppliedChanged;
        }

        try
        {
            lock (_refreshShortcutsLock)
            {
                _refreshShortcutsDebounceCts?.Cancel();
                _refreshShortcutsDebounceCts?.Dispose();
                _refreshShortcutsDebounceCts = null;
            }
            _cts.Cancel();
            _cts.Dispose();
        }
        catch { }

        _downloadQueueManager.Queue.CollectionChanged -= _queueCollectionChangedHandler;
        _downloadQueueManager.QueueChanged -= _queueChangedHandler;
        _steamStatusService.StatusChanged -= _steamStatusChangedHandler;
        _backgroundTaskService.TasksChanged -= _tasksChangedHandler;
        _instanceManager.InstancesChanged -= _instancesChangedHandler;

        if (_gameLauncher != null && _runningStateChangedHandler != null)
        {
            _gameLauncher.RunningStateChanged -= _runningStateChangedHandler;
        }

        foreach (var kvp in _subscribedJobs)
        {
            kvp.Key.PropertyChanged -= kvp.Value;
        }
        _subscribedJobs.Clear();

        _homeViewModel?.Dispose();
        _settingsViewModel?.Blu?.Dispose(); // saves a colour edit still waiting in its debounce
        (_libraryViewModel as IDisposable)?.Dispose();
        (_exploreView?.DataContext as IDisposable)?.Dispose();
        (_downloadsViewModel as IDisposable)?.Dispose();
        (_instanceDetailViewModel as IDisposable)?.Dispose();

        if (CurrentView?.DataContext is not ISharedViewModel &&
            CurrentView?.DataContext is IDisposable currentDisposable)
        {
            try
            {
                currentDisposable.Dispose();
            }
            catch { }
        }
    }
}
