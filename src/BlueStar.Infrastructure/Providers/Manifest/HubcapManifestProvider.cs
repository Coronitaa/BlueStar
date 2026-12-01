using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Providers.Manifest;

/// <summary>
/// Implements <see cref="IManifestProvider"/> on the Hubcap Manifest API. Optional: it needs the user's own
/// key from Settings and, without one, finds nothing and is skipped. Runs after DepotBox.
/// </summary>
public sealed class HubcapManifestProvider : IManifestProvider
{
    private readonly IHubcapApiClient _apiClient;
    private readonly IDepotBoxArchiveParser _archiveParser;
    private readonly IManifestCacheService _cacheService;
    private readonly ILogger<HubcapManifestProvider> _logger;

    public string ProviderId => "hubcap";
    public string DisplayName => "Hubcap Manifest";
    public int Priority => 50;

    public ProviderCapabilities Capabilities =>
        ProviderCapabilities.ManifestDiscovery |
        ProviderCapabilities.ManifestDownload |
        ProviderCapabilities.ArchiveDownload;

    public HubcapManifestProvider(
        IHubcapApiClient apiClient,
        IDepotBoxArchiveParser archiveParser,
        IManifestCacheService cacheService,
        ILogger<HubcapManifestProvider> logger)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _archiveParser = archiveParser ?? throw new ArgumentNullException(nameof(archiveParser));
        _cacheService = cacheService ?? throw new ArgumentNullException(nameof(cacheService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<bool> IsAvailableAsync(uint appId, CancellationToken ct = default)
    {
        try
        {
            return await _apiClient.CheckAvailabilityAsync(appId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Hubcap availability check failed for AppId {AppId}", appId);
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ManifestArtifact>> DiscoverManifestsAsync(uint appId, CancellationToken ct = default)
    {
        try
        {
            var listed = await _apiClient.GetManifestsAsync(appId, ct).ConfigureAwait(false);
            return listed.Select(m => new ManifestArtifact
            {
                DepotId = m.DepotId,
                ManifestId = m.ManifestId,
                SizeBytes = m.SizeBytes,
                LocalCachePath = _cacheService.GetManifestPath(m.DepotId, m.ManifestId)
            }).ToList().AsReadOnly();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to discover manifests from Hubcap for AppId {AppId}", appId);
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<string> DownloadManifestAsync(uint depotId, ulong manifestId, string targetDirectory, uint appId = 0, CancellationToken ct = default)
    {
        var dest = Path.Combine(targetDirectory, $"{depotId}_{manifestId}.manifest");

        if (!_cacheService.HasManifest(depotId, manifestId))
        {
            // The listing is free; the zip costs daily quota, so only fetch it when it holds this manifest.
            var listed = await _apiClient.GetManifestsAsync(appId, ct).ConfigureAwait(false);
            if (!listed.Any(m => m.DepotId == depotId && m.ManifestId == manifestId))
            {
                throw new NotSupportedException($"Hubcap has no manifest {depotId}_{manifestId} (or no API key is set).");
            }

            await FetchArchiveIntoCacheAsync(appId, ct).ConfigureAwait(false);
        }

        var cached = _cacheService.GetManifestPath(depotId, manifestId)
            ?? throw new FileNotFoundException($"Hubcap zip did not contain manifest {depotId}_{manifestId}.");

        Directory.CreateDirectory(targetDirectory);
        if (!string.Equals(Path.GetFullPath(cached), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(cached, dest, overwrite: true);
        }

        return dest;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ManifestInfo>> GetManifestsAsync(uint appId, CancellationToken ct = default) =>
        _apiClient.GetManifestsAsync(appId, ct);

    /// <summary>Downloads the app's zip once and stores every manifest in it (and any depot keys in its lua) in the cache.</summary>
    private async Task FetchArchiveIntoCacheAsync(uint appId, CancellationToken ct)
    {
        var workDir = Path.Combine(Path.GetTempPath(), "BlueStar", $"hubcap_{appId}_{Guid.NewGuid():N}");
        try
        {
            var zipPath = await _apiClient.DownloadArchiveAsync(appId, workDir, ct).ConfigureAwait(false);
            var extracted = await _archiveParser.ExtractManifestsAsync(zipPath, Path.Combine(workDir, "manifests"), ct).ConfigureAwait(false);

            foreach (var file in extracted)
            {
                var parts = Path.GetFileNameWithoutExtension(file).Split('_');
                if (parts.Length >= 2 && uint.TryParse(parts[0], out var depot) && ulong.TryParse(parts[1], out var manifest))
                {
                    await _cacheService.StoreManifestFileAsync(depot, manifest, file, ct).ConfigureAwait(false);
                }
            }

            try
            {
                await _archiveParser.ParseAsync(zipPath, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Hubcap zip for AppId {AppId} has no usable lua; keys not imported", appId);
            }
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }
}
