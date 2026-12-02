using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Metadata;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Implements <see cref="IBuildResolver"/>, resolving formal and inferred game versions
/// across SteamCMD branches, community curation, and multi-provider manifest registries.
/// </summary>
public sealed class BuildResolver : IBuildResolver
{
    private readonly SteamStoreApiClient _steamClient;
    private readonly IRecommendationProvider? _curationProvider;
    private readonly IManifestRegistry _manifestRegistry;
    private readonly IDepotKeyRepository? _keyRepository;
    private readonly ILogger<BuildResolver> _logger;
    private readonly IRequestCoordinator _coordinator;
    private readonly ICacheService? _cache;

    public BuildResolver(
        SteamStoreApiClient steamClient,
        IManifestRegistry manifestRegistry,
        ILogger<BuildResolver> logger,
        IRecommendationProvider? curationProvider = null,
        IDepotKeyRepository? keyRepository = null,
        IRequestCoordinator? coordinator = null,
        ICacheService? cache = null)
    {
        _steamClient = steamClient ?? throw new ArgumentNullException(nameof(steamClient));
        _manifestRegistry = manifestRegistry ?? throw new ArgumentNullException(nameof(manifestRegistry));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _curationProvider = curationProvider;
        _keyRepository = keyRepository;
        _coordinator = coordinator ?? RequestCoordinator.Instance;
        _cache = cache;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<GameVersion>> GetAvailableVersionsAsync(uint appId, CancellationToken ct = default)
    {
        if (appId == 0) return [];

        var cacheKey = $"build_versions_{appId}_v2";
        if (_cache != null)
        {
            try
            {
                var cached = await _cache.GetAsync<List<GameVersion>>(cacheKey, ct).ConfigureAwait(false);
                if (cached != null)
                {
                    return cached;
                }
            }
            catch { }
        }

        return await _coordinator.ExecuteAsync($"build_versions_{appId}", async innerCt =>
        {
            if (_cache != null)
            {
                try
                {
                    var cached = await _cache.GetAsync<List<GameVersion>>(cacheKey, innerCt).ConfigureAwait(false);
                    if (cached != null)
                    {
                        return (IReadOnlyList<GameVersion>)cached;
                    }
                }
                catch { }
            }

            var versions = new List<GameVersion>();

            try
            {
                // 1. Query canonical SteamCMD unified info (branches, builds, and per-depot maxsize metadata)
                var unified = await _steamClient.GetAppUnifiedInfoAsync(appId, innerCt).ConfigureAwait(false);
                var steamBuilds = unified?.Builds ?? [];
                var depotEnrichment = unified?.DepotEnrichment ?? new Dictionary<uint, SteamStoreApiClient.SteamDepotMeta>();

                // 2. Discover manifests across all registered providers
                var discoveredManifests = await _manifestRegistry.DiscoverManifestsAsync(appId, innerCt).ConfigureAwait(false);

                // 3. Resolve depot keys if key repository is available
                var allDepotIds = steamBuilds.SelectMany(b => b.DepotManifests.Keys)
                    .Concat(discoveredManifests.Select(m => m.DepotId))
                    .Distinct()
                    .ToList();

                IReadOnlyDictionary<uint, string> knownKeys = _keyRepository != null
                    ? await _keyRepository.GetKeysAsync(allDepotIds, innerCt).ConfigureAwait(false)
                    : new Dictionary<uint, string>();

                // 4. Map SteamCMD builds into GameVersion snapshots
                var latestDiscoveredByDepot = discoveredManifests
                    .Where(m => m.ManifestId > 0)
                    .GroupBy(m => m.DepotId)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.ManifestId).First());

                foreach (var build in steamBuilds)
                {
                    var depots = new List<DepotVersion>();
                    var buildDepotIds = new HashSet<uint>();
                    bool isPublicBranch = string.Equals(build.BranchName, "public", StringComparison.OrdinalIgnoreCase);

                    foreach (var (depotId, manifestId) in build.DepotManifests)
                    {
                        buildDepotIds.Add(depotId);
                        var effectiveManifestId = manifestId;
                        if (effectiveManifestId == 0 && isPublicBranch && latestDiscoveredByDepot.TryGetValue(depotId, out var disc))
                        {
                            effectiveManifestId = disc.ManifestId;
                        }

                        long sizeBytes = 0;
                        if (build.DepotSizes != null && build.DepotSizes.TryGetValue(depotId, out var bSize) && bSize > 0)
                            sizeBytes = bSize;
                        else if (latestDiscoveredByDepot.TryGetValue(depotId, out var discMeta) && discMeta.SizeBytes > 0)
                            sizeBytes = discMeta.SizeBytes;
                        else if (depotEnrichment.TryGetValue(depotId, out var enrichMeta) && enrichMeta.MaxSizeBytes > 0)
                            sizeBytes = enrichMeta.MaxSizeBytes;

                        knownKeys.TryGetValue(depotId, out var key);
                        depots.Add(new DepotVersion
                        {
                            DepotId = depotId,
                            ManifestId = effectiveManifestId,
                            Name = depotEnrichment.TryGetValue(depotId, out var nMeta) && !string.IsNullOrWhiteSpace(nMeta.Name)
                                ? nMeta.Name!
                                : $"Depot {depotId}",
                            SizeBytes = sizeBytes,
                            DepotKey = key,
                            IsRecommended = true
                        });
                    }

                    // Enrich/fill depots missing from the build if present in discoveredManifests (public branch only)
                    if (isPublicBranch)
                    {
                        foreach (var (discDepotId, discManifest) in latestDiscoveredByDepot)
                        {
                            if (!buildDepotIds.Contains(discDepotId))
                            {
                                knownKeys.TryGetValue(discDepotId, out var key);
                                depots.Add(new DepotVersion
                                {
                                    DepotId = discDepotId,
                                    ManifestId = discManifest.ManifestId,
                                    Name = $"Depot {discDepotId}",
                                    SizeBytes = discManifest.SizeBytes,
                                    DepotKey = key,
                                    IsRecommended = true
                                });
                            }
                        }
                    }

                    versions.Add(new GameVersion
                    {
                        BuildId = build.BuildId,
                        BranchName = build.BranchName,
                        DisplayName = build.DisplayName,
                        UpdatedAt = build.UpdatedAt,
                        Description = build.Description,
                        Source = build.Source,
                        IsInferred = false,
                        Depots = depots.AsReadOnly()
                    });
                }

                // 5. If no formal builds returned from SteamCMD or formal builds yielded zero depot manifests with ManifestId > 0, synthesize or augment with the latest discovered provider build from discoveredManifests
                bool hasAnyValidManifest = versions.Any(v => v.Depots.Any(d => d.ManifestId > 0));
                if ((versions.Count == 0 || !hasAnyValidManifest) && discoveredManifests.Count > 0)
                {
                    var latestManifestsPerDepot = discoveredManifests
                        .GroupBy(m => m.DepotId)
                        .Select(g => g.OrderByDescending(m => m.ManifestId).First())
                        .ToList();

                    var inferredDepots = latestManifestsPerDepot.Select(m =>
                    {
                        knownKeys.TryGetValue(m.DepotId, out var key);
                        return new DepotVersion
                        {
                            DepotId = m.DepotId,
                            ManifestId = m.ManifestId,
                            Name = $"Depot {m.DepotId}",
                            SizeBytes = m.SizeBytes,
                            DepotKey = key,
                            IsRecommended = true
                        };
                    }).ToList();

                    DateTimeOffset? authenticDate = null;
                    foreach (var m in latestManifestsPerDepot)
                    {
                        if (!string.IsNullOrWhiteSpace(m.LocalCachePath))
                        {
                            var d = Downloader.SteamManifestDateHelper.GetManifestCreationDate(m.LocalCachePath);
                            if (d.HasValue && (!authenticDate.HasValue || d.Value > authenticDate.Value))
                            {
                                authenticDate = d.Value;
                            }
                        }
                    }

                    versions.Add(new GameVersion
                    {
                        BuildId = "Discovered",
                        BranchName = "public",
                        DisplayName = "Latest Discovered Provider Build",
                        UpdatedAt = authenticDate ?? DateTimeOffset.UtcNow,
                        Description = $"{latestManifestsPerDepot.Count} verified manifests discovered across providers",
                        Source = "MultiProvider",
                        IsInferred = true,
                        Depots = inferredDepots.AsReadOnly()
                    });
                }

                if (_cache != null && versions.Count > 0)
                {
                    try
                    {
                        await _cache.SetAsync(cacheKey, versions, TimeSpan.FromHours(1), innerCt).ConfigureAwait(false);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to resolve available versions for AppId {AppId}", appId);
            }

            return (IReadOnlyList<GameVersion>)versions.AsReadOnly();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<GameVersion?> ResolveRecommendedVersionAsync(uint appId, CancellationToken ct = default)
    {
        var allVersions = await GetAvailableVersionsAsync(appId, ct).ConfigureAwait(false);
        if (allVersions.Count == 0) return null;

        // 1. Check curated advice provider if available
        if (_curationProvider != null)
        {
            try
            {
                var advice = await _curationProvider.GetRecommendationAsync(appId, ct).ConfigureAwait(false);
                if (advice != null && !string.IsNullOrWhiteSpace(advice.RecommendedBuildId))
                {
                    var matching = allVersions.FirstOrDefault(v =>
                        string.Equals(v.BuildId, advice.RecommendedBuildId, StringComparison.OrdinalIgnoreCase));

                    if (matching != null)
                    {
                        return matching with { IsCurated = true };
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Curation lookup failed for AppId {AppId}; falling back to public release", appId);
            }
        }

        // 2. Fallback: return official "public" branch build
        var publicVersion = allVersions.FirstOrDefault(v =>
            string.Equals(v.BranchName, "public", StringComparison.OrdinalIgnoreCase));

        if (publicVersion != null)
        {
            return publicVersion;
        }

        // 3. Fallback: return first available version
        return allVersions.FirstOrDefault();
    }

    /// <inheritdoc />
    public async Task<GameVersion?> ResolveLatestVersionAsync(uint appId, CancellationToken ct = default)
    {
        var allVersions = await GetAvailableVersionsAsync(appId, ct).ConfigureAwait(false);
        return allVersions.FirstOrDefault(v => string.Equals(v.BranchName, "public", StringComparison.OrdinalIgnoreCase))
            ?? allVersions.FirstOrDefault();
    }

    /// <inheritdoc />
    public async Task<GameVersion?> ResolveVersionAsync(uint appId, string buildIdOrBranch, CancellationToken ct = default)
    {
        var allVersions = await GetAvailableVersionsAsync(appId, ct).ConfigureAwait(false);
        return allVersions.FirstOrDefault(v =>
            string.Equals(v.BuildId, buildIdOrBranch, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(v.BranchName, buildIdOrBranch, StringComparison.OrdinalIgnoreCase));
    }
}
