using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Mods;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class BepInExInstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bluestar_bep_" + Guid.NewGuid().ToString("N"));

    public BepInExInstallTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    // Asset names copied from the real BepInEx release pages.
    private const string ReleasesJson = """
    [
      { "tag_name": "v5.4.23.6", "draft": false, "published_at": "2026-10-23T23:52:28Z", "assets": [
          { "name": "BepInEx_linux_x64_5.4.23.6.zip", "browser_download_url": "https://x/linux64.zip", "size": 1 },
          { "name": "BepInEx_macos_universal_5.4.23.6.zip", "browser_download_url": "https://x/mac.zip", "size": 1 },
          { "name": "BepInEx_Patcher_5.4.23.6.zip", "browser_download_url": "https://x/patcher.zip", "size": 1 },
          { "name": "BepInEx_win_x64_5.4.23.6.zip", "browser_download_url": "https://x/win64.zip", "size": 10 },
          { "name": "BepInEx_win_x86_5.4.23.6.zip", "browser_download_url": "https://x/win86.zip", "size": 10 } ] },
      { "tag_name": "v6.0.0-pre.2", "draft": false, "published_at": "2024-08-27T19:20:16Z", "assets": [
          { "name": "BepInEx-NET.CoreCLR-net6.0-win-x64-6.0.0-pre.2.zip", "browser_download_url": "https://x/coreclr.zip", "size": 1 },
          { "name": "BepInEx-NET.Framework-net40-win-x86-6.0.0-pre.2.zip", "browser_download_url": "https://x/netfw.zip", "size": 1 },
          { "name": "BepInEx-Unity.IL2CPP-linux-x64-6.0.0-pre.2.zip", "browser_download_url": "https://x/il2cpplinux.zip", "size": 1 },
          { "name": "BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip", "browser_download_url": "https://x/il2cpp64.zip", "size": 1 },
          { "name": "BepInEx-Unity.IL2CPP-win-x86-6.0.0-pre.2.zip", "browser_download_url": "https://x/il2cpp86.zip", "size": 1 },
          { "name": "BepInEx-Unity.Mono-win-x64-6.0.0-pre.2.zip", "browser_download_url": "https://x/mono64.zip", "size": 1 } ] },
      { "tag_name": "v5.4.22", "draft": false, "published_at": "2023-08-30T01:05:45Z", "assets": [
          { "name": "BepInEx_unix_5.4.22.0.zip", "browser_download_url": "https://x/unix.zip", "size": 1 },
          { "name": "BepInEx_x64_5.4.22.0.zip", "browser_download_url": "https://x/old64.zip", "size": 1 } ] },
      { "tag_name": "v9.9.9", "draft": true, "published_at": "2026-11-01T00:00:00Z", "assets": [
          { "name": "BepInEx_win_x64_9.9.9.zip", "browser_download_url": "https://x/draft.zip", "size": 1 } ] }
    ]
    """;

    private static System.Collections.Generic.IReadOnlyList<BepInExRelease> Parse()
    {
        using var doc = JsonDocument.Parse(ReleasesJson);
        return BepInExService.ParseReleases(doc.RootElement);
    }

    private static EngineInfo Engine(UnityFlavor flavor, TargetArchitecture arch) => new()
    {
        Id = "unity", Name = "Unity", Type = EngineType.Unity, UnityFlavor = flavor, Architecture = arch
    };

    [Fact]
    public void ParseReleases_KeepsOneWindowsUnityAssetPerBackendAndBitness()
    {
        var releases = Parse();

        releases.Select(r => r.DownloadUrl).Should().BeEquivalentTo(
            "https://x/win64.zip", "https://x/win86.zip",
            "https://x/il2cpp64.zip", "https://x/il2cpp86.zip", "https://x/mono64.zip",
            "https://x/old64.zip");
    }

    [Fact]
    public void ParseReleases_MarksBackendAndPreRelease()
    {
        var releases = Parse();

        releases.Single(r => r.DownloadUrl == "https://x/il2cpp64.zip").Should().Match<BepInExRelease>(r =>
            r.Backend == UnityFlavor.IL2CPP && r.IsPreRelease && r.Version == "6.0.0-pre.2");
        releases.Single(r => r.DownloadUrl == "https://x/win64.zip").Should().Match<BepInExRelease>(r =>
            r.Backend == UnityFlavor.Mono && !r.IsPreRelease && r.Architecture == "x64");
    }

    [Fact]
    public void Selector_Il2CppGame_GetsBepInEx6Il2Cpp_InItsOwnBitness()
    {
        var picked = BepInExReleaseSelector.ForEngine(Parse(), Engine(UnityFlavor.IL2CPP, TargetArchitecture.X64));
        var picked86 = BepInExReleaseSelector.ForEngine(Parse(), Engine(UnityFlavor.IL2CPP, TargetArchitecture.X86));

        picked.Select(r => r.DownloadUrl).Should().Equal("https://x/il2cpp64.zip");
        picked86.Select(r => r.DownloadUrl).Should().Equal("https://x/il2cpp86.zip");
    }

    [Fact]
    public void Selector_MonoGame_GetsStableBepInEx5_AndX86ForA32BitGame()
    {
        var x64 = BepInExReleaseSelector.ForEngine(Parse(), Engine(UnityFlavor.Mono, TargetArchitecture.X64));
        var x86 = BepInExReleaseSelector.ForEngine(Parse(), Engine(UnityFlavor.Mono, TargetArchitecture.X86));

        x64.Select(r => r.DownloadUrl).Should().Equal("https://x/win64.zip", "https://x/old64.zip");
        x86.Select(r => r.DownloadUrl).Should().Equal("https://x/win86.zip");
    }

    private string MakeZip(params (string Path, string Content)[] files)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryPath, content) in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entryPath).Open());
            writer.Write(content);
        }

        return path;
    }

    private static readonly (string, string)[] LoaderFiles =
    [
        ("winhttp.dll", "doorstop"),
        ("doorstop_config.ini", "[UnityDoorstop]\nenabled=true"),
        ("BepInEx/core/BepInEx.dll", "core")
    ];

    [Fact]
    public void ExtractTo_PlacesLoaderNextToTheExe_AndKeepsShippedDoorstopConfig()
    {
        var game = Directory.CreateDirectory(Path.Combine(_root, "game")).FullName;

        BepInExService.ExtractTo(MakeZip(LoaderFiles), game);

        File.Exists(Path.Combine(game, "winhttp.dll")).Should().BeTrue();
        File.ReadAllText(Path.Combine(game, "doorstop_config.ini")).Should().Contain("[UnityDoorstop]");
        Directory.Exists(Path.Combine(game, "BepInEx", "plugins")).Should().BeTrue();
    }

    [Fact]
    public void ExtractTo_StripsASingleWrapperFolder()
    {
        var game = Directory.CreateDirectory(Path.Combine(_root, "game")).FullName;
        var wrapped = LoaderFiles.Select(f => ("BepInEx_win_x64_5.4.23.6/" + f.Item1, f.Item2)).ToArray();

        BepInExService.ExtractTo(MakeZip(wrapped), game);

        File.Exists(Path.Combine(game, "winhttp.dll")).Should().BeTrue();
        Directory.Exists(Path.Combine(game, "BepInEx_win_x64_5.4.23.6")).Should().BeFalse();
    }

    [Fact]
    public void ExtractTo_RejectsArchivesThatAreNotBepInEx_AndZipSlip()
    {
        var game = Directory.CreateDirectory(Path.Combine(_root, "game")).FullName;

        var notLoader = () => BepInExService.ExtractTo(MakeZip(("readme.txt", "x")), game);
        var slip = () => BepInExService.ExtractTo(MakeZip(("winhttp.dll", "x"), ("../evil.dll", "x")), game);

        notLoader.Should().Throw<InvalidDataException>().WithMessage("*no BepInEx/core*");
        slip.Should().Throw<InvalidDataException>().WithMessage("*Unsafe path*");
        File.Exists(Path.Combine(_root, "evil.dll")).Should().BeFalse();
    }

    private sealed class ZipHandler(HttpStatusCode status, string? zipPath) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = zipPath == null ? new StringContent("") : new ByteArrayContent(File.ReadAllBytes(zipPath))
            });
    }

    private static BepInExRelease Release(UnityFlavor backend = UnityFlavor.Mono) =>
        new("v5.4.23.6", "5.4.23.6", "https://x/win64.zip", "x64", 1, DateTimeOffset.UtcNow, backend);

    private string NestedUnityInstall()
    {
        // Depot layout: <install>/depot_123/GameName/{Game.exe, UnityPlayer.dll, Game_Data/Managed}
        var install = Path.Combine(_root, "install");
        var exeDir = Path.Combine(install, "depot_123", "GameName");
        Directory.CreateDirectory(Path.Combine(exeDir, "Game_Data", "Managed"));
        File.WriteAllText(Path.Combine(exeDir, "UnityPlayer.dll"), "x");
        File.WriteAllText(Path.Combine(exeDir, "Game.exe"), "x");
        return install;
    }

    [Fact]
    public async Task InstallAsync_ExtractsNextToTheExe_WhenTheDepotNestedTheGame()
    {
        var install = NestedUnityInstall();
        var service = new BepInExService(new HttpClient(new ZipHandler(HttpStatusCode.OK, MakeZip(LoaderFiles))), NullLogger<BepInExService>.Instance);

        var ok = await service.InstallAsync(install, Release());

        ok.Should().BeTrue();
        var exeDir = Path.Combine(install, "depot_123", "GameName");
        File.Exists(Path.Combine(exeDir, "winhttp.dll")).Should().BeTrue();
        File.Exists(Path.Combine(install, "winhttp.dll")).Should().BeFalse();
        service.IsInstalled(install).Should().BeTrue();
    }

    [Fact]
    public async Task InstallAsync_ExplainsDownloadFailures_InsteadOfReturningFalseSilently()
    {
        var install = NestedUnityInstall();
        var service = new BepInExService(new HttpClient(new ZipHandler(HttpStatusCode.NotFound, null)), NullLogger<BepInExService>.Instance);

        var act = () => service.InstallAsync(install, Release());

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("Could not download BepInEx 5.4.23.6");
    }

    [Fact]
    public async Task InstallAsync_ExplainsWindowsAppsInstalls()
    {
        var game = Directory.CreateDirectory(Path.Combine(_root, "WindowsApps", "Publisher.Game_1.0_x64__abc", "Game_Data")).Parent!.FullName;
        File.WriteAllText(Path.Combine(game, "UnityPlayer.dll"), "x");
        var service = new BepInExService(new HttpClient(new ZipHandler(HttpStatusCode.OK, MakeZip(LoaderFiles))), NullLogger<BepInExService>.Instance);

        var act = () => service.InstallAsync(game, Release());

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message
            .Should().Contain("WindowsApps").And.Contain("advanced management features");
        File.Exists(Path.Combine(game, "winhttp.dll")).Should().BeFalse();
    }
}
