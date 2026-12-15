namespace BlueStar.Core.Models;

/// <summary>
/// Represents information about a game depot.
/// </summary>
public record DepotInfo
{
    /// <summary>
    /// Gets or sets the unique identifier for the depot.
    /// </summary>
    public uint DepotId { get; init; }

    /// <summary>
    /// Gets or sets the manifest identifier associated with this depot.
    /// </summary>
    public ulong ManifestId { get; init; }

    /// <summary>
    /// Gets or sets the size of the depot in bytes.
    /// </summary>
    /// <summary>Installed (uncompressed) size in bytes, exact when read from the manifest.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Download (compressed) size in bytes; 0 when unknown. Never mix with <see cref="SizeBytes"/>.</summary>
    public long DownloadSizeBytes { get; init; }

    /// <summary>
    /// Gets or sets the 64-character hexadecimal decryption key for the depot, if available.
    /// </summary>
    public string? DepotKey { get; init; }

    /// <summary>
    /// Gets or sets the name of the depot.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Gets or sets a value indicating whether this is a shared depot.
    /// </summary>
    public bool IsSharedDepot { get; init; }

    /// <summary>
    /// Gets or sets the category of the depot ("Base Game" or "DLC").
    /// </summary>
    public string Category { get; init; } = "Base Game";

    /// <summary>
    /// Gets or sets the target platform ("Windows", "Linux", "macOS", "Universal").
    /// </summary>
    public string Platform { get; init; } = "Windows";

    /// <summary>
    /// Gets or sets the target architecture ("64-bit", "32-bit", or null).
    /// </summary>
    public string? Architecture { get; init; }

    /// <summary>
    /// Gets or sets a value indicating whether this depot is currently downloaded/installed.
    /// </summary>
    public bool IsDownloaded { get; init; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether Steam would automatically install this depot
    /// for the current OS (i.e. it is part of the base install, not optional).
    /// </summary>
    public bool IsRecommended { get; init; } = false;

    /// <summary>
    /// Gets or sets the official depot name as returned by the SteamDB/SteamCMD API.
    /// When non-null this takes precedence over <see cref="Name"/> in the UI.
    /// </summary>
    public string? SteamDbName { get; init; }
}

