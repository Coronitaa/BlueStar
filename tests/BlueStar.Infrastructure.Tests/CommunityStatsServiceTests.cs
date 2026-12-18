using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Services;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

[CollectionDefinition("CommunityStatsEnv", DisableParallelization = true)]
public class CommunityStatsEnvCollection { }

[Collection("CommunityStatsEnv")]
public class CommunityStatsServiceTests
{
    private readonly CommunityStatsService _service;
    private readonly Mock<ICacheService> _cacheMock;

    public CommunityStatsServiceTests()
    {
        var httpClient = new HttpClient();
        _cacheMock = new Mock<ICacheService>();
        var tempSettingsPath = Path.Combine(Path.GetTempPath(), $"bluestar_test_settings_{Guid.NewGuid():N}.json");
        var settingsService = new AppSettingsService(NullLogger<AppSettingsService>.Instance, tempSettingsPath);

        _service = new CommunityStatsService(
            httpClient,
            _cacheMock.Object,
            settingsService,
            NullLogger<CommunityStatsService>.Instance);
    }

    [Fact]
    public async Task GetTrendingBlueStarAsync_ExecutesGracefully()
    {
        // Act
        var results = await _service.GetTrendingBlueStarAsync(CancellationToken.None);

        // Assert
        results.Should().NotBeNull();
    }

    [Fact]
    public async Task GetMostPlayedBlueStarAsync_ExecutesGracefully()
    {
        // Act
        var results = await _service.GetMostPlayedBlueStarAsync(CancellationToken.None);

        // Assert
        results.Should().NotBeNull();
    }

    [Theory]
    [InlineData("most_played")]
    [InlineData("trending")]
    [InlineData("top_sellers")]
    [InlineData("top_rated")]
    public async Task GetSteamDbListAsync_ReturnsItemsOrEmptyGracefully(string listType)
    {
        // Act
        var results = await _service.GetSteamDbListAsync(listType, CancellationToken.None);

        // Assert
        results.Should().NotBeNull();
    }

    [Theory]
    [InlineData("added")]
    [InlineData("updated")]
    public async Task GetDepotBoxFeedAsync_ReturnsItemsOrEmptyGracefully(string feedType)
    {
        // Act
        var results = await _service.GetDepotBoxFeedAsync(feedType, CancellationToken.None);

        // Assert
        results.Should().NotBeNull();
    }

    [Fact]
    public async Task ReportInstanceAddedAsync_CompletesGracefully()
    {
        // Act
        Func<Task> act = async () => await _service.ReportInstanceAddedAsync(730, "Counter-Strike 2");

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ReportGamePlayAsync_CompletesGracefully()
    {
        // Act
        Func<Task> act = async () => await _service.ReportGamePlayAsync(730, "Counter-Strike 2", TimeSpan.FromMinutes(45));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ReportGamePlayAsync_SkipsShortDuration()
    {
        // Act: sessions under 3 minutes should complete immediately without error
        Func<Task> act = async () => await _service.ReportGamePlayAsync(730, "Counter-Strike 2", TimeSpan.FromSeconds(30));

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task SyncInstancesAsync_CompletesGracefully()
    {
        var instances = new[]
        {
            new GameInstance
            {
                Name = "Stardew Valley",
                AppId = 413150,
                InstallPath = @"C:\Games\Stardew"
            }
        };

        Func<Task> act = async () => await _service.SyncInstancesAsync(instances, CancellationToken.None);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public void CircuitBreaker_TripsAndResetsCorrectly()
    {
        CommunityStatsService.ResetCircuit();
        CommunityStatsService.IsCircuitOpen().Should().BeFalse();

        CommunityStatsService.TripCircuit(TimeSpan.FromMinutes(10), "Test quota hit");
        CommunityStatsService.IsCircuitOpen().Should().BeTrue();

        CommunityStatsService.ResetCircuit();
        CommunityStatsService.IsCircuitOpen().Should().BeFalse();
    }

    [Fact]
    public async Task SyncInstancesAsync_SendsDeltaOnly_AndSkipsAlreadyReportedAppIds()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "BlueStar_StatsSync_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsPath = Path.Combine(tempDir, "settings.json");
            var settingsService = new AppSettingsService(NullLogger<AppSettingsService>.Instance, settingsPath);
            await settingsService.SetEnableCommunityTelemetryAsync(true);

            int workerPosts = 0;
            string? postedBody = null;
            var handler = new StubHttpHandler(async req =>
            {
                if (req.RequestUri?.AbsolutePath.Contains("/api/stats/sync-instances") == true)
                {
                    workerPosts++;
                    postedBody = await req.Content!.ReadAsStringAsync();
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
                }
                return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
            });

            using var http = new HttpClient(handler);
            var origEnv = Environment.GetEnvironmentVariable("BLUESTAR_COMMUNITY_STATS_URL");
            Environment.SetEnvironmentVariable("BLUESTAR_COMMUNITY_STATS_URL", "https://example.workers.dev");
            try
            {
                CommunityStatsService.ResetCircuit();
                var svc = new CommunityStatsService(
                    http,
                    _cacheMock.Object,
                    settingsService,
                    NullLogger<CommunityStatsService>.Instance,
                    recommendedStorePath: Path.Combine(tempDir, "recommended.json"));

                var instances = new[]
                {
                    new GameInstance { Name = "CS2", AppId = 730, InstallPath = tempDir },
                    new GameInstance { Name = "Stardew Valley", AppId = 413150, InstallPath = tempDir }
                };

                await svc.SyncInstancesAsync(instances, CancellationToken.None);
                workerPosts.Should().Be(1);
                postedBody.Should().Contain("730").And.Contain("413150");

                // Simulate 24h elapsed with same instances: delta is empty -> 0 Worker POSTs
                await settingsService.SetLastCommunitySyncUtcAsync(DateTimeOffset.UtcNow.AddHours(-25));
                await svc.SyncInstancesAsync(instances, CancellationToken.None);
                workerPosts.Should().Be(1);
            }
            finally
            {
                Environment.SetEnvironmentVariable("BLUESTAR_COMMUNITY_STATS_URL", origEnv);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request);
    }
}
