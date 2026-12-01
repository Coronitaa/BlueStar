using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Mods.Ue4ss;

/// <summary>What UE4SS wrote into the game, so uninstall removes exactly that.</summary>
public sealed record Ue4ssManifest(string Version, DateTimeOffset InstalledAt, List<string> Files);

/// <summary>Downloads, installs and removes UE4SS from GitHub releases (same HttpClient/cache pattern as <see cref="BepInExService"/>).</summary>
public sealed class Ue4ssService : IUe4ssService
{
    private const string ReleasesUrl = "https://api.github.com/repos/UE4SS-RE/RE-UE4SS/releases?per_page=30";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);
    private static IReadOnlyList<BepInExRelease>? _cachedReleases;
    private static DateTimeOffset _cacheExpiry = DateTimeOffset.MinValue;

    // User-edited files that an update must not clobber.
    private static readonly string[] PreservedOnUpdate = ["UE4SS-settings.ini", "mods.txt"];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly HttpClient _http;
    private readonly ILogger<Ue4ssService> _logger;

    public Ue4ssService(HttpClient http, ILogger<Ue4ssService> logger)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BlueStar-App", "1.0"));
    }

    public async Task<IReadOnlyList<BepInExRelease>> GetAvailableReleasesAsync(CancellationToken ct = default)
    {
        if (_cachedReleases != null && DateTimeOffset.UtcNow < _cacheExpiry) return _cachedReleases;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ReleasesUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github.v3+json"));
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var releases = Ue4ssReleaseParser.Parse(doc.RootElement);
            if (releases.Count == 0) throw new InvalidDataException("No UE4SS runtime asset found in the releases.");

            _cachedReleases = releases;
            _cacheExpiry = DateTimeOffset.UtcNow.Add(CacheDuration);
            return releases;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to fetch UE4SS releases from GitHub API");
            return
            [
                new BepInExRelease("v3.0.1", "3.0.1", "https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v3.0.1/UE4SS_v3.0.1.zip", "x64", 0, DateTimeOffset.UtcNow),
                new BepInExRelease("v2.5.2", "2.5.2", "https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v2.5.2/UE4SS_v2.5.2.zip", "x64", 0, DateTimeOffset.UtcNow)
            ];
        }
    }

    public string? ResolveTargetDirectory(string gameInstallPath) => Ue4ssPaths.ResolveTarget(gameInstallPath)?.Directory;

    public bool IsInstalled(string gameInstallPath)
    {
        var dir = ResolveTargetDirectory(gameInstallPath);
        return dir != null && Ue4ssPaths.IsInstalled(dir);
    }

    public Task<string?> GetInstalledVersionAsync(string gameInstallPath, CancellationToken ct = default)
    {
        var dir = ResolveTargetDirectory(gameInstallPath);
        if (dir == null || !Ue4ssPaths.IsInstalled(dir)) return Task.FromResult<string?>(null);

        var manifest = ReadManifest(dir);
        if (!string.IsNullOrWhiteSpace(manifest?.Version)) return Task.FromResult<string?>(manifest!.Version);

        try
        {
            var dll = Path.Combine(Ue4ssPaths.BaseDirectory(dir), "UE4SS.dll");
            var v = BepInExService.CleanVersionString(FileVersionInfo.GetVersionInfo(dll).ProductVersion);
            return Task.FromResult<string?>(string.IsNullOrWhiteSpace(v) ? "unknown" : v);
        }
        catch
        {
            return Task.FromResult<string?>("unknown");
        }
    }

    public async Task<bool> InstallAsync(string gameInstallPath, BepInExRelease release, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var dir = ResolveTargetDirectory(gameInstallPath);
        if (dir == null)
        {
            _logger.LogError("Cannot install UE4SS: no *-Win64-Shipping.exe / *-WinGDK-Shipping.exe under {Path}", gameInstallPath);
            return false;
        }

        // WindowsApps / Xbox Content folders reject writes; say why instead of failing inside the copy.
        if (GameInstallAccess.Diagnose(dir) is { } blocked) throw new LocalizedModException(blocked);

        var tempZip = Path.Combine(Path.GetTempPath(), $"ue4ss_{Guid.NewGuid():N}.zip");
        try
        {
            progress?.Report(10.0);
            using (var resp = await _http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var fs = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    read += n;
                    if (total > 0) progress?.Report(Math.Min(70.0, 10.0 + read / (double)total * 60.0));
                }
            }

            progress?.Report(75.0);
            InstallFromZip(tempZip, dir, release.Version);
            progress?.Report(100.0);
            _logger.LogInformation("UE4SS {Version} installed into {Dir}", release.Version, dir);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to install UE4SS into {Dir}", dir);
            return false;
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    public Task<bool> UninstallAsync(string gameInstallPath, CancellationToken ct = default)
    {
        var dir = ResolveTargetDirectory(gameInstallPath);
        if (dir == null) return Task.FromResult(false);
        try
        {
            return Task.FromResult(UninstallFromManifest(dir));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to uninstall UE4SS from {Dir}", dir);
            return Task.FromResult(false);
        }
    }

    // ── Static, network-free core (unit-tested) ─────────────────────────────

    /// <summary>
    /// Extracts the UE4SS zip so dwmapi.dll sits in <paramref name="targetDirectory"/> next to the exe.
    /// Handles zips with files at the root or inside a wrapper folder. Records written files in the manifest.
    /// </summary>
    public static Ue4ssManifest InstallFromZip(string zipPath, string targetDirectory, string version)
    {
        var target = Path.GetFullPath(targetDirectory);
        using var zip = ZipFile.OpenRead(zipPath);

        var anchor = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) && e.Name.Equals("dwmapi.dll", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName.Count(c => c is '/' or '\\'))
            .FirstOrDefault()
            ?? throw new InvalidDataException("The archive does not contain dwmapi.dll; it is not a UE4SS runtime package.");

        var prefix = anchor.FullName[..(anchor.FullName.Length - anchor.Name.Length)].Replace('\\', '/');
        var previous = ReadManifest(target);
        var written = new List<string>();

        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var full = entry.FullName.Replace('\\', '/');
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

            var rel = full[prefix.Length..];
            var dest = Path.GetFullPath(Path.Combine(target, rel));
            if (!dest.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe path in archive: {entry.FullName}");

            var isPreserved = PreservedOnUpdate.Contains(entry.Name, StringComparer.OrdinalIgnoreCase);
            var relOs = rel.Replace('/', Path.DirectorySeparatorChar);
            if (File.Exists(dest) && isPreserved && previous?.Files.Contains(relOs, StringComparer.OrdinalIgnoreCase) == true)
                continue; // keep the user's settings; the file stays in the manifest below

            if (File.Exists(dest) && !(previous?.Files.Contains(relOs, StringComparer.OrdinalIgnoreCase) ?? false) && isPreserved)
                continue; // pre-existing file we did not create: leave it, do not claim it

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
            written.Add(relOs);
        }

        var files = (previous?.Files ?? []).Concat(written).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var manifest = new Ue4ssManifest(version, DateTimeOffset.UtcNow, files);
        File.WriteAllText(Path.Combine(target, Ue4ssPaths.ManifestFileName), JsonSerializer.Serialize(manifest, JsonOptions));
        return manifest;
    }

    public static Ue4ssManifest? ReadManifest(string targetDirectory)
    {
        var path = Path.Combine(targetDirectory, Ue4ssPaths.ManifestFileName);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<Ue4ssManifest>(File.ReadAllText(path)); }
        catch { return null; }
    }

    /// <summary>Deletes only manifest files, then empty parent folders up to (not including) the target directory.</summary>
    public static bool UninstallFromManifest(string targetDirectory)
    {
        var target = Path.GetFullPath(targetDirectory);
        var manifest = ReadManifest(target);
        if (manifest == null) return false;

        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in manifest.Files)
        {
            var path = Path.GetFullPath(Path.Combine(target, rel));
            if (!path.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(path)) File.Delete(path);
            for (var d = Path.GetDirectoryName(path); d != null && d.Length > target.Length; d = Path.GetDirectoryName(d))
                dirs.Add(d);
        }

        foreach (var d in dirs.OrderByDescending(d => d.Length))
        {
            if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        }

        File.Delete(Path.Combine(target, Ue4ssPaths.ManifestFileName));
        return true;
    }
}
