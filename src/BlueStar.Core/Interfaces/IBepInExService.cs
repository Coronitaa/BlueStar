using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Models;

namespace BlueStar.Core.Interfaces;

/// <summary>
/// Information about an available BepInEx release on GitHub. <paramref name="Backend"/> is the Unity scripting
/// backend the asset is built for (BepInEx 5 and Unity.Mono builds: Mono; Unity.IL2CPP builds: IL2CPP).
/// </summary>
public record BepInExRelease(
    string TagName,
    string Version,
    string DownloadUrl,
    string Architecture,
    long SizeBytes,
    DateTimeOffset PublishedAt,
    UnityFlavor Backend = UnityFlavor.Mono
)
{
    /// <summary>Semver pre-release ("6.0.0-pre.2"): BepInEx 6 has no stable release yet.</summary>
    public bool IsPreRelease => Version.Contains('-');
}

/// <summary>
/// Service for discovering, downloading, installing, and uninstalling BepInEx mod loaders for Unity games.
/// </summary>
public interface IBepInExService
{
    /// <summary>
    /// Fetches all available stable and pre-release BepInEx versions from GitHub.
    /// </summary>
    Task<IReadOnlyList<BepInExRelease>> GetAvailableReleasesAsync(bool includePreReleases = false, CancellationToken ct = default);

    /// <summary>
    /// Checks if BepInEx is currently installed in the specified game directory, returning the installed version string or null.
    /// </summary>
    Task<string?> GetInstalledVersionAsync(string gameInstallPath, CancellationToken ct = default);

    /// <summary>
    /// Checks if BepInEx is installed in the specified game directory.
    /// </summary>
    bool IsInstalled(string gameInstallPath);

    /// <summary>
    /// Downloads and installs a specific BepInEx release into the real game folder (the one with UnityPlayer.dll / *_Data, found below <paramref name="gameInstallPath"/>).
    /// Returns true on success and throws <see cref="InvalidOperationException"/> with a user-facing reason otherwise.
    /// </summary>
    Task<bool> InstallAsync(string gameInstallPath, BepInExRelease release, IProgress<double>? progress = null, CancellationToken ct = default);

    /// <summary>
    /// Uninstalls BepInEx and its loader libraries from the game directory.
    /// </summary>
    Task<bool> UninstallAsync(string gameInstallPath, bool keepPluginsFolder = true, CancellationToken ct = default);
}
