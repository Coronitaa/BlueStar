using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlueStar.App.ViewModels;

/// <summary>
/// ViewModel managing real-time log streaming, searching, level filtering,
/// and diagnostic report export for the Debug Console window.
/// </summary>
public partial class DebugConsoleViewModel : ObservableObject, IDisposable
{
    private readonly IDebugLogService _debugLogService;
    private readonly INotificationService _notificationService;
    private const int MaxLogCapacity = 1000;
    private readonly List<LogMessageItem> _allLogs = new();
    private readonly ConcurrentQueue<LogMessageItem> _incomingQueue = new();
    private int _isDrainScheduled;
    private readonly object _syncLock = new();
    private bool _disposed;

    public Action? RequestScrollToEnd { get; set; }

    public ObservableCollection<LogMessageItem> FilteredLogs { get; } = new();

    public IReadOnlyList<string> LevelFilters { get; } =
    [
        "All Levels",
        "Info & Above",
        "Warnings Only",
        "Errors Only",
        "Debug & Verbose"
    ];

    [ObservableProperty]
    private string _selectedLevelFilter = "All Levels";

    partial void OnSelectedLevelFilterChanged(string value)
    {
        ApplyFilter();
    }

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    partial void OnSearchQueryChanged(string value)
    {
        ApplyFilter();
    }

    [ObservableProperty]
    private bool _isAutoScrollEnabled = true;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _warningCount;

    [ObservableProperty]
    private int _errorCount;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool _isGeneratingReport;

    public DebugConsoleViewModel(
        IDebugLogService debugLogService,
        INotificationService notificationService)
    {
        _debugLogService = debugLogService ?? throw new ArgumentNullException(nameof(debugLogService));
        _notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));

        // Load existing captured logs from service
        var recent = _debugLogService.GetRecentLogs();
        lock (_syncLock)
        {
            _allLogs.AddRange(recent);
            while (_allLogs.Count > MaxLogCapacity)
            {
                _allLogs.RemoveAt(0);
            }
        }

        UpdateCounters();
        ApplyFilter();

        // Subscribe to real-time logs
        _debugLogService.LogEmitted += OnLogEmitted;
    }

    private void OnLogEmitted(LogMessageItem item)
    {
        if (_disposed) return;
        _incomingQueue.Enqueue(item);

        if (Interlocked.CompareExchange(ref _isDrainScheduled, 1, 0) == 0)
        {
            Application.Current?.Dispatcher?.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, DrainLogs);
        }
    }

    private void DrainLogs()
    {
        Interlocked.Exchange(ref _isDrainScheduled, 0);
        if (_disposed) return;

        var batch = new List<LogMessageItem>();
        while (_incomingQueue.TryDequeue(out var log))
        {
            batch.Add(log);
        }

        if (batch.Count == 0) return;

        lock (_syncLock)
        {
            _allLogs.AddRange(batch);
            while (_allLogs.Count > MaxLogCapacity)
            {
                _allLogs.RemoveAt(0);
            }
        }

        UpdateCounters();

        bool addedToFiltered = false;
        foreach (var item in batch)
        {
            if (MatchesFilter(item))
            {
                FilteredLogs.Add(item);
                addedToFiltered = true;
            }
        }

        while (FilteredLogs.Count > MaxLogCapacity)
        {
            FilteredLogs.RemoveAt(0);
        }

        if (addedToFiltered && IsAutoScrollEnabled)
        {
            RequestScrollToEnd?.Invoke();
        }
    }

    private void UpdateCounters()
    {
        TotalCount = _debugLogService.TotalLogsCount;
        WarningCount = _debugLogService.WarningsCount;
        ErrorCount = _debugLogService.ErrorsCount;
    }

    private void ApplyFilter()
    {
        var query = SearchQuery?.Trim();
        var level = SelectedLevelFilter;

        List<LogMessageItem> snapshot;
        lock (_syncLock)
        {
            snapshot = _allLogs.ToList();
        }

        var matching = snapshot.Where(item => MatchesFilter(item, query, level)).ToList();

        FilteredLogs.Clear();
        var toTake = matching.Count > MaxLogCapacity ? matching.Skip(matching.Count - MaxLogCapacity) : matching;
        foreach (var log in toTake)
        {
            FilteredLogs.Add(log);
        }

        if (IsAutoScrollEnabled && FilteredLogs.Count > 0)
        {
            RequestScrollToEnd?.Invoke();
        }
    }

    private bool MatchesFilter(LogMessageItem item)
    {
        return MatchesFilter(item, SearchQuery?.Trim(), SelectedLevelFilter);
    }

    private static bool MatchesFilter(LogMessageItem item, string? query, string level)
    {
        // Level filter
        bool levelMatch = level switch
        {
            "Info & Above" => item.Severity is LogSeverity.Information or LogSeverity.Warning or LogSeverity.Error or LogSeverity.Fatal,
            "Warnings Only" => item.Severity == LogSeverity.Warning,
            "Errors Only" => item.Severity is LogSeverity.Error or LogSeverity.Fatal,
            "Debug & Verbose" => item.Severity is LogSeverity.Debug or LogSeverity.Verbose,
            _ => true // "All Levels"
        };

        if (!levelMatch) return false;

        // Search text filter
        if (string.IsNullOrEmpty(query)) return true;

        if (item.Message.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrEmpty(item.SourceContext) && item.SourceContext.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrEmpty(item.Exception) && item.Exception.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (item.SeverityCode.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    private static string Res(string key, string fallback) =>
        Application.Current?.TryFindResource("String_" + key) is string { Length: > 0 } text ? text : fallback;

    [RelayCommand]
    private void ClearLogs()
    {
        _debugLogService.Clear();
        lock (_syncLock)
        {
            _allLogs.Clear();
        }
        FilteredLogs.Clear();
        UpdateCounters();
        StatusMessage = Res("DebugLogsClearedStatus", "Console and in-memory log buffer cleared.");
    }

    [RelayCommand]
    private void CopyAllLogs()
    {
        try
        {
            IReadOnlyList<LogMessageItem> logsToCopy;
            lock (_syncLock)
            {
                logsToCopy = FilteredLogs.Count > 0 ? FilteredLogs.ToList() : _allLogs.ToList();
            }

            var sb = new StringBuilder();
            foreach (var log in logsToCopy)
            {
                sb.AppendLine(log.FullText);
            }

            Clipboard.SetDataObject(sb.ToString(), true);
            StatusMessage = string.Format(Res("DebugLogsCopiedStatusFormat", "Copied {0} log lines to clipboard."), logsToCopy.Count);
            _notificationService.ShowSuccess(
                Res("DebugLogsCopiedTitle", "Logs Copied"),
                string.Format(Res("DebugLogsCopiedDescFormat", "Copied {0} log entries to clipboard."), logsToCopy.Count));
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Res("DebugCopyFailedFormat", "Copy failed: {0}"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task GenerateDiagnosticReportAsync()
    {
        if (IsGeneratingReport) return;

        IsGeneratingReport = true;
        StatusMessage = Res("DebugCompilingReport", "Compiling diagnostic report...");

        try
        {
            var filePath = await _debugLogService.GenerateDiagnosticReportAsync(CancellationToken.None).ConfigureAwait(true);
            var fileName = Path.GetFileName(filePath);

            StatusMessage = string.Format(Res("DebugReportReadyStatusFormat", "✅ Diagnostic log ready: {0}"), fileName);
            _notificationService.ShowSuccess(
                Res("DebugReportGeneratedTitle", "Diagnostic Report Generated"),
                string.Format(Res("DebugReportGeneratedDescFormat", "Created: {0}\nReady for GitHub issues and troubleshooting."), fileName));

            try
            {
                Clipboard.SetDataObject(filePath, true);
            }
            catch { }
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Res("DebugReportErrorStatusFormat", "Error generating report: {0}"), ex.Message);
            _notificationService.ShowError(Res("DebugReportFailedTitle", "Report Generation Failed"), ex.Message);
        }
        finally
        {
            IsGeneratingReport = false;
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            var path = _debugLogService.LogsDirectoryPath;
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Res("DebugOpenFolderErrorFormat", "Could not open folder: {0}"), ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debugLogService.LogEmitted -= OnLogEmitted;
    }
}
