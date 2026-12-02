using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Compat;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Launcher;

/// <summary>
/// Service that launches, monitors, captures logs, and terminates game processes.
/// Tracks multi-process sessions (LAN/Mixed multi-instance and Microsoft Store / launcher helper handoffs)
/// using OS process-exit events with zero idle CPU overhead and non-overlapping 1x playtime accounting.
/// </summary>
public sealed class GameLauncherService : IGameLauncher, IDisposable
{
    private static readonly TimeSpan PlaytimeCheckpointInterval = TimeSpan.FromSeconds(60);
    private static readonly int[] HelperHandoffDelaysMs = [400, 800, 1400];

    private readonly IInstanceManager? _instanceManager;
    private readonly IEngineDetector? _engineDetector;
    private readonly ICommunityStatsService? _statsService;
    private readonly ILogger<GameLauncherService> _logger;
    private readonly CompatLauncher? _compat;

    private readonly ConcurrentDictionary<Guid, ActiveGameSession> _sessions = new();
    private readonly object _timerGate = new();
    private Timer? _checkpointTimer;
    private int _checkpointInFlight;
    private volatile bool _disposed;

    public event EventHandler<(Guid InstanceId, bool IsRunning)>? RunningStateChanged;
    public event EventHandler<(Guid InstanceId, string LogLine)>? LogReceived;

    public GameLauncherService(
        ILogger<GameLauncherService> logger,
        IInstanceManager? instanceManager = null,
        IEngineDetector? engineDetector = null,
        ICommunityStatsService? statsService = null,
        CompatLauncher? compat = null)
    {
        _compat = compat;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _instanceManager = instanceManager;
        _engineDetector = engineDetector;
        _statsService = statsService;
    }

    public Task<GameLaunchResult> LaunchAsync(GameInstance instance, Action<string>? onLog = null, CancellationToken ct = default)
        => LaunchAsync(instance, allowMultipleInstances: false, onLog, ct);

    public async Task<GameLaunchResult> LaunchAsync(
        GameInstance instance,
        bool allowMultipleInstances,
        Action<string>? onLog = null,
        CancellationToken ct = default)
    {
        if (instance is null)
            return new GameLaunchResult(false, "Instance cannot be null.");

        if (_disposed)
            return new GameLaunchResult(false, "Launcher is disposed.");

        if (instance.Origin == InstanceOrigin.Steam)
        {
            // If install directory or executable is not present on disk, launch via Steam protocol
            var needsSteamProtocol = string.IsNullOrWhiteSpace(instance.InstallPath) ||
                                     !Directory.Exists(instance.InstallPath) ||
                                     string.IsNullOrWhiteSpace(instance.ExecutablePath) ||
                                     !File.Exists(instance.ExecutablePath);

            // On Linux a Steam game only bypasses Steam when ReFix or another emulator replaced its steam_api.
            if (OperatingSystem.IsLinux() && !instance.EmulatorEnabled)
                needsSteamProtocol = true;

            if (needsSteamProtocol && instance.AppId > 0)
            {
                try
                {
                    _logger.LogInformation("Launching Steam game {Name} (AppID: {AppId}) via Steam client protocol...", instance.Name, instance.AppId);
                    Process.Start(new ProcessStartInfo($"steam://rungameid/{instance.AppId}") { UseShellExecute = true });
                    return new GameLaunchResult(true, "Launched via Steam");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to launch Steam game via protocol");
                    return new GameLaunchResult(false, $"Failed to launch Steam game: {ex.Message}");
                }
            }
        }

        if (string.IsNullOrWhiteSpace(instance.InstallPath) || !Directory.Exists(instance.InstallPath))
            return new GameLaunchResult(false, "Game install directory does not exist.");

        if (!allowMultipleInstances && IsRunning(instance.Id))
            return new GameLaunchResult(false, "Game is already running.");

        // Resolve executable path
        string? exePath = instance.ExecutablePath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            exePath = _engineDetector?.FindPrimaryExecutable(instance.InstallPath, instance.Name)
                      ?? ShortcutHelper.FindGameExecutables(instance.InstallPath, instance.Name).FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            if (instance.Origin == InstanceOrigin.Steam && instance.AppId > 0)
            {
                try
                {
                    _logger.LogInformation("Executable not found locally, launching Steam game {Name} via Steam protocol...", instance.Name);
                    Process.Start(new ProcessStartInfo($"steam://rungameid/{instance.AppId}") { UseShellExecute = true });
                    return new GameLaunchResult(true, "Launched via Steam");
                }
                catch (Exception ex)
                {
                    return new GameLaunchResult(false, $"Failed to launch Steam game: {ex.Message}");
                }
            }

            return new GameLaunchResult(false, "No executable (.exe) found in the game folder. Please configure the executable in instance settings.");
        }

        var workingDir = Path.GetDirectoryName(exePath) ?? instance.InstallPath;

        ProcessStartInfo psi;
        CompatCommand? plannedCompatCommand = null;
        if (_compat != null && OperatingSystem.IsLinux())
        {
            CompatCommand command;
            try
            {
                command = _compat.Plan(instance, exePath);
            }
            catch (InvalidOperationException ex)
            {
                return new GameLaunchResult(false, ex.Message);
            }

            if (command.SteamUrl != null)
            {
                Process.Start(new ProcessStartInfo("xdg-open", command.SteamUrl) { UseShellExecute = false });
                return new GameLaunchResult(true, "Launched through Steam");
            }

            psi = _compat.ToStartInfo(command, workingDir);
            plannedCompatCommand = command;
            if (command.Notice != null)
                onLog?.Invoke(command.Notice);
        }
        else
        {
            psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = false
            };

            // Add custom launch arguments
            if (!string.IsNullOrWhiteSpace(instance.LaunchArguments))
            {
                psi.Arguments = instance.LaunchArguments;
            }
        }

        // Set fix environment variables for Unreal & older clients if needed
        psi.Environment["OPENSSL_ia32cap"] = "~0x20000000";

        try
        {
            _logger.LogInformation("Launching game {GameName} via {ExePath} with args: '{Args}' (Additional={Additional})",
                instance.Name, exePath, psi.Arguments, allowMultipleInstances);

            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var now = DateTimeOffset.UtcNow;

            var session = _sessions.AddOrUpdate(
                instance.Id,
                _ => new ActiveGameSession
                {
                    Instance = instance,
                    InstallRoot = NormalizeInstallRoot(instance.InstallPath),
                    IsHelperCandidate = IsHelperOrLauncherExe(exePath, instance),
                    SessionStartUtc = now,
                    LastCommittedUtc = now
                },
                (_, existing) =>
                {
                    lock (existing.Gate)
                    {
                        if (!existing.Ended)
                        {
                            existing.Instance = instance;
                            if (IsHelperOrLauncherExe(exePath, instance))
                                existing.IsHelperCandidate = true;
                            return existing;
                        }
                    }

                    return new ActiveGameSession
                    {
                        Instance = instance,
                        InstallRoot = NormalizeInstallRoot(instance.InstallPath),
                        IsHelperCandidate = IsHelperOrLauncherExe(exePath, instance),
                        SessionStartUtc = now,
                        LastCommittedUtc = now
                    };
                });

            if (plannedCompatCommand != null)
            {
                session.CompatCommand = plannedCompatCommand;
            }

            var isFirstProcessInSession = !session.HasLiveProcesses;

            var attachedEntry = AttachOutputAndStart(session, process, exePath, onLog);

            var pid = attachedEntry.Pid;
            EnsureCheckpointTimerRunning();

            if (isFirstProcessInSession && _instanceManager != null)
            {
                try
                {
                    var updated = instance with
                    {
                        Status = InstanceStatus.Running,
                        LastPlayedAt = session.SessionStartUtc,
                        ExecutablePath = exePath
                    };
                    await _instanceManager.UpdateAsync(updated, CancellationToken.None).ConfigureAwait(false);
                }
                catch { }
            }

            if (isFirstProcessInSession)
            {
                RunningStateChanged?.Invoke(this, (instance.Id, true));
            }

            // If the launched process already terminated before/right as we subscribed, make sure we still run exit handling.
            if (attachedEntry.HasExitedFlag)
            {
                _ = HandleProcessExitedAsync(session, attachedEntry);
            }

            return new GameLaunchResult(true, "Game launched successfully.", pid);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to launch {GameName}", instance.Name);
            return new GameLaunchResult(false, $"Launch failed: {ex.Message}");
        }
    }

    private TrackedProcess AttachOutputAndStart(
        ActiveGameSession session,
        Process process,
        string exePath,
        Action<string>? onLog)
    {
        var entry = new TrackedProcess(process, exePath);

        DataReceivedEventHandler? outHandler = null;
        DataReceivedEventHandler? errHandler = null;
        EventHandler? exitHandler = null;

        void DetachHandlers()
        {
            try
            {
                if (outHandler != null) process.OutputDataReceived -= outHandler;
                if (errHandler != null) process.ErrorDataReceived -= errHandler;
                if (exitHandler != null) process.Exited -= exitHandler;
            }
            catch { }
        }

        entry.DetachHandlers = DetachHandlers;

        outHandler = (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            _logger.LogDebug("[Game {Game}] {Log}", session.Instance.Name, e.Data);
            onLog?.Invoke(e.Data);
            LogReceived?.Invoke(this, (session.Instance.Id, e.Data));
        };

        errHandler = (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            _logger.LogWarning("[Game {Game} ERR] {Log}", session.Instance.Name, e.Data);
            onLog?.Invoke($"[ERR] {e.Data}");
            LogReceived?.Invoke(this, (session.Instance.Id, $"[ERR] {e.Data}"));
        };

        exitHandler = (_, _) => _ = HandleProcessExitedAsync(session, entry);

        process.OutputDataReceived += outHandler;
        process.ErrorDataReceived += errHandler;
        process.Exited += exitHandler;

        process.Start();
        entry.Pid = process.Id;

        lock (session.Gate)
        {
            session.Processes[entry.Pid] = entry;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            if (process.HasExited && Interlocked.Exchange(ref entry.ExitHandled, 1) == 0)
            {
                entry.HasExitedFlag = true;
            }
        }
        catch { }

        return entry;
    }

    private bool TryAttachDiscoveredProcess(ActiveGameSession session, Process process, string exePath)
    {
        int pid;
        try
        {
            if (process.HasExited)
            {
                process.Dispose();
                return false;
            }
            pid = process.Id;
        }
        catch
        {
            try { process.Dispose(); } catch { }
            return false;
        }

        var entry = new TrackedProcess(process, exePath) { Pid = pid };

        lock (session.Gate)
        {
            if (session.Ended || session.KillRequested || session.Processes.ContainsKey(pid) || session.KnownExitedPids.Contains(pid))
            {
                process.Dispose();
                return false;
            }
            session.Processes[pid] = entry;
        }

        EventHandler? exitHandler = null;
        void DetachHandlers()
        {
            try
            {
                if (exitHandler != null) process.Exited -= exitHandler;
            }
            catch { }
        }
        entry.DetachHandlers = DetachHandlers;
        exitHandler = (_, _) => _ = HandleProcessExitedAsync(session, entry);

        try
        {
            process.EnableRaisingEvents = true;
            process.Exited += exitHandler;

            if (process.HasExited)
            {
                _ = HandleProcessExitedAsync(session, entry);
            }

            _logger.LogInformation("Attached successor/sibling game process PID {Pid} ({Exe}) for {Game}",
                pid, Path.GetFileName(exePath), session.Instance.Name);
            return true;
        }
        catch
        {
            lock (session.Gate)
            {
                session.Processes.Remove(pid);
                session.KnownExitedPids.Add(pid);
            }
            DetachHandlers();
            try { process.Dispose(); } catch { }
            return false;
        }
    }

    private async Task HandleProcessExitedAsync(ActiveGameSession session, TrackedProcess entry)
    {
        if (Interlocked.Exchange(ref entry.ExitHandled, 1) != 0)
            return;

        entry.DetachHandlers?.Invoke();

        bool shouldLookForHandoff;
        lock (session.Gate)
        {
            if (entry.Pid > 0)
            {
                session.Processes.Remove(entry.Pid);
                session.KnownExitedPids.Add(entry.Pid);
            }

            if (session.Ended)
            {
                shouldLookForHandoff = false;
            }
            else if (HasAnyLiveProcessLocked(session))
            {
                // Another window/process of this same instance is still running; keep session & playtime alive.
                shouldLookForHandoff = false;
                try { entry.Process.Dispose(); } catch { }
                return;
            }
            else
            {
                shouldLookForHandoff = !session.KillRequested
                    && !_disposed
                    && CanProbeInstallRoot(session, entry.ExePath);
            }
        }

        try { entry.Process.Dispose(); } catch { }

        if (shouldLookForHandoff)
        {
            // First check immediately (handles launcher stubs where real game already spawned).
            if (TryAttachLiveProcessesInRoot(session) > 0)
                return;

            // If this is a Microsoft Store gamelaunchhelper.exe / launcher stub, wait briefly for GamingServices / bootstrapper handoff.
            if (session.IsHelperCandidate)
            {
                foreach (var delayMs in HelperHandoffDelaysMs)
                {
                    if (_disposed || session.KillRequested || session.Ended) break;
                    try { await Task.Delay(delayMs).ConfigureAwait(false); } catch { break; }
                    if (_disposed || session.KillRequested || session.Ended) break;

                    if (session.HasLiveProcesses || TryAttachLiveProcessesInRoot(session) > 0)
                        return;
                }
            }
        }

        if (session.HasLiveProcesses)
            return;

        await FinalizeSessionAsync(session).ConfigureAwait(false);
    }

    private int TryAttachLiveProcessesInRoot(ActiveGameSession session)
    {
        if (string.IsNullOrEmpty(session.InstallRoot) || !Directory.Exists(session.InstallRoot))
            return 0;

        var attached = 0;
        Process[] allProcesses;
        try
        {
            allProcesses = Process.GetProcesses();
        }
        catch
        {
            return 0;
        }

        foreach (var candidate in allProcesses)
        {
            var kept = false;
            try
            {
                if (candidate.HasExited) continue;

                var pid = candidate.Id;
                lock (session.Gate)
                {
                    if (session.Ended || session.KillRequested ||
                        session.Processes.ContainsKey(pid) ||
                        session.KnownExitedPids.Contains(pid))
                    {
                        continue;
                    }
                }

                var path = TryGetMainModuleFileName(candidate);
                if (string.IsNullOrWhiteSpace(path)) continue;
                if (!IsPathInsideRoot(path, session.InstallRoot)) continue;
                if (IsIgnoredAuxiliaryProcess(path)) continue;

                if (TryAttachDiscoveredProcess(session, candidate, path))
                {
                    kept = true;
                    attached++;
                }
            }
            catch { }
            finally
            {
                if (!kept)
                {
                    try { candidate.Dispose(); } catch { }
                }
            }
        }

        return attached;
    }

    private async Task FinalizeSessionAsync(ActiveGameSession session)
    {
        TimeSpan uncommittedDelta;
        TimeSpan totalDuration;
        GameInstance snapshot;

        lock (session.Gate)
        {
            if (session.Ended) return;
            if (!session.KillRequested && HasAnyLiveProcessLocked(session)) return;

            session.Ended = true;
            var now = DateTimeOffset.UtcNow;
            uncommittedDelta = now > session.LastCommittedUtc ? now - session.LastCommittedUtc : TimeSpan.Zero;
            session.LastCommittedUtc = now;
            totalDuration = now > session.SessionStartUtc ? now - session.SessionStartUtc : TimeSpan.Zero;
            snapshot = session.Instance;
        }

        _sessions.TryRemove(new KeyValuePair<Guid, ActiveGameSession>(session.Instance.Id, session));
        StopCheckpointTimerIfIdle();

        _logger.LogInformation("Game {GameName} exited. Session duration: {Duration}", snapshot.Name, totalDuration);

        if (_instanceManager != null)
        {
            try
            {
                var fresh = await _instanceManager.GetByIdAsync(snapshot.Id, CancellationToken.None).ConfigureAwait(false) ?? snapshot;
                var updated = fresh with
                {
                    Status = InstanceStatus.Ready,
                    LastPlayedAt = DateTimeOffset.UtcNow,
                    TotalPlayTime = fresh.TotalPlayTime + uncommittedDelta
                };
                await _instanceManager.UpdateAsync(updated, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to persist instance status on exit for {Game}", snapshot.Name);
            }
        }

        RunningStateChanged?.Invoke(this, (snapshot.Id, false));

        if (_statsService != null && snapshot.AppId > 0)
        {
            var reportedName = !string.IsNullOrWhiteSpace(snapshot.Metadata?.Name)
                ? snapshot.Metadata.Name
                : snapshot.Name;
            _ = _statsService.ReportGamePlayAsync((int)snapshot.AppId, reportedName, totalDuration, CancellationToken.None);
        }
    }

    private void EnsureCheckpointTimerRunning()
    {
        if (_disposed) return;
        lock (_timerGate)
        {
            if (_disposed || _checkpointTimer != null || _sessions.IsEmpty) return;
            _checkpointTimer = new Timer(_ => _ = FlushActivePlaytimeAsync(), null, PlaytimeCheckpointInterval, PlaytimeCheckpointInterval);
        }
    }

    private void StopCheckpointTimerIfIdle()
    {
        lock (_timerGate)
        {
            if (_sessions.IsEmpty && _checkpointTimer != null)
            {
                _checkpointTimer.Dispose();
                _checkpointTimer = null;
            }
        }
    }

    private async Task FlushActivePlaytimeAsync()
    {
        if (_disposed || _instanceManager == null || Interlocked.Exchange(ref _checkpointInFlight, 1) != 0)
            return;

        try
        {
            foreach (var session in _sessions.Values)
            {
                if (_disposed) break;

                TimeSpan delta;
                Guid instanceId;
                GameInstance snapshot;
                lock (session.Gate)
                {
                    if (session.Ended || !HasAnyLiveProcessLocked(session)) continue;
                    var now = DateTimeOffset.UtcNow;
                    delta = now > session.LastCommittedUtc ? now - session.LastCommittedUtc : TimeSpan.Zero;
                    if (delta < TimeSpan.FromSeconds(1)) continue;
                    session.LastCommittedUtc = now;
                    instanceId = session.Instance.Id;
                    snapshot = session.Instance;
                }

                try
                {
                    var fresh = await _instanceManager.GetByIdAsync(instanceId, CancellationToken.None).ConfigureAwait(false) ?? snapshot;
                    var updated = fresh with
                    {
                        Status = InstanceStatus.Running,
                        LastPlayedAt = DateTimeOffset.UtcNow,
                        TotalPlayTime = fresh.TotalPlayTime + delta
                    };
                    await _instanceManager.UpdateAsync(updated, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Playtime checkpoint skipped for {Game}", snapshot.Name);
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _checkpointInFlight, 0);
        }
    }

    public async Task<bool> KillAsync(Guid instanceId)
    {
        if (!_sessions.TryGetValue(instanceId, out var session))
            return false;

        List<TrackedProcess> toKill;
        CompatCommand? compatCommand;
        lock (session.Gate)
        {
            session.KillRequested = true;
            compatCommand = session.CompatCommand;
            session.CompatCommand = null;
            toKill = session.Processes.Values.ToList();
            session.Processes.Clear();
        }

        // Wine games spawn processes outside our tree (wineserver, launchers): stop the whole prefix first.
        if (_compat != null && compatCommand != null)
            await _compat.StopAsync(compatCommand).ConfigureAwait(false);

        var killedAny = false;
        foreach (var entry in toKill)
        {
            entry.DetachHandlers?.Invoke();
            try
            {
                if (!entry.Process.HasExited)
                {
                    entry.Process.Kill(entireProcessTree: true);
                    killedAny = true;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to kill process {Pid} for instance {Id}", entry.Pid, instanceId);
            }
            finally
            {
                try { entry.Process.Dispose(); } catch { }
            }
        }

        await FinalizeSessionAsync(session).ConfigureAwait(false);
        return killedAny || compatCommand != null;
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_timerGate)
        {
            _checkpointTimer?.Dispose();
            _checkpointTimer = null;
        }

        foreach (var session in _sessions.Values)
        {
            List<TrackedProcess> toKill;
            lock (session.Gate)
            {
                session.KillRequested = true;
                session.Ended = true;
                toKill = session.Processes.Values.ToList();
                session.Processes.Clear();
            }

            foreach (var entry in toKill)
            {
                entry.DetachHandlers?.Invoke();
                try
                {
                    if (!entry.Process.HasExited) entry.Process.Kill(true);
                }
                catch { }
                try { entry.Process.Dispose(); } catch { }
            }
        }
        _sessions.Clear();
    }

    public bool IsRunning(Guid instanceId)
        => _sessions.TryGetValue(instanceId, out var session) && session.HasLiveProcesses;

    public int? GetProcessId(Guid instanceId)
    {
        if (!_sessions.TryGetValue(instanceId, out var session))
            return null;

        lock (session.Gate)
        {
            foreach (var entry in session.Processes.Values)
            {
                try
                {
                    if (!entry.Process.HasExited) return entry.Process.Id;
                }
                catch { }
            }
        }
        return null;
    }

    private static bool HasAnyLiveProcessLocked(ActiveGameSession session)
    {
        foreach (var entry in session.Processes.Values)
        {
            try
            {
                if (!entry.Process.HasExited) return true;
            }
            catch { }
        }
        return false;
    }

    private static string NormalizeInstallRoot(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath)) return string.Empty;
        try
        {
            return Path.GetFullPath(installPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                   + Path.DirectorySeparatorChar;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool CanProbeInstallRoot(ActiveGameSession session, string exitedExePath)
        => !string.IsNullOrEmpty(session.InstallRoot)
           && Directory.Exists(session.InstallRoot)
           && (session.IsHelperCandidate || IsPathInsideRoot(exitedExePath, session.InstallRoot));

    private static bool IsPathInsideRoot(string? path, string normalizedRootWithSeparator)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrEmpty(normalizedRootWithSeparator))
            return false;
        try
        {
            var full = Path.GetFullPath(path);
            return full.StartsWith(normalizedRootWithSeparator, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsHelperOrLauncherExe(string? exePath, GameInstance instance)
    {
        if (instance.Origin == InstanceOrigin.MicrosoftStore)
            return true;

        var name = Path.GetFileNameWithoutExtension(exePath ?? string.Empty);
        if (string.IsNullOrEmpty(name)) return false;

        return name.Contains("gamelaunchhelper", StringComparison.OrdinalIgnoreCase)
               || name.Contains("bootstrapper", StringComparison.OrdinalIgnoreCase)
               || name.Equals("launcher", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith("launcher", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsIgnoredAuxiliaryProcess(string exePath)
    {
        var name = Path.GetFileNameWithoutExtension(exePath);
        return name.StartsWith("UnityCrashHandler", StringComparison.OrdinalIgnoreCase)
               || name.Contains("crashpad", StringComparison.OrdinalIgnoreCase)
               || name.Equals("werfault", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("vc_redist", StringComparison.OrdinalIgnoreCase)
               || name.Equals("dxsetup", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("unins", StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryGetMainModuleFileName(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    private sealed class ActiveGameSession
    {
        public required GameInstance Instance { get; set; }
        public required string InstallRoot { get; init; }
        public bool IsHelperCandidate { get; set; }
        public DateTimeOffset SessionStartUtc { get; init; }
        public DateTimeOffset LastCommittedUtc { get; set; }
        public CompatCommand? CompatCommand { get; set; }
        public bool KillRequested { get; set; }
        public bool Ended { get; set; }
        public object Gate { get; } = new();
        public Dictionary<int, TrackedProcess> Processes { get; } = new();
        public HashSet<int> KnownExitedPids { get; } = new();

        public bool HasLiveProcesses
        {
            get
            {
                lock (Gate)
                {
                    if (Ended) return false;
                    return HasAnyLiveProcessLocked(this);
                }
            }
        }
    }

    private sealed class TrackedProcess
    {
        public TrackedProcess(Process process, string exePath)
        {
            Process = process;
            ExePath = exePath;
        }

        public Process Process { get; }
        public string ExePath { get; }
        public int Pid { get; set; }
        public int ExitHandled;
        public volatile bool HasExitedFlag;
        public Action? DetachHandlers { get; set; }
    }
}
