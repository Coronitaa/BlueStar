using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Services;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Emulators;

/// <summary>
/// Service managing persistent global community ratings and votes for emulation options.
/// </summary>
public sealed class EmulatorRatingService : IEmulatorRatingService
{
    private const string CircuitScope = "ratings";
    private static readonly TimeSpan RemoteVoteCooldown = TimeSpan.FromHours(24);
    private static readonly TimeSpan RemoteVoteTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;
    private readonly string _workerBaseUrl;
    private readonly ILogger<EmulatorRatingService> _logger;
    private readonly string _ratingsFilePath;
    private readonly string _userVotesFilePath;
    private readonly string _snapshotPath;
    private readonly WorkerCircuitBreaker _circuitBreaker;
    private readonly ConcurrentDictionary<string, RatingData> _ratings = new();
    private readonly ConcurrentDictionary<string, bool> _userVotes = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _remoteVoteTimestamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _resetEmulators = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _fileLock = new(1, 1);
    private readonly object _snapshotLock = new();
    private CommunityStatsSnapshot? _cachedSnapshot;
    private DateTime _cachedSnapshotMtimeUtc = DateTime.MinValue;

    internal Task? LastRemoteSyncTask { get; private set; }

    private class VersionVoteData
    {
        [System.Text.Json.Serialization.JsonPropertyName("positive")]
        public int Positive { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("negative")]
        public int Negative { get; set; }
    }

    private class RatingData
    {
        [System.Text.Json.Serialization.JsonPropertyName("positive")]
        public int Positive { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("negative")]
        public int Negative { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("lastWeekPositive")]
        public int LastWeekPositive { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("lastWeekNegative")]
        public int LastWeekNegative { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("versions")]
        public Dictionary<string, VersionVoteData>? Versions { get; set; }
    }

    public EmulatorRatingService(ILogger<EmulatorRatingService> logger, HttpClient? http = null, string? dataDirectory = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        _workerBaseUrl = (Environment.GetEnvironmentVariable("BLUESTAR_RATINGS_URL")
            ?? Storage.BundledSecrets.Load()?.EmulatorRatingsUrl
            ?? string.Empty).Trim().TrimEnd('/');

        var appData = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BlueStar");
        Directory.CreateDirectory(appData);

        _ratingsFilePath = Path.Combine(appData, "emulator_ratings.json");
        _userVotesFilePath = Path.Combine(appData, "user_votes.json");
        _snapshotPath = Path.Combine(appData, "community_stats.json");
        _circuitBreaker = new WorkerCircuitBreaker(Path.Combine(appData, "worker_circuit_state.json"));

        LoadData();
    }

    private void LoadData()
    {
        try
        {
            if (File.Exists(_ratingsFilePath))
            {
                var json = File.ReadAllText(_ratingsFilePath);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, RatingData>>(json);
                if (loaded != null)
                {
                    foreach (var kvp in loaded)
                    {
                        _ratings[kvp.Key] = kvp.Value;
                    }
                }
            }

            if (File.Exists(_userVotesFilePath))
            {
                var json = File.ReadAllText(_userVotesFilePath);
                var loadedVotes = JsonSerializer.Deserialize<Dictionary<string, bool>>(json);
                if (loadedVotes != null)
                {
                    foreach (var kvp in loadedVotes)
                    {
                        _userVotes[kvp.Key] = kvp.Value;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load emulator ratings file, using memory store.");
        }
    }

    private async Task SaveDataAsync(CancellationToken ct)
    {
        await _fileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ratingsJson = JsonSerializer.Serialize(_ratings, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(_ratingsFilePath, ratingsJson, ct).ConfigureAwait(false);

            var votesJson = JsonSerializer.Serialize(_userVotes, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(_userVotesFilePath, votesJson, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist emulator ratings.");
        }
        finally
        {
            _fileLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EmulatorOptionInfo>> GetOptionsForInstanceAsync(GameInstance instance, CancellationToken ct = default)
    {
        // 1. Try to sync ratings from Cloudflare Worker
        await FetchRemoteRatingsAsync(instance.AppId, ct).ConfigureAwait(false);

        var isUnreal = instance.Engine?.Type == EngineType.UnrealEngine;
        var isGodot = instance.Engine?.Type == EngineType.Godot;
        var isUnity = instance.Engine?.Type == EngineType.Unity;

        var available = new List<EmulatorOptionInfo>();

        // ReFix Online (Valve mode)
        var valveKey = $"{instance.AppId}_refix_valve";
        var valveStats = _ratings.TryGetValue(valveKey, out var vs) ? vs : new RatingData { Positive = 0, Negative = 0 };
        var isValveActive = string.Equals(instance.EmulatorId, "refix_valve", StringComparison.OrdinalIgnoreCase) ||
                            (string.Equals(instance.EmulatorId, "refix", StringComparison.OrdinalIgnoreCase) && instance.EmulatorEnabled);

        available.Add(new EmulatorOptionInfo
        {
            Id = "refix_valve",
            EmulatorId = "refix",
            Name = "ReFix Online Legacy (Steam Spacewar)",
            Mode = "valve",
            Description = "The previous ReFix Online: uses the Steam client with Spacewar (AppID 480) for matchmaking, invites and online multiplayer. The game's public servers show up in its server list.",
            BadgeText = "Steam Online",
            PositiveVotes = valveStats.Positive,
            NegativeVotes = valveStats.Negative,
            IsActive = isValveActive
        });

        // ReFix LAN / Offline mode (Available for Unreal, Godot, Unity, Generic)
        var goldbergKey = $"{instance.AppId}_refix_goldberg";
        var goldbergStats = _ratings.TryGetValue(goldbergKey, out var gs) ? gs : new RatingData { Positive = 0, Negative = 0 };
        var isGoldbergActive = string.Equals(instance.EmulatorId, "refix_goldberg", StringComparison.OrdinalIgnoreCase);

        available.Add(new EmulatorOptionInfo
        {
            Id = "refix_goldberg",
            EmulatorId = "refix",
            Name = "ReFix Mixed (LAN + Online)",
            Mode = "goldberg",
            Description = "ReFix's own Steam emulator, no Steam client needed. Players on the same network find each other automatically and the game reaches the Internet when it needs it; with Steam installed, the overlay's Steam button adds your Steam friends to the same rooms.",
            BadgeText = "Mixed",
            PositiveVotes = goldbergStats.Positive,
            NegativeVotes = goldbergStats.Negative,
            LastWeekPositiveVotes = goldbergStats.LastWeekPositive,
            LastWeekNegativeVotes = goldbergStats.LastWeekNegative,
            IsActive = isGoldbergActive
        });

        // ReFix LAN Offline: the previous LAN build, local network only
        var lanOfflineId = ReFixEmulator.LanOfflineOptionId;
        var lanOfflineStats = _ratings.TryGetValue($"{instance.AppId}_{lanOfflineId}", out var ls) ? ls : new RatingData { Positive = 0, Negative = 0 };

        available.Add(new EmulatorOptionInfo
        {
            Id = lanOfflineId,
            EmulatorId = "refix",
            Name = "ReFix LAN Offline",
            Mode = "lanoffline",
            Description = "The previous ReFix LAN, unchanged: local network play only, no Steam client and no Steam services.",
            BadgeText = "LAN Offline",
            PositiveVotes = lanOfflineStats.Positive,
            NegativeVotes = lanOfflineStats.Negative,
            LastWeekPositiveVotes = lanOfflineStats.LastWeekPositive,
            LastWeekNegativeVotes = lanOfflineStats.LastWeekNegative,
            IsActive = ReFixEmulator.IsLanOfflineOption(instance.EmulatorId)
        });

        // Rank by ScorePercentage (descending), then PositiveVotes, then TotalVotes, preferring ReFix Mixed on ties.
        var sorted = available
            .OrderByDescending(o => o.ScorePercentage)
            .ThenByDescending(o => o.PositiveVotes)
            .ThenByDescending(o => o.TotalVotes)
            .ThenByDescending(o => string.Equals(o.Id, "refix_goldberg", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Mark the top one as recommended ONLY if it reaches the minimum threshold of 10 total votes.
        if (sorted.Count > 0 && sorted[0].TotalVotes >= 10)
        {
            sorted[0] = sorted[0] with { IsRecommended = true };
        }

        return sorted.AsReadOnly();
    }

    private async Task<CommunityStatsSnapshot?> GetCachedSnapshotAsync(CancellationToken ct)
    {
        if (!File.Exists(_snapshotPath)) return null;

        var mtimeUtc = File.GetLastWriteTimeUtc(_snapshotPath);
        lock (_snapshotLock)
        {
            if (_cachedSnapshot != null && _cachedSnapshotMtimeUtc == mtimeUtc)
                return _cachedSnapshot;
        }

        var json = await File.ReadAllTextAsync(_snapshotPath, ct).ConfigureAwait(false);
        var snapshot = JsonSerializer.Deserialize<CommunityStatsSnapshot>(json);
        if (snapshot == null) return null;

        lock (_snapshotLock)
        {
            _cachedSnapshot = snapshot;
            _cachedSnapshotMtimeUtc = mtimeUtc;
        }
        return snapshot;
    }

    private async Task FetchRemoteRatingsAsync(uint appId, CancellationToken ct)
    {
        if (appId == 0) return;

        // Read from the cached GitHub community-stats snapshot instead of querying Cloudflare on every game open.
        try
        {
            var snapshot = await GetCachedSnapshotAsync(ct).ConfigureAwait(false);
            if (snapshot?.EmulatorRatings == null || snapshot.EmulatorRatings.Count == 0) return;

            var prefix = $"{appId}_";
            foreach (var kvp in snapshot.EmulatorRatings)
            {
                if (!kvp.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

                _ratings.AddOrUpdate(kvp.Key, new RatingData
                {
                    Positive = kvp.Value.Positive,
                    Negative = kvp.Value.Negative,
                    LastWeekPositive = kvp.Value.LastWeekPositive,
                    LastWeekNegative = kvp.Value.LastWeekNegative
                }, (_, existing) => new RatingData
                {
                    Positive = Math.Max(existing.Positive, kvp.Value.Positive),
                    Negative = Math.Max(existing.Negative, kvp.Value.Negative),
                    LastWeekPositive = kvp.Value.LastWeekPositive,
                    LastWeekNegative = kvp.Value.LastWeekNegative
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Weekly community ratings snapshot read skipped: {Message}", ex.Message);
        }
    }

    /// <inheritdoc />
    public Task<bool> SubmitVoteAsync(uint appId, string optionId, bool isPositive, CancellationToken ct = default)
        => SubmitVoteAsync(appId, optionId, isPositive, emulatorVersion: null, ct);

    /// <inheritdoc />
    public async Task<bool> SubmitVoteAsync(uint appId, string optionId, bool isPositive, string? emulatorVersion, CancellationToken ct = default)
    {
        var key = $"{appId}_{optionId}";
        var normVer = string.IsNullOrWhiteSpace(emulatorVersion) ? null : emulatorVersion.Trim().TrimStart('v', 'V');

        var stats = _ratings.AddOrUpdate(
            key,
            _ =>
            {
                var created = new RatingData { Positive = isPositive ? 1 : 0, Negative = isPositive ? 0 : 1 };
                if (normVer != null)
                {
                    created.Versions = new Dictionary<string, VersionVoteData>(StringComparer.OrdinalIgnoreCase)
                    {
                        [normVer] = new VersionVoteData { Positive = isPositive ? 1 : 0, Negative = isPositive ? 0 : 1 }
                    };
                }
                return created;
            },
            (_, existing) =>
            {
                var updatedVersions = existing.Versions != null
                    ? new Dictionary<string, VersionVoteData>(existing.Versions, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, VersionVoteData>(StringComparer.OrdinalIgnoreCase);

                if (normVer != null)
                {
                    var cur = updatedVersions.TryGetValue(normVer, out var ev) ? ev : new VersionVoteData();
                    updatedVersions[normVer] = new VersionVoteData
                    {
                        Positive = isPositive ? cur.Positive + 1 : cur.Positive,
                        Negative = isPositive ? cur.Negative : cur.Negative + 1
                    };
                }

                return new RatingData
                {
                    Positive = isPositive ? existing.Positive + 1 : existing.Positive,
                    Negative = isPositive ? existing.Negative : existing.Negative + 1,
                    Versions = updatedVersions.Count > 0 ? updatedVersions : null
                };
            });

        await SaveDataAsync(ct).ConfigureAwait(false);
        _logger.LogInformation("Voted locally for {Key}: Positive={Pos}, Negative={Neg} (Ver={Ver})", key, stats.Positive, stats.Negative, normVer ?? "n/a");

        // Asynchronously post to Cloudflare Worker with circuit breaker and 24h dedup per (appId, optionId, version).
        var dedupKey = $"{appId}_{optionId}_{normVer ?? "default"}";
        if (!string.IsNullOrWhiteSpace(_workerBaseUrl) && !_circuitBreaker.IsOpen(CircuitScope))
        {
            var now = DateTimeOffset.UtcNow;
            var shouldPost = !_remoteVoteTimestamps.TryGetValue(dedupKey, out var lastSent) || (now - lastSent) >= RemoteVoteCooldown;
            if (shouldPost)
            {
                _remoteVoteTimestamps[dedupKey] = now;
                LastRemoteSyncTask = Task.Run(async () =>
                {
                    if (_circuitBreaker.IsOpen(CircuitScope))
                    {
                        _remoteVoteTimestamps.TryRemove(dedupKey, out _);
                        return;
                    }

                    using var voteCts = new CancellationTokenSource(RemoteVoteTimeout);
                    try
                    {
                        var payload = new
                        {
                            appId = appId,
                            optionId = optionId,
                            isPositive = isPositive,
                            emulatorVersion = normVer
                        };
                        var json = JsonSerializer.Serialize(payload);
                        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                        var url = $"{_workerBaseUrl.TrimEnd('/')}/vote";
                        using var resp = await _http.PostAsync(url, content, voteCts.Token).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode)
                        {
                            _logger.LogInformation("Successfully synced vote to Cloudflare Worker for AppID {AppId} ({OptionId})", appId, optionId);
                            return;
                        }

                        string? body = null;
                        if ((int)resp.StatusCode >= 500)
                        {
                            try { body = await resp.Content.ReadAsStringAsync(voteCts.Token).ConfigureAwait(false); } catch { }
                        }

                        if (WorkerCircuitBreaker.IsQuotaExhaustionResponse(resp.StatusCode, body))
                        {
                            _logger.LogWarning("Ratings worker KV limit hit (HTTP {Status}). Opening persistent circuit breaker.", (int)resp.StatusCode);
                            _circuitBreaker.TripForQuotaExhaustion(CircuitScope, resp, body);
                        }
                        else if ((int)resp.StatusCode >= 500)
                        {
                            _circuitBreaker.Trip(CircuitScope, TimeSpan.FromMinutes(30), $"HTTP {(int)resp.StatusCode}");
                        }
                    }
                    catch (Exception ex)
                    {
                        _circuitBreaker.Trip(CircuitScope, TimeSpan.FromMinutes(15), "Ratings worker unreachable or timed out");
                        _logger.LogWarning("Failed to sync vote to Cloudflare Worker: {Message}", ex.Message);
                    }
                });
            }
        }

        return true;
    }

    /// <inheritdoc />
    public bool IsCommunityTested(uint appId, IReadOnlyCollection<string> recentVersions)
        => GetCommunityVerdict(appId, recentVersions) == CommunityEmulatorVerdict.Works;

    /// <inheritdoc />
    public CommunityEmulatorVerdict GetCommunityVerdict(uint appId, IReadOnlyCollection<string> recentVersions)
    {
        if (appId == 0) return CommunityEmulatorVerdict.Unknown;

        var recentSet = recentVersions
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim().TrimStart('v', 'V'))
            .Take(5)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string prefix = $"{appId}_";
        bool anyVersionedData = false;
        int versionedPos = 0, versionedNeg = 0;
        int aggPos = 0, aggNeg = 0;

        foreach (var (key, data) in _ratings)
        {
            if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            aggPos += data.Positive;
            aggNeg += data.Negative;

            if (data.Versions != null && data.Versions.Count > 0)
            {
                anyVersionedData = true;
                foreach (var (ver, counts) in data.Versions)
                {
                    var norm = ver.Trim().TrimStart('v', 'V');
                    if (recentSet.Count == 0 || recentSet.Contains(norm))
                    {
                        versionedPos += counts.Positive;
                        versionedNeg += counts.Negative;
                    }
                }
            }
        }

        if (anyVersionedData || recentSet.Count > 0)
        {
            if ((versionedPos + versionedNeg) == 0) return CommunityEmulatorVerdict.Unknown;
            if (versionedPos > versionedNeg) return CommunityEmulatorVerdict.Works;
            if (versionedNeg > versionedPos) return CommunityEmulatorVerdict.DoesNotWork;
            return CommunityEmulatorVerdict.Unknown;
        }

        if ((aggPos + aggNeg) == 0) return CommunityEmulatorVerdict.Unknown;
        if (aggPos > aggNeg) return CommunityEmulatorVerdict.Works;
        if (aggNeg > aggPos) return CommunityEmulatorVerdict.DoesNotWork;
        return CommunityEmulatorVerdict.Unknown;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, long> _communityFetchTimestamps = new();

    /// <inheritdoc />
    public async Task<bool> IsCommunityTestedAsync(uint appId, IReadOnlyCollection<string> recentVersions, CancellationToken ct = default)
        => await GetCommunityVerdictAsync(appId, recentVersions, ct).ConfigureAwait(false) == CommunityEmulatorVerdict.Works;

    /// <inheritdoc />
    public async Task<CommunityEmulatorVerdict> GetCommunityVerdictAsync(uint appId, IReadOnlyCollection<string> recentVersions, CancellationToken ct = default)
    {
        if (appId == 0) return CommunityEmulatorVerdict.Unknown;
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!_communityFetchTimestamps.TryGetValue(appId, out long lastFetch) || (nowSec - lastFetch) > 900)
        {
            await FetchRemoteRatingsAsync(appId, ct).ConfigureAwait(false);
            _communityFetchTimestamps[appId] = nowSec;
        }
        return GetCommunityVerdict(appId, recentVersions);
    }

    /// <inheritdoc />
    public bool HasUserVoted(GameInstance instance, string optionId, string? emulatorVersion = null)
    {
        if (instance == null || string.IsNullOrWhiteSpace(optionId)) return false;
        var gameVer = GetGameVersionString(instance);
        var emuVer = emulatorVersion ?? instance.InstalledEmulatorVersion ?? "1.0";
        var voteKey = $"{instance.AppId}_{gameVer}_{optionId}_{emuVer}";
        return _userVotes.ContainsKey(voteKey);
    }

    /// <inheritdoc />
    public async Task RecordUserVoteFlagAsync(GameInstance instance, string optionId, string? emulatorVersion = null, CancellationToken ct = default)
    {
        if (instance == null || string.IsNullOrWhiteSpace(optionId)) return;
        var gameVer = GetGameVersionString(instance);
        var emuVer = emulatorVersion ?? instance.InstalledEmulatorVersion ?? "1.0";
        var voteKey = $"{instance.AppId}_{gameVer}_{optionId}_{emuVer}";
        _userVotes[voteKey] = true;
        await SaveDataAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Computes a unique version identifier for a game instance based on its ManifestIds or updated timestamp.
    /// </summary>
    public static string GetGameVersionString(GameInstance instance)
    {
        if (instance == null) return "v1";

        if (instance.Depots != null && instance.Depots.Count > 0)
        {
            var manifests = string.Join("_", instance.Depots.Select(d => d.ManifestId).Where(m => m > 0).OrderBy(m => m));
            if (!string.IsNullOrWhiteSpace(manifests))
            {
                return manifests;
            }
        }

        if (instance.UpdatedAt > DateTimeOffset.MinValue)
        {
            return instance.UpdatedAt.ToUnixTimeSeconds().ToString();
        }

        return instance.CreatedAt.ToUnixTimeSeconds().ToString();
    }

    /// <inheritdoc />
    public (int Positive, int Negative) GetRatings(uint appId, string optionId)
    {
        if (string.IsNullOrWhiteSpace(optionId)) return (0, 0);
        var key = $"{appId}_{optionId}";
        if (_ratings.TryGetValue(key, out var data))
        {
            return (data.Positive, data.Negative);
        }
        return (0, 0);
    }

    /// <inheritdoc />
    public Task ResetRatingsForEmulatorAsync(string emulatorId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public Task ResetRatingsForGameAsync(uint appId, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public Task ResetRatingsForFixAsync(uint appId, string fixId, CancellationToken ct = default)
        => Task.CompletedTask;
}
