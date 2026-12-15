using System;
using System.Collections.Generic;

namespace BlueStar.Core.Models;

/// <summary>
/// A ReFix Mixed local profile stored under %APPDATA%\ReFix\Profiles\&lt;id&gt;.
/// </summary>
public sealed record ReFixProfileInfo
{
    private static readonly string[] AvatarPalette =
    [
        "#38BDF8", "#818CF8", "#A78BFA", "#F472B6",
        "#FB7185", "#F59E0B", "#34D399", "#2DD4BF",
        "#60A5FA", "#C084FC", "#FBBF24", "#4ADE80"
    ];

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string SteamId { get; init; } = string.Empty;
    public string? AvatarPath { get; init; }
    public string? AvatarImagePath { get; init; }
    public int? AvatarPresetIndex { get; init; }
    public bool HasAvatarImage => !string.IsNullOrWhiteSpace(AvatarImagePath);
    public string AvatarInitial => string.IsNullOrWhiteSpace(Name)
        ? "?"
        : char.ToUpperInvariant(Name.Trim()[0]).ToString();
    public string AvatarColorHex
    {
        get
        {
            if (AvatarPresetIndex.HasValue)
            {
                int idx = Math.Abs(AvatarPresetIndex.Value) % AvatarPalette.Length;
                return AvatarPalette[idx];
            }
            uint h = 2166136261u;
            foreach (char c in Id ?? string.Empty)
            {
                h ^= c;
                h *= 16777619u;
            }
            return AvatarPalette[(int)(h % (uint)AvatarPalette.Length)];
        }
    }
    public bool NativeSaves { get; init; }
    public bool ImportedFromSteam { get; init; }
    public string? LastUsedRaw { get; init; }
    public string? OriginGame { get; init; }
    public string? OriginGameDisplay { get; init; }
    public IReadOnlyList<string> AssignedGameKeys { get; init; } = [];
    public int ExtraGamesCount => Math.Max(0, AssignedGameKeys.Count - 1);
    public string? GameHintLabel
    {
        get
        {
            var baseName = !string.IsNullOrWhiteSpace(OriginGameDisplay)
                ? OriginGameDisplay
                : !string.IsNullOrWhiteSpace(OriginGame)
                    ? OriginGame.Replace("_exe", "", StringComparison.OrdinalIgnoreCase).Replace('_', ' ').Trim()
                    : null;
            if (string.IsNullOrWhiteSpace(baseName)) return null;
            return ExtraGamesCount > 0 ? $"{baseName} (+{ExtraGamesCount})" : baseName;
        }
    }
    public bool HasGameHint => !string.IsNullOrWhiteSpace(GameHintLabel);
    public long PlaytimeSeconds { get; init; }
    public string? SyncLastHash { get; init; }
    public string? SyncLastTime { get; init; }
    public string? SyncLastRemoteHash { get; init; }
    public string? SyncLastRemoteTag { get; init; }
    public bool HasSyncMetadata => !string.IsNullOrWhiteSpace(SyncLastSyncOrHash);
    private string? SyncLastSyncOrHash => SyncLastTime ?? SyncLastHash;
}

/// <summary>
/// Result of splitting all local ReFix profiles into profiles already used for a specific game
/// versus other profiles available to import into that game.
/// </summary>
public sealed record ReFixGameProfilesResult
{
    public IReadOnlyList<ReFixProfileInfo> GameProfiles { get; init; } = [];
    public IReadOnlyList<ReFixProfileInfo> ImportableProfiles { get; init; } = [];
    public string? ActiveProfileId { get; init; }
}

/// <summary>
/// One achievement entry for a ReFix profile and Steam AppId, combining Steam/ReFix schema metadata
/// (<c>english.json</c>/<c>spanish.json</c>) with unlock state from <c>stats.ini</c>.
/// </summary>
public sealed record ReFixAchievementItem
{
    public string InternalName { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool IsHidden { get; init; }
    public bool IsUnlocked { get; init; }
    public DateTimeOffset? UnlockedAt { get; init; }
    public string? IconPath { get; init; }
    public string? GrayIconPath { get; init; }
    public string? DisplayIconPath => IsUnlocked ? (IconPath ?? GrayIconPath) : (GrayIconPath ?? IconPath);
    public bool HasIcon => !string.IsNullOrWhiteSpace(DisplayIconPath);
    public string? GlobalPercentUnlocked { get; init; }
    public string? ProgressText { get; init; }
}

/// <summary>
/// Per-game achievement and progress summary for the currently active ReFix profile.
/// </summary>
public sealed record ReFixProfileGameProgress
{
    public string ProfileId { get; init; } = string.Empty;
    public uint AppId { get; init; }
    public int UnlockedCount { get; init; }
    public int TotalCount { get; init; }
    public double CompletionPercent => TotalCount > 0 ? Math.Clamp((double)UnlockedCount / TotalCount * 100.0, 0.0, 100.0) : 0.0;
    public long PlaytimeSeconds { get; init; }
    public int StatCount { get; init; }
    public bool HasSchema { get; init; }
    public bool HasStatsFile { get; init; }
    public IReadOnlyList<ReFixAchievementItem> UnlockedAchievements { get; init; } = [];
    public IReadOnlyList<ReFixAchievementItem> LockedAchievements { get; init; } = [];
    public bool HasAchievements => TotalCount > 0;
}

/// <summary>
/// Tracks one saved game entry managed by ReFix Mixed (<c>saves.ini</c> + per-profile snapshots).
/// </summary>
public sealed record ReFixSaveEntry
{
    public string Label { get; init; } = string.Empty;
    public string? LivePath { get; init; }
    public string? OwnerProfileId { get; init; }
    public long LiveSizeBytes { get; init; }
    public IReadOnlyList<string> ProfileIdsWithSnapshot { get; init; } = [];
    public bool HasNativePcSnapshot { get; init; }
}

/// <summary>
/// A timestamped ZIP backup created by BlueStar for a game's ReFix Mixed saves.
/// </summary>
public sealed record ReFixBackupInfo
{
    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; init; }
    public string? ProfileId { get; init; }
    public long SizeBytes { get; init; }
}
