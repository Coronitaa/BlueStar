using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Models;

namespace BlueStar.Core.Interfaces;

/// <summary>
/// Provides methods to retrieve game metadata and DLC information.
/// </summary>
public interface IMetadataProvider
{
    /// <summary>
    /// Retrieves metadata for a specific game.
    /// </summary>
    /// <param name="appId">The application identifier of the game.</param>
    /// <param name="ct">A token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation. The task result contains the metadata, or null if not found.</returns>
    Task<GameMetadata?> GetMetadataAsync(uint appId, CancellationToken ct);

    /// <summary>
    /// Retrieves a list of DLCs associated with a specific game.
    /// </summary>
    /// <param name="appId">The application identifier of the base game.</param>
    /// <param name="ct">A token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation. The task result contains a read-only list of DLC information.</returns>
    Task<IReadOnlyList<DlcInfo>> GetDlcListAsync(uint appId, CancellationToken ct);

    /// <summary>
    /// Enriches a search result with Steam metadata (DLC count, OS compatibility, banner, version).
    /// </summary>
    /// <param name="result">The search result to enrich in-place.</param>
    /// <param name="ct">A token to monitor for cancellation requests.</param>
    Task EnrichSearchResultAsync(SearchResult result, CancellationToken ct = default);

    /// <summary>
    /// Reads the user tags Steam shows on a product's store page.
    /// </summary>
    /// <remarks>
    /// Neither appdetails nor the search response carries these for a product that did not come
    /// from a faceted search, so this is the only way to learn what a title is tagged with when
    /// it arrived from a curated feed. Returns an empty list rather than throwing: tags are
    /// additive, never load-bearing.
    /// </remarks>
    Task<IReadOnlyList<string>> GetStoreTagsAsync(uint appId, CancellationToken ct = default);

    /// <summary>
    /// Searches the Steam Store for games matching the specified query.
    /// </summary>
    /// <param name="query">Search term or AppId.</param>
    /// <param name="ct">A token to monitor for cancellation requests.</param>
    /// <returns>A list of search result items with AppId, name and thumbnails.</returns>
    Task<IReadOnlyList<SteamStoreSearchItem>> SearchStoreAsync(string query, CancellationToken ct = default);

    /// <summary>
    /// Fetches the percentage of positive reviews in the last 30 days from Steam.
    /// </summary>
    Task<int?> GetRecentReviewPercentAsync(uint appId, CancellationToken ct = default) => Task.FromResult<int?>(null);
}
