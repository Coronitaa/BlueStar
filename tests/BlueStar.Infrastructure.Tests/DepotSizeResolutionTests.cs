using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Metadata;
using BlueStar.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public class DepotSizeResolutionTests
{
    private sealed class StubHttpHandler(string jsonResponse) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonResponse, Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task SteamStoreApiClient_And_BuildResolver_PopulateNonZeroDepotSizes()
    {
        const string steamCmdPayload = """
        {
          "data": {
            "413150": {
              "common": { "type": "Game" },
              "depots": {
                "branches": {
                  "public": { "buildid": "25937647", "timeupdated": "1760400000" }
                },
                "3861711": {
                  "name": "Main Windows Content",
                  "maxsize": "1234567890",
                  "config": { "oslist": "windows", "osarch": "64" },
                  "manifests": {
                    "public": {
                      "gid": "1579516122694495157",
                      "size": "987654321",
                      "download": "654321000"
                    }
                  }
                }
              }
            }
          }
        }
        """;

        var http = new HttpClient(new StubHttpHandler(steamCmdPayload));
        var steamClient = new SteamStoreApiClient(http, NullLogger<SteamStoreApiClient>.Instance);
        var unified = await steamClient.GetAppUnifiedInfoAsync(413150);

        unified.Should().NotBeNull();
        unified!.Builds.Should().ContainSingle();
        unified.Builds[0].DepotSizes[3861711].Should().Be(987654321L);
        unified.Builds[0].TotalSizeBytes.Should().Be(987654321L);
        unified.DepotEnrichment[3861711].MaxSizeBytes.Should().Be(1234567890L);

        var registryMock = new Mock<IManifestRegistry>();
        registryMock.Setup(r => r.DiscoverManifestsAsync(413150, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ManifestArtifact>());

        var resolver = new BuildResolver(
            steamClient,
            registryMock.Object,
            NullLogger<BuildResolver>.Instance);

        var versions = await resolver.GetAvailableVersionsAsync(413150);
        versions.Should().ContainSingle();
        versions[0].Depots.Should().ContainSingle();
        versions[0].Depots[0].DepotId.Should().Be(3861711u);
        versions[0].Depots[0].SizeBytes.Should().Be(987654321L);
        versions[0].Depots[0].Name.Should().Be("Main Windows Content");
    }
}
