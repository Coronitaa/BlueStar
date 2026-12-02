using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Models;

namespace BlueStar.Core.Interfaces;

/// <summary>
/// Client for the Hubcap Manifest REST API (hubcapmanifest.com). Needs a personal API key from the user;
/// with no key every query answers "nothing" without touching the network, so the source is skipped silently.
/// </summary>
public interface IHubcapApiClient
{
    /// <summary>Gets the key saved in Settings, or null when none is set.</summary>
    Task<string?> GetKeyAsync(CancellationToken ct = default);

    /// <summary>Saves the key in secure storage; a blank value removes it.</summary>
    Task SetKeyAsync(string? apiKey, CancellationToken ct = default);

    /// <summary>Whether Hubcap has a manifest zip for the app. False when there is no key or the app is unknown.</summary>
    Task<bool> CheckAvailabilityAsync(uint appId, CancellationToken ct = default);

    /// <summary>Lists the manifests inside the app's zip without downloading it (free, not counted against the daily quota).</summary>
    Task<IReadOnlyList<ManifestInfo>> GetManifestsAsync(uint appId, CancellationToken ct = default);

    /// <summary>Downloads the app's manifest zip into <paramref name="targetDirectory"/> and returns its path. Counts toward the daily quota.</summary>
    Task<string> DownloadArchiveAsync(uint appId, string targetDirectory, CancellationToken ct = default);

    /// <summary>Checks the saved key against the API. Throws <see cref="System.UnauthorizedAccessException"/> when it is rejected.</summary>
    Task ValidateKeyAsync(CancellationToken ct = default);
}
