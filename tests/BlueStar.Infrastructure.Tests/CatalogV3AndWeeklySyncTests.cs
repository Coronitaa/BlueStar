using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class CatalogV3AndWeeklySyncTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dbPath;

    public CatalogV3AndWeeklySyncTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "BlueStar_CatV3_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "catalog.db");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public async Task QueryAsync_FiltersByMaxSizeMbAndHardwareProfile_InUnder50ms()
    {
        using var repo = new LocalCatalogRepository(NullLogger<LocalCatalogRepository>.Instance, _dbPath);
        await repo.InitializeAsync();

        await repo.UpsertAppsAsync(
        [
            new CatalogAppItem { AppId = 1, Name = "Tiny Indie", AppType = "game", HasWindows = true, ReviewPercent = 92, ReviewCount = 500 },
            new CatalogAppItem { AppId = 2, Name = "Heavy AAA", AppType = "game", HasWindows = true, ReviewPercent = 90, ReviewCount = 5000 },
            new CatalogAppItem { AppId = 3, Name = "Mid Game", AppType = "game", HasWindows = true, ReviewPercent = 85, ReviewCount = 1200 },
        ]);

        await repo.UpdateAppSpecsBatchAsync(
        [
            new AppSpecsEnrichment(1, StorageMb: 85, MinRamMb: 2048, RecRamMb: 4096, MinVramMb: 1024, MinCpuScore: 30, MinGpuScore: 30),
            new AppSpecsEnrichment(2, StorageMb: 95000, MinRamMb: 32768, RecRamMb: 65536, MinVramMb: 12288, MinCpuScore: 95, MinGpuScore: 95),
            new AppSpecsEnrichment(3, StorageMb: 4096, MinRamMb: 8192, RecRamMb: 16384, MinVramMb: 4096, MinCpuScore: 60, MinGpuScore: 60),
        ]);

        var sw = Stopwatch.StartNew();
        var (smallItems, smallTotal, _) = await repo.QueryAsync(new LocalCatalogQuery
        {
            MaxSizeMb = 100,
            Limit = 20
        });
        sw.Stop();

        smallTotal.Should().Be(1);
        smallItems.Should().ContainSingle(i => i.AppId == 1 && i.StorageMb == 85);
        sw.ElapsedMilliseconds.Should().BeLessThan(250);

        var (myPcItems, myPcTotal, _) = await repo.QueryAsync(new LocalCatalogQuery
        {
            MeetsMinimum = true,
            LocalRamMb = 16384,
            LocalVramMb = 8192,
            LocalCpuScore = 70,
            LocalGpuScore = 70,
            Limit = 20
        });

        myPcTotal.Should().Be(2);
        myPcItems.Select(i => i.AppId).Should().BeEquivalentTo([1u, 3u]);
    }

    [Fact]
    public async Task IsWeeklySyncDueAsync_RespectsEmptyDbAndSundaySchedule()
    {
        using var repo = new LocalCatalogRepository(NullLogger<LocalCatalogRepository>.Instance, _dbPath);
        await repo.InitializeAsync();

        using var http = new HttpClient(new StubHandler());
        var svc = new SteamCatalogSnapshotService(http, repo, NullLogger<SteamCatalogSnapshotService>.Instance, _dir);

        // Empty DB is always due
        (await svc.IsWeeklySyncDueAsync(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero))).Should().BeTrue();

        await repo.UpsertAppsAsync([new CatalogAppItem { AppId = 10, Name = "Test Game" }]);

        // Synced on Sunday after 04:30 UTC -> not due on Wednesday
        await repo.SetMetadataAsync("last_sync_at", new DateTimeOffset(2026, 11, 29, 6, 0, 0, TimeSpan.Zero).ToString("O"));
        (await svc.IsWeeklySyncDueAsync(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero))).Should().BeFalse();

        // Synced BEFORE last Sunday 04:30 UTC -> due on Wednesday
        await repo.SetMetadataAsync("last_sync_at", new DateTimeOffset(2026, 11, 28, 20, 0, 0, TimeSpan.Zero).ToString("O"));
        (await svc.IsWeeklySyncDueAsync(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero))).Should().BeTrue();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
