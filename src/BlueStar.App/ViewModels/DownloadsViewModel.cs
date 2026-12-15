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
            string targetDir = _appSettings?.DefaultDownloadDirectory
                               ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games");
            var root = Path.GetPathRoot(Path.GetFullPath(targetDir)) ?? "C:\\";
            DriveLabel = targetDir;

            long freeBytes = 0;
            try { freeBytes = new DriveInfo(root).AvailableFreeSpace; } catch { }

            long neededBytes = DownloadQueue
                .Where(q => q.JobStatus is DownloadJobStatus.Downloading or DownloadJobStatus.Queued or DownloadJobStatus.Paused)
                .Sum(q => Math.Max(0, q.TotalBytes - q.DownloadedBytes));

            QueueFitsOnDrive = freeBytes >= neededBytes;
            StorageForecastText = neededBytes > 0
                ? string.Format(GetLoc("String_StorageForecastNeedFormat", "{0} remaining in queue · {1} free"), FormatBytes(neededBytes), FormatBytes(freeBytes))
                : string.Format(GetLoc("String_StorageForecastIdleFormat", "{0} free on drive"), FormatBytes(freeBytes));

            RemainingAfterQueueText = QueueFitsOnDrive
                ? string.Format(GetLoc("String_StorageFitsFormat", "Fits, {0} will remain free"), FormatBytes(Math.Max(0, freeBytes - neededBytes)))
                : GetLoc("String_StorageTightWarning", "Low disk space for queued downloads");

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
    private void RetryHistoryEntry(DownloadLogEntry? entry)
    {
        if (entry?.Instance != null) _ = _queueManager.StartDownloadAsync(entry.Instance);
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
