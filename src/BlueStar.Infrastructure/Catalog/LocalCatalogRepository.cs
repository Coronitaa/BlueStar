using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Catalog;

/// <summary>
/// SQLite FTS5-backed local catalog repository providing offline search, deterministic sorting,
/// and faceted querying across the entire application catalog.
/// </summary>
public sealed class LocalCatalogRepository : ILocalCatalogRepository
{
    private readonly string _dbPath;
    private readonly ILogger<LocalCatalogRepository> _logger;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _initialized;
    private bool _disposed;
    private CatalogCompleteness? _completenessCache;
    private DateTimeOffset _completenessCachedAt;

    public LocalCatalogRepository(ILogger<LocalCatalogRepository> logger, string? dbPath = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (!string.IsNullOrWhiteSpace(dbPath))
        {
            _dbPath = dbPath;
        }
        else
        {
            var appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "BlueStar", "catalog");
            Directory.CreateDirectory(appData);
            _dbPath = Path.Combine(appData, "catalog.sqlite");
        }

        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        _connectionString = csb.ToString();
    }

    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized) return;

            var dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);

            using var pragmaCmd = connection.CreateCommand();
            pragmaCmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY; PRAGMA cache_size = -32000;";
            await pragmaCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS apps (
                        app_id INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        normalized_name TEXT NOT NULL,
                        compact_name TEXT NOT NULL,
                        app_type TEXT NOT NULL,
                        last_modified INTEGER NOT NULL,
                        price_change_number INTEGER NOT NULL DEFAULT 0,
                        review_percent INTEGER,
                        review_count INTEGER,
                        positive_reviews INTEGER,
                        negative_reviews INTEGER,
                        rating_updated_at INTEGER,
                        header_image_url TEXT,
                        price_text TEXT,
                        discount_percent INTEGER NOT NULL DEFAULT 0,
                        release_date_text TEXT,
                        has_windows INTEGER NOT NULL DEFAULT 1,
                        has_mac INTEGER NOT NULL DEFAULT 0,
                        has_linux INTEGER NOT NULL DEFAULT 0,
                        is_nsfw INTEGER NOT NULL DEFAULT 0,
                        has_drm INTEGER NOT NULL DEFAULT 0,
                        has_external_launcher INTEGER NOT NULL DEFAULT 0,
                        tag_ids TEXT,
                        release_date_utc INTEGER,
                        price_cents INTEGER,
                        drm_name TEXT,
                        launcher_name TEXT,
                        dlc_count INTEGER NOT NULL DEFAULT 0,
                        anticheat_name TEXT,
                        account_name TEXT,
                        eula_name TEXT,
                        is_enriched INTEGER NOT NULL DEFAULT 0,
                        storage_mb INTEGER,
                        min_ram_mb INTEGER,
                        rec_ram_mb INTEGER,
                        min_vram_mb INTEGER,
                        rec_vram_mb INTEGER,
                        min_cpu_score INTEGER,
                        rec_cpu_score INTEGER,
                        min_gpu_score INTEGER,
                        rec_gpu_score INTEGER,
                        steam_deck_compat INTEGER NOT NULL DEFAULT 0
                    );

                    CREATE TABLE IF NOT EXISTS catalog_metadata (
                        key TEXT PRIMARY KEY,
                        value TEXT NOT NULL
                    );
                    """;
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            const int TargetSchemaVersion = 3;
            int currentVersion = 0;
            using (var verCmd = connection.CreateCommand())
            {
                verCmd.CommandText = "PRAGMA user_version;";
                var verObj = await verCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (verObj != null && verObj != DBNull.Value)
                    currentVersion = Convert.ToInt32(verObj, CultureInfo.InvariantCulture);
            }

            // Migrate legacy columns/backfill only when upgrading from schema v0/v1/v2
            if (currentVersion < TargetSchemaVersion)
            {
                using (var altCmd = connection.CreateCommand())
                {
                    foreach (var alterSql in new[]
                    {
                        "ALTER TABLE apps ADD COLUMN release_date_utc INTEGER;",
                        "ALTER TABLE apps ADD COLUMN price_cents INTEGER;",
                        "ALTER TABLE apps ADD COLUMN drm_name TEXT;",
                        "ALTER TABLE apps ADD COLUMN launcher_name TEXT;",
                        "ALTER TABLE apps ADD COLUMN dlc_count INTEGER DEFAULT 0;",
                        "ALTER TABLE apps ADD COLUMN anticheat_name TEXT;",
                        "ALTER TABLE apps ADD COLUMN account_name TEXT;",
                        "ALTER TABLE apps ADD COLUMN eula_name TEXT;",
                        "ALTER TABLE apps ADD COLUMN is_enriched INTEGER DEFAULT 0;",
                        "ALTER TABLE apps ADD COLUMN storage_mb INTEGER;",
                        "ALTER TABLE apps ADD COLUMN min_ram_mb INTEGER;",
                        "ALTER TABLE apps ADD COLUMN rec_ram_mb INTEGER;",
                        "ALTER TABLE apps ADD COLUMN min_vram_mb INTEGER;",
                        "ALTER TABLE apps ADD COLUMN rec_vram_mb INTEGER;",
                        "ALTER TABLE apps ADD COLUMN min_cpu_score INTEGER;",
                        "ALTER TABLE apps ADD COLUMN rec_cpu_score INTEGER;",
                        "ALTER TABLE apps ADD COLUMN min_gpu_score INTEGER;",
                        "ALTER TABLE apps ADD COLUMN rec_gpu_score INTEGER;",
                        "ALTER TABLE apps ADD COLUMN steam_deck_compat INTEGER DEFAULT 0;"
                    })
                    {
                        altCmd.CommandText = alterSql;
                        try { await altCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false); } catch { }
                    }
                }

                // Backfill release_date_utc and price_cents for legacy rows if any exist
                using (var backfillCmd = connection.CreateCommand())
                {
                    backfillCmd.CommandText = """
                        SELECT app_id, release_date_text, price_text 
                        FROM apps 
                        WHERE (release_date_utc IS NULL AND release_date_text IS NOT NULL AND release_date_text != '')
                           OR (price_cents IS NULL AND price_text IS NOT NULL AND price_text != '');
                        """;
                    var toUpdate = new List<(uint id, long? relUtc, int? prcCents)>();
                    using (var reader = await backfillCmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            var id = (uint)reader.GetInt64(0);
                            var relText = reader.IsDBNull(1) ? null : reader.GetString(1);
                            var prcText = reader.IsDBNull(2) ? null : reader.GetString(2);
                            toUpdate.Add((id, ParseReleaseDateToUtcSeconds(relText), ParsePriceToCents(prcText)));
                        }
                    }

                    if (toUpdate.Count > 0)
                    {
                        using var updateTx = connection.BeginTransaction();
                        using var upCmd = connection.CreateCommand();
                        upCmd.Transaction = updateTx;
                        upCmd.CommandText = "UPDATE apps SET release_date_utc = @rel, price_cents = @prc WHERE app_id = @id;";
                        var pId = upCmd.Parameters.Add("@id", Microsoft.Data.Sqlite.SqliteType.Integer);
                        var pRel = upCmd.Parameters.Add("@rel", Microsoft.Data.Sqlite.SqliteType.Integer);
                        var pPrc = upCmd.Parameters.Add("@prc", Microsoft.Data.Sqlite.SqliteType.Integer);

                        foreach (var (id, rel, prc) in toUpdate)
                        {
                            pId.Value = id;
                            pRel.Value = rel.HasValue ? rel.Value : DBNull.Value;
                            pPrc.Value = prc.HasValue ? prc.Value : DBNull.Value;
                            await upCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        }
                        await updateTx.CommitAsync(ct).ConfigureAwait(false);
                    }
                }
            }

            // Normalized tag index table (v2): replaces full-table tag_ids LIKE scans
            using (var tagTableCmd = connection.CreateCommand())
            {
                tagTableCmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS app_tags (
                        tag_id INTEGER NOT NULL,
                        app_id INTEGER NOT NULL,
                        PRIMARY KEY (tag_id, app_id)
                    ) WITHOUT ROWID;
                    CREATE INDEX IF NOT EXISTS idx_app_tags_app ON app_tags(app_id);
                    """;
                await tagTableCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            if (currentVersion < TargetSchemaVersion)
            {
                await BackfillAppTagsIfNeededAsync(connection, ct).ConfigureAwait(false);
                using var setVerCmd = connection.CreateCommand();
                setVerCmd.CommandText = $"PRAGMA user_version = {TargetSchemaVersion};";
                await setVerCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            bool ftsExisted;
            using (var checkCmd = connection.CreateCommand())
            {
                checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'apps_fts';";
                ftsExisted = Convert.ToInt64(await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false)) > 0;
            }

            using (var idxCmd = connection.CreateCommand())
            {
                idxCmd.CommandText = """
                    CREATE INDEX IF NOT EXISTS idx_apps_normalized ON apps(normalized_name);
                    CREATE INDEX IF NOT EXISTS idx_apps_compact ON apps(compact_name);
                    CREATE INDEX IF NOT EXISTS idx_apps_review_percent ON apps(review_percent);
                    CREATE INDEX IF NOT EXISTS idx_apps_last_modified ON apps(last_modified);
                    CREATE INDEX IF NOT EXISTS idx_apps_release_utc ON apps(release_date_utc);
                    CREATE INDEX IF NOT EXISTS idx_apps_price_cents ON apps(price_cents);
                    CREATE INDEX IF NOT EXISTS idx_apps_type ON apps(app_type);
                    CREATE INDEX IF NOT EXISTS idx_apps_windows ON apps(has_windows);
                    CREATE INDEX IF NOT EXISTS idx_apps_nsfw ON apps(is_nsfw);
                    CREATE INDEX IF NOT EXISTS idx_apps_drm ON apps(has_drm);
                    CREATE INDEX IF NOT EXISTS idx_apps_review_count ON apps(review_count);
                    CREATE INDEX IF NOT EXISTS idx_apps_discount ON apps(discount_percent);
                    CREATE INDEX IF NOT EXISTS idx_apps_storage_mb ON apps(storage_mb);
                    CREATE INDEX IF NOT EXISTS idx_apps_min_ram_mb ON apps(min_ram_mb);
                    CREATE INDEX IF NOT EXISTS idx_apps_min_gpu_score ON apps(min_gpu_score);
                    CREATE INDEX IF NOT EXISTS idx_apps_rec_ram_mb ON apps(rec_ram_mb);
                    CREATE INDEX IF NOT EXISTS idx_apps_rec_gpu_score ON apps(rec_gpu_score);
                    CREATE INDEX IF NOT EXISTS idx_apps_has_min_specs ON apps(app_id) WHERE min_ram_mb IS NOT NULL OR min_gpu_score IS NOT NULL OR min_cpu_score IS NOT NULL OR min_vram_mb IS NOT NULL;
                    CREATE INDEX IF NOT EXISTS idx_apps_has_rec_specs ON apps(app_id) WHERE rec_ram_mb IS NOT NULL OR rec_gpu_score IS NOT NULL OR rec_cpu_score IS NOT NULL OR rec_vram_mb IS NOT NULL;
                    CREATE INDEX IF NOT EXISTS idx_apps_deck_compat ON apps(steam_deck_compat);

                    CREATE VIRTUAL TABLE IF NOT EXISTS apps_fts USING fts5(
                        name,
                        normalized_name,
                        compact_name,
                        content='apps',
                        content_rowid='app_id',
                        tokenize = 'unicode61 remove_diacritics 2'
                    );

                    CREATE TRIGGER IF NOT EXISTS apps_ai AFTER INSERT ON apps BEGIN
                        INSERT INTO apps_fts(rowid, name, normalized_name, compact_name)
                        VALUES (new.app_id, new.name, new.normalized_name, new.compact_name);
                    END;

                    CREATE TRIGGER IF NOT EXISTS apps_ad AFTER DELETE ON apps BEGIN
                        INSERT INTO apps_fts(apps_fts, rowid, name, normalized_name, compact_name)
                        VALUES ('delete', old.app_id, old.name, old.normalized_name, old.compact_name);
                    END;

                    CREATE TRIGGER IF NOT EXISTS apps_au AFTER UPDATE ON apps BEGIN
                        INSERT INTO apps_fts(apps_fts, rowid, name, normalized_name, compact_name)
                        VALUES ('delete', old.app_id, old.name, old.normalized_name, old.compact_name);
                        INSERT INTO apps_fts(rowid, name, normalized_name, compact_name)
                        VALUES (new.app_id, new.name, new.normalized_name, new.compact_name);
                    END;
                    """;
                await idxCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var needsRebuild = !ftsExisted;
            if (ftsExisted)
            {
                using var checkCmd = connection.CreateCommand();
                checkCmd.CommandText = "SELECT 1 FROM apps_fts_docsize LIMIT 1;";
                try
                {
                    var hasFtsData = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) != null;
                    if (!hasFtsData)
                    {
                        checkCmd.CommandText = "SELECT 1 FROM apps LIMIT 1;";
                        var hasApps = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) != null;
                        if (hasApps)
                        {
                            needsRebuild = true;
                        }
                    }
                }
                catch
                {
                    // Ignore if shadow table is not accessible
                }
            }

            if (needsRebuild)
            {
                using var rebuildCmd = connection.CreateCommand();
                rebuildCmd.CommandText = "INSERT INTO apps_fts(apps_fts) VALUES('rebuild');";
                try { await rebuildCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false); } catch { }
            }

            _initialized = true;
            _logger.LogInformation("LocalCatalogRepository initialized at {Path}", _dbPath);
        }
        finally
        {
            _lock.Release();
        }
    }

    public static long? ParseReleaseDateToUtcSeconds(string? text)
    {
        var dt = Search.SearchPipeline.ParseReleaseDate(text);
        if (dt == null) return null;
        return new DateTimeOffset(DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc)).ToUnixTimeSeconds();
    }

    public static int? ParsePriceToCents(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lower = text.ToLowerInvariant();
        if (lower.Contains("free") || lower.Contains("gratis") || lower == "$0" || lower == "$0.00" || lower == "0€")
            return 0;

        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsDigit(ch) || ch == '.' || ch == ',') sb.Append(ch);
        }
        var cleaned = sb.ToString().Replace(',', '.');
        if (decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out var val))
        {
            return (int)Math.Round(val * 100);
        }
        return null;
    }

    /// <inheritdoc />
    public async Task UpsertAppsAsync(IEnumerable<CatalogAppItem> apps, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        using var transaction = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;

        cmd.CommandText = """
            INSERT INTO apps (
                app_id, name, normalized_name, compact_name, app_type, last_modified,
                price_change_number, review_percent, review_count, positive_reviews,
                negative_reviews, rating_updated_at, header_image_url, price_text,
                discount_percent, release_date_text, has_windows, has_mac, has_linux,
                is_nsfw, has_drm, has_external_launcher, tag_ids, release_date_utc, price_cents,
                drm_name, launcher_name, dlc_count, anticheat_name, account_name, eula_name, is_enriched
            ) VALUES (
                @app_id, @name, @normalized_name, @compact_name, @app_type, @last_modified,
                @price_change_number, @review_percent, @review_count, @positive_reviews,
                @negative_reviews, @rating_updated_at, @header_image_url, @price_text,
                @discount_percent, @release_date_text, @has_windows, @has_mac, @has_linux,
                @is_nsfw, @has_drm, @has_external_launcher, @tag_ids, @release_date_utc, @price_cents,
                @drm_name, @launcher_name, @dlc_count, @anticheat_name, @account_name, @eula_name, @is_enriched
            )
            ON CONFLICT(app_id) DO UPDATE SET
                name = excluded.name,
                normalized_name = excluded.normalized_name,
                compact_name = excluded.compact_name,
                app_type = excluded.app_type,
                last_modified = excluded.last_modified,
                price_change_number = excluded.price_change_number,
                review_percent = COALESCE(excluded.review_percent, apps.review_percent),
                review_count = COALESCE(excluded.review_count, apps.review_count),
                positive_reviews = COALESCE(excluded.positive_reviews, apps.positive_reviews),
                negative_reviews = COALESCE(excluded.negative_reviews, apps.negative_reviews),
                rating_updated_at = COALESCE(excluded.rating_updated_at, apps.rating_updated_at),
                header_image_url = COALESCE(excluded.header_image_url, apps.header_image_url),
                price_text = COALESCE(excluded.price_text, apps.price_text),
                discount_percent = excluded.discount_percent,
                release_date_text = COALESCE(excluded.release_date_text, apps.release_date_text),
                has_windows = excluded.has_windows,
                has_mac = excluded.has_mac,
                has_linux = excluded.has_linux,
                is_nsfw = excluded.is_nsfw,
                has_drm = CASE WHEN excluded.has_drm = 1 OR (excluded.drm_name IS NOT NULL AND excluded.drm_name != '') THEN 1 ELSE apps.has_drm END,
                has_external_launcher = CASE WHEN excluded.has_external_launcher = 1 OR (excluded.launcher_name IS NOT NULL AND excluded.launcher_name != '') THEN 1 ELSE apps.has_external_launcher END,
                drm_name = COALESCE(excluded.drm_name, apps.drm_name),
                launcher_name = COALESCE(excluded.launcher_name, apps.launcher_name),
                dlc_count = CASE WHEN excluded.dlc_count > 0 THEN excluded.dlc_count ELSE apps.dlc_count END,
                anticheat_name = COALESCE(excluded.anticheat_name, apps.anticheat_name),
                account_name = COALESCE(excluded.account_name, apps.account_name),
                eula_name = COALESCE(excluded.eula_name, apps.eula_name),
                is_enriched = CASE WHEN excluded.is_enriched = 1 THEN 1 ELSE apps.is_enriched END,
                tag_ids = COALESCE(excluded.tag_ids, apps.tag_ids),
                release_date_utc = COALESCE(excluded.release_date_utc, apps.release_date_utc),
                price_cents = COALESCE(excluded.price_cents, apps.price_cents);
            """;

        var pAppId = cmd.Parameters.Add("@app_id", SqliteType.Integer);
        var pName = cmd.Parameters.Add("@name", SqliteType.Text);
        var pNorm = cmd.Parameters.Add("@normalized_name", SqliteType.Text);
        var pCompact = cmd.Parameters.Add("@compact_name", SqliteType.Text);
        var pType = cmd.Parameters.Add("@app_type", SqliteType.Text);
        var pLastMod = cmd.Parameters.Add("@last_modified", SqliteType.Integer);
        var pPriceChg = cmd.Parameters.Add("@price_change_number", SqliteType.Integer);
        var pRevPct = cmd.Parameters.Add("@review_percent", SqliteType.Integer);
        var pRevCnt = cmd.Parameters.Add("@review_count", SqliteType.Integer);
        var pPosRev = cmd.Parameters.Add("@positive_reviews", SqliteType.Integer);
        var pNegRev = cmd.Parameters.Add("@negative_reviews", SqliteType.Integer);
        var pRatingDate = cmd.Parameters.Add("@rating_updated_at", SqliteType.Integer);
        var pImg = cmd.Parameters.Add("@header_image_url", SqliteType.Text);
        var pPrice = cmd.Parameters.Add("@price_text", SqliteType.Text);
        var pDiscount = cmd.Parameters.Add("@discount_percent", SqliteType.Integer);
        var pRelease = cmd.Parameters.Add("@release_date_text", SqliteType.Text);
        var pWin = cmd.Parameters.Add("@has_windows", SqliteType.Integer);
        var pMac = cmd.Parameters.Add("@has_mac", SqliteType.Integer);
        var pLin = cmd.Parameters.Add("@has_linux", SqliteType.Integer);
        var pNsfw = cmd.Parameters.Add("@is_nsfw", SqliteType.Integer);
        var pDrm = cmd.Parameters.Add("@has_drm", SqliteType.Integer);
        var pLauncher = cmd.Parameters.Add("@has_external_launcher", SqliteType.Integer);
        var pTags = cmd.Parameters.Add("@tag_ids", SqliteType.Text);
        var pReleaseUtc = cmd.Parameters.Add("@release_date_utc", SqliteType.Integer);
        var pPriceCents = cmd.Parameters.Add("@price_cents", SqliteType.Integer);
        var pDrmName = cmd.Parameters.Add("@drm_name", SqliteType.Text);
        var pLauncherName = cmd.Parameters.Add("@launcher_name", SqliteType.Text);
        var pDlcCount = cmd.Parameters.Add("@dlc_count", SqliteType.Integer);
        var pAntiCheat = cmd.Parameters.Add("@anticheat_name", SqliteType.Text);
        var pAccount = cmd.Parameters.Add("@account_name", SqliteType.Text);
        var pEula = cmd.Parameters.Add("@eula_name", SqliteType.Text);
        var pIsEnriched = cmd.Parameters.Add("@is_enriched", SqliteType.Integer);

        foreach (var app in apps)
        {
            ct.ThrowIfCancellationRequested();

            pAppId.Value = app.AppId;
            pName.Value = app.Name;
            pNorm.Value = string.IsNullOrWhiteSpace(app.NormalizedName)
                ? DeterministicNormalizer.Normalize(app.Name)
                : app.NormalizedName;
            pCompact.Value = string.IsNullOrWhiteSpace(app.CompactName)
                ? DeterministicNormalizer.ToCompactKey(app.Name)
                : app.CompactName;
            pType.Value = app.AppType;
            pLastMod.Value = app.LastModified;
            pPriceChg.Value = app.PriceChangeNumber;
            pRevPct.Value = (object?)app.ReviewPercent ?? DBNull.Value;
            pRevCnt.Value = (object?)app.ReviewCount ?? DBNull.Value;
            pPosRev.Value = (object?)app.PositiveReviews ?? DBNull.Value;
            pNegRev.Value = (object?)app.NegativeReviews ?? DBNull.Value;
            pRatingDate.Value = app.RatingUpdatedAt.HasValue
                ? app.RatingUpdatedAt.Value.ToUnixTimeSeconds()
                : DBNull.Value;
            pImg.Value = (object?)app.HeaderImageUrl ?? DBNull.Value;
            pPrice.Value = (object?)app.PriceText ?? DBNull.Value;
            pDiscount.Value = app.DiscountPercent;
            pRelease.Value = (object?)app.ReleaseDateText ?? DBNull.Value;
            pWin.Value = app.HasWindows ? 1 : 0;
            pMac.Value = app.HasMac ? 1 : 0;
            pLin.Value = app.HasLinux ? 1 : 0;
            pNsfw.Value = app.IsNsfw ? 1 : 0;
            pDrm.Value = (app.HasDrm || !string.IsNullOrWhiteSpace(app.DrmName)) ? 1 : 0;
            pLauncher.Value = (app.HasExternalLauncher || !string.IsNullOrWhiteSpace(app.LauncherName)) ? 1 : 0;
            pTags.Value = app.TagIds.Count > 0
                ? "," + string.Join(',', app.TagIds) + ","
                : DBNull.Value;
            pReleaseUtc.Value = (object?)app.ReleaseDateUtc
                ?? (ParseReleaseDateToUtcSeconds(app.ReleaseDateText) ?? (object)DBNull.Value);
            pPriceCents.Value = (object?)app.PriceCents
                ?? (ParsePriceToCents(app.PriceText) ?? (object)DBNull.Value);
            pDrmName.Value = (object?)app.DrmName ?? DBNull.Value;
            pLauncherName.Value = (object?)app.LauncherName ?? DBNull.Value;
            pDlcCount.Value = app.DlcCount.HasValue ? app.DlcCount.Value : 0;
            pAntiCheat.Value = (object?)app.AntiCheatName ?? DBNull.Value;
            pAccount.Value = (object?)app.AccountName ?? DBNull.Value;
            pEula.Value = (object?)app.EulaName ?? DBNull.Value;
            pIsEnriched.Value = app.IsEnriched ? 1 : 0;

            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            if (app.TagIds.Count > 0)
            {
                await SyncAppTagsAsync(connection, transaction, app.AppId, app.TagIds, ct).ConfigureAwait(false);
            }
        }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            _completenessCache = null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<CatalogAppItem?> GetByAppIdAsync(uint appId, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM apps WHERE app_id = @id LIMIT 1";
        cmd.Parameters.AddWithValue("@id", appId);

        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return ReadApp(reader);
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CatalogAppItem>> SearchCandidatesAsync(string term, int limit = 100, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(term))
        {
            return [];
        }

        // 1. Direct AppID lookup
        if (SteamQueryParser.TryParseAppId(term, out var appId))
        {
            var single = await GetByAppIdAsync(appId, ct).ConfigureAwait(false);
            if (single != null) return [single];
        }

        var normalized = DeterministicNormalizer.Normalize(term);
        var compact = DeterministicNormalizer.ToCompactKey(term);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        var results = new List<CatalogAppItem>();
        var seenIds = new HashSet<uint>();

        // 2. Exact match check (Name, NormalizedName, or CompactName)
        using (var exactCmd = connection.CreateCommand())
        {
            exactCmd.CommandText = """
                SELECT * FROM apps 
                WHERE normalized_name = @norm OR compact_name = @compact OR name = @raw
                LIMIT @limit
                """;
            exactCmd.Parameters.AddWithValue("@norm", normalized);
            exactCmd.Parameters.AddWithValue("@compact", compact);
            exactCmd.Parameters.AddWithValue("@raw", term.Trim());
            exactCmd.Parameters.AddWithValue("@limit", limit);

            using var reader = await exactCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var app = ReadApp(reader);
                if (seenIds.Add(app.AppId)) results.Add(app);
            }
        }

        if (results.Count >= limit) return results;

        // 3. FTS5 Query
        var ftsTokens = normalized
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 0)
            .Select(t => $"\"{t.Replace("\"", "\"\"")}\"*")
            .ToList();

        if (ftsTokens.Count > 0)
        {
            var ftsQuery = string.Join(" AND ", ftsTokens);
            try
            {
                using var ftsCmd = connection.CreateCommand();
                ftsCmd.CommandText = """
                    SELECT a.* FROM apps_fts f
                    JOIN apps a ON f.rowid = a.app_id
                    WHERE apps_fts MATCH @query
                    ORDER BY 
                        (COALESCE(a.review_count, 0) * (COALESCE(CASE WHEN a.review_percent >= 100 THEN 99 ELSE a.review_percent END, 50) / 100.0)) DESC,
                        rank ASC,
                        a.app_id ASC
                    LIMIT @limit
                    """;
                ftsCmd.Parameters.AddWithValue("@query", ftsQuery);
                ftsCmd.Parameters.AddWithValue("@limit", limit - results.Count);

                using var reader = await ftsCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    var app = ReadApp(reader);
                    if (seenIds.Add(app.AppId)) results.Add(app);
                }
            }
            catch (SqliteException ex)
            {
                _logger.LogDebug(ex, "FTS5 syntax error for query '{Query}', falling back to LIKE", ftsQuery);
            }
        }

        if (results.Count >= limit) return results;

        // 4. Prefix and Substring Fallback
        using (var likeCmd = connection.CreateCommand())
        {
            likeCmd.CommandText = """
                SELECT * FROM apps 
                WHERE normalized_name LIKE @prefix OR compact_name LIKE @compactPrefix
                ORDER BY 
                    (COALESCE(review_count, 0) * (COALESCE(CASE WHEN review_percent >= 100 THEN 99 ELSE review_percent END, 50) / 100.0)) DESC,
                    app_id ASC
                LIMIT @limit
                """;
            likeCmd.Parameters.AddWithValue("@prefix", normalized + "%");
            likeCmd.Parameters.AddWithValue("@compactPrefix", compact + "%");
            likeCmd.Parameters.AddWithValue("@limit", limit - results.Count);

            using var reader = await likeCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var app = ReadApp(reader);
                if (seenIds.Add(app.AppId)) results.Add(app);
            }
        }

        return results;
    }

    /// <inheritdoc />
    public async Task<(IReadOnlyList<CatalogAppItem> Items, int TotalCount, int HiddenCount)> QueryAsync(
        LocalCatalogQuery query, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        var whereClauses = new List<string>();
        var parameters = new List<SqliteParameter>();

        // Text search integration
        bool hasFts = false;
        string? ftsQuery = null;

        if (!string.IsNullOrWhiteSpace(query.Term))
        {
            if (SteamQueryParser.TryParseAppId(query.Term, out var directAppId))
            {
                whereClauses.Add("a.app_id = @directAppId");
                parameters.Add(new SqliteParameter("@directAppId", directAppId));
            }
            else
            {
                var normalized = DeterministicNormalizer.Normalize(query.Term);
                var compact = DeterministicNormalizer.ToCompactKey(query.Term);
                var tokens = normalized
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(t => $"\"{t.Replace("\"", "\"\"")}\"*")
                    .ToList();

                if (tokens.Count > 0)
                {
                    ftsQuery = string.Join(" AND ", tokens);
                    hasFts = true;
                    parameters.Add(new SqliteParameter("@ftsQuery", ftsQuery));
                    parameters.Add(new SqliteParameter("@termNorm", normalized));
                    parameters.Add(new SqliteParameter("@termCompact", compact));
                    parameters.Add(new SqliteParameter("@termNormPrefix", normalized + "%"));
                    parameters.Add(new SqliteParameter("@termCompactPrefix", compact + "%"));
                }
            }
        }

        // Platform filters
        if (query.HasWindows == true) whereClauses.Add("a.has_windows = 1");
        if (query.HasMac == true) whereClauses.Add("a.has_mac = 1");
        if (query.HasLinux == true) whereClauses.Add("a.has_linux = 1");

        // AppType filters (998 = Games, 994 = Software)
        if (!string.IsNullOrWhiteSpace(query.AppTypes))
        {
            var types = query.AppTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var hasGames = types.Contains("998") || types.Contains("game", StringComparer.OrdinalIgnoreCase);
            var hasSoftware = types.Contains("994") || types.Contains("software", StringComparer.OrdinalIgnoreCase);

            if (hasGames && !hasSoftware)
            {
                whereClauses.Add("(LOWER(a.app_type) = 'game' AND NOT EXISTS (SELECT 1 FROM app_tags t WHERE t.app_id = a.app_id AND t.tag_id IN (8013, 87, 84, 872, 1027)))");
            }
            else if (hasSoftware && !hasGames)
            {
                whereClauses.Add("(LOWER(a.app_type) IN ('software', 'application', 'tool', 'utility') OR EXISTS (SELECT 1 FROM app_tags t WHERE t.app_id = a.app_id AND t.tag_id IN (8013, 87, 84, 872, 1027, 784, 1445)))");
            }
        }

        // Content filters
        if (query.NoDrm == true) whereClauses.Add("a.has_drm = 0 AND (a.drm_name IS NULL OR a.drm_name = '')");
        else if (query.NoDrm == false) whereClauses.Add("(a.has_drm = 1 OR (a.drm_name IS NOT NULL AND a.drm_name != ''))");

        if (query.NoExternalLauncher == true) whereClauses.Add("a.has_external_launcher = 0 AND (a.launcher_name IS NULL OR a.launcher_name = '')");
        else if (query.NoExternalLauncher == false) whereClauses.Add("(a.has_external_launcher = 1 OR (a.launcher_name IS NOT NULL AND a.launcher_name != ''))");

        if (query.NoAntiCheat == true) whereClauses.Add("(a.anticheat_name IS NULL OR a.anticheat_name = '')");
        else if (query.NoAntiCheat == false) whereClauses.Add("(a.anticheat_name IS NOT NULL AND a.anticheat_name != '')");

        if (query.NoAccount == true) whereClauses.Add("(a.account_name IS NULL OR a.account_name = '') AND a.has_external_launcher = 0");
        else if (query.NoAccount == false) whereClauses.Add("((a.account_name IS NOT NULL AND a.account_name != '') OR a.has_external_launcher = 1)");

        if (query.NoEula == true) whereClauses.Add("(a.eula_name IS NULL OR a.eula_name = '')");
        else if (query.NoEula == false) whereClauses.Add("(a.eula_name IS NOT NULL AND a.eula_name != '')");

        if (query.HideAdult == true) whereClauses.Add("a.is_nsfw = 0");
        if (query.DiscountedOnly == true) whereClauses.Add("a.discount_percent > 0");
        if (query.MaxPriceCents.HasValue)
        {
            whereClauses.Add("(a.price_cents IS NOT NULL AND a.price_cents <= @maxPriceCents)");
            parameters.Add(new SqliteParameter("@maxPriceCents", query.MaxPriceCents.Value));
        }

        // Rating filters
        if (query.MinRatingPercent.HasValue)
        {
            whereClauses.Add("a.review_percent >= @minRating");
            parameters.Add(new SqliteParameter("@minRating", query.MinRatingPercent.Value));
        }
        if (query.MaxRatingPercent.HasValue)
        {
            whereClauses.Add("a.review_percent < @maxRating");
            parameters.Add(new SqliteParameter("@maxRating", query.MaxRatingPercent.Value));
        }

        // Tags included (indexed via app_tags)
        if (query.IncludedTagIds != null && query.IncludedTagIds.Count > 0)
        {
            var idx = 0;
            foreach (var tagId in query.IncludedTagIds)
            {
                var pName = $"@incTag{idx++}";
                whereClauses.Add($"EXISTS (SELECT 1 FROM app_tags t WHERE t.app_id = a.app_id AND t.tag_id = {pName})");
                parameters.Add(new SqliteParameter(pName, tagId));
            }
        }

        // Tags excluded (indexed via app_tags)
        if (query.ExcludedTagIds != null && query.ExcludedTagIds.Count > 0)
        {
            var idx = 0;
            foreach (var tagId in query.ExcludedTagIds)
            {
                var pName = $"@excTag{idx++}";
                whereClauses.Add($"NOT EXISTS (SELECT 1 FROM app_tags t WHERE t.app_id = a.app_id AND t.tag_id = {pName})");
                parameters.Add(new SqliteParameter(pName, tagId));
            }
        }

        // Restrict to AppIds
        if (query.RestrictToAppIds != null && query.RestrictToAppIds.Count > 0)
        {
            var idList = string.Join(',', query.RestrictToAppIds);
            whereClauses.Add($"a.app_id IN ({idList})");
        }

        // Release window: pure indexed SQL path whenever release_date_utc is populated, UDF fallback only for null UTC
        if (query.Released.HasValue)
        {
            var nowUtc = DateTime.UtcNow;
            connection.CreateFunction("bs_released",
                (string? text, long? utc) => Search.SearchPipeline.IsReleased(text, utc, nowUtc));
            whereClauses.Add(query.Released.Value
                ? "((a.release_date_utc IS NOT NULL AND a.release_date_utc <= @nowUtc) OR (a.release_date_utc IS NULL AND bs_released(a.release_date_text, a.release_date_utc)))"
                : "((a.release_date_utc IS NOT NULL AND a.release_date_utc > @nowUtc) OR (a.release_date_utc IS NULL AND NOT bs_released(a.release_date_text, a.release_date_utc)))");
            parameters.Add(new SqliteParameter("@nowUtc", new DateTimeOffset(nowUtc).ToUnixTimeSeconds()));
        }

        if (query.MinReleaseDateUtc.HasValue)
        {
            whereClauses.Add("(a.release_date_utc IS NOT NULL AND a.release_date_utc >= @minReleaseUtc)");
            parameters.Add(new SqliteParameter("@minReleaseUtc", query.MinReleaseDateUtc.Value));
        }

        // Instant SQLite disk size & hardware filters (<30ms, zero rate limits)
        if (query.MaxSizeMb is > 0)
        {
            whereClauses.Add("(a.storage_mb IS NOT NULL AND a.storage_mb > 0 AND a.storage_mb <= @maxSizeMb)");
            parameters.Add(new SqliteParameter("@maxSizeMb", query.MaxSizeMb.Value));
        }

        if (query.MeetsRecommended)
        {
            whereClauses.Add("(a.rec_ram_mb IS NOT NULL OR a.rec_gpu_score IS NOT NULL OR a.rec_cpu_score IS NOT NULL OR a.rec_vram_mb IS NOT NULL)");
            if (query.LocalRamMb > 0)
            {
                whereClauses.Add("(a.rec_ram_mb IS NULL OR a.rec_ram_mb <= @localRamMb)");
                parameters.Add(new SqliteParameter("@localRamMb", query.LocalRamMb));
            }
            if (query.LocalVramMb > 0)
            {
                whereClauses.Add("(a.rec_vram_mb IS NULL OR a.rec_vram_mb <= @localVramMb)");
                parameters.Add(new SqliteParameter("@localVramMb", query.LocalVramMb));
            }
            if (query.LocalCpuScore > 0)
            {
                whereClauses.Add("(a.rec_cpu_score IS NULL OR a.rec_cpu_score <= @localCpuScore)");
                parameters.Add(new SqliteParameter("@localCpuScore", query.LocalCpuScore));
            }
            if (query.LocalGpuScore > 0)
            {
                whereClauses.Add("(a.rec_gpu_score IS NULL OR a.rec_gpu_score <= @localGpuScore)");
                parameters.Add(new SqliteParameter("@localGpuScore", query.LocalGpuScore));
            }
        }
        else if (query.MeetsMinimum)
        {
            whereClauses.Add("(a.min_ram_mb IS NOT NULL OR a.min_gpu_score IS NOT NULL OR a.min_cpu_score IS NOT NULL OR a.min_vram_mb IS NOT NULL)");
            if (query.LocalRamMb > 0)
            {
                whereClauses.Add("(a.min_ram_mb IS NULL OR a.min_ram_mb <= @localRamMb)");
                parameters.Add(new SqliteParameter("@localRamMb", query.LocalRamMb));
            }
            if (query.LocalVramMb > 0)
            {
                whereClauses.Add("(a.min_vram_mb IS NULL OR a.min_vram_mb <= @localVramMb)");
                parameters.Add(new SqliteParameter("@localVramMb", query.LocalVramMb));
            }
            if (query.LocalCpuScore > 0)
            {
                whereClauses.Add("(a.min_cpu_score IS NULL OR a.min_cpu_score <= @localCpuScore)");
                parameters.Add(new SqliteParameter("@localCpuScore", query.LocalCpuScore));
            }
            if (query.LocalGpuScore > 0)
            {
                whereClauses.Add("(a.min_gpu_score IS NULL OR a.min_gpu_score <= @localGpuScore)");
                parameters.Add(new SqliteParameter("@localGpuScore", query.LocalGpuScore));
            }
        }

        var fromClause = hasFts
            ? "FROM apps_fts f JOIN apps a ON f.rowid = a.app_id"
            : "FROM apps a";

        if (hasFts)
        {
            whereClauses.Insert(0, "apps_fts MATCH @ftsQuery");
        }

        var whereSql = whereClauses.Count > 0
            ? "WHERE " + string.Join(" AND ", whereClauses)
            : string.Empty;

        // 1. Total count + single-pass hidden count (avoiding a second full table scan)
        int totalCount = 0;
        int hiddenCount = 0;
        bool computeHidden = query.HideAdult == true || query.NoDrm == true;
        if (computeHidden)
        {
            var baseClauses = whereClauses
                .Where(c => c != "a.is_nsfw = 0" && !c.Contains("a.has_drm"))
                .ToList();
            var baseWhereSql = baseClauses.Count > 0
                ? "WHERE " + string.Join(" AND ", baseClauses)
                : string.Empty;
            var hiddenPredicateParts = new List<string>();
            if (query.HideAdult == true) hiddenPredicateParts.Add("a.is_nsfw = 0");
            if (query.NoDrm == true) hiddenPredicateParts.Add("(a.has_drm = 0 AND (a.drm_name IS NULL OR a.drm_name = ''))");
            var passPredicate = string.Join(" AND ", hiddenPredicateParts);

            using var countCmd = connection.CreateCommand();
            countCmd.CommandText = $"""
                SELECT
                    COUNT(*),
                    COALESCE(SUM(CASE WHEN {passPredicate} THEN 1 ELSE 0 END), 0)
                {fromClause} {baseWhereSql};
                """;
            foreach (var p in parameters) countCmd.Parameters.Add(p);

            using var reader = await countCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var unfilteredTotal = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                totalCount = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                hiddenCount = Math.Max(0, unfilteredTotal - totalCount);
            }
        }
        else
        {
            using var countCmd = connection.CreateCommand();
            countCmd.CommandText = $"SELECT COUNT(*) {fromClause} {whereSql};";
            foreach (var p in parameters) countCmd.Parameters.Add(p);

            var countRes = await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (countRes is long l) totalCount = (int)l;
            else if (countRes is int i) totalCount = i;
        }

        // 2. Sorting
        var dir = query.Descending ? "DESC" : "ASC";
        var downloadsRank = SteamStoreFacets.IsDownloadsSort(query.SortBy) && query.RestrictToAppIds is { Count: > 0 } rankIds
            ? "," + string.Join(',', rankIds) + ","
            : null;
        if (downloadsRank != null) parameters.Add(new SqliteParameter("@downloadsRank", downloadsRank));

        var replayTagList = query.ReplayabilityTagIds is { Count: > 0 } customReplay
            ? string.Join(',', customReplay.Where(id => id > 0))
            : "1716,3959,42804,1091588,1759,5125,3810,1662,4711,1669,9,1685,3843";

        var sortSql = (query.SortBy ?? string.Empty).ToLowerInvariant() switch
        {
            // RestrictToAppIds holds the community-downloads ranking, most downloaded first
            "downloads" when downloadsRank != null => "ORDER BY instr(@downloadsRank, ',' || a.app_id || ',') ASC, a.app_id ASC",
            "name" => $"ORDER BY a.name {dir}, a.app_id {dir}",
            "released" => $"ORDER BY a.release_date_utc {dir} NULLS LAST, a.app_id {dir}",
            "modified" or "last_modified" => $"ORDER BY a.last_modified {dir}, a.app_id {dir}",
            "reviews" or "rating" => $"ORDER BY (CASE WHEN a.review_percent >= 100 THEN 99 ELSE a.review_percent END) {dir} NULLS LAST, a.review_count DESC NULLS LAST, a.app_id {dir}",
            "hiddengems" => $"ORDER BY (CASE WHEN COALESCE(a.review_percent, 0) >= 85 AND COALESCE(a.review_count, 0) BETWEEN 30 AND 8000 AND EXISTS (SELECT 1 FROM app_tags rt WHERE rt.app_id = a.app_id AND rt.tag_id IN ({replayTagList})) THEN 0 WHEN COALESCE(a.review_percent, 0) >= 85 AND COALESCE(a.review_count, 0) BETWEEN 30 AND 8000 THEN 1 WHEN COALESCE(a.review_percent, 0) >= 80 AND COALESCE(a.review_count, 0) BETWEEN 15 AND 15000 AND EXISTS (SELECT 1 FROM app_tags rt WHERE rt.app_id = a.app_id AND rt.tag_id IN ({replayTagList})) THEN 2 WHEN COALESCE(a.review_percent, 0) >= 80 AND COALESCE(a.review_count, 0) BETWEEN 10 AND 15000 THEN 3 ELSE 4 END) ASC, (CASE WHEN a.review_percent >= 100 THEN 99 ELSE COALESCE(a.review_percent, 0) END) DESC, COALESCE(a.review_count, 0) ASC, a.app_id ASC",
            "deckcompatdate" or "deck" => $"ORDER BY a.release_date_utc {dir} NULLS LAST, a.app_id {dir}",
            "reviewcount" or "reviews_count" => $"ORDER BY a.review_count {dir} NULLS LAST, a.app_id {dir}",
            "price" => $"ORDER BY (CASE WHEN a.price_cents IS NOT NULL THEN a.price_cents WHEN a.price_text IS NULL OR a.price_text = '' THEN 999999 WHEN LOWER(a.price_text) LIKE '%free%' OR LOWER(a.price_text) LIKE '%gratis%' THEN 0 ELSE CAST(REPLACE(REPLACE(REPLACE(a.price_text, '$', ''), '€', ''), ',', '.') AS REAL) * 100 END) {dir}, a.release_date_utc DESC NULLS LAST, a.app_id {dir}",
            "discount" => $"ORDER BY a.discount_percent {dir}, a.app_id {dir}",
            "appid" => $"ORDER BY a.app_id {dir}",
            _ => hasFts
                ? """
                  ORDER BY 
                      (CASE 
                          WHEN a.compact_name = @termCompact THEN 1 
                          WHEN a.normalized_name = @termNorm THEN 2
                          WHEN a.compact_name LIKE @termCompactPrefix THEN 3
                          WHEN a.normalized_name LIKE @termNormPrefix THEN 4
                          ELSE 5 
                      END) ASC,
                      (COALESCE(a.review_count, 0) * (COALESCE(CASE WHEN a.review_percent >= 100 THEN 99 ELSE a.review_percent END, 50) / 100.0)) DESC,
                      rank ASC,
                      a.app_id ASC
                  """
                : "ORDER BY a.app_id ASC"
        };

        // 3. Paging
        var limitSql = $"LIMIT {query.Limit} OFFSET {query.Offset}";

        var selectSql = $"""
            SELECT a.* {fromClause}
            {whereSql}
            {sortSql}
            {limitSql};
            """;

        var items = new List<CatalogAppItem>();
        using (var dataCmd = connection.CreateCommand())
        {
            dataCmd.CommandText = selectSql;
            foreach (var p in parameters)
            {
                dataCmd.Parameters.Add(new SqliteParameter(p.ParameterName, p.Value));
            }

            using var reader = await dataCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                items.Add(ReadApp(reader));
            }
        }

        return (items, totalCount, hiddenCount);
    }

    /// <inheritdoc />
    public async Task<int> GetCountAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM apps;";
        var res = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return res is long l ? (int)l : Convert.ToInt32(res, CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public async Task ImportSnapshotAsync(string sqliteFilePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqliteFilePath);
        if (!File.Exists(sqliteFilePath))
            throw new FileNotFoundException("Snapshot database file not found.", sqliteFilePath);

        // Pre-validation: verify candidate SQLite integrity before touching existing database
        var testCsb = new SqliteConnectionStringBuilder
        {
            DataSource = sqliteFilePath,
            Mode = SqliteOpenMode.ReadOnly
        };
        using (var testConn = new SqliteConnection(testCsb.ToString()))
        {
            await testConn.OpenAsync(ct).ConfigureAwait(false);
            using var pragma = testConn.CreateCommand();
            pragma.CommandText = "PRAGMA quick_check;";
            var checkRes = await pragma.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (checkRes is not string s || !s.Equals("ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Candidate snapshot failed SQLite quick_check: {checkRes}");
            }
        }

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        var dir = Path.GetDirectoryName(_dbPath)!;
        Directory.CreateDirectory(dir);

        var stagingPath = _dbPath + ".staging";
        var backupPath = _dbPath + ".bak";

        try
        {
            SqliteConnection.ClearAllPools();

            // 1. Copy candidate to staging
            SafeFileCopy(sqliteFilePath, stagingPath, overwrite: true);

            // 2. Safely backup existing database if present
            if (File.Exists(_dbPath))
            {
                SafeFileDelete(backupPath);
                SafeFileMove(_dbPath, backupPath);
            }

            // 3. Promote staging to active database
            SafeFileMove(stagingPath, _dbPath);

            // 4. Cleanup backup
            SafeFileDelete(backupPath);

            _initialized = false;
        }
        catch
        {
            // Rollback if active file is missing and backup exists
            if (!File.Exists(_dbPath) && File.Exists(backupPath))
            {
                try { SafeFileMove(backupPath, _dbPath); } catch { }
            }
            throw;
        }
        finally
        {
            SafeFileDelete(stagingPath);
            _lock.Release();
        }

        await InitializeAsync(ct).ConfigureAwait(false);
    }

    private static void SafeFileCopy(string source, string destination, bool overwrite, int maxRetries = 5, int delayMs = 50)
    {
        for (var i = 0; i < maxRetries; i++)
        {
            try
            {
                File.Copy(source, destination, overwrite);
                return;
            }
            catch (IOException) when (i < maxRetries - 1)
            {
                SqliteConnection.ClearAllPools();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(delayMs);
            }
        }
        File.Copy(source, destination, overwrite);
    }

    private static void SafeFileMove(string source, string destination, int maxRetries = 5, int delayMs = 50)
    {
        for (var i = 0; i < maxRetries; i++)
        {
            try
            {
                File.Move(source, destination);
                return;
            }
            catch (IOException) when (i < maxRetries - 1)
            {
                SqliteConnection.ClearAllPools();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(delayMs);
            }
        }
        File.Move(source, destination);
    }

    private static void SafeFileDelete(string path, int maxRetries = 5, int delayMs = 50)
    {
        if (!File.Exists(path)) return;
        for (var i = 0; i < maxRetries; i++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception) when (i < maxRetries - 1)
            {
                SqliteConnection.ClearAllPools();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(delayMs);
            }
        }
        try { File.Delete(path); } catch { }
    }

    /// <inheritdoc />
    public async Task<CatalogCompleteness> GetCompletenessAsync(CancellationToken ct = default)
    {
        var cached = _completenessCache;
        if (cached != null && (DateTimeOffset.UtcNow - _completenessCachedAt) < TimeSpan.FromMinutes(10))
        {
            return cached;
        }

        await InitializeAsync(ct).ConfigureAwait(false);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        // 1. Read metadata table
        int snapshotVer = 0;
        int expectedApps = 0;
        bool isIdentityExplicit = false;
        DateTimeOffset? lastSync = null;

        using (var metaCmd = connection.CreateCommand())
        {
            metaCmd.CommandText = "SELECT key, value FROM catalog_metadata;";
            try
            {
                using var metaReader = await metaCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await metaReader.ReadAsync(ct).ConfigureAwait(false))
                {
                    var k = metaReader.GetString(0);
                    var v = metaReader.GetString(1);
                    switch (k.ToLowerInvariant())
                    {
                        case "snapshot_version":
                            int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out snapshotVer);
                            break;
                        case "expected_app_count":
                            int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out expectedApps);
                            break;
                        case "identity_complete":
                            isIdentityExplicit = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                            break;
                        case "last_sync_at":
                            if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                                lastSync = dt;
                            break;
                    }
                }
            }
            catch
            {
                // Ignored if table not yet populated
            }
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT 
                COUNT(*) as total,
                SUM(CASE WHEN review_percent IS NOT NULL THEN 1 ELSE 0 END) as with_reviews,
                SUM(CASE WHEN release_date_utc IS NOT NULL OR (release_date_text IS NOT NULL AND release_date_text != '') THEN 1 ELSE 0 END) as with_release,
                SUM(CASE WHEN price_cents IS NOT NULL OR (price_text IS NOT NULL AND price_text != '') THEN 1 ELSE 0 END) as with_pricing,
                SUM(CASE WHEN tag_ids IS NOT NULL AND tag_ids != '' THEN 1 ELSE 0 END) as with_tags
            FROM apps;
            """;

        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var total = reader.GetInt32(0);
            if (total == 0) return CatalogCompleteness.Empty;

            var withReviews = reader.GetInt32(1);
            var withRelease = reader.GetInt32(2);
            var withPricing = reader.GetInt32(3);
            var withTags = reader.GetInt32(4);

            bool identityComplete = isIdentityExplicit || (expectedApps > 0 && total >= (int)(expectedApps * 0.95)) || (expectedApps == 0 && total >= 50_000);

            var completeness = new CatalogCompleteness
            {
                IdentityComplete = identityComplete,
                SnapshotVersion = snapshotVer,
                ExpectedAppCount = expectedApps,
                IndexedAppCount = total,
                LastSyncAt = lastSync,
                RatingCoverage = (double)withReviews / total,
                ReleaseDateCoverage = (double)withRelease / total,
                PriceCoverage = (double)withPricing / total,
                TagsCoverage = (double)withTags / total,
                GenresComplete = false
            };
            _completenessCache = completeness;
            _completenessCachedAt = DateTimeOffset.UtcNow;
            return completeness;
        }

        return CatalogCompleteness.Empty;
    }

    /// <inheritdoc />
    public async Task SetMetadataAsync(string key, string value, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        await InitializeAsync(ct).ConfigureAwait(false);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO catalog_metadata (key, value) VALUES (@key, @value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("@key", key);
        cmd.Parameters.AddWithValue("@value", value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        _completenessCache = null;
    }

    /// <inheritdoc />
    public async Task<string?> GetMetadataAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        await InitializeAsync(ct).ConfigureAwait(false);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM catalog_metadata WHERE key = @key LIMIT 1;";
        cmd.Parameters.AddWithValue("@key", key);
        var res = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return res?.ToString();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<int, int>> GetTagCountsAsync(IEnumerable<int> tagIds, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        var distinct = tagIds.Distinct().ToList();
        var result = new Dictionary<int, int>();
        if (distinct.Count == 0) return result;

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        using var cmd = connection.CreateCommand();
        var paramNames = new List<string>(distinct.Count);
        for (int i = 0; i < distinct.Count; i++)
        {
            var pName = $"@t{i}";
            paramNames.Add(pName);
            cmd.Parameters.AddWithValue(pName, distinct[i]);
            result[distinct[i]] = 0;
        }

        cmd.CommandText = $"SELECT tag_id, COUNT(*) FROM app_tags WHERE tag_id IN ({string.Join(',', paramNames)}) GROUP BY tag_id;";
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result[reader.GetInt32(0)] = reader.GetInt32(1);
        }

        return result;
    }

    private static async Task SyncAppTagsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        uint appId,
        IReadOnlyList<int> tagIds,
        CancellationToken ct)
    {
        using (var delCmd = connection.CreateCommand())
        {
            delCmd.Transaction = transaction;
            delCmd.CommandText = "DELETE FROM app_tags WHERE app_id = @id;";
            delCmd.Parameters.AddWithValue("@id", appId);
            await delCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using var insCmd = connection.CreateCommand();
        insCmd.Transaction = transaction;
        insCmd.CommandText = "INSERT OR IGNORE INTO app_tags (tag_id, app_id) VALUES (@tid, @aid);";
        var pTid = insCmd.Parameters.Add("@tid", SqliteType.Integer);
        var pAid = insCmd.Parameters.Add("@aid", SqliteType.Integer);
        pAid.Value = appId;

        foreach (var tid in tagIds.Distinct())
        {
            pTid.Value = tid;
            await insCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task BackfillAppTagsIfNeededAsync(SqliteConnection connection, CancellationToken ct)
    {
        using var countCmd = connection.CreateCommand();
        countCmd.CommandText = "SELECT 1 FROM app_tags LIMIT 1;";
        if (await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) != null)
            return;

        using var readCmd = connection.CreateCommand();
        readCmd.CommandText = "SELECT app_id, tag_ids FROM apps WHERE tag_ids IS NOT NULL AND tag_ids != '';";
        var pending = new List<(uint appId, string tags)>();
        using (var reader = await readCmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                pending.Add(((uint)reader.GetInt64(0), reader.GetString(1)));
            }
        }

        if (pending.Count == 0) return;

        using var tx = connection.BeginTransaction();
        using var insCmd = connection.CreateCommand();
        insCmd.Transaction = tx;
        insCmd.CommandText = "INSERT OR IGNORE INTO app_tags (tag_id, app_id) VALUES (@tid, @aid);";
        var pTid = insCmd.Parameters.Add("@tid", SqliteType.Integer);
        var pAid = insCmd.Parameters.Add("@aid", SqliteType.Integer);

        foreach (var (appId, tags) in pending)
        {
            pAid.Value = appId;
            var parts = tags.Split(',', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tid))
                {
                    pTid.Value = tid;
                    await insCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static CatalogAppItem ReadApp(SqliteDataReader reader)
    {
        var appId = (uint)reader.GetInt64(reader.GetOrdinal("app_id"));
        var name = reader.GetString(reader.GetOrdinal("name"));
        var normalizedName = reader.GetString(reader.GetOrdinal("normalized_name"));
        var compactName = reader.GetString(reader.GetOrdinal("compact_name"));
        var appType = reader.GetString(reader.GetOrdinal("app_type"));
        var lastModified = reader.GetInt64(reader.GetOrdinal("last_modified"));
        var priceChangeNumber = (uint)reader.GetInt64(reader.GetOrdinal("price_change_number"));

        int? reviewPercent = reader.IsDBNull(reader.GetOrdinal("review_percent"))
            ? null : reader.GetInt32(reader.GetOrdinal("review_percent"));
        int? reviewCount = reader.IsDBNull(reader.GetOrdinal("review_count"))
            ? null : reader.GetInt32(reader.GetOrdinal("review_count"));
        int? posReviews = reader.IsDBNull(reader.GetOrdinal("positive_reviews"))
            ? null : reader.GetInt32(reader.GetOrdinal("positive_reviews"));
        int? negReviews = reader.IsDBNull(reader.GetOrdinal("negative_reviews"))
            ? null : reader.GetInt32(reader.GetOrdinal("negative_reviews"));

        DateTimeOffset? ratingUpdatedAt = reader.IsDBNull(reader.GetOrdinal("rating_updated_at"))
            ? null : DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(reader.GetOrdinal("rating_updated_at")));

        var headerImageUrl = reader.IsDBNull(reader.GetOrdinal("header_image_url"))
            ? null : reader.GetString(reader.GetOrdinal("header_image_url"));
        var priceText = reader.IsDBNull(reader.GetOrdinal("price_text"))
            ? null : reader.GetString(reader.GetOrdinal("price_text"));
        var discountPercent = reader.GetInt32(reader.GetOrdinal("discount_percent"));
        var releaseDateText = reader.IsDBNull(reader.GetOrdinal("release_date_text"))
            ? null : reader.GetString(reader.GetOrdinal("release_date_text"));

        var hasWindows = reader.GetInt32(reader.GetOrdinal("has_windows")) == 1;
        var hasMac = reader.GetInt32(reader.GetOrdinal("has_mac")) == 1;
        var hasLinux = reader.GetInt32(reader.GetOrdinal("has_linux")) == 1;
        var isNsfw = reader.GetInt32(reader.GetOrdinal("is_nsfw")) == 1;
        var hasDrm = reader.GetInt32(reader.GetOrdinal("has_drm")) == 1;
        var hasExternalLauncher = reader.GetInt32(reader.GetOrdinal("has_external_launcher")) == 1;

        var tagIdsStr = reader.IsDBNull(reader.GetOrdinal("tag_ids"))
            ? null : reader.GetString(reader.GetOrdinal("tag_ids"));
        var tagIds = new List<int>();
        if (!string.IsNullOrWhiteSpace(tagIdsStr))
        {
            var parts = tagIdsStr.Split(',', StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
            {
                if (int.TryParse(p, out var tid)) tagIds.Add(tid);
            }
        }

        long? releaseDateUtc = null;
        try
        {
            var relOrd = reader.GetOrdinal("release_date_utc");
            if (relOrd >= 0 && !reader.IsDBNull(relOrd)) releaseDateUtc = reader.GetInt64(relOrd);
        }
        catch { }

        int? priceCents = null;
        try
        {
            var prcOrd = reader.GetOrdinal("price_cents");
            if (prcOrd >= 0 && !reader.IsDBNull(prcOrd)) priceCents = reader.GetInt32(prcOrd);
        }
        catch { }

        string? drmName = null;
        try
        {
            var drmOrd = reader.GetOrdinal("drm_name");
            if (drmOrd >= 0 && !reader.IsDBNull(drmOrd)) drmName = reader.GetString(drmOrd);
        }
        catch { }

        string? launcherName = null;
        try
        {
            var lchOrd = reader.GetOrdinal("launcher_name");
            if (lchOrd >= 0 && !reader.IsDBNull(lchOrd)) launcherName = reader.GetString(lchOrd);
        }
        catch { }

        int? dlcCount = null;
        try
        {
            var dlcOrd = reader.GetOrdinal("dlc_count");
            if (dlcOrd >= 0 && !reader.IsDBNull(dlcOrd)) dlcCount = reader.GetInt32(dlcOrd);
        }
        catch { }

        string? antiCheatName = null;
        try
        {
            var acOrd = reader.GetOrdinal("anticheat_name");
            if (acOrd >= 0 && !reader.IsDBNull(acOrd)) antiCheatName = reader.GetString(acOrd);
        }
        catch { }

        string? accountName = null;
        try
        {
            var accOrd = reader.GetOrdinal("account_name");
            if (accOrd >= 0 && !reader.IsDBNull(accOrd)) accountName = reader.GetString(accOrd);
        }
        catch { }

        string? eulaName = null;
        try
        {
            var euOrd = reader.GetOrdinal("eula_name");
            if (euOrd >= 0 && !reader.IsDBNull(euOrd)) eulaName = reader.GetString(euOrd);
        }
        catch { }

        bool isEnriched = false;
        try
        {
            var enrOrd = reader.GetOrdinal("is_enriched");
            if (enrOrd >= 0 && !reader.IsDBNull(enrOrd)) isEnriched = reader.GetInt32(enrOrd) == 1;
        }
        catch { }

        int? ReadOptInt(string col)
        {
            try
            {
                var ord = reader.GetOrdinal(col);
                return ord >= 0 && !reader.IsDBNull(ord) ? reader.GetInt32(ord) : null;
            }
            catch { return null; }
        }

        return new CatalogAppItem
        {
            AppId = appId,
            Name = name,
            NormalizedName = normalizedName,
            CompactName = compactName,
            AppType = appType,
            LastModified = lastModified,
            PriceChangeNumber = priceChangeNumber,
            ReviewPercent = reviewPercent,
            ReviewCount = reviewCount,
            PositiveReviews = posReviews,
            NegativeReviews = negReviews,
            RatingUpdatedAt = ratingUpdatedAt,
            HeaderImageUrl = headerImageUrl,
            PriceText = priceText,
            PriceCents = priceCents,
            DiscountPercent = discountPercent,
            ReleaseDateText = releaseDateText,
            ReleaseDateUtc = releaseDateUtc,
            HasWindows = hasWindows,
            HasMac = hasMac,
            HasLinux = hasLinux,
            IsNsfw = isNsfw,
            HasDrm = hasDrm || !string.IsNullOrWhiteSpace(drmName),
            DrmName = drmName,
            HasExternalLauncher = hasExternalLauncher || !string.IsNullOrWhiteSpace(launcherName),
            LauncherName = launcherName,
            DlcCount = dlcCount,
            TagIds = tagIds,
            AntiCheatName = antiCheatName,
            HasAntiCheat = !string.IsNullOrWhiteSpace(antiCheatName),
            AccountName = accountName,
            HasAccount = !string.IsNullOrWhiteSpace(accountName) || hasExternalLauncher,
            EulaName = eulaName,
            HasEula = !string.IsNullOrWhiteSpace(eulaName),
            StorageMb = ReadOptInt("storage_mb"),
            MinRamMb = ReadOptInt("min_ram_mb"),
            RecRamMb = ReadOptInt("rec_ram_mb"),
            MinVramMb = ReadOptInt("min_vram_mb"),
            RecVramMb = ReadOptInt("rec_vram_mb"),
            MinCpuScore = ReadOptInt("min_cpu_score"),
            RecCpuScore = ReadOptInt("rec_cpu_score"),
            MinGpuScore = ReadOptInt("min_gpu_score"),
            RecGpuScore = ReadOptInt("rec_gpu_score"),
            SteamDeckCompat = ReadOptInt("steam_deck_compat") ?? 0,
            IsEnriched = isEnriched || ReadOptInt("storage_mb").HasValue
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<uint>> GetAllAppIdsAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT app_id FROM apps ORDER BY app_id;";

        var list = new List<uint>();
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add((uint)reader.GetInt64(0));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task UpdateAppMetadataBatchAsync(IEnumerable<AppMetadataEnrichment> batch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        await InitializeAsync(ct).ConfigureAwait(false);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);

            using var tx = connection.BeginTransaction();
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE apps SET
                    tag_ids = COALESCE(@tags, tag_ids),
                    release_date_utc = COALESCE(@rel, release_date_utc),
                    price_cents = COALESCE(@price, price_cents),
                    review_percent = COALESCE(@revPct, review_percent),
                    review_count = COALESCE(@revCnt, review_count),
                    has_windows = @win,
                    has_mac = @mac,
                    has_linux = @lin,
                    is_nsfw = CASE WHEN @nsfw = 1 THEN 1 ELSE is_nsfw END,
                    drm_name = COALESCE(@drm, drm_name),
                    has_drm = CASE WHEN @drm IS NOT NULL AND @drm != '' THEN 1 ELSE has_drm END,
                    launcher_name = COALESCE(@launcher, launcher_name),
                    has_external_launcher = CASE WHEN @launcher IS NOT NULL AND @launcher != '' THEN 1 ELSE has_external_launcher END,
                    dlc_count = CASE WHEN @dlc IS NOT NULL AND @dlc > 0 THEN @dlc ELSE dlc_count END,
                    release_date_text = COALESCE(@relText, release_date_text),
                    price_text = COALESCE(@priceText, price_text),
                    anticheat_name = COALESCE(@antiCheat, anticheat_name),
                    account_name = COALESCE(@account, account_name),
                    eula_name = COALESCE(@eula, eula_name),
                    is_enriched = CASE WHEN @isEnriched = 1 THEN 1 ELSE is_enriched END,
                    storage_mb = COALESCE(@storageMb, storage_mb),
                    min_ram_mb = COALESCE(@minRamMb, min_ram_mb),
                    rec_ram_mb = COALESCE(@recRamMb, rec_ram_mb),
                    min_vram_mb = COALESCE(@minVramMb, min_vram_mb),
                    rec_vram_mb = COALESCE(@recVramMb, rec_vram_mb),
                    min_cpu_score = COALESCE(@minCpuScore, min_cpu_score),
                    rec_cpu_score = COALESCE(@recCpuScore, rec_cpu_score),
                    min_gpu_score = COALESCE(@minGpuScore, min_gpu_score),
                    rec_gpu_score = COALESCE(@recGpuScore, rec_gpu_score),
                    steam_deck_compat = COALESCE(@deckCompat, steam_deck_compat)
                WHERE app_id = @id;
                """;

            var pId = cmd.Parameters.Add("@id", SqliteType.Integer);
            var pTags = cmd.Parameters.Add("@tags", SqliteType.Text);
            var pRel = cmd.Parameters.Add("@rel", SqliteType.Integer);
            var pPrice = cmd.Parameters.Add("@price", SqliteType.Integer);
            var pRevPct = cmd.Parameters.Add("@revPct", SqliteType.Integer);
            var pRevCnt = cmd.Parameters.Add("@revCnt", SqliteType.Integer);
            var pWin = cmd.Parameters.Add("@win", SqliteType.Integer);
            var pMac = cmd.Parameters.Add("@mac", SqliteType.Integer);
            var pLin = cmd.Parameters.Add("@lin", SqliteType.Integer);
            var pNsfw = cmd.Parameters.Add("@nsfw", SqliteType.Integer);
            var pDrm = cmd.Parameters.Add("@drm", SqliteType.Text);
            var pLauncher = cmd.Parameters.Add("@launcher", SqliteType.Text);
            var pDlc = cmd.Parameters.Add("@dlc", SqliteType.Integer);
            var pRelText = cmd.Parameters.Add("@relText", SqliteType.Text);
            var pPriceText = cmd.Parameters.Add("@priceText", SqliteType.Text);
            var pAntiCheat = cmd.Parameters.Add("@antiCheat", SqliteType.Text);
            var pAccount = cmd.Parameters.Add("@account", SqliteType.Text);
            var pEula = cmd.Parameters.Add("@eula", SqliteType.Text);
            var pIsEnriched = cmd.Parameters.Add("@isEnriched", SqliteType.Integer);
            var pStorageMb = cmd.Parameters.Add("@storageMb", SqliteType.Integer);
            var pMinRamMb = cmd.Parameters.Add("@minRamMb", SqliteType.Integer);
            var pRecRamMb = cmd.Parameters.Add("@recRamMb", SqliteType.Integer);
            var pMinVramMb = cmd.Parameters.Add("@minVramMb", SqliteType.Integer);
            var pRecVramMb = cmd.Parameters.Add("@recVramMb", SqliteType.Integer);
            var pMinCpu = cmd.Parameters.Add("@minCpuScore", SqliteType.Integer);
            var pRecCpu = cmd.Parameters.Add("@recCpuScore", SqliteType.Integer);
            var pMinGpu = cmd.Parameters.Add("@minGpuScore", SqliteType.Integer);
            var pRecGpu = cmd.Parameters.Add("@recGpuScore", SqliteType.Integer);
            var pDeck = cmd.Parameters.Add("@deckCompat", SqliteType.Integer);

            foreach (var app in batch)
            {
                pId.Value = app.AppId;
                pTags.Value = (object?)app.TagIds ?? DBNull.Value;
                pRel.Value = (object?)app.ReleaseDateUtc ?? DBNull.Value;
                pPrice.Value = (object?)app.PriceCents ?? DBNull.Value;
                pRevPct.Value = (object?)app.ReviewPercent ?? DBNull.Value;
                pRevCnt.Value = (object?)app.ReviewCount ?? DBNull.Value;
                pWin.Value = app.HasWindows ? 1 : 0;
                pMac.Value = app.HasMac ? 1 : 0;
                pLin.Value = app.HasLinux ? 1 : 0;
                pNsfw.Value = app.IsNsfw ? 1 : 0;
                pDrm.Value = (object?)app.DrmName ?? DBNull.Value;
                pLauncher.Value = (object?)app.LauncherName ?? DBNull.Value;
                pDlc.Value = (object?)app.DlcCount ?? DBNull.Value;
                pRelText.Value = (object?)app.ReleaseDateText ?? DBNull.Value;
                pPriceText.Value = (object?)app.PriceText ?? DBNull.Value;
                pAntiCheat.Value = (object?)app.AntiCheatName ?? DBNull.Value;
                pAccount.Value = (object?)app.AccountName ?? DBNull.Value;
                pEula.Value = (object?)app.EulaName ?? DBNull.Value;
                pIsEnriched.Value = app.IsEnriched ? 1 : 0;
                pStorageMb.Value = (object?)app.StorageMb ?? DBNull.Value;
                pMinRamMb.Value = (object?)app.MinRamMb ?? DBNull.Value;
                pRecRamMb.Value = (object?)app.RecRamMb ?? DBNull.Value;
                pMinVramMb.Value = (object?)app.MinVramMb ?? DBNull.Value;
                pRecVramMb.Value = (object?)app.RecVramMb ?? DBNull.Value;
                pMinCpu.Value = (object?)app.MinCpuScore ?? DBNull.Value;
                pRecCpu.Value = (object?)app.RecCpuScore ?? DBNull.Value;
                pMinGpu.Value = (object?)app.MinGpuScore ?? DBNull.Value;
                pRecGpu.Value = (object?)app.RecGpuScore ?? DBNull.Value;
                pDeck.Value = (object?)app.SteamDeckCompat ?? DBNull.Value;

                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(app.TagIds))
                {
                    var parsed = app.TagIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : -1)
                        .Where(v => v >= 0)
                        .ToList();
                    if (parsed.Count > 0)
                        await SyncAppTagsAsync(connection, tx, app.AppId, parsed, ct).ConfigureAwait(false);
                }
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task UpdateAppDrmAndLauncherAsync(
        uint appId,
        string? drmName,
        string? launcherName,
        int? dlcCount,
        string? antiCheatName = null,
        string? accountName = null,
        string? eulaName = null,
        CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);

            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE apps SET
                    drm_name = COALESCE(@drm, drm_name),
                    has_drm = CASE WHEN @drm IS NOT NULL AND @drm != '' THEN 1 ELSE has_drm END,
                    launcher_name = COALESCE(@launcher, launcher_name),
                    has_external_launcher = CASE WHEN @launcher IS NOT NULL AND @launcher != '' THEN 1 ELSE has_external_launcher END,
                    dlc_count = CASE WHEN @dlc IS NOT NULL AND @dlc > 0 THEN @dlc ELSE dlc_count END,
                    anticheat_name = COALESCE(@antiCheat, anticheat_name),
                    account_name = COALESCE(@account, account_name),
                    eula_name = COALESCE(@eula, eula_name),
                    is_enriched = 1
                WHERE app_id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", appId);
            cmd.Parameters.AddWithValue("@drm", (object?)drmName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@launcher", (object?)launcherName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@dlc", (object?)dlcCount ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@antiCheat", (object?)antiCheatName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@account", (object?)accountName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@eula", (object?)eulaName ?? DBNull.Value);

            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task UpdateAppSpecsBatchAsync(IEnumerable<AppSpecsEnrichment> batch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        await InitializeAsync(ct).ConfigureAwait(false);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);

            using var tx = connection.BeginTransaction();
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE apps SET
                    storage_mb = COALESCE(@storageMb, storage_mb),
                    dlc_count = CASE WHEN @dlc IS NOT NULL AND @dlc > 0 THEN @dlc ELSE dlc_count END,
                    eula_name = COALESCE(@eula, eula_name),
                    drm_name = COALESCE(@drm, drm_name),
                    has_drm = CASE WHEN @drm IS NOT NULL AND @drm != '' THEN 1 ELSE has_drm END,
                    launcher_name = COALESCE(@launcher, launcher_name),
                    has_external_launcher = CASE WHEN @launcher IS NOT NULL AND @launcher != '' THEN 1 ELSE has_external_launcher END,
                    anticheat_name = COALESCE(@antiCheat, anticheat_name),
                    account_name = COALESCE(@account, account_name),
                    min_ram_mb = COALESCE(@minRamMb, min_ram_mb),
                    rec_ram_mb = COALESCE(@recRamMb, rec_ram_mb),
                    min_vram_mb = COALESCE(@minVramMb, min_vram_mb),
                    rec_vram_mb = COALESCE(@recVramMb, rec_vram_mb),
                    min_cpu_score = COALESCE(@minCpuScore, min_cpu_score),
                    rec_cpu_score = COALESCE(@recCpuScore, rec_cpu_score),
                    min_gpu_score = COALESCE(@minGpuScore, min_gpu_score),
                    rec_gpu_score = COALESCE(@recGpuScore, rec_gpu_score),
                    steam_deck_compat = CASE WHEN @deckCompat IS NOT NULL AND @deckCompat > 0 THEN @deckCompat ELSE steam_deck_compat END,
                    is_enriched = 1
                WHERE app_id = @id;
                """;

            var pId = cmd.Parameters.Add("@id", SqliteType.Integer);
            var pStorage = cmd.Parameters.Add("@storageMb", SqliteType.Integer);
            var pDlc = cmd.Parameters.Add("@dlc", SqliteType.Integer);
            var pEula = cmd.Parameters.Add("@eula", SqliteType.Text);
            var pDrm = cmd.Parameters.Add("@drm", SqliteType.Text);
            var pLauncher = cmd.Parameters.Add("@launcher", SqliteType.Text);
            var pAntiCheat = cmd.Parameters.Add("@antiCheat", SqliteType.Text);
            var pAccount = cmd.Parameters.Add("@account", SqliteType.Text);
            var pMinRam = cmd.Parameters.Add("@minRamMb", SqliteType.Integer);
            var pRecRam = cmd.Parameters.Add("@recRamMb", SqliteType.Integer);
            var pMinVram = cmd.Parameters.Add("@minVramMb", SqliteType.Integer);
            var pRecVram = cmd.Parameters.Add("@recVramMb", SqliteType.Integer);
            var pMinCpu = cmd.Parameters.Add("@minCpuScore", SqliteType.Integer);
            var pRecCpu = cmd.Parameters.Add("@recCpuScore", SqliteType.Integer);
            var pMinGpu = cmd.Parameters.Add("@minGpuScore", SqliteType.Integer);
            var pRecGpu = cmd.Parameters.Add("@recGpuScore", SqliteType.Integer);
            var pDeck = cmd.Parameters.Add("@deckCompat", SqliteType.Integer);

            foreach (var item in batch)
            {
                pId.Value = item.AppId;
                pStorage.Value = (object?)item.StorageMb ?? DBNull.Value;
                pDlc.Value = (object?)item.DlcCount ?? DBNull.Value;
                pEula.Value = (object?)item.EulaName ?? DBNull.Value;
                pDrm.Value = (object?)item.DrmName ?? DBNull.Value;
                pLauncher.Value = (object?)item.LauncherName ?? DBNull.Value;
                pAntiCheat.Value = (object?)item.AntiCheatName ?? DBNull.Value;
                pAccount.Value = (object?)item.AccountName ?? DBNull.Value;
                pMinRam.Value = (object?)item.MinRamMb ?? DBNull.Value;
                pRecRam.Value = (object?)item.RecRamMb ?? DBNull.Value;
                pMinVram.Value = (object?)item.MinVramMb ?? DBNull.Value;
                pRecVram.Value = (object?)item.RecVramMb ?? DBNull.Value;
                pMinCpu.Value = (object?)item.MinCpuScore ?? DBNull.Value;
                pRecCpu.Value = (object?)item.RecCpuScore ?? DBNull.Value;
                pMinGpu.Value = (object?)item.MinGpuScore ?? DBNull.Value;
                pRecGpu.Value = (object?)item.RecGpuScore ?? DBNull.Value;
                pDeck.Value = (object?)item.SteamDeckCompat ?? DBNull.Value;
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<int> GetSpecsPopulatedCountAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM apps WHERE storage_mb IS NOT NULL AND storage_mb > 0;";
        var res = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return res is long l ? (int)l : Convert.ToInt32(res, CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<uint>> GetUnpopulatedSpecAppIdsAsync(int limit, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT app_id FROM apps
            WHERE (storage_mb IS NULL OR storage_mb = 0)
              AND has_windows = 1
            ORDER BY COALESCE(review_count, 0) DESC, last_modified DESC, app_id ASC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@limit", Math.Max(1, limit));

        var list = new List<uint>();
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add((uint)reader.GetInt64(0));
        }

        return list;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lock.Dispose();
    }
}
