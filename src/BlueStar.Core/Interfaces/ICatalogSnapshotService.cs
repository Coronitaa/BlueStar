using System;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Models;

namespace BlueStar.Core.Interfaces;

/// <summary>
/// Service responsible for catalog snapshot distribution, weekly version checking, and atomic local ingestion.
/// </summary>
public interface ICatalogSnapshotService
{
    /// <summary>
    /// Whether a catalog download, decompression, or hydration operation is currently active.
    /// </summary>
    bool IsSyncing { get; }

    /// <summary>
    /// Most recent progress snapshot reported by an active or completed sync operation.
    /// </summary>
    CatalogSyncProgress? LatestProgress { get; }

    /// <summary>
    /// Raised whenever download, decompression, or import progress updates.
    /// </summary>
    event EventHandler<CatalogSyncProgress>? SyncProgressChanged;

    /// <summary>
    /// Raised with the updated total app count when a catalog snapshot or spec hydration completes.
    /// </summary>
    event EventHandler<int>? SnapshotUpdated;

    /// <summary>
    /// Gets the current locally installed catalog version, or 0 if unversioned.
    /// </summary>
    Task<int> GetCurrentVersionAsync(CancellationToken ct = default);

    /// <summary>
    /// Determines whether the local catalog is missing or due for its weekly post-Sunday check.
    /// </summary>
    Task<bool> IsWeeklySyncDueAsync(DateTimeOffset? nowUtc = null, CancellationToken ct = default);

    /// <summary>
    /// Checks a remote manifest URL for catalog snapshot updates. If a newer version is found,
    /// downloads the snapshot, verifies its SHA256 checksum, imports it atomically into the repository,
    /// and updates the local version state.
    /// </summary>
    Task<bool> CheckAndUpdateSnapshotAsync(string manifestUrl, CancellationToken ct = default);

    /// <summary>
    /// Checks and downloads a newer catalog snapshot with streaming byte progress and weekly schedule gating.
    /// </summary>
    Task<bool> CheckAndUpdateSnapshotAsync(
        string manifestUrl,
        IProgress<CatalogSyncProgress>? progress,
        bool forceCheck = false,
        CancellationToken ct = default);

    /// <summary>
    /// Ensures the lightweight community-stats.json snapshot from GitHub Releases is present and fresh locally
    /// without triggering a full SQLite catalog download.
    /// </summary>
    Task<bool> EnsureCommunityStatsSnapshotAsync(string manifestUrl, CancellationToken ct = default)
        => Task.FromResult(false);

    /// <summary>
    /// Notifies subscribers that local catalog specs/rows were enriched in-place.
    /// </summary>
    Task NotifyCatalogEnrichedAsync(CancellationToken ct = default);
}
