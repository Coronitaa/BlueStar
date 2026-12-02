using System;
using System.Collections.Generic;

namespace BlueStar.Core.Models;

/// <summary>
/// Which online mod providers sit behind the BLU membership. The author chose to put every provider in BLU
/// (2026-11-30) although CurseForge, Nexus and Thunderstore terms are unclear on paid apps: see
/// docs/blu-terms-research.md. Set a provider to false here if it objects in writing.
/// </summary>
public static class ModProviderPolicy
{
    private static readonly IReadOnlyDictionary<string, bool> RequiresBluByProvider =
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["Workshop"] = true,       // Steam Web API terms do not forbid charging.
            ["Thunderstore"] = true,   // No published API terms: unclear (author decision).
            ["CurseForge"] = true,     // Key not shareable, authors can opt out of third-party distribution: unclear (author decision).
            ["Nexus"] = true,          // Registration with Nexus pending, terms silent on charging: unclear (author decision).
        };

    /// <summary>Unknown providers fail closed (require BLU).</summary>
    public static bool RequiresBlu(string provider) =>
        !RequiresBluByProvider.TryGetValue(provider, out var requires) || requires;

    public static bool IsAvailable(string provider, bool hasBlu) => hasBlu || !RequiresBlu(provider);
}
