using BlueStar.Core.Helpers;
using BlueStar.Infrastructure.Mods.Ue4ss;

namespace BlueStar.Infrastructure.Mods;

public enum GameRootKind
{
    /// <summary>No executable found below the install folder.</summary>
    Unknown,

    /// <summary>Folder with UnityPlayer.dll or a *_Data folder: where BepInEx / doorstop go.</summary>
    Unity,

    /// <summary>&lt;Project&gt;/Binaries/Win64|WinGDK holds the shipping exe; the root above it holds Content/Paks.</summary>
    Unreal,

    /// <summary>Best-guess game executable.</summary>
    Executable
}

/// <param name="RootDirectory">Folder that owns the game's data (Unity: exe folder; Unreal: the project folder with Content/Paks).</param>
/// <param name="ExeDirectory">Folder of the game executable (where DLL-proxy loaders such as winhttp.dll / dwmapi.dll go).</param>
public sealed record GameRoot(GameRootKind Kind, string RootDirectory, string ExeDirectory, string? ExePath);

/// <summary>
/// Finds the real game folder below an install path. Depots and store launchers often nest the game
/// (<c>&lt;install&gt;/GameName/Game.exe</c>, <c>&lt;install&gt;/depot_123/...</c>, <c>&lt;install&gt;/Pal/Binaries/Win64</c>), so
/// mod loaders must not assume the install folder itself is the game folder.
/// Unreal reuses <see cref="Ue4ssPaths.ResolveTarget"/>, the generic case reuses <see cref="ShortcutHelper.FindGameExecutables"/>.
/// </summary>
public static class GameRootResolver
{
    private const int MaxUnityDepth = 4;
    private static readonly string[] UnityDataMarkers = ["Managed", "il2cpp_data", "globalgamemanagers", "data.unity3d", "boot.config"];

    public static GameRoot? Resolve(string? installPath, string? gameName = null)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) return null;

        if (Ue4ssPaths.ResolveTarget(installPath) is { } unreal)
            return new GameRoot(GameRootKind.Unreal, unreal.ProjectDirectory, unreal.Directory, unreal.ExePath);

        if (FindUnityRoot(installPath) is { } unity)
        {
            var exe = Directory.EnumerateFiles(unity, "*.exe").FirstOrDefault(f => !Path.GetFileName(f).StartsWith("UnityCrashHandler", StringComparison.OrdinalIgnoreCase));
            return new GameRoot(GameRootKind.Unity, unity, unity, exe);
        }

        var best = ShortcutHelper.FindGameExecutables(installPath, gameName).FirstOrDefault();
        return best == null
            ? null
            : new GameRoot(GameRootKind.Executable, Path.GetDirectoryName(best)!, Path.GetDirectoryName(best)!, best);
    }

    /// <summary>
    /// Shallowest folder (breadth first, at most <see cref="MaxUnityDepth"/> levels) that has UnityPlayer.dll or a
    /// *_Data folder that looks like Unity data. Folders that also hold an exe win ties.
    /// </summary>
    public static string? FindUnityRoot(string installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) return null;

        var level = new List<string> { Path.GetFullPath(installPath) };
        for (var depth = 0; depth <= MaxUnityDepth && level.Count > 0; depth++)
        {
            var hits = level.Where(IsUnityRoot).ToList();
            if (hits.Count > 0) return hits.FirstOrDefault(HasExe) ?? hits[0];

            level = level.SelectMany(d => SafeSubdirectories(d)).ToList();
        }

        return null;
    }

    private static bool IsUnityRoot(string dir)
    {
        if (GameFileLocator.FindFile(dir, "UnityPlayer.dll") != null) return true;
        return SafeSubdirectories(dir, "*_Data").Any(data =>
            UnityDataMarkers.Any(m => GameFileLocator.FindDirectory(data, m) != null || GameFileLocator.FindFile(data, m) != null));
    }

    private static bool HasExe(string dir) => Directory.EnumerateFiles(dir, "*.exe").Any();

    private static IEnumerable<string> SafeSubdirectories(string dir, string pattern = "*")
    {
        try
        {
            return Directory.EnumerateDirectories(dir, pattern, new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }).Where(d => !Path.GetFileName(d).StartsWith('.')).ToList();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }
}
