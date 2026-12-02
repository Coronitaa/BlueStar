using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace BlueStar.Core.Helpers;

/// <summary>
/// Helper methods for path manipulation and game folder creation.
/// </summary>
public static partial class PathHelper
{
    // Windows rules on every OS: the games run under Wine on Linux, where ':' '?' '*' break DOS path mapping.
    private const string WindowsInvalidNameChars = "\"<>|:*?\\/";

    /// <summary>
    /// Sanitizes a string for use as a folder name by replacing invalid path characters.
    /// </summary>
    public static string SanitizeFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Game";
        var sanitized = new string(name.Select(c => c < 32 || WindowsInvalidNameChars.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "Game" : sanitized;
    }

    /// <summary>
    /// Ensures that <paramref name="selectedFolder"/> includes a subfolder with <paramref name="gameName"/>.
    /// If <paramref name="selectedFolder"/> already ends with <paramref name="gameName"/>, returns it as-is.
    /// </summary>
    public static string EnsureGameSubfolder(string selectedFolder, string gameName)
    {
        if (string.IsNullOrWhiteSpace(selectedFolder))
            return string.Empty;

        var cleanFolder = selectedFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var folderLeafName = Path.GetFileName(cleanFolder);
        var safeGameName = SanitizeFolderName(gameName);

        if (string.Equals(folderLeafName, safeGameName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(folderLeafName, gameName, StringComparison.OrdinalIgnoreCase) ||
            cleanFolder.EndsWith(Path.DirectorySeparatorChar + safeGameName, StringComparison.OrdinalIgnoreCase) ||
            cleanFolder.EndsWith(Path.AltDirectorySeparatorChar + safeGameName, StringComparison.OrdinalIgnoreCase) ||
            cleanFolder.EndsWith(Path.DirectorySeparatorChar + gameName, StringComparison.OrdinalIgnoreCase) ||
            cleanFolder.EndsWith(Path.AltDirectorySeparatorChar + gameName, StringComparison.OrdinalIgnoreCase))
        {
            return cleanFolder;
        }

        return Path.Combine(cleanFolder, safeGameName);
    }

    /// <summary>
    /// Generates a unique instance name to prevent naming collisions.
    /// If an instance named "Game" already exists, returns "Game (2)", "Game (3)", etc.
    /// </summary>
    public static string GenerateUniqueInstanceName(IEnumerable<string> existingNames, string baseName)
    {
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "Game";
        var existingSet = new HashSet<string>(
            (existingNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)),
            StringComparer.OrdinalIgnoreCase);

        if (!existingSet.Contains(baseName))
            return baseName;

        var match = System.Text.RegularExpressions.Regex.Match(baseName.Trim(), @"^(.*?)\s*\(\d+\)$");
        var rootName = match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value)
            ? match.Groups[1].Value.Trim()
            : baseName.Trim();

        int index = 2;
        while (existingSet.Contains($"{rootName} ({index})") || existingSet.Contains($"{baseName} ({index})"))
        {
            index++;
        }
        return $"{rootName} ({index})";
    }

    /// <summary>
    /// Generates a unique installation path to prevent folder collisions with existing instances.
    /// </summary>
    public static string GenerateUniqueInstallPath(string baseDirectory, string gameName, IEnumerable<string>? existingPaths = null)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            baseDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");
        }

        var existingSet = new HashSet<string>(
            (existingPaths ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            StringComparer.OrdinalIgnoreCase);

        var sanitized = SanitizeFolderName(gameName);
        var targetPath = EnsureGameSubfolder(baseDirectory, sanitized);
        var cleanTarget = targetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!existingSet.Contains(cleanTarget))
            return cleanTarget;

        int index = 2;
        while (true)
        {
            var candidateName = $"{sanitized} ({index})";
            var candidatePath = Path.Combine(baseDirectory, candidateName).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!existingSet.Contains(candidatePath))
            {
                return candidatePath;
            }
            index++;
        }
    }

    /// <summary>
    /// Returns true if <paramref name="childPath"/> is located inside <paramref name="parentPath"/>.
    /// </summary>
    public static bool IsSubPathOf(string childPath, string parentPath)
    {
        if (string.IsNullOrWhiteSpace(childPath) || string.IsNullOrWhiteSpace(parentPath))
            return false;

        try
        {
            var relative = Path.GetRelativePath(parentPath, childPath);
            return !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
        }
        catch
        {
            return false;
        }
    }

    private const long MaxConfigFileBytes = 256 * 1024;

    private static readonly EnumerationOptions AppIdScanOptions = new()
    {
        RecurseSubdirectories = true,
        MaxRecursionDepth = 4,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
    };

    [GeneratedRegex(@"^\s*(?:AppId|SteamAppId|MaskAppId)\s*=\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex IniAppIdRegex();

    [GeneratedRegex(@"""(?:appid|app_id|SteamAppId)""\s*:\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SmokeApiAppIdRegex();

    /// <summary>
    /// Scans an imported game folder in a single depth-bounded pass for a Steam AppId
    /// (checking <c>steam_appid.txt</c>, emulator <c>.ini</c> files, and <c>*SmokeAPI*.json</c>).
    /// </summary>
    public static Task<uint> DetectSteamAppIdFromFolderAsync(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return Task.FromResult(0u);

        return Task.Run<uint>(() =>
        {
            uint iniCandidate = 0;
            uint smokeCandidate = 0;

            try
            {
                foreach (var f in Directory.EnumerateFiles(folderPath, "*", AppIdScanOptions))
                {
                    var name = Path.GetFileName(f);
                    if (name.Equals("steam_appid.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var info = new FileInfo(f);
                            if (info.Length <= 64)
                            {
                                var text = File.ReadAllText(f).Trim();
                                if (uint.TryParse(text, out var id) && id > 0 && id != 480)
                                    return id;
                            }
                        }
                        catch { }
                    }
                    else if (iniCandidate == 0 && name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var info = new FileInfo(f);
                            if (info.Length <= MaxConfigFileBytes)
                            {
                                var text = File.ReadAllText(f);
                                var match = IniAppIdRegex().Match(text);
                                if (match.Success && uint.TryParse(match.Groups[1].Value, out var id) && id > 0 && id != 480)
                                    iniCandidate = id;
                            }
                        }
                        catch { }
                    }
                    else if (smokeCandidate == 0
                             && name.Contains("SmokeAPI", StringComparison.OrdinalIgnoreCase)
                             && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var info = new FileInfo(f);
                            if (info.Length <= MaxConfigFileBytes)
                            {
                                var text = File.ReadAllText(f);
                                var match = SmokeApiAppIdRegex().Match(text);
                                if (match.Success && uint.TryParse(match.Groups[1].Value, out var id) && id > 0 && id != 480)
                                    smokeCandidate = id;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            return iniCandidate != 0 ? iniCandidate : smokeCandidate;
        });
    }
}
