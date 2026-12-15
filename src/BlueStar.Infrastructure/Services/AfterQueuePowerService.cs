using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Manages cancelable 60-second countdowns for post-queue power actions (Sleep or Shutdown).
/// Guarded cleanly so Linux builds cleanly and non-Windows hosts simply log a notice.
/// </summary>
public sealed class AfterQueuePowerService : IDisposable
{
    private readonly AppSettingsService? _settings;
    private readonly ILogger<AfterQueuePowerService>? _logger;
    private readonly Func<string, CancellationToken, Task>? _executorOverride;
    private readonly object _gate = new();
    private CancellationTokenSource? _countdownCts;

    public AfterQueuePowerService(
        AppSettingsService? settings = null,
        ILogger<AfterQueuePowerService>? logger = null)
    {
        _settings = settings;
        _logger = logger;
    }

    internal AfterQueuePowerService(
        AppSettingsService? settings,
        Func<string, CancellationToken, Task> executorOverride,
        ILogger<AfterQueuePowerService>? logger = null)
    {
        _settings = settings;
        _executorOverride = executorOverride;
        _logger = logger;
    }

    public bool IsCountdownActive { get; private set; }
    public string ActiveAction { get; private set; } = "none";
    public int RemainingSeconds { get; private set; }

    public event EventHandler? StateChanged;

    public void ScheduleIfConfigured(bool anyFailed, int countdownSeconds = 60)
    {
        string action = _settings?.PostDownloadPowerAction ?? "none";
        if (anyFailed || string.Equals(action, "none", StringComparison.OrdinalIgnoreCase))
        {
            Cancel();
            return;
        }

        Cancel();

        CancellationTokenSource cts;
        lock (_gate)
        {
            cts = new CancellationTokenSource();
            _countdownCts = cts;
            ActiveAction = action;
            RemainingSeconds = Math.Max(1, countdownSeconds);
            IsCountdownActive = true;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);

        _ = Task.Run(async () =>
        {
            try
            {
                while (RemainingSeconds > 0 && !cts.Token.IsCancellationRequested)
                {
                    await Task.Delay(1000, cts.Token).ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (cts.Token.IsCancellationRequested) return;
                        RemainingSeconds = Math.Max(0, RemainingSeconds - 1);
                    }
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }

                if (!cts.Token.IsCancellationRequested)
                {
                    await ExecutePowerActionAsync(action, cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_countdownCts, cts))
                    {
                        IsCountdownActive = false;
                        RemainingSeconds = 0;
                        _countdownCts = null;
                    }
                }
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    public void Cancel()
    {
        CancellationTokenSource? toCancel;
        bool changed = false;
        lock (_gate)
        {
            toCancel = _countdownCts;
            _countdownCts = null;
            if (IsCountdownActive)
            {
                IsCountdownActive = false;
                RemainingSeconds = 0;
                ActiveAction = "none";
                changed = true;
            }
        }

        if (toCancel != null)
        {
            try { toCancel.Cancel(); } catch { }
            try { toCancel.Dispose(); } catch { }
        }

        if (changed) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task ExecutePowerActionAsync(string action, CancellationToken ct)
    {
        if (_executorOverride != null)
        {
            await _executorOverride(action, ct).ConfigureAwait(false);
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            _logger?.LogInformation("Post-download power action '{Action}' skipped on non-Windows host.", action);
            return;
        }

        _logger?.LogInformation("Executing post-download power action: {Action}", action);
        if (string.Equals(action, "sleep", StringComparison.OrdinalIgnoreCase))
        {
            NativeMethods.SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
        }
        else if (string.Equals(action, "shutdown", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo("shutdown", "/s /t 0")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
    }

    public void Dispose() => Cancel();

    private static class NativeMethods
    {
        [DllImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
    }
}
