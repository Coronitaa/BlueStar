using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Cache;
using BlueStar.Infrastructure.Catalog;
using BlueStar.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public class OptimizationAndPrivacyTests : IDisposable
{
    private readonly string _dir;

    public OptimizationAndPrivacyTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "BlueStar_OptTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public async Task LocalCatalogRepository_MigratesToSchemaV2_AndUsesIndexedAppTags()
    {
        var dbPath = Path.Combine(_dir, "catalog.db");
        using var repo = new LocalCatalogRepository(NullLogger<LocalCatalogRepository>.Instance, dbPath);
        await repo.InitializeAsync();

        await repo.UpsertAppsAsync(
        [
            new CatalogAppItem { AppId = 10, Name = "Alpha Action", AppType = "game", TagIds = [19, 4182] },
            new CatalogAppItem { AppId = 20, Name = "Beta Coop", AppType = "game", TagIds = [19, 1685] },
            new CatalogAppItem { AppId = 30, Name = "Gamma Adult", AppType = "game", TagIds = [19], IsNsfw = true }
        ]);

        var counts = await repo.GetTagCountsAsync([19, 4182, 1685, 9999]);
        counts[19].Should().Be(3);
        counts[4182].Should().Be(1);
        counts[1685].Should().Be(1);
        counts[9999].Should().Be(0);

        var (items, total, hidden) = await repo.QueryAsync(new LocalCatalogQuery
        {
            IncludedTagIds = [19],
            ExcludedTagIds = [1685],
            HideAdult = true
        });
        items.Should().ContainSingle(i => i.AppId == 10);
        total.Should().Be(1);
        hidden.Should().Be(1);

        using var conn = new SqliteConnection($"Data Source={dbPath}");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Convert.ToInt32(await cmd.ExecuteScalarAsync()).Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public async Task FileCacheService_EvictsLeastRecentlyUsedEntries()
    {
        var cache = new FileCacheService(NullLogger<FileCacheService>.Instance, Path.Combine(_dir, "cache"));
        var memField = typeof(FileCacheService).GetField("_memoryCache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var mem = (System.Collections.IDictionary)memField.GetValue(cache)!;

        for (int i = 0; i < 1000; i++)
        {
            await cache.SetAsync($"k{i}", i);
        }

        // Touch k0 so it stays hot in L1
        (await cache.GetAsync<int?>("k0")).Should().Be(0);
        await cache.SetAsync("k1000", 1000);

        mem.Contains("k0").Should().BeTrue();
        mem.Contains("k1").Should().BeFalse();
    }

    [Fact]
    public void StartupStateManager_EntersSafeMode_OnFlagOrRepeatedIncompleteStarts()
    {
        var path = Path.Combine(_dir, "startup-state.json");
        var mgr = new StartupStateManager(path);

        mgr.BeginStartup([]).Should().BeFalse();
        mgr.BeginStartup([]).Should().BeFalse();
        // 3rd launch after 2 incomplete starts triggers auto safe mode
        mgr.BeginStartup([]).Should().BeTrue();

        mgr.MarkFirstFrameSucceeded();
        mgr.BeginStartup(["--safe-mode"]).Should().BeTrue();

        mgr.MarkFirstFrameSucceeded();
        mgr.BeginStartup([]).Should().BeFalse();
    }
}
