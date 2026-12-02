using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Platforms;
using BlueStar.Infrastructure.Steam;

namespace BlueStar.Infrastructure.Instance;

/// <summary>
/// Adds an installed game to the library, from any folder or from a local platform library (Steam, Epic Games, Microsoft Store).
/// UI-free, so every head (WPF, Avalonia) imports the same way: engine detection, main exe, unique name, optional metadata.
/// </summary>
public sealed class GameImportService
{
    private readonly IInstanceManager _instances;
    private readonly IEngineDetector _engines;
    private readonly IMetadataProvider? _metadata;

    public GameImportService(IInstanceManager instances, IEngineDetector engines, IMetadataProvider? metadata = null)
    {
        _instances = instances;
        _engines = engines;
        _metadata = metadata;
    }

    /// <param name="exePath">The exe the user picked; null lets the engine detector choose.</param>
    public Task<GameInstance> ImportFolderAsync(string folder, string? name = null, uint appId = 0, string? exePath = null, CancellationToken ct = default)
    {
        var fallbackName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return ImportAsync(folder, string.IsNullOrWhiteSpace(name) ? fallbackName : name.Trim(), appId, InstanceOrigin.ImportedFolder, exePath, null, null, ct);
    }

    public Task<GameInstance> ImportSteamGameAsync(InstalledSteamGame game, CancellationToken ct = default) =>
        ImportAsync(game.FullPath, game.Name, game.AppId, InstanceOrigin.Steam, null, game.AppId > 0 ? game.AppId.ToString() : null, null, ct);

    public Task<GameInstance> ImportEpicGameAsync(InstalledEpicGame game, CancellationToken ct = default) =>
        ImportAsync(game.InstallLocation, game.DisplayName, 0, InstanceOrigin.EpicGames, game.ExecutableFullPath, game.AppName, null, ct);

    public Task<GameInstance> ImportMicrosoftStoreGameAsync(InstalledMicrosoftStoreGame game, CancellationToken ct = default) =>
        ImportAsync(game.InstallLocation, game.DisplayName, 0, InstanceOrigin.MicrosoftStore, game.ExecutablePath, game.PackageId, game.LogoPath, ct);

    private async Task<GameInstance> ImportAsync(
        string folder,
        string name,
        uint appId,
        InstanceOrigin origin,
        string? exePath,
        string? platformAppId,
        string? customIconPath,
        CancellationToken ct)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"Folder not found: {folder}");

        var existing = await _instances.GetAllAsync(ct).ConfigureAwait(false);
        var trimmed = folder.TrimEnd('\\', '/');
        var colliding = existing.FirstOrDefault(i => string.Equals(i.InstallPath?.TrimEnd('\\', '/'), trimmed, PathComparison));
        // Platform imports may repeat on purpose (the WPF library asks first); a plain folder may not.
        if (colliding != null && origin == InstanceOrigin.ImportedFolder)
            throw new InvalidOperationException($"This folder is already in the library as \"{colliding.Name}\".");

        var engine = await _engines.DetectEngineAsync(folder, ct).ConfigureAwait(false);
        var exe = File.Exists(exePath) ? exePath : _engines.FindPrimaryExecutable(folder, name);
        if (appId == 0 && _metadata != null && !string.IsNullOrWhiteSpace(name))
        {
            appId = await TryFindSteamAppIdByNameAsync(name, ct).ConfigureAwait(false);
        }
        var (meta, dlcs) = await TryGetMetadataAsync(appId, ct).ConfigureAwait(false);

        var instance = new GameInstance
        {
            Name = PathHelper.GenerateUniqueInstanceName(existing.Select(i => i.Name).ToList(), name),
            AppId = appId,
            InstallPath = folder,
            ExecutablePath = exe,
            Engine = engine,
            Metadata = meta,
            Dlcs = dlcs,
            Origin = origin,
            PlatformAppId = platformAppId,
            CustomIconPath = File.Exists(customIconPath) ? customIconPath : null,
            Status = File.Exists(exe) ? InstanceStatus.Ready : InstanceStatus.NotInstalled,
        };
        return await _instances.CreateAsync(instance, ct).ConfigureAwait(false);
    }

    private async Task<uint> TryFindSteamAppIdByNameAsync(string gameName, CancellationToken ct)
    {
        if (_metadata == null || string.IsNullOrWhiteSpace(gameName))
            return 0;

        try
        {
            var targetNormalized = NormalizeTitleForMatch(gameName);
            if (string.IsNullOrWhiteSpace(targetNormalized))
                return 0;

            var minSimilarity = targetNormalized.Length < 6 ? 0.85 : 0.75;
            var queries = BuildSearchQueries(gameName, targetNormalized);

            SteamStoreSearchItem? bestMatch = null;
            double bestScore = 0;

            foreach (var query in queries)
            {
                if (ct.IsCancellationRequested) break;

                var results = await _metadata.SearchStoreAsync(query, ct).ConfigureAwait(false);
                if (results.Count == 0) continue;

                foreach (var candidate in results)
                {
                    if (candidate.AppId == 0) continue;
                    var candidateNorm = NormalizeTitleForMatch(candidate.Name);
                    if (string.IsNullOrWhiteSpace(candidateNorm)) continue;

                    if (string.Equals(candidateNorm, targetNormalized, StringComparison.OrdinalIgnoreCase))
                        return candidate.AppId;

                    var score = ComputeSimilarity(targetNormalized, candidateNorm);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestMatch = candidate;
                    }
                }

                if (bestScore >= minSimilarity && bestMatch != null)
                    return bestMatch.AppId;
            }

            return bestScore >= minSimilarity && bestMatch != null ? bestMatch.AppId : 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return 0;
        }
    }

    private static List<string> BuildSearchQueries(string rawName, string targetNormalized)
    {
        var queries = new List<string>();
        void AddQuery(string? q)
        {
            var trimmed = q?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) &&
                !queries.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                queries.Add(trimmed);
            }
        }

        // 1. Normalized full title (with "&" -> "and")
        AddQuery(targetNormalized);

        // 2. Variant swapping "and" <-> "&"
        if (targetNormalized.Contains(" and ", StringComparison.OrdinalIgnoreCase))
            AddQuery(targetNormalized.Replace(" and ", " & ", StringComparison.OrdinalIgnoreCase));

        // 3. Title before subtitle separator (":" or " - ")
        var sepIdx = rawName.IndexOfAny([':', '–', '—']);
        if (sepIdx > 2)
            AddQuery(NormalizeTitleForMatch(rawName[..sepIdx]));

        // 4. Progressive word prefixes (first 2 words, then first word if >= 4 chars) to catch minor typos like "Fread" vs "Fred"
        var words = targetNormalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 2)
            AddQuery(string.Join(' ', words.Take(2)));
        if (words.Length > 1 && words[0].Length >= 4)
            AddQuery(words[0]);

        return queries;
    }

    private static double ComputeSimilarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return 1.0;

        var dist = LevenshteinDistance(a.ToLowerInvariant(), b.ToLowerInvariant());
        return 1.0 - (double)dist / Math.Max(a.Length, b.Length);
    }

    private static int LevenshteinDistance(string s, string t)
    {
        int n = s.Length, m = t.Length;
        var prev = new int[m + 1];
        var curr = new int[m + 1];
        for (int j = 0; j <= m; j++) prev[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = s[i - 1] == t[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[m];
    }

    private static string NormalizeTitleForMatch(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        var stripped = title
            .Replace("™", string.Empty)
            .Replace("®", string.Empty)
            .Replace("©", string.Empty)
            .Replace("&", " and ");

        Span<char> buffer = stackalloc char[stripped.Length];
        int idx = 0;
        bool prevSpace = true;
        foreach (var ch in stripped)
        {
            if (char.IsLetterOrDigit(ch))
            {
                buffer[idx++] = ch;
                prevSpace = false;
            }
            else if (!prevSpace)
            {
                buffer[idx++] = ' ';
                prevSpace = true;
            }
        }
        return new string(buffer[..idx]).Trim();
    }

    // Spacewar (480) is the ReFix placeholder id, not a real game.
    private async Task<(GameMetadata?, IReadOnlyList<DlcInfo>)> TryGetMetadataAsync(uint appId, CancellationToken ct)
    {
        if (_metadata == null || appId == 0 || appId == 480)
            return (null, []);
        try
        {
            return (await _metadata.GetMetadataAsync(appId, ct).ConfigureAwait(false),
                    await _metadata.GetDlcListAsync(appId, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, []); // offline: the game still imports, just without store art and DLC list
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
