using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BlueStar.Infrastructure.Platforms;

/// <summary>
/// Model representing a detected game installed via Epic Games Launcher (legacy or v2).
/// </summary>
public record InstalledEpicGame(
    string AppName,
    string DisplayName,
    string InstallLocation,
    string? LaunchExecutable,
    long SizeOnDiskBytes,
    string? CatalogNamespace = null,
    string? CatalogItemId = null)
{
    public string? ExecutableFullPath => !string.IsNullOrWhiteSpace(LaunchExecutable)
        ? Path.Combine(InstallLocation, LaunchExecutable.Replace('/', Path.DirectorySeparatorChar))
        : null;

    public string FormattedSize => SizeOnDiskBytes switch
    {
        >= 1024L * 1024L * 1024L => $"{SizeOnDiskBytes / (1024.0 * 1024.0 * 1024.0):F1} GB",
        >= 1024L * 1024L => $"{SizeOnDiskBytes / (1024.0 * 1024.0):F1} MB",
        > 0 => $"{SizeOnDiskBytes / 1024.0:F1} KB",
        _ => "Installed"
    };
}

/// <summary>
/// Scans local Epic Games Launcher v2 (<c>com.epicgames.eglv2</c>) and legacy manifests to discover installed titles.
/// </summary>
public static class EpicGamesLibraryScanner
{
    public static async Task<IReadOnlyList<InstalledEpicGame>> ScanInstalledGamesAsync(CancellationToken ct = default)
    {
        return await Task.Run(() => ScanInstalledGamesSync(ct), ct).ConfigureAwait(false);
    }

    public static bool IsGameInstalled(string? appName, string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
            return false;

        var eglV2Dirs = GetEglV2RootDirectories();
        if (!OperatingSystem.IsWindows() && !eglV2Dirs.Any(Directory.Exists))
            return Directory.Exists(installPath);

        var installed = ScanInstalledGamesSync(CancellationToken.None);
        if (!string.IsNullOrWhiteSpace(appName))
        {
            return installed.Any(g =>
                string.Equals(g.AppName, appName, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(g.InstallLocation));
        }

        var normalized = NormalizePath(installPath);
        return installed.Any(g =>
            string.Equals(NormalizePath(g.InstallLocation), normalized, StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<InstalledEpicGame> ScanInstalledGamesSync(CancellationToken ct)
    {
        var eglV2Dirs = GetEglV2RootDirectories();
        var legacyManifestDirs = OperatingSystem.IsWindows() ? GetManifestDirectories() : [];
        string? launcherDatPath = null;
        if (OperatingSystem.IsWindows())
        {
            var commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!string.IsNullOrWhiteSpace(commonAppData))
            {
                launcherDatPath = Path.Combine(commonAppData, "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat");
            }
        }

        return ScanInstalledGamesFromSources(eglV2Dirs, legacyManifestDirs, launcherDatPath, ct);
    }

    internal static IReadOnlyList<InstalledEpicGame> ScanInstalledGamesFromSources(
        IEnumerable<string> eglV2RootDirs,
        IEnumerable<string> legacyManifestDirs,
        string? launcherInstalledDatPath,
        CancellationToken ct = default)
    {
        var candidates = new List<InstalledEpicGame>();

        foreach (var v2Root in eglV2RootDirs)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(v2Root) || !Directory.Exists(v2Root)) continue;
            TryScanEglV2Directory(v2Root, candidates, ct);
        }

        foreach (var dir in legacyManifestDirs)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

            try
            {
                foreach (var itemFile in Directory.EnumerateFiles(dir, "*.item"))
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        var game = ParseItemManifest(itemFile);
                        if (game != null && Directory.Exists(game.InstallLocation))
                        {
                            candidates.Add(game);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // Fallback: LauncherInstalled.dat when neither v2 nor legacy .item manifests found anything
        if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(launcherInstalledDatPath))
        {
            TryReadLauncherInstalledDat(launcherInstalledDatPath, candidates, ct);
        }

        // Deduplicate by AppName AND normalized InstallLocation, preferring richer entries
        var byApp = new Dictionary<string, InstalledEpicGame>(StringComparer.OrdinalIgnoreCase);
        var byPath = new Dictionary<string, InstalledEpicGame>(StringComparer.OrdinalIgnoreCase);

        foreach (var game in candidates)
        {
            var normPath = NormalizePath(game.InstallLocation);

            if (byApp.TryGetValue(game.AppName, out var existingByApp))
            {
                var preferred = PickRicher(existingByApp, game);
                byApp[game.AppName] = preferred;
                byPath[NormalizePath(preferred.InstallLocation)] = preferred;
                continue;
            }

            if (byPath.TryGetValue(normPath, out var existingByPath))
            {
                var preferred = PickRicher(existingByPath, game);
                byPath[normPath] = preferred;
                byApp[preferred.AppName] = preferred;
                continue;
            }

            byApp[game.AppName] = game;
            byPath[normPath] = game;
        }

        return byApp.Values
            .OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static InstalledEpicGame PickRicher(InstalledEpicGame first, InstalledEpicGame second)
    {
        int Score(InstalledEpicGame g)
        {
            int s = 0;
            if (!string.IsNullOrWhiteSpace(g.LaunchExecutable)) s += 4;
            if (g.SizeOnDiskBytes > 0) s += 2;
            if (!string.Equals(g.DisplayName, g.AppName, StringComparison.OrdinalIgnoreCase)) s += 1;
            return s;
        }

        return Score(second) > Score(first) ? second : first;
    }

    private static string NormalizePath(string path) => path.TrimEnd('\\', '/');

    private static List<string> GetEglV2RootDirectories()
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            dirs.Add(Path.Combine(localAppData, "com.epicgames.eglv2"));
        }

        if (!OperatingSystem.IsWindows())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                dirs.Add(Path.Combine(home, ".local", "share", "com.epicgames.eglv2"));
            }
        }

        return dirs.ToList();
    }

    private static List<string> GetManifestDirectories()
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(commonAppData))
        {
            dirs.Add(Path.Combine(commonAppData, "Epic", "EpicGamesLauncher", "Data", "Manifests"));
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher")
                                ?? Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Epic Games\EpicGamesLauncher");
                if (key?.GetValue("AppDataPath") is string appDataPath && !string.IsNullOrWhiteSpace(appDataPath))
                {
                    dirs.Add(Path.Combine(appDataPath, "Manifests"));
                }
            }
            catch { }
        }

        return dirs.ToList();
    }

    private sealed record EglV2InstallEntry(
        string InstallationId,
        string ArtifactId,
        string? ItemId,
        string? Namespace,
        string Dir,
        string? LaunchExecutable,
        bool Complete,
        bool Removed,
        string? ParentInstallationId);

    private sealed record CatalogCacheEntry(string? Title, bool IsNonGameCategory);

    private static void TryScanEglV2Directory(string rootDir, List<InstalledEpicGame> results, CancellationToken ct)
    {
        var installationsPath = Path.Combine(rootDir, "installations.jsonl");
        if (!File.Exists(installationsPath))
            return;

        // Replay append-only journal in order; latest record per installationId wins
        var latestByInstallId = new Dictionary<string, EglV2InstallEntry>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var fs = new FileStream(installationsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (ct.IsCancellationRequested) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;

                    // Line 1 header contains "entries" / "version" and no installationId
                    if (root.TryGetProperty("entries", out _) && !root.TryGetProperty("installationId", out _))
                        continue;

                    var installationId = GetString(root, "installationId");
                    var artifactId = GetString(root, "artifactId");
                    if (string.IsNullOrWhiteSpace(installationId) || string.IsNullOrWhiteSpace(artifactId))
                        continue;

                    var dir = GetString(root, "dir") ?? string.Empty;
                    var itemId = GetString(root, "itemId");
                    var ns = GetString(root, "namespace");
                    var launchExe = GetString(root, "launchExecutable");
                    var parentId = GetString(root, "parentInstallationId");

                    bool complete = !root.TryGetProperty("complete", out var completeProp) ||
                                    completeProp.ValueKind != JsonValueKind.False;
                    bool removed = (root.TryGetProperty("removed", out var remProp) && remProp.ValueKind == JsonValueKind.True) ||
                                   (root.TryGetProperty("deleted", out var delProp) && delProp.ValueKind == JsonValueKind.True);

                    latestByInstallId[installationId] = new EglV2InstallEntry(
                        installationId,
                        artifactId,
                        itemId,
                        ns,
                        dir,
                        string.IsNullOrWhiteSpace(launchExe) ? null : launchExe,
                        complete,
                        removed,
                        string.IsNullOrWhiteSpace(parentId) ? null : parentId);
                }
                catch { }
            }
        }
        catch
        {
            return;
        }

        if (latestByInstallId.Count == 0)
            return;

        var catalogLookup = LoadEglV2CatalogCache(Path.Combine(rootDir, "cache", "prod", "catalog-cache.json"));
        var (libraryByItem, libraryByApp) = LoadEglV2LibraryTitles(Path.Combine(rootDir, "cache", "prod", "account"));
        var (sizeByItem, sizeByApp) = LoadEglV2DiskSizeCache(Path.Combine(rootDir, "cache", "disk-size-cache.json"));

        foreach (var entry in latestByInstallId.Values)
        {
            if (ct.IsCancellationRequested) break;

            if (!entry.Complete || entry.Removed)
                continue;

            // Skip sub-packages / DLC chunks attached to a parent installation
            if (!string.IsNullOrWhiteSpace(entry.ParentInstallationId))
                continue;

            // Skip Unreal Engine / non-game tools
            if (string.Equals(entry.Namespace, "ue", StringComparison.OrdinalIgnoreCase) ||
                entry.ArtifactId.StartsWith("UE_", StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.IsNullOrWhiteSpace(entry.Dir) || !Directory.Exists(entry.Dir))
                continue;

            string? displayName = null;
            if (!string.IsNullOrWhiteSpace(entry.ItemId) && catalogLookup.TryGetValue(entry.ItemId, out var catEntry))
            {
                if (catEntry.IsNonGameCategory)
                    continue;
                displayName = catEntry.Title;
            }

            if (string.IsNullOrWhiteSpace(displayName) && !string.IsNullOrWhiteSpace(entry.ItemId))
                libraryByItem.TryGetValue(entry.ItemId, out displayName);

            if (string.IsNullOrWhiteSpace(displayName))
                libraryByApp.TryGetValue(entry.ArtifactId, out displayName);

            if (string.IsNullOrWhiteSpace(displayName))
            {
                var folderName = Path.GetFileName(NormalizePath(entry.Dir));
                displayName = !string.IsNullOrWhiteSpace(folderName) ? folderName : entry.ArtifactId;
            }

            long sizeBytes = 0;
            if (!string.IsNullOrWhiteSpace(entry.ItemId) && sizeByItem.TryGetValue(entry.ItemId, out var itemBytes))
                sizeBytes = itemBytes;
            else if (sizeByApp.TryGetValue(entry.ArtifactId, out var appBytes))
                sizeBytes = appBytes;
            else
                sizeBytes = ReadManifestSummarySize(Path.Combine(rootDir, "cache", "manifest-summaries", $"{entry.InstallationId}.json"));

            results.Add(new InstalledEpicGame(
                AppName: entry.ArtifactId,
                DisplayName: displayName,
                InstallLocation: entry.Dir,
                LaunchExecutable: entry.LaunchExecutable,
                SizeOnDiskBytes: sizeBytes,
                CatalogNamespace: entry.Namespace,
                CatalogItemId: entry.ItemId));
        }
    }

    private static Dictionary<string, CatalogCacheEntry> LoadEglV2CatalogCache(string path)
    {
        var result = new Dictionary<string, CatalogCacheEntry>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var doc = JsonDocument.Parse(fs);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object)
                return result;

            foreach (var prop in items.EnumerateObject())
            {
                var wrapper = prop.Value;
                var item = wrapper.TryGetProperty("item", out var inner) && inner.ValueKind == JsonValueKind.Object
                    ? inner
                    : wrapper;

                if (item.ValueKind != JsonValueKind.Object) continue;

                var title = GetString(item, "title");
                bool isNonGame = false;
                if (item.TryGetProperty("categories", out var catsProp) && catsProp.ValueKind == JsonValueKind.Array)
                {
                    var paths = catsProp.EnumerateArray()
                        .Where(c => c.ValueKind == JsonValueKind.Object)
                        .Select(c => GetString(c, "path") ?? string.Empty)
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .ToList();

                    if (paths.Count > 0 &&
                        !paths.Any(p => string.Equals(p, "games", StringComparison.OrdinalIgnoreCase)) &&
                        paths.Any(p => p.Equals("engines", StringComparison.OrdinalIgnoreCase) ||
                                       p.Equals("plugins", StringComparison.OrdinalIgnoreCase) ||
                                       p.Equals("assets", StringComparison.OrdinalIgnoreCase)))
                    {
                        isNonGame = true;
                    }
                }

                result[prop.Name] = new CatalogCacheEntry(title, isNonGame);
            }
        }
        catch { }

        return result;
    }

    private static (Dictionary<string, string> ByItem, Dictionary<string, string> ByApp) LoadEglV2LibraryTitles(string accountRootDir)
    {
        var byItem = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byApp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(accountRootDir)) return (byItem, byApp);

        try
        {
            foreach (var libFile in Directory.EnumerateFiles(accountRootDir, "library-cache.json", SearchOption.AllDirectories))
            {
                try
                {
                    using var fs = new FileStream(libFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var doc = JsonDocument.Parse(fs);
                    if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var entry in items.EnumerateArray())
                    {
                        var title = GetString(entry, "title");
                        if (string.IsNullOrWhiteSpace(title)) continue;

                        if (entry.TryGetProperty("appId", out var appIdObj) && appIdObj.ValueKind == JsonValueKind.Object)
                        {
                            var itemId = GetString(appIdObj, "itemId");
                            var appName = GetString(appIdObj, "appName");
                            if (!string.IsNullOrWhiteSpace(itemId) && !byItem.ContainsKey(itemId))
                                byItem[itemId] = title;
                            if (!string.IsNullOrWhiteSpace(appName) && !byApp.ContainsKey(appName))
                                byApp[appName] = title;
                        }
                    }
                }
                catch { }
            }
        }
        catch { }

        return (byItem, byApp);
    }

    private static (Dictionary<string, long> ByItem, Dictionary<string, long> ByApp) LoadEglV2DiskSizeCache(string path)
    {
        var byItem = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var byApp = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return (byItem, byApp);

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var doc = JsonDocument.Parse(fs);
            if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                return (byItem, byApp);

            foreach (var entry in entries.EnumerateArray())
            {
                if (!TryReadJsonLong(entry, "bytes", out var bytes) || bytes <= 0)
                    continue;

                if (entry.TryGetProperty("app_id", out var appIdObj) && appIdObj.ValueKind == JsonValueKind.Object)
                {
                    var itemId = GetString(appIdObj, "itemId");
                    var appName = GetString(appIdObj, "appName");
                    if (!string.IsNullOrWhiteSpace(itemId))
                        byItem[itemId] = bytes;
                    if (!string.IsNullOrWhiteSpace(appName))
                        byApp[appName] = bytes;
                }
            }
        }
        catch { }

        return (byItem, byApp);
    }

    private static long ReadManifestSummarySize(string path)
    {
        if (!File.Exists(path)) return 0;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var doc = JsonDocument.Parse(fs);
            if (TryReadJsonLong(doc.RootElement, "installSize", out var size) && size > 0)
                return size;
        }
        catch { }

        return 0;
    }

    private static bool TryReadJsonLong(JsonElement obj, string propertyName, out long value)
    {
        value = 0;
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return false;
        if (prop.TryGetInt64(out value))
            return true;
        if (prop.TryGetDouble(out var dbl) && double.IsFinite(dbl))
        {
            value = (long)Math.Round(dbl);
            return true;
        }
        return false;
    }

    private static InstalledEpicGame? ParseItemManifest(string itemFilePath)
    {
        using var stream = File.OpenRead(itemFilePath);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
            return null;

        var appName = GetString(root, "AppName");
        var displayName = GetString(root, "DisplayName");
        var installLocation = GetString(root, "InstallLocation");
        if (string.IsNullOrWhiteSpace(appName) || string.IsNullOrWhiteSpace(installLocation))
            return null;

        var catalogNamespace = GetString(root, "CatalogNamespace");
        var catalogItemId = GetString(root, "CatalogItemId");

        // Skip Unreal Engine / non-game tools
        if (string.Equals(catalogNamespace, "ue", StringComparison.OrdinalIgnoreCase) ||
            appName.StartsWith("UE_", StringComparison.OrdinalIgnoreCase))
            return null;

        if (root.TryGetProperty("bIsApplication", out var isAppProp) && isAppProp.ValueKind == JsonValueKind.False)
            return null;

        if (root.TryGetProperty("AppCategories", out var catsProp) && catsProp.ValueKind == JsonValueKind.Array)
        {
            var cats = catsProp.EnumerateArray()
                .Where(c => c.ValueKind == JsonValueKind.String)
                .Select(c => c.GetString() ?? string.Empty)
                .ToList();
            if (cats.Count > 0 &&
                !cats.Any(c => string.Equals(c, "games", StringComparison.OrdinalIgnoreCase)) &&
                cats.Any(c => c.Equals("engines", StringComparison.OrdinalIgnoreCase) ||
                              c.Equals("plugins", StringComparison.OrdinalIgnoreCase) ||
                              c.Equals("assets", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
        }

        var launchExecutable = GetString(root, "LaunchExecutable");
        long installSize = 0;
        if (root.TryGetProperty("InstallSize", out var sizeProp) && sizeProp.TryGetInt64(out var parsedSize))
            installSize = parsedSize;

        return new InstalledEpicGame(
            AppName: appName,
            DisplayName: string.IsNullOrWhiteSpace(displayName) ? appName : displayName,
            InstallLocation: installLocation,
            LaunchExecutable: launchExecutable,
            SizeOnDiskBytes: installSize,
            CatalogNamespace: catalogNamespace,
            CatalogItemId: catalogItemId);
    }

    private static void TryReadLauncherInstalledDat(string datPath, List<InstalledEpicGame> results, CancellationToken ct)
    {
        if (!File.Exists(datPath)) return;

        try
        {
            using var stream = File.OpenRead(datPath);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("InstallationList", out var list) || list.ValueKind != JsonValueKind.Array)
                return;

            foreach (var entry in list.EnumerateArray())
            {
                if (ct.IsCancellationRequested) break;
                var appName = GetString(entry, "AppName");
                var installLocation = GetString(entry, "InstallLocation");
                var ns = GetString(entry, "NamespaceId");
                var itemId = GetString(entry, "ItemId");

                if (string.IsNullOrWhiteSpace(appName) || string.IsNullOrWhiteSpace(installLocation))
                    continue;
                if (string.Equals(ns, "ue", StringComparison.OrdinalIgnoreCase) ||
                    appName.StartsWith("UE_", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!Directory.Exists(installLocation))
                    continue;

                var displayName = Path.GetFileName(NormalizePath(installLocation));
                results.Add(new InstalledEpicGame(
                    AppName: appName,
                    DisplayName: string.IsNullOrWhiteSpace(displayName) ? appName : displayName,
                    InstallLocation: installLocation,
                    LaunchExecutable: null,
                    SizeOnDiskBytes: 0,
                    CatalogNamespace: ns,
                    CatalogItemId: itemId));
            }
        }
        catch { }
    }

    private static string? GetString(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }
}
