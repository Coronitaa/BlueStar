using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Mods;

/// <summary>
/// Service that synchronizes with BepInEx releases on GitHub, installs and uninstalls BepInEx on Unity games.
/// </summary>
public sealed class BepInExService : IBepInExService
{
    private const string ReleasesUrl = "https://api.github.com/repos/BepInEx/BepInEx/releases?per_page=30";
    private const string DownloadBase = "https://github.com/BepInEx/BepInEx/releases/download/";

    private static readonly string[] NonUnityAssetMarkers =
        ["linux", "macos", "osx", "unix", "nixos", "darwin", "freebsd", "net.framework", "net.coreclr", "netlauncher", "patcher"];
    private static readonly Regex BitnessPattern = new("(?<![a-z0-9])(x64|x86)(?![a-z0-9])", RegexOptions.Compiled);

    private static readonly DateTimeOffset Release5Date = new(2025, 4, 22, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Release6Date = new(2024, 8, 27, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Known-good Windows assets, used when the GitHub API is unreachable or rate limited (names verified against the release pages).</summary>
    private static readonly IReadOnlyList<BepInExRelease> KnownReleases =
    [
        new("v5.4.23.3", "5.4.23.3", DownloadBase + "v5.4.23.3/BepInEx_win_x64_5.4.23.3.zip", "x64", 0, Release5Date),
        new("v5.4.23.3", "5.4.23.3", DownloadBase + "v5.4.23.3/BepInEx_win_x86_5.4.23.3.zip", "x86", 0, Release5Date),
        new("v6.0.0-pre.2", "6.0.0-pre.2", DownloadBase + "v6.0.0-pre.2/BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip", "x64", 0, Release6Date, UnityFlavor.IL2CPP),
        new("v6.0.0-pre.2", "6.0.0-pre.2", DownloadBase + "v6.0.0-pre.2/BepInEx-Unity.IL2CPP-win-x86-6.0.0-pre.2.zip", "x86", 0, Release6Date, UnityFlavor.IL2CPP),
        new("v6.0.0-pre.2", "6.0.0-pre.2", DownloadBase + "v6.0.0-pre.2/BepInEx-Unity.Mono-win-x64-6.0.0-pre.2.zip", "x64", 0, Release6Date),
        new("v6.0.0-pre.2", "6.0.0-pre.2", DownloadBase + "v6.0.0-pre.2/BepInEx-Unity.Mono-win-x86-6.0.0-pre.2.zip", "x86", 0, Release6Date),
    ];

    private readonly HttpClient _http;
    private readonly ILogger<BepInExService> _logger;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);
    private static IReadOnlyList<BepInExRelease>? _cachedReleases;
    private static DateTimeOffset _cacheExpiry = DateTimeOffset.MinValue;

    public BepInExService(HttpClient http, ILogger<BepInExService> logger)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BlueStar-App", "1.0"));
        }
    }

    /// <summary>
    /// Resolves the real game folder (UnityPlayer.dll or *_Data) below the install path, however deep the depot nested it.
    /// Falls back to the install path itself.
    /// </summary>
    public static string ResolveGameRoot(string installPath) => GameRootResolver.FindUnityRoot(installPath) ?? installPath;

    /// <inheritdoc />
    public async Task<IReadOnlyList<BepInExRelease>> GetAvailableReleasesAsync(bool includePreReleases = false, CancellationToken ct = default)
    {
        if (_cachedReleases == null || DateTimeOffset.UtcNow >= _cacheExpiry)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, ReleasesUrl);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github.v3+json"));

                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

                var parsed = ParseReleases(doc.RootElement);
                if (parsed.Count == 0) throw new InvalidDataException("No Windows BepInEx asset found in the GitHub releases.");

                _cachedReleases = parsed;
                _cacheExpiry = DateTimeOffset.UtcNow.Add(CacheDuration);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // GitHub's anonymous API allows 60 requests an hour; the known-good list keeps installs working when it is exhausted.
                _logger.LogWarning(ex, "Could not read the BepInEx releases from GitHub; using the built-in list");
                return Filter(KnownReleases, includePreReleases);
            }
        }

        return Filter(_cachedReleases, includePreReleases);
    }

    private static IReadOnlyList<BepInExRelease> Filter(IEnumerable<BepInExRelease> releases, bool includePreReleases) =>
        releases.Where(r => includePreReleases || !r.IsPreRelease).ToList();

    /// <summary>
    /// Turns the GitHub releases JSON into one entry per Windows Unity build (version x backend x bitness).
    /// Asset names seen in the wild: <c>BepInEx_win_x64_5.4.23.6.zip</c>, <c>BepInEx_x86_5.4.22.0.zip</c>,
    /// <c>BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip</c>, <c>BepInEx_UnityMono_x64_6.0.0-pre.1.zip</c>.
    /// .NET (NET.Framework / NET.CoreCLR / NetLauncher), Linux, macOS and Patcher assets are not for Unity games and are skipped.
    /// </summary>
    internal static IReadOnlyList<BepInExRelease> ParseReleases(JsonElement root)
    {
        var releases = new List<BepInExRelease>();
        if (root.ValueKind != JsonValueKind.Array) return releases;

        foreach (var release in root.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;

            var tag = release.GetProperty("tag_name").GetString() ?? "";
            var published = release.TryGetProperty("published_at", out var pub) && pub.TryGetDateTimeOffset(out var dto) ? dto : DateTimeOffset.UtcNow;
            var version = CleanVersionString(tag) ?? tag;
            var seen = new HashSet<(UnityFlavor, string)>();

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                var url = asset.GetProperty("browser_download_url").GetString() ?? "";
                if (!TryClassifyAsset(name, out var backend, out var arch) || !seen.Add((backend, arch))) continue;

                var size = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
                releases.Add(new BepInExRelease(tag, version, url, arch, size, published, backend));
            }
        }

        return releases.OrderByDescending(r => r.PublishedAt).ToList();
    }

    private static bool TryClassifyAsset(string assetName, out UnityFlavor backend, out string arch)
    {
        backend = UnityFlavor.Mono;
        arch = "";
        var n = assetName.ToLowerInvariant();
        if (!n.EndsWith(".zip") || NonUnityAssetMarkers.Any(n.Contains)) return false;

        var bits = BitnessPattern.Match(n);
        if (!bits.Success) return false;

        arch = bits.Value;
        backend = n.Contains("il2cpp") ? UnityFlavor.IL2CPP : UnityFlavor.Mono;
        return true;
    }

    /// <inheritdoc />
    public bool IsInstalled(string gameInstallPath)
    {
        if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath))
            return false;

        var root = ResolveGameRoot(gameInstallPath);
        var winhttp = Path.Combine(root, "winhttp.dll");
        var bepDll = Path.Combine(root, "BepInEx", "core", "BepInEx.dll");
        var bepCoreDll = Path.Combine(root, "BepInEx", "core", "BepInEx.Core.dll");
        var bepPreloaderDll = Path.Combine(root, "BepInEx", "core", "BepInEx.Preloader.dll");

        // The true presence of BepInEx is determined by the loader DLL (winhttp.dll) or the core engine DLLs.
        // A leftover BepInEx/ folder (e.g. plugins preserved on uninstall) does NOT mark BepInEx as installed.
        return File.Exists(winhttp) || File.Exists(bepDll) || File.Exists(bepCoreDll) || File.Exists(bepPreloaderDll);
    }

    /// <inheritdoc />
    public static string? CleanVersionString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        while (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            s = s[1..].TrimStart();
        }
        var plusIdx = s.IndexOf('+');
        if (plusIdx >= 0) s = s[..plusIdx].Trim();
        var parenIdx = s.IndexOf('(');
        if (parenIdx >= 0) s = s[..parenIdx].Trim();
        return s;
    }

    public Task<string?> GetInstalledVersionAsync(string gameInstallPath, CancellationToken ct = default)
    {
        if (!IsInstalled(gameInstallPath))
            return Task.FromResult<string?>(null);

        var root = ResolveGameRoot(gameInstallPath);
        try
        {
            var candidateDlls = new[]
            {
                Path.Combine(root, "BepInEx", "core", "BepInEx.Core.dll"),
                Path.Combine(root, "BepInEx", "core", "BepInEx.dll"),
                Path.Combine(root, "BepInEx", "core", "BepInEx.Preloader.dll")
            };

            foreach (var dll in candidateDlls)
            {
                if (File.Exists(dll))
                {
                    var vi = FileVersionInfo.GetVersionInfo(dll);
                    var cleanProd = CleanVersionString(vi.ProductVersion);
                    if (!string.IsNullOrWhiteSpace(cleanProd))
                        return Task.FromResult<string?>(cleanProd);
                    var cleanFile = CleanVersionString(vi.FileVersion);
                    if (!string.IsNullOrWhiteSpace(cleanFile))
                        return Task.FromResult<string?>(cleanFile);
                }
            }

            // Check changelog or doorstop
            var changelog = Path.Combine(root, "changelog.txt");
            if (File.Exists(changelog))
            {
                var lines = File.ReadLines(changelog).Take(5);
                foreach (var line in lines)
                {
                    if (line.Contains("BepInEx", StringComparison.OrdinalIgnoreCase) && line.Contains('.'))
                    {
                        var cleaned = CleanVersionString(line);
                        if (!string.IsNullOrWhiteSpace(cleaned))
                            return Task.FromResult<string?>(cleaned);
                    }
                }
            }

            return Task.FromResult<string?>("5.4.23.2");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read installed BepInEx version at {Path}", gameInstallPath);
            return Task.FromResult<string?>("5.4.23.2");
        }
    }

    /// <inheritdoc />
    public async Task<bool> InstallAsync(string gameInstallPath, BepInExRelease release, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath))
            throw new LocalizedModException(new LocalizedText("String_BepInExFolderMissing", "The game folder does not exist: '{0}'.", gameInstallPath));

        var gameRoot = ResolveGameRoot(gameInstallPath);
        if (GameInstallAccess.Diagnose(gameRoot) is { } blocked)
            throw new LocalizedModException(blocked);

        var tempZip = Path.Combine(Path.GetTempPath(), $"bepinex_{Guid.NewGuid():N}.zip");
        try
        {
            _logger.LogInformation("Downloading BepInEx {Version} ({Backend} {Arch}) from {Url}", release.Version, release.Backend, release.Architecture, release.DownloadUrl);
            progress?.Report(10.0);
            await DownloadAsync(release.DownloadUrl, tempZip, progress, ct).ConfigureAwait(false);

            progress?.Report(75.0);
            _logger.LogInformation("Extracting BepInEx to {Target}", gameRoot);
            ExtractTo(tempZip, gameRoot);

            progress?.Report(100.0);
            _logger.LogInformation("BepInEx {Version} installed successfully", release.Version);
            return true;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or InvalidOperationException))
        {
            _logger.LogError(ex, "Failed to install BepInEx {Version} to {Path}", release.Version, gameRoot);
            throw new LocalizedModException(DescribeFailure(ex, release, gameRoot), ex);
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    private async Task DownloadAsync(string url, string destination, IProgress<double>? progress, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? 0;

        using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var fs = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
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

    /// <summary>
    /// Extracts a BepInEx zip into the game folder. The archive root already mirrors the game folder
    /// (winhttp.dll, doorstop_config.ini, BepInEx/); a single wrapper folder is stripped. The loader's own
    /// doorstop_config.ini is kept as shipped, because BepInEx 6 IL2CPP needs a different target than BepInEx 5.
    /// </summary>
    internal static void ExtractTo(string zipPath, string gameRoot)
    {
        var root = Path.GetFullPath(gameRoot);
        using var zip = ZipFile.OpenRead(zipPath);

        var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
        var wrapper = CommonWrapper(files);

        foreach (var entry in files)
        {
            var relative = entry.FullName.Replace('\\', '/')[wrapper.Length..];
            var dest = Path.GetFullPath(Path.Combine(root, relative));
            if (!dest.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe path in the BepInEx archive: {entry.FullName}");

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }

        if (!Directory.Exists(Path.Combine(root, "BepInEx", "core")))
            throw new InvalidDataException("The downloaded archive is not a BepInEx build for Unity games (no BepInEx/core folder).");

        Directory.CreateDirectory(Path.Combine(root, "BepInEx", "plugins"));
        Directory.CreateDirectory(Path.Combine(root, "BepInEx", "config"));
    }

    /// <summary>"Wrapper/" when every file sits in one top folder that is not BepInEx itself, else "".</summary>
    private static string CommonWrapper(IReadOnlyList<ZipArchiveEntry> files)
    {
        var first = files.FirstOrDefault()?.FullName.Replace('\\', '/');
        var slash = first?.IndexOf('/') ?? -1;
        if (slash <= 0) return "";

        var top = first![..(slash + 1)];
        var isLoaderFolder = top.Equals("BepInEx/", StringComparison.OrdinalIgnoreCase) || top.Equals("dotnet/", StringComparison.OrdinalIgnoreCase);
        return !isLoaderFolder && files.All(e => e.FullName.Replace('\\', '/').StartsWith(top, StringComparison.OrdinalIgnoreCase)) ? top : "";
    }

    private static LocalizedText DescribeFailure(Exception ex, BepInExRelease release, string gameRoot) => ex switch
    {
        HttpRequestException http => new("String_BepInExDownloadFailed",
            "Could not download BepInEx {0} ({1}). Check your connection and try again.", release.Version, http.StatusCode?.ToString() ?? http.Message),
        UnauthorizedAccessException => new("String_BepInExNoWritePermission",
            "BlueStar has no permission to write to '{0}'. Check that the folder is not read-only. For Xbox / Microsoft Store installs: {1}", gameRoot, GameInstallAccess.XboxAdvice),
        IOException => new("String_BepInExFileInUse",
            "A BepInEx file in '{0}' is in use. Close the game and try again. ({1})", gameRoot, ex.Message),
        _ => new("String_BepInExInstallFailedReason", "BepInEx {0} could not be installed: {1}", release.Version, ex.Message)
    };
    /// <inheritdoc />
    public Task<bool> UninstallAsync(string gameInstallPath, bool keepPluginsFolder = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath))
            return Task.FromResult(false);

        var gameRoot = ResolveGameRoot(gameInstallPath);
        try
        {
            // Remove loader hooks and config files
            var filesToDelete = new[]
            {
                Path.Combine(gameRoot, "winhttp.dll"),
                Path.Combine(gameRoot, "doorstop_config.ini"),
                Path.Combine(gameRoot, "doorstop_config.json"),
                Path.Combine(gameRoot, "changelog.txt"),
                Path.Combine(gameRoot, "run_bepinex.sh"),
                Path.Combine(gameRoot, "doorstop_version")
            };

            foreach (var f in filesToDelete)
            {
                if (File.Exists(f))
                {
                    try { File.Delete(f); } catch { }
                }
            }

            var bepDir = Path.Combine(gameRoot, "BepInEx");
            if (Directory.Exists(bepDir))
            {
                if (keepPluginsFolder)
                {
                    // Clean only core, patchers, and cache
                    var coreDir = Path.Combine(bepDir, "core");
                    if (Directory.Exists(coreDir)) Directory.Delete(coreDir, recursive: true);

                    var patchersDir = Path.Combine(bepDir, "patchers");
                    if (Directory.Exists(patchersDir)) Directory.Delete(patchersDir, recursive: true);

                    var cacheDir = Path.Combine(bepDir, "cache");
                    if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true);
                }
                else
                {
                    Directory.Delete(bepDir, recursive: true);
                }
            }

            _logger.LogInformation("BepInEx uninstalled from {Path}", gameRoot);
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to uninstall BepInEx from {Path}", gameRoot);
            return Task.FromResult(false);
        }
    }
}
