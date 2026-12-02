using System;
using System.Collections.Generic;

namespace BlueStar.Core.Models;

/// <summary>
/// GPU detected locally on the user's machine (via DXGI on Windows or sysfs on Linux).
/// </summary>
public sealed record DetectedGpuInfo
{
    public string Name { get; init; } = string.Empty;
    public uint VendorId { get; init; }
    public uint DeviceId { get; init; }
    public int VramMb { get; init; }
    public bool IsDiscrete { get; init; }
    public string Source { get; init; } = "unknown";
    public int? MatchedScore { get; init; }
    public string? MatchedName { get; init; }
    public bool IsEstimated { get; init; }
}

/// <summary>
/// Local PC hardware summary stored strictly on-device for offline requirement comparisons.
/// </summary>
public sealed record HardwareProfile
{
    public string CpuName { get; init; } = string.Empty;
    public int CpuCores { get; init; }
    public int? CpuScore { get; init; }
    public string? MatchedCpuName { get; init; }
    public bool CpuEstimated { get; init; }

    public int RamMb { get; init; }
    public int RamGb => RamMb > 0 ? Math.Max(1, (int)Math.Round(RamMb / 1024.0)) : 0;

    public IReadOnlyList<DetectedGpuInfo> Gpus { get; init; } = [];
    public DetectedGpuInfo? PrimaryGpu => Gpus.Count > 0 ? Gpus[0] : null;
    public string OperatingSystem { get; init; } = Environment.OSVersion.VersionString;
    public DateTimeOffset DetectedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Parsed minimum or recommended hardware specification from Steam <c>pc_requirements</c>.
/// </summary>
public sealed record ParsedRequirementTier
{
    public string? RawProcessor { get; init; }
    public string? RawGraphics { get; init; }
    public int? MinRamGb { get; init; }
    public int? MinVramGb { get; init; }
    public long? StorageBytes { get; init; }

    public int? RequiredCpuScore { get; init; }
    public string? MatchedCpuName { get; init; }
    public bool CpuEstimated { get; init; }

    public int? RequiredGpuScore { get; init; }
    public string? MatchedGpuName { get; init; }
    public bool GpuEstimated { get; init; }
}

/// <summary>
/// Component-level comparison between the local PC and a target requirement tier.
/// </summary>
public sealed record RequirementComponentComparison
{
    public string Component { get; init; } = string.Empty;
    public string LocalValue { get; init; } = string.Empty;
    public string RequiredValue { get; init; } = string.Empty;
    public bool? Meets { get; init; }
    public int? DeltaPercent { get; init; }
    public bool IsEstimated { get; init; }
}

/// <summary>
/// Complete local evaluation of a game's minimum and recommended requirements.
/// </summary>
public sealed record RequirementsEvaluation
{
    public RequirementsVerdict Verdict { get; init; } = RequirementsVerdict.Unknown;
    public ParsedRequirementTier? Minimum { get; init; }
    public ParsedRequirementTier? Recommended { get; init; }
    public IReadOnlyList<RequirementComponentComparison> MinimumComponents { get; init; } = [];
    public IReadOnlyList<RequirementComponentComparison> RecommendedComponents { get; init; } = [];
    public string? UnknownReason { get; init; }
}
