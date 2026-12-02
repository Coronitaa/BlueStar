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
    public long PlaytimeSeconds { get; init; }
    public string? SyncLastHash { get; init; }
    public string? SyncLastTime { get; init; }
    public string? SyncLastRemoteHash { get; init; }
    public string? SyncLastRemoteTag { get; init; }
    public bool HasSyncMetadata => !string.IsNullOrWhiteSpace(SyncLastSyncOrHash);
    private string? SyncLastSyncOrHash => SyncLastTime ?? SyncLastHash;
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
