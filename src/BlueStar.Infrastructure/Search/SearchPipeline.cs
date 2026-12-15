using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Steam;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Search;

/// <summary>
/// Layered search pipeline executing ParseQuery → ResolveIntent → LocalCandidateSearch → Filter → Sort → Page → LiveEnrichment.
/// Prioritizes the local SQLite FTS5 catalog to eliminate unnecessary requests to Steam.
/// </summary>
public sealed class SearchPipeline : ISearchPipeline
{
    private readonly ILocalCatalogRepository _localRepo;
    private readonly ISteamCatalogSearchService _steamSearchService;
    private readonly IMetadataProvider? _metadataProvider;
    private readonly SteamResponseValidator _validator;
    private readonly ILogger<SearchPipeline>? _logger;

    public SearchPipeline(
        ILocalCatalogRepository localRepo,
        ISteamCatalogSearchService steamSearchService,
        SteamResponseValidator? validator = null,
        ILogger<SearchPipeline>? logger = null,
        IMetadataProvider? metadataProvider = null)
    {
        _localRepo = localRepo ?? throw new ArgumentNullException(nameof(localRepo));
        _steamSearchService = steamSearchService ?? throw new ArgumentNullException(nameof(steamSearchService));
        _validator = validator ?? new SteamResponseValidator();
        _logger = logger;
        _metadataProvider = metadataProvider;
    }

    public SearchPipeline(
        ILocalCatalogRepository localRepo,
        ISteamCatalogSearchService steamSearchService,
        IMetadataProvider? metadataProvider,
        SteamResponseValidator? validator = null,
        ILogger<SearchPipeline>? logger = null)
        : this(localRepo, steamSearchService, validator, logger, metadataProvider)
    {
    }

    /// <inheritdoc />
    public Task<SearchResponse> ExecuteAsync(SearchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (ct.IsCancellationRequested)
        {
            return Task.FromResult(SearchResponse.Empty);
        }

        return Task.Run(async () =>
        {
            try
            {
                // Stage 1: Parse Query
            var parsed = SteamQueryParser.Parse(request.RawQuery);

            // Stage 2: Intent Resolution - AppID or DepotID Mode
            if (parsed.AppId.HasValue)
            {
                return await ResolveAppIdIntentAsync(parsed.AppId.Value, request, ct).ConfigureAwait(false);
            }
            if (parsed.DepotId.HasValue)
            {
                return await ResolveDepotIdIntentAsync(parsed.DepotId.Value, request, ct).ConfigureAwait(false);
            }

            // Normalize Sort and Direction
            var (sortBase, descending) = NormalizeSort(request.SortBy, request.Descending);
            if (!SteamStoreFacets.AllowsSorting(request.Pool))
            {
                sortBase = string.Empty;
            }

            // Stage 3: Store Browsing (No keyword query entered)
            // When browsing without an active search term, query the store according to the selected pool and filters.
            if (string.IsNullOrWhiteSpace(parsed.NormalizedTerm))
            {
                return await ExecuteStoreBrowseAsync(request, sortBase, descending, ct).ConfigureAwait(false);
            }

            // Stage 4: Local Candidate Search via SQLite + FTS5
            var localQuery = new LocalCatalogQuery
            {
                Term = parsed.NormalizedTerm,
                AppTypes = request.AppTypes,
                SortBy = sortBase,
                Descending = descending,
                HasWindows = request.HasWindows,
                HasMac = request.HasMac,
                HasLinux = request.HasLinux,
                MinRatingPercent = request.MinRatingPercent,
                MaxRatingPercent = request.MaxRatingPercent,
                MaxPriceCents = request.MaxPriceCents,
                NoDrm = request.NoDrm,
                NoExternalLauncher = request.NoExternalLauncher,
                NoAntiCheat = request.NoAntiCheat,
                NoAccount = request.NoAccount,
                NoEula = request.NoEula,
                HideAdult = request.HideAdult,
                DiscountedOnly = request.DiscountedOnly,
                MaxSizeMb = request.MaxSizeMb,
                MeetsMinimum = request.MeetsMinimum,
                MeetsRecommended = request.MeetsRecommended,
                LocalRamMb = request.LocalRamMb,
                LocalVramMb = request.LocalVramMb,
                LocalCpuScore = request.LocalCpuScore,
                LocalGpuScore = request.LocalGpuScore,
                IncludedTagIds = request.IncludedTagIds?.ToList(),
                ExcludedTagIds = request.ExcludedTagIds?.ToList(),
                RestrictToAppIds = request.RestrictToAppIds?.ToList(),
                Released = ReleaseWindowFor(request.Pool, sortBase),
                Offset = request.Start,
                Limit = request.Count
            };

            var (localItems, totalCount, hiddenCount) = await _localRepo.QueryAsync(localQuery, ct).ConfigureAwait(false);

            if (totalCount > 0)
            {
                // Determine resolution type
                var resType = SearchResolutionType.FullText;
                if (!string.IsNullOrWhiteSpace(parsed.NormalizedTerm) && localItems.Count > 0)
                {
                    var top = localItems[0];
                    var termCompact = DeterministicNormalizer.ToCompactKey(parsed.NormalizedTerm);

                    if (string.Equals(top.NormalizedName, parsed.NormalizedTerm, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(top.CompactName, termCompact, StringComparison.OrdinalIgnoreCase))
                    {
                        resType = SearchResolutionType.ExactName;
                    }
                    else if (top.NormalizedName.StartsWith(parsed.NormalizedTerm, StringComparison.OrdinalIgnoreCase))
                    {
                        resType = SearchResolutionType.Prefix;
                    }
                }

                var results = localItems.Select(ToSearchResult).ToList();

                return new SearchResponse
                {
                    Items = results,
                    TotalCount = totalCount,
                    HiddenCount = hiddenCount,
                    Start = request.Start,
                    ResolutionType = resType,
                    IsFromLocalCatalog = true
                };
            }

            // Stage 5: Fallback to Steam live store search
            var fallbackRes = await ExecuteSteamFallbackSearchAsync(request, parsed.NormalizedTerm, sortBase, descending, ct).ConfigureAwait(false);
            if (hiddenCount > 0 && fallbackRes.HiddenCount < hiddenCount)
            {
                return fallbackRes with { HiddenCount = hiddenCount };
            }
            return fallbackRes;
            }
            catch (OperationCanceledException)
            {
                return SearchResponse.Empty;
            }
        }, CancellationToken.None);
    }

    private async Task<SearchResponse> ResolveAppIdIntentAsync(uint appId, SearchRequest request, CancellationToken ct)
    {
        // 1. Try local catalog first
        var localItem = await _localRepo.GetByAppIdAsync(appId, ct).ConfigureAwait(false);
        if (localItem != null)
        {
            var res = ToSearchResult(localItem);
            if (MatchesRequestFilters(res, request))
            {
                return new SearchResponse
                {
                    Items = [res],
                    TotalCount = 1,
                    Start = 0,
                    ResolutionType = SearchResolutionType.ExactAppId,
                    IsFromLocalCatalog = true
                };
            }

            return new SearchResponse
            {
                Items = [],
                TotalCount = 0,
                Start = 0,
                ResolutionType = SearchResolutionType.ExactAppId,
                IsFromLocalCatalog = true
            };
        }

        // 2. Fetch metadata from official Steam Store API via IMetadataProvider or direct HTTP
        GameMetadata? meta = null;
        if (_metadataProvider != null)
        {
            try
            {
                meta = await _metadataProvider.GetMetadataAsync(appId, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Failed to fetch metadata from IMetadataProvider for AppId {AppId}", appId);
            }
        }

        if (meta != null)
        {
            var item = CreateSearchResultFromMeta(meta);
            var catItem = CreateCatalogItemFromMeta(meta);

            _ = Task.Run(async () =>
            {
                try
                {
                    await _localRepo.UpsertAppsAsync([catItem], CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Failed to cache AppId {AppId} into local catalog", appId);
                }
            }, CancellationToken.None);

            if (MatchesRequestFilters(item, request))
            {
                return new SearchResponse
                {
                    Items = [item],
                    TotalCount = 1,
                    Start = 0,
                    ResolutionType = SearchResolutionType.ExactAppId,
                    IsFromLocalCatalog = false
                };
            }

            return new SearchResponse
            {
                Items = [],
                TotalCount = 0,
                Start = 0,
                ResolutionType = SearchResolutionType.ExactAppId,
                IsFromLocalCatalog = false
            };
        }

        // 3. If AppID lookup yielded nothing, check if this numeric ID might be a Depot ID
        var depotFallback = await ResolveDepotIdIntentAsync(appId, request, ct).ConfigureAwait(false);
        if (depotFallback.TotalCount > 0)
        {
            return depotFallback;
        }

        // 4. Final fallback to Steam catalog search service
        var steamQuery = new SteamSearchQuery
        {
            Term = appId.ToString(CultureInfo.InvariantCulture),
            RestrictToAppIds = [appId],
            Count = 1
        };

        try
        {
            var page = await _steamSearchService.SearchAsync(steamQuery, ct).ConfigureAwait(false);
            var found = page.Items.FirstOrDefault(i => i.AppId == appId);
            if (found != null)
            {
                _ = Task.Run(async () =>
                {
                    try { await _localRepo.UpsertAppsAsync([ToCatalogItem(found)], CancellationToken.None).ConfigureAwait(false); } catch { }
                }, CancellationToken.None);

                return new SearchResponse
                {
                    Items = [found],
                    TotalCount = 1,
                    Start = 0,
                    ResolutionType = SearchResolutionType.ExactAppId,
                    IsFromLocalCatalog = false
                };
            }
        }
        catch { }

        return SearchResponse.Empty;
    }

    private async Task<SearchResponse> ResolveDepotIdIntentAsync(uint depotId, SearchRequest request, CancellationToken ct)
    {
        if (depotId == 0) return SearchResponse.Empty;

        // Common Steam depot mappings:
        // 1. depotId - 1 (e.g. 731 -> 730, 401 -> 400, 481 -> 480)
        // 2. depotId - (depotId % 10) (e.g. 735 -> 730, 271591 -> 271590)
        // 3. depotId - (depotId % 100) (e.g. 1091501 -> 1091500)
        var candidates = new HashSet<uint>();
        if (depotId > 1) candidates.Add(depotId - 1);
        var base10 = depotId - (depotId % 10);
        if (base10 > 0 && base10 != depotId) candidates.Add(base10);
        var base100 = depotId - (depotId % 100);
        if (base100 > 0 && base100 != depotId) candidates.Add(base100);

        foreach (var candidateId in candidates)
        {
            // Try local catalog first
            var localItem = await _localRepo.GetByAppIdAsync(candidateId, ct).ConfigureAwait(false);
            if (localItem != null)
            {
                var res = ToSearchResult(localItem);
                if (MatchesRequestFilters(res, request))
                {
                    return new SearchResponse
                    {
                        Items = [res],
                        TotalCount = 1,
                        Start = 0,
                        ResolutionType = SearchResolutionType.ExactAppId,
                        IsFromLocalCatalog = true
                    };
                }
            }

            // Try metadata
            GameMetadata? meta = null;
            if (_metadataProvider != null)
            {
                try { meta = await _metadataProvider.GetMetadataAsync(candidateId, ct).ConfigureAwait(false); } catch { }
            }

            if (meta != null)
            {
                var item = CreateSearchResultFromMeta(meta);
                var catItem = CreateCatalogItemFromMeta(meta);

                _ = Task.Run(async () =>
                {
                    try { await _localRepo.UpsertAppsAsync([catItem], CancellationToken.None).ConfigureAwait(false); } catch { }
                }, CancellationToken.None);

                if (MatchesRequestFilters(item, request))
                {
                    return new SearchResponse
                    {
                        Items = [item],
                        TotalCount = 1,
                        Start = 0,
                        ResolutionType = SearchResolutionType.ExactAppId,
                        IsFromLocalCatalog = false
                    };
                }
            }
        }

        return SearchResponse.Empty;
    }

    private static SearchResult CreateSearchResultFromMeta(GameMetadata meta)
    {
        bool hasWin = meta.Platforms.Count == 0 || meta.Platforms.Any(p => p.Contains("win", StringComparison.OrdinalIgnoreCase));
        bool hasMac = meta.Platforms.Any(p => p.Contains("mac", StringComparison.OrdinalIgnoreCase) || p.Contains("osx", StringComparison.OrdinalIgnoreCase));
        bool hasLin = meta.Platforms.Any(p => p.Contains("lin", StringComparison.OrdinalIgnoreCase) || p.Contains("steamos", StringComparison.OrdinalIgnoreCase));

        return new SearchResult
        {
            AppId = meta.AppId,
            Name = meta.Name,
            AppType = "Game",
            HeaderImageUrl = meta.HeaderImageUrl ?? $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{meta.AppId}/header.jpg",
            ReleaseDateText = meta.ReleaseDate,
            HasWindows = hasWin,
            HasMac = hasMac,
            HasLinux = hasLin,
            IsAvailable = true
        };
    }

    private static CatalogAppItem CreateCatalogItemFromMeta(GameMetadata meta)
    {
        bool hasWin = meta.Platforms.Count == 0 || meta.Platforms.Any(p => p.Contains("win", StringComparison.OrdinalIgnoreCase));
        bool hasMac = meta.Platforms.Any(p => p.Contains("mac", StringComparison.OrdinalIgnoreCase) || p.Contains("osx", StringComparison.OrdinalIgnoreCase));
        bool hasLin = meta.Platforms.Any(p => p.Contains("lin", StringComparison.OrdinalIgnoreCase) || p.Contains("steamos", StringComparison.OrdinalIgnoreCase));

        return new CatalogAppItem
        {
            AppId = meta.AppId,
            Name = meta.Name,
            NormalizedName = DeterministicNormalizer.Normalize(meta.Name),
            CompactName = DeterministicNormalizer.ToCompactKey(meta.Name),
            HeaderImageUrl = meta.HeaderImageUrl,
            ReleaseDateText = meta.ReleaseDate,
            HasWindows = hasWin,
            HasMac = hasMac,
            HasLinux = hasLin,
            LastModified = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };
    }

    private async Task<SearchResponse> ExecuteStoreBrowseAsync(
        SearchRequest request, string sortBase, bool descending, CancellationToken ct)
    {
        var isCuratedPool = !string.IsNullOrWhiteSpace(request.Pool) &&
                            !string.Equals(request.Pool, "all", StringComparison.OrdinalIgnoreCase);

        // If general explore (pool is "all" or null), prioritize the local catalog candidate universe
        // whenever the local catalog has indexed apps.
        if (!isCuratedPool)
        {
            var completeness = await _localRepo.GetCompletenessAsync(ct).ConfigureAwait(false);
            if (completeness.IsAuthoritative)
            {
                var localBrowseQuery = new LocalCatalogQuery
                {
                    Term = null,
                    AppTypes = request.AppTypes,
                    SortBy = sortBase,
                    Descending = descending,
                    HasWindows = request.HasWindows,
                    HasMac = request.HasMac,
                    HasLinux = request.HasLinux,
                    MinRatingPercent = request.MinRatingPercent,
                    MaxRatingPercent = request.MaxRatingPercent,
                    MaxPriceCents = request.MaxPriceCents,
                    NoDrm = request.NoDrm,
                    NoExternalLauncher = request.NoExternalLauncher,
                    NoAntiCheat = request.NoAntiCheat,
                    NoAccount = request.NoAccount,
                    NoEula = request.NoEula,
                    HideAdult = request.HideAdult,
                    DiscountedOnly = request.DiscountedOnly,
                    MaxSizeMb = request.MaxSizeMb,
                    MeetsMinimum = request.MeetsMinimum,
                    MeetsRecommended = request.MeetsRecommended,
                    LocalRamMb = request.LocalRamMb,
                    LocalVramMb = request.LocalVramMb,
                    LocalCpuScore = request.LocalCpuScore,
                    LocalGpuScore = request.LocalGpuScore,
                    IncludedTagIds = request.IncludedTagIds?.ToList(),
                    ExcludedTagIds = request.ExcludedTagIds?.ToList(),
                    ReplayabilityTagIds = request.ReplayabilityTagIds?.ToList(),
                    RestrictToAppIds = request.RestrictToAppIds?.ToList(),
                    Released = ReleaseWindowFor(request.Pool, sortBase),
                    Offset = request.Start,
                    Limit = request.Count
                };

                var (localBrowseItems, totalLocalCount, localBrowseHiddenCount) = await _localRepo.QueryAsync(localBrowseQuery, ct).ConfigureAwait(false);
                if (totalLocalCount > 0)
                {
                    return new SearchResponse
                    {
                        Items = localBrowseItems.Select(ToSearchResult).ToList(),
                        TotalCount = totalLocalCount,
                        HiddenCount = localBrowseHiddenCount,
                        Start = request.Start,
                        ResolutionType = SearchResolutionType.FullText,
                        IsFromLocalCatalog = true
                    };
                }
            }
        }

        // Curated pools (popularnew, globaltopsellers, comingsoon) have their own intrinsic Steam ranking.
        // Sending sort_by to Steam on curated lists breaks them (e.g. popularnew returns 2006-2017 games, or comingsoon breaks).
        // Therefore, for curated lists we fetch the natural pool and apply any user-selected sort locally.
        // For general catalog browsing (request.Pool == "all" or null), we pass the sort token directly to Steam.
        string steamSort = string.Empty;
        if (!isCuratedPool && !string.IsNullOrEmpty(sortBase))
        {
            steamSort = SteamStoreFacets.ComposeSort(sortBase, descending);
        }

        var steamQuery = BuildSteamQuery(request, null, steamSort);

        try
        {
            var page = await _steamSearchService.SearchAsync(steamQuery, ct).ConfigureAwait(false);

            // Anomaly validation using actual payload
            var validation = _validator.ValidateResponse(steamQuery, page.RawPayload ?? string.Empty, page.Items, page.TotalCount);
            if (request.MaxSizeMb is > 0 && page.Items.Count > 0)
            {
                foreach (var item in page.Items)
                {
                    if (item.EstimatedSizeBytes is > 0 || item.AppId == 0) continue;
                    var catalogItem = await _localRepo.GetByAppIdAsync(item.AppId, ct).ConfigureAwait(false);
                    if (catalogItem?.StorageMb is > 0)
                    {
                        item.EstimatedSizeBytes = catalogItem.StorageMb.Value * 1024L * 1024L;
                    }
                }
            }
            IReadOnlyList<SearchResult> items = ApplyReleaseWindow(
                page.Items.Where(i => MatchesRequestFilters(i, request)).ToList(),
                ReleaseWindowFor(request.Pool, sortBase));

            // When browsing "popularnew" (Popular new releases), filter out legacy releases
            // so games released years ago (e.g. Brawlhalla from 2017, Warframe from 2013) are never presented as "new releases".
            if (string.Equals(request.Pool, "popularnew", StringComparison.OrdinalIgnoreCase))
            {
                var cutoff = DateTime.UtcNow.AddDays(-365);
                items = items.Where(i =>
                {
                    var dt = ParseReleaseDate(i.ReleaseDateText);
                    if (dt == null) return true; // keep upcoming/unreleased items
                    return dt.Value >= cutoff;
                }).ToList();
            }

            if (SteamStoreFacets.IsHiddenGemsSort(sortBase) && items.Count > 1)
            {
                items = items
                    .OrderByDescending(ComputeHiddenGemScore)
                    .ToList();
            }

            if (validation.RequiresLocalSortFallback)
            {
                var localBrowseQuery = new LocalCatalogQuery
                {
                    Term = null,
                    AppTypes = request.AppTypes,
                    SortBy = sortBase,
                    Descending = descending,
                    HasWindows = request.HasWindows,
                    HasMac = request.HasMac,
                    HasLinux = request.HasLinux,
                    MinRatingPercent = request.MinRatingPercent,
                    MaxRatingPercent = request.MaxRatingPercent,
                    MaxPriceCents = request.MaxPriceCents,
                    NoDrm = request.NoDrm,
                    NoExternalLauncher = request.NoExternalLauncher,
                    HideAdult = request.HideAdult,
                    DiscountedOnly = request.DiscountedOnly,
                    MaxSizeMb = request.MaxSizeMb,
                    MeetsMinimum = request.MeetsMinimum,
                    MeetsRecommended = request.MeetsRecommended,
                    LocalRamMb = request.LocalRamMb,
                    LocalVramMb = request.LocalVramMb,
                    LocalCpuScore = request.LocalCpuScore,
                    LocalGpuScore = request.LocalGpuScore,
                    IncludedTagIds = request.IncludedTagIds?.ToList(),
                    ExcludedTagIds = request.ExcludedTagIds?.ToList(),
                    ReplayabilityTagIds = request.ReplayabilityTagIds?.ToList(),
                    RestrictToAppIds = request.RestrictToAppIds?.ToList(),
                    Released = ReleaseWindowFor(request.Pool, sortBase),
                    Offset = request.Start,
                    Limit = request.Count
                };

                var (localSortedItems, totalLocalCount, localSortedHiddenCount) = await _localRepo.QueryAsync(localBrowseQuery, ct).ConfigureAwait(false);
                if (totalLocalCount > 0)
                {
                    return new SearchResponse
                    {
                        Items = localSortedItems.Select(ToSearchResult).ToList(),
                        TotalCount = totalLocalCount,
                        HiddenCount = localSortedHiddenCount,
                        Start = request.Start,
                        ResolutionType = SearchResolutionType.FullText,
                        IsFromLocalCatalog = true,
                        AnomalyDetected = validation.Description
                    };
                }
            }

            if (!string.IsNullOrEmpty(sortBase))
            {
                items = ApplyLocalSort(items, sortBase, descending, request.RestrictToAppIds);
            }

            // Pre-fill catalog enrichment data into Steam results (DRM, DLC, tags, price, reviews, date)
            await MergeFromCatalogAsync(items.ToList(), ct).ConfigureAwait(false);

            // Background caching
            if (items.Count > 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _localRepo.UpsertAppsAsync(items.Select(ToCatalogItem), CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogDebug(ex, "Background upsert of browse items failed");
                    }
                }, CancellationToken.None);
            }

            if (items.Count > 0 || page.TotalCount > 0)
            {
                return new SearchResponse
                {
                    Items = items,
                    TotalCount = page.TotalCount,
                    Start = request.Start,
                    ResolutionType = SearchResolutionType.FallbackSteam,
                    IsFromLocalCatalog = false,
                    AnomalyDetected = validation.Anomaly != SteamAnomalyType.None ? validation.Description : null
                };
            }
        }
        catch (OperationCanceledException)
        {
            return SearchResponse.Empty;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Steam store browse request failed; attempting fallback to local catalog");
        }

        // Fallback to local SQLite catalog if Steam is offline or returned empty
        var localQuery = new LocalCatalogQuery
        {
            Term = null,
            AppTypes = request.AppTypes,
            SortBy = sortBase,
            Descending = descending,
            HasWindows = request.HasWindows,
            HasMac = request.HasMac,
            HasLinux = request.HasLinux,
            MinRatingPercent = request.MinRatingPercent,
            MaxRatingPercent = request.MaxRatingPercent,
            MaxPriceCents = request.MaxPriceCents,
            NoDrm = request.NoDrm,
            NoExternalLauncher = request.NoExternalLauncher,
            NoAntiCheat = request.NoAntiCheat,
            NoAccount = request.NoAccount,
            NoEula = request.NoEula,
            HideAdult = request.HideAdult,
            DiscountedOnly = request.DiscountedOnly,
            IncludedTagIds = request.IncludedTagIds?.ToList(),
            ExcludedTagIds = request.ExcludedTagIds?.ToList(),
            RestrictToAppIds = request.RestrictToAppIds?.ToList(),
            Released = ReleaseWindowFor(request.Pool, sortBase),
            Offset = request.Start,
            Limit = request.Count
        };

        var (localFallbackItems, totalFallbackCount, localFallbackHiddenCount) = await _localRepo.QueryAsync(localQuery, ct).ConfigureAwait(false);
        return new SearchResponse
        {
            Items = localFallbackItems.Select(ToSearchResult).ToList(),
            TotalCount = totalFallbackCount,
            HiddenCount = localFallbackHiddenCount,
            Start = request.Start,
            ResolutionType = SearchResolutionType.FullText,
            IsFromLocalCatalog = true
        };
    }

    private async Task<SearchResponse> ExecuteSteamFallbackSearchAsync(
        SearchRequest request, string? term, string sortBase, bool descending, CancellationToken ct)
    {
        var steamSort = SteamStoreFacets.ComposeSort(sortBase, descending);
        var steamQuery = BuildSteamQuery(request, term, steamSort);

        try
        {
            var page = await _steamSearchService.SearchAsync(steamQuery, ct).ConfigureAwait(false);
            var validation = _validator.ValidateResponse(steamQuery, page.RawPayload ?? string.Empty, page.Items, page.TotalCount);
            var items = ApplyReleaseWindow(
                page.Items.Where(i => MatchesRequestFilters(i, request)).ToList(),
                ReleaseWindowFor(request.Pool, sortBase)).ToList();
            int hiddenCount = Math.Max(0, page.Items.Count - items.Count);

            // Pre-fill catalog enrichment data into Steam results (DRM, DLC, tags, price, reviews, date)
            await MergeFromCatalogAsync(items, ct).ConfigureAwait(false);

            // Cache discovered games in local SQLite catalog
            if (items.Count > 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _localRepo.UpsertAppsAsync(items.Select(ToCatalogItem), CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogDebug(ex, "Background upsert of Steam search results failed");
                    }
                }, CancellationToken.None);
            }

            if (validation.RequiresLocalSortFallback)
            {
                var localQuery = new LocalCatalogQuery
                {
                    Term = term,
                    AppTypes = request.AppTypes,
                    SortBy = sortBase,
                    Descending = descending,
                    HasWindows = request.HasWindows,
                    HasMac = request.HasMac,
                    HasLinux = request.HasLinux,
                    MinRatingPercent = request.MinRatingPercent,
                    MaxRatingPercent = request.MaxRatingPercent,
                    MaxPriceCents = request.MaxPriceCents,
                    NoDrm = request.NoDrm,
                    NoExternalLauncher = request.NoExternalLauncher,
                    NoAntiCheat = request.NoAntiCheat,
                    NoAccount = request.NoAccount,
                    NoEula = request.NoEula,
                    HideAdult = request.HideAdult,
                    DiscountedOnly = request.DiscountedOnly,
                    MaxSizeMb = request.MaxSizeMb,
                    MeetsMinimum = request.MeetsMinimum,
                    MeetsRecommended = request.MeetsRecommended,
                    LocalRamMb = request.LocalRamMb,
                    LocalVramMb = request.LocalVramMb,
                    LocalCpuScore = request.LocalCpuScore,
                    LocalGpuScore = request.LocalGpuScore,
                    IncludedTagIds = request.IncludedTagIds?.ToList(),
                    ExcludedTagIds = request.ExcludedTagIds?.ToList(),
                    ReplayabilityTagIds = request.ReplayabilityTagIds?.ToList(),
                    RestrictToAppIds = request.RestrictToAppIds?.ToList(),
                    Released = ReleaseWindowFor(request.Pool, sortBase),
                    Offset = request.Start,
                    Limit = request.Count
                };

                var (localSortedItems, totalLocalCount, localSortedHiddenCount) = await _localRepo.QueryAsync(localQuery, ct).ConfigureAwait(false);
                if (totalLocalCount > 0)
                {
                    return new SearchResponse
                    {
                        Items = localSortedItems.Select(ToSearchResult).ToList(),
                        TotalCount = totalLocalCount,
                        HiddenCount = localSortedHiddenCount,
                        Start = request.Start,
                        ResolutionType = SearchResolutionType.FullText,
                        IsFromLocalCatalog = true,
                        AnomalyDetected = validation.Description
                    };
                }
            }

            if (!string.IsNullOrEmpty(sortBase))
            {
                items = ApplyLocalSort(items, sortBase, descending, request.RestrictToAppIds).ToList();
            }

            return new SearchResponse
            {
                Items = items,
                TotalCount = page.TotalCount,
                HiddenCount = hiddenCount,
                Start = request.Start,
                ResolutionType = SearchResolutionType.FallbackSteam,
                IsFromLocalCatalog = false,
                AnomalyDetected = validation.Anomaly != SteamAnomalyType.None ? validation.Description : null
            };
        }
        catch (OperationCanceledException)
        {
            return SearchResponse.Empty;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Steam fallback search failed for term: {Term}", term);
            return SearchResponse.Empty;
        }
    }

    /// <summary>
    /// Merges locally-cached enrichment data (DRM, DLC, tags, price, reviews, release date)
    /// into Steam-sourced <see cref="SearchResult"/> items, avoiding redundant <c>appdetails</c>
    /// HTTP calls for apps the catalog already knows about.
    /// </summary>
    /// <remarks>
    /// A single <see cref="LocalCatalogQuery"/> restricted to the result AppIds retrieves all
    /// matching rows in one round-trip. Any field already populated on the Steam result is
    /// preserved; only missing / unknown data is filled in from the catalog row.
    /// Items whose <c>is_enriched</c> flag is set in the catalog get <see cref="SearchResult.IsEnriched"/>
    /// set to <c>true</c>, which tells <c>QueueEnrichment</c> to skip them.
    /// </remarks>
    private async Task MergeFromCatalogAsync(
        IReadOnlyList<SearchResult> results,
        CancellationToken ct)
    {
        if (results.Count == 0) return;

        try
        {
            var restrictToIds = results.Select(r => r.AppId).ToList();
            var query = new LocalCatalogQuery
            {
                RestrictToAppIds = restrictToIds,
                Limit = results.Count + 10
            };

            var (catalogItems, _, _) = await _localRepo.QueryAsync(query, ct).ConfigureAwait(false);
            if (catalogItems.Count == 0) return;

            var byId = new Dictionary<uint, CatalogAppItem>(catalogItems.Count);
            foreach (var item in catalogItems)
                byId[item.AppId] = item;

            foreach (var result in results)
            {
                if (!byId.TryGetValue(result.AppId, out var cat)) continue;

                // Tags — only apply when Steam search didn't include them
                if ((result.TagIds == null || result.TagIds.Count == 0) && cat.TagIds.Count > 0)
                    result.TagIds = cat.TagIds;

                // NSFW flag
                if (!result.IsNsfw && cat.IsNsfw)
                    result.IsNsfw = true;

                // Reviews
                if (!result.ReviewPercent.HasValue && cat.ReviewPercent.HasValue)
                {
                    result.ReviewPercent = cat.ReviewPercent;
                    result.ReviewSummary = cat.ReviewPercent.HasValue
                        ? RatingEngine.GetReviewSummary(cat.ReviewPercent.Value, cat.ReviewCount ?? 100)
                        : null;
                }

                // Price — catalog stores "Free" for f2p; skip for paid (null = unknown regional price)
                if (string.IsNullOrWhiteSpace(result.PriceText) && !string.IsNullOrWhiteSpace(cat.PriceText))
                    result.PriceText = cat.PriceText;
                if (!result.PriceCents.HasValue && cat.PriceCents.HasValue)
                    result.PriceCents = cat.PriceCents;

                // Release date
                if (string.IsNullOrWhiteSpace(result.ReleaseDateText) && !string.IsNullOrWhiteSpace(cat.ReleaseDateText))
                    result.ReleaseDateText = cat.ReleaseDateText;
                if (!result.ReleaseDateUtc.HasValue && cat.ReleaseDateUtc.HasValue)
                    result.ReleaseDateUtc = cat.ReleaseDateUtc;

                // DRM / launcher / anti-cheat / account / EULA / DLC — always apply from catalog
                if (!string.IsNullOrWhiteSpace(cat.DrmName))
                {
                    result.HasDrm = true;
                    result.DrmName = cat.DrmName;
                }
                else if (cat.HasDrm)
                {
                    result.HasDrm = true;
                }

                if (!string.IsNullOrWhiteSpace(cat.LauncherName))
                {
                    result.HasExternalLauncher = true;
                    result.LauncherName = cat.LauncherName;
                }

                if (!string.IsNullOrWhiteSpace(cat.AntiCheatName))
                {
                    result.HasAntiCheat = true;
                    result.AntiCheatName = cat.AntiCheatName;
                }

                if (!string.IsNullOrWhiteSpace(cat.AccountName))
                {
                    result.HasAccount = true;
                    result.AccountName = cat.AccountName;
                }

                if (!string.IsNullOrWhiteSpace(cat.EulaName))
                {
                    result.HasEula = true;
                    result.EulaName = cat.EulaName;
                }

                if (cat.DlcCount > 0 && (result.DlcCount ?? 0) == 0)
                    result.DlcCount = cat.DlcCount;

                // Mark as fully enriched so the enrichment queue skips this item
                result.IsEnriched = true;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "MergeFromCatalogAsync failed; Steam-sourced results will proceed without catalog pre-fill");
        }
    }
    private static (string SortBase, bool Descending) NormalizeSort(string? sortBy, bool descending)
    {
        var s = (sortBy ?? string.Empty).Trim();
        if (s.EndsWith("_DESC", StringComparison.OrdinalIgnoreCase))
        {
            return (s[..^5], true);
        }
        if (s.EndsWith("_ASC", StringComparison.OrdinalIgnoreCase))
        {
            return (s[..^4], false);
        }
        return (s, descending);
    }

    private static SteamSearchQuery BuildSteamQuery(SearchRequest request, string? term, string sortBy)
    {
        var facets = new Dictionary<SteamFacetOption, FacetState>();

        if (request.Facets != null)
        {
            foreach (var (k, v) in request.Facets)
            {
                if (k.Kind is not (SteamFacetKind.StoreList or SteamFacetKind.LocalPostFilter or SteamFacetKind.LocalRequirements))
                {
                    facets[k] = v;
                }
            }
        }

        if (request.IncludedTagIds != null)
        {
            foreach (var tagId in request.IncludedTagIds)
            {
                facets[new SteamFacetOption(SteamFacetKind.Tag, tagId.ToString(CultureInfo.InvariantCulture), "")] = FacetState.Include;
            }
        }

        if (request.ExcludedTagIds != null)
        {
            foreach (var tagId in request.ExcludedTagIds)
            {
                facets[new SteamFacetOption(SteamFacetKind.Tag, tagId.ToString(CultureInfo.InvariantCulture), "")] = FacetState.Exclude;
            }
        }

        if (request.HasWindows == true)
            facets[new SteamFacetOption(SteamFacetKind.Os, "win", "Windows")] = FacetState.Include;
        if (request.HasMac == true)
            facets[new SteamFacetOption(SteamFacetKind.Os, "mac", "macOS")] = FacetState.Include;
        if (request.HasLinux == true)
            facets[new SteamFacetOption(SteamFacetKind.Os, "linux", "Linux")] = FacetState.Include;
        if (request.DiscountedOnly == true)
            facets[new SteamFacetOption(SteamFacetKind.Toggle, "specials", "Specials")] = FacetState.Include;

        var storeList = string.Equals(request.Pool, "all", StringComparison.OrdinalIgnoreCase) ? null : request.Pool;

        return new SteamSearchQuery
        {
            Term = term,
            AppTypes = request.AppTypes,
            SortBy = sortBy,
            StoreList = storeList,
            Start = request.Start,
            Count = request.Count,
            Facets = facets,
            RestrictToAppIds = request.RestrictToAppIds
        };
    }

    public static DateTime? ParseReleaseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();

        // 1. Standard DateTime parsing
        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return dt;
        if (DateTime.TryParse(trimmed, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out dt)) return dt;
        if (DateTime.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.None, out dt)) return dt;

        // 2. Quarters: "Q1 2027", "2027 Q2", "1Q 2026", "Q4 2026"
        var qMatch = System.Text.RegularExpressions.Regex.Match(trimmed, @"(?:Q([1-4])\s*(\d{4})|(\d{4})\s*Q([1-4])|([1-4])Q\s*(\d{4}))", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (qMatch.Success)
        {
            var qStr = qMatch.Groups[1].Success ? qMatch.Groups[1].Value : (qMatch.Groups[4].Success ? qMatch.Groups[4].Value : qMatch.Groups[5].Value);
            var yStr = qMatch.Groups[2].Success ? qMatch.Groups[2].Value : (qMatch.Groups[3].Success ? qMatch.Groups[3].Value : qMatch.Groups[6].Value);
            if (int.TryParse(qStr, out var quarter) && int.TryParse(yStr, out var qYear))
            {
                var month = quarter switch { 1 => 1, 2 => 4, 3 => 7, 4 => 10, _ => 1 };
                return new DateTime(qYear, month, 1, 0, 0, 0, DateTimeKind.Utc);
            }
        }

        // 3. Seasons: "Spring 2027", "Fall 2026", "Primavera 2026"
        var seasonMatch = System.Text.RegularExpressions.Regex.Match(trimmed, @"\b(Spring|Summer|Fall|Autumn|Winter|Primavera|Verano|Otoño|Invierno)\s*(\d{4})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (seasonMatch.Success && int.TryParse(seasonMatch.Groups[2].Value, out var sYear))
        {
            var season = seasonMatch.Groups[1].Value.ToLowerInvariant();
            var month = season switch
            {
                "spring" or "primavera" => 3,
                "summer" or "verano" => 6,
                "fall" or "autumn" or "otoño" => 9,
                "winter" or "invierno" => 12,
                _ => 1
            };
            return new DateTime(sYear, month, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        // 4. Early / Mid / Late + Year: "Late 2026", "Early 2027"
        var modifierMatch = System.Text.RegularExpressions.Regex.Match(trimmed, @"\b(Early|Mid|Late)\s*(\d{4})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (modifierMatch.Success && int.TryParse(modifierMatch.Groups[2].Value, out var mYear))
        {
            var mod = modifierMatch.Groups[1].Value.ToLowerInvariant();
            var month = mod switch { "early" => 2, "mid" => 6, "late" => 10, _ => 1 };
            return new DateTime(mYear, month, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        // 5. Month and Year: "October 2026", "Nov 2027"
        var myMatch = System.Text.RegularExpressions.Regex.Match(trimmed, @"\b(January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[,\s]+(\d{4})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (myMatch.Success && DateTime.TryParse(myMatch.Value, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var myDt))
        {
            return myDt;
        }

        // 6. Year alone: "2026", "2027"
        var match = System.Text.RegularExpressions.Regex.Match(trimmed, @"\b(19\d\d|20\d\d)\b");
        if (match.Success && int.TryParse(match.Value, out var plainYear))
        {
            return new DateTime(plainYear, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        return null;
    }

    private static decimal ParsePrice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return decimal.MaxValue;
        var lower = text.ToLowerInvariant();
        if (lower.Contains("free") || lower.Contains("gratis") || lower == "$0" || lower == "$0.00" || lower == "0€") return 0m;

        var sb = new System.Text.StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsDigit(ch) || ch == '.' || ch == ',') sb.Append(ch);
        }
        var cleaned = sb.ToString();
        if (string.IsNullOrWhiteSpace(cleaned)) return decimal.MaxValue;

        if (cleaned.Contains(',') && cleaned.Contains('.'))
        {
            if (cleaned.IndexOf(',') < cleaned.IndexOf('.')) cleaned = cleaned.Replace(",", "");
            else cleaned = cleaned.Replace(".", "").Replace(',', '.');
        }
        else if (cleaned.Contains(','))
        {
            cleaned = cleaned.Replace(',', '.');
        }

        return decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out var price) ? price : decimal.MaxValue;
    }

    /// <summary>
    /// Which games a query may show, by release: Coming soon never shows a game that is already out, and
    /// sorting by release date outside Coming soon never shows one that is not out yet.
    /// </summary>
    /// <returns>true: released only. false: unreleased only. null: no restriction.</returns>
    public static bool? ReleaseWindowFor(string? pool, string? sortBase)
    {
        if (string.Equals(pool, "comingsoon", StringComparison.OrdinalIgnoreCase)) return false;
        return string.Equals(sortBase, "Released", StringComparison.OrdinalIgnoreCase) ? true : null;
    }

    private static readonly System.Text.RegularExpressions.Regex DayOfMonthToken =
        new(@"(?<![\dQq])\d{1,2}(?![\dQq])", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Whether a game is already out on <paramref name="nowUtc"/>. A date with a day ("Nov 9, 2026") is exact. Steam
    /// gives upcoming games approximate dates ("Q1 2026", "Nov 2026", "2026", "Coming soon"), so one of those counts as
    /// out only once its year is over, and text with no date at all never does.
    /// </summary>
    public static bool IsReleased(string? releaseDateText, long? releaseDateUtc, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(releaseDateText))
        {
            return releaseDateUtc is > 0 && DateTimeOffset.FromUnixTimeSeconds(releaseDateUtc.Value).UtcDateTime <= nowUtc;
        }

        var date = ParseReleaseDate(releaseDateText);
        if (date == null) return false;

        return DayOfMonthToken.IsMatch(releaseDateText)
            ? date.Value.Date <= nowUtc.Date
            : date.Value.Year < nowUtc.Year;
    }

    private static IReadOnlyList<SearchResult> ApplyReleaseWindow(IReadOnlyList<SearchResult> items, bool? released)
    {
        if (released == null || items.Count == 0) return items;
        var now = DateTime.UtcNow;
        return items.Where(i => IsReleased(i.ReleaseDateText, i.ReleaseDateUtc, now) == released.Value).ToList();
    }

    /// <param name="downloadsRank">AppIds in community-downloads order, used by the Downloads sort.</param>
    public static IReadOnlyList<SearchResult> ApplyLocalSort(IReadOnlyList<SearchResult> items, string sortBase, bool descending,
        IReadOnlyCollection<uint>? downloadsRank = null)
    {
        if (items.Count <= 1 || string.IsNullOrWhiteSpace(sortBase)) return items;

        if (SteamStoreFacets.IsDownloadsSort(sortBase))
        {
            if (downloadsRank is not { Count: > 0 }) return items;
            var position = downloadsRank.Select((id, index) => (id, index))
                .GroupBy(p => p.id).ToDictionary(g => g.Key, g => g.First().index);
            return items.OrderBy(i => position.TryGetValue(i.AppId, out var at) ? at : int.MaxValue).ToList();
        }

        var key = sortBase.ToLowerInvariant();
        return key switch
        {
            "name" => descending
                ? items.OrderByDescending(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(i => i.AppId).ToList()
                : items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.AppId).ToList(),
            "reviews" => descending
                ? items.OrderByDescending(i => Math.Min(i.ReviewPercent ?? 0, 99)).ThenByDescending(i => i.ReviewCount ?? 0).ThenByDescending(i => i.MatchedTagCount).ThenByDescending(i => i.AppId).ToList()
                : items.OrderBy(i => Math.Min(i.ReviewPercent ?? 100, 99)).ThenBy(i => i.ReviewCount ?? 0).ThenBy(i => i.MatchedTagCount).ThenBy(i => i.AppId).ToList(),
            "hiddengems" => items
                .OrderByDescending(ComputeHiddenGemScore)
                .ThenByDescending(i => i.AppId)
                .ToList(),
            "appid" => descending
                ? items.OrderByDescending(i => i.AppId).ToList()
                : items.OrderBy(i => i.AppId).ToList(),
            "price" => descending
                ? items.Select(i => (Item: i, Price: ParsePrice(i.PriceText), Date: ParseReleaseDate(i.ReleaseDateText)))
                       .OrderByDescending(p => p.Price)
                       .ThenByDescending(p => p.Date.HasValue)
                       .ThenByDescending(p => p.Date)
                       .ThenByDescending(p => p.Item.AppId)
                       .Select(p => p.Item).ToList()
                : items.Select(i => (Item: i, Price: ParsePrice(i.PriceText), Date: ParseReleaseDate(i.ReleaseDateText)))
                       .OrderBy(p => p.Price)
                       .ThenByDescending(p => p.Date.HasValue)
                       .ThenByDescending(p => p.Date)
                       .ThenBy(p => p.Item.AppId)
                       .Select(p => p.Item).ToList(),
            "discount" => descending
                ? items.OrderByDescending(i => i.DiscountPercent).ThenByDescending(i => i.AppId).ToList()
                : items.OrderBy(i => i.DiscountPercent).ThenBy(i => i.AppId).ToList(),
            "released" => descending
                ? items.Select(i => (Item: i, Date: ParseReleaseDate(i.ReleaseDateText)))
                       .OrderByDescending(p => p.Date.HasValue) // Confirmed dates first, TBA/null at the end
                       .ThenByDescending(p => p.Date)
                       .ThenByDescending(p => p.Item.AppId)
                       .Select(p => p.Item).ToList()
                : items.Select(i => (Item: i, Date: ParseReleaseDate(i.ReleaseDateText)))
                       .OrderByDescending(p => p.Date.HasValue) // Confirmed dates first, TBA/null at the end
                       .ThenBy(p => p.Date)
                       .ThenBy(p => p.Item.AppId)
                       .Select(p => p.Item).ToList(),
            "deckcompatdate" or "deck" => descending
                ? items.OrderByDescending(i => i.DeckCompatibility ?? string.Empty).ThenByDescending(i => i.AppId).ToList()
                : items.OrderBy(i => i.DeckCompatibility ?? string.Empty).ThenBy(i => i.AppId).ToList(),
            _ => items
        };
    }

    private static readonly int[] DefaultReplayabilityTagIds =
    [
        1716,    // Roguelike
        3959,    // Roguelite
        42804,   // Action Roguelike
        1091588, // Roguelike Deckbuilder
        1759,    // Perma Death
        5125,    // Procedural Generation
        3810,    // Sandbox
        1662,    // Survival
        4711,    // Replay Value
        1669,    // Moddable
        9,       // Strategy
        1685,    // Co-op
        3843     // Online Co-Op
    ];

    internal static double ComputeHiddenGemScore(SearchResult item)
    {
        double pct = Math.Min(item.ReviewPercent ?? 0, 99);
        int cnt = item.ReviewCount ?? 0;

        // Hidden gems require genuinely strong reviews (>=80%), real signal (not 1-2 fake votes),
        // without being an ultra-mainstream blockbusters (>25k reviews), and boost high-replayability games.
        double band = (pct >= 85 && cnt is >= 30 and <= 8000) ? 3.0
                    : (pct >= 80 && cnt is >= 10 and <= 15000) ? 2.0
                    : pct >= 75 ? 1.0 : 0.25;

        int replayHits = 0;
        if (item.TagIds is { Count: > 0 })
        {
            for (int i = 0; i < DefaultReplayabilityTagIds.Length; i++)
            {
                if (item.TagIds.Contains(DefaultReplayabilityTagIds[i]))
                    replayHits++;
            }
        }
        if (item.StoreTags is { Count: > 0 })
        {
            for (int i = 0; i < item.StoreTags.Count; i++)
            {
                if (SteamStoreFacets.ReplayabilityTagNames.Contains(item.StoreTags[i].Name))
                    replayHits++;
            }
        }

        double replayBoost = 1.0 + Math.Min(replayHits, 3) * 0.22;
        double indieBoost = item.TagIds?.Contains(492) == true ? 1.08 : 1.0;
        return band * 100.0 + (pct * replayBoost * indieBoost) - (cnt > 25000 ? 40.0 : 0.0);
    }

    private static bool MatchesRequestFilters(SearchResult res, SearchRequest req)
    {
        if (req.HasWindows == true && !res.HasWindows) return false;
        if (req.HasMac == true && !res.HasMac) return false;
        if (req.HasLinux == true && !res.HasLinux) return false;
        if (req.NoDrm == true && res.HasDrm) return false;
        if (req.NoExternalLauncher == true && res.HasExternalLauncher) return false;
        if (req.HideAdult == true && res.IsNsfw) return false;
        if (req.DiscountedOnly == true && res.DiscountPercent <= 0) return false;
        if (req.MinRatingPercent.HasValue && (res.ReviewPercent ?? 0) < req.MinRatingPercent.Value) return false;
        if (req.MaxRatingPercent.HasValue && (res.ReviewPercent ?? 100) >= req.MaxRatingPercent.Value) return false;
        if (req.MaxSizeMb is > 0)
        {
            long limitBytes = (long)req.MaxSizeMb.Value * 1024L * 1024L;
            if (!res.EstimatedSizeBytes.HasValue || res.EstimatedSizeBytes.Value <= 0 || res.EstimatedSizeBytes.Value > limitBytes)
            {
                return false;
            }
        }

        // Hide free to play
        if (req.Facets != null && req.Facets.Any(f => f.Key.Kind == SteamFacetKind.Toggle && f.Key.Value == "hidef2p" && f.Value == FacetState.Include))
        {
            var price = (res.PriceText ?? string.Empty).Trim().ToLowerInvariant();
            if (price.Contains("free") || price.Contains("gratis") || price == "$0" || price == "$0.00" || price == "0€"
                || (res.TagIds != null && res.TagIds.Contains(113)))
            {
                return false;
            }
        }

        // VR only
        if (req.Facets != null && req.Facets.Any(f => f.Key.Kind == SteamFacetKind.Vr && f.Key.Value == "401" && f.Value == FacetState.Include))
        {
            if (res.TagIds == null || !res.TagIds.Contains(21978))
            {
                return false;
            }
        }

        // Tag matching
        if (req.IncludedTagIds != null && req.IncludedTagIds.Count > 0)
        {
            if (res.TagIds == null || !req.IncludedTagIds.All(t => res.TagIds.Contains(t)))
            {
                return false;
            }
        }
        if (req.ExcludedTagIds != null && req.ExcludedTagIds.Count > 0)
        {
            if (res.TagIds != null && req.ExcludedTagIds.Any(t => res.TagIds.Contains(t)))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(req.AppTypes))
        {
            var types = req.AppTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var hasGames = types.Contains("998");
            var hasSoftware = types.Contains("994");
            var isSoftware = string.Equals(res.AppType, "software", StringComparison.OrdinalIgnoreCase)
                             || string.Equals(res.AppType, "application", StringComparison.OrdinalIgnoreCase)
                             || string.Equals(res.AppType, "tool", StringComparison.OrdinalIgnoreCase)
                             || string.Equals(res.AppType, "utility", StringComparison.OrdinalIgnoreCase);

            if (hasGames && !hasSoftware && isSoftware) return false;
            if (hasSoftware && !hasGames && !isSoftware) return false;
        }

        return true;
    }

    public static SearchResult ToSearchResult(CatalogAppItem item)
    {
        var hasDrm = item.HasDrm || !string.IsNullOrWhiteSpace(item.DrmName);
        var hasLauncher = item.HasExternalLauncher || !string.IsNullOrWhiteSpace(item.LauncherName);
        var hasAntiCheat = item.HasAntiCheat || !string.IsNullOrWhiteSpace(item.AntiCheatName);
        var hasAccount = item.HasAccount || !string.IsNullOrWhiteSpace(item.AccountName);
        var hasEula = item.HasEula || !string.IsNullOrWhiteSpace(item.EulaName);

        return new SearchResult
        {
            AppId = item.AppId,
            Name = item.Name,
            AppType = item.AppType,
            HeaderImageUrl = item.HeaderImageUrl ?? $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{item.AppId}/header.jpg",
            HasWindows = item.HasWindows,
            HasMac = item.HasMac,
            HasLinux = item.HasLinux,
            IsNsfw = item.IsNsfw,
            HasDrm = hasDrm,
            DrmName = item.DrmName,
            HasExternalLauncher = hasLauncher,
            LauncherName = item.LauncherName,
            DlcCount = item.DlcCount,
            HasAntiCheat = hasAntiCheat,
            AntiCheatName = item.AntiCheatName,
            HasAccount = hasAccount,
            AccountName = item.AccountName,
            HasEula = hasEula,
            EulaName = item.EulaName,
            ReviewPercent = item.ReviewPercent,
            ReviewCount = item.ReviewCount,
            ReviewSummary = item.ReviewPercent.HasValue
                ? RatingEngine.GetReviewSummary(item.ReviewPercent.Value, item.ReviewCount ?? 100)
                : null,
            PriceCents = item.PriceCents,
            PriceText = item.PriceText,
            DiscountPercent = item.DiscountPercent,
            ReleaseDateUtc = item.ReleaseDateUtc,
            ReleaseDateText = item.ReleaseDateText,
            EstimatedSizeBytes = item.StorageMb is > 0 ? item.StorageMb.Value * 1024L * 1024L : null,
            TagIds = item.TagIds,
            IsEnriched = item.IsEnriched
        };
    }

    public static CatalogAppItem ToCatalogItem(SearchResult result)
    {
        var normalized = DeterministicNormalizer.Normalize(result.Name);
        var compact = DeterministicNormalizer.ToCompactKey(result.Name);

        return new CatalogAppItem
        {
            AppId = result.AppId,
            Name = result.Name,
            NormalizedName = normalized,
            CompactName = compact,
            AppType = result.AppType ?? "game",
            HeaderImageUrl = result.HeaderImageUrl,
            HasWindows = result.HasWindows,
            HasMac = result.HasMac,
            HasLinux = result.HasLinux,
            IsNsfw = result.IsNsfw,
            HasDrm = result.HasDrm || !string.IsNullOrWhiteSpace(result.DrmName),
            DrmName = result.DrmName,
            HasExternalLauncher = result.HasExternalLauncher || !string.IsNullOrWhiteSpace(result.LauncherName),
            LauncherName = result.LauncherName,
            DlcCount = result.DlcCount,
            HasAntiCheat = result.HasAntiCheat || !string.IsNullOrWhiteSpace(result.AntiCheatName),
            AntiCheatName = result.AntiCheatName,
            HasAccount = result.HasAccount || !string.IsNullOrWhiteSpace(result.AccountName),
            AccountName = result.AccountName,
            HasEula = result.HasEula || !string.IsNullOrWhiteSpace(result.EulaName),
            EulaName = result.EulaName,
            ReviewPercent = result.ReviewPercent,
            ReviewCount = result.ReviewCount,
            PriceCents = result.PriceCents,
            PriceText = result.PriceText,
            DiscountPercent = result.DiscountPercent,
            ReleaseDateUtc = result.ReleaseDateUtc,
            ReleaseDateText = result.ReleaseDateText,
            TagIds = result.TagIds,
            IsEnriched = result.IsEnriched
        };
    }
}
