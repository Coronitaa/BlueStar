using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;

namespace BlueStar.Core.Helpers;

/// <summary>
/// Picks the BepInEx builds that can work for a Unity game: BepInEx 5 / Unity.Mono for Mono games and
/// BepInEx 6 Unity.IL2CPP for IL2CPP games, always in the game's own bitness (a 32-bit game needs the x86 doorstop).
/// </summary>
public static class BepInExReleaseSelector
{
    /// <summary>Compatible releases, stable first, newest first. IL2CPP only has pre-releases, so they are always included for it.</summary>
    public static IReadOnlyList<BepInExRelease> ForEngine(IEnumerable<BepInExRelease> releases, EngineInfo? engine, bool includePreReleases = false)
    {
        var backend = engine?.UnityFlavor == UnityFlavor.IL2CPP ? UnityFlavor.IL2CPP : UnityFlavor.Mono;
        var arch = engine?.Architecture == TargetArchitecture.X86 ? "x86" : "x64";
        var allowPre = includePreReleases || backend == UnityFlavor.IL2CPP;

        return releases
            .Where(r => r.Backend == backend &&
                        r.Architecture.Equals(arch, StringComparison.OrdinalIgnoreCase) &&
                        (allowPre || !r.IsPreRelease))
            .OrderBy(r => r.IsPreRelease)
            .ThenByDescending(r => r.PublishedAt)
            .ToList();
    }
}
