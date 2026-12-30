using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using BlueStar.Infrastructure.Services;
using BlueStar.Infrastructure.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

/// <summary>
/// ViewModel for the Downloads tab. Exposes active queue, hero 3-stage progress,
/// storage forecast, temp cleanup, and speed/schedule/power limits summary.
/// </summary>
public partial class DownloadsViewModel : ObservableObject, ISharedViewModel
{
    private readonly DownloadQueueManager _queueManager;
    private readonly BlueStar.Core.Interfaces.IInstanceManager? _instanceManager;
    private readonly AppSettingsService? _appSettings;
    private readonly AfterQueuePowerService? _powerService;

    public DownloadQueueManager QueueManager => _queueManager;
    public ObservableCollection<DownloadJobItem> DownloadQueue => _queueManager.Queue;
    public ObservableCollection<DownloadJobItem> QueuedWaitingJobs { get; } = [];
    public ObservableCollection<DownloadLogEntry> HistoryLog => _queueManager.HistoryLog;
    public ObservableCollection<DriveStorageForecast> DriveForecasts { get; } = [];

    private IReadOnlyList<GameInstance> _cachedInstances = [];
    private DateTimeOffset _lastInstancesFetchUtc = DateTimeOffset.MinValue;

    public Action<GameInstance>? OnOpenInstanceRequested { get; set; }
    public Action? OnOpenSettingsRequested { get; set; }

    public DownloadsViewModel(
        DownloadQueueManager queueManager,
        BlueStar.Core.Interfaces.IInstanceManager? instanceManager = null,
        AppSettingsService? appSettings = null,
        AfterQueuePowerService? powerService = null)
    {
        _queueManager = queueManager;
        _instanceManager = instanceManager;
        _appSettings = appSettings;
        _powerService = powerService;

        _queueManager.QueueChanged += (_, _) => RefreshAllOnUi();
        _queueManager.Queue.CollectionChanged += (_, _) => RefreshAllOnUi();
        _queueManager.SpeedSampleReceived += (_, _) => RefreshLiveHeroMetrics();
        if (_appSettings != null) _appSettings.SettingsChanged += (_, _) => RefreshLimitsAndStorage();
        if (_powerService != null) _powerService.StateChanged += (_, _) => RefreshPowerCountdown();

        RefreshLimitsAndStorage();
        RefreshLiveHeroMetrics();
        RefreshPowerCountdown();
    }

    [ObservableProperty]
    private bool _isRemoveModalOpen;

    [ObservableProperty]
    private DownloadJobItem? _jobToRemove;

    [ObservableProperty]
    private string _removeModalGameName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeroJob))]
    private DownloadJobItem? _heroJob;

    public bool HasHeroJob => HeroJob != null;

    [ObservableProperty]
    private int _activeStageIndex;

    public bool IsStageDownloading => ActiveStageIndex == 0;
    public bool IsStageVerifying => ActiveStageIndex == 1;
    public bool IsStageInstalling => ActiveStageIndex == 2;

    partial void OnActiveStageIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsStageDownloading));
        OnPropertyChanged(nameof(IsStageVerifying));
        OnPropertyChanged(nameof(IsStageInstalling));
    }

    [ObservableProperty]
    private string _driveLabel = "C:\\";

    [ObservableProperty]
    private string _storageForecastText = string.Empty;

    [ObservableProperty]
    private string _remainingAfterQueueText = string.Empty;

    [ObservableProperty]
    private bool _queueFitsOnDrive = true;

    [ObservableProperty]
    private string _tempDownloadSizeText = "0 MB";

    [ObservableProperty]
    private bool _hasTempDownloadBytes;

    [ObservableProperty]
    private string _speedLimitSummary = "Unlimited";

    [ObservableProperty]
    private string _scheduleSummary = "Off";

    [ObservableProperty]
    private string _pauseOnPlaySummary = "On";

    [ObservableProperty]
    private string _powerActionSummary = "None";

    [ObservableProperty]
    private bool _isPowerCountdownActive;

    [ObservableProperty]
    private string _afterQueueCountdownText = string.Empty;

    [ObservableProperty]
    private string _liveSpeedSummary = "0 MB/s";

    [ObservableProperty]
    private string _liveDiskSpeedSummary = "0 MB/s";

    [ObservableProperty]
    private string _peakSpeedSummary = "0 MB/s";

    [ObservableProperty]
    private double _downloadStagePercent;

    [ObservableProperty]
    private double _verifyStagePercent;

    [ObservableProperty]
    private double _installStagePercent;

    [ObservableProperty]
    private string _heroActiveStageSummary = string.Empty;

    [ObservableProperty]
    private string _heroDetailLine = string.Empty;

    [ObservableProperty]
    private string _queueCountBadgeText = string.Empty;

    [ObservableProperty]
    private string _peakSpeedSummaryText = string.Empty;

    partial void OnHeroJobChanged(DownloadJobItem? oldValue, DownloadJobItem? newValue)
    {
        if (oldValue != null) oldValue.PropertyChanged -= OnHeroJobPropertyChanged;
        if (newValue != null) newValue.PropertyChanged += OnHeroJobPropertyChanged;
    }

    private void OnHeroJobPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var disp = App.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess())
        {
            disp.BeginInvoke(new Action(RefreshLiveHeroMetrics));
            return;
        }
        RefreshLiveHeroMetrics();
    }

    private void RefreshAllOnUi()
    {
        var disp = App.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess())
        {
            disp.BeginInvoke(new Action(RefreshAllOnUi));
            return;
        }
        RefreshLiveHeroMetrics();
        RefreshLimitsAndStorage();
        RefreshPowerCountdown();
    }

    private void RefreshLiveHeroMetrics()
    {
        HeroJob = DownloadQueue.FirstOrDefault(q => q.IsDownloading)
                  ?? DownloadQueue.FirstOrDefault(q => q.IsActive)
                  ?? DownloadQueue.FirstOrDefault(q => q.IsPaused);

        // Keep waiting queue distinct from the Hero card so active download isn't duplicated right below.
        var desiredWaiting = DownloadQueue.Where(q => !ReferenceEquals(q, HeroJob)).ToList();
        if (QueuedWaitingJobs.Count != desiredWaiting.Count || !QueuedWaitingJobs.SequenceEqual(desiredWaiting))
        {
            QueuedWaitingJobs.Clear();
            foreach (var item in desiredWaiting) QueuedWaitingJobs.Add(item);
        }

        QueueCountBadgeText = string.Format(
            GetLoc("String_DlInQueueFormat", "{0} in queue"),
            DownloadQueue.Count);

        var phase = HeroJob?.Phase ?? string.Empty;
        double pct = Math.Clamp(HeroJob?.Percentage ?? 0, 0, 100);
        if (HeroJob?.JobStatus == DownloadJobStatus.Queued)
        {
            ActiveStageIndex = 0;
            DownloadStagePercent = 0;
            VerifyStagePercent = 0;
            InstallStagePercent = 0;
            HeroActiveStageSummary = GetLoc("String_DlPhaseQueued", "Waiting in queue");
        }
        else if (HeroJob != null && (HeroJob.ActiveStageIndex == 2 || phase.Contains("Install", StringComparison.OrdinalIgnoreCase)
            || phase.Contains("Extract", StringComparison.OrdinalIgnoreCase)
            || phase.Contains("Completed", StringComparison.OrdinalIgnoreCase)))
        {
            ActiveStageIndex = 2;
            DownloadStagePercent = 100;
            VerifyStagePercent = 100;
            InstallStagePercent = HeroJob.InstallStagePercent > 0 ? HeroJob.InstallStagePercent : pct;
            HeroActiveStageSummary = string.Format(GetLoc("String_DlStageProgressFmt", "{0} {1:F0}%"), GetLoc("String_DlStageInstalling", "Installing"), InstallStagePercent);
        }
        else if (HeroJob != null && (HeroJob.ActiveStageIndex == 1 || phase.Contains("Verif", StringComparison.OrdinalIgnoreCase)
                 || phase.Contains("Valid", StringComparison.OrdinalIgnoreCase)))
        {
            ActiveStageIndex = 1;
            DownloadStagePercent = 100;
            VerifyStagePercent = HeroJob.VerifyStagePercent > 0 ? HeroJob.VerifyStagePercent : pct;
            InstallStagePercent = 0;
            HeroActiveStageSummary = string.Format(GetLoc("String_DlStageProgressFmt", "{0} {1:F0}%"), GetLoc("String_DlStageVerifying", "Verifying"), VerifyStagePercent);
        }
        else
        {
            ActiveStageIndex = 0;
            DownloadStagePercent = HeroJob?.DownloadStagePercent > 0 ? HeroJob.DownloadStagePercent : pct;
            VerifyStagePercent = 0;
            InstallStagePercent = 0;
            HeroActiveStageSummary = HeroJob?.IsPaused == true
                ? GetLoc("String_Paused", "Paused")
                : string.Format(GetLoc("String_DlStageProgressFmt", "{0} {1:F0}%"), GetLoc("String_DlStageDownloading", "Downloading"), DownloadStagePercent);
        }

        if (HeroJob != null)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (HeroJob.TotalBytes > 0)
                parts.Add($"{FormatBytes(HeroJob.DownloadedBytes)} / {FormatBytes(HeroJob.TotalBytes)}");
            if (HeroJob.SpeedBytesPerSec > 0)
                parts.Add(FormatSpeed(HeroJob.SpeedBytesPerSec));
            if (HeroJob.IsDownloading && HeroJob.EstimatedTimeRemaining.HasValue)
                parts.Add(HeroJob.FormattedEta);
            HeroDetailLine = string.Join(" · ", parts);
        }
        else
        {
            HeroDetailLine = string.Empty;
        }

        LiveSpeedSummary = FormatSpeed(_queueManager.TotalDownloadSpeed);
        LiveDiskSpeedSummary = FormatSpeed(_queueManager.TotalWriteSpeed);
        PeakSpeedSummary = FormatSpeed(_queueManager.PeakDownloadSpeed);
        PeakSpeedSummaryText = string.Format(GetLoc("String_DlPeakFormat", "Peak {0}"), PeakSpeedSummary);
    }

    private void RefreshLimitsAndStorage()
    {
        try
        {
            // Refresh cached instances asynchronously at most every 15s so BlueStar-occupied bytes stay current without blocking UI
            if (_instanceManager != null && (DateTimeOffset.UtcNow - _lastInstancesFetchUtc).TotalSeconds > 15)
            {
                _lastInstancesFetchUtc = DateTimeOffset.UtcNow;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var all = await _instanceManager.GetAllAsync().ConfigureAwait(false);
                        _cachedInstances = all;
                        var disp = App.Current?.Dispatcher;
                        if (disp != null)
                            _ = disp.BeginInvoke(new Action(RebuildDriveForecasts));
                    }
                    catch { }
                });
            }

            RebuildDriveForecasts();

            long tempBytes = _queueManager.CalculateTempDownloadBytes();
            HasTempDownloadBytes = tempBytes > 0;
            TempDownloadSizeText = FormatBytes(tempBytes);

            int maxKbps = _appSettings?.MaxDownloadSpeedKbps ?? 0;
            SpeedLimitSummary = maxKbps > 0
                ? $"{maxKbps / 1024.0:F1} MB/s"
                : GetLoc("String_LimitNone", "None");

            bool sched = _appSettings?.DownloadScheduleEnabled ?? false;
            int sh = (_appSettings?.DownloadScheduleStartMinute ?? 0) / 60;
            int eh = (_appSettings?.DownloadScheduleEndMinute ?? 360) / 60;
            ScheduleSummary = sched ? $"{sh:D2}:00 - {eh:D2}:00" : GetLoc("String_LimitOff", "Disabled");

            PauseOnPlaySummary = (_appSettings?.PauseDownloadsWhilePlaying ?? true)
                ? GetLoc("String_LimitOn", "Enabled")
                : GetLoc("String_LimitOff", "Disabled");

            PowerActionSummary = (_appSettings?.PostDownloadPowerAction ?? "none").ToLowerInvariant() switch
            {
                "sleep" => GetLoc("String_PowerActionSleepShort", "Sleep"),
                "shutdown" => GetLoc("String_PowerActionShutdownShort", "Shut down"),
                _ => GetLoc("String_LimitNone", "None")
            };
        }
        catch
        {
        }
    }

    private void RebuildDriveForecasts()
    {
        try
        {
            string defaultDir = _appSettings?.DefaultDownloadDirectory
                                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games");
            var defaultRoot = NormalizeDriveRoot(defaultDir);
            DriveLabel = defaultDir;

            var activeJobs = DownloadQueue
                .Where(q => q.JobStatus is DownloadJobStatus.Downloading or DownloadJobStatus.Queued or DownloadJobStatus.Paused)
                .ToList();

            // Group reserved bytes per target drive
            var reservedByDrive = new System.Collections.Generic.Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var job in activeJobs)
            {
                var jobPath = !string.IsNullOrWhiteSpace(job.Instance?.InstallPath) ? job.Instance.InstallPath : defaultDir;
                var jobRoot = NormalizeDriveRoot(jobPath);
                var needed = Math.Max(0, job.TotalBytes - job.DownloadedBytes);
                reservedByDrive[jobRoot] = reservedByDrive.GetValueOrDefault(jobRoot) + needed;
            }

            // Group BlueStar-occupied bytes per drive from installed instances
            var blueStarByDrive = new System.Collections.Generic.Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var inst in _cachedInstances)
            {
                if (inst.Status == InstanceStatus.NotInstalled || string.IsNullOrWhiteSpace(inst.InstallPath))
                    continue;
                var instRoot = NormalizeDriveRoot(inst.InstallPath);
                long instBytes = inst.Depots.Where(d => d.IsDownloaded || inst.Status == InstanceStatus.Ready).Sum(d => Math.Max(0, d.SizeBytes));
                blueStarByDrive[instRoot] = blueStarByDrive.GetValueOrDefault(instRoot) + instBytes;
            }

            // Collect all relevant ready drives (all fixed drives + any referenced drive)
            var driveRoots = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase) { defaultRoot };
            foreach (var r in reservedByDrive.Keys) driveRoots.Add(r);
            foreach (var r in blueStarByDrive.Keys) driveRoots.Add(r);
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
                        driveRoots.Add(NormalizeDriveRoot(d.Name));
                }
            }
            catch { }

            var items = new System.Collections.Generic.List<DriveStorageForecast>();
            foreach (var root in driveRoots)
            {
                try
                {
                    var di = new DriveInfo(root);
                    if (!di.IsReady || di.TotalSize <= 0) continue;

                    long total = di.TotalSize;
                    long free = Math.Max(0, di.AvailableFreeSpace);
                    long blueStar = Math.Min(total - free, blueStarByDrive.GetValueOrDefault(root));
                    long reserved = reservedByDrive.GetValueOrDefault(root);
                    long otherUsed = Math.Max(0, total - free - blueStar);
                    long remaining = Math.Max(0, free - reserved);
                    bool fits = free >= reserved;

                    string label = string.IsNullOrWhiteSpace(di.VolumeLabel)
                        ? root.TrimEnd('\\')
                        : $"{root.TrimEnd('\\')} ({di.VolumeLabel})";

                    items.Add(new DriveStorageForecast(
                        DriveRoot: root,
                        DriveTitle: label,
                        TotalBytes: total,
                        AvailableBytes: free,
                        RemainingBytes: remaining,
                        BlueStarBytes: blueStar,
                        ReservedBytes: reserved,
                        OtherUsedBytes: otherUsed,
                        FitsQueue: fits,
                        IsDefaultDrive: string.Equals(root, defaultRoot, StringComparison.OrdinalIgnoreCase),
                        TotalText: FormatBytes(total),
                        AvailableText: FormatBytes(free),
                        RemainingText: FormatBytes(remaining),
                        BlueStarText: FormatBytes(blueStar),
                        ReservedText: FormatBytes(reserved),
                        OtherUsedTooltip: $"{GetLoc("String_StorageLegendOther", "Other files")}: {FormatBytes(otherUsed)}",
                        BlueStarTooltip: $"{GetLoc("String_StorageLegendBlueStar", "BlueStar")}: {FormatBytes(blueStar)}",
                        ReservedTooltip: $"{GetLoc("String_StorageLegendReserved", "Reserved")}: {FormatBytes(reserved)}",
                        RemainingTooltip: $"{GetLoc("String_StorageLegendRemaining", "Remaining")}: {FormatBytes(remaining)}"
                    ));
                }
                catch { }
            }

            // Order: drives with active reserved downloads first, then default drive, then drives with BlueStar games, then alphabetical
            var ordered = items
                .OrderByDescending(x => x.ReservedBytes > 0)
                .ThenByDescending(x => x.IsDefaultDrive)
                .ThenByDescending(x => x.BlueStarBytes > 0)
                .ThenBy(x => x.DriveRoot, StringComparer.OrdinalIgnoreCase)
                .ToList();

            DriveForecasts.Clear();
            foreach (var item in ordered)
                DriveForecasts.Add(item);

            // Keep legacy scalar properties updated for any external/test consumers
            var primary = ordered.FirstOrDefault(x => x.IsDefaultDrive) ?? ordered.FirstOrDefault();
            if (primary != null)
            {
                QueueFitsOnDrive = ordered.All(x => x.FitsQueue);
                StorageForecastText = primary.ReservedBytes > 0
                    ? string.Format(GetLoc("String_StorageForecastNeedFormat", "{0} remaining in queue · {1} free"), primary.ReservedText, primary.AvailableText)
                    : string.Format(GetLoc("String_StorageForecastIdleFormat", "{0} free on drive"), primary.AvailableText);
                RemainingAfterQueueText = QueueFitsOnDrive
                    ? string.Format(GetLoc("String_StorageFitsFormat", "Fits, {0} will remain free"), primary.RemainingText)
                    : GetLoc("String_StorageTightWarning", "Low disk space for queued downloads");
            }
        }
        catch { }
    }

    private static string NormalizeDriveRoot(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (!string.IsNullOrWhiteSpace(root)) return root.ToUpperInvariant();
        }
        catch { }
        return "C:\\";
    }

    private void RefreshPowerCountdown()
    {
        if (_powerService == null)
        {
            IsPowerCountdownActive = false;
            AfterQueueCountdownText = string.Empty;
            return;
        }

        var localizedAction = (_powerService.ActiveAction ?? string.Empty).ToLowerInvariant() switch
        {
            "sleep" => GetLoc("String_PowerActionSleepShort", "Sleep"),
            "shutdown" => GetLoc("String_PowerActionShutdownShort", "Shut down"),
            _ => _powerService.ActiveAction
        };

        IsPowerCountdownActive = _powerService.IsCountdownActive;
        AfterQueueCountdownText = _powerService.IsCountdownActive
            ? string.Format(
                GetLoc("String_AfterQueueCountdownFormat", "Action '{0}' in {1}s..."),
                localizedAction,
                _powerService.RemainingSeconds)
            : string.Empty;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:F0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F1} GB";
    }

    private static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec <= 0) return "0 MB/s";
        if (bytesPerSec < 1024 * 1024) return $"{bytesPerSec / 1024.0:F0} KB/s";
        return $"{bytesPerSec / (1024.0 * 1024):F1} MB/s";
    }

    private static string GetLoc(string key, string fallback)
    {
        try
        {
            if (System.Windows.Application.Current?.TryFindResource(key) is string s && !string.IsNullOrEmpty(s))
                return s;
        }
        catch { }
        return fallback;
    }

    [RelayCommand]
    private async Task PauseAllAsync()
    {
        foreach (var item in DownloadQueue.Where(q => q.CanPause).ToList())
        {
            await _queueManager.PauseAsync(item.Instance.Id).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task CleanTempDownloadsAsync()
    {
        await _queueManager.ClearTempDownloadFilesAsync().ConfigureAwait(true);
        RefreshLimitsAndStorage();
    }

    [RelayCommand]
    private void CancelPowerCountdown() => _powerService?.Cancel();

    [RelayCommand]
    private void OpenDownloadSettings() => OnOpenSettingsRequested?.Invoke();

    [RelayCommand]
    private void RequestRemoveJob(DownloadJobItem? job)
    {
        if (job is null) return;
        JobToRemove = job;
        RemoveModalGameName = job.Instance?.Name ?? "Game";
        IsRemoveModalOpen = true;
    }

    [RelayCommand]
    private void CancelRemoveModal()
    {
        IsRemoveModalOpen = false;
        JobToRemove = null;
    }

    [RelayCommand]
    private async Task ConfirmRemoveJobAsync()
    {
        if (JobToRemove is null)
        {
            IsRemoveModalOpen = false;
            return;
        }

        var instanceId = JobToRemove.Instance.Id;
        IsRemoveModalOpen = false;
        JobToRemove = null;

        await _queueManager.CancelOrRemoveJobAsync(instanceId).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task OpenInstanceAsync(GameInstance? instance)
    {
        if (instance != null)
        {
            var target = _instanceManager != null
                ? (await _instanceManager.GetByIdAsync(instance.Id).ConfigureAwait(true) ?? instance)
                : instance;
            OnOpenInstanceRequested?.Invoke(target);
        }
    }

    [RelayCommand]
    private void PauseDownload(Guid instanceId) => _ = _queueManager.PauseAsync(instanceId);

    [RelayCommand]
    private void ResumeDownload(Guid instanceId) => _ = _queueManager.ResumeAsync(instanceId);

    [RelayCommand]
    private void RetryDownload(Guid instanceId) => _ = _queueManager.RetryAsync(instanceId);

    [RelayCommand]
    private void CancelDownload(Guid instanceId)
    {
        var job = DownloadQueue.FirstOrDefault(q => q.Instance.Id == instanceId);
        if (job != null)
        {
            job.IsCanceling = true;
            try
            {
                if (System.Windows.Application.Current?.TryFindResource("String_Canceling") is string loc)
                    job.StatusMessage = loc;
            }
            catch { }
        }
        _ = _queueManager.CancelAsync(instanceId);
    }

    [RelayCommand]
    private void RemoveJob(Guid instanceId) => _queueManager.RemoveJob(instanceId);

    [RelayCommand]
    private void ClearCompleted() => _queueManager.ClearCompleted();

    [RelayCommand]
    private void ClearFailed() => _queueManager.ClearFailed();

    [RelayCommand]
    private void ClearAll() => _queueManager.ClearAll();

    [RelayCommand]
    private void ClearHistory() => _queueManager.ClearAll();

    [RelayCommand]
    private void RemoveHistoryEntry(DownloadLogEntry? entry)
    {
        if (entry != null) HistoryLog.Remove(entry);
    }

    [RelayCommand]
    private async Task RetryHistoryEntryAsync(DownloadLogEntry? entry)
    {
        if (entry?.Instance == null) return;
        // History entries hold the snapshot from when the job ran; retry from the
        // persisted record so a finished install is not treated as not-installed.
        var target = _instanceManager != null
            ? (await _instanceManager.GetByIdAsync(entry.Instance.Id).ConfigureAwait(true) ?? entry.Instance)
            : entry.Instance;
        await _queueManager.StartDownloadAsync(target).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task PlayHistoryEntryAsync(DownloadLogEntry? entry)
    {
        if (entry?.Instance != null)
        {
            var target = _instanceManager != null
                ? (await _instanceManager.GetByIdAsync(entry.Instance.Id).ConfigureAwait(true) ?? entry.Instance)
                : entry.Instance;
            OnOpenInstanceRequested?.Invoke(target);
        }
    }
}

public sealed record DriveStorageForecast(
    string DriveRoot,
    string DriveTitle,
    long TotalBytes,
    long AvailableBytes,
    long RemainingBytes,
    long BlueStarBytes,
    long ReservedBytes,
    long OtherUsedBytes,
    bool FitsQueue,
    bool IsDefaultDrive,
    string TotalText,
    string AvailableText,
    string RemainingText,
    string BlueStarText,
    string ReservedText,
    string OtherUsedTooltip,
    string BlueStarTooltip,
    string ReservedTooltip,
    string RemainingTooltip)
{
    public System.Windows.GridLength OtherUsedWidth => ToStar(OtherUsedBytes);
    public System.Windows.GridLength BlueStarWidth => ToStar(BlueStarBytes);
    public System.Windows.GridLength ReservedWidth => ToStar(Math.Min(AvailableBytes, ReservedBytes));
    public System.Windows.GridLength RemainingFreeWidth => ToStar(RemainingBytes);

    private System.Windows.GridLength ToStar(long bytes)
    {
        if (TotalBytes <= 0 || bytes <= 0)
            return new System.Windows.GridLength(0, System.Windows.GridUnitType.Star);
        return new System.Windows.GridLength(Math.Max(0.005, (double)bytes / TotalBytes), System.Windows.GridUnitType.Star);
    }
}
