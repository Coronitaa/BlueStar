using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BlueStar.Core.Interfaces;

/// <summary>
/// Installs and removes UE4SS (RE-UE4SS) next to an Unreal Engine game's shipping executable.
/// Releases reuse <see cref="BepInExRelease"/> so the UI version selector is shared with BepInEx.
/// </summary>
public interface IUe4ssService
{
    /// <summary>Stable releases plus the "experimental-latest" prerelease. Zip assets named UE4SS_v*, never zDEV.</summary>
    Task<IReadOnlyList<BepInExRelease>> GetAvailableReleasesAsync(CancellationToken ct = default);

    /// <summary>Folder that holds &lt;Project&gt;-Win64-Shipping.exe (or WinGDK), or null when none is found.</summary>
    string? ResolveTargetDirectory(string gameInstallPath);

    /// <summary>True when dwmapi.dll and UE4SS.dll are present next to the shipping executable.</summary>
    bool IsInstalled(string gameInstallPath);

    /// <summary>Version recorded at install time, or the DLL version for manual installs.</summary>
    Task<string?> GetInstalledVersionAsync(string gameInstallPath, CancellationToken ct = default);

    Task<bool> InstallAsync(string gameInstallPath, BepInExRelease release, IProgress<double>? progress = null, CancellationToken ct = default);

    /// <summary>Removes exactly the files recorded by <see cref="InstallAsync"/>; never touches other files.</summary>
    Task<bool> UninstallAsync(string gameInstallPath, CancellationToken ct = default);
}
