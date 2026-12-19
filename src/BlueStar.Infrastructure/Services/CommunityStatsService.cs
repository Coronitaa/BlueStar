using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Production implementation of ICommunityStatsService.
/// Communicates with BlueStar Cloudflare Workers for real instance analytics and webhooks,
/// and Steam Store API for Steam ranking lists.
/// </summary>
public class CommunityStatsService : ICommunityStatsService
{
    private readonly HttpClient _httpClient;
    private readonly ICacheService _cacheService;
    private readonly AppSettingsService _settingsService;
    private readonly ILogger<CommunityStatsService> _logger;
    private readonly ILocalCatalogRepository? _localCatalog;

    private readonly ConcurrentDictionary<uint, DateTimeOffset> _reportedInstances = new();
    private readonly ConcurrentDictionary<int, DateTimeOffset> _reportedPlaytime = new();
    private readonly ConcurrentDictionary<int, byte> _inFlightPlaytimeReports = new();
    private readonly ConcurrentDictionary<uint, bool> _permanentRecommendedApps = new();
    private readonly ConcurrentDictionary<uint, bool> _reportedAddedAppIds = new();
    private readonly ConcurrentDictionary<uint, string> _pendingInstanceReports = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _depotBoxFeedLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _depotBoxNegativeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _recommendedStorePath;
    private readonly string _reportedAddedStorePath;
    private readonly string _reportedPlaytimeStorePath;
    private readonly string _weeklyStatsSnapshotPath;
    private readonly WorkerCircuitBreaker _circuitBreaker;
    private readonly TimeSpan _instanceReportDebounce;
    private readonly object _recommendedSaveLock = new();
    private readonly object _snapshotCacheLock = new();
    private readonly object _flushScheduleLock = new();
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly SemaphoreSlim _syncInstancesLock = new(1, 1);
    private CommunityStatsSnapshot? _cachedSnapshot;
    private DateTime _cachedSnapshotLastWriteUtc = DateTime.MinValue;
    private Timer? _flushTimer;

    private const string CircuitScope = "community";
    private const int MaxSyncBatchSize = 50;
    private static readonly TimeSpan PlaytimeReportCooldown = TimeSpan.FromHours(24);
    private static readonly TimeSpan SyncInstancesInterval = TimeSpan.FromHours(72);
    private static readonly TimeSpan DepotBoxNegativeCacheTtl = TimeSpan.FromMinutes(30);

    /// <summary>Community download count at or above which an app permanently earns Recommended.</summary>
    public const long RecommendedDownloadThreshold = 25;

    /// <summary>Minimum downloads required for a game to appear in Trending / Most Added carousels.</summary>
    public const long MinCarouselDownloads = 10;

    /// <summary>Fallback rank cutoff when live stats omits an explicit download count field.</summary>
    public const int FallbackTopRankThreshold = 10;

    // Circuit breaker state for Cloudflare Workers KV quota preservation & graceful backoff
    private static DateTimeOffset? _circuitOpenUntil;
    private static readonly object _circuitLock = new();

    private readonly string _workerBaseUrl;

    public CommunityStatsService(
        HttpClient httpClient,
        ICacheService cacheService,
        AppSettingsService settingsService,
        ILogger<CommunityStatsService> logger,
        ILocalCatalogRepository? localCatalog = null,
        string? recommendedStorePath = null,
        TimeSpan? instanceReportDebounce = null)
    {
        _httpClient = httpClient;
        _cacheService = cacheService;
        _settingsService = settingsService;
        _logger = logger;
        _localCatalog = localCatalog;
        _instanceReportDebounce = instanceReportDebounce ?? TimeSpan.FromSeconds(8);
        _workerBaseUrl = (Environment.GetEnvironmentVariable("BLUESTAR_COMMUNITY_STATS_URL")
            ?? BundledSecrets.Load()?.CommunityStatsUrl
            ?? string.Empty).Trim().TrimEnd('/');
        _recommendedStorePath = !string.IsNullOrWhiteSpace(recommendedStorePath)
            ? recommendedStorePath
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "BlueStar",
                "community_recommended.json");
        var baseDir = Path.GetDirectoryName(_recommendedStorePath)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar");
        _reportedAddedStorePath = Path.Combine(baseDir, "reported_added_apps.json");
        _reportedPlaytimeStorePath = Path.Combine(baseDir, "reported_playtime.json");
        _weeklyStatsSnapshotPath = Path.Combine(baseDir, "community_stats.json");
        _circuitBreaker = new WorkerCircuitBreaker(Path.Combine(baseDir, "worker_circuit_state.json"));
        LoadPermanentRecommended();
        LoadReportedAddedApps();
        LoadReportedPlaytime();
    }

    private CommunityStatsSnapshot? TryLoadCachedSnapshot()
    {
        try
        {
            if (!File.Exists(_weeklyStatsSnapshotPath)) return null;
            var writeUtc = File.GetLastWriteTimeUtc(_weeklyStatsSnapshotPath);

            lock (_snapshotCacheLock)
            {
                if (_cachedSnapshot != null && _cachedSnapshotLastWriteUtc == writeUtc)
                    return _cachedSnapshot;
            }

            var json = File.ReadAllText(_weeklyStatsSnapshotPath);
            var snapshot = JsonSerializer.Deserialize<CommunityStatsSnapshot>(json);
            if (snapshot == null) return null;

            lock (_snapshotCacheLock)
            {
                _cachedSnapshot = snapshot;
                _cachedSnapshotLastWriteUtc = writeUtc;
            }
            return snapshot;
        }
        catch
        {
            return null;
        }
    }

    private bool HasFreshSnapshotFile()
    {
        try
        {
            return File.Exists(_weeklyStatsSnapshotPath) && new FileInfo(_weeklyStatsSnapshotPath).Length > 20;
        }
        catch
        {
            return false;
        }
    }

    private async Task<IReadOnlyList<SearchResult>?> TryReadWeeklyStatsListAsync(
        Func<CommunityStatsSnapshot, List<CommunityStatSnapshotItem>?> selector,
        CancellationToken ct)
    {
        try
        {
            var snapshot = TryLoadCachedSnapshot();
            var items = snapshot != null ? selector(snapshot) : null;
            if (items == null || items.Count == 0) return null;

            var list = new List<SearchResult>(items.Count);
            bool addedRecommended = false;
            for (int idx = 0; idx < items.Count && list.Count < 30; idx++)
            {
                var entry = items[idx];
                if (entry.AppId == 0) continue;
                if (entry.DownloadCount is > 0 and < MinCarouselDownloads) continue;
                var name = await ResolveCanonicalGameNameAsync(entry.AppId, entry.Name ?? $"App {entry.AppId}", ct).ConfigureAwait(false);
                var result = new SearchResult
                {
                    AppId = entry.AppId,
                    Name = name,
                    HeaderImageUrl = $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{entry.AppId}/header.jpg"
                };

                if ((entry.DownloadCount.HasValue && entry.DownloadCount.Value >= RecommendedDownloadThreshold)
                    || (!entry.DownloadCount.HasValue && idx < FallbackTopRankThreshold))
                {
                    if (_permanentRecommendedApps.TryAdd(result.AppId, true))
                        addedRecommended = true;
                    result.IsCommunityRecommended = true;
                }
                else if (IsCommunityRecommended(result.AppId))
                {
                    result.IsCommunityRecommended = true;
                }
                list.Add(result);
            }
            if (addedRecommended) SavePermanentRecommended();
            return Deduplicate(list);
        }
        catch
        {
            return null;
        }
    }

    public bool IsCommunityRecommended(uint appId)
        => appId > 0 && _permanentRecommendedApps.ContainsKey(appId);

    public void RecordCommunityDownloadCount(uint appId, long downloadCount)
    {
        if (appId == 0 || downloadCount < RecommendedDownloadThreshold) return;
        PromotePermanentRecommended(appId);
    }

    public async Task RefreshCommunityRecommendationsAsync(CancellationToken ct = default)
    {
        await GetMostPlayedBlueStarAsync(ct).ConfigureAwait(false);
    }

    private void PromotePermanentRecommended(uint appId)
    {
        if (appId == 0) return;
        if (_permanentRecommendedApps.TryAdd(appId, true))
        {
            SavePermanentRecommended();
        }
    }

    private void LoadPermanentRecommended()
    {
        try
        {
            if (!File.Exists(_recommendedStorePath)) return;
            var json = File.ReadAllText(_recommendedStorePath);
            var ids = JsonSerializer.Deserialize<List<uint>>(json);
            if (ids != null)
            {
                foreach (var id in ids.Where(id => id > 0))
                {
                    _permanentRecommendedApps[id] = true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load permanent community recommended list");
        }
    }

    private void SavePermanentRecommended()
    {
        try
        {
            lock (_recommendedSaveLock)
            {
                var dir = Path.GetDirectoryName(_recommendedStorePath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                var ids = _permanentRecommendedApps.Keys.OrderBy(id => id).ToList();
                var json = JsonSerializer.Serialize(ids);
                var tmp = _recommendedStorePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _recommendedStorePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not save permanent community recommended list");
        }
    }

    private void LoadReportedAddedApps()
    {
        try
        {
            if (!File.Exists(_reportedAddedStorePath)) return;
            var json = File.ReadAllText(_reportedAddedStorePath);
            var ids = JsonSerializer.Deserialize<List<uint>>(json);
            if (ids != null)
            {
                foreach (var id in ids.Where(id => id > 0))
                {
                    _reportedAddedAppIds[id] = true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load reported added apps list");
        }
    }

    private void SaveReportedAddedApps()
    {
        try
        {
            lock (_recommendedSaveLock)
            {
                var dir = Path.GetDirectoryName(_reportedAddedStorePath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                var ids = _reportedAddedAppIds.Keys.OrderBy(id => id).ToList();
                var json = JsonSerializer.Serialize(ids);
                var tmp = _reportedAddedStorePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _reportedAddedStorePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not save reported added apps list");
        }
    }

    private void LoadReportedPlaytime()
    {
        try
        {
            if (!File.Exists(_reportedPlaytimeStorePath)) return;
            var json = File.ReadAllText(_reportedPlaytimeStorePath);
            var map = JsonSerializer.Deserialize<Dictionary<int, DateTimeOffset>>(json);
            if (map == null) return;
            var cutoff = DateTimeOffset.UtcNow - PlaytimeReportCooldown;
            foreach (var kvp in map)
            {
                if (kvp.Key > 0 && kvp.Value > cutoff)
                {
                    _reportedPlaytime[kvp.Key] = kvp.Value;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load reported playtime map");
        }
    }

    private void SaveReportedPlaytime()
    {
        try
        {
            lock (_recommendedSaveLock)
            {
                var dir = Path.GetDirectoryName(_reportedPlaytimeStorePath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                var cutoff = DateTimeOffset.UtcNow - PlaytimeReportCooldown;
                var pruned = _reportedPlaytime
                    .Where(kvp => kvp.Key > 0 && kvp.Value > cutoff)
                    .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
                var json = JsonSerializer.Serialize(pruned);
                var tmp = _reportedPlaytimeStorePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _reportedPlaytimeStorePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not save reported playtime map");
        }
    }

    private bool IsEffectiveCircuitOpen() => IsCircuitOpen() || _circuitBreaker.IsOpen(CircuitScope);

    public static bool IsCircuitOpen()
    {
        lock (_circuitLock)
        {
            if (!_circuitOpenUntil.HasValue) return false;
            if (DateTimeOffset.UtcNow >= _circuitOpenUntil.Value)
            {
                _circuitOpenUntil = null;
                return false;
            }
            return true;
        }
    }

    public static void TripCircuit(TimeSpan duration, string reason)
    {
        lock (_circuitLock)
        {
            var candidate = DateTimeOffset.UtcNow.Add(duration);
            if (!_circuitOpenUntil.HasValue || candidate > _circuitOpenUntil.Value)
            {
                _circuitOpenUntil = candidate;
            }
        }
    }

    public static void ResetCircuit()
    {
        lock (_circuitLock)
        {
            _circuitOpenUntil = null;
        }
    }

    private void TripBothCircuits(TimeSpan duration, string reason)
    {
        TripCircuit(duration, reason);
        _circuitBreaker.Trip(CircuitScope, duration, reason);
    }

    private void TripBothCircuitsForQuota(HttpResponseMessage? response, string? bodySnippet)
    {
        _circuitBreaker.TripForQuotaExhaustion(CircuitScope, response, bodySnippet);
        var openUntil = _circuitBreaker.GetOpenUntil(CircuitScope);
        var duration = openUntil.HasValue ? openUntil.Value - DateTimeOffset.UtcNow : TimeSpan.FromHours(1);
        if (duration < TimeSpan.FromMinutes(5)) duration = TimeSpan.FromMinutes(5);
        TripCircuit(duration, "Cloudflare KV quota exhausted");
    }

    private async Task<string> ResolveCanonicalGameNameAsync(uint appId, string candidateName, CancellationToken ct = default)
    {
        if (appId > 0 && _localCatalog != null)
        {
            try
            {
                var app = await _localCatalog.GetByAppIdAsync(appId, ct).ConfigureAwait(false);
                if (app != null && !string.IsNullOrWhiteSpace(app.Name))
                {
                    return app.Name.Trim();
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to resolve canonical game name from local catalog for AppId {AppId}", appId);
            }
        }

        return GameNameSanitizer.Sanitize(candidateName, appId);
    }

    private string GetWorkerBaseUrl() => _workerBaseUrl;

    /// <summary>
    /// How long one call to the community worker may take.
    /// </summary>
    /// <remarks>
    /// The old three seconds was spent before the first byte every time the app opened: a DNS
    /// lookup and a cold TLS handshake to a host nothing had touched yet, while twenty other
    /// requests raced for the same startup. The worker answers a warm connection in about a
    /// third of a second, so a budget that small only ever fired on the handshake — and the
    /// stack it logged made a routine timeout read like a crash.
    /// </remarks>
    private static readonly TimeSpan WorkerTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Calls the community worker a single time with a bounded timeout (no retry amplification).
    /// Automatically trips both the in-memory and disk-persisted circuit breakers on 429 quota exhaustion,
    /// quota error payloads, 5xx errors, or timeout.
    /// </summary>
    private async Task<HttpResponseMessage?> CallWorkerHttpAsync(
        string what, Func<CancellationToken, Task<HttpResponseMessage>> call, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_workerBaseUrl))
        {
            return null;
        }

        if (IsEffectiveCircuitOpen())
        {
            _logger.LogDebug("{What}: Community worker circuit breaker is open. Skipping call.", what);
            return null;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(WorkerTimeout);

        try
        {
            var httpResp = await call(cts.Token).ConfigureAwait(false);
            if (httpResp.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                _logger.LogWarning("{What}: Cloudflare KV limit hit (HTTP 429). Opening persistent circuit breaker.", what);
                TripBothCircuitsForQuota(httpResp, null);
                httpResp.Dispose();
                return null;
            }

            if ((int)httpResp.StatusCode >= 500)
            {
                string? body = null;
                try
                {
                    body = await httpResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                }
                catch { }

                if (WorkerCircuitBreaker.IsQuotaExhaustionResponse(httpResp.StatusCode, body))
                {
                    _logger.LogWarning("{What}: Cloudflare KV quota error detected (HTTP {Status}). Opening persistent circuit breaker.", what, httpResp.StatusCode);
                    TripBothCircuitsForQuota(httpResp, body);
                }
                else
                {
                    _logger.LogDebug("{What}: Cloudflare worker server error {Status}", what, httpResp.StatusCode);
                    TripBothCircuits(TimeSpan.FromMinutes(15), $"HTTP {httpResp.StatusCode}");
                }
                httpResp.Dispose();
                return null;
            }

            return httpResp;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug(
                "{What}: the community worker did not answer within {Seconds:0}s. Opening circuit breaker.",
                what, WorkerTimeout.TotalSeconds);
            TripBothCircuits(TimeSpan.FromMinutes(10), "Worker timeout");
            return null;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug("{What}: the community worker is unreachable ({Message}).", what, ex.Message);
            if (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                _logger.LogWarning("{What}: Cloudflare worker returned 429. Opening persistent circuit breaker.", what);
                TripBothCircuitsForQuota(null, ex.Message);
            }
            else
            {
                TripBothCircuits(TimeSpan.FromMinutes(5), "Worker unreachable");
            }
            return null;
        }
        catch (JsonException ex)
        {
            _logger.LogDebug("{What}: the community worker answered with something unreadable ({Message}).", what, ex.Message);
            return null;
        }
    }

    private async Task<T?> CallWorkerGetJsonAsync<T>(string what, string workerUrl, CancellationToken ct)
        where T : class
    {
        using var resp = await CallWorkerHttpAsync(
            what,
            token => _httpClient.GetAsync(workerUrl, token),
            ct).ConfigureAwait(false);
        if (resp is null || !resp.IsSuccessStatusCode) return null;

        try
        {
            return await resp.Content.ReadFromJsonAsync<T>(cancellationToken: ct).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            _logger.LogDebug("{What}: unreadable JSON ({Message}).", what, ex.Message);
            return null;
        }
    }

    private static readonly System.Text.RegularExpressions.Regex SteamSearchItemRegex = new(
        @"(?s)<a [^>]*data-ds-appid=""(?<appid>\d+)""[^>]*>.*?<span class=""title"">(?<title>[^<]+)</span>.*?</a>",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex SteamImageRegex = new(
        @"<img [^>]*src=""(?<imgurl>https://shared\.[^""]+)""",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex SteamReleaseDateRegex = new(
        @"<div class=""col search_released responsive_secondrow"">(?<release>[^<]+)</div>",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly List<SearchResult> DefaultCommunityTrendingFallback = new()
    {
        new SearchResult { AppId = 286160, Name = "Tabletop Simulator", AppType = "Game", HasWindows = true, HasLinux = true, HasMac = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/286160/header.jpg" },
        new SearchResult { AppId = 322330, Name = "Don't Starve Together", AppType = "Game", HasWindows = true, HasLinux = true, HasMac = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/322330/header.jpg" },
        new SearchResult { AppId = 1966720, Name = "Lethal Company", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/1966720/header.jpg" },
        new SearchResult { AppId = 1623730, Name = "Palworld", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/1623730/header.jpg" },
        new SearchResult { AppId = 2379780, Name = "Balatro", AppType = "Game", HasWindows = true, HasMac = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/2379780/header.jpg" },
        new SearchResult { AppId = 1145360, Name = "Hades II", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/1145360/header.jpg" },
        new SearchResult { AppId = 739630, Name = "Phasmophobia", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/739630/header.jpg" },
        new SearchResult { AppId = 553850, Name = "HELLDIVERS™ 2", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/553850/header.jpg" }
    };

    private static readonly List<SearchResult> DefaultCommunityMostPlayedFallback = new()
    {
        new SearchResult { AppId = 1091500, Name = "Cyberpunk 2077", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/1091500/header.jpg" },
        new SearchResult { AppId = 1245620, Name = "ELDEN RING", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/1245620/header.jpg" },
        new SearchResult { AppId = 374320, Name = "DARK SOULS™ III", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/374320/header.jpg" },
        new SearchResult { AppId = 292030, Name = "The Witcher 3: Wild Hunt", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/292030/header.jpg" },
        new SearchResult { AppId = 1086940, Name = "Baldur's Gate 3", AppType = "Game", HasWindows = true, HasMac = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/1086940/header.jpg" },
        new SearchResult { AppId = 582010, Name = "Monster Hunter: World", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/582010/header.jpg" },
        new SearchResult { AppId = 1174180, Name = "Red Dead Redemption 2", AppType = "Game", HasWindows = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/1174180/header.jpg" },
        new SearchResult { AppId = 413150, Name = "Stardew Valley", AppType = "Game", HasWindows = true, HasLinux = true, HasMac = true, HeaderImageUrl = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/413150/header.jpg" }
    };

    private IReadOnlyList<SearchResult>? _sessionTrending;
    private IReadOnlyList<SearchResult>? _sessionMostPlayed;
    private bool _sessionTrendingIsFallback;
    private bool _sessionMostPlayedIsFallback;
    private readonly SemaphoreSlim _sessionFeedsLock = new(1, 1);

    /// <inheritdoc />
    public async Task PreloadBlueStarFeedsAsync(CancellationToken ct = default)
    {
        var canReuseTrending = _sessionTrending != null && (!_sessionTrendingIsFallback || !HasFreshSnapshotFile());
        var canReuseMostPlayed = _sessionMostPlayed != null && (!_sessionMostPlayedIsFallback || !HasFreshSnapshotFile());
        if (canReuseTrending && canReuseMostPlayed) return;

        await _sessionFeedsLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var trendingTask = (_sessionTrending != null && (!_sessionTrendingIsFallback || !HasFreshSnapshotFile()))
                ? Task.FromResult((_sessionTrending, _sessionTrendingIsFallback))
                : FetchTrendingInternalAsync(ct);
            var mostPlayedTask = (_sessionMostPlayed != null && (!_sessionMostPlayedIsFallback || !HasFreshSnapshotFile()))
                ? Task.FromResult((_sessionMostPlayed, _sessionMostPlayedIsFallback))
                : FetchMostPlayedInternalAsync(ct);

            await Task.WhenAll(trendingTask, mostPlayedTask).ConfigureAwait(false);

            (_sessionTrending, _sessionTrendingIsFallback) = await trendingTask.ConfigureAwait(false);
            (_sessionMostPlayed, _sessionMostPlayedIsFallback) = await mostPlayedTask.ConfigureAwait(false);
        }
        finally
        {
            _sessionFeedsLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> GetTrendingBlueStarAsync(CancellationToken ct = default)
    {
        if (_sessionTrending != null && (!_sessionTrendingIsFallback || !HasFreshSnapshotFile()))
            return _sessionTrending;

        await _sessionFeedsLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_sessionTrending != null && (!_sessionTrendingIsFallback || !HasFreshSnapshotFile()))
                return _sessionTrending;
            (_sessionTrending, _sessionTrendingIsFallback) = await FetchTrendingInternalAsync(ct).ConfigureAwait(false);
            return _sessionTrending;
        }
        finally
        {
            _sessionFeedsLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> GetMostPlayedBlueStarAsync(CancellationToken ct = default)
    {
        if (_sessionMostPlayed != null && (!_sessionMostPlayedIsFallback || !HasFreshSnapshotFile()))
            return _sessionMostPlayed;

        await _sessionFeedsLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_sessionMostPlayed != null && (!_sessionMostPlayedIsFallback || !HasFreshSnapshotFile()))
                return _sessionMostPlayed;
            (_sessionMostPlayed, _sessionMostPlayedIsFallback) = await FetchMostPlayedInternalAsync(ct).ConfigureAwait(false);
            return _sessionMostPlayed;
        }
        finally
        {
            _sessionFeedsLock.Release();
        }
    }

    private async Task<(IReadOnlyList<SearchResult> Items, bool IsFallback)> FetchTrendingInternalAsync(CancellationToken ct)
    {
        const string cacheKey = "bluestar_trending_7d_v8";

        // 1. Snapshot-first: GitHub Releases community_stats.json costs 0 Cloudflare KV reads.
        var weeklyTrending = await TryReadWeeklyStatsListAsync(s => s.Trending, ct).ConfigureAwait(false);
        if (weeklyTrending is { Count: > 0 })
        {
            return (weeklyTrending, false);
        }

        // 2. L1/L2 local cache.
        try
        {
            var cached = await _cacheService.GetAsync<List<SearchResult>>(cacheKey, ct).ConfigureAwait(false);
            if (cached != null && cached.Count > 0)
            {
                foreach (var item in cached)
                {
                    if (item.Version != null && (item.Version.Contains("community instances", StringComparison.OrdinalIgnoreCase) || item.Version.Contains("added this week", StringComparison.OrdinalIgnoreCase)))
                        item.Version = null;
                }
                return (Deduplicate(cached), false);
            }
        }
        catch { }

        // 3. Respect circuit breaker before touching Worker.
        if (IsEffectiveCircuitOpen())
        {
            return (DefaultCommunityTrendingFallback, true);
        }

        var workerUrl = $"{GetWorkerBaseUrl()}/api/stats/trending";
        var response = await CallWorkerGetJsonAsync<StatsApiResponse>("Community trending", workerUrl, ct).ConfigureAwait(false);

        if (response?.Results is { Count: > 0 })
        {
            var list = new List<SearchResult>();
            bool addedRecommended = false;
            for (int idx = 0; idx < response.Results.Count; idx++)
            {
                var r = response.Results[idx];
                var item = r.ToSearchResult();
                if (item.AppId > 0)
                {
                    item.Name = await ResolveCanonicalGameNameAsync(item.AppId, item.Name, ct).ConfigureAwait(false);
                    var observedCount = r.EffectiveDownloadCount;
                    if ((observedCount.HasValue && observedCount.Value >= RecommendedDownloadThreshold)
                        || (!observedCount.HasValue && idx < FallbackTopRankThreshold))
                    {
                        if (_permanentRecommendedApps.TryAdd(item.AppId, true))
                            addedRecommended = true;
                        item.IsCommunityRecommended = true;
                    }
                    else if (IsCommunityRecommended(item.AppId))
                    {
                        item.IsCommunityRecommended = true;
                    }
                }
                list.Add(item);
            }
            if (addedRecommended) SavePermanentRecommended();

            var distinct = Deduplicate(list);

            try
            {
                await _cacheService.SetAsync(cacheKey, distinct, TimeSpan.FromHours(24), ct).ConfigureAwait(false);
            }
            catch
            {
                // A cache write that fails is not worth losing the list over.
            }

            return (distinct, false);
        }

        return (DefaultCommunityTrendingFallback, true);
    }

    private async Task<(IReadOnlyList<SearchResult> Items, bool IsFallback)> FetchMostPlayedInternalAsync(CancellationToken ct)
    {
        const string cacheKey = "bluestar_most_played_alltime_v8";

        // 1. Snapshot-first: GitHub Releases community_stats.json costs 0 Cloudflare KV reads.
        var weeklyMostPlayed = await TryReadWeeklyStatsListAsync(s => s.MostPlayed, ct).ConfigureAwait(false);
        if (weeklyMostPlayed is { Count: > 0 })
        {
            return (weeklyMostPlayed, false);
        }

        var weeklyTrending = await TryReadWeeklyStatsListAsync(s => s.Trending, ct).ConfigureAwait(false);
        if (weeklyTrending is { Count: > 0 })
        {
            return (weeklyTrending, false);
        }

        // 2. L1/L2 local cache.
        try
        {
            var cached = await _cacheService.GetAsync<List<SearchResult>>(cacheKey, ct).ConfigureAwait(false);
            if (cached != null && cached.Count > 0)
            {
                foreach (var item in cached)
                {
                    if (item.Version != null && (item.Version.Contains("community instances", StringComparison.OrdinalIgnoreCase) || item.Version.Contains("added this week", StringComparison.OrdinalIgnoreCase)))
                        item.Version = null;
                }
                return (Deduplicate(cached), false);
            }
        }
        catch { }

        // 3. Respect circuit breaker before touching Worker.
        if (IsEffectiveCircuitOpen())
        {
            return (DefaultCommunityMostPlayedFallback, true);
        }

        var workerUrl = $"{GetWorkerBaseUrl()}/api/stats/most-played";
        var response = await CallWorkerGetJsonAsync<StatsApiResponse>("Community most added", workerUrl, ct).ConfigureAwait(false);

        if (response?.Results is { Count: > 0 })
        {
            var list = new List<SearchResult>();
            bool addedRecommended = false;
            for (int idx = 0; idx < response.Results.Count; idx++)
            {
                var r = response.Results[idx];
                var item = r.ToSearchResult();
                if (item.AppId > 0)
                {
                    item.Name = await ResolveCanonicalGameNameAsync(item.AppId, item.Name, ct).ConfigureAwait(false);
                    var observedCount = r.EffectiveDownloadCount;
                    if ((observedCount.HasValue && observedCount.Value >= RecommendedDownloadThreshold)
                        || (!observedCount.HasValue && idx < FallbackTopRankThreshold))
                    {
                        if (_permanentRecommendedApps.TryAdd(item.AppId, true))
                            addedRecommended = true;
                        item.IsCommunityRecommended = true;
                    }
                    else if (IsCommunityRecommended(item.AppId))
                    {
                        item.IsCommunityRecommended = true;
                    }
                }
                list.Add(item);
            }
            if (addedRecommended) SavePermanentRecommended();

            var distinct = Deduplicate(list);

            try
            {
                await _cacheService.SetAsync(cacheKey, distinct, TimeSpan.FromHours(24), ct).ConfigureAwait(false);
            }
            catch
            {
                // A cache write that fails is not worth losing the list over.
            }

            return (distinct, false);
        }

        return (DefaultCommunityMostPlayedFallback, true);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SearchResult>> GetSteamDbListAsync(string listType, CancellationToken ct = default)
        => GetSteamDbListAsync(listType, 0, 25, ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> GetSteamDbListAsync(string listType, int offset, int count = 25, CancellationToken ct = default)
    {
        var cacheKey = $"steam_list_{listType}_{offset}_{count}_v5";
        try
        {
            var cached = await _cacheService.GetAsync<List<SearchResult>>(cacheKey, ct).ConfigureAwait(false);
            if (cached != null && cached.Count > 0) return Deduplicate(cached);
        }
        catch { }

        // Direct Steam Search API query (bypasses Cloudflare Worker completely to preserve free-tier quota)
        var steamFilter = listType.ToLowerInvariant() switch
        {
            "top_sellers" or "steamdb_top_sellers" => "filter=topsellers",
            "trending" or "steamdb_trending" => "filter=specials",
            "top_rated" or "steamdb_top_rated" => "sort_by=Reviews_DESC",
            "most_played" or "steamdb_most_played" => "filter=topsellers",
            _ => "filter=topsellers"
        };

        var direct = await FetchSteamSearchResultsAsync(steamFilter, offset, count, ct).ConfigureAwait(false);
        if (direct.Count > 0)
        {
            var distinctDirect = Deduplicate(direct);
            try
            {
                await _cacheService.SetAsync(cacheKey, distinctDirect, TimeSpan.FromHours(4), ct).ConfigureAwait(false);
            }
            catch { }
            return distinctDirect;
        }

        return Array.Empty<SearchResult>();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> SearchSteamGamesAsync(string query, int offset = 0, int count = 25, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return await GetSteamDbListAsync("top_sellers", offset, count, ct).ConfigureAwait(false);
        }

        return await FetchSteamSearchResultsAsync(query, offset, count, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchResult>> GetDepotBoxFeedAsync(string feedType, CancellationToken ct = default)
    {
        var cacheKey = $"depotbox_feed_{feedType}_v4";
        try
        {
            var cached = await _cacheService.GetAsync<List<SearchResult>>(cacheKey, ct).ConfigureAwait(false);
            if (cached != null) return Deduplicate(cached);
        }
        catch { }

        if (_depotBoxNegativeCache.TryGetValue(feedType, out var negUntil) && DateTimeOffset.UtcNow < negUntil)
        {
            return Array.Empty<SearchResult>();
        }

        if (string.IsNullOrWhiteSpace(_workerBaseUrl) || IsEffectiveCircuitOpen())
        {
            return Array.Empty<SearchResult>();
        }

        var feedLock = _depotBoxFeedLocks.GetOrAdd(feedType, _ => new SemaphoreSlim(1, 1));
        await feedLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            try
            {
                var cached = await _cacheService.GetAsync<List<SearchResult>>(cacheKey, ct).ConfigureAwait(false);
                if (cached != null) return Deduplicate(cached);
            }
            catch { }

            if (_depotBoxNegativeCache.TryGetValue(feedType, out var recheckUntil) && DateTimeOffset.UtcNow < recheckUntil)
            {
                return Array.Empty<SearchResult>();
            }

            if (IsEffectiveCircuitOpen())
            {
                return Array.Empty<SearchResult>();
            }

            var workerUrl = $"{GetWorkerBaseUrl()}/api/feed/depotbox/{feedType}";
            var response = await CallWorkerGetJsonAsync<StatsApiResponse>($"DepotBox feed ({feedType})", workerUrl, ct).ConfigureAwait(false);

            if (response?.Results != null && response.Results.Count > 0)
            {
                var list = Deduplicate(response.Results.Select(r => r.ToSearchResult()));
                _depotBoxNegativeCache.TryRemove(feedType, out _);
                try
                {
                    await _cacheService.SetAsync(cacheKey, list, TimeSpan.FromHours(6), ct).ConfigureAwait(false);
                }
                catch { }
                return list;
            }

            _depotBoxNegativeCache[feedType] = DateTimeOffset.UtcNow.Add(DepotBoxNegativeCacheTtl);
            return Array.Empty<SearchResult>();
        }
        finally
        {
            feedLock.Release();
        }
    }

    public async Task<IReadOnlyList<SearchResult>> FetchSteamSearchResultsAsync(string filterOrQuery, int start, int count, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));

            string url;
            if (filterOrQuery.StartsWith("filter=", StringComparison.OrdinalIgnoreCase) || filterOrQuery.StartsWith("sort_by=", StringComparison.OrdinalIgnoreCase))
            {
                url = $"https://store.steampowered.com/search/results/?query=&start={start}&count={count}&{filterOrQuery}&infinite=1";
            }
            else
            {
                url = $"https://store.steampowered.com/search/results/?term={Uri.EscapeDataString(filterOrQuery)}&start={start}&count={count}&infinite=1";
            }

            var jsonResp = await _httpClient.GetFromJsonAsync<JsonElement>(url, cts.Token).ConfigureAwait(false);
            if (jsonResp.TryGetProperty("results_html", out var htmlProp))
            {
                var html = htmlProp.GetString();
                if (!string.IsNullOrWhiteSpace(html))
                {
                    var results = new List<SearchResult>();
                    var matches = SteamSearchItemRegex.Matches(html);
                    foreach (System.Text.RegularExpressions.Match match in matches)
                    {
                        if (uint.TryParse(match.Groups["appid"].Value, out var appId) && appId > 0)
                        {
                            var rawTitle = match.Groups["title"].Value.Trim();
                            var title = System.Net.WebUtility.HtmlDecode(rawTitle);

                            var slice = match.Value;
                            var headerImg = $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg";

                            var dateMatch = SteamReleaseDateRegex.Match(slice);
                            var releaseDate = dateMatch.Success ? dateMatch.Groups["release"].Value.Trim() : null;

                            var hasMac = slice.Contains("platform_img mac", StringComparison.OrdinalIgnoreCase);
                            var hasLinux = slice.Contains("platform_img linux", StringComparison.OrdinalIgnoreCase);
                            var hasWin = slice.Contains("platform_img win", StringComparison.OrdinalIgnoreCase) || (!hasMac && !hasLinux);

                            results.Add(new SearchResult
                            {
                                AppId = appId,
                                Name = title,
                                AppType = "Game",
                                HasWindows = hasWin,
                                HasMac = hasMac,
                                HasLinux = hasLinux,
                                HeaderImageUrl = headerImg,
                                Version = !string.IsNullOrWhiteSpace(releaseDate) ? releaseDate : null
                            });
                        }
                    }

                    if (results.Count > 0) return Deduplicate(results);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Steam search request failed for query '{Query}' at start={Start}", filterOrQuery, start);
        }

        // Fallback: StoreSearch API
        try
        {
            var term = string.IsNullOrWhiteSpace(filterOrQuery) ? "game" : filterOrQuery.Replace("filter=", "").Replace("sort_by=", "");
            var page = (start / Math.Max(1, count)) + 1;
            var storeUrl = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(term)}&l=english&cc=US&page={page}";

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            var storeResp = await _httpClient.GetFromJsonAsync<JsonElement>(storeUrl, cts.Token).ConfigureAwait(false);
            if (storeResp.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
            {
                var results = new List<SearchResult>();
                foreach (var item in itemsProp.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idProp) ? (uint)idProp.GetInt32() : 0u;
                    var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? $"Game {id}" : $"Game {id}";
                    var headerImg = $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/header.jpg";

                    if (id > 0)
                    {
                        results.Add(new SearchResult
                        {
                            AppId = id,
                            Name = name,
                            AppType = "Game",
                            HasWindows = true,
                            HeaderImageUrl = headerImg,
                            Version = "Steam Store"
                        });
                    }
                }
                return Deduplicate(results);
            }
        }
        catch { }

        return [];
    }

    /// <inheritdoc />
    public async Task ReportInstanceAddedAsync(uint appId, string name, CancellationToken ct = default)
    {
        if (!_settingsService.EnableCommunityTelemetry || appId <= 0 || IsEffectiveCircuitOpen() || string.IsNullOrWhiteSpace(_workerBaseUrl)) return;

        // Only report new games for this user; re-adding or re-downloading the same AppId does not count twice.
        if (_reportedAddedAppIds.ContainsKey(appId))
        {
            _logger.LogDebug("Skipping instance report for AppId {AppId} (already reported for this user)", appId);
            return;
        }

        if (_reportedInstances.TryGetValue(appId, out var lastReported) &&
            DateTimeOffset.UtcNow - lastReported < TimeSpan.FromHours(24))
        {
            _logger.LogDebug("Skipping instance report for AppId {AppId} (reported within last 24h)", appId);
            return;
        }

        var canonicalName = await ResolveCanonicalGameNameAsync(appId, name, ct).ConfigureAwait(false);
        if (!_pendingInstanceReports.TryAdd(appId, canonicalName))
        {
            return;
        }

        ScheduleInstanceReportFlush();
    }

    private void ScheduleInstanceReportFlush()
    {
        lock (_flushScheduleLock)
        {
            if (_flushTimer == null)
            {
                _flushTimer = new Timer(_ => _ = FlushPendingInstanceReportsAsync(CancellationToken.None), null, _instanceReportDebounce, Timeout.InfiniteTimeSpan);
            }
            else
            {
                _flushTimer.Change(_instanceReportDebounce, Timeout.InfiniteTimeSpan);
            }
        }
    }

    internal async Task FlushPendingInstanceReportsAsync(CancellationToken ct = default)
    {
        if (_pendingInstanceReports.IsEmpty || !_settingsService.EnableCommunityTelemetry || IsEffectiveCircuitOpen() || string.IsNullOrWhiteSpace(_workerBaseUrl))
            return;

        await _flushLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_pendingInstanceReports.IsEmpty || IsEffectiveCircuitOpen()) return;

            var batch = new List<(uint AppId, string Name)>(MaxSyncBatchSize);
            foreach (var kvp in _pendingInstanceReports)
            {
                if (batch.Count >= MaxSyncBatchSize) break;
                if (_reportedAddedAppIds.ContainsKey(kvp.Key))
                {
                    _pendingInstanceReports.TryRemove(kvp.Key, out _);
                    continue;
                }
                if (_pendingInstanceReports.TryRemove(kvp.Key, out var removedName))
                {
                    batch.Add((kvp.Key, removedName));
                }
            }

            if (batch.Count == 0) return;

            var workerUrl = $"{GetWorkerBaseUrl()}/api/stats/sync-instances";
            var payload = new
            {
                instances = batch.Select(x => new { appId = x.AppId, name = x.Name }).ToList()
            };

            var resp = await CallWorkerHttpAsync(
                "Community instance batch report",
                token => _httpClient.PostAsJsonAsync(workerUrl, payload, token),
                ct).ConfigureAwait(false);

            if (resp is null)
            {
                // Leave items un-marked so the next SyncInstancesAsync catches them if needed.
                return;
            }

            using (resp)
            {
                if (resp.IsSuccessStatusCode)
                {
                    bool addedAny = false;
                    var now = DateTimeOffset.UtcNow;
                    foreach (var item in batch)
                    {
                        _reportedInstances[item.AppId] = now;
                        if (_reportedAddedAppIds.TryAdd(item.AppId, true))
                            addedAny = true;
                    }
                    if (addedAny) SaveReportedAddedApps();
                    _logger.LogInformation("Reported batch of {Count} instances to Cloudflare: Status={Status}", batch.Count, resp.StatusCode);
                }
            }
        }
        finally
        {
            _flushLock.Release();
            if (!_pendingInstanceReports.IsEmpty && !IsEffectiveCircuitOpen())
            {
                ScheduleInstanceReportFlush();
            }
        }
    }

    /// <inheritdoc />
    public async Task ReportGamePlayAsync(int appId, string name, TimeSpan duration, CancellationToken ct = default)
    {
        if (!_settingsService.EnableCommunityTelemetry || appId <= 0 || IsEffectiveCircuitOpen() || string.IsNullOrWhiteSpace(_workerBaseUrl)) return;

        // Rate limit & filter: ignore short launches under 10 minutes
        if (duration.TotalMinutes < 10)
        {
            _logger.LogDebug("Skipping playtime report for AppId {AppId}: session duration ({Duration}) is under 10 minutes", appId, duration);
            return;
        }

        // Rate limit: at most once per AppId per 24 hours (persisted across restarts)
        if (_reportedPlaytime.TryGetValue(appId, out var lastPlay) &&
            DateTimeOffset.UtcNow - lastPlay < PlaytimeReportCooldown)
        {
            _logger.LogDebug("Skipping playtime report for AppId {AppId} (reported within last 24h)", appId);
            return;
        }

        if (!_inFlightPlaytimeReports.TryAdd(appId, 1))
        {
            return;
        }

        try
        {
            var canonicalName = await ResolveCanonicalGameNameAsync((uint)appId, name, ct).ConfigureAwait(false);
            var workerUrl = $"{GetWorkerBaseUrl()}/api/stats/report-instance";
            var payload = new
            {
                appId,
                name = canonicalName,
                durationMinutes = Math.Max(1, (int)duration.TotalMinutes)
            };

            var resp = await CallWorkerHttpAsync(
                "Community playtime report",
                token => _httpClient.PostAsJsonAsync(workerUrl, payload, token),
                ct).ConfigureAwait(false);

            if (resp != null)
            {
                using (resp)
                {
                    if (resp.IsSuccessStatusCode)
                    {
                        _reportedPlaytime[appId] = DateTimeOffset.UtcNow;
                        SaveReportedPlaytime();
                    }
                }
            }
        }
        catch { }
        finally
        {
            _inFlightPlaytimeReports.TryRemove(appId, out _);
        }
    }

    /// <inheritdoc />
    public async Task SyncInstancesAsync(IEnumerable<GameInstance> instances, CancellationToken ct = default)
    {
        if (!_settingsService.EnableCommunityTelemetry || instances == null || IsEffectiveCircuitOpen() || string.IsNullOrWhiteSpace(_workerBaseUrl)) return;

        await _syncInstancesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsEffectiveCircuitOpen()) return;

            // 72-hour rate limit on instance syncing to protect Cloudflare KV free tier
            var lastSync = _settingsService.LastCommunitySyncUtc;
            if (lastSync.HasValue && DateTimeOffset.UtcNow - lastSync.Value < SyncInstancesInterval)
            {
                _logger.LogDebug("Skipping instance sync: already synced at {LastSync} (rate limit: 72h)", lastSync.Value);
                return;
            }

            var deltaInstances = instances
                .Where(i => i.AppId > 0 && !_reportedAddedAppIds.ContainsKey(i.AppId) && !_pendingInstanceReports.ContainsKey(i.AppId))
                .GroupBy(i => i.AppId)
                .Select(g => g.First())
                .Take(MaxSyncBatchSize)
                .ToList();

            if (deltaInstances.Count == 0)
            {
                await _settingsService.SetLastCommunitySyncUtcAsync(DateTimeOffset.UtcNow).ConfigureAwait(false);
                return;
            }

            var payloadItems = new List<object>(deltaInstances.Count);
            foreach (var inst in deltaInstances)
            {
                var canonicalName = !string.IsNullOrWhiteSpace(inst.Metadata?.Name)
                    ? inst.Metadata.Name
                    : await ResolveCanonicalGameNameAsync(inst.AppId, inst.Name, ct).ConfigureAwait(false);

                payloadItems.Add(new { appId = inst.AppId, name = canonicalName });
            }

            var workerUrl = $"{GetWorkerBaseUrl()}/api/stats/sync-instances";
            var payload = new { instances = payloadItems };

            var resp = await CallWorkerHttpAsync(
                "Community instance sync",
                token => _httpClient.PostAsJsonAsync(workerUrl, payload, token),
                ct).ConfigureAwait(false);

            if (resp is null) return;

            using (resp)
            {
                if (resp.IsSuccessStatusCode)
                {
                    bool addedAny = false;
                    foreach (var inst in deltaInstances)
                    {
                        if (_reportedAddedAppIds.TryAdd(inst.AppId, true))
                            addedAny = true;
                    }
                    if (addedAny) SaveReportedAddedApps();

                    _logger.LogInformation("Synced {Count} delta instances to Cloudflare: Status={Status}", payloadItems.Count, resp.StatusCode);
                    await _settingsService.SetLastCommunitySyncUtcAsync(DateTimeOffset.UtcNow).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _syncInstancesLock.Release();
        }
    }

    private static List<SearchResult> Deduplicate(IEnumerable<SearchResult> source)
    {
        var seen = new HashSet<uint>();
        var result = new List<SearchResult>();
        foreach (var item in source)
        {
            if (item.AppId > 0 && seen.Add(item.AppId))
            {
                result.Add(item);
            }
        }
        return result;
    }

    private async Task<IReadOnlyList<SearchResult>> FetchSteamStoreCategoryAsync(string category, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            var data = await _httpClient.GetFromJsonAsync<JsonElement>("https://store.steampowered.com/api/featuredcategories", cts.Token).ConfigureAwait(false);
            if (data.TryGetProperty(category, out var catProp) && catProp.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
            {
                var results = new List<SearchResult>();
                foreach (var item in itemsProp.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idProp) ? (uint)idProp.GetInt32() : 0u;
                    var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? $"Game {id}" : $"Game {id}";
                    var headerImg = item.TryGetProperty("header_image", out var imgProp)
                        ? imgProp.GetString()
                        : $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/header.jpg";

                    var hasWin = item.TryGetProperty("windows_available", out var winProp) && winProp.GetBoolean();
                    var hasMac = item.TryGetProperty("mac_available", out var macProp) && macProp.GetBoolean();
                    var hasLinux = item.TryGetProperty("linux_available", out var linProp) && linProp.GetBoolean();

                    if (id > 0)
                    {
                        results.Add(new SearchResult
                        {
                            AppId = id,
                            Name = name,
                            AppType = "Game",
                            HasWindows = hasWin || (!hasMac && !hasLinux),
                            HasMac = hasMac,
                            HasLinux = hasLinux,
                            HeaderImageUrl = headerImg,
                            Version = "Steam Store"
                        });
                    }
                }

                if (results.Count > 0) return Deduplicate(results);
            }
        }
        catch { }

        return [];
    }

    private class StatsApiResponse
    {
        [JsonPropertyName("count")]
        public int Count { get; set; }

        [JsonPropertyName("results")]
        public List<StatsItemDto> Results { get; set; } = [];
    }

    private class StatsItemDto
    {
        [JsonPropertyName("appId")]
        public uint AppId { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("appType")]
        public string? AppType { get; set; }

        [JsonPropertyName("version")]
        public string? Version { get; set; }

        [JsonPropertyName("dlcCount")]
        public int? DlcCount { get; set; }

        [JsonPropertyName("hasWindows")]
        public bool? HasWindows { get; set; }

        [JsonPropertyName("hasLinux")]
        public bool? HasLinux { get; set; }

        [JsonPropertyName("hasMac")]
        public bool? HasMac { get; set; }

        [JsonPropertyName("headerImageUrl")]
        public string? HeaderImageUrl { get; set; }

        [JsonPropertyName("count")]
        public long? Count { get; set; }

        [JsonPropertyName("downloads")]
        public long? Downloads { get; set; }

        [JsonPropertyName("downloadCount")]
        public long? DownloadCount { get; set; }

        [JsonPropertyName("instances")]
        public long? Instances { get; set; }

        [JsonPropertyName("total")]
        public long? Total { get; set; }

        [JsonIgnore]
        public long? EffectiveDownloadCount => DownloadCount ?? Downloads ?? Instances ?? Count ?? Total;

        public SearchResult ToSearchResult()
        {
            var cleanVersion = Version;
            if (!string.IsNullOrEmpty(cleanVersion) && 
                (cleanVersion.Contains("community instances", StringComparison.OrdinalIgnoreCase) || 
                 cleanVersion.Contains("added this week", StringComparison.OrdinalIgnoreCase)))
            {
                cleanVersion = null;
            }

            return new SearchResult
            {
                AppId = AppId,
                Name = Name,
                AppType = AppType ?? "Game",
                Version = cleanVersion,
                DlcCount = DlcCount,
                HasWindows = HasWindows ?? true,
                HasLinux = HasLinux ?? false,
                HasMac = HasMac ?? false,
                HeaderImageUrl = HeaderImageUrl ?? (AppId > 0 ? $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{AppId}/header.jpg" : null)
            };
        }
    }
}
