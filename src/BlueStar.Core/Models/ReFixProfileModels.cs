using System;
using System.Collections.Generic;

namespace BlueStar.Core.Models;

/// <summary>
/// A ReFix Mixed local profile stored under %APPDATA%\ReFix\Profiles\&lt;id&gt;.
/// </summary>
public sealed record ReFixProfileInfo
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string SteamId { get; init; } = string.Empty;
    public string? AvatarPath { get; init; }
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
