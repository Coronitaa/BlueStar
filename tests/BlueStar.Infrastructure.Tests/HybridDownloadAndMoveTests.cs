using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Admin;
using BlueStar.Infrastructure.Downloader;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public class HybridDownloadAndMoveTests : IDisposable
{
    private readonly string _dir;

    public HybridDownloadAndMoveTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "BlueStar_Hito3Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void AdminCatalogParser_ParsesDirectSourceOver4GiB_AndEnforcesHttpsSha256AndSafeExePath()
    {
        var sha = new string('a', 64);
        var json = $$"""
        {
          "schemaVersion": 1,
          "games": [
            {
              "appId": 12345,
              "name": "Test Hybrid Game",
              "presets": [
                {
                  "id": "direct-v1",
                  "name": "Direct Archive v1.0",
                  "sourceKind": "direct_archive",
                  "directSource": {
                    "url": "https://cdn.example.com/builds/game.zip",
                    "sha256": "{{sha}}",
                    "version": "1.0.5",
                    "sizeBytes": 12884901888,
                    "archiveFormat": "zip",
                    "executablePath": "Bin/Game.exe"
                  }
                }
              ]
            }
          ]
        }
        """;

        var result = AdminCatalogParser.Parse(json);

        result.Errors.Should().BeEmpty();
        result.Catalog.Games.Should().ContainSingle();
        var preset = result.Catalog.Games[0].Presets[0];
        preset.SourceKind.Should().Be(AdminSourceKind.DirectArchive);
        preset.DirectSource.Should().NotBeNull();
        preset.DirectSource!.SizeBytes.Should().Be(12884901888L);
        preset.DirectSource.ExecutableRelativePath.Should().Be("Bin/Game.exe");
        preset.DirectSource.Sha256.Should().Be(sha);
    }

    [Fact]
    public void AdminCatalogParser_RejectsTraversalExePath_AndHttpUrl()
    {
        var sha = new string('b', 64);
        var badJson = $$"""
        {
          "schemaVersion": 1,
          "games": [
            {
              "appId": 999,
              "name": "Bad Game",
              "presets": [
                {
                  "id": "bad",
                  "name": "Bad",
                  "sourceKind": "direct_archive",
                  "directSource": {
                    "url": "https://cdn.example.com/build.zip",
                    "sha256": "{{sha}}",
                    "executablePath": "../evil.exe"
                  }
                },
                {
                  "id": "badhttp",
                  "name": "Bad HTTP",
                  "sourceKind": "direct_archive",
                  "directSource": {
                    "url": "http://cdn.example.com/build.zip",
                    "sha256": "{{sha}}"
                  }
                }
              ]
            }
          ]
        }
        """;

        var result = AdminCatalogParser.Parse(badJson);
        result.Catalog.Games[0].Presets.Should().BeEmpty();
        result.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public async Task DirectHttpDownloadProvider_DownloadsVerifiesSha256_AndExtractsZip()
    {
        byte[] zipBytes = BuildZip(("hello.txt", "BlueStar hybrid OK"), ("sub/data.bin", "1234"));
        string shaHex = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();

        using var server = StartStaticServer(zipBytes, supportsRange: true);
        using var http = new HttpClient();
        var provider = new DirectHttpDownloadProvider(http, NullLogger<DirectHttpDownloadProvider>.Instance);

        var installDir = Path.Combine(_dir, "game_ok");
        var instance = new GameInstance
        {
            Name = "Hybrid Test",
            AppId = 480,
            InstallPath = installDir,
            SourceKind = AdminSourceKind.DirectArchive,
            DirectSourceUrl = server.Url + "game.zip",
            DirectSourceSha256 = shaHex,
            DirectSourceSizeBytes = zipBytes.Length
        };

        await provider.DownloadAsync(instance, progress: null, CancellationToken.None);

        File.ReadAllText(Path.Combine(installDir, "hello.txt")).Should().Be("BlueStar hybrid OK");
        File.ReadAllText(Path.Combine(installDir, "sub", "data.bin")).Should().Be("1234");
        Directory.Exists(Path.Combine(installDir, ".bluestar_dl")).Should().BeFalse();
    }

    [Fact]
    public async Task DirectHttpDownloadProvider_FailsOnSha256Mismatch_AndBlocksZipSlip()
    {
        byte[] validZip = BuildZip(("good.txt", "safe"));
        using var serverOk = StartStaticServer(validZip, supportsRange: false);
        using var http = new HttpClient();
        var provider = new DirectHttpDownloadProvider(http, NullLogger<DirectHttpDownloadProvider>.Instance);

        var badShaInstance = new GameInstance
        {
            Name = "Bad Hash",
            AppId = 1,
            InstallPath = Path.Combine(_dir, "bad_hash"),
            SourceKind = AdminSourceKind.DirectArchive,
            DirectSourceUrl = serverOk.Url + "game.zip",
            DirectSourceSha256 = new string('f', 64)
        };

        await Assert.ThrowsAsync<InvalidDataException>(() => provider.DownloadAsync(badShaInstance, null, CancellationToken.None));

        byte[] slipZip = BuildZip(("../escaped.txt", "pwned"));
        using var serverSlip = StartStaticServer(slipZip, supportsRange: false);
        var slipDir = Path.Combine(_dir, "slip_test");
        var slipInstance = new GameInstance
        {
            Name = "ZipSlip",
            AppId = 2,
            InstallPath = slipDir,
            SourceKind = AdminSourceKind.DirectArchive,
            DirectSourceUrl = serverSlip.Url + "evil.zip",
            DirectSourceSha256 = Convert.ToHexString(SHA256.HashData(slipZip)).ToLowerInvariant()
        };

        await Assert.ThrowsAsync<InvalidDataException>(() => provider.DownloadAsync(slipInstance, null, CancellationToken.None));
        File.Exists(Path.Combine(_dir, "escaped.txt")).Should().BeFalse();
    }

    [Fact]
    public void DownloadQueueManager_IsWithinScheduleWindow_HandlesSameDayAndOvernight()
    {
        var midday = new DateTimeOffset(2026, 6, 1, 14, 0, 0, TimeSpan.Zero);
        var lateNight = new DateTimeOffset(2026, 6, 1, 23, 30, 0, TimeSpan.Zero);
        var earlyMorning = new DateTimeOffset(2026, 6, 1, 4, 30, 0, TimeSpan.Zero);

        // Disabled always returns true
        DownloadQueueManager.IsWithinScheduleWindow(false, 60, 120, midday).Should().BeTrue();

        // Overnight window 23:00 (1380) .. 06:00 (360)
        DownloadQueueManager.IsWithinScheduleWindow(true, 23 * 60, 6 * 60, lateNight).Should().BeTrue();
        DownloadQueueManager.IsWithinScheduleWindow(true, 23 * 60, 6 * 60, earlyMorning).Should().BeTrue();
        DownloadQueueManager.IsWithinScheduleWindow(true, 23 * 60, 6 * 60, midday).Should().BeFalse();

        // Daytime window 12:00 (720) .. 16:00 (960)
        DownloadQueueManager.IsWithinScheduleWindow(true, 12 * 60, 16 * 60, midday).Should().BeTrue();
        DownloadQueueManager.IsWithinScheduleWindow(true, 12 * 60, 16 * 60, earlyMorning).Should().BeFalse();
    }

    [Fact]
    public async Task InstanceStorageManager_MoveInstanceAsync_MovesFilesAndRejectsInsideSource()
    {
        var storage = new InstanceStorageManager(
            new Win32Linker(NullLogger<Win32Linker>.Instance),
            NullLogger<InstanceStorageManager>.Instance);

        var src = Path.Combine(_dir, "src_game");
        var dst = Path.Combine(_dir, "dst_game");
        Directory.CreateDirectory(Path.Combine(src, "Data"));
        await File.WriteAllTextAsync(Path.Combine(src, "game.exe"), "MZ");
        await File.WriteAllTextAsync(Path.Combine(src, "Data", "pack.dat"), "payload");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => storage.MoveInstanceAsync(src, Path.Combine(src, "nested")));

        bool moved = await storage.MoveInstanceAsync(src, dst);
        moved.Should().BeTrue();
        Directory.Exists(src).Should().BeFalse();
        File.ReadAllText(Path.Combine(dst, "Data", "pack.dat")).Should().Be("payload");
    }

    private static byte[] BuildZip(params (string EntryName, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryName, content) in entries)
            {
                var entry = zip.CreateEntry(entryName);
                using var s = entry.Open();
                var bytes = Encoding.UTF8.GetBytes(content);
                s.Write(bytes, 0, bytes.Length);
            }
        }
        return ms.ToArray();
    }

    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        public string Url { get; }

        public LoopbackServer(byte[] payload, bool supportsRange)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = $"http://127.0.0.1:{port}/";

            _ = Task.Run(async () =>
            {
                while (!_cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                        using var stream = client.GetStream();
                        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                        string? reqLine = await reader.ReadLineAsync();
                        if (string.IsNullOrEmpty(reqLine)) continue;
                        string method = reqLine.Split(' ')[0];
                        while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }

                        var header = new StringBuilder();
                        header.Append("HTTP/1.1 200 OK\r\n");
                        header.Append($"Content-Length: {payload.Length}\r\n");
                        if (supportsRange) header.Append("Accept-Ranges: bytes\r\n");
                        header.Append("Connection: close\r\n\r\n");
                        var headerBytes = Encoding.ASCII.GetBytes(header.ToString());
                        await stream.WriteAsync(headerBytes);
                        if (!string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                        {
                            await stream.WriteAsync(payload);
                        }
                        await stream.FlushAsync();
                    }
                    catch
                    {
                        break;
                    }
                }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }

    private static LoopbackServer StartStaticServer(byte[] payload, bool supportsRange) => new(payload, supportsRange);
}
