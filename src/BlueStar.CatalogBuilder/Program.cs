using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Catalog;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace BlueStar.CatalogBuilder;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.WriteLine("==================================================");
        Console.WriteLine("   BlueStar Steam Catalog Builder & Snapshotter   ");
        Console.WriteLine("==================================================");

        string outputDir = Path.GetFullPath("catalog-dist");
        string? apiKey = Environment.GetEnvironmentVariable("STEAM_API_KEY");
        string? fromExisting = null;
        string? communityStatsOut = null;
        int? limit = null;
        int? enrichLimit = null;
        bool skipEnrich = false;
        bool communityStatsOnly = false;
        int version = int.Parse(DateTime.UtcNow.ToString("yyyyMMdd"));
        string downloadUrl = "https://github.com/Coronitaa/BlueStar-Catalog/releases/latest/download/catalog.sqlite.zst";

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length) outputDir = Path.GetFullPath(args[++i]);
            else if (args[i] == "--api-key" && i + 1 < args.Length) apiKey = args[++i];
            else if (args[i] == "--from-existing" && i + 1 < args.Length) fromExisting = Path.GetFullPath(args[++i]);
            else if (args[i] == "--limit" && i + 1 < args.Length && int.TryParse(args[++i], out var lim)) limit = lim;
            else if (args[i] == "--enrich-limit" && i + 1 < args.Length && int.TryParse(args[++i], out var elim)) enrichLimit = elim;
            else if (args[i] == "--no-enrich") skipEnrich = true;
            else if (args[i] == "--community-stats-only") communityStatsOnly = true;
            else if (args[i] == "--version" && i + 1 < args.Length && int.TryParse(args[++i], out var ver)) version = ver;
            else if (args[i] == "--download-url" && i + 1 < args.Length) downloadUrl = args[++i];
            else if (args[i] == "--community-stats-out" && i + 1 < args.Length) communityStatsOut = Path.GetFullPath(args[++i]);
        }

        Directory.CreateDirectory(outputDir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BlueStar-CatalogBuilder/1.0 (+https://github.com/Coronitaa/BlueStar)");

        if (communityStatsOnly)
        {
            var outPath = communityStatsOut ?? Path.Combine(outputDir, "community-stats.json");
            await BuildCommunityStatsSnapshotAsync(http, downloadUrl, outPath).ConfigureAwait(false);
            Console.WriteLine("==================================================");
            Console.WriteLine("ACTUALIZACIÓN DE COMMUNITY STATS FINALIZADA");
            Console.WriteLine("==================================================");
            return 0;
        }

        string sqlitePath = Path.Combine(outputDir, "catalog.sqlite");
        string zstdPath = Path.Combine(outputDir, "catalog.sqlite.zst");
        string manifestPath = Path.Combine(outputDir, "catalog-manifest.json");

        if (File.Exists(sqlitePath)) File.Delete(sqlitePath);
        if (File.Exists(zstdPath)) File.Delete(zstdPath);
        if (File.Exists(manifestPath)) File.Delete(manifestPath);

        int totalApps = 0;

        if (!string.IsNullOrWhiteSpace(fromExisting))
        {
            if (!File.Exists(fromExisting))
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"Error: Archivo de base de datos no encontrado: {fromExisting}");
                Console.ResetColor();
                return 1;
            }

            Console.WriteLine($"[1/6] Clonando base de datos existente desde: {fromExisting}");
            File.Copy(fromExisting, sqlitePath, overwrite: true);

            var repo = new LocalCatalogRepository(NullLogger<LocalCatalogRepository>.Instance, sqlitePath);
            await repo.InitializeAsync().ConfigureAwait(false);
            totalApps = await repo.GetCountAsync().ConfigureAwait(false);
            Console.WriteLine($"✓ Base clonada con {totalApps:N0} apps existentes.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("Aviso: No se proporcionó una Steam Web API Key.");
                Console.WriteLine("Valve retiró el endpoint público sin autenticación (ISteamApps/GetAppList/v2).");
                Console.WriteLine("Para descargar el catálogo completo de 150.000+ juegos directamente de Valve en segundos,");
                Console.WriteLine("se requiere una clave gratuita de Steam (https://steamcommunity.com/dev/apikey).");
                Console.WriteLine();
                Console.WriteLine("Uso:");
                Console.WriteLine("  dotnet run --project src/BlueStar.CatalogBuilder -- --api-key <TU_STEAM_KEY>");
                Console.WriteLine("  O empaquetar una base existente:");
                Console.WriteLine("  dotnet run --project src/BlueStar.CatalogBuilder -- --from-existing <PATH_TO_SQLITE>");
                Console.ResetColor();
                return 1;
            }

            Console.WriteLine($"[1/6] Inicializando nueva base de catálogo en: {sqlitePath}");
            var repo = new LocalCatalogRepository(NullLogger<LocalCatalogRepository>.Instance, sqlitePath);
            await repo.InitializeAsync().ConfigureAwait(false);

            Console.WriteLine("[2/6] Sincronizando catálogo desde Steam IStoreService/GetAppList/v1...");
            var sw = Stopwatch.StartNew();
            totalApps = await SteamCatalogSnapshotService.SyncFromSteamWebToRepositoryAsync(http, repo, apiKey, startAppId: 0).ConfigureAwait(false);
            sw.Stop();
            Console.WriteLine($"✓ Ingestados {totalApps:N0} juegos en {sw.Elapsed.TotalSeconds:F1}s.");
        }

        // Enrichment phase (Tags, release dates, reviews, platforms, prices)
        if (!skipEnrich)
        {
            Console.WriteLine("[3/6] Enriqueciendo metadatos (tags, fechas, precios y reseñas) vía Store Browse API...");
            var repo = new LocalCatalogRepository(NullLogger<LocalCatalogRepository>.Instance, sqlitePath);
            await repo.InitializeAsync().ConfigureAwait(false);

            var allAppIds = await repo.GetAllAppIdsAsync().ConfigureAwait(false);
            var toEnrich = enrichLimit.HasValue ? allAppIds.Take(enrichLimit.Value).ToList() : allAppIds;

            Console.WriteLine($"  -> Procesando {toEnrich.Count:N0} apps en lotes de 100 con concurrencia controlada...");
            var enrichSw = Stopwatch.StartNew();
            var lastReportedPercent = -1;

            var totalEnriched = await SteamCatalogSnapshotService.EnrichCatalogMetadataAsync(
                http,
                repo,
                toEnrich,
                batchSize: 100,
                maxConcurrency: 6,
                progressCallback: (done, total) =>
                {
                    var pct = (int)((double)done / total * 100);
                    if (pct != lastReportedPercent && pct % 10 == 0)
                    {
                        lastReportedPercent = pct;
                        Console.WriteLine($"  -> Progreso: {done:N0} / {total:N0} apps ({pct}%) [{enrichSw.Elapsed.TotalSeconds:F0}s]");
                    }
                }).ConfigureAwait(false);

            enrichSw.Stop();
            Console.WriteLine($"✓ Enriquecimiento completado: {totalEnriched:N0} juegos procesados en {enrichSw.Elapsed.TotalSeconds:F1}s.");

            Console.WriteLine("[3b/6] Enriqueciendo tamaños de disco, DLCs, EULA y Steam Deck vía Steam3 PICS (sin rate limits)...");
            var picsSw = Stopwatch.StartNew();
            var lastPicsPct = -1;
            var picsCount = await SteamCatalogSnapshotService.EnrichSpecsViaPicsAsync(
                repo,
                toEnrich,
                batchSize: 100,
                progressCallback: (done, total) =>
                {
                    var pct = (int)((double)done / total * 100);
                    if (pct != lastPicsPct && pct % 10 == 0)
                    {
                        lastPicsPct = pct;
                        Console.WriteLine($"  -> PICS: {done:N0} / {total:N0} apps ({pct}%) [{picsSw.Elapsed.TotalSeconds:F0}s]");
                    }
                }).ConfigureAwait(false);
            picsSw.Stop();
            Console.WriteLine($"✓ PICS completado: {picsCount:N0} apps con tamaño/specs en {picsSw.Elapsed.TotalSeconds:F1}s.");
        }
        else
        {
            Console.WriteLine("[3/6] Omitiendo fase de enriquecimiento (--no-enrich).");
        }

        Console.WriteLine("[4/6] Estableciendo metadatos, optimizando SQLite e índices FTS5...");
        {
            var repo = new LocalCatalogRepository(NullLogger<LocalCatalogRepository>.Instance, sqlitePath);
            await repo.InitializeAsync().ConfigureAwait(false);
            await repo.SetMetadataAsync("snapshot_version", version.ToString()).ConfigureAwait(false);
            await repo.SetMetadataAsync("identity_complete", "1").ConfigureAwait(false);
            await repo.SetMetadataAsync("expected_app_count", totalApps.ToString()).ConfigureAwait(false);
            await repo.SetMetadataAsync("last_sync_at", DateTimeOffset.UtcNow.ToString("O")).ConfigureAwait(false);
        }

        // Optimize SQLite and rebuild FTS
        SqliteConnection.ClearAllPools();
        GC.Collect();
        GC.WaitForPendingFinalizers();

        var csb = new SqliteConnectionStringBuilder { DataSource = sqlitePath, Mode = SqliteOpenMode.ReadWrite };
        await using (var conn = new SqliteConnection(csb.ToString()))
        {
            await conn.OpenAsync().ConfigureAwait(false);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = DELETE;
                UPDATE apps SET header_image_url = NULL
                WHERE header_image_url LIKE 'https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/%/header.jpg'
                   OR header_image_url LIKE 'https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/%/header.jpg';
                INSERT INTO apps_fts(apps_fts) VALUES('rebuild');
                PRAGMA optimize;
                VACUUM;
            """;
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        SqliteConnection.ClearAllPools();
        GC.Collect();
        GC.WaitForPendingFinalizers();

        var uncompressedBytes = new FileInfo(sqlitePath).Length;
        Console.WriteLine($"✓ Base SQLite optimizada. Tamaño: {uncompressedBytes / (1024.0 * 1024.0):F2} MB");

        Console.WriteLine("[5/6] Comprimiendo con Zstandard (Nivel 19)...");
        var compSw = Stopwatch.StartNew();
        await SteamCatalogSnapshotService.CompressToZstdAsync(sqlitePath, zstdPath, compressionLevel: 19).ConfigureAwait(false);
        compSw.Stop();

        var compressedBytes = new FileInfo(zstdPath).Length;
        var ratio = (1.0 - ((double)compressedBytes / uncompressedBytes)) * 100.0;
        Console.WriteLine($"✓ Comprimido Zstandard generado en {compSw.Elapsed.TotalSeconds:F1}s.");
        Console.WriteLine($"  Tamaño: {compressedBytes / (1024.0 * 1024.0):F2} MB ({ratio:F1}% de reducción)");

        Console.WriteLine("[6/6] Calculando SHA-256 y generando catalog-manifest.json...");
        string sha256;
        await using (var stream = File.OpenRead(zstdPath))
        {
            var hash = await SHA256.HashDataAsync(stream).ConfigureAwait(false);
            sha256 = Convert.ToHexString(hash).ToLowerInvariant();
        }

        var manifest = new CatalogManifest
        {
            Version = version,
            GeneratedAt = DateTimeOffset.UtcNow,
            TotalApps = totalApps,
            Sha256 = sha256,
            DownloadUrl = downloadUrl,
            CompressedSizeBytes = compressedBytes,
            FormatVersion = "1.0"
        };

        var manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(manifestPath, manifestJson).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(communityStatsOut))
        {
            await BuildCommunityStatsSnapshotAsync(http, downloadUrl, communityStatsOut).ConfigureAwait(false);
        }

        Console.WriteLine($"✓ Manifest generado en: {manifestPath}");
        Console.WriteLine($"  - Versión: {version}");
        Console.WriteLine($"  - Total Apps: {totalApps:N0}");
        Console.WriteLine($"  - SHA256: {sha256}");
        Console.WriteLine($"  - URL de descarga: {downloadUrl}");
        Console.WriteLine("==================================================");
        Console.WriteLine("COMPILACIÓN DE SNAPSHOT FINALIZADA CON ÉXITO");
        Console.WriteLine("==================================================");
        return 0;
    }

    private static async Task BuildCommunityStatsSnapshotAsync(HttpClient http, string catalogDownloadUrl, string outPath)
    {
        Console.WriteLine("[+] Generando snapshot semanal de estadísticas comunitarias...");
        var secrets = BlueStar.Infrastructure.Storage.BundledSecrets.Load();
        var statsBase = Environment.GetEnvironmentVariable("BLUESTAR_COMMUNITY_STATS_URL") ?? secrets?.CommunityStatsUrl ?? string.Empty;
        var ratingsBase = Environment.GetEnvironmentVariable("BLUESTAR_RATINGS_URL") ?? secrets?.EmulatorRatingsUrl ?? string.Empty;

        CommunityStatsSnapshot? prevSnapshot = null;
        try
        {
            var prevUrl = catalogDownloadUrl.Replace("catalog.sqlite.zst", "community-stats.json", StringComparison.OrdinalIgnoreCase);
            using var prevResp = await http.GetAsync(prevUrl).ConfigureAwait(false);
            if (prevResp.IsSuccessStatusCode)
            {
                var prevJson = await prevResp.Content.ReadAsStringAsync().ConfigureAwait(false);
                prevSnapshot = JsonSerializer.Deserialize<CommunityStatsSnapshot>(prevJson);
            }
        }
        catch { }

        async Task<List<CommunityStatSnapshotItem>> FetchStatsListAsync(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(statsBase)) return [];
            try
            {
                using var resp = await http.GetAsync($"{statsBase.TrimEnd('/')}{endpoint}").ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return [];
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                    return [];

                static long? TryReadCount(JsonElement el, params string[] names)
                {
                    foreach (var name in names)
                    {
                        if (el.TryGetProperty(name, out var prop) && prop.TryGetInt64(out var val))
                            return val;
                    }
                    return null;
                }

                var list = new List<CommunityStatSnapshotItem>();
                foreach (var el in results.EnumerateArray())
                {
                    uint appId = el.TryGetProperty("appId", out var a) && a.TryGetUInt32(out var id) ? id : 0;
                    if (appId == 0) continue;
                    string? name = el.TryGetProperty("name", out var n) ? n.GetString() : null;
                    long? dl = TryReadCount(el, "downloadCount", "downloads", "instances", "count", "total");
                    long? pt = el.TryGetProperty("playtimeSeconds", out var p) && p.TryGetInt64(out var ps) ? ps : null;
                    list.Add(new CommunityStatSnapshotItem { AppId = appId, Name = name, DownloadCount = dl, PlaytimeSeconds = pt });
                }
                return list;
            }
            catch { return []; }
        }

        var mostPlayed = await FetchStatsListAsync("/api/stats/most-played").ConfigureAwait(false);
        var trending = await FetchStatsListAsync("/api/stats/trending").ConfigureAwait(false);

        if (mostPlayed.Count == 0 && prevSnapshot?.MostPlayed is { Count: > 0 })
        {
            Console.WriteLine($"  ! Conservando mostPlayed previo ({prevSnapshot.MostPlayed.Count} items) porque la respuesta remota vino vacía.");
            mostPlayed = prevSnapshot.MostPlayed;
        }
        if (trending.Count == 0 && prevSnapshot?.Trending is { Count: > 0 })
        {
            Console.WriteLine($"  ! Conservando trending previo ({prevSnapshot.Trending.Count} items) porque la respuesta remota vino vacía.");
            trending = prevSnapshot.Trending;
        }

        var ratings = new Dictionary<string, EmulatorRatingSnapshotEntry>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(ratingsBase))
        {
            try
            {
                using var resp = await http.GetAsync($"{ratingsBase.TrimEnd('/')}/ratings/all").ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                            int pos = prop.Value.TryGetProperty("positive", out var pEl) && pEl.TryGetInt32(out var pv) ? pv : 0;
                            int neg = prop.Value.TryGetProperty("negative", out var nEl) && nEl.TryGetInt32(out var nv) ? nv : 0;
                            int prevPos = 0, prevNeg = 0;
                            if (prevSnapshot?.EmulatorRatings != null && prevSnapshot.EmulatorRatings.TryGetValue(prop.Name, out var prevEntry))
                            {
                                prevPos = prevEntry.Positive;
                                prevNeg = prevEntry.Negative;
                            }
                            ratings[prop.Name] = new EmulatorRatingSnapshotEntry
                            {
                                Positive = pos,
                                Negative = neg,
                                LastWeekPositive = Math.Max(0, pos - prevPos),
                                LastWeekNegative = Math.Max(0, neg - prevNeg)
                            };
                        }
                    }
                }
            }
            catch { }
        }

        if (ratings.Count == 0 && prevSnapshot?.EmulatorRatings is { Count: > 0 })
        {
            Console.WriteLine($"  ! Conservando emulatorRatings previo ({prevSnapshot.EmulatorRatings.Count} entradas) porque la respuesta remota vino vacía.");
            ratings = new Dictionary<string, EmulatorRatingSnapshotEntry>(prevSnapshot.EmulatorRatings, StringComparer.OrdinalIgnoreCase);
        }

        var snapshot = new CommunityStatsSnapshot
        {
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            MostPlayed = mostPlayed,
            Trending = trending,
            EmulatorRatings = ratings
        };
        var outDir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrWhiteSpace(outDir)) Directory.CreateDirectory(outDir);
        var tmpPath = outPath + ".tmp";
        await File.WriteAllTextAsync(tmpPath, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true })).ConfigureAwait(false);
        File.Move(tmpPath, outPath, overwrite: true);
        Console.WriteLine($"✓ community-stats.json generado ({mostPlayed.Count} most-played, {trending.Count} trending, {ratings.Count} ratings)");
    }
}
