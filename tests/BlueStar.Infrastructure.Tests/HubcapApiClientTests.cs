using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.DepotBox;
using BlueStar.Infrastructure.Hubcap;
using BlueStar.Infrastructure.Providers.Manifest;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class HubcapApiClientTests : IDisposable
{
    private const string TestKey = "test-key-not-real";

    private const string ContentsJson = """
        { "app_id": "400", "zip_exists": true, "manifest_count": 1,
          "manifests": [ { "depot_id": "401", "manifest_id": "1234567890123456789", "filename": "401_1234567890123456789.manifest" } ] }
        """;

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"hubcap_test_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class InMemorySecureStorage : ISecureStorage
    {
        public Dictionary<string, string> Values { get; } = new();

        public Task<string?> GetAsync(string key, CancellationToken ct) =>
            Task.FromResult(Values.TryGetValue(key, out var v) ? v : null);

        public Task SetAsync(string key, string value, CancellationToken ct)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(string key, CancellationToken ct) => Task.FromResult(Values.Remove(key));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public List<HttpRequestMessage> Requests { get; } = [];

        public StubHandler(HttpStatusCode status, string body = "") =>
            _respond = _ => new HttpResponseMessage(status) { Content = new StringContent(body) };

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_respond(request));
        }
    }

    private static HubcapApiClient CreateClient(StubHandler handler, string? key = TestKey)
    {
        var storage = new InMemorySecureStorage();
        if (key != null) storage.Values[HubcapApiClient.ApiKeyStorageKey] = key;
        return new HubcapApiClient(new HttpClient(handler) { BaseAddress = new Uri(HubcapApiClient.DefaultBaseUrl) },
            storage, NullLogger<HubcapApiClient>.Instance);
    }

    [Fact]
    public async Task GetManifestsAsync_ParsesContents_AndSendsBearerKey()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, ContentsJson);
        var client = CreateClient(handler);

        // Act
        var manifests = await client.GetManifestsAsync(400);

        // Assert
        manifests.Should().ContainSingle();
        manifests[0].DepotId.Should().Be(401u);
        manifests[0].ManifestId.Should().Be(1234567890123456789UL);
        var request = handler.Requests.Should().ContainSingle().Subject;
        request.RequestUri!.AbsolutePath.Should().Be("/api/v1/manifest/400/contents");
        request.Headers.Authorization!.Scheme.Should().Be("Bearer");
        request.Headers.Authorization.Parameter.Should().Be(TestKey);
    }

    [Fact]
    public async Task GetManifestsAsync_ThrowsUnauthorized_WhenKeyIsRejected()
    {
        var client = CreateClient(new StubHandler(HttpStatusCode.Unauthorized, "{\"error\":\"Invalid API key\"}"));

        var act = () => client.GetManifestsAsync(400);

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task GetManifestsAsync_ReturnsEmpty_WhenAppIsNotFound()
    {
        var client = CreateClient(new StubHandler(HttpStatusCode.NotFound));

        var manifests = await client.GetManifestsAsync(400);

        manifests.Should().BeEmpty();
    }

    [Fact]
    public async Task Queries_AreSkippedWithoutNetworkCall_WhenNoKeyIsSet()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, ContentsJson);
        var client = CreateClient(handler, key: null);

        // Act
        var manifests = await client.GetManifestsAsync(400);
        var available = await client.CheckAvailabilityAsync(400);

        // Assert
        manifests.Should().BeEmpty();
        available.Should().BeFalse();
        handler.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{ "app_id": "400", "status": "available", "manifest_file_exists": true }""", true)]
    [InlineData("""{ "app_id": "400", "status": "missing", "manifest_file_exists": false }""", false)]
    public async Task CheckAvailabilityAsync_ReadsManifestFileExists(string body, bool expected)
    {
        var handler = new StubHandler(HttpStatusCode.OK, body);
        var client = CreateClient(handler);

        var available = await client.CheckAvailabilityAsync(400);

        available.Should().Be(expected);
        handler.Requests[0].RequestUri!.AbsolutePath.Should().Be("/api/v1/status/400");
    }

    [Fact]
    public async Task CheckAvailabilityAsync_ReturnsFalse_WhenAppIsNotFound()
    {
        var client = CreateClient(new StubHandler(HttpStatusCode.NotFound));

        (await client.CheckAvailabilityAsync(400)).Should().BeFalse();
    }

    [Fact]
    public async Task DownloadArchiveAsync_WritesZip_ToTargetDirectory()
    {
        // Arrange
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) });
        var client = CreateClient(handler);

        // Act
        var path = await client.DownloadArchiveAsync(400, _tempDir);

        // Assert
        File.ReadAllBytes(path).Should().Equal(1, 2, 3, 4);
        handler.Requests[0].RequestUri!.AbsolutePath.Should().Be("/api/v1/manifest/400");
    }

    [Fact]
    public async Task DownloadArchiveAsync_ThrowsNotFound_WhenHubcapHasNoZip()
    {
        var client = CreateClient(new StubHandler(HttpStatusCode.NotFound));

        var act = () => client.DownloadArchiveAsync(400, _tempDir);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ValidateKeyAsync_ThrowsUnauthorized_WhenKeyIsRejected()
    {
        var client = CreateClient(new StubHandler(HttpStatusCode.Forbidden));

        var act = () => client.ValidateKeyAsync();

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task SetKeyAsync_BlankValue_RemovesTheKey()
    {
        var client = CreateClient(new StubHandler(HttpStatusCode.OK));

        await client.SetKeyAsync("  ");

        (await client.GetKeyAsync()).Should().BeNull();
    }

    [Fact]
    public async Task Provider_WithoutKey_FindsNothing_AndDownloadIsNotSupported()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, ContentsJson);
        var cache = new Mock<IManifestCacheService>();
        var provider = new HubcapManifestProvider(
            CreateClient(handler, key: null),
            new Mock<IDepotBoxArchiveParser>().Object,
            cache.Object,
            NullLogger<HubcapManifestProvider>.Instance);

        // Act
        var available = await provider.IsAvailableAsync(400);
        var discovered = await provider.DiscoverManifestsAsync(400);
        var download = () => provider.DownloadManifestAsync(401, 1234567890123456789UL, _tempDir, 400);

        // Assert
        available.Should().BeFalse();
        discovered.Should().BeEmpty();
        await download.Should().ThrowAsync<NotSupportedException>();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Provider_DownloadManifest_ExtractsAndCachesTheRequestedManifest()
    {
        // Arrange
        var zipBytes = BuildZip(("401_1234567890123456789.manifest", [9, 9, 9]));
        var handler = new StubHandler(req => req.RequestUri!.AbsolutePath switch
        {
            var p when p.EndsWith("/contents", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ContentsJson) },
            var p when p.StartsWith("/api/v1/lua/", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) }
        });

        var stored = Path.Combine(_tempDir, "cache.manifest");
        Directory.CreateDirectory(_tempDir);
        var cacheStored = false;
        var cache = new Mock<IManifestCacheService>();
        cache.Setup(c => c.HasManifest(401, 1234567890123456789UL)).Returns(() => cacheStored);
        cache.Setup(c => c.GetManifestPath(401, 1234567890123456789UL)).Returns(() => cacheStored ? stored : null);
        cache.Setup(c => c.StoreManifestFileAsync(401, 1234567890123456789UL, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<uint, ulong, string, CancellationToken>((_, _, src, _) =>
            {
                File.Copy(src, stored, overwrite: true);
                cacheStored = true;
                return Task.FromResult(stored);
            });

        var parser = new DepotBoxArchiveParser(NullLogger<DepotBoxArchiveParser>.Instance, new DepotBoxLuaParser(NullLogger<DepotBoxLuaParser>.Instance));
        var provider = new HubcapManifestProvider(CreateClient(handler), parser, cache.Object, NullLogger<HubcapManifestProvider>.Instance);

        // Act
        var path = await provider.DownloadManifestAsync(401, 1234567890123456789UL, Path.Combine(_tempDir, "out"), 400);

        // Assert
        File.ReadAllBytes(path).Should().Equal(9, 9, 9);
        Path.GetFileName(path).Should().Be("401_1234567890123456789.manifest");
        handler.Requests.Select(r => r.RequestUri!.AbsolutePath)
            .Should().Equal("/api/v1/manifest/400/contents", "/api/v1/manifest/400", "/api/v1/lua/400");
    }

    [Fact]
    public async Task DownloadArchiveAsync_AddsLua_WhenTheZipHasOnlyManifests()
    {
        // Arrange
        var zipBytes = BuildZip(("401_1234567890123456789.manifest", [1]));
        var handler = new StubHandler(req => req.RequestUri!.AbsolutePath.StartsWith("/api/v1/lua/", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("addappid(400)") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });

        // Act
        var path = await CreateClient(handler).DownloadArchiveAsync(400, _tempDir);

        // Assert
        using var zip = ZipFile.OpenRead(path);
        zip.Entries.Select(e => e.Name).Should().BeEquivalentTo("401_1234567890123456789.manifest", "400.lua");
        handler.Requests.Select(r => r.RequestUri!.AbsolutePath).Should().Equal("/api/v1/manifest/400", "/api/v1/lua/400");
    }

    [Fact]
    public async Task DownloadArchiveAsync_KeepsZip_WhenItAlreadyHasLua()
    {
        var zipBytes = BuildZip(("400.lua", [1]), ("401_1.manifest", [2]));
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });

        await CreateClient(handler).DownloadArchiveAsync(400, _tempDir);

        handler.Requests.Should().ContainSingle();
    }

    // ── DepotBox archive download falls back to Hubcap ──

    private static DepotBoxApiClient CreateDepotBox(HttpStatusCode status, IHubcapApiClient? hubcap)
    {
        var auth = new Mock<IDepotBoxAuthService>();
        auth.Setup(a => a.GetEffectiveApiKeyAsync(It.IsAny<CancellationToken>())).ReturnsAsync("depotbox-test-key");
        var http = new HttpClient(new StubHandler(status, "{}")) { BaseAddress = new Uri("https://depotbox.lol") };
        return new DepotBoxApiClient(http, auth.Object, NullLogger<DepotBoxApiClient>.Instance, hubcap: hubcap);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task DepotBoxDownloadArchive_UsesHubcap_WhenDepotBoxHasNoneAndKeyIsSet(HttpStatusCode depotBoxStatus)
    {
        // Arrange
        var hubcap = new Mock<IHubcapApiClient>();
        hubcap.Setup(h => h.GetKeyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(TestKey);
        hubcap.Setup(h => h.DownloadArchiveAsync(400, _tempDir, It.IsAny<CancellationToken>())).ReturnsAsync("hubcap.zip");

        // Act
        var path = await CreateDepotBox(depotBoxStatus, hubcap.Object).DownloadArchiveAsync(400, _tempDir, null, CancellationToken.None);

        // Assert
        path.Should().Be("hubcap.zip");
    }

    [Fact]
    public async Task DepotBoxDownloadArchive_KeepsDepotBoxError_WhenNoHubcapKey()
    {
        var hubcap = new Mock<IHubcapApiClient>();
        hubcap.Setup(h => h.GetKeyAsync(It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

        var act = () => CreateDepotBox(HttpStatusCode.NotFound, hubcap.Object).DownloadArchiveAsync(400, _tempDir, null, CancellationToken.None);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.NotFound);
        hubcap.Verify(h => h.DownloadArchiveAsync(It.IsAny<uint>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DepotBoxDownloadArchive_KeepsDepotBoxError_WhenHubcapHasNothingEither()
    {
        var hubcap = new Mock<IHubcapApiClient>();
        hubcap.Setup(h => h.GetKeyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(TestKey);
        hubcap.Setup(h => h.DownloadArchiveAsync(It.IsAny<uint>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("not found", null, HttpStatusCode.NotFound));

        var act = () => CreateDepotBox(HttpStatusCode.NotFound, hubcap.Object).DownloadArchiveAsync(400, _tempDir, null, CancellationToken.None);

        (await act.Should().ThrowAsync<HttpRequestException>()).WithMessage("*DepotBox*");
    }

    private static byte[] BuildZip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(data);
            }
        }

        return ms.ToArray();
    }
}
