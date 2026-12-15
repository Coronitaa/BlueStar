using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Downloader;

/// <summary>
/// Direct HTTPS archive downloader for hybrid admin-hosted builds.
/// Independent from Steam/DepotDownloader: uses HTTP Range multi-segment downloads (up to 4 connections)
/// with .part resume state, streaming SHA-256 verification, bandwidth limiting, and Zip-Slip safe extraction.
/// </summary>
public sealed class DirectHttpDownloadProvider : IDownloadProvider
{
    public const int DefaultMaxConnections = 4;
    private const long MinMultiSegmentSizeBytes = 8 * 1024 * 1024;
    private const int CopyBufferSize = 80 * 1024;

    private readonly HttpClient _http;
    private readonly DownloadBandwidthLimiter? _limiter;
    private readonly ILogger<DirectHttpDownloadProvider> _logger;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeDownloads = new();

    private sealed class PartMetadata
    {
        public string Url { get; set; } = string.Empty;
        public long TotalBytes { get; set; }
        public long[] SegmentOffsets { get; set; } = [];
    }

    public DirectHttpDownloadProvider(
        HttpClient http,
        ILogger<DirectHttpDownloadProvider> logger,
        DownloadBandwidthLimiter? limiter = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _limiter = limiter;
    }

    public async Task DownloadAsync(GameInstance instance, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (string.IsNullOrWhiteSpace(instance.DirectSourceUrl))
            throw new InvalidOperationException("DirectHttpDownloadProvider requires DirectSourceUrl.");
        if (string.IsNullOrWhiteSpace(instance.InstallPath))
            throw new InvalidOperationException("Instance InstallPath cannot be empty.");

        if (!Uri.TryCreate(instance.DirectSourceUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback))
        {
            throw new InvalidOperationException($"Unsupported direct source URI scheme: '{instance.DirectSourceUrl}'.");
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeDownloads[instance.Id] = linkedCts;
        var token = linkedCts.Token;

        Directory.CreateDirectory(instance.InstallPath);
        var stagingDir = Path.Combine(instance.InstallPath, ".bluestar_dl");
        Directory.CreateDirectory(stagingDir);

        var fileName = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(fileName)) fileName = $"game_{instance.AppId}.zip";
        var partPath = Path.Combine(stagingDir, fileName + ".part");
        var metaPath = partPath + ".meta";

        try
        {
            var probe = await ProbeRemoteAsync(uri, token).ConfigureAwait(false);
            long totalBytes = probe.TotalBytes > 0 ? probe.TotalBytes : (instance.DirectSourceSizeBytes ?? 0);

            if (probe.SupportsRange && totalBytes >= MinMultiSegmentSizeBytes)
            {
                await DownloadSegmentedAsync(uri, totalBytes, partPath, metaPath, progress, token).ConfigureAwait(false);
            }
            else
            {
                await DownloadSingleStreamAsync(uri, totalBytes, probe.SupportsRange, partPath, progress, token).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(instance.DirectSourceSha256))
            {
                await VerifySha256Async(partPath, instance.DirectSourceSha256!, totalBytes, progress, token).ConfigureAwait(false);
            }

            await ExtractAndCleanAsync(partPath, metaPath, stagingDir, instance.InstallPath, fileName, totalBytes, progress, token).ConfigureAwait(false);
        }
        finally
        {
            _activeDownloads.TryRemove(instance.Id, out _);
        }
    }

    public Task<bool> ValidateAsync(GameInstance instance, CancellationToken ct)
    {
        if (instance == null || string.IsNullOrWhiteSpace(instance.InstallPath) || !Directory.Exists(instance.InstallPath))
            return Task.FromResult(false);

        if (!string.IsNullOrWhiteSpace(instance.ExecutablePath))
        {
            var exe = Path.IsPathRooted(instance.ExecutablePath)
                ? instance.ExecutablePath
                : Path.Combine(instance.InstallPath, instance.ExecutablePath);
            if (!File.Exists(exe)) return Task.FromResult(false);
        }

        return Task.FromResult(Directory.EnumerateFileSystemEntries(instance.InstallPath).Any());
    }

    public Task CancelAsync(Guid instanceId)
    {
        if (_activeDownloads.TryGetValue(instanceId, out var cts))
        {
            try { cts.Cancel(); } catch { }
        }
        return Task.CompletedTask;
    }

    private async Task<(long TotalBytes, bool SupportsRange)> ProbeRemoteAsync(Uri uri, CancellationToken ct)
    {
        try
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, uri);
            using var resp = await _http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                long len = resp.Content.Headers.ContentLength ?? 0;
                bool ranges = resp.Headers.AcceptRanges.Contains("bytes", StringComparer.OrdinalIgnoreCase);
                return (len, ranges);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "HEAD probe failed for {Url}, trying Range 0-0 fallback", uri);
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.PartialContent && resp.Content.Headers.ContentRange?.Length is { } fullLen)
            {
                return (fullLen, true);
            }
            if (resp.IsSuccessStatusCode)
            {
                return (resp.Content.Headers.ContentLength ?? 0, false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Range probe failed for {Url}", uri);
        }

        return (0, false);
    }

    private async Task DownloadSingleStreamAsync(
        Uri uri,
        long knownTotalBytes,
        bool serverSupportsRange,
        string partPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        long existingLen = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (knownTotalBytes > 0 && existingLen >= knownTotalBytes)
        {
            progress?.Report(new DownloadProgress
            {
                TotalBytes = knownTotalBytes,
                DownloadedBytes = knownTotalBytes,
                Percentage = 90.0,
                Phase = "Downloading",
                CurrentFile = Path.GetFileNameWithoutExtension(partPath)
            });
            return;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        bool resuming = serverSupportsRange && existingLen > 0;
        if (resuming)
        {
            req.Headers.Range = new RangeHeaderValue(existingLen, null);
        }

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        bool gotPartial = resp.StatusCode == HttpStatusCode.PartialContent;
        long total = gotPartial
            ? (resp.Content.Headers.ContentRange?.Length ?? (existingLen + (resp.Content.Headers.ContentLength ?? 0)))
            : (resp.Content.Headers.ContentLength ?? knownTotalBytes);

        long downloaded = gotPartial ? existingLen : 0;
        var mode = gotPartial ? FileMode.OpenOrCreate : FileMode.Create;

        await using var net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var fs = new FileStream(partPath, mode, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true);
        if (gotPartial) fs.Seek(existingLen, SeekOrigin.Begin);

        var buffer = new byte[CopyBufferSize];
        var sw = Stopwatch.StartNew();
        long bytesThisWindow = 0;

        while (true)
        {
            int read = await net.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0) break;

            if (_limiter != null) await _limiter.ThrottleAsync(read, ct).ConfigureAwait(false);

            await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            downloaded += read;
            bytesThisWindow += read;

            if (sw.ElapsedMilliseconds >= 150)
            {
                double speed = bytesThisWindow / Math.Max(0.05, sw.Elapsed.TotalSeconds);
                double pct = total > 0 ? Math.Min(85.0, (double)downloaded / total * 85.0) : 0;
                TimeSpan? eta = total > downloaded && speed > 1024
                    ? TimeSpan.FromSeconds((total - downloaded) / speed)
                    : null;

                progress?.Report(new DownloadProgress
                {
                    TotalBytes = total,
                    DownloadedBytes = downloaded,
                    Percentage = pct,
                    Speed = speed,
                    WriteBytesPerSec = speed,
                    ActiveConnections = 1,
                    EstimatedTimeRemaining = eta,
                    Phase = "Downloading",
                    CurrentFile = Path.GetFileNameWithoutExtension(partPath)
                });

                bytesThisWindow = 0;
                sw.Restart();
            }
        }
    }

    private async Task DownloadSegmentedAsync(
        Uri uri,
        long totalBytes,
        string partPath,
        string metaPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        int segmentCount = DefaultMaxConnections;
        long segmentSize = totalBytes / segmentCount;
        var offsets = new long[segmentCount];
        var ends = new long[segmentCount];

        for (int i = 0; i < segmentCount; i++)
        {
            offsets[i] = i * segmentSize;
            ends[i] = i == segmentCount - 1 ? totalBytes - 1 : ((i + 1) * segmentSize) - 1;
        }

        if (File.Exists(partPath) && File.Exists(metaPath))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<PartMetadata>(await File.ReadAllTextAsync(metaPath, ct).ConfigureAwait(false));
                if (saved != null && saved.TotalBytes == totalBytes && saved.SegmentOffsets.Length == segmentCount
                    && string.Equals(saved.Url, uri.AbsoluteUri, StringComparison.Ordinal))
                {
                    for (int i = 0; i < segmentCount; i++)
                    {
                        if (saved.SegmentOffsets[i] >= i * segmentSize && saved.SegmentOffsets[i] <= ends[i] + 1)
                            offsets[i] = saved.SegmentOffsets[i];
                    }
                }
            }
            catch { }
        }

        await using (var prealloc = new FileStream(partPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
        {
            if (prealloc.Length != totalBytes) prealloc.SetLength(totalBytes);
        }

        long totalDownloaded = 0;
        for (int i = 0; i < segmentCount; i++)
        {
            totalDownloaded += Math.Max(0, offsets[i] - (i * segmentSize));
        }

        var metaLock = new object();
        var sw = Stopwatch.StartNew();
        long recentBytes = 0;
        int activeConns = 0;

        void PersistMeta()
        {
            lock (metaLock)
            {
                var meta = new PartMetadata { Url = uri.AbsoluteUri, TotalBytes = totalBytes, SegmentOffsets = [.. offsets] };
                File.WriteAllText(metaPath, JsonSerializer.Serialize(meta));
            }
        }

        var tasks = Enumerable.Range(0, segmentCount).Select(async segIdx =>
        {
            long pos = offsets[segIdx];
            long end = ends[segIdx];
            if (pos > end) return;

            Interlocked.Increment(ref activeConns);
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.Range = new RangeHeaderValue(pos, end);
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.PartialContent)
                    throw new IOException($"Server returned {resp.StatusCode} for range {pos}-{end}.");

                await using var net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fs = new FileStream(partPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, CopyBufferSize, useAsync: true);
                fs.Seek(pos, SeekOrigin.Begin);

                var buf = new byte[CopyBufferSize];
                long lastPersistBytes = pos;

                while (pos <= end)
                {
                    int toRead = (int)Math.Min(buf.Length, (end - pos) + 1);
                    int read = await net.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read == 0) break;

                    if (_limiter != null) await _limiter.ThrottleAsync(read, ct).ConfigureAwait(false);

                    await fs.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    pos += read;
                    offsets[segIdx] = pos;

                    long dl = Interlocked.Add(ref totalDownloaded, read);
                    long win = Interlocked.Add(ref recentBytes, read);

                    if (pos - lastPersistBytes >= 1024 * 1024)
                    {
                        lastPersistBytes = pos;
                        PersistMeta();
                    }

                    if (sw.ElapsedMilliseconds >= 150)
                    {
                        double elapsed = Math.Max(0.05, sw.Elapsed.TotalSeconds);
                        Interlocked.Exchange(ref recentBytes, 0);
                        sw.Restart();

                        double speed = win / elapsed;
                        TimeSpan? eta = totalBytes > dl && speed > 1024
                            ? TimeSpan.FromSeconds((totalBytes - dl) / speed)
                            : null;

                        progress?.Report(new DownloadProgress
                        {
                            TotalBytes = totalBytes,
                            DownloadedBytes = dl,
                            Percentage = Math.Min(85.0, (double)dl / totalBytes * 85.0),
                            Speed = speed,
                            WriteBytesPerSec = speed,
                            ActiveConnections = Volatile.Read(ref activeConns),
                            EstimatedTimeRemaining = eta,
                            Phase = "Downloading",
                            CurrentFile = Path.GetFileNameWithoutExtension(partPath)
                        });
                    }
                }
                PersistMeta();
            }
            finally
            {
                Interlocked.Decrement(ref activeConns);
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task VerifySha256Async(
        string filePath,
        string expectedHex,
        long totalBytes,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        progress?.Report(new DownloadProgress
        {
            TotalBytes = totalBytes,
            DownloadedBytes = totalBytes,
            Percentage = 88.0,
            Phase = "Verifying",
            CurrentFile = "Verifying SHA-256 checksum..."
        });

        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true);
        var hashBytes = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        var actualHex = Convert.ToHexString(hashBytes).ToLowerInvariant();
        if (!string.Equals(actualHex, expectedHex.Trim().ToLowerInvariant(), StringComparison.Ordinal))
        {
            fs.Close();
            try { File.Delete(filePath); } catch { }
            throw new InvalidDataException($"SHA-256 verification failed: expected {expectedHex}, got {actualHex}.");
        }
    }

    private static async Task ExtractAndCleanAsync(
        string partPath,
        string metaPath,
        string stagingDir,
        string installPath,
        string fileName,
        long totalBytes,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        progress?.Report(new DownloadProgress
        {
            TotalBytes = totalBytes,
            DownloadedBytes = totalBytes,
            Percentage = 92.0,
            Phase = "Extracting",
            CurrentFile = "Extracting game archive..."
        });

        string rootFull = Path.GetFullPath(installPath);
        string rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await Task.Run(() =>
            {
                using var archive = ZipFile.OpenRead(partPath);
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        var dirTarget = Path.GetFullPath(Path.Combine(rootFull, entry.FullName));
                        if (!dirTarget.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) && !string.Equals(dirTarget, rootFull, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"Blocked unsafe archive directory entry: {entry.FullName}");
                        Directory.CreateDirectory(dirTarget);
                        continue;
                    }

                    var destPath = Path.GetFullPath(Path.Combine(rootFull, entry.FullName));
                    if (!destPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Blocked unsafe Zip-Slip entry path: {entry.FullName}");
                    }

                    var parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    entry.ExtractToFile(destPath, overwrite: true);
                }
            }, ct).ConfigureAwait(false);
        }
        else
        {
            var destFile = Path.GetFullPath(Path.Combine(rootFull, fileName));
            if (!destFile.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Blocked unsafe target file name: {fileName}");
            File.Move(partPath, destFile, overwrite: true);
        }

        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
        try { if (File.Exists(metaPath)) File.Delete(metaPath); } catch { }
        try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }

        progress?.Report(new DownloadProgress
        {
            TotalBytes = totalBytes,
            DownloadedBytes = totalBytes,
            Percentage = 100.0,
            Phase = "Installing",
            CurrentFile = "Direct archive ready"
        });
    }
}
