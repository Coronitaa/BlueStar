using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BlueStar.Core.Helpers;
using BlueStar.Core.Models;

namespace BlueStar.App.Services;

/// <summary>
/// High-performance multi-tier image caching engine for BlueStar.
/// Provides:
/// 1. Instant L1 in-memory cache of frozen BitmapSource instances (0ms).
/// 2. Direct local disk loading for instance banners, custom artwork, and local files.
/// 3. Steam appcache/librarycache integration to load local Steam artwork without hitting the network.
/// 4. L2 persistent disk cache capped strictly at 60 MB with background LRU pruning.
/// 5. Resilient Steam CDN fallbacks with negative caching (tombstoning) for permanent 404s.
/// 6. Synchronous BitmapImage return for WPF ValueConverters preventing missing artwork in Library/Home/Detail.
/// </summary>
public sealed class ImageCacheService
{
    private static readonly Lazy<ImageCacheService> _instance = new(() => new ImageCacheService());
    public static ImageCacheService Instance => _instance.Value;

    private readonly ConcurrentDictionary<string, BitmapSource> _memoryCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<BitmapSource?>> _inFlightTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _negativeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Color> _paletteCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _memoryCacheOrder = new();

    private const int MaxMemoryCacheEntries = 120;
    private const long MaxDiskCacheSizeBytes = 60 * 1024 * 1024;    // 60 MB cap
    private const long TargetDiskCacheSizeBytes = 40 * 1024 * 1024; // 40 MB target after pruning
    private const int NegativeCacheTtlSeconds = 3600;               // 1 hour tombstone

    private readonly string _diskCacheFolder;
    private readonly string _negativeCachePath;
    private readonly string _paletteCachePath;
    private readonly HttpClient _httpClient;
    private readonly object _diskMaintenanceLock = new();
    private int _diskWriteCounter;
    private int _negativeSaveScheduled;
    private int _paletteSaveScheduled;

    private static readonly Lazy<string?> _cachedSteamPath = new(() =>
    {
        try
        {
            return ShortcutHelper.GetSteamPath();
        }
        catch
        {
            return null;
        }
    });

    private static readonly Regex SteamAppIdRegex = new(@"apps[\\/](?<appid>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private ImageCacheService()
    {
        _diskCacheFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BlueStar", "cache", "images");
        _negativeCachePath = Path.Combine(_diskCacheFolder, "missing.json");
        _paletteCachePath = Path.Combine(_diskCacheFolder, "palette.json");

        try
        {
            Directory.CreateDirectory(_diskCacheFolder);
        }
        catch { }

        LoadPersistedMetadata();

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            MaxConnectionsPerServer = 12,
            AutomaticDecompression = System.Net.DecompressionMethods.All
        };

        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36 BlueStar/1.1");

        TryScheduleDiskPruning(force: true);
    }

    private void SetMemoryCache(string key, BitmapSource bmp)
    {
        if (_memoryCache.TryAdd(key, bmp))
        {
            _memoryCacheOrder.Enqueue(key);
        }
        else
        {
            _memoryCache[key] = bmp;
        }

        while (_memoryCache.Count > MaxMemoryCacheEntries && _memoryCacheOrder.TryDequeue(out var oldKey))
        {
            if (_memoryCache.Count <= MaxMemoryCacheEntries) break;
            _memoryCache.TryRemove(oldKey, out _);
        }
    }

    private bool IsNegativeCached(string key)
    {
        if (_negativeCache.TryGetValue(key, out var expiryTime))
        {
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() < expiryTime)
            {
                return true;
            }
            _negativeCache.TryRemove(key, out _);
        }
        return false;
    }

    private const int MaxNegativeCacheSize = 512;

    private void MarkNegativeCache(string key)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (_negativeCache.Count >= MaxNegativeCacheSize)
        {
            foreach (var kv in _negativeCache)
            {
                if (now >= kv.Value)
                    _negativeCache.TryRemove(kv.Key, out _);
            }
            if (_negativeCache.Count >= MaxNegativeCacheSize)
            {
                foreach (var kv in _negativeCache)
                {
                    _negativeCache.TryRemove(kv.Key, out _);
                    if (_negativeCache.Count < MaxNegativeCacheSize / 2) break;
                }
            }
        }
        _negativeCache[key] = now + NegativeCacheTtlSeconds;
        ScheduleNegativeCacheSave();
    }

    /// <summary>
    /// Returns a cached dark adaptive accent tint extracted from the game's artwork, or null if not yet computed.
    /// </summary>
    public Color? GetDominantDarkColor(string? url, uint appId = 0)
    {
        if (string.IsNullOrWhiteSpace(url) && appId == 0) return null;
        var key = BuildKey(url, appId);
        return _paletteCache.TryGetValue(key, out var color) ? color : null;
    }

    private void TryExtractAndStorePalette(string key, BitmapSource bitmap)
    {
        if (_paletteCache.ContainsKey(key)) return;
        try
        {
            var color = ExtractDominantDarkColor(bitmap);
            if (color.HasValue)
            {
                _paletteCache[key] = color.Value;
                SchedulePaletteSave();
            }
        }
        catch { }
    }

    internal static Color? ExtractDominantDarkColor(BitmapSource bitmap)
    {
        if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0) return null;
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        int w = converted.PixelWidth;
        int h = converted.PixelHeight;
        int stride = w * 4;
        var pixels = new byte[h * stride];
        converted.CopyPixels(pixels, stride, 0);

        long rSum = 0, gSum = 0, bSum = 0, count = 0;
        int stepY = Math.Max(1, h / 16);
        int stepX = Math.Max(1, w / 16);
        for (int y = 0; y < h; y += stepY)
        {
            for (int x = 0; x < w; x += stepX)
            {
                int idx = y * stride + x * 4;
                byte b = pixels[idx];
                byte g = pixels[idx + 1];
                byte r = pixels[idx + 2];
                byte a = pixels[idx + 3];
                if (a < 128) continue;
                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                // Favor saturated pixels slightly so hero tints carry character instead of muddy grey
                int weight = (max - min) > 28 ? 3 : 1;
                rSum += r * weight;
                gSum += g * weight;
                bSum += b * weight;
                count += weight;
            }
        }

        if (count == 0) return null;
        byte avgR = (byte)Math.Clamp(rSum / count, 0, 255);
        byte avgG = (byte)Math.Clamp(gSum / count, 0, 255);
        byte avgB = (byte)Math.Clamp(bSum / count, 0, 255);
        // Clamp to a dark tint suitable behind white/light hero typography (WCAG AA safe)
        return Color.FromRgb((byte)(avgR * 0.28 + 10), (byte)(avgG * 0.28 + 10), (byte)(avgB * 0.28 + 14));
    }

    private void LoadPersistedMetadata()
    {
        try
        {
            if (File.Exists(_negativeCachePath))
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(_negativeCachePath));
                if (dict != null)
                {
                    foreach (var kv in dict)
                    {
                        if (kv.Value > now) _negativeCache[kv.Key] = kv.Value;
                    }
                }
            }
        }
        catch { }

        try
        {
            if (File.Exists(_paletteCachePath))
            {
                var dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_paletteCachePath));
                if (dict != null)
                {
                    foreach (var kv in dict)
                    {
                        if (ColorConverter.ConvertFromString(kv.Value) is Color c)
                            _paletteCache[kv.Key] = c;
                    }
                }
            }
        }
        catch { }
    }

    private void ScheduleNegativeCacheSave()
    {
        if (Interlocked.CompareExchange(ref _negativeSaveScheduled, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(750).ConfigureAwait(false);
            try
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var active = _negativeCache.Where(kv => kv.Value > now).ToDictionary(kv => kv.Key, kv => kv.Value);
                var tmp = _negativeCachePath + ".tmp";
                await File.WriteAllTextAsync(tmp, System.Text.Json.JsonSerializer.Serialize(active)).ConfigureAwait(false);
                File.Move(tmp, _negativeCachePath, overwrite: true);
            }
            catch { }
            finally { Interlocked.Exchange(ref _negativeSaveScheduled, 0); }
        });
    }

    private void SchedulePaletteSave()
    {
        if (Interlocked.CompareExchange(ref _paletteSaveScheduled, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(1000).ConfigureAwait(false);
            try
            {
                var map = _paletteCache.Take(500).ToDictionary(kv => kv.Key, kv => $"#{kv.Value.R:X2}{kv.Value.G:X2}{kv.Value.B:X2}");
                var tmp = _paletteCachePath + ".tmp";
                await File.WriteAllTextAsync(tmp, System.Text.Json.JsonSerializer.Serialize(map)).ConfigureAwait(false);
                File.Move(tmp, _paletteCachePath, overwrite: true);
            }
            catch { }
            finally { Interlocked.Exchange(ref _paletteSaveScheduled, 0); }
        });
    }

    /// <summary>
    /// Synchronously retrieves a cached image from L1 Memory or L2 Disk cache if available.
    /// Supports direct local disk files and returns non-blocking BitmapImage for converters.
    /// </summary>
    public ImageSource? GetOrLoadImage(string? url, uint appId = 0)
    {
        if (string.IsNullOrWhiteSpace(url) && appId == 0) return null;

        var key = BuildKey(url, appId);

        // 1. L1 Memory Cache (Instant, 0ms)
        if (_memoryCache.TryGetValue(key, out var memBitmap))
        {
            return memBitmap;
        }

        // 2. Local File Check (Crucial for installed instance custom banners, icons, and local files)
        var primaryUrl = !string.IsNullOrWhiteSpace(url)
            ? url
            : $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg";

        var localCandidate = primaryUrl.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(primaryUrl, UriKind.Absolute, out var parsedFileUri)
            ? parsedFileUri.LocalPath
            : primaryUrl;

        if (File.Exists(localCandidate))
        {
            try
            {
                var fileBytes = File.ReadAllBytes(localCandidate);
                if (fileBytes.Length > 0)
                {
                    var localBitmap = CreateFrozenBitmap(fileBytes, 300);
                    if (localBitmap != null)
                    {
                        SetMemoryCache(key, localBitmap);
                        return localBitmap;
                    }
                }
            }
            catch { }
        }

        // 3. L2 Persistent Disk Cache
        var diskPath = GetDiskCachePath(key);
        if (File.Exists(diskPath))
        {
            try
            {
                var fileBytes = File.ReadAllBytes(diskPath);
                if (fileBytes.Length > 200)
                {
                    var diskBitmap = CreateFrozenBitmap(fileBytes, 300);
                    if (diskBitmap != null)
                    {
                        SetMemoryCache(key, diskBitmap);
                        return diskBitmap;
                    }
                }
            }
            catch { }
        }

        // 4. Local Steam librarycache check
        var targetAppId = appId;
        if (targetAppId == 0 && !string.IsNullOrWhiteSpace(url))
        {
            var match = SteamAppIdRegex.Match(url);
            if (match.Success && uint.TryParse(match.Groups["appid"].Value, out var parsedId))
            {
                targetAppId = parsedId;
            }
        }

        if (targetAppId > 0)
        {
            var localSteamBitmap = TryLoadFromLocalSteamCache(targetAppId, key, diskPath, IsPosterUrl(url));
            if (localSteamBitmap != null)
            {
                return localSteamBitmap;
            }
        }

        // 5. Negative Cache Check (Tombstone - applies ONLY to network fetches)
        if (IsNegativeCached(key))
        {
            return null;
        }

        // 6. Asynchronous background fetch without re-encoding downloaded images to JPEG on UI thread
        if (Uri.TryCreate(primaryUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            _ = LoadImageAsync(url, appId, key);
            return null;
        }

        // Also trigger background resilient fallback fetch
        _ = LoadImageAsync(url, appId);
        return null;
    }

    /// <summary>
    /// The in-memory bitmap for a URL, or null. Never touches the disk or the network.
    /// </summary>
    public BitmapSource? GetFromMemory(string? url, uint appId = 0)
    {
        if (string.IsNullOrWhiteSpace(url) && appId == 0) return null;
        return _memoryCache.TryGetValue(BuildKey(url, appId), out var bmp) ? bmp : null;
    }

    /// <summary>
    /// Starts loading images in the background (disk cache or network) so they are in memory by the time
    /// their cards are realized. Already cached or in-flight images cost nothing.
    /// </summary>
    public void Prefetch(IEnumerable<string?> urls)
    {
        foreach (var url in urls)
        {
            if (string.IsNullOrWhiteSpace(url) || GetFromMemory(url) != null) continue;
            _ = LoadImageAsync(url);
        }
    }

    /// <summary>
    /// Synchronously retrieves a cached image from L1 Memory or L2 Disk cache without making network requests.
    /// </summary>
    public ImageSource? GetFromMemoryOrDisk(string? url, uint appId = 0)
    {
        if (string.IsNullOrWhiteSpace(url) && appId == 0) return null;

        var key = BuildKey(url, appId);

        // 1. L1 Memory (Instant, 0ms)
        if (_memoryCache.TryGetValue(key, out var memBitmap))
        {
            return memBitmap;
        }

        // 2. Local File Check
        var primaryUrl = !string.IsNullOrWhiteSpace(url) ? url : string.Empty;
        var localCandidate = primaryUrl.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(primaryUrl, UriKind.Absolute, out var parsedFileUri)
            ? parsedFileUri.LocalPath
            : primaryUrl;

        if (File.Exists(localCandidate))
        {
            try
            {
                var fileBytes = File.ReadAllBytes(localCandidate);
                if (fileBytes.Length > 0)
                {
                    var localBitmap = CreateFrozenBitmap(fileBytes, 300);
                    if (localBitmap != null)
                    {
                        SetMemoryCache(key, localBitmap);
                        return localBitmap;
                    }
                }
            }
            catch { }
        }

        // 3. L2 Persistent Disk Cache
        var diskPath = GetDiskCachePath(key);
        if (File.Exists(diskPath))
        {
            try
            {
                var fileBytes = File.ReadAllBytes(diskPath);
                if (fileBytes.Length > 200)
                {
                    var diskBitmap = CreateFrozenBitmap(fileBytes, 300);
                    if (diskBitmap != null)
                    {
                        SetMemoryCache(key, diskBitmap);
                        return diskBitmap;
                    }
                }
            }
            catch { }
        }

        return null;
    }

    /// <summary>
    /// Asynchronously loads an image from network with fallback endpoints and caches to L1/L2.
    /// Supports cooperative cancellation.
    /// </summary>
    public async Task<BitmapSource?> LoadImageAsync(string? url, uint appId = 0, string? explicitKey = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url) && appId == 0) return null;

        var key = explicitKey ?? BuildKey(url, appId);

        if (_memoryCache.TryGetValue(key, out var cached))
            return cached;

        if (IsNegativeCached(key) || cancellationToken.IsCancellationRequested)
            return null;

        try
        {
            var task = _inFlightTasks.GetOrAdd(key, k => Task.Run(() => LoadImageCoreAsync(k, url, appId)));
            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<BitmapSource?> LoadImageCoreAsync(string key, string? url, uint appId)
    {
        try
        {
            if (IsNegativeCached(key)) return null;

            var diskPath = GetDiskCachePath(key);

            // 1. Check L2 Disk Cache
            if (File.Exists(diskPath))
            {
                try
                {
                    var bytes = await File.ReadAllBytesAsync(diskPath).ConfigureAwait(false);
                    if (bytes.Length > 200)
                    {
                        var bmp = CreateFrozenBitmap(bytes, 300);
                        if (bmp != null)
                        {
                            SetMemoryCache(key, bmp);
                            return bmp;
                        }
                    }
                }
                catch { }
            }

            // 2. Check Local File Path (e.g. file:/// or C:\)
            var primaryUrl = !string.IsNullOrWhiteSpace(url) ? url : string.Empty;
            var localCandidate = primaryUrl.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(primaryUrl, UriKind.Absolute, out var parsedFileUri)
                ? parsedFileUri.LocalPath
                : primaryUrl;

            if (File.Exists(localCandidate))
            {
                try
                {
                    var bytes = await File.ReadAllBytesAsync(localCandidate).ConfigureAwait(false);
                    if (bytes.Length > 0)
                    {
                        var bmp = CreateFrozenBitmap(bytes, 300);
                        if (bmp != null)
                        {
                            SetMemoryCache(key, bmp);
                            return bmp;
                        }
                    }
                }
                catch { }
            }

            // 3. Check Local Steam librarycache if target AppId is present
            var targetAppId = appId;
            if (targetAppId == 0 && !string.IsNullOrWhiteSpace(url))
            {
                var match = SteamAppIdRegex.Match(url);
                if (match.Success && uint.TryParse(match.Groups["appid"].Value, out var parsedId))
                {
                    targetAppId = parsedId;
                }
            }

            if (targetAppId > 0)
            {
                var localSteamBitmap = TryLoadFromLocalSteamCache(targetAppId, key, diskPath, IsPosterUrl(url));
                if (localSteamBitmap != null)
                {
                    return localSteamBitmap;
                }
            }

            // 4. Build Candidate URLs
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(url) && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add(url);

                if (url.Contains("capsule_sm_120.jpg", StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add(url.Replace("capsule_sm_120.jpg", "capsule_231x87.jpg", StringComparison.OrdinalIgnoreCase));
                }
            }

            if (targetAppId > 0)
            {
                candidates.Add($"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{targetAppId}/header.jpg");
                candidates.Add($"https://cdn.cloudflare.steamstatic.com/steam/apps/{targetAppId}/header.jpg");
                candidates.Add($"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{targetAppId}/capsule_616x353.jpg");
                candidates.Add($"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{targetAppId}/capsule_231x87.jpg");
                candidates.Add($"https://cdn.cloudflare.steamstatic.com/steam/apps/{targetAppId}/capsule_231x87.jpg");
            }

            var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate) || !seenUrls.Add(candidate))
                    continue;

                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3.5));
                    using var response = await _httpClient.GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        continue;
                    }

                    var imageBytes = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                    if (imageBytes.Length < 300)
                        continue;

                    var bitmap = CreateFrozenBitmap(imageBytes, 300);
                    if (bitmap != null)
                    {
                        // Save to L2 disk cache asynchronously
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await File.WriteAllBytesAsync(diskPath, imageBytes).ConfigureAwait(false);
                                TryScheduleDiskPruning();
                            }
                            catch { }
                        });

                        SetMemoryCache(key, bitmap);
                        TryExtractAndStorePalette(key, bitmap);
                        return bitmap;
                    }
                }
                catch { }
            }

            // 5. Fallback for newer Steam games with hashed asset directories (e.g. 4576490, 3259780)
            if (targetAppId > 0)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3.5));
                    var searchApiUrl = $"https://store.steampowered.com/api/storesearch/?term={targetAppId}&l=english&cc=US";
                    using var apiResp = await _httpClient.GetAsync(searchApiUrl, cts.Token).ConfigureAwait(false);
                    if (apiResp.IsSuccessStatusCode)
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(await apiResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                        if (doc.RootElement.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
                        {
                            var first = items[0];
                            string? fallbackUrl = null;
                            if (first.TryGetProperty("tiny_image", out var ti)) fallbackUrl = ti.GetString();

                            if (!string.IsNullOrWhiteSpace(fallbackUrl))
                            {
                                using var imgResp = await _httpClient.GetAsync(fallbackUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                                if (imgResp.IsSuccessStatusCode)
                                {
                                    var imageBytes = await imgResp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                                    if (imageBytes.Length >= 300)
                                    {
                                        var bitmap = CreateFrozenBitmap(imageBytes, 300);
                                        if (bitmap != null)
                                        {
                                            _ = Task.Run(async () =>
                                            {
                                                try
                                                {
                                                    await File.WriteAllBytesAsync(diskPath, imageBytes).ConfigureAwait(false);
                                                    TryScheduleDiskPruning();
                                                }
                                                catch { }
                                            });

                                            SetMemoryCache(key, bitmap);
                                            return bitmap;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            // All candidates and fallbacks failed to yield an image
            MarkNegativeCache(key);
        }
        catch { }
        finally
        {
            _inFlightTasks.TryRemove(key, out _);
        }

        return null;
    }

    private BitmapSource? TryLoadFromLocalSteamCache(uint appId, string key, string diskPath, bool poster)
    {
        if (appId == 0) return null;

        var steamPath = _cachedSteamPath.Value;
        if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath)) return null;

        try
        {
            var libraryCache = Path.Combine(steamPath, "appcache", "librarycache");
            if (!Directory.Exists(libraryCache)) return null;

            var appIdStr = appId.ToString();

            string[] candidates = [
                .. poster ? new[] { Path.Combine(libraryCache, appIdStr, "library_600x900.jpg"), Path.Combine(libraryCache, $"{appIdStr}_library_600x900.jpg") } : [],
                Path.Combine(libraryCache, appIdStr, "header.jpg"),
                Path.Combine(libraryCache, $"{appIdStr}_header.jpg"),
                Path.Combine(libraryCache, appIdStr, "library_hero.jpg"),
                Path.Combine(libraryCache, appIdStr, "library_600x900.jpg"),
                Path.Combine(libraryCache, $"{appIdStr}_library_600x900.jpg"),
                Path.Combine(libraryCache, appIdStr, "capsule_231x87.jpg"),
                Path.Combine(libraryCache, $"{appIdStr}_capsule_231x87.jpg")
            ];

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    var bytes = File.ReadAllBytes(candidate);
                    if (bytes.Length > 200)
                    {
                        var bmp = CreateFrozenBitmap(bytes, 300);
                        if (bmp != null)
                        {
                            SetMemoryCache(key, bmp);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await File.WriteAllBytesAsync(diskPath, bytes).ConfigureAwait(false);
                                    TryScheduleDiskPruning();
                                }
                                catch { }
                            });
                            return bmp;
                        }
                    }
                }
            }
        }
        catch { }

        return null;
    }

    private void TryScheduleDiskPruning(bool force = false)
    {
        if (!force && Interlocked.Increment(ref _diskWriteCounter) % 25 != 0) return;

        Task.Run(() =>
        {
            if (!Monitor.TryEnter(_diskMaintenanceLock)) return;

            try
            {
                if (!Directory.Exists(_diskCacheFolder)) return;

                var dirInfo = new DirectoryInfo(_diskCacheFolder);
                var files = dirInfo.GetFiles("*.bin");
                long totalSize = files.Sum(f => f.Length);

                if (totalSize <= MaxDiskCacheSizeBytes) return;

                // Sort by last access time ascending (oldest accessed first)
                var sorted = files.OrderBy(f => f.LastAccessTimeUtc).ToList();
                foreach (var f in sorted)
                {
                    if (totalSize <= TargetDiskCacheSizeBytes) break;
                    try
                    {
                        var len = f.Length;
                        f.Delete();
                        totalSize -= len;
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                Monitor.Exit(_diskMaintenanceLock);
            }
        });
    }

    private const int HeroDecodeWidth = 1920;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource> _heroCache = new();
    private const int MaxHeroImages = 4;

    /// <summary>
    /// Full-width banner art. The shared cache decodes (and re-encodes to disk) at 300px, which
    /// looks blurry when stretched across a hero; this path decodes at <see cref="HeroDecodeWidth"/>.
    /// Call on the UI thread (BitmapImage download is async and updates the bound brush itself).
    /// </summary>
    public ImageSource? GetOrLoadHeroImage(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (_heroCache.TryGetValue(url, out var cached)) return cached;

        try
        {
            var path = url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(url, UriKind.Absolute, out var fileUri)
                ? fileUri.LocalPath : url;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = HeroDecodeWidth;
            if (File.Exists(path))
                bmp.UriSource = new Uri(path, UriKind.Absolute);
            else if (Uri.TryCreate(url, UriKind.Absolute, out var remote) && (remote.Scheme == Uri.UriSchemeHttp || remote.Scheme == Uri.UriSchemeHttps))
                bmp.UriSource = remote;
            else
                return null;
            bmp.EndInit();
            if (!bmp.IsDownloading && bmp.CanFreeze) bmp.Freeze();
            // shortcut: wholesale clear at the cap instead of LRU; ~5 MB per 1920 px hero, only a few are on screen at once.
            if (_heroCache.Count >= MaxHeroImages) _heroCache.Clear();
            _heroCache[url] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? CreateFrozenBitmap(byte[] bytes, int decodePixelWidth = 300)
    {
        if (bytes == null || bytes.Length < 100) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodePixelWidth > 0)
            {
                bitmap.DecodePixelWidth = decodePixelWidth;
            }
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            if (bitmap.CanFreeze) bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static string BuildKey(string? url, uint appId)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            var trimmed = url.Trim();

            if (IsCanonicalArtworkUrl(trimmed))
            {
                var match = SteamAppIdRegex.Match(trimmed);
                // The vertical poster is its own entry: sharing the app's key would hand it the landscape header.
                var kind = IsPosterUrl(trimmed) ? "_poster" : "";
                if (match.Success) return $"steam_app_{match.Groups["appid"].Value}{kind}";
                if (appId > 0) return $"steam_app_{appId}{kind}";
            }

            return trimmed;
        }

        if (appId > 0) return $"steam_app_{appId}";
        return "empty_image";
    }

    /// <summary>
    /// Evicts an image entry from memory, negative cache, and disk cache.
    /// </summary>
    public void Invalidate(string? url, uint appId = 0)
    {
        var keysToInvalidate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(url))
        {
            keysToInvalidate.Add(BuildKey(url, appId));
            keysToInvalidate.Add(url.Trim());
            keysToInvalidate.Add(url.Trim().Replace('/', '\\'));
            keysToInvalidate.Add(url.Trim().Replace('\\', '/'));
        }

        if (appId > 0)
        {
            keysToInvalidate.Add($"steam_app_{appId}");
        }

        foreach (var key in keysToInvalidate)
        {
            _memoryCache.TryRemove(key, out _);
            _inFlightTasks.TryRemove(key, out _);
            _negativeCache.TryRemove(key, out _);

            try
            {
                var diskPath = GetDiskCachePath(key);
                if (File.Exists(diskPath))
                {
                    File.Delete(diskPath);
                }
            }
            catch { }
        }
    }

    private static bool IsPosterUrl(string? url) => url?.Contains("library_600x900", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsCanonicalArtworkUrl(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileName = url;
        var query = fileName.IndexOf('?');
        if (query >= 0) fileName = fileName[..query];

        var lastSlash = Math.Max(fileName.LastIndexOf('/'), fileName.LastIndexOf('\\'));
        if (lastSlash >= 0 && lastSlash < fileName.Length - 1) fileName = fileName[(lastSlash + 1)..];

        return fileName.StartsWith("header", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("capsule", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("library_", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("logo", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("page_bg", StringComparison.OrdinalIgnoreCase);
    }

    private string GetDiskCachePath(string key)
    {
        return Path.Combine(_diskCacheFolder, $"{GetHashForDisk(key)}.bin");
    }

    private static string GetHashForDisk(string key)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    /// <summary>
    /// Clears cached images from memory and disk, preserving only the canonical banners and artwork
    /// of the specified installed game instances.
    /// </summary>
    public void ClearCacheExceptInstalled(IEnumerable<GameInstance> installedInstances)
    {
        var preservedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var inst in installedInstances)
        {
            if (inst == null) continue;

            if (inst.AppId > 0)
            {
                var key = $"steam_app_{inst.AppId}";
                preservedHashes.Add(GetHashForDisk(key));
            }

            if (!string.IsNullOrWhiteSpace(inst.HeaderImageUrl))
            {
                var key = BuildKey(inst.HeaderImageUrl, inst.AppId);
                preservedHashes.Add(GetHashForDisk(key));
            }

            if (inst.Metadata != null)
            {
                if (!string.IsNullOrWhiteSpace(inst.Metadata.HeaderImageUrl))
                {
                    preservedHashes.Add(GetHashForDisk(BuildKey(inst.Metadata.HeaderImageUrl, inst.AppId)));
                }
                if (!string.IsNullOrWhiteSpace(inst.Metadata.CapsuleImageUrl))
                {
                    preservedHashes.Add(GetHashForDisk(BuildKey(inst.Metadata.CapsuleImageUrl, inst.AppId)));
                }
            }
        }

        // Clear L1 memory cache keys not preserved
        var memoryKeysToRemove = _memoryCache.Keys
            .Where(k => !preservedHashes.Contains(GetHashForDisk(k)))
            .ToList();

        foreach (var k in memoryKeysToRemove)
        {
            _memoryCache.TryRemove(k, out _);
        }

        // Clear negative cache
        _negativeCache.Clear();

        // Delete disk cache files not preserved
        if (Directory.Exists(_diskCacheFolder))
        {
            try
            {
                var files = Directory.GetFiles(_diskCacheFolder, "*.bin");
                foreach (var file in files)
                {
                    var fileHash = Path.GetFileNameWithoutExtension(file);
                    if (!preservedHashes.Contains(fileHash))
                    {
                        try
                        {
                            File.Delete(file);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }
    }
}
