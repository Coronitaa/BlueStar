using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Models;

namespace BlueStar.Core.Interfaces;

/// <summary>
/// Manages ReFix Mixed profiles (<c>profiles.ini</c>, <c>profile.ini</c>), per-game save isolation
/// (<c>saves.ini</c> + <c>Profiles/&lt;id&gt;/Saves</c>), sync status (<c>sync.ini</c>), and local ZIP save backups.
/// </summary>
public interface IReFixProfileSaveService
{
    string GetReFixRootPath();

    Task<IReadOnlyList<ReFixProfileInfo>> GetProfilesAsync(CancellationToken ct = default);

    Task<ReFixGameProfilesResult> GetGameProfilesAsync(uint appId, string gameName, string? executablePath = null, string? installPath = null, CancellationToken ct = default);

    Task ImportProfileForGameAsync(uint appId, string gameName, string? executablePath, string profileId, bool setActive = true, string? installPath = null, CancellationToken ct = default);

    Task<ReFixProfileGameProgress> GetProfileGameProgressAsync(uint appId, string profileId, bool preferSpanish = false, CancellationToken ct = default);

    Task<string?> GetActiveProfileForGameAsync(string gameName, string? executablePath = null, CancellationToken ct = default, string? installPath = null);

    Task<IReadOnlyList<ReFixSaveEntry>> GetGameSaveEntriesAsync(uint appId, string gameName, string? executablePath = null, CancellationToken ct = default);

    Task SetActiveProfileForGameAsync(uint appId, string gameName, string? executablePath, string profileId, CancellationToken ct = default, string? installPath = null);

    Task<ReFixProfileInfo> CreateProfileAsync(string name, CancellationToken ct = default, string? avatarPath = null);

    Task RenameProfileAsync(string profileId, string newName, CancellationToken ct = default);

    Task CopySavesBetweenProfilesAsync(IReadOnlyList<string> saveLabels, string sourceProfileId, string targetProfileId, CancellationToken ct = default);

    Task<bool> RestoreNativePcSaveAsync(string saveLabel, string targetProfileId, CancellationToken ct = default);

    Task<ReFixBackupInfo?> CreateBackupZipAsync(uint appId, string gameName, string? executablePath, string? profileId = null, CancellationToken ct = default);

    Task<int> RestoreBackupZipAsync(string zipPath, string targetProfileId, CancellationToken ct = default);

    Task<IReadOnlyList<ReFixBackupInfo>> ListBackupsAsync(uint appId, CancellationToken ct = default);
}
