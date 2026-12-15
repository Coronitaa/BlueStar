using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Storage;
using DepotDownloader;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Downloader;

/// <summary>
/// Implements <see cref="IDownloadProvider"/> using the in-process DepotDownloadEngine.
/// Replaces the previous Process-based wrapper with direct library calls,
/// providing real-time progress, proper error propagation, and resume support.
/// </summary>
public partial class DepotDownloaderProvider : IDownloadProvider
{
    private readonly AppSettingsService? _appSettings;
    private readonly IManifestCacheService? _manifestCache;
    private readonly IDepotKeyRepository? _keyRepository;
    private readonly ISteamActiveUserTokenProvider? _steamTokenProvider;
    private readonly IDepotBoxApiClient? _apiClient;
    private readonly IDepotBoxArchiveParser? _archiveParser;
    private readonly IManifestRegistry? _manifestRegistry;
    private readonly IInstanceManager? _instanceManager;
    private readonly ILogger<DepotDownloaderProvider> _logger;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeDownloads = new();
    private readonly ConcurrentDictionary<string, byte> _rejectedSessionTokens = new(StringComparer.Ordinal);

    public DepotDownloaderProvider(
        ILogger<DepotDownloaderProvider> logger,
        AppSettingsService? appSettings = null,
        IManifestCacheService? manifestCache = null,
        IDepotKeyRepository? keyRepository = null,
        ISteamActiveUserTokenProvider? steamTokenProvider = null,
        IDepotBoxApiClient? apiClient = null,
        IDepotBoxArchiveParser? archiveParser = null,
        IManifestRegistry? manifestRegistry = null,
        IInstanceManager? instanceManager = null)
    {
        _logger = logger;
        _appSettings = appSettings;
        _manifestCache = manifestCache;
        _keyRepository = keyRepository;
        _steamTokenProvider = steamTokenProvider;
        _apiClient = apiClient;
        _archiveParser = archiveParser;
        _manifestRegistry = manifestRegistry;
        _instanceManager = instanceManager;
    }

    // Overload preserved for backward compatibility with DI registrations that pass executablePath
    public DepotDownloaderProvider(
        string executablePath,
        ILogger<DepotDownloaderProvider> logger,
        AppSettingsService? appSettings = null,
        IManifestCacheService? manifestCache = null,
        IDepotKeyRepository? keyRepository = null,
        ISteamActiveUserTokenProvider? steamTokenProvider = null,
        IDepotBoxApiClient? apiClient = null,
        IDepotBoxArchiveParser? archiveParser = null,
        IManifestRegistry? manifestRegistry = null,
        IInstanceManager? instanceManager = null) : this(logger, appSettings, manifestCache, keyRepository, steamTokenProvider, apiClient, archiveParser, manifestRegistry, instanceManager)
    {
    }


    /// <inheritdoc />
    public async Task DownloadAsync(GameInstance instance, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (instance is null) throw new ArgumentNullException(nameof(instance));
        if (string.IsNullOrWhiteSpace(instance.InstallPath))
            throw new InvalidOperationException("GameInstance InstallPath is not set.");

        if (instance.Depots.Count == 0)
            throw new InvalidOperationException("No depots selected for download.");

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeDownloads[instance.Id] = linkedCts;

        // Prepare install directory
        Directory.CreateDirectory(instance.InstallPath);

        // Prepare working directory and persistent instance manifests directory
        var workingDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BlueStar", "DepotWork", instance.Id.ToString());
        Directory.CreateDirectory(workingDir);

        var instanceManifestDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BlueStar", "instances", instance.Id.ToString(), "manifests");
        Directory.CreateDirectory(instanceManifestDir);

        // State file for resume support
        var stateFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BlueStar", "DepotWork", instance.Id.ToString(), "download_state.json");

        try
        {
            _logger.LogInformation("Starting download for {GameName} (AppId: {AppId}) with {DepotCount} depots",
                instance.Name, instance.AppId, instance.Depots.Count);

            // Step 1: Ensure manifests are extracted and valid
            await EnsureValidManifestsAsync(instance, instanceManifestDir, workingDir, linkedCts.Token).ConfigureAwait(false);

            // Step 2: Resolve depot keys (and self-heal missing DepotBox archives/manifests if instance was queued without them)
            var depotsWithKeys = new List<DepotInfo>();
            foreach (var depot in instance.Depots)
            {
                var key = depot.DepotKey;
                if (string.IsNullOrWhiteSpace(key) && _keyRepository != null)
                {
                    key = await _keyRepository.GetKeyAsync(depot.DepotId, linkedCts.Token).ConfigureAwait(false);
                }
                depotsWithKeys.Add(depot with { DepotKey = key });
            }

            bool needsArchiveRecovery = instance.AppId > 0 &&
                depotsWithKeys.Any(d =>
                    string.IsNullOrWhiteSpace(d.DepotKey) ||
                    FindValidManifestFile(workingDir, instanceManifestDir, d.DepotId, d.ManifestId, _manifestCache) == null);

            if (needsArchiveRecovery)
            {
                depotsWithKeys = await TryRecoverMissingManifestsAndKeysAsync(
                    instance, depotsWithKeys, instanceManifestDir, workingDir, progress, linkedCts.Token).ConfigureAwait(false);
            }

            var keyFilePath = Path.Combine(workingDir, "depotkeys.txt");
            await WriteDepotKeysFile(depotsWithKeys, keyFilePath, linkedCts.Token).ConfigureAwait(false);

            // Step 2b: every selected depot must have its current manifest locally before
            // downloading; acquire the missing ones through the manifest providers.
            if (_manifestRegistry != null && instance.AppId > 0)
            {
                var depotIndex = 0;
                foreach (var depot in depotsWithKeys)
                {
                    depotIndex++;
                    if (depot.ManifestId == 0) continue;
                    if (FindValidManifestFile(workingDir, instanceManifestDir, depot.DepotId, depot.ManifestId, _manifestCache) != null)
                        continue;
                    progress?.Report(new DownloadProgress
                    {
                        Phase = "Manifests",
                        Percentage = depotsWithKeys.Count > 0 ? (double)depotIndex / depotsWithKeys.Count * 100.0 : 0,
                        CurrentFile = $"Fetching manifest for depot {depot.DepotId} ({depotIndex}/{depotsWithKeys.Count})...",
                        CurrentDepotId = depot.DepotId,
                        CurrentDepotIndex = depotIndex - 1,
                        TotalDepots = depotsWithKeys.Count,
                    });
                    try
                    {
                        var acquired = await _manifestRegistry
                            .AcquireManifestAsync(depot.DepotId, depot.ManifestId, instance.AppId, ct: linkedCts.Token)
                            .ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(acquired) && File.Exists(acquired))
                        {
                            var dest = Path.Combine(instanceManifestDir, $"{depot.DepotId}_{depot.ManifestId}.manifest");
                            File.Copy(acquired, dest, overwrite: true);
                            File.Copy(acquired, Path.Combine(workingDir, Path.GetFileName(dest)), overwrite: true);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Could not acquire manifest {DepotId}_{ManifestId} for {Game}",
                            depot.DepotId, depot.ManifestId, instance.Name);
                    }
                }
            }

            // Step 3: Build the request with manifest file paths and EXACT sizes read from
            // the manifests, so the promised total never jumps mid-download.
            var depotItems = depotsWithKeys.Select(depot =>
            {
                var manifestFile = FindValidManifestFile(workingDir, instanceManifestDir, depot.DepotId, depot.ManifestId, _manifestCache);
                var sizes = ManifestSizeCalculator.TryCalculate(manifestFile, _logger);
                return new DepotDownloadItem
                {
                    DepotId = depot.DepotId,
                    ManifestId = depot.ManifestId,
                    SizeBytes = sizes?.InstalledBytes ?? depot.SizeBytes,
                    Name = depot.Name,
                    DepotKey = depot.DepotKey,
                    ManifestFilePath = manifestFile,
                };
            }).ToList();

            var exactTotal = depotItems.Sum(d => d.SizeBytes);
            if (exactTotal > 0)
            {
                progress?.Report(new DownloadProgress
                {
                    Phase = "Preparing",
                    Percentage = 0,
                    TotalBytes = exactTotal,
                    DownloadedBytes = 0,
                    CurrentFile = "Manifests ready; exact download size calculated.",
                    TotalDepots = depotItems.Count,
                });
            }


            // Surface the state of the depot inputs up front. A depot with neither a local
            // manifest nor a decryption key cannot produce any content, and used to fail silently
            // further down (the download "completed" in seconds having written nothing).
            var unusableDepots = depotItems
                .Where(d => string.IsNullOrWhiteSpace(d.ManifestFilePath) && string.IsNullOrWhiteSpace(d.DepotKey))
                .Select(d => d.DepotId)
                .ToList();

            if (unusableDepots.Count == depotItems.Count)
            {
                _logger.LogWarning(
                    "None of the {Count} depot(s) of {GameName} has a local manifest or a depot key; the download depends entirely on Steam handing out keys anonymously and will most likely fail.",
                    depotItems.Count, instance.Name);
            }
            else if (unusableDepots.Count > 0)
            {
                _logger.LogWarning("Depot(s) {Depots} of {GameName} have no manifest and no key available.",
                    string.Join(", ", unusableDepots), instance.Name);
            }

            var request = new DepotDownloadRequest
            {
                InstanceId = instance.Id,
                AppId = instance.AppId,
                InstallPath = instance.InstallPath,
                Depots = depotItems,
                MaxConnections = 8,
                DepotKeysFilePath = keyFilePath,
                WorkingDirectory = workingDir,
                StateFilePath = stateFilePath,
                CellId = _appSettings?.DownloadServerCellId ?? 0,
            };

            // Step 4: Map DownloadProgressInfo -> DownloadProgress for BlueStar UI with 100ms throttling
            long lastProgressReportTicks = 0;
            var mappedProgress = progress != null
                ? new Progress<DownloadProgressInfo>(info =>
                {
                    var now = Environment.TickCount64;
                    var isFinal = info.Phase == DownloadPhase.Completed || info.Percentage >= 100.0;
                    if (!isFinal && now - lastProgressReportTicks < 100)
                    {
                        return;
                    }
                    lastProgressReportTicks = now;

                    // Normalize against the exact manifest total: the engine shrinks its
                    // total as already-valid files are validated, which used to make the
                    // promised size jump around. Validated bytes count as done.
                    var normalizedTotal = exactTotal > 0 ? exactTotal : info.TotalBytes;
                    var validatedBytes = exactTotal > 0 && info.TotalBytes > 0 && info.TotalBytes < exactTotal
                        ? exactTotal - info.TotalBytes : 0;
                    var normalizedDownloaded = Math.Min(normalizedTotal,
                        Math.Max(info.DownloadedBytes, info.DownloadedBytes + validatedBytes));
                    var phase = info.Phase.ToString();
                    if (info.CurrentFile?.StartsWith("Preparing files", StringComparison.OrdinalIgnoreCase) == true
                        || info.CurrentFile?.StartsWith("Validating", StringComparison.OrdinalIgnoreCase) == true)
                        phase = "Validating";
                    else if (phase == "FetchingManifest")
                        phase = "Manifests";
                    else if (phase == "Initializing")
                        phase = "Preparing";

                    progress.Report(new DownloadProgress
                    {
                        TotalBytes = normalizedTotal,
                        DownloadedBytes = normalizedDownloaded,
                        Percentage = normalizedTotal > 0
                            ? Math.Clamp((double)normalizedDownloaded / normalizedTotal * 100.0, 0, 100)
                            : info.Percentage,
                        Speed = info.DownloadBytesPerSec,
                        WriteBytesPerSec = info.WriteBytesPerSec,
                        EstimatedTimeRemaining = info.EstimatedTimeRemaining,
                        CurrentFile = info.CurrentFile,
                        ActiveConnections = info.ActiveConnections,
                        TotalChunks = info.TotalChunks,
                        CompletedChunks = info.CompletedChunks,
                        Phase = phase,
                        CurrentDepotId = info.DepotId,
                        CurrentDepotIndex = info.CurrentDepotIndex,
                        TotalDepots = info.TotalDepots,
                    });
                })
                : null;

            await ExecuteWithActiveSteamFallbackAsync(instance, request, mappedProgress, progress, linkedCts.Token)
                .ConfigureAwait(false);

            progress?.Report(new DownloadProgress
            {
                TotalBytes = exactTotal > 0 ? exactTotal : instance.Depots.Sum(d => d.SizeBytes),
                DownloadedBytes = exactTotal > 0 ? exactTotal : instance.Depots.Sum(d => d.SizeBytes),
                Speed = 0,
                Percentage = 100.0,
                CurrentFile = "Download completed",
                Phase = "Completed",
            });

            _logger.LogInformation("Completed download for {GameName}", instance.Name);

            // Step 5: Prune .DepotDownloader staging safely while keeping workingDir intact for
            // DownloadQueueManager.CommitStagedManifests (DownloadQueueManager cleans workingDir afterward).
            if (_appSettings is null || _appSettings.DeleteDepotsAfterInstall)
            {
                PruneDepotStagingDirectory(instance);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Download canceled for instance {InstanceId}", instance.Id);
            progress?.Report(new DownloadProgress
            {
                CurrentFile = "Download canceled",
                Phase = "Paused",
            });
            throw;
        }
        finally
        {
            _activeDownloads.TryRemove(instance.Id, out _);
        }
    }

    internal static bool IsSteamAuthOrAccessFailure(Exception ex)
    {
        for (Exception? cur = ex; cur != null; cur = cur.InnerException)
        {
            var msg = cur.Message;
            if (string.IsNullOrWhiteSpace(msg)) continue;
            if (msg.Contains("anonymous Steam session", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Steam refused to issue a manifest request code", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("AccessDenied", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("no valid decryption key", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("missing or expired depot key", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("No depot could be prepared", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("HTTP 403", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private async Task ExecuteWithActiveSteamFallbackAsync(
        GameInstance instance,
        DepotDownloadRequest request,
        IProgress<DownloadProgressInfo>? mappedProgress,
        IProgress<DownloadProgress>? uiProgress,
        CancellationToken ct)
    {
        var engineLogger = _logger as ILogger<DepotDownloadEngine>
            ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<DepotDownloadEngine>.Instance;

        try
        {
            using var engine = new DepotDownloadEngine(engineLogger);
            await engine.DownloadAsync(request, mappedProgress, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && IsSteamAuthOrAccessFailure(ex))
        {
            var token = _steamTokenProvider != null
                ? await _steamTokenProvider.TryGetActiveUserTokenAsync(ct).ConfigureAwait(false)
                : null;

            if (token == null || string.IsNullOrWhiteSpace(token.AccessToken) ||
                _rejectedSessionTokens.ContainsKey(token.AccessToken))
            {
                throw;
            }

            _logger.LogInformation(
                "Anonymous Steam download failed for {GameName} (AppId: {AppId}); retrying as active logged-in Steam user",
                instance.Name, instance.AppId);

            uiProgress?.Report(new DownloadProgress
            {
                TotalBytes = instance.Depots.Sum(d => d.SizeBytes),
                DownloadedBytes = 0,
                Percentage = 0,
                CurrentFile = "Retrying as active Steam user...",
                Phase = "Initializing"
            });

            var fallbackRequest = new DepotDownloadRequest
            {
                InstanceId = request.InstanceId,
                AppId = request.AppId,
                InstallPath = request.InstallPath,
                Depots = request.Depots,
                MaxConnections = request.MaxConnections,
                DepotKeysFilePath = request.DepotKeysFilePath,
                WorkingDirectory = request.WorkingDirectory,
                StateFilePath = request.StateFilePath,
                ValidateExisting = request.ValidateExisting,
                CellId = request.CellId,
                SteamUsername = token.AccountName,
                SteamAccessToken = token.AccessToken,
            };

            try
            {
                using var fallbackEngine = new DepotDownloadEngine(engineLogger);
                await fallbackEngine.DownloadAsync(fallbackRequest, mappedProgress, ct).ConfigureAwait(false);
            }
            catch (Exception fallbackEx) when (fallbackEx is not OperationCanceledException)
            {
                if (fallbackEx.Message.Contains("Failed to establish authenticated Steam3 session", StringComparison.OrdinalIgnoreCase))
                {
                    _rejectedSessionTokens.TryAdd(token.AccessToken, 1);
                }

                _logger.LogWarning(
                    fallbackEx,
                    "Active Steam user fallback could not fulfill download for {GameName} (AppId: {AppId}); surfacing original error.",
                    instance.Name, instance.AppId);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
            }
            finally
            {
                // Always release the ephemeral user Steam3 session so subsequent anonymous downloads start clean.
                ContentDownloader.ShutdownSteam3();
            }
        }
    }

    private async Task<List<DepotInfo>> TryRecoverMissingManifestsAndKeysAsync(
        GameInstance instance,
        List<DepotInfo> currentDepots,
        string instanceManifestDir,
        string workingDir,
        IProgress<DownloadProgress>? uiProgress,
        CancellationToken ct)
    {
        var updated = new List<DepotInfo>(currentDepots);

        uiProgress?.Report(new DownloadProgress
        {
            TotalBytes = updated.Sum(d => d.SizeBytes),
            DownloadedBytes = 0,
            Percentage = 0,
            CurrentFile = "Resolving depot manifests and keys...",
            Phase = "Initializing"
        });

        // 1. Query ManifestRegistry first (ManifestHub Priority 400 + LocalCache + DepotBox + Hubcap):
        //    DiscoverManifestsAsync populates _keyRepository from JSON/Lua and returns available manifest GIDs.
        if (_manifestRegistry != null && instance.AppId > 0)
        {
            try
            {
                var discovered = await _manifestRegistry.DiscoverManifestsAsync(instance.AppId, ct).ConfigureAwait(false);
                var discoveredByDepot = discovered
                    .Where(a => a.ManifestId > 0)
                    .GroupBy(a => a.DepotId)
                    .ToDictionary(g => g.Key, g => g.ToList());

                for (int i = 0; i < updated.Count; i++)
                {
                    var cur = updated[i];
                    var key = cur.DepotKey;
                    if (string.IsNullOrWhiteSpace(key) && _keyRepository != null)
                    {
                        key = await _keyRepository.GetKeyAsync(cur.DepotId, ct).ConfigureAwait(false);
                    }

                    var manifestId = cur.ManifestId;
                    var sizeBytes = cur.SizeBytes;
                    var hasLocal = manifestId > 0 &&
                        FindValidManifestFile(workingDir, instanceManifestDir, cur.DepotId, manifestId, _manifestCache) != null;

                    if (!hasLocal)
                    {
                        // Try acquiring the requested manifestId first if > 0
                        string? acquired = null;
                        if (manifestId > 0)
                        {
                            try
                            {
                                acquired = await _manifestRegistry.AcquireManifestAsync(cur.DepotId, manifestId, instance.AppId, ct: ct).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                _logger.LogDebug(ex, "Could not acquire exact manifest {DepotId}_{ManifestId}", cur.DepotId, manifestId);
                            }
                        }

                        // Fallback to a discovered manifest artifact for this depot when exact GID wasn't cached
                        if ((string.IsNullOrWhiteSpace(acquired) || !File.Exists(acquired)) &&
                            discoveredByDepot.TryGetValue(cur.DepotId, out var candidates))
                        {
                            foreach (var cand in candidates)
                            {
                                try
                                {
                                    acquired = await _manifestRegistry.AcquireManifestAsync(cur.DepotId, cand.ManifestId, instance.AppId, ct: ct).ConfigureAwait(false);
                                    if (!string.IsNullOrWhiteSpace(acquired) && File.Exists(acquired))
                                    {
                                        manifestId = cand.ManifestId;
                                        if (sizeBytes <= 0 && cand.SizeBytes > 0)
                                            sizeBytes = cand.SizeBytes;
                                        break;
                                    }
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException)
                                {
                                    _logger.LogDebug(ex, "Could not acquire candidate manifest {DepotId}_{ManifestId}", cur.DepotId, cand.ManifestId);
                                }
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(acquired) && File.Exists(acquired) && manifestId > 0)
                        {
                            var exactName = $"{cur.DepotId}_{manifestId}.manifest";
                            File.Copy(acquired, Path.Combine(workingDir, exactName), overwrite: true);
                            File.Copy(acquired, Path.Combine(instanceManifestDir, exactName), overwrite: true);
                        }
                    }

                    if (string.IsNullOrWhiteSpace(key) && _keyRepository != null)
                    {
                        key = await _keyRepository.GetKeyAsync(cur.DepotId, ct).ConfigureAwait(false);
                    }

                    updated[i] = cur with
                    {
                        DepotKey = key,
                        ManifestId = manifestId,
                        SizeBytes = sizeBytes,
                    };
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "ManifestRegistry recovery failed for AppId {AppId}", instance.AppId);
            }
        }

        // 2. If any depot STILL lacks a key or manifest, attempt fetching the DepotBox / Hubcap archive for this AppId.
        bool stillMissing = updated.Any(d =>
            string.IsNullOrWhiteSpace(d.DepotKey) ||
            d.ManifestId == 0 ||
            FindValidManifestFile(workingDir, instanceManifestDir, d.DepotId, d.ManifestId, _manifestCache) == null);

        if (stillMissing && _apiClient != null && _archiveParser != null && instance.AppId > 0)
        {
            try
            {
                var archivesDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "BlueStar", "archives");
                Directory.CreateDirectory(archivesDir);

                var archivePath = await _apiClient.DownloadArchiveAsync(instance.AppId, archivesDir, null, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(archivePath) && File.Exists(archivePath))
                {
                    var archive = await _archiveParser.ParseAsync(archivePath, ct).ConfigureAwait(false);
                    await ExtractManifestsFromZip(archivePath, instanceManifestDir, ct).ConfigureAwait(false);
                    await ExtractManifestsFromZip(archivePath, workingDir, ct).ConfigureAwait(false);

                    if (_manifestCache != null && Directory.Exists(workingDir))
                    {
                        foreach (var mf in Directory.GetFiles(workingDir, "*.manifest"))
                        {
                            var stem = Path.GetFileNameWithoutExtension(mf).Split('_');
                            if (stem.Length >= 2 && uint.TryParse(stem[0], out var mDepot) && ulong.TryParse(stem[1], out var mGid))
                            {
                                try { await _manifestCache.StoreManifestFileAsync(mDepot, mGid, mf, ct).ConfigureAwait(false); } catch { }
                            }
                        }
                    }

                    var keysById = new Dictionary<uint, string>();
                    var manifestsByDepot = new Dictionary<uint, (ulong ManifestId, long SizeBytes)>();
                    foreach (var g in archive.Games)
                    {
                        if (!string.IsNullOrWhiteSpace(g.DepotKey))
                        {
                            keysById[g.AppId] = g.DepotKey;
                            if (_keyRepository != null)
                            {
                                await _keyRepository.RegisterKeyAsync(g.AppId, g.DepotKey, "DepotBoxArchive", ct).ConfigureAwait(false);
                            }
                        }

                        foreach (var d in g.Depots)
                        {
                            if (!string.IsNullOrWhiteSpace(g.DepotKey))
                            {
                                keysById[d.DepotId] = g.DepotKey;
                                if (_keyRepository != null)
                                {
                                    await _keyRepository.RegisterKeyAsync(d.DepotId, g.DepotKey, "DepotBoxArchive", ct).ConfigureAwait(false);
                                }
                            }
                            if (d.ManifestId > 0)
                            {
                                manifestsByDepot[d.DepotId] = (d.ManifestId, d.SizeBytes);
                            }
                        }
                    }

                    for (int i = 0; i < updated.Count; i++)
                    {
                        var cur = updated[i];
                        var key = !string.IsNullOrWhiteSpace(cur.DepotKey)
                            ? cur.DepotKey
                            : (keysById.TryGetValue(cur.DepotId, out var foundKey) ? foundKey : null);
                        if (string.IsNullOrWhiteSpace(key) && _keyRepository != null)
                        {
                            key = await _keyRepository.GetKeyAsync(cur.DepotId, ct).ConfigureAwait(false);
                        }

                        var manifestId = cur.ManifestId;
                        var sizeBytes = cur.SizeBytes;
                        var hasExactLocal = manifestId > 0 && FindValidManifestFile(workingDir, instanceManifestDir, cur.DepotId, manifestId, _manifestCache) != null;
                        if (!hasExactLocal && manifestsByDepot.TryGetValue(cur.DepotId, out var archiveManifest))
                        {
                            if (FindValidManifestFile(workingDir, instanceManifestDir, cur.DepotId, archiveManifest.ManifestId, _manifestCache) != null)
                            {
                                manifestId = archiveManifest.ManifestId;
                                if (sizeBytes <= 0 && archiveManifest.SizeBytes > 0)
                                    sizeBytes = archiveManifest.SizeBytes;
                            }
                        }

                        updated[i] = cur with
                        {
                            DepotKey = key,
                            ManifestId = manifestId,
                            SizeBytes = sizeBytes,
                        };
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Automatic DepotBox archive recovery did not succeed for AppId {AppId}", instance.AppId);
            }
        }

        // Persist recovered keys/manifestIds onto stored GameInstance so future launches/updates already have them
        if (_instanceManager != null)
        {
            try
            {
                var stored = await _instanceManager.GetByIdAsync(instance.Id, ct).ConfigureAwait(false);
                if (stored != null)
                {
                    var byId = updated.ToDictionary(x => x.DepotId);
                    var mergedDepots = stored.Depots
                        .Select(sd => byId.TryGetValue(sd.DepotId, out var upd)
                            ? sd with
                            {
                                DepotKey = !string.IsNullOrWhiteSpace(upd.DepotKey) ? upd.DepotKey : sd.DepotKey,
                                ManifestId = upd.ManifestId > 0 ? upd.ManifestId : sd.ManifestId,
                                SizeBytes = upd.SizeBytes > 0 ? upd.SizeBytes : sd.SizeBytes,
                            }
                            : sd)
                        .ToList()
                        .AsReadOnly();
                    await _instanceManager.UpdateAsync(stored with { Depots = mergedDepots }, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Could not persist recovered depot metadata on instance {InstanceId}", instance.Id);
            }
        }

        return updated;
    }

    /// <summary>
    /// Ensures manifest files are valid and extracts them from source ZIP if missing or corrupted.
    /// </summary>
    private async Task EnsureValidManifestsAsync(GameInstance instance, string instanceManifestDir, string workingDir, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(instance.SourceArchivePath) && File.Exists(instance.SourceArchivePath))
        {
            await ExtractManifestsFromZip(instance.SourceArchivePath, instanceManifestDir, ct).ConfigureAwait(false);
            await ExtractManifestsFromZip(instance.SourceArchivePath, workingDir, ct).ConfigureAwait(false);
        }
        else
        {
            if (Directory.Exists(instanceManifestDir))
            {
                foreach (var mFile in Directory.GetFiles(instanceManifestDir, "*.manifest"))
                {
                    if (new FileInfo(mFile).Length > 32)
                    {
                        var dest = Path.Combine(workingDir, Path.GetFileName(mFile));
                        if (!File.Exists(dest) || new FileInfo(dest).Length <= 32)
                        {
                            File.Copy(mFile, dest, overwrite: true);
                        }
                    }
                }
            }
        }
    }

    private void PruneDepotStagingDirectory(GameInstance instance)
    {
        try
        {
            var stagingDir = Path.Combine(instance.InstallPath, ".DepotDownloader");
            if (Directory.Exists(stagingDir))
            {
                long keptBytes = 0;
                int removed = 0;

                foreach (var file in Directory.EnumerateFiles(stagingDir, "*", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileName(file);
                    bool isState =
                        name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith(".sha", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("depot.config", StringComparison.OrdinalIgnoreCase);

                    if (isState)
                    {
                        try { keptBytes += new FileInfo(file).Length; } catch { }
                        continue;
                    }

                    try
                    {
                        File.Delete(file);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Could not remove staging file {File}", file);
                    }
                }

                // Drop directories that ended up empty after the prune.
                foreach (var dir in Directory.EnumerateDirectories(stagingDir, "*", SearchOption.AllDirectories)
                                             .OrderByDescending(d => d.Length))
                {
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(dir).Any())
                            Directory.Delete(dir);
                    }
                    catch { }
                }

                // If nothing was kept (no manifest/sha state files), drop the staging directory itself.
                if (!Directory.EnumerateFileSystemEntries(stagingDir).Any())
                {
                    try { Directory.Delete(stagingDir); } catch { }
                }

                _logger.LogInformation(
                    "Pruned .DepotDownloader staging directory: removed {Removed} file(s), kept {KeptKb} KB of manifest state for differential updates.",
                    removed, keptBytes / 1024);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to prune .DepotDownloader staging directory in {InstallPath}", instance.InstallPath);
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(instance.SourceArchivePath) && File.Exists(instance.SourceArchivePath))
            {
                File.Delete(instance.SourceArchivePath);
                _logger.LogInformation("Deleted source depot archive: {Path}", instance.SourceArchivePath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete source archive {Path}", instance.SourceArchivePath);
        }
    }

    private void CleanUpDownloadedDepots(GameInstance instance, string workingDir)
    {
        try
        {
            if (Directory.Exists(workingDir))
            {
                Directory.Delete(workingDir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to delete working directory {Dir}", workingDir);
        }

        try
        {
            var stagingDir = Path.Combine(instance.InstallPath, ".DepotDownloader");
            if (Directory.Exists(stagingDir))
            {
                Directory.Delete(stagingDir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to delete .DepotDownloader staging directory in {Path}", instance.InstallPath);
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(instance.SourceArchivePath) && File.Exists(instance.SourceArchivePath))
            {
                File.Delete(instance.SourceArchivePath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to delete source archive {Path}", instance.SourceArchivePath);
        }
    }

    /// <inheritdoc />
    public async Task<bool> ValidateAsync(GameInstance instance, CancellationToken ct)
    {
        if (instance is null) throw new ArgumentNullException(nameof(instance));
        if (!Directory.Exists(instance.InstallPath))
            return false;

        _logger.LogInformation("Validating installation files for {GameName} in {Path}", instance.Name, instance.InstallPath);

        var workingDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BlueStar", "DepotWork", instance.Id.ToString());
        Directory.CreateDirectory(workingDir);

        var instanceManifestDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BlueStar", "instances", instance.Id.ToString(), "manifests");

        var keyFilePath = Path.Combine(workingDir, "depotkeys.txt");
        await WriteDepotKeysFile(instance.Depots, keyFilePath, ct).ConfigureAwait(false);

        var depotItems = instance.Depots.Select(depot =>
        {
            var manifestFile = FindValidManifestFile(workingDir, instanceManifestDir, depot.DepotId, depot.ManifestId);
            return new DepotDownloadItem
            {
                DepotId = depot.DepotId,
                ManifestId = depot.ManifestId,
                SizeBytes = depot.SizeBytes,
                DepotKey = depot.DepotKey,
                ManifestFilePath = manifestFile,
            };
        }).ToList();

        var request = new DepotDownloadRequest
        {
            InstanceId = instance.Id,
            AppId = instance.AppId,
            InstallPath = instance.InstallPath,
            Depots = depotItems,
            DepotKeysFilePath = keyFilePath,
            WorkingDirectory = workingDir,
            ValidateExisting = true,
            CellId = _appSettings?.DownloadServerCellId ?? 0,
        };

        using var engine = new DepotDownloadEngine(
            _logger as ILogger<DepotDownloadEngine>
            ?? LoggerFactory.Create(b => { }).CreateLogger<DepotDownloadEngine>());

        return await engine.ValidateAsync(request, null, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task CancelAsync(Guid instanceId)
    {
        if (_activeDownloads.TryGetValue(instanceId, out var cts))
        {
            _logger.LogInformation("Canceling active download for instance {InstanceId}", instanceId);
            cts.Cancel();
        }
        return Task.CompletedTask;
    }

    /// <summary>Extracts .manifest files from the source ZIP into the target directory.</summary>
    private async Task ExtractManifestsFromZip(string zipPath, string targetDir, CancellationToken ct)
    {
        _logger.LogInformation("Extracting manifests from {Zip} to {Dir}", zipPath, targetDir);
        using var zipStream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!entry.Name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)) continue;

            var dest = Path.Combine(targetDir, entry.Name);
            using var entryStream = entry.Open();
            using var fileStream = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
            await entryStream.CopyToAsync(fileStream, ct).ConfigureAwait(false);
            _logger.LogDebug("Extracted manifest: {Name}", entry.Name);
        }
    }

    /// <summary>Writes depot keys to a file in "depotId;hexKey" format per line.</summary>
    private static async Task WriteDepotKeysFile(IReadOnlyList<DepotInfo> depots, string keyFilePath, CancellationToken ct)
    {
        var lines = depots
            .Where(d => !string.IsNullOrWhiteSpace(d.DepotKey))
            .Select(d => $"{d.DepotId};{d.DepotKey}")
            .Distinct();

        await File.WriteAllLinesAsync(keyFilePath, lines, ct).ConfigureAwait(false);
    }

    /// <summary>Finds a valid non-empty manifest file in the working directory, persistent instance storage, or global manifest cache.</summary>
    private static string? FindValidManifestFile(string workingDir, string instanceManifestDir, uint depotId, ulong manifestId, IManifestCacheService? manifestCache = null)
    {
        var exactName = $"{depotId}_{manifestId}.manifest";

        // 1. Check working directory (exact manifest ID only)
        if (Directory.Exists(workingDir))
        {
            var exactPath = Path.Combine(workingDir, exactName);
            if (File.Exists(exactPath) && new FileInfo(exactPath).Length > 32) return exactPath;
        }

        // 2. Check persistent instance manifests directory (exact manifest ID only)
        if (Directory.Exists(instanceManifestDir))
        {
            var persistentExact = Path.Combine(instanceManifestDir, exactName);
            if (File.Exists(persistentExact) && new FileInfo(persistentExact).Length > 32)
            {
                var copyDest = Path.Combine(workingDir, exactName);
                File.Copy(persistentExact, copyDest, overwrite: true);
                return copyDest;
            }
        }

        // 3. Check persistent global manifest cache
        if (manifestCache != null && manifestCache.HasManifest(depotId, manifestId))
        {
            var cached = manifestCache.GetManifestPath(depotId, manifestId);
            if (!string.IsNullOrWhiteSpace(cached) && File.Exists(cached))
            {
                var copyDest = Path.Combine(workingDir, exactName);
                File.Copy(cached, copyDest, overwrite: true);
                return copyDest;
            }
        }

        return null;
    }
}

