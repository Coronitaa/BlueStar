using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.DepotBox;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Hubcap;

/// <summary>
/// HTTP client for the Hubcap Manifest REST API (hubcapmanifest.com/api/v1), authenticated with the user's
/// own key as a Bearer token. The key lives in secure storage, never in the app or the repo.
/// </summary>
public sealed class HubcapApiClient : IHubcapApiClient
{
    /// <summary>Secure storage entry that holds the user's Hubcap key.</summary>
    public const string ApiKeyStorageKey = "hubcap_api_key";

    /// <summary>Where the API lives; the HTTP client's BaseAddress takes precedence when set.</summary>
    public const string DefaultBaseUrl = "https://hubcapmanifest.com";

    private readonly HttpClient _http;
    private readonly ISecureStorage _secureStorage;
    private readonly ILogger<HubcapApiClient> _logger;

    public HubcapApiClient(HttpClient http, ISecureStorage secureStorage, ILogger<HubcapApiClient> logger)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _secureStorage = secureStorage ?? throw new ArgumentNullException(nameof(secureStorage));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<string?> GetKeyAsync(CancellationToken ct = default)
    {
        var key = await _secureStorage.GetAsync(ApiKeyStorageKey, ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    /// <inheritdoc />
    public async Task SetKeyAsync(string? apiKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            await _secureStorage.DeleteAsync(ApiKeyStorageKey, ct).ConfigureAwait(false);
            return;
        }

        await _secureStorage.SetAsync(ApiKeyStorageKey, apiKey.Trim(), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> CheckAvailabilityAsync(uint appId, CancellationToken ct = default)
    {
        var json = await GetTextOrNullAsync($"/api/v1/status/{appId}", appId, ct).ConfigureAwait(false);
        if (json is null) return false;

        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object
               && doc.RootElement.TryGetProperty("manifest_file_exists", out var exists)
               && exists.ValueKind == JsonValueKind.True;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ManifestInfo>> GetManifestsAsync(uint appId, CancellationToken ct = default)
    {
        var json = await GetTextOrNullAsync($"/api/v1/manifest/{appId}/contents", appId, ct).ConfigureAwait(false);
        return json is null ? [] : DepotBoxApiClient.ParseManifests(json);
    }

    /// <inheritdoc />
    public async Task<string> DownloadArchiveAsync(uint appId, string targetDirectory, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);

        using var request = await CreateRequestAsync($"/api/v1/manifest/{appId}", ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("No Hubcap API key is configured.");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        EnsureSuccess(response);

        Directory.CreateDirectory(targetDirectory);
        var filePath = Path.Combine(targetDirectory, $"hubcap_{appId}.zip");
        try
        {
            await using var content = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var file = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await content.CopyToAsync(file, ct).ConfigureAwait(false);
        }
        catch
        {
            try { File.Delete(filePath); } catch { }
            throw;
        }

        await EnsureLuaAsync(filePath, appId, ct).ConfigureAwait(false);
        return filePath;
    }

    /// <summary>
    /// The archive parser needs a .lua (app and depot keys) in the zip. When Hubcap's zip holds only manifests,
    /// fetches the app's lua and adds it, so the zip can go through the same parse/import path as DepotBox's.
    /// </summary>
    private async Task EnsureLuaAsync(string zipPath, uint appId, CancellationToken ct)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            if (zip.Entries.Any(e => e.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))) return;
        }
        catch (InvalidDataException ex)
        {
            _logger.LogWarning(ex, "Hubcap archive for AppId {AppId} is not a valid zip", appId);
            return;
        }

        string? lua;
        try
        {
            lua = await GetTextOrNullAsync($"/api/v1/lua/{appId}", appId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Hubcap lua for AppId {AppId} could not be fetched", appId);
            return;
        }

        if (string.IsNullOrWhiteSpace(lua)) return;

        using var update = ZipFile.Open(zipPath, ZipArchiveMode.Update);
        await using var writer = new StreamWriter(update.CreateEntry($"{appId}.lua").Open());
        await writer.WriteAsync(lua.AsMemory(), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ValidateKeyAsync(CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync("/api/v1/user/stats", ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("No Hubcap API key is configured.");
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        EnsureSuccess(response);
    }

    /// <summary>GETs an endpoint as text. Null when there is no key (nothing is sent) or Hubcap answers 404.</summary>
    private async Task<string?> GetTextOrNullAsync(string endpoint, uint appId, CancellationToken ct)
    {
        if (appId == 0) return null;

        using var request = await CreateRequestAsync(endpoint, ct).ConfigureAwait(false);
        if (request is null) return null;

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            _logger.LogDebug("Hubcap has nothing for AppId {AppId} ({Endpoint})", appId, endpoint);
            return null;
        }

        EnsureSuccess(response);
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private async Task<HttpRequestMessage?> CreateRequestAsync(string endpoint, CancellationToken ct)
    {
        var key = await GetKeyAsync(ct).ConfigureAwait(false);
        if (key is null) return null;

        var baseUri = _http.BaseAddress ?? new Uri(DefaultBaseUrl);
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, endpoint));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    private void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;

        var status = (int)response.StatusCode;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _logger.LogWarning("Hubcap API rejected the key ({Status})", status);
            throw new UnauthorizedAccessException($"Hubcap API: invalid or missing API key ({status}).");
        }

        throw new HttpRequestException($"Hubcap API error {status}.", null, response.StatusCode);
    }
}
