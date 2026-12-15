using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Emulators;

/// <summary>
/// Reads and safely updates ReFix Mixed configuration under <c>%APPDATA%\ReFix</c>
/// (preserving UTF-16 LE BOM for <c>profiles.ini</c>, <c>saves.ini</c>, and <c>profile.ini</c>,
/// and UTF-8 for <c>sync.ini</c>).
/// </summary>
public sealed class ReFixProfileSaveService : IReFixProfileSaveService
{
    private static readonly Encoding Utf16LeBom = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string _refixRoot;
    private readonly string _backupRoot;
    private readonly ILogger<ReFixProfileSaveService>? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ReFixProfileSaveService(
        ILogger<ReFixProfileSaveService>? logger = null,
        string? refixRoot = null,
        string? backupRoot = null)
    {
        _logger = logger;
        if (!string.IsNullOrWhiteSpace(refixRoot))
        {
            _refixRoot = Path.GetFullPath(refixRoot);
        }
        else if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _refixRoot = Path.Combine(appData, "ReFix");
        }
        else
        {
            var cfg = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(cfg))
                cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            _refixRoot = Path.Combine(cfg, "ReFix");
        }

        _backupRoot = !string.IsNullOrWhiteSpace(backupRoot)
            ? Path.GetFullPath(backupRoot)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "BlueStar", "save-backups");
    }

    public string GetReFixRootPath() => _refixRoot;

    private string ProfilesIniPath => Path.Combine(_refixRoot, "profiles.ini");
    private string SavesIniPath => Path.Combine(_refixRoot, "saves.ini");
    private string SyncIniPath => Path.Combine(_refixRoot, "sync.ini");
    private string ProfilesDir => Path.Combine(_refixRoot, "Profiles");
    private string AchievementsDir => Path.Combine(_refixRoot, "Achievements");

    public async Task<IReadOnlyList<ReFixProfileInfo>> GetProfilesAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return ReadProfilesInternal();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReFixGameProfilesResult> GetGameProfilesAsync(
        uint appId,
        string gameName,
        string? executablePath = null,
        string? installPath = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var allProfiles = ReadProfilesInternal();
            var profilesIni = ReadIni(ProfilesIniPath);
            var exeKeys = BuildExeIniKeys(executablePath, gameName, installPath);
            var exeKeySet = new HashSet<string>(exeKeys, StringComparer.OrdinalIgnoreCase);

            var cleanTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddCleanToken(string? raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                var stripped = Regex.Replace(raw, @"[^a-zA-Z0-9]", string.Empty);
                if (!string.IsNullOrEmpty(stripped)) cleanTokens.Add(stripped);
            }

            AddCleanToken(gameName);
            if (!string.IsNullOrWhiteSpace(executablePath))
                AddCleanToken(Path.GetFileNameWithoutExtension(executablePath));
            foreach (var k in exeKeys)
            {
                var stem = k.EndsWith("_exe", StringComparison.OrdinalIgnoreCase) ? k[..^4] : k;
                AddCleanToken(stem);
            }

            var saveEntries = ReadGameSaveEntriesInternal(appId, gameName, executablePath);
            var saveProfileIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in saveEntries)
            {
                foreach (var pid in entry.ProfileIdsWithSnapshot)
                    saveProfileIds.Add(pid);
                if (!string.IsNullOrWhiteSpace(entry.OwnerProfileId) && !string.Equals(entry.OwnerProfileId, "_pc", StringComparison.OrdinalIgnoreCase))
                    saveProfileIds.Add(entry.OwnerProfileId!);
            }

            string? matchedLastProfileId = null;
            var lastProfileIdsForGame = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (profilesIni.TryGetValue("LastProfile", out var lastByGame))
            {
                foreach (var exeKey in exeKeys)
                {
                    if (lastByGame.TryGetValue(exeKey, out var pid) && !string.IsNullOrWhiteSpace(pid))
                    {
                        var trimmed = pid.Trim();
                        lastProfileIdsForGame.Add(trimmed);
                        matchedLastProfileId ??= trimmed;
                    }
                }
            }

            string appIdStr = appId > 0 ? appId.ToString(CultureInfo.InvariantCulture) : string.Empty;
            bool BelongsToGame(ReFixProfileInfo p)
            {
                if (lastProfileIdsForGame.Contains(p.Id) || saveProfileIds.Contains(p.Id))
                    return true;

                if (!string.IsNullOrEmpty(appIdStr)
                    && File.Exists(Path.Combine(ProfilesDir, p.Id, "Stats", appIdStr, "stats.ini")))
                    return true;

                if (!string.IsNullOrWhiteSpace(p.OriginGame) && exeKeySet.Contains(p.OriginGame.Trim()))
                    return true;

                foreach (var gk in p.AssignedGameKeys)
                {
                    if (exeKeySet.Contains(gk)) return true;
                    var gkClean = Regex.Replace(
                        gk.EndsWith("_exe", StringComparison.OrdinalIgnoreCase) ? gk[..^4] : gk,
                        @"[^a-zA-Z0-9]",
                        string.Empty);
                    if (!string.IsNullOrEmpty(gkClean) && cleanTokens.Contains(gkClean))
                        return true;
                }

                return false;
            }

            var gameProfiles = new List<ReFixProfileInfo>();
            var importableProfiles = new List<ReFixProfileInfo>();
            foreach (var profile in allProfiles)
            {
                if (BelongsToGame(profile))
                    gameProfiles.Add(profile);
                else
                    importableProfiles.Add(profile);
            }

            var activeId = matchedLastProfileId != null && gameProfiles.Any(p => string.Equals(p.Id, matchedLastProfileId, StringComparison.OrdinalIgnoreCase))
                ? gameProfiles.First(p => string.Equals(p.Id, matchedLastProfileId, StringComparison.OrdinalIgnoreCase)).Id
                : gameProfiles.FirstOrDefault()?.Id;

            return new ReFixGameProfilesResult
            {
                GameProfiles = gameProfiles,
                ImportableProfiles = importableProfiles,
                ActiveProfileId = activeId
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ImportProfileForGameAsync(
        uint appId,
        string gameName,
        string? executablePath,
        string profileId,
        bool setActive = true,
        string? installPath = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profileId)) throw new ArgumentNullException(nameof(profileId));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var targetDir = Path.Combine(ProfilesDir, profileId);
            if (!Directory.Exists(targetDir))
                throw new DirectoryNotFoundException($"ReFix profile '{profileId}' not found.");

            var exeKeys = BuildExeIniKeys(executablePath, gameName, installPath);
            var primaryExeKey = exeKeys.FirstOrDefault() ?? "game_exe";

            var profIniPath = Path.Combine(targetDir, "profile.ini");
            var profIni = ReadIni(profIniPath);
            if (!profIni.TryGetValue("Profile", out var profSec))
            {
                profSec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                profIni["Profile"] = profSec;
            }
            if (!profSec.TryGetValue("OriginGame", out var origin) || string.IsNullOrWhiteSpace(origin))
            {
                profSec["OriginGame"] = primaryExeKey;
            }
            if (!profIni.TryGetValue("Games", out var gamesSec))
            {
                gamesSec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                profIni["Games"] = gamesSec;
            }
            gamesSec[primaryExeKey] = string.IsNullOrWhiteSpace(gameName) ? primaryExeKey : gameName.Trim();
            WriteIni(profIniPath, profIni, Utf16LeBom);

            if (setActive)
            {
                await SetActiveProfileForGameInternalAsync(appId, gameName, executablePath, profileId, ct, installPath).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReFixProfileGameProgress> GetProfileGameProgressAsync(
        uint appId,
        string profileId,
        bool preferSpanish = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return new ReFixProfileGameProgress { AppId = appId };

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var profIni = ReadIni(Path.Combine(ProfilesDir, profileId, "profile.ini"));
            profIni.TryGetValue("Profile", out var profSec);
            long.TryParse(profSec?.GetValueOrDefault("PlaytimeSeconds"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long playtimeSeconds);

            string appIdStr = appId.ToString(CultureInfo.InvariantCulture);
            var statsIniPath = Path.Combine(ProfilesDir, profileId, "Stats", appIdStr, "stats.ini");
            bool hasStatsFile = File.Exists(statsIniPath);
            var statsIni = hasStatsFile
                ? ReadIni(statsIniPath)
                : new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

            var unlockedMap = new Dictionary<string, DateTimeOffset?>(StringComparer.OrdinalIgnoreCase);
            if (statsIni.TryGetValue("Achievements", out var achSec))
            {
                foreach (var (key, val) in achSec)
                {
                    ct.ThrowIfCancellationRequested();
                    if (long.TryParse(val?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts) && ts > 0)
                    {
                        DateTimeOffset? dt = ts > 1_000_000 ? DateTimeOffset.FromUnixTimeSeconds(ts) : null;
                        unlockedMap[key.Trim()] = dt;
                    }
                }
            }

            var progressMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (statsIni.TryGetValue("AchievementProgress", out var progSec))
            {
                foreach (var (key, val) in progSec)
                {
                    if (!string.IsNullOrWhiteSpace(val))
                        progressMap[key.Trim()] = val.Trim();
                }
            }

            int statCount = 0;
            if (statsIni.TryGetValue("IntStats", out var intStats)) statCount += intStats.Count;
            if (statsIni.TryGetValue("FloatStats", out var floatStats)) statCount += floatStats.Count;

            var appAchDir = Path.Combine(AchievementsDir, appIdStr);
            var iconsDir = Path.Combine(appAchDir, "icons");
            string? jsonPath = null;
            if (appId > 0 && Directory.Exists(appAchDir))
            {
                var candidates = preferSpanish
                    ? new[] { "spanish.json", "english.json" }
                    : new[] { "english.json", "spanish.json" };
                foreach (var candidate in candidates)
                {
                    var full = Path.Combine(appAchDir, candidate);
                    if (File.Exists(full))
                    {
                        jsonPath = full;
                        break;
                    }
                }
                jsonPath ??= Directory.EnumerateFiles(appAchDir, "*.json", SearchOption.TopDirectoryOnly).FirstOrDefault();
            }

            var unlockedList = new List<ReFixAchievementItem>();
            var lockedList = new List<ReFixAchievementItem>();
            var seenInternalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasSchema = false;

            if (!string.IsNullOrWhiteSpace(jsonPath) && File.Exists(jsonPath))
            {
                try
                {
                    var jsonBytes = await File.ReadAllBytesAsync(jsonPath, ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(jsonBytes);
                    if (doc.RootElement.TryGetProperty("response", out var resp)
                        && resp.TryGetProperty("achievements", out var arr)
                        && arr.ValueKind == JsonValueKind.Array)
                    {
                        hasSchema = true;
                        foreach (var el in arr.EnumerateArray())
                        {
                            ct.ThrowIfCancellationRequested();
                            if (el.TryGetProperty("archived", out var archEl) && archEl.ValueKind == JsonValueKind.True)
                                continue;

                            string internalName = el.TryGetProperty("internal_name", out var inEl) ? inEl.GetString() ?? string.Empty : string.Empty;
                            if (string.IsNullOrWhiteSpace(internalName)) continue;

                            seenInternalNames.Add(internalName);
                            string name = el.TryGetProperty("localized_name", out var nEl) && !string.IsNullOrWhiteSpace(nEl.GetString())
                                ? nEl.GetString()!
                                : internalName;
                            string desc = el.TryGetProperty("localized_desc", out var dEl) ? dEl.GetString() ?? string.Empty : string.Empty;
                            bool hidden = el.TryGetProperty("hidden", out var hEl) && hEl.ValueKind == JsonValueKind.True;
                            string? pct = el.TryGetProperty("player_percent_unlocked", out var pEl) ? pEl.GetString() : null;

                            string? iconPath = null;
                            if (el.TryGetProperty("icon", out var icEl) && !string.IsNullOrWhiteSpace(icEl.GetString()))
                            {
                                var p = Path.Combine(iconsDir, icEl.GetString()!);
                                if (File.Exists(p)) iconPath = p;
                            }
                            string? grayPath = null;
                            if (el.TryGetProperty("icon_gray", out var grEl) && !string.IsNullOrWhiteSpace(grEl.GetString()))
                            {
                                var p = Path.Combine(iconsDir, grEl.GetString()!);
                                if (File.Exists(p)) grayPath = p;
                            }

                            bool unlocked = unlockedMap.TryGetValue(internalName, out var unlockedAt);
                            progressMap.TryGetValue(internalName, out var progressText);

                            var item = new ReFixAchievementItem
                            {
                                InternalName = internalName,
                                Name = name,
                                Description = desc,
                                IsHidden = hidden,
                                IsUnlocked = unlocked,
                                UnlockedAt = unlockedAt,
                                IconPath = iconPath,
                                GrayIconPath = grayPath,
                                GlobalPercentUnlocked = string.IsNullOrWhiteSpace(pct) ? null : $"{pct}%",
                                ProgressText = progressText
                            };

                            if (unlocked) unlockedList.Add(item);
                            else lockedList.Add(item);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.LogWarning(ex, "Failed parsing ReFix achievement schema {Path}", jsonPath);
                }
            }

            // Include unlocked achievements from stats.ini even when no JSON schema is cached for this AppId
            foreach (var (internalName, unlockedAt) in unlockedMap)
            {
                if (!seenInternalNames.Add(internalName)) continue;
                progressMap.TryGetValue(internalName, out var progressText);
                unlockedList.Add(new ReFixAchievementItem
                {
                    InternalName = internalName,
                    Name = internalName,
                    Description = string.Empty,
                    IsUnlocked = true,
                    UnlockedAt = unlockedAt,
                    ProgressText = progressText
                });
            }

            var orderedUnlocked = unlockedList
                .OrderByDescending(a => a.UnlockedAt ?? DateTimeOffset.MinValue)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new ReFixProfileGameProgress
            {
                ProfileId = profileId,
                AppId = appId,
                UnlockedCount = orderedUnlocked.Count,
                TotalCount = orderedUnlocked.Count + lockedList.Count,
                PlaytimeSeconds = playtimeSeconds,
                StatCount = statCount,
                HasSchema = hasSchema,
                HasStatsFile = hasStatsFile,
                UnlockedAchievements = orderedUnlocked,
                LockedAchievements = lockedList
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> GetActiveProfileForGameAsync(string gameName, string? executablePath = null, CancellationToken ct = default, string? installPath = null)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var profilesIni = ReadIni(ProfilesIniPath);
            var exeKeys = BuildExeIniKeys(executablePath, gameName, installPath);
            if (profilesIni.TryGetValue("LastProfile", out var lastByGame))
            {
                foreach (var exeKey in exeKeys)
                {
                    if (lastByGame.TryGetValue(exeKey, out var gameProfile) && !string.IsNullOrWhiteSpace(gameProfile))
                        return gameProfile.Trim();
                }
            }

            if (profilesIni.TryGetValue("General", out var gen)
                && gen.TryGetValue("LastProfile", out var defProfile)
                && !string.IsNullOrWhiteSpace(defProfile))
            {
                return defProfile.Trim();
            }

            return ReadProfilesInternal().FirstOrDefault()?.Id;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ReFixSaveEntry>> GetGameSaveEntriesAsync(uint appId, string gameName, string? executablePath = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return ReadGameSaveEntriesInternal(appId, gameName, executablePath);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetActiveProfileForGameAsync(uint appId, string gameName, string? executablePath, string profileId, CancellationToken ct = default, string? installPath = null)
    {
        if (string.IsNullOrWhiteSpace(profileId)) throw new ArgumentNullException(nameof(profileId));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SetActiveProfileForGameInternalAsync(appId, gameName, executablePath, profileId, ct, installPath).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task SetActiveProfileForGameInternalAsync(uint appId, string gameName, string? executablePath, string profileId, CancellationToken ct, string? installPath)
    {
        var targetDir = Path.Combine(ProfilesDir, profileId);
        if (!Directory.Exists(targetDir))
            throw new DirectoryNotFoundException($"ReFix profile '{profileId}' not found.");

        var entries = ReadGameSaveEntriesInternal(appId, gameName, executablePath);
        var savesIni = ReadIni(SavesIniPath);
        if (!savesIni.TryGetValue("Owners", out var owners))
        {
            owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            savesIni["Owners"] = owners;
        }
        if (!savesIni.TryGetValue("Paths", out var paths))
        {
            paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            savesIni["Paths"] = paths;
        }

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entry.LivePath)) continue;

            string livePath = entry.LivePath!;
            string currentOwner = owners.TryGetValue(entry.Label, out var o) && !string.IsNullOrWhiteSpace(o)
                ? o.Trim()
                : "_pc";

            if (string.Equals(currentOwner, profileId, StringComparison.OrdinalIgnoreCase))
                continue;

            // 1. Snapshot current owner's live saves before switching so nothing is overwritten.
            if (Directory.Exists(livePath))
            {
                string backupDest = currentOwner == "_pc"
                    ? Path.Combine(_refixRoot, "Saves", "_pc", entry.Label)
                    : Path.Combine(ProfilesDir, currentOwner, "Saves", entry.Label);
                CopyDirectoryClean(livePath, backupDest);
            }

            // 2. Deploy target profile's saved state (or leave clean directory when profile has none yet).
            string targetSaveSrc = Path.Combine(ProfilesDir, profileId, "Saves", entry.Label);
            if (Directory.Exists(targetSaveSrc))
            {
                CopyDirectoryClean(targetSaveSrc, livePath);
            }
            else if (Directory.Exists(livePath))
            {
                try { Directory.Delete(livePath, recursive: true); } catch { }
                Directory.CreateDirectory(livePath);
            }

            owners[entry.Label] = profileId;
        }

        if (entries.Count > 0 || File.Exists(SavesIniPath))
        {
            Directory.CreateDirectory(_refixRoot);
            WriteIni(SavesIniPath, savesIni, Utf16LeBom);
        }

        var profilesIni = ReadIni(ProfilesIniPath);
        if (!profilesIni.TryGetValue("General", out var general))
        {
            general = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            profilesIni["General"] = general;
        }
        // Only seed [General] LastProfile if empty so switching one game never leaks into another game's default.
        if (!general.TryGetValue("LastProfile", out var existingGen) || string.IsNullOrWhiteSpace(existingGen))
        {
            general["LastProfile"] = profileId;
        }

        if (!profilesIni.TryGetValue("LastProfile", out var lastByGame))
        {
            lastByGame = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            profilesIni["LastProfile"] = lastByGame;
        }
        var exeKeys = BuildExeIniKeys(executablePath, gameName, installPath);
        foreach (var exeKey in exeKeys)
        {
            lastByGame[exeKey] = profileId;
        }

        Directory.CreateDirectory(_refixRoot);
        WriteIni(ProfilesIniPath, profilesIni, Utf16LeBom);

        // Update target profile's own profile.ini [Games] & LastUsed FILETIME
        var profIniPath = Path.Combine(targetDir, "profile.ini");
        if (File.Exists(profIniPath))
        {
            var profIni = ReadIni(profIniPath);
            if (!profIni.TryGetValue("Profile", out var profSec))
            {
                profSec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                profIni["Profile"] = profSec;
            }
            profSec["LastUsed"] = DateTime.UtcNow.ToFileTimeUtc().ToString(CultureInfo.InvariantCulture);

            if (exeKeys.Count > 0)
            {
                if (!profIni.TryGetValue("Games", out var gamesSec))
                {
                    gamesSec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    profIni["Games"] = gamesSec;
                }
                gamesSec[exeKeys[0]] = string.IsNullOrWhiteSpace(gameName) ? exeKeys[0] : gameName;
            }
            WriteIni(profIniPath, profIni, Utf16LeBom);
        }

        return Task.CompletedTask;
    }

    public async Task<ReFixProfileInfo> CreateProfileAsync(string name, CancellationToken ct = default, string? avatarPath = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentNullException(nameof(name));
        var cleanName = name.Trim();
        if (cleanName.Length > 32) cleanName = cleanName[..32].TrimEnd();
        if (string.IsNullOrWhiteSpace(cleanName)) throw new ArgumentException("Profile name cannot be empty.", nameof(name));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(ProfilesDir);
            string id = GenerateHexId();
            while (Directory.Exists(Path.Combine(ProfilesDir, id)))
            {
                id = GenerateHexId();
            }

            var profileDir = Path.Combine(ProfilesDir, id);
            Directory.CreateDirectory(profileDir);
            Directory.CreateDirectory(Path.Combine(profileDir, "Saves"));

            string steamId = GenerateSteamId64();
            var ini = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["Profile"] = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["Name"] = cleanName,
                    ["SteamId"] = steamId,
                    ["NativeSaves"] = "0",
                    ["ImportedFromSteam"] = "0",
                    ["LastUsed"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                    ["PlaytimeSeconds"] = "0"
                },
                ["Favorites"] = new(StringComparer.OrdinalIgnoreCase),
                ["Games"] = new(StringComparer.OrdinalIgnoreCase)
            };

            if (!string.IsNullOrWhiteSpace(avatarPath) && File.Exists(avatarPath))
            {
                var ext = Path.GetExtension(avatarPath).ToLowerInvariant();
                if (ext is ".png" or ".jpg" or ".jpeg" or ".webp")
                {
                    ini["Profile"]["Avatar"] = "custom";
                    File.Copy(avatarPath, Path.Combine(profileDir, "avatar" + ext), overwrite: true);
                }
            }

            WriteIni(Path.Combine(profileDir, "profile.ini"), ini, Utf16LeBom);
            return ReadProfilesInternal().First(p => p.Id == id);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RenameProfileAsync(string profileId, string newName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profileId)) throw new ArgumentNullException(nameof(profileId));
        if (string.IsNullOrWhiteSpace(newName)) throw new ArgumentNullException(nameof(newName));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var iniPath = Path.Combine(ProfilesDir, profileId, "profile.ini");
            if (!File.Exists(iniPath))
                throw new FileNotFoundException($"profile.ini not found for profile '{profileId}'.");

            var ini = ReadIni(iniPath);
            if (!ini.TryGetValue("Profile", out var profileSection))
            {
                profileSection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ini["Profile"] = profileSection;
            }
            profileSection["Name"] = newName.Trim();
            WriteIni(iniPath, ini, Utf16LeBom);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CopySavesBetweenProfilesAsync(IReadOnlyList<string> saveLabels, string sourceProfileId, string targetProfileId, CancellationToken ct = default)
    {
        if (saveLabels == null || saveLabels.Count == 0) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var savesIni = ReadIni(SavesIniPath);
            var owners = savesIni.TryGetValue("Owners", out var o) ? o : null;
            var paths = savesIni.TryGetValue("Paths", out var p) ? p : null;

            foreach (var label in saveLabels)
            {
                ct.ThrowIfCancellationRequested();
                string srcDir = Path.Combine(ProfilesDir, sourceProfileId, "Saves", label);

                // If source currently owns the live folder, take the freshest bytes from livePath first.
                if (owners != null && paths != null
                    && owners.TryGetValue(label, out var activeOwner)
                    && string.Equals(activeOwner?.Trim(), sourceProfileId, StringComparison.OrdinalIgnoreCase)
                    && paths.TryGetValue(label, out var livePath)
                    && Directory.Exists(livePath))
                {
                    srcDir = livePath;
                }

                if (!Directory.Exists(srcDir)) continue;
                string dstDir = Path.Combine(ProfilesDir, targetProfileId, "Saves", label);
                CopyDirectoryClean(srcDir, dstDir);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RestoreNativePcSaveAsync(string saveLabel, string targetProfileId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(saveLabel) || string.IsNullOrWhiteSpace(targetProfileId)) return false;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string pcDir = Path.Combine(_refixRoot, "Saves", "_pc", saveLabel);
            if (!Directory.Exists(pcDir)) return false;

            string dstDir = Path.Combine(ProfilesDir, targetProfileId, "Saves", saveLabel);
            CopyDirectoryClean(pcDir, dstDir);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReFixBackupInfo?> CreateBackupZipAsync(uint appId, string gameName, string? executablePath, string? profileId = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = ReadGameSaveEntriesInternal(appId, gameName, executablePath);
            if (entries.Count == 0) return null;

            var savesIni = ReadIni(SavesIniPath);
            var owners = savesIni.TryGetValue("Owners", out var o) ? o : null;
            var paths = savesIni.TryGetValue("Paths", out var p) ? p : null;

            string effectiveProfile = profileId ?? ReadIni(ProfilesIniPath).GetValueOrDefault("General")?.GetValueOrDefault("LastProfile") ?? "default";
            string appBackupDir = Path.Combine(_backupRoot, appId.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(appBackupDir);

            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string fileName = $"refix_{effectiveProfile}_{stamp}.zip";
            string zipPath = Path.Combine(appBackupDir, fileName);

            int addedFiles = 0;
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string? srcDir = null;

                    if (owners != null && paths != null
                        && owners.TryGetValue(entry.Label, out var activeOwner)
                        && string.Equals(activeOwner?.Trim(), effectiveProfile, StringComparison.OrdinalIgnoreCase)
                        && paths.TryGetValue(entry.Label, out var live)
                        && Directory.Exists(live))
                    {
                        srcDir = live;
                    }
                    else
                    {
                        string profSave = Path.Combine(ProfilesDir, effectiveProfile, "Saves", entry.Label);
                        if (Directory.Exists(profSave)) srcDir = profSave;
                        else if (!string.IsNullOrWhiteSpace(entry.LivePath) && Directory.Exists(entry.LivePath)) srcDir = entry.LivePath;
                    }

                    if (string.IsNullOrWhiteSpace(srcDir) || !Directory.Exists(srcDir)) continue;

                    foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
                    {
                        ct.ThrowIfCancellationRequested();
                        string rel = Path.GetRelativePath(srcDir, file).Replace('\\', '/');
                        string entryName = $"{entry.Label}/{rel}";
                        zip.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
                        addedFiles++;
                    }
                }
            }

            if (addedFiles == 0)
            {
                try { File.Delete(zipPath); } catch { }
                return null;
            }

            var fi = new FileInfo(zipPath);
            return new ReFixBackupInfo
            {
                FilePath = zipPath,
                FileName = fileName,
                CreatedAtUtc = fi.CreationTimeUtc,
                ProfileId = effectiveProfile,
                SizeBytes = fi.Length
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> RestoreBackupZipAsync(string zipPath, string targetProfileId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath)) return 0;
        if (string.IsNullOrWhiteSpace(targetProfileId)) throw new ArgumentNullException(nameof(targetProfileId));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string targetRoot = Path.GetFullPath(Path.Combine(ProfilesDir, targetProfileId, "Saves"));
            Directory.CreateDirectory(targetRoot);
            string targetRootWithSep = targetRoot.EndsWith(Path.DirectorySeparatorChar) ? targetRoot : targetRoot + Path.DirectorySeparatorChar;

            int restored = 0;
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name)) continue;

                string dest = Path.GetFullPath(Path.Combine(targetRoot, entry.FullName));
                if (!dest.StartsWith(targetRootWithSep, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Blocked unsafe Zip-Slip entry in backup archive: '{entry.FullName}'");

                var parent = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                entry.ExtractToFile(dest, overwrite: true);
                restored++;
            }

            return restored;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<IReadOnlyList<ReFixBackupInfo>> ListBackupsAsync(uint appId, CancellationToken ct = default)
    {
        string appBackupDir = Path.Combine(_backupRoot, appId.ToString(CultureInfo.InvariantCulture));
        if (!Directory.Exists(appBackupDir))
            return Task.FromResult<IReadOnlyList<ReFixBackupInfo>>([]);

        var list = new List<ReFixBackupInfo>();
        foreach (var file in Directory.EnumerateFiles(appBackupDir, "*.zip", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            var fi = new FileInfo(file);
            var match = Regex.Match(fi.Name, @"^refix_([^_]+)_", RegexOptions.IgnoreCase);
            list.Add(new ReFixBackupInfo
            {
                FilePath = file,
                FileName = fi.Name,
                CreatedAtUtc = fi.LastWriteTimeUtc,
                ProfileId = match.Success ? match.Groups[1].Value : null,
                SizeBytes = fi.Length
            });
        }

        return Task.FromResult<IReadOnlyList<ReFixBackupInfo>>(list.OrderByDescending(b => b.CreatedAtUtc).ToList());
    }

    private List<ReFixProfileInfo> ReadProfilesInternal()
    {
        var result = new List<ReFixProfileInfo>();
        if (!Directory.Exists(ProfilesDir)) return result;

        var syncIni = ReadIni(SyncIniPath);
        foreach (var dir in Directory.GetDirectories(ProfilesDir))
        {
            string profIniPath = Path.Combine(dir, "profile.ini");
            if (!File.Exists(profIniPath)) continue; // skip Guest_Slot0..2 / scratch dirs

            string id = Path.GetFileName(dir);
            var ini = ReadIni(profIniPath);
            ini.TryGetValue("Profile", out var sec);

            string name = sec?.GetValueOrDefault("Name") ?? id;
            string steamId = sec?.GetValueOrDefault("SteamId") ?? string.Empty;
            string? avatar = sec?.GetValueOrDefault("Avatar");

            string? avatarImagePath = null;
            foreach (var imgName in new[] { "avatar.png", "avatar.jpg", "avatar.jpeg", "avatar.webp" })
            {
                string candidate = Path.Combine(dir, imgName);
                if (File.Exists(candidate))
                {
                    avatarImagePath = candidate;
                    break;
                }
            }
            int? avatarPreset = int.TryParse(avatar, NumberStyles.Integer, CultureInfo.InvariantCulture, out int presetVal)
                ? presetVal
                : null;

            bool nativeSaves = sec?.GetValueOrDefault("NativeSaves") == "1";
            bool imported = sec?.GetValueOrDefault("ImportedFromSteam") == "1";
            long.TryParse(sec?.GetValueOrDefault("PlaytimeSeconds"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long playtime);

            syncIni.TryGetValue(id, out var syncSec);
            ini.TryGetValue("Games", out var gamesSec);
            var assignedKeys = gamesSec != null
                ? gamesSec.Keys.Where(k => !string.IsNullOrWhiteSpace(k)).ToList()
                : new List<string>();
            string? originGame = sec?.GetValueOrDefault("OriginGame");
            string? originDisplay = null;
            if (gamesSec != null)
            {
                if (!string.IsNullOrWhiteSpace(originGame) && gamesSec.TryGetValue(originGame, out var matchedDisp) && !string.IsNullOrWhiteSpace(matchedDisp))
                    originDisplay = matchedDisp;
                else
                    originDisplay = gamesSec.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            }

            result.Add(new ReFixProfileInfo
            {
                Id = id,
                Name = name,
                SteamId = steamId,
                AvatarPath = avatarImagePath ?? avatar,
                AvatarImagePath = avatarImagePath,
                AvatarPresetIndex = avatarPreset,
                NativeSaves = nativeSaves,
                ImportedFromSteam = imported,
                LastUsedRaw = sec?.GetValueOrDefault("LastUsed"),
                OriginGame = originGame,
                OriginGameDisplay = originDisplay,
                AssignedGameKeys = assignedKeys,
                PlaytimeSeconds = playtime,
                SyncLastHash = syncSec?.GetValueOrDefault("LastHash"),
                SyncLastTime = syncSec?.GetValueOrDefault("LastSync"),
                SyncLastRemoteHash = syncSec?.GetValueOrDefault("LastRemoteHash"),
                SyncLastRemoteTag = syncSec?.GetValueOrDefault("LastRemoteTag")
            });
        }

        return result.OrderByDescending(p => p.LastUsedRaw ?? string.Empty, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private List<ReFixSaveEntry> ReadGameSaveEntriesInternal(uint appId, string gameName, string? executablePath)
    {
        var savesIni = ReadIni(SavesIniPath);
        var owners = savesIni.TryGetValue("Owners", out var o) ? o : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var paths = savesIni.TryGetValue("Paths", out var p) ? p : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var candidateLabels = new HashSet<string>(paths.Keys, StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(ProfilesDir))
        {
            foreach (var profDir in Directory.GetDirectories(ProfilesDir))
            {
                var savesSub = Path.Combine(profDir, "Saves");
                if (Directory.Exists(savesSub))
                {
                    foreach (var lblDir in Directory.GetDirectories(savesSub))
                        candidateLabels.Add(Path.GetFileName(lblDir));
                }
            }
        }

        string exeStem = !string.IsNullOrWhiteSpace(executablePath)
            ? Path.GetFileNameWithoutExtension(executablePath)
            : string.Empty;
        string cleanTitle = Regex.Replace(gameName ?? string.Empty, @"[^a-zA-Z0-9]", string.Empty);
        string cleanExe = Regex.Replace(exeStem, @"[^a-zA-Z0-9]", string.Empty);
        string appIdStr = appId > 0 ? appId.ToString(CultureInfo.InvariantCulture) : string.Empty;

        bool MatchesGame(string label, string? livePath)
        {
            string cleanLabel = Regex.Replace(label, @"[^a-zA-Z0-9]", string.Empty);
            if (!string.IsNullOrEmpty(cleanTitle) && (cleanLabel.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase) || cleanTitle.Contains(cleanLabel, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (!string.IsNullOrEmpty(cleanExe) && (cleanLabel.Contains(cleanExe, StringComparison.OrdinalIgnoreCase) || cleanExe.Contains(cleanLabel, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (!string.IsNullOrEmpty(appIdStr) && !string.IsNullOrEmpty(livePath) && livePath.Contains(appIdStr, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        var list = new List<ReFixSaveEntry>();
        foreach (var label in candidateLabels.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            paths.TryGetValue(label, out var livePath);
            if (!MatchesGame(label, livePath)) continue;

            owners.TryGetValue(label, out var owner);
            long liveSize = 0;
            if (!string.IsNullOrWhiteSpace(livePath) && Directory.Exists(livePath))
            {
                try
                {
                    liveSize = Directory.EnumerateFiles(livePath, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                }
                catch { }
            }

            var profIds = new List<string>();
            if (Directory.Exists(ProfilesDir))
            {
                foreach (var profDir in Directory.GetDirectories(ProfilesDir))
                {
                    if (Directory.Exists(Path.Combine(profDir, "Saves", label)))
                        profIds.Add(Path.GetFileName(profDir));
                }
            }

            list.Add(new ReFixSaveEntry
            {
                Label = label,
                LivePath = livePath,
                OwnerProfileId = owner,
                LiveSizeBytes = liveSize,
                ProfileIdsWithSnapshot = profIds,
                HasNativePcSnapshot = Directory.Exists(Path.Combine(_refixRoot, "Saves", "_pc", label))
            });
        }

        return list;
    }

    internal static List<string> BuildExeIniKeys(string? executablePath, string gameName, string? installPath = null)
    {
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddNormalized(string? rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return;
            var stem = Path.GetFileNameWithoutExtension(rawName.Trim());
            if (string.IsNullOrWhiteSpace(stem)) return;
            var normalized = Regex.Replace(stem.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
            if (!string.IsNullOrEmpty(normalized))
            {
                var k = normalized + "_exe";
                if (seen.Add(k)) keys.Add(k);
            }
            var legacy = Regex.Replace(stem, @"[^a-zA-Z0-9_-]", string.Empty);
            if (!string.IsNullOrEmpty(legacy))
            {
                var kLegacy = legacy + "_exe";
                if (seen.Add(kLegacy)) keys.Add(kLegacy);
            }
        }

        AddNormalized(executablePath);

        if (!string.IsNullOrWhiteSpace(installPath) && Directory.Exists(installPath))
        {
            try
            {
                foreach (var shippingExe in Directory.EnumerateFiles(installPath, "*-Shipping.exe", SearchOption.AllDirectories).Take(4))
                {
                    AddNormalized(shippingExe);
                }
                foreach (var topExe in Directory.EnumerateFiles(installPath, "*.exe", SearchOption.TopDirectoryOnly).Take(6))
                {
                    var fn = Path.GetFileName(topExe);
                    if (fn.Contains("crash", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("unins", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("unitycrash", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("redist", StringComparison.OrdinalIgnoreCase))
                        continue;
                    AddNormalized(topExe);
                }
            }
            catch { }
        }

        AddNormalized(gameName);
        return keys;
    }

    private static string GenerateHexId()
    {
        Span<byte> bytes = stackalloc byte[4];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string GenerateSteamId64()
    {
        uint accountId = (uint)RandomNumberGenerator.GetInt32(10_000_000, int.MaxValue);
        ulong id64 = 76561197960265728UL + accountId;
        return id64.ToString(CultureInfo.InvariantCulture);
    }

    private static void CopyDirectoryClean(string sourceDir, string destDir)
    {
        if (Directory.Exists(destDir))
        {
            Directory.Delete(destDir, recursive: true);
        }
        Directory.CreateDirectory(destDir);

        foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, dir);
            Directory.CreateDirectory(Path.Combine(destDir, rel));
        }

        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var target = Path.Combine(destDir, rel);
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.Copy(file, target, overwrite: true);
        }
    }

    private Dictionary<string, Dictionary<string, string>> ReadIni(string path)
    {
        var map = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return map;

        try
        {
            string[] lines;
            using (var sr = new StreamReader(path, Utf8NoBom, detectEncodingFromByteOrderMarks: true))
            {
                lines = sr.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.None);
            }

            string currentSection = string.Empty;
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith(';') || line.StartsWith('#')) continue;

                if (line.StartsWith('[') && line.EndsWith(']') && line.Length >= 2)
                {
                    currentSection = line[1..^1].Trim();
                    if (!map.ContainsKey(currentSection))
                        map[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;

                string k = line[..eq].Trim();
                string v = line[(eq + 1)..].Trim();
                if (!map.TryGetValue(currentSection, out var sec))
                {
                    sec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    map[currentSection] = sec;
                }
                sec[k] = v;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed reading ReFix INI file: {Path}", path);
        }

        return map;
    }

    private static void WriteIni(string path, Dictionary<string, Dictionary<string, string>> sections, Encoding encoding)
    {
        var sb = new StringBuilder();
        bool first = true;
        foreach (var (secName, kvps) in sections)
        {
            if (string.IsNullOrEmpty(secName) && kvps.Count == 0) continue;
            if (!first) sb.Append("\r\n");
            first = false;
            if (!string.IsNullOrEmpty(secName)) sb.Append('[').Append(secName).Append("]\r\n");
            foreach (var (k, v) in kvps)
            {
                sb.Append(k).Append('=').Append(v ?? string.Empty).Append("\r\n");
            }
        }

        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        File.WriteAllText(path, sb.ToString(), encoding);
    }
}
