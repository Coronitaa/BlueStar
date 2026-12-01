using BlueStar.Core.Models;

namespace BlueStar.Infrastructure.Mods;

/// <summary>
/// Tells the user why a game folder cannot take mods. Microsoft Store / Xbox (GDK) installs live in
/// <c>WindowsApps</c> (read-only, encrypted) or in <c>XboxGames\&lt;Game&gt;\Content</c>, which is only writable when the Xbox app's
/// "Allow advanced management features" is on; writing there otherwise fails with "access denied" deep inside an install.
/// </summary>
public static class GameInstallAccess
{
    public static readonly LocalizedText XboxAdvice = new("String_ModAccessXboxAdvice",
        "In the Xbox app open Settings > General and turn on \"Allow advanced management features\", " +
        "then install (or move) the game to a normal drive folder such as XboxGames\\<Game>\\Content. " +
        "Games from Steam or Epic have no such limit.");

    /// <summary>User-facing reason when mods cannot be written to <paramref name="gameFolder"/>, or null when they can.</summary>
    public static LocalizedText? Diagnose(string? gameFolder)
    {
        if (string.IsNullOrWhiteSpace(gameFolder)) return null;

        var full = Path.GetFullPath(gameFolder);
        if (IsWindowsAppsPath(full))
        {
            return new LocalizedText("String_ModAccessWindowsApps",
                "This game is installed in WindowsApps ({0}), which Windows protects: files there are read-only and encrypted, so mods cannot be installed. {1}",
                full, XboxAdvice);
        }

        var probeDir = NearestExistingDirectory(full);
        if (probeDir == null || CanWrite(probeDir)) return null;

        return IsXboxGamesPath(full)
            ? new LocalizedText("String_ModAccessUnwritableXbox", "BlueStar cannot write to '{0}'. This looks like an Xbox install. {1}", probeDir, XboxAdvice)
            : new LocalizedText("String_ModAccessUnwritable", "BlueStar cannot write to '{0}'. Check that the folder is not read-only and that BlueStar may write to it.", probeDir);
    }

    public static bool IsWindowsAppsPath(string path) => ContainsSegment(path, "WindowsApps");

    public static bool IsXboxGamesPath(string path) => ContainsSegment(path, "XboxGames");

    private static bool ContainsSegment(string path, string segment) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Any(s => s.Equals(segment, StringComparison.OrdinalIgnoreCase));

    /// <summary>The path itself or its closest existing parent folder.</summary>
    public static string? NearestExistingDirectory(string path)
    {
        for (var dir = path; dir != null; dir = Path.GetDirectoryName(dir))
        {
            if (Directory.Exists(dir)) return dir;
        }

        return null;
    }

    private static bool CanWrite(string directory)
    {
        var probe = Path.Combine(directory, $".bluestar_write_{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
