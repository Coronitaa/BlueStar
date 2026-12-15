using System;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;

namespace BlueStar.Infrastructure.Downloader;

/// <summary>
/// Routes download/validation/cancellation cleanly between Steam depots (<see cref="DepotDownloaderProvider"/>)
/// and direct HTTPS archives (<see cref="DirectHttpDownloadProvider"/>). Neither path interferes with the other.
/// </summary>
public sealed class CompositeDownloadProvider : IDownloadProvider
{
    private readonly DepotDownloaderProvider _depotProvider;
    private readonly DirectHttpDownloadProvider _directProvider;

    public CompositeDownloadProvider(
        DepotDownloaderProvider depotProvider,
        DirectHttpDownloadProvider directProvider)
    {
        _depotProvider = depotProvider ?? throw new ArgumentNullException(nameof(depotProvider));
        _directProvider = directProvider ?? throw new ArgumentNullException(nameof(directProvider));
    }

    private bool IsDirect(GameInstance instance) =>
        instance.SourceKind == AdminSourceKind.DirectArchive
        && !string.IsNullOrWhiteSpace(instance.DirectSourceUrl);

    public Task DownloadAsync(GameInstance instance, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return IsDirect(instance)
            ? _directProvider.DownloadAsync(instance, progress, ct)
            : _depotProvider.DownloadAsync(instance, progress, ct);
    }

    public Task<bool> ValidateAsync(GameInstance instance, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return IsDirect(instance)
            ? _directProvider.ValidateAsync(instance, ct)
            : _depotProvider.ValidateAsync(instance, ct);
    }

    public async Task CancelAsync(Guid instanceId)
    {
        await _directProvider.CancelAsync(instanceId).ConfigureAwait(false);
        await _depotProvider.CancelAsync(instanceId).ConfigureAwait(false);
    }
}
