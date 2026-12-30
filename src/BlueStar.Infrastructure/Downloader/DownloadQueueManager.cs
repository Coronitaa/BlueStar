using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Services;
using BlueStar.Infrastructure.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Downloader;

// ── Enums ─────────────────────────────────────────────────────────────────────

public enum DownloadJobStatus
{
    Queued,
    Downloading,
    Paused,
    Completed,
    Failed,
    Canceled
}

// ── Log entry model ───────────────────────────────────────────────────────────

public sealed class DownloadLogEntry
{
    public string GameName { get; init; } = "";
    public DownloadJobStatus Status { get; init; }
    public string Message { get; init; } = "";
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public Guid? InstanceId { get; init; }
    public GameInstance? Instance { get; set; }

    public string FormattedTime => Timestamp.ToString("HH:mm:ss");

    public bool IsCompleted => Status == DownloadJobStatus.Completed;
    public bool IsFailed => Status == DownloadJobStatus.Failed;
    public bool IsCanceled => Status == DownloadJobStatus.Canceled;
    public bool CanPlay => Instance != null && Status == DownloadJobStatus.Completed;
    public bool CanRetry => Instance != null && Status is DownloadJobStatus.Failed or DownloadJobStatus.Canceled;

    public string StatusEmoji => Status switch
    {
        DownloadJobStatus.Completed => "✅",
        DownloadJobStatus.Failed    => "❌",
        DownloadJobStatus.Canceled  => "⚠",
        _                           => "ℹ"
    };

    public string StatusIconKey => Status switch
    {
        DownloadJobStatus.Completed => "IconCheckCircle",
        DownloadJobStatus.Failed    => "IconAlertCircle",
        DownloadJobStatus.Canceled  => "IconWarning",
        _                           => "IconInfo"
    };
}

// ── Active job model ──────────────────────────────────────────────────────────

/// <summary>
/// Observable model for a single active or recently finished download job.
/// </summary>
public partial class DownloadJobItem : ObservableObject
{
    internal ILocalizationService? Localizer { get; set; }

    private string L(string key, string fallback) => Localizer?.GetString(key, fallback) ?? fallback;

    [ObservableProperty] private GameInstance _instance = null!;
    [ObservableProperty] private double _percentage;
    [ObservableProperty] private double _speedBytesPerSec;
    [ObservableProperty] private long _downloadedBytes;
    [ObservableProperty] private long _totalBytes;
    [ObservableProperty] private string _statusMessage = "Queued";
    [ObservableProperty] private DownloadJobStatus _jobStatus = DownloadJobStatus.Queued;
    [ObservableProperty] private string? _errorDetail;
    [ObservableProperty] private DateTimeOffset _startedAt = DateTimeOffset.Now;
    [ObservableProperty] private DateTimeOffset? _completedAt;
    [ObservableProperty] private double _writeBytesPerSec;
    [ObservableProperty] private int _activeConnections;
    [ObservableProperty] private TimeSpan? _estimatedTimeRemaining;
    [ObservableProperty] private string? _phase;
    [ObservableProperty] private int _totalChunks;
    [ObservableProperty] private int _completedChunks;
    [ObservableProperty] private uint _currentDepotId;
    [ObservableProperty] private int _currentDepotIndex;
    [ObservableProperty] private int _totalDepots;
    [ObservableProperty] private bool _isCanceling;
    [ObservableProperty] private double _downloadStagePercent;
    [ObservableProperty] private double _verifyStagePercent;
    [ObservableProperty] private double _installStagePercent;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStageDownloading))]
    [NotifyPropertyChangedFor(nameof(IsStageVerifying))]
    [NotifyPropertyChangedFor(nameof(IsStageInstalling))]
    private int _activeStageIndex;

    public bool IsStageDownloading => ActiveStageIndex == 0;
    public bool IsStageVerifying => ActiveStageIndex == 1;
    public bool IsStageInstalling => ActiveStageIndex == 2;

    // ── Computed state flags ─────────────────────────────────────────────────
    public bool IsDownloading => JobStatus == DownloadJobStatus.Downloading;
    public bool IsPaused      => JobStatus == DownloadJobStatus.Paused;
    public bool IsCompleted   => JobStatus == DownloadJobStatus.Completed;
    public bool IsFailed      => JobStatus == DownloadJobStatus.Failed;
    public bool IsCanceled    => JobStatus == DownloadJobStatus.Canceled;
    public bool IsActive      => JobStatus is DownloadJobStatus.Downloading or DownloadJobStatus.Queued;
    public bool CanPause      => !IsCanceling && JobStatus == DownloadJobStatus.Downloading;
    public bool CanResume     => !IsCanceling && JobStatus == DownloadJobStatus.Paused;
    public bool CanRetry      => JobStatus is DownloadJobStatus.Failed or DownloadJobStatus.Canceled;
    public bool CanCancel     => JobStatus is DownloadJobStatus.Downloading or DownloadJobStatus.Queued or DownloadJobStatus.Paused;
    public bool CanRemove     => JobStatus is DownloadJobStatus.Completed or DownloadJobStatus.Failed or DownloadJobStatus.Canceled;

    partial void OnIsCancelingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(FriendlyPhase));
        OnPropertyChanged(nameof(PhaseGlyph));
        OnPropertyChanged(nameof(ActiveOperationDetail));
    }

    partial void OnJobStatusChanged(DownloadJobStatus value)
    {
        if (value is DownloadJobStatus.Completed or DownloadJobStatus.Failed or DownloadJobStatus.Canceled)
        {
            _isCanceling = false;
            OnPropertyChanged(nameof(IsCanceling));
        }

        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsCanceled));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(FriendlyPhase));
        OnPropertyChanged(nameof(PhaseGlyph));
        OnPropertyChanged(nameof(StageDetail));
        OnPropertyChanged(nameof(ActiveOperationDetail));
        OnPropertyChanged(nameof(ActiveOperationDetail));
        OnPropertyChanged(nameof(IsIndeterminate));
    }

    // ── Formatted display ────────────────────────────────────────────────────
    /// <summary>Normalized current operation: Queued, Preparing, Manifests, Downloading, Validating, Installing, Completed, Paused, Failed, Canceled.</summary>
    public string OperationPhase => JobStatus switch
    {
        DownloadJobStatus.Queued => "Queued",
        DownloadJobStatus.Paused => "Paused",
        DownloadJobStatus.Completed => "Completed",
        DownloadJobStatus.Failed => "Failed",
        DownloadJobStatus.Canceled => "Canceled",
        _ => (Phase ?? "Downloading") switch
        {
            "Initializing" => "Preparing",
            "FetchingManifest" => "Manifests",
            var phase => phase,
        },
    };

    public bool IsValidating => OperationPhase is "Validating" or "Verifying";
    public bool IsInstalling => OperationPhase == "Installing";
    public bool IsDownloadingPhase => OperationPhase == "Downloading";
    /// <summary>True when the current operation is not the download itself (bars use a different color).</summary>
    public bool IsNonDownloadOperation => OperationPhase is "Preparing" or "Manifests" or "Validating" or "Verifying" or "Installing";

    /// <summary>What replaces the download speed outside the download phase.</summary>
    public string OperationLabel => OperationPhase switch
    {
        "Validating" or "Verifying" => L("String_DlStageVerifying", "Verifying"),
        "Installing" => L("String_DlStageInstalling", "Installing"),
        "Manifests" => L("String_DlPhaseManifests", "Fetching manifests"),
        "Preparing" => L("String_DlPhasePreparing", "Preparing"),
        _ => FormattedSpeed,
    };

    public string FormattedSpeed => SpeedBytesPerSec switch
    {
        > 1024 * 1024 * 1024 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{SpeedBytesPerSec / (1024.0 * 1024.0 * 1024.0):F1} GB/s"),
        > 1024 * 1024        => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{SpeedBytesPerSec / (1024.0 * 1024.0):F1} MB/s"),
        > 1024               => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{SpeedBytesPerSec / 1024.0:F1} KB/s"),
        _                    => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{SpeedBytesPerSec:F0} B/s")
    };

    public string FormattedWriteSpeed => WriteBytesPerSec switch
    {
        > 1024 * 1024 * 1024 => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{WriteBytesPerSec / (1024.0 * 1024.0 * 1024.0):F1} GB/s"),
        > 1024 * 1024        => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{WriteBytesPerSec / (1024.0 * 1024.0):F1} MB/s"),
        > 1024               => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{WriteBytesPerSec / 1024.0:F1} KB/s"),
        _                    => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{WriteBytesPerSec:F0} B/s")
    };

    public string FormattedEta => EstimatedTimeRemaining switch
    {
        null => "—",
        { TotalHours: >= 1 } eta => $"{(int)eta.TotalHours}h {eta.Minutes}m",
        { TotalMinutes: >= 1 } eta => $"{(int)eta.TotalMinutes}m {eta.Seconds}s",
        { } eta => $"{eta.Seconds}s",
    };

    public string FormattedProgress =>
        TotalBytes > 0
            ? $"{FormatBytes(DownloadedBytes)} / {FormatBytes(TotalBytes)}  ({Percentage:F1}%)"
            : Percentage > 0 ? $"{Percentage:F1}%" : string.Empty;

    public string FormattedTotalSize =>
        TotalBytes > 0 ? FormatBytes(TotalBytes) : "—";

    public string FormattedDepotProgress =>
        TotalDepots > 0 ? $"Depot {CurrentDepotIndex + 1}/{TotalDepots}" : "";

    /// <summary>
    /// Gets the stage the job is in, in words. An update is a sequence — strip the layers, fetch
    /// the manifests, download, write, put the layers back — and a bare percentage told the user
    /// none of that, which made a long "0%" look like a hang.
    /// </summary>
    public string FriendlyPhase
    {
        get
        {
            if (IsCanceling)
            {
                return L("String_DlPhaseCanceling", "Canceling...");
            }

            return JobStatus switch
            {
                DownloadJobStatus.Queued    => L("String_DlPhaseQueued", "Waiting in queue"),
                DownloadJobStatus.Paused    => L("String_DlPhasePaused", "Paused"),
                DownloadJobStatus.Completed => L("String_DlPhaseFinished", "Finished"),
                DownloadJobStatus.Failed    => L("String_DlPhaseFailed", "Failed"),
                DownloadJobStatus.Canceled  => L("String_DlPhaseCanceled", "Canceled"),
                _ => (Phase ?? string.Empty).ToLowerInvariant() switch
                {
                    "initializing" => L("String_DlPhaseConnecting", "Connecting to Steam"),
                    "preparing"    => L("String_DlPhasePreparing", "Preparing files"),
                    "manifests"    => L("String_DlPhaseManifests", "Fetching manifests"),
                    "downloading"  => L("String_DlStageDownloading", "Downloading"),
                    "verifying" or "validating" => L("String_DlPhaseVerifying", "Verifying files"),
                    "installing"   => L("String_DlPhaseWriting", "Writing to disk"),
                    "completed"    => L("String_DlPhaseFinishing", "Finishing up"),
                    "paused"       => L("String_DlPhasePaused", "Paused"),
                    "failed"       => L("String_DlPhaseFailed", "Failed"),
                    _ => L("String_DlPhaseWorking", "Working")
                }
            };
        }
    }

    /// <summary>Gets the icon that goes with <see cref="FriendlyPhase"/>.</summary>
    public string PhaseGlyph =>
        IsCanceling ? "\u23F3" :
        JobStatus switch
        {
            DownloadJobStatus.Queued    => "\U0001F551",
            DownloadJobStatus.Paused    => "\u23F8",
            DownloadJobStatus.Completed => "\u2705",
            DownloadJobStatus.Failed    => "\u274C",
            DownloadJobStatus.Canceled  => "\u26A0",
            _ => "\U0001F4E5"
        };

    /// <summary>
    /// Gets the secondary line under the phase: which depot, how many chunks, how fast the disk is
    /// keeping up. Falls back to the raw status message when there is nothing numeric to say.
    /// </summary>
    public string StageDetail
    {
        get
        {
            if (JobStatus is DownloadJobStatus.Completed or DownloadJobStatus.Failed or DownloadJobStatus.Canceled)
                return StatusMessage;

            var parts = new List<string>();

            if (TotalDepots > 0)
                parts.Add($"Depot {Math.Min(CurrentDepotIndex + 1, TotalDepots)} of {TotalDepots}");

            if (TotalChunks > 0)
                parts.Add($"{CompletedChunks:N0}/{TotalChunks:N0} chunks");

            if (ActiveConnections > 0)
                parts.Add($"{ActiveConnections} connection{(ActiveConnections == 1 ? "" : "s")}");

            if (WriteBytesPerSec > 0)
                parts.Add($"disk {FormattedWriteSpeed}");

            return parts.Count > 0 ? string.Join("  \u00B7  ", parts) : StatusMessage;
        }
    }

    /// <summary>Gets a concise description of the active operation without redundant phase wording.</summary>
    public string ActiveOperationDetail
    {
        get
        {
            if (IsCanceling)
            {
                return "Canceling...";
            }

            if (!string.IsNullOrWhiteSpace(StatusMessage) &&
                !StatusMessage.Equals("Downloading...", StringComparison.OrdinalIgnoreCase) &&
                !StatusMessage.Equals("Queued", StringComparison.OrdinalIgnoreCase) &&
                !StatusMessage.Equals("Preparing...", StringComparison.OrdinalIgnoreCase))
            {
                return StatusMessage;
            }

            if (TotalDepots > 0)
            {
                var depotStr = $"Depot {Math.Min(CurrentDepotIndex + 1, TotalDepots)} of {TotalDepots}";
                if (TotalChunks > 0)
                {
                    depotStr += $"  \u00B7  {CompletedChunks:N0}/{TotalChunks:N0} chunks";
                }
                if (WriteBytesPerSec > 0)
                {
                    depotStr += $"  \u00B7  disk {FormattedWriteSpeed}";
                }
                return depotStr;
            }

            return StatusMessage;
        }
    }

    /// <summary>Gets whether the progress bar should be indeterminate (no measurable total yet).</summary>
    public bool IsIndeterminate =>
        JobStatus == DownloadJobStatus.Downloading && TotalBytes <= 0 && Percentage <= 0;

    public void NotifyMetricsChanged()
    {
        OnPropertyChanged(nameof(FormattedSpeed));
        OnPropertyChanged(nameof(FormattedWriteSpeed));
        OnPropertyChanged(nameof(FormattedEta));
        OnPropertyChanged(nameof(FormattedProgress));
        OnPropertyChanged(nameof(FormattedTotalSize));
        OnPropertyChanged(nameof(FormattedDepotProgress));
        OnPropertyChanged(nameof(FriendlyPhase));
        OnPropertyChanged(nameof(PhaseGlyph));
        OnPropertyChanged(nameof(StageDetail));
        OnPropertyChanged(nameof(IsIndeterminate));
        OnPropertyChanged(nameof(OperationPhase));
        OnPropertyChanged(nameof(IsValidating));
        OnPropertyChanged(nameof(IsInstalling));
        OnPropertyChanged(nameof(IsDownloadingPhase));
        OnPropertyChanged(nameof(IsNonDownloadOperation));
        OnPropertyChanged(nameof(OperationLabel));
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        > 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB",
        > 1024L * 1024        => $"{bytes / (1024.0 * 1024.0):F1} MB",
        _                     => $"{bytes / 1024.0:F0} KB"
    };
}

// ── Queue manager ─────────────────────────────────────────────────────────────

/// <summary>
/// Singleton download queue manager. Manages active downloads and a history log.
/// Supports pause (cancel + mark paused), resume (re-enqueue), retry and remove.
/// </summary>
public class DownloadQueueManager
{
    private readonly IDownloadProvider _downloadProvider;
    private readonly IInstanceManager? _instanceManager;
    private readonly INotificationService? _notificationService;
    private readonly DownloadStateManager? _stateManager;
    private readonly IEmulatorLifecycleService? _emulatorLifecycleService;
    private readonly IGameFixDeployService? _gameFixDeployService;
    private readonly ICacheService? _cacheService;
    private readonly ILogger<DownloadQueueManager> _logger;
    private readonly string _historyFilePath;
    private readonly object _historyFileLock = new();
    private CancellationTokenSource? _saveHistoryCts;
    private bool _isHistoryLoading;

    private static bool IsRunningInTest()
    {
        var domainName = AppDomain.CurrentDomain.FriendlyName;
        if (domainName.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
            domainName.Contains("xunit", StringComparison.OrdinalIgnoreCase) ||
            domainName.Contains("test", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return AppDomain.CurrentDomain.GetAssemblies()
            .Any(a => a.GetName().Name?.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) == true
                   || a.GetName().Name?.StartsWith("Microsoft.TestPlatform", StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>
    /// Serializes actual downloading to one job at a time.
    /// <para>
    /// This is not a preference, it is a correctness requirement: DepotDownloader's
    /// <c>ContentDownloader</c> keeps its configuration in STATIC fields
    /// (<c>Config.InstallDirectory</c>, <c>CancellationToken</c>, <c>cdnPool</c>, <c>steam3</c>),
    /// all of which are reassigned on every call. Two concurrent downloads therefore overwrite
    /// each other's install directory — the second game's files land in the first game's folder —
    /// and the first one to finish resets the shared cancellation token, leaving the other
    /// download impossible to cancel.
    /// </para>
    /// <para>
    /// Until ContentDownloader is instance-scoped, jobs wait here. This also makes the
    /// "Queued" state the UI already shows actually mean something.
    /// </para>
    /// </summary>
    private sealed class DownloadRunState
    {
        public CancellationTokenSource Cts { get; } = new();
        public volatile bool PausedByUser;
        public volatile bool CanceledByUser;
    }

    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private readonly ConcurrentDictionary<Guid, DownloadRunState> _runStates = new();
    private readonly ConcurrentDictionary<Guid, Task> _runningTasks = new();
    private readonly SynchronizationContext? _uiContext;

    /// <summary>All jobs (active + finished) — the UI binds to this for the active card list.</summary>
    public ObservableCollection<DownloadJobItem> Queue { get; } = [];

    /// <summary>Completed, failed, and canceled jobs — shown in the log section.</summary>
    public ObservableCollection<DownloadLogEntry> HistoryLog { get; } = [];

    /// <summary>Raised whenever a job is added, removed, or its execution status changes.</summary>
    public event EventHandler? QueueChanged;

    /// <summary>Fired on every speed sample update for real-time chart rendering.</summary>
    public event Action<double, double>? SpeedSampleReceived;

    public double TotalDownloadSpeed { get; private set; }
    public double TotalWriteSpeed { get; private set; }
    public double PeakDownloadSpeed { get; private set; }
    public double PeakWriteSpeed { get; private set; }

    private readonly IAdminPresetDeployer? _adminPresetDeployer;
    private readonly AppSettingsService? _appSettings;
    private readonly IGameLauncher? _gameLauncher;
    private readonly AfterQueuePowerService? _powerService;
    private readonly ILocalizationService? _localizationService;
    private readonly HashSet<Guid> _autoPausedByGameplay = [];

    private string L(string key, string fallback) => _localizationService?.GetString(key, fallback) ?? fallback;
    private readonly HashSet<Guid> _runningGames = [];
    private readonly object _autoPauseLock = new();

    public bool IsPausedBySchedule { get; private set; }
    public bool IsPausedByGameplay { get; private set; }

    public static bool IsWithinScheduleWindow(bool enabled, int startMinute, int endMinute, DateTimeOffset now)
    {
        if (!enabled) return true;
        if (startMinute == endMinute) return true;
        int cur = now.Hour * 60 + now.Minute;
        return startMinute < endMinute
            ? cur >= startMinute && cur < endMinute
            : cur >= startMinute || cur < endMinute;
    }

    public DownloadQueueManager(
        IDownloadProvider downloadProvider,
        ILogger<DownloadQueueManager> logger,
        IInstanceManager? instanceManager = null,
        INotificationService? notificationService = null,
        DownloadStateManager? stateManager = null,
        IEmulatorLifecycleService? emulatorLifecycleService = null,
        IGameFixDeployService? gameFixDeployService = null,
        ICacheService? cacheService = null,
        string? historyFilePath = null,
        IAdminPresetDeployer? adminPresetDeployer = null,
        AppSettingsService? appSettings = null,
        IGameLauncher? gameLauncher = null,
        AfterQueuePowerService? powerService = null,
        ILocalizationService? localizationService = null)
    {
        _adminPresetDeployer = adminPresetDeployer;
        _appSettings = appSettings;
        _gameLauncher = gameLauncher;
        _powerService = powerService;
        _localizationService = localizationService;
        _downloadProvider = downloadProvider;
        _logger = logger;
        _instanceManager = instanceManager;
        _notificationService = notificationService;
        _stateManager = stateManager;
        _emulatorLifecycleService = emulatorLifecycleService;
        _gameFixDeployService = gameFixDeployService;
        _cacheService = cacheService;
        _uiContext = SynchronizationContext.Current;

        _historyFilePath = historyFilePath ?? (IsRunningInTest()
            ? Path.Combine(Path.GetTempPath(), $"bluestar_test_history_{Guid.NewGuid():N}.json")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "BlueStar", "download_history.json"));

        LoadHistory();
        HistoryLog.CollectionChanged += (_, _) => DebouncedSaveHistory();

        if (_gameLauncher != null)
        {
            _gameLauncher.RunningStateChanged += OnGameRunningStateChanged;
        }
    }

    private void OnGameRunningStateChanged(object? sender, (Guid InstanceId, bool IsRunning) e)
    {
        if (_appSettings != null && !_appSettings.PauseDownloadsWhilePlaying)
        {
            return;
        }

        List<Guid> toPause = [];
        List<Guid> toResume = [];
        lock (_autoPauseLock)
        {
            if (e.IsRunning)
            {
                _runningGames.Add(e.InstanceId);
                foreach (var job in Queue)
                {
                    if (job.CanPause && _autoPausedByGameplay.Add(job.Instance.Id))
                    {
                        toPause.Add(job.Instance.Id);
                    }
                }
                IsPausedByGameplay = _runningGames.Count > 0;
            }
            else
            {
                _runningGames.Remove(e.InstanceId);
                IsPausedByGameplay = _runningGames.Count > 0;
                if (!IsPausedByGameplay && _autoPausedByGameplay.Count > 0)
                {
                    toResume.AddRange(_autoPausedByGameplay);
                    _autoPausedByGameplay.Clear();
                }
            }
        }

        foreach (var id in toPause)
        {
            _ = PauseAsync(id);
        }
        foreach (var id in toResume)
        {
            _ = ResumeAsync(id);
        }

        if (toPause.Count > 0 || toResume.Count > 0)
        {
            NotifyQueueChanged();
        }
    }

    /// <summary>Estimates reclaimable bytes inside local download staging directories (DepotWork / archives).</summary>
    public long CalculateTempDownloadBytes()
    {
        long total = 0;
        string[] dirs =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueStar", "DepotWork"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar", "archives")
        ];

        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(f).Length; } catch { }
                }
            }
            catch { }
        }
        return total;
    }

    /// <summary>Deletes safe staging/temp files when no download is currently active.</summary>
    public async Task<long> ClearTempDownloadFilesAsync(CancellationToken ct = default)
    {
        if (Queue.Any(q => q.IsActive)) return 0;

        long freed = 0;
        await Task.Run(() =>
        {
            string[] dirs =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueStar", "DepotWork"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar", "archives")
            ];

            foreach (var dir in dirs)
            {
                if (ct.IsCancellationRequested || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            freed += new FileInfo(f).Length;
                            File.Delete(f);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }, ct).ConfigureAwait(false);

        NotifyQueueChanged();
        return freed;
    }

    private void UpdateTelemetry(double netSpeed, double writeSpeed)
    {
        TotalDownloadSpeed = Math.Max(0, netSpeed);
        TotalWriteSpeed = Math.Max(0, writeSpeed);
        if (netSpeed > PeakDownloadSpeed) PeakDownloadSpeed = netSpeed;
        if (writeSpeed > PeakWriteSpeed) PeakWriteSpeed = writeSpeed;

        SpeedSampleReceived?.Invoke(TotalDownloadSpeed, TotalWriteSpeed);
    }

    /// <summary>
    /// Scans for interrupted downloads from previous sessions and restores them to the queue in a Paused state.
    /// </summary>
    public async Task RestorePendingDownloadsAsync(CancellationToken ct = default)
    {
        if (_stateManager == null || _instanceManager == null) return;

        try
        {
            var pending = _stateManager.GetAllPendingDownloads();
            foreach (var (instanceId, state) in pending)
            {
                if (ct.IsCancellationRequested) break;

                // Check if already in queue
                if (Queue.Any(q => q.Instance.Id == instanceId)) continue;

                var instance = await _instanceManager.GetByIdAsync(instanceId, ct).ConfigureAwait(false);
                if (instance == null) continue;

                if (instance.Status == InstanceStatus.Ready && instance.Depots.All(d => d.IsDownloaded))
                {
                    _stateManager.ClearState(instanceId);
                    continue;
                }

                var pct = state.TotalBytes > 0
                    ? Math.Min(99.0, (double)state.DownloadedBytes / state.TotalBytes * 100.0)
                    : 0.0;

                var item = new DownloadJobItem
                {
                    Instance = instance,
                    JobStatus = DownloadJobStatus.Paused,
                    StatusMessage = "Paused (interrupted) — click Resume to continue",
                    TotalBytes = state.TotalBytes,
                    DownloadedBytes = state.DownloadedBytes,
                    Percentage = pct,
                    StartedAt = state.StartedAt
                };

                item.NotifyMetricsChanged();

                RunOnUi(() =>
                {
                    Queue.Add(item);
                    NotifyQueueChanged();
                });

                _logger.LogInformation("Restored pending download for {GameName} ({Pct:F1}%)", instance.Name, pct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to restore pending downloads");
        }
    }

    private void RunOnUi(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
        {
            action();
        }
        else
        {
            _uiContext.Post(_ => action(), null);
        }
    }

    /// <summary>Notifies listeners on the UI thread that the queue or a job state has changed.</summary>
    public void NotifyQueueChanged() => RunOnUi(() => QueueChanged?.Invoke(this, EventArgs.Empty));

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>Enqueues a new download or re-starts an existing one.</summary>
    public Task StartDownloadAsync(GameInstance instance)
    {
        // If already in queue and active, skip
        var existing = Queue.FirstOrDefault(q => q.Instance.Id == instance.Id);
        if (existing is not null && existing.IsActive) return Task.CompletedTask;

        bool isResume = false;
        if (existing is null)
        {
            existing = new DownloadJobItem
            {
                Instance = instance,
                Localizer = _localizationService,
                StatusMessage = L("String_DlPhaseQueued", "Waiting in queue")
            };
            var toAdd = existing;
            RunOnUi(() =>
            {
                Queue.Add(toAdd);
                NotifyQueueChanged();
            });
        }
        else
        {
            isResume = existing.JobStatus == DownloadJobStatus.Paused;
            existing.Localizer ??= _localizationService;
            existing.Instance = instance;
            existing.ErrorDetail = null;
            existing.SpeedBytesPerSec = 0;
            existing.WriteBytesPerSec = 0;
            existing.CompletedAt = null;
            if (!isResume && existing.JobStatus != DownloadJobStatus.Downloading)
            {
                existing.Percentage = 0;
                existing.DownloadedBytes = 0;
            }
            existing.NotifyMetricsChanged();
        }

        existing.JobStatus = DownloadJobStatus.Queued;
        existing.StatusMessage = isResume
            ? L("String_DlStatusResuming", "Resuming download...")
            : L("String_DlStatusStarting", "Starting download...");
        existing.StartedAt = DateTimeOffset.Now;
        NotifyQueueChanged();

        if (!isResume)
        {
            _notificationService?.ShowInfo(
                L("String_DlNotifyStartedTitle", "Download Started"),
                string.Format(L("String_DlNotifyStartedBodyFmt", "{0} added to the download queue."), instance.Name));
        }
        else
        {
            _notificationService?.ShowInfo(
                L("String_DlNotifyResumedTitle", "Download Resumed"),
                string.Format(L("String_DlNotifyResumedBodyFmt", "Resuming download for {0}."), instance.Name));
        }

        return RunDownloadAsync(existing, instance);
    }


    /// <summary>Pauses an active download instantly (cancels + marks as paused; resumes later with ResumeAsync).</summary>
    public Task PauseAsync(Guid instanceId)
    {
        var item = Queue.FirstOrDefault(q => q.Instance.Id == instanceId);
        if (item is null || !item.CanPause) return Task.CompletedTask;

        if (_runStates.TryGetValue(instanceId, out var runState))
        {
            runState.PausedByUser = true;
            try { runState.Cts.Cancel(); } catch { }
        }

        RunOnUi(() =>
        {
            item.JobStatus = DownloadJobStatus.Paused;
            item.StatusMessage = L("String_DlStatusPausedHint", "Paused, click Resume to continue");
            item.SpeedBytesPerSec = 0;
            item.WriteBytesPerSec = 0;
            item.NotifyMetricsChanged();
            UpdateTelemetry(0, 0);
            NotifyQueueChanged();
        });

        _logger.LogInformation("Paused download for {Game}", item.Instance.Name);

        return Task.CompletedTask;
    }

    /// <summary>Resumes a paused download.</summary>
    public Task ResumeAsync(Guid instanceId)
    {
        var item = Queue.FirstOrDefault(q => q.Instance.Id == instanceId);
        if (item is null || !item.CanResume) return Task.CompletedTask;

        _logger.LogInformation("Resuming download for {Game}", item.Instance.Name);
        return StartDownloadAsync(item.Instance);
    }


    /// <summary>Retries a failed or canceled download.</summary>
    public Task RetryAsync(Guid instanceId)
    {
        var item = Queue.FirstOrDefault(q => q.Instance.Id == instanceId);
        if (item is null || !item.CanRetry) return Task.CompletedTask;

        _logger.LogInformation("Retrying download for {Game}", item.Instance.Name);
        return StartDownloadAsync(item.Instance);
    }

    /// <summary>Cancels an active or paused download.</summary>
    public async Task CancelAsync(Guid instanceId)
    {
        _stateManager?.ClearState(instanceId);

        var item = Queue.FirstOrDefault(q => q.Instance.Id == instanceId);
        if (item is not null)
        {
            RunOnUi(() =>
            {
                item.IsCanceling = true;
                item.StatusMessage = L("String_DlPhaseCanceling", "Canceling...");
                item.NotifyMetricsChanged();
            });
        }

        if (item is not null && (item.IsPaused || item.JobStatus == DownloadJobStatus.Queued || !_runStates.ContainsKey(instanceId)))
        {
            RunOnUi(() =>
            {
                item.JobStatus = DownloadJobStatus.Canceled;
                item.StatusMessage = L("String_DlPhaseCanceled", "Canceled");
                item.SpeedBytesPerSec = 0;
                item.WriteBytesPerSec = 0;
                item.CompletedAt = DateTimeOffset.Now;
                item.NotifyMetricsChanged();
                NotifyQueueChanged();
            });

            AddToLog(new DownloadLogEntry
            {
                GameName = item.Instance.Name,
                Status = DownloadJobStatus.Canceled,
                Message = L("String_DlPhaseCanceled", "Canceled"),
                Instance = item.Instance
            });
        }

        if (_runStates.TryGetValue(instanceId, out var runState))
        {
            runState.CanceledByUser = true;
            try { runState.Cts.Cancel(); } catch { }
        }

        try
        {
            await _downloadProvider.CancelAsync(instanceId).ConfigureAwait(false);
        }
        catch { }

        await RevertCancelledUpdateAsync(instanceId).ConfigureAwait(false);
    }

    /// <summary>Cancels if active, then removes the job from the queue.</summary>
    public async Task CancelOrRemoveJobAsync(Guid instanceId)
    {
        _stateManager?.ClearState(instanceId);

        try
        {
            var workDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BlueStar", "DepotWork", instanceId.ToString());
            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to clean DepotWork dir for {InstanceId}", instanceId);
        }

        await CancelAsync(instanceId).ConfigureAwait(false);

        var item = Queue.FirstOrDefault(q => q.Instance.Id == instanceId);
        if (item is not null)
        {
            RunOnUi(() =>
            {
                Queue.Remove(item);
                NotifyQueueChanged();
            });
        }
    }

    /// <summary>Removes a job from the active queue list.</summary>
    public void RemoveJob(Guid instanceId)
    {
        _stateManager?.ClearState(instanceId);

        if (_runStates.TryGetValue(instanceId, out var runState))
        {
            runState.CanceledByUser = true;
            try { runState.Cts.Cancel(); } catch { }
        }

        try
        {
            var workDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BlueStar", "DepotWork", instanceId.ToString());
            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, true);
            }
        }
        catch { }

        var item2 = Queue.FirstOrDefault(q => q.Instance.Id == instanceId);
        if (item2 is not null)
        {
            RunOnUi(() =>
            {
                Queue.Remove(item2);
                NotifyQueueChanged();
            });
        }
    }

    /// <summary>Clears completed download jobs from history and finished queue cards.</summary>
    public void ClearCompleted()
    {
        RunOnUi(() =>
        {
            var toRemoveLogs = HistoryLog.Where(h => h.Status == DownloadJobStatus.Completed).ToList();
            foreach (var log in toRemoveLogs) HistoryLog.Remove(log);

            var toRemoveQueue = Queue.Where(q => q.JobStatus == DownloadJobStatus.Completed).ToList();
            foreach (var q in toRemoveQueue)
            {
                _stateManager?.ClearState(q.Instance.Id);
                Queue.Remove(q);
            }

            NotifyQueueChanged();
        });
    }

    /// <summary>Clears failed and canceled download jobs from history and queue cards.</summary>
    public void ClearFailed()
    {
        RunOnUi(() =>
        {
            var toRemoveLogs = HistoryLog.Where(h => h.Status is DownloadJobStatus.Failed or DownloadJobStatus.Canceled).ToList();
            foreach (var log in toRemoveLogs) HistoryLog.Remove(log);

            var toRemoveQueue = Queue.Where(q => q.JobStatus is DownloadJobStatus.Failed or DownloadJobStatus.Canceled).ToList();
            foreach (var q in toRemoveQueue)
            {
                _stateManager?.ClearState(q.Instance.Id);
                Queue.Remove(q);
            }

            NotifyQueueChanged();
        });
    }

    internal sealed class DownloadHistoryDto
    {
        public string GameName { get; set; } = "";
        public DownloadJobStatus Status { get; set; }
        public string Message { get; set; } = "";
        public DateTimeOffset Timestamp { get; set; }
        public Guid? InstanceId { get; set; }
    }

    public void LoadHistory()
    {
        try
        {
            if (!File.Exists(_historyFilePath)) return;

            var json = File.ReadAllText(_historyFilePath);
            var dtos = System.Text.Json.JsonSerializer.Deserialize<List<DownloadHistoryDto>>(json, new System.Text.Json.JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (dtos == null || dtos.Count == 0) return;

            var loadedEntries = new List<DownloadLogEntry>();
            foreach (var dto in dtos.Take(100))
            {
                if (string.IsNullOrWhiteSpace(dto.GameName)) continue;
                if (dto.GameName.Equals("Test Game", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                GameInstance? inst = null;
                if (dto.InstanceId.HasValue && _instanceManager != null)
                {
                    try
                    {
                        inst = Task.Run(() => _instanceManager.GetByIdAsync(dto.InstanceId.Value, CancellationToken.None)).GetAwaiter().GetResult();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Could not resolve instance {InstanceId} for history entry", dto.InstanceId);
                    }
                }

                loadedEntries.Add(new DownloadLogEntry
                {
                    GameName = dto.GameName ?? "",
                    Status = dto.Status,
                    Message = dto.Message ?? "",
                    Timestamp = dto.Timestamp,
                    InstanceId = dto.InstanceId,
                    Instance = inst
                });
            }

            _isHistoryLoading = true;
            try
            {
                HistoryLog.Clear();
                foreach (var entry in loadedEntries)
                {
                    HistoryLog.Add(entry);
                }
            }
            finally
            {
                _isHistoryLoading = false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load download history from {Path}", _historyFilePath);
        }
    }

    public void SaveHistory()
    {
        try
        {
            List<DownloadLogEntry> snapshot;
            try
            {
                snapshot = HistoryLog.Take(100).ToList();
            }
            catch
            {
                snapshot = HistoryLog.ToList();
            }

            var dtos = snapshot.Select(e => new DownloadHistoryDto
            {
                GameName = e.GameName,
                Status = e.Status,
                Message = e.Message,
                Timestamp = e.Timestamp,
                InstanceId = e.Instance?.Id ?? e.InstanceId
            }).ToList();

            lock (_historyFileLock)
            {
                var dir = Path.GetDirectoryName(_historyFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var json = System.Text.Json.JsonSerializer.Serialize(dtos, new System.Text.Json.JsonSerializerOptions
                {
                    WriteIndented = true
                });

                var tmpPath = _historyFilePath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, _historyFilePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save download history to {Path}", _historyFilePath);
        }
    }

    private void DebouncedSaveHistory()
    {
        if (_isHistoryLoading) return;

        lock (_historyFileLock)
        {
            _saveHistoryCts?.Cancel();
            _saveHistoryCts?.Dispose();
            _saveHistoryCts = new CancellationTokenSource();
            var token = _saveHistoryCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(500, token).ConfigureAwait(false);
                    SaveHistory();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Debounced save of download history cancelled or failed");
                }
            }, token);
        }
    }

    private async Task RevertCancelledUpdateAsync(Guid instanceId)
    {
        if (_instanceManager == null) return;

        try
        {
            var existing = await _instanceManager.GetByIdAsync(instanceId, CancellationToken.None).ConfigureAwait(false);
            if (existing == null) return;

            // 1. Scan physical disk manifests in instances/{instanceId}/manifests as ground truth
            var diskManifestMap = new Dictionary<uint, ulong>();
            try
            {
                var instanceManifestDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "BlueStar", "instances", instanceId.ToString(), "manifests");
                if (Directory.Exists(instanceManifestDir))
                {
                    foreach (var f in Directory.GetFiles(instanceManifestDir, "*.manifest"))
                    {
                        var match = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(f), @"^(\d+)_(\d+)\.manifest$");
                        if (match.Success && uint.TryParse(match.Groups[1].Value, out var dId) && ulong.TryParse(match.Groups[2].Value, out var mId))
                        {
                            diskManifestMap[dId] = mId;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to read physical manifests for revert on instance {InstanceId}", instanceId);
            }

            var newHistory = new List<InstalledBuildSnapshot>(existing.BuildHistory ?? []);
            var restoredManifestMap = new Dictionary<uint, ulong>(existing.InstalledManifestMap);

            InstalledBuildSnapshot? prevSnap = null;
            if (newHistory.Count > 0)
            {
                prevSnap = newHistory[0];
                newHistory.RemoveAt(0);

                if (prevSnap.ManifestMap != null && prevSnap.ManifestMap.Count > 0)
                {
                    restoredManifestMap = new Dictionary<uint, ulong>(prevSnap.ManifestMap);
                }
            }

            // Restore depots: physical disk manifest is ground truth, then build snapshot, then existing
            var restoredDepots = existing.Depots.Select(d =>
            {
                if (diskManifestMap.TryGetValue(d.DepotId, out var diskMid) && diskMid > 0)
                {
                    restoredManifestMap[d.DepotId] = diskMid;
                    return d with { ManifestId = diskMid, IsDownloaded = true };
                }
                if (prevSnap?.ManifestMap != null && prevSnap.ManifestMap.TryGetValue(d.DepotId, out var snapMid) && snapMid > 0)
                {
                    restoredManifestMap[d.DepotId] = snapMid;
                    return d with { ManifestId = snapMid, IsDownloaded = true };
                }
                if (restoredManifestMap.TryGetValue(d.DepotId, out var oldManifestId) && oldManifestId > 0)
                {
                    return d with { ManifestId = oldManifestId, IsDownloaded = true };
                }
                return d;
            }).ToList();

            // InstalledManifestMap is saved before downloading (one-click installer), so
            // its presence alone does not mean files exist: cancelling a fresh install
            // must stay NotInstalled, never Ready without downloaded depots.
            bool hasAnyInstalledState = restoredDepots.Any(d => d.IsDownloaded);
            var reverted = existing with
            {
                AwaitingPostUpdateRedeploy = false,
                Status = (existing.Status == InstanceStatus.NotInstalled && !hasAnyInstalledState)
                    ? InstanceStatus.NotInstalled
                    : InstanceStatus.Ready,
                Depots = restoredDepots.AsReadOnly(),
                InstalledManifestMap = restoredManifestMap,
                BuildHistory = newHistory.AsReadOnly()
            };

            await _instanceManager.UpdateAsync(reverted, CancellationToken.None).ConfigureAwait(false);
            _logger.LogInformation("Reverted in-progress update state for {Game} ({InstanceId})", reverted.Name, instanceId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to revert update state for instance {InstanceId}", instanceId);
        }
        finally
        {
            // Clean up DepotWork/{instanceId}
            try
            {
                var workDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "BlueStar", "DepotWork", instanceId.ToString());
                if (Directory.Exists(workDir))
                {
                    Directory.Delete(workDir, recursive: true);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to clean DepotWork dir for {InstanceId}", instanceId);
            }

            // Clear cache key instance_update_state_{instanceId}
            if (_cacheService != null)
            {
                _ = _cacheService.RemoveAsync($"instance_update_state_{instanceId}");
            }
        }
    }

    /// <summary>Clears all completed, failed, and canceled history entries and inactive queue cards.</summary>
    public void ClearAll()
    {
        RunOnUi(() =>
        {
            HistoryLog.Clear();
            var toRemoveQueue = Queue.Where(q => q.CanRemove).ToList();
            foreach (var q in toRemoveQueue)
            {
                _stateManager?.ClearState(q.Instance.Id);
                Queue.Remove(q);
            }

            NotifyQueueChanged();
        });
    }

    /// <summary>Clears all history log entries.</summary>
    public void ClearHistory() => ClearAll();

    // ── Internal ──────────────────────────────────────────────────────────────

    private async Task RunDownloadAsync(DownloadJobItem job, GameInstance instance)
    {
        // If an earlier task for this instance is still cancelling or closing handles, wait for it cleanly
        if (_runningTasks.TryGetValue(instance.Id, out var prevTask) && !prevTask.IsCompleted)
        {
            try
            {
                await prevTask.ConfigureAwait(false);
            }
            catch { }
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runningTasks[instance.Id] = tcs.Task;

        var runState = new DownloadRunState();
        var cts = runState.Cts;
        _runStates[instance.Id] = runState;

        RunOnUi(() =>
        {
            job.SpeedBytesPerSec = 0;
            job.WriteBytesPerSec = 0;
            job.CompletedAt = null;
            job.JobStatus = DownloadJobStatus.Downloading;
            job.StatusMessage = L("String_DlStageDownloading", "Downloading");
            job.NotifyMetricsChanged();
            NotifyQueueChanged();
        });

        // Wait for our turn in the queue. The job stays visible as "Queued" meanwhile.
        bool gateTaken = false;
        try
        {
            while (!cts.Token.IsCancellationRequested
                   && _appSettings != null
                   && !IsWithinScheduleWindow(
                       _appSettings.DownloadScheduleEnabled,
                       _appSettings.DownloadScheduleStartMinute,
                       _appSettings.DownloadScheduleEndMinute,
                       DateTimeOffset.Now))
            {
                IsPausedBySchedule = true;
                RunOnUi(() =>
                {
                    if (job.JobStatus != DownloadJobStatus.Paused && job.JobStatus != DownloadJobStatus.Canceled)
                    {
                        job.JobStatus = DownloadJobStatus.Queued;
                        job.StatusMessage = L("String_DlStatusWaitSchedule", "Waiting for scheduled download window...");
                        job.NotifyMetricsChanged();
                        NotifyQueueChanged();
                    }
                });
                await Task.Delay(TimeSpan.FromSeconds(10), cts.Token).ConfigureAwait(false);
            }
            IsPausedBySchedule = false;

            if (!await _downloadGate.WaitAsync(0).ConfigureAwait(false))
            {
                RunOnUi(() =>
                {
                    if (job.JobStatus == DownloadJobStatus.Downloading)
                    {
                        job.JobStatus = DownloadJobStatus.Queued;
                        job.StatusMessage = L("String_DlStatusWaitTurn", "Waiting for the active download to finish...");
                        job.NotifyMetricsChanged();
                        NotifyQueueChanged();
                    }
                });

                await _downloadGate.WaitAsync(cts.Token).ConfigureAwait(false);
            }
            gateTaken = true;
        }
        catch (OperationCanceledException)
        {
            // Cancelled or paused while still queued: never started, so just settle the job.
            bool wasPausedWhileQueued = runState.PausedByUser || (!runState.CanceledByUser && job.IsPaused);
            RunOnUi(() =>
            {
                if (job.JobStatus != DownloadJobStatus.Downloading)
                {
                    job.JobStatus = wasPausedWhileQueued ? DownloadJobStatus.Paused : DownloadJobStatus.Canceled;
                    job.StatusMessage = wasPausedWhileQueued ? L("String_DlStatusPausedHint", "Paused, click Resume to continue") : L("String_DlPhaseCanceled", "Canceled");
                    job.SpeedBytesPerSec = 0;
                    job.NotifyMetricsChanged();
                    NotifyQueueChanged();
                }
            });
            ((ICollection<KeyValuePair<Guid, DownloadRunState>>)_runStates).Remove(new(instance.Id, runState));
            ((ICollection<KeyValuePair<Guid, Task>>)_runningTasks).Remove(new(instance.Id, tcs.Task));
            tcs.TrySetResult();
            return;
        }

        RunOnUi(() =>
        {
            if (job.JobStatus == DownloadJobStatus.Queued)
            {
                job.JobStatus = DownloadJobStatus.Downloading;
                job.Phase = "Initializing";
                job.StatusMessage = "Connecting to Steam and resolving depots...";
                job.NotifyMetricsChanged();
                NotifyQueueChanged();
            }
        });

        long lastUiProgressTick = 0;
        var progress = new Progress<DownloadProgress>(p =>
        {
            var now = Environment.TickCount64;
            var isFinal = p.Percentage >= 100.0;
            if (!isFinal && now - lastUiProgressTick < 100)
            {
                return;
            }
            lastUiProgressTick = now;

            RunOnUi(() =>
            {
                lock (job)
                {
                    if (job.JobStatus != DownloadJobStatus.Downloading) return;
                    job.DownloadedBytes = p.DownloadedBytes;
                    job.TotalBytes = p.TotalBytes;
                    job.SpeedBytesPerSec = p.Speed;
                    job.Percentage = p.Percentage;
                    job.WriteBytesPerSec = p.WriteBytesPerSec;
                    job.ActiveConnections = p.ActiveConnections;
                    job.EstimatedTimeRemaining = p.EstimatedTimeRemaining;
                    job.Phase = p.Phase;
                    job.TotalChunks = p.TotalChunks;
                    job.CompletedChunks = p.CompletedChunks;
                    job.CurrentDepotId = p.CurrentDepotId;
                    job.CurrentDepotIndex = p.CurrentDepotIndex;
                    job.TotalDepots = p.TotalDepots;
                    if (p.Phase != null && (p.Phase.Contains("Verif", StringComparison.OrdinalIgnoreCase) || p.Phase.Contains("Valid", StringComparison.OrdinalIgnoreCase)))
                    {
                        job.ActiveStageIndex = 1;
                        job.DownloadStagePercent = 100;
                        job.VerifyStagePercent = Math.Clamp(p.Percentage, 0, 100);
                        job.InstallStagePercent = 0;
                    }
                    else
                    {
                        job.ActiveStageIndex = 0;
                        job.DownloadStagePercent = Math.Clamp(p.Percentage, 0, 100);
                        job.VerifyStagePercent = 0;
                        job.InstallStagePercent = 0;
                    }
                    if (!string.IsNullOrWhiteSpace(p.CurrentFile))
                        job.StatusMessage = p.CurrentFile;
                    job.NotifyMetricsChanged();
                    UpdateTelemetry(p.Speed, p.WriteBytesPerSec);
                }
            });
        });

        try
        {
            // Task.Run + ConfigureAwait(false): DepotDownloaderProvider.DownloadAsync has a
            // synchronous path (no SourceArchivePath -> EnsureValidManifestsAsync never really
            // awaits) that would otherwise run ContentDownloader.InitializeSteam3 on the UI
            // thread. That call blocks on RunWaitCallbacks and, on a bad connection, on
            // Thread.Sleep with a backoff of up to 10 retries — freezing the window for ~55s.
            // Progress<T> and RunOnUi already marshal back to the UI thread, so nothing is lost.
            await Task.Run(() => _downloadProvider.DownloadAsync(instance, progress, cts.Token), cts.Token)
                .ConfigureAwait(false);

            // Phase 2: Verification (starts after download completes, while manifests & files are verified)
            lock (job)
            {
                job.ActiveStageIndex = 1;
                job.DownloadStagePercent = 100;
                job.VerifyStagePercent = Math.Max(job.VerifyStagePercent, 10);
                job.InstallStagePercent = 0;
                job.Percentage = 100;
                job.Phase = "Verifying";
                job.StatusMessage = L("String_DlPhaseVerifying", "Verifying files");
                job.SpeedBytesPerSec = 0;
                job.WriteBytesPerSec = 0;
            }

            RunOnUi(() =>
            {
                job.NotifyMetricsChanged();
                NotifyQueueChanged();
            });

            using var verifyTickerCts = new CancellationTokenSource();
            var verifyTickerTask = Task.Run(async () =>
            {
                try
                {
                    double v = Math.Max(job.VerifyStagePercent, 10);
                    while (!verifyTickerCts.Token.IsCancellationRequested && v < 95)
                    {
                        v = Math.Min(95, v + (100 - v) * 0.22);
                        RunOnUi(() =>
                        {
                            job.VerifyStagePercent = v;
                            job.NotifyMetricsChanged();
                        });
                        await Task.Delay(75, verifyTickerCts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
            }, CancellationToken.None);

            var finalInstance = instance;

            // Update game instance status and depot installed flags in storage
            if (_instanceManager is not null)
            {
                try
                {
                    // 1. Commit staged manifests from DepotWork/{id} to instances/{id}/manifests
                    IReadOnlyDictionary<uint, ulong> committedManifests = new Dictionary<uint, ulong>();
                    try
                    {
                        var workingDir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "BlueStar", "DepotWork", instance.Id.ToString());
                        var installDepotDir = string.IsNullOrWhiteSpace(instance.InstallPath)
                            ? null
                            : Path.Combine(instance.InstallPath, ".DepotDownloader");
                        var instanceManifestDir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            "BlueStar", "instances", instance.Id.ToString(), "manifests");
                        bool deleteWorkDir = _appSettings?.DeleteDepotsAfterInstall ?? true;
                        // Commit staged manifests from both DepotWork and .DepotDownloader before cleaning workingDir.
                        committedManifests = ManifestCommitHelper.CommitAndCleanStagedManifests(
                            workingDir, instanceManifestDir, installDepotDir, deleteWorkDir, _logger);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to commit some manifests for {Game}", instance.Name);
                    }

                    var existing = await _instanceManager.GetByIdAsync(instance.Id, CancellationToken.None).ConfigureAwait(false) ?? instance;
                    var downloadedDepotIds = instance.Depots.Select(d => d.DepotId).ToHashSet();
                    var downloadedDepotsByDepotId = instance.Depots.ToDictionary(d => d.DepotId);

                    // Update existing.Depots with the new ManifestId and IsDownloaded = true
                    var updatedDepots = existing.Depots.Count > 0
                        ? existing.Depots.Select(d =>
                        {
                            if (downloadedDepotsByDepotId.TryGetValue(d.DepotId, out var targetDepot))
                            {
                                return d with
                                {
                                    ManifestId = targetDepot.ManifestId > 0 ? targetDepot.ManifestId
                                        : committedManifests.TryGetValue(d.DepotId, out var diskMid) ? diskMid : d.ManifestId,
                                    DepotKey = !string.IsNullOrWhiteSpace(targetDepot.DepotKey) ? targetDepot.DepotKey : d.DepotKey,
                                    IsDownloaded = true
                                };
                            }
                            return d.IsDownloaded ? d : d;
                        }).ToList()
                        : instance.Depots.Select(d => d with { IsDownloaded = true }).ToList();

                    var updatedDlcs = existing.Dlcs.Select(dlc =>
                    {
                        var dlcDepots = dlc.Depots
                            .Select(d => (downloadedDepotIds.Contains(d.DepotId) || d.IsDownloaded) ? d with { IsDownloaded = true } : d)
                            .ToList();
                        bool allDlcsDepotsDownloaded = dlcDepots.Count > 0 && dlcDepots.All(d => d.IsDownloaded);
                        return dlc with
                        {
                            Depots = dlcDepots.AsReadOnly(),
                            IsInstalled = dlc.IsInstalled || allDlcsDepotsDownloaded
                        };
                    }).ToList();

                    bool anyDepotNotDownloaded = updatedDepots.Any(d => !d.IsDownloaded);

                    var updatedManifestMap = ManifestCommitHelper.MergeManifestMap(
                        existing.InstalledManifestMap,
                        instance.Depots.Select(d => (d.DepotId, d.ManifestId)),
                        committedManifests);

                    var installedManifestDate = BlueStar.Infrastructure.Services.GameUpdateDetectionHelper.GetInstalledManifestDate(existing);
                    var versionDate = installedManifestDate ?? existing.InstalledVersionDate ?? DateTimeOffset.UtcNow;

                    var exePath = existing.ExecutablePath;
                    if ((string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) &&
                        !string.IsNullOrWhiteSpace(existing.InstallPath) && Directory.Exists(existing.InstallPath))
                    {
                        var cleanName = BlueStar.Core.Helpers.PathHelper.SanitizeFolderName(existing.Name);
                        var detected = BlueStar.Core.Helpers.ShortcutHelper.FindGameExecutables(existing.InstallPath, cleanName).FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(detected))
                        {
                            exePath = detected;
                        }
                    }

                    var updatedInstance = existing with
                    {
                        Status = InstanceStatus.Ready,
                        Depots = updatedDepots.AsReadOnly(),
                        Dlcs = updatedDlcs.AsReadOnly(),
                        ExecutablePath = exePath,
                        InstalledManifestMap = updatedManifestMap,
                        HasUpdateAvailable = anyDepotNotDownloaded && existing.HasUpdateAvailable,
                        UpdateDescription = anyDepotNotDownloaded ? existing.UpdateDescription : null,
                        UpdatedAt = DateTimeOffset.UtcNow,
                        InstalledVersionDate = versionDate,
                        SourceArchivePath = (anyDepotNotDownloaded && !string.IsNullOrWhiteSpace(existing.SourceArchivePath))
                            ? existing.SourceArchivePath
                            : null
                    };

                    await _instanceManager.UpdateAsync(updatedInstance, CancellationToken.None).ConfigureAwait(false);
                    job.Instance = updatedInstance;
                    finalInstance = updatedInstance;

                    verifyTickerCts.Cancel();
                    try { await verifyTickerTask.ConfigureAwait(false); } catch { }
                    RunOnUi(() =>
                    {
                        job.VerifyStagePercent = 100;
                        job.ActiveStageIndex = 2;
                        job.Phase = "Installing";
                        job.InstallStagePercent = 8;
                        job.StatusMessage = L("String_DlStageInstalling", "Installing");
                        job.NotifyMetricsChanged();
                        NotifyQueueChanged();
                    });
                    await Task.Delay(180, CancellationToken.None).ConfigureAwait(false);

                    using var installTickerCts = new CancellationTokenSource();
                    var installTickerTask = Task.Run(async () =>
                    {
                        try
                        {
                            double instPct = 8;
                            while (!installTickerCts.Token.IsCancellationRequested && instPct < 94)
                            {
                                instPct = Math.Min(94, instPct + (98 - instPct) * 0.14);
                                RunOnUi(() =>
                                {
                                    job.InstallStagePercent = instPct;
                                    job.NotifyMetricsChanged();
                                });
                                await Task.Delay(110, installTickerCts.Token).ConfigureAwait(false);
                            }
                        }
                        catch (OperationCanceledException) { }
                    }, CancellationToken.None);

                    // If all depots finished and instance is Ready, execute post-install actions in order
                    if (updatedInstance.Status == InstanceStatus.Ready)
                    {
                        // 1. Emulator / DLC unlocker deployment (preserves and layers CreamAPI / SmokeAPI)
                        if (updatedInstance.AwaitingPostUpdateRedeploy && _emulatorLifecycleService != null)
                        {
                            RunOnUi(() =>
                            {
                                job.Phase = "Installing";
                                job.Percentage = Math.Max(job.Percentage, 20);
                                job.StatusMessage = "Configuring emulator and Import DLCs...";
                                job.NotifyMetricsChanged();
                                NotifyQueueChanged();
                            });

                            try
                            {
                                var redeployProgress = new Progress<DeployProgress>(dp =>
                                    RunOnUi(() =>
                                    {
                                        if (!string.IsNullOrWhiteSpace(dp.Message)) job.StatusMessage = dp.Message;
                                        if (dp.Percentage > 0)
                                            job.Percentage = Math.Clamp(Math.Max(job.Percentage, dp.Percentage), 0, 99);
                                        job.NotifyMetricsChanged();
                                    }));

                                updatedInstance = await _emulatorLifecycleService
                                    .RestoreAfterGameUpdateAsync(updatedInstance, redeployProgress, CancellationToken.None)
                                    .ConfigureAwait(false);

                                finalInstance = updatedInstance;
                                job.Instance = updatedInstance;
                                _logger.LogInformation("Post-update redeploy completed for {Game}", instance.Name);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Post-update redeploy failed for {Game}", instance.Name);
                                _notificationService?.ShowError(
                                    "Reinstall Required",
                                    $"{instance.Name} was updated, but the emulator/DLC unlocker could not be reinstalled automatically. Reinstall them from the Emulator tab.");
                            }
                            finally
                            {
                                RunOnUi(() =>
                                {
                                    job.StatusMessage = "Completed \u2705";
                                    job.NotifyMetricsChanged();
                                });
                            }
                        }

                        // 1.5. Deploy pending game-specific fix/emulator (Online Fix / DepotBox fix)
                        if (!string.IsNullOrWhiteSpace(updatedInstance.PendingRedeployGameFixId) && _gameFixDeployService != null &&
                            !string.IsNullOrWhiteSpace(updatedInstance.InstallPath) && Directory.Exists(updatedInstance.InstallPath))
                        {
                            RunOnUi(() =>
                            {
                                job.Phase = "Installing";
                                job.StatusMessage = "Deploying game-specific emulator...";
                                job.NotifyMetricsChanged();
                                NotifyQueueChanged();
                            });

                            try
                            {
                                try
                                {
                                    await BlueStar.Infrastructure.Services.AntivirusExclusionHelper.AddFolderExclusionAsync([updatedInstance.InstallPath], CancellationToken.None).ConfigureAwait(false);
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogWarning(ex, "Failed adding Windows Defender exclusion for {Path}", updatedInstance.InstallPath);
                                }

                                var fixProgress = new Progress<DeployProgress>(dp =>
                                    RunOnUi(() =>
                                    {
                                        if (!string.IsNullOrWhiteSpace(dp.Message)) job.StatusMessage = dp.Message;
                                        if (dp.Percentage > 0)
                                            job.Percentage = Math.Clamp(Math.Max(job.Percentage, dp.Percentage), 0, 99);
                                        job.NotifyMetricsChanged();
                                    }));

                                var layerIds = updatedInstance.PendingRedeployFixLayerIds is { Count: > 0 } declared
                                    ? declared.ToList()
                                    : new List<string> { updatedInstance.PendingRedeployGameFixId! };

                                var anyDeployed = false;

                                foreach (var layerId in layerIds)
                                {
                                    if (string.IsNullOrWhiteSpace(layerId)) continue;

                                    RunOnUi(() =>
                                    {
                                        job.StatusMessage = layerIds.Count > 1
                                            ? $"Deploying fix {layerIds.IndexOf(layerId) + 1} of {layerIds.Count}..."
                                            : "Deploying game-specific emulator...";
                                        job.NotifyMetricsChanged();
                                    });

                                    try
                                    {
                                        anyDeployed |= await _gameFixDeployService.DeployFixByIdAsync(
                                            updatedInstance,
                                            layerId,
                                            fixProgress,
                                            CancellationToken.None).ConfigureAwait(false);
                                    }
                                    catch (Exception ex)
                                    {
                                        _logger.LogError(ex, "Failed to deploy fix layer {FixId} for {Game}", layerId, updatedInstance.Name);
                                    }
                                }

                                if (anyDeployed && _instanceManager != null)
                                {
                                    var refreshed = await _instanceManager.GetByIdAsync(updatedInstance.Id, CancellationToken.None).ConfigureAwait(false);
                                    if (refreshed != null)
                                    {
                                        updatedInstance = refreshed with
                                        {
                                            PendingRedeployGameFixId = null,
                                            PendingRedeployFixLayerIds = []
                                        };
                                        await _instanceManager.UpdateAsync(updatedInstance, CancellationToken.None).ConfigureAwait(false);
                                        finalInstance = updatedInstance;
                                        job.Instance = updatedInstance;
                                    }
                                }

                                BlueStar.Core.Helpers.EmulatorIniHelper.ApplyOverrides(updatedInstance.InstallPath, updatedInstance.CustomEmulatorUsername, updatedInstance.CustomEmulatorSteamId);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Failed to deploy game fix {FixId} for {Game}", updatedInstance.PendingRedeployGameFixId, updatedInstance.Name);
                            }
                            finally
                            {
                                RunOnUi(() =>
                                {
                                    job.StatusMessage = "Completed \u2705";
                                    job.NotifyMetricsChanged();
                                });
                            }
                        }

                        // 1.6. Admin preset extras: custom emulator and mods
                        if (!string.IsNullOrWhiteSpace(updatedInstance.PendingAdminPresetId) && _adminPresetDeployer != null)
                        {
                            RunOnUi(() =>
                            {
                                job.Phase = "Installing";
                                job.Percentage = Math.Max(job.Percentage, 70);
                                job.StatusMessage = L("String_DlStatusPresetInstalling", "Installing preset...");
                                job.NotifyMetricsChanged();
                            });

                            try
                            {
                                var presetProgress = new Progress<DeployProgress>(dp =>
                                    RunOnUi(() =>
                                    {
                                        if (!string.IsNullOrWhiteSpace(dp.Message)) job.StatusMessage = dp.Message;
                                        if (dp.Percentage > 0)
                                            job.Percentage = Math.Clamp(Math.Max(job.Percentage, dp.Percentage), 0, 99);
                                        job.NotifyMetricsChanged();
                                    }));

                                var presetOk = await _adminPresetDeployer.DeployPendingAsync(updatedInstance, presetProgress, CancellationToken.None).ConfigureAwait(false);
                                if (!presetOk)
                                {
                                    _notificationService?.ShowError(
                                        L("String_DlNotifyPresetIncompleteTitle", "Preset Incomplete"),
                                        string.Format(L("String_DlNotifyPresetIncompleteBodyFmt", "{0} installed, but some mods or the preset emulator failed."), updatedInstance.Name));
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Admin preset deploy failed for {Game}", updatedInstance.Name);
                            }

                            // Cleared either way: a failed preset must not retry on every later download.
                            updatedInstance = updatedInstance with { PendingAdminPresetId = null };
                            if (_instanceManager != null)
                            {
                                await _instanceManager.UpdateAsync(updatedInstance, CancellationToken.None).ConfigureAwait(false);
                            }
                            finalInstance = updatedInstance;
                            job.Instance = updatedInstance;
                        }

                        // 2. Post-installation shortcuts creation
                        if ((updatedInstance.PendingCreateDesktopShortcut || updatedInstance.PendingCreateStartMenuShortcut || updatedInstance.PendingCreateSteamShortcut) &&
                            !string.IsNullOrWhiteSpace(updatedInstance.InstallPath) && Directory.Exists(updatedInstance.InstallPath))
                        {
                            try
                            {
                                var cleanName = BlueStar.Core.Helpers.PathHelper.SanitizeFolderName(updatedInstance.Name);
                                var exes = BlueStar.Core.Helpers.ShortcutHelper.FindGameExecutables(updatedInstance.InstallPath, cleanName);
                                var targetExe = !string.IsNullOrWhiteSpace(updatedInstance.ExecutablePath) && File.Exists(updatedInstance.ExecutablePath)
                                    ? updatedInstance.ExecutablePath
                                    : exes.FirstOrDefault();

                                if (!string.IsNullOrWhiteSpace(targetExe))
                                {
                                    _logger.LogInformation("Creating post-install shortcuts for {Game} (Desktop={Desktop}, StartMenu={StartMenu}, Steam={Steam})",
                                        updatedInstance.Name, updatedInstance.PendingCreateDesktopShortcut, updatedInstance.PendingCreateStartMenuShortcut, updatedInstance.PendingCreateSteamShortcut);

                                    await BlueStar.Core.Helpers.ShortcutHelper.CreateShortcutsAsync(
                                        targetExe,
                                        updatedInstance.Name,
                                        createDesktop: updatedInstance.PendingCreateDesktopShortcut,
                                        createStartMenu: updatedInstance.PendingCreateStartMenuShortcut,
                                        createSteam: updatedInstance.PendingCreateSteamShortcut,
                                        originalGameAppId: updatedInstance.AppId,
                                        customHeaderUrl: updatedInstance.HeaderImageUrl,
                                        // Instance id routes the Steam shortcut through BlueStar --launch,
                                        // so Steam credits playtime to the shortcut (see ShortcutHelper).
                                        instanceId: updatedInstance.Id,
                                        ct: CancellationToken.None).ConfigureAwait(false);

                                    updatedInstance = updatedInstance with
                                    {
                                        PendingCreateDesktopShortcut = false,
                                        PendingCreateStartMenuShortcut = false,
                                        PendingCreateSteamShortcut = false,
                                        ExecutablePath = targetExe
                                    };
                                    if (_instanceManager != null)
                                    {
                                        await _instanceManager.UpdateAsync(updatedInstance, CancellationToken.None).ConfigureAwait(false);
                                    }
                                    finalInstance = updatedInstance;
                                    job.Instance = updatedInstance;
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning(ex, "Failed to create post-install shortcuts for {Game}", updatedInstance.Name);
                            }
                        }
                    }

                    installTickerCts.Cancel();
                    try { await installTickerTask.ConfigureAwait(false); } catch { }
                    RunOnUi(() =>
                    {
                        job.InstallStagePercent = 100;
                        job.NotifyMetricsChanged();
                    });
                    await Task.Delay(180, CancellationToken.None).ConfigureAwait(false);

                    job.Instance = finalInstance;
                }
                catch (Exception ex)
                {
                    verifyTickerCts.Cancel();
                    _logger.LogWarning(ex, "Failed to update instance status to Ready for {Game}", instance.Name);
                    try
                    {
                        var fallback = await _instanceManager.GetByIdAsync(instance.Id, CancellationToken.None).ConfigureAwait(false) ?? instance;
                        var fallbackUpdated = fallback with { Status = InstanceStatus.Ready, UpdatedAt = DateTimeOffset.UtcNow };
                        await _instanceManager.UpdateAsync(fallbackUpdated, CancellationToken.None).ConfigureAwait(false);
                        finalInstance = fallbackUpdated;
                        job.Instance = fallbackUpdated;
                    }
                    catch { }
                }
            }

            lock (job)
            {
                job.JobStatus = DownloadJobStatus.Completed;
                job.Percentage = 100;
                job.Phase = "Completed";
                job.StatusMessage = "Completed ✅";
                job.CompletedAt = DateTimeOffset.Now;
            }

            RunOnUi(() =>
            {
                job.NotifyMetricsChanged();
                Queue.Remove(job);
                NotifyQueueChanged();
            });

            // Clear persistent download state since download has completed successfully
            _stateManager?.ClearState(instance.Id);

            AddToLog(new DownloadLogEntry
            {
                GameName = finalInstance.Name,
                Status = DownloadJobStatus.Completed,
                Message = $"Downloaded successfully ({job.FormattedTotalSize})",
                Instance = finalInstance
            });

            _logger.LogInformation("Download finished for {Game}", instance.Name);
            _notificationService?.ShowSuccess("Download Completed", $"{instance.Name} downloaded and installed successfully.");
        }
        catch (OperationCanceledException oce)
        {
            bool wasPaused = runState.PausedByUser || (!runState.CanceledByUser && job.IsPaused);

            // A cancellation that did NOT come from our own token is not a user action.
            // DepotDownloader signals unrecoverable failures (manifest unavailable, CDN 403/404,
            // "failed to find any server with chunk X") by cancelling its *internal* linked token
            // and rethrowing OperationCanceledException. Reporting those as "canceled by user" is
            // what makes downloads look like they stopped at 0% for no reason.
            bool userRequested = wasPaused || runState.CanceledByUser || cts.IsCancellationRequested;

            if (!userRequested)
            {
                var detail = string.IsNullOrWhiteSpace(oce.Message) || oce is TaskCanceledException
                    ? "The download was aborted by the depot downloader. This usually means a depot manifest or chunk could not be retrieved from the Steam CDN (missing/expired depot key, region block, or a network drop). Check the log for details and retry."
                    : oce.Message;

                RunOnUi(() =>
                {
                    job.JobStatus = DownloadJobStatus.Failed;
                    job.StatusMessage = "Failed \u274C";
                    job.ErrorDetail = detail;
                    job.SpeedBytesPerSec = 0;
                    job.WriteBytesPerSec = 0;
                    job.CompletedAt = DateTimeOffset.Now;
                    job.NotifyMetricsChanged();
                    NotifyQueueChanged();
                });

                AddToLog(new DownloadLogEntry
                {
                    GameName = instance.Name,
                    Status = DownloadJobStatus.Failed,
                    Message = $"Download aborted: {detail}",
                    Instance = instance
                });

                _logger.LogError(oce, "Download aborted (not user-initiated) for {Game}", instance.Name);
                _notificationService?.ShowError(
                    L("String_DlNotifyFailedTitle", "Download Failed"),
                    string.Format(L("String_DlNotifyFailedBodyFmt", "{0} could not be downloaded. {1}"), instance.Name, detail));
            }
            else if (wasPaused)
            {
                // Download was paused by user — do NOT log as canceled in Recent Activity!
                RunOnUi(() =>
                {
                    if (job.JobStatus != DownloadJobStatus.Downloading && job.JobStatus != DownloadJobStatus.Queued)
                    {
                        job.JobStatus = DownloadJobStatus.Paused;
                        job.StatusMessage = L("String_DlStatusPausedHint", "Paused, click Resume to continue");
                        job.SpeedBytesPerSec = 0;
                        job.WriteBytesPerSec = 0;
                        job.NotifyMetricsChanged();
                        NotifyQueueChanged();
                    }
                });
                _logger.LogInformation("Download paused for {Game}", instance.Name);
            }
            else
            {
                // Explicitly canceled by user
                _stateManager?.ClearState(instance.Id);

                await RevertCancelledUpdateAsync(instance.Id).ConfigureAwait(false);

                RunOnUi(() =>
                {
                    job.JobStatus = DownloadJobStatus.Canceled;
                    job.StatusMessage = L("String_DlPhaseCanceled", "Canceled");
                    job.SpeedBytesPerSec = 0;
                    job.WriteBytesPerSec = 0;
                    job.CompletedAt = DateTimeOffset.Now;
                    job.NotifyMetricsChanged();
                    NotifyQueueChanged();
                });

                AddToLog(new DownloadLogEntry
                {
                    GameName = instance.Name,
                    Status = DownloadJobStatus.Canceled,
                    Message = L("String_DlPhaseCanceled", "Canceled"),
                    Instance = instance
                });

                _logger.LogInformation("Download canceled for {Game}", instance.Name);
            }
        }
        catch (Exception ex)
        {
            var userErrorMessage = ex switch
            {
                SteamKit2.AsyncJobFailedException => L("String_DlCdnTimeout", "Steam CDN connection timed out. Check your connection and try again."),
                _ when ex.InnerException is SteamKit2.AsyncJobFailedException => L("String_DlCdnTimeout", "Steam CDN connection timed out. Check your connection and try again."),
                _ => ex.Message
            };

            job.JobStatus = DownloadJobStatus.Failed;
            job.StatusMessage = L("String_DlPhaseFailed", "Failed");
            job.ErrorDetail = userErrorMessage;
            job.CompletedAt = DateTimeOffset.Now;
            NotifyQueueChanged();

            AddToLog(new DownloadLogEntry
            {
                GameName = instance.Name,
                Status = DownloadJobStatus.Failed,
                Message = $"{L("String_StatusError", "Error")}: {userErrorMessage}",
                Instance = instance
            });

            _logger.LogError(ex, "Download failed for {Game}: {Error}", instance.Name, userErrorMessage);
            _notificationService?.ShowError(
                L("String_DlNotifyErrorTitle", "Download Error"),
                string.Format(L("String_DlNotifyErrorBodyFmt", "Failed to download {0}: {1}"), instance.Name, userErrorMessage));
        }
        finally
        {
            if (gateTaken)
            {
                try { _downloadGate.Release(); } catch (SemaphoreFullException) { }
            }

            ((ICollection<KeyValuePair<Guid, DownloadRunState>>)_runStates).Remove(new(instance.Id, runState));
            ((ICollection<KeyValuePair<Guid, Task>>)_runningTasks).Remove(new(instance.Id, tcs.Task));
            tcs.TrySetResult();

            RunOnUi(() =>
            {
                if (!Queue.Any(q => q.IsDownloading))
                {
                    UpdateTelemetry(0, 0);
                }

                if (!Queue.Any(q => q.IsActive || q.JobStatus == DownloadJobStatus.Paused))
                {
                    _powerService?.ScheduleIfConfigured(Queue.Any(q => q.IsFailed));
                }
            });
        }
    }

    private void AddToLog(DownloadLogEntry entry)
    {
        var resolved = entry.InstanceId == null && entry.Instance != null
            ? new DownloadLogEntry
            {
                GameName = entry.GameName,
                Status = entry.Status,
                Message = entry.Message,
                Timestamp = entry.Timestamp,
                InstanceId = entry.Instance.Id,
                Instance = entry.Instance
            }
            : entry;

        RunOnUi(() => HistoryLog.Insert(0, resolved)); // newest first
    }

    private void ClearHistoryOnUi() =>
        RunOnUi(() => HistoryLog.Clear());
}
