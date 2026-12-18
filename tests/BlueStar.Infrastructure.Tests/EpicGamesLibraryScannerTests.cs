using System;
using System.IO;
using BlueStar.Infrastructure.Platforms;
using FluentAssertions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public class EpicGamesLibraryScannerTests : IDisposable
{
    private readonly string _root;

    public EpicGamesLibraryScannerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "BlueStar_EpicV2Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void ScanInstalledGamesFromSources_ReplaysEglV2Journal_FiltersChildrenAndResolvesTitlesAndSizes()
    {
        var eglV2 = Path.Combine(_root, "com.epicgames.eglv2");
        var cacheProd = Path.Combine(eglV2, "cache", "prod");
        var manifestSummaries = Path.Combine(eglV2, "cache", "manifest-summaries");
        Directory.CreateDirectory(cacheProd);
        Directory.CreateDirectory(manifestSummaries);

        var gameDir1 = Path.Combine(_root, "Games", "BreadAndFred");
        var gameDir2 = Path.Combine(_root, "Games", "Fortnite");
        var removedGameDir = Path.Combine(_root, "Games", "RemovedGame");
        var ueDir = Path.Combine(_root, "Games", "UE_5.4");
        Directory.CreateDirectory(gameDir1);
        Directory.CreateDirectory(gameDir2);
        Directory.CreateDirectory(removedGameDir);
        Directory.CreateDirectory(ueDir);

        string Esc(string p) => p.Replace("\\", "\\\\");

        // Line 1: header; Line 2: Bread&Fred complete; Line 3: Fortnite incomplete; Line 4: Fortnite complete;
        // Line 5: Fortnite DLC (has parentInstallationId -> skip); Line 6-7: RemovedGame complete then incomplete;
        // Line 8: Unreal Engine (ns=ue -> skip).
        var jsonl = string.Join('\n', new[]
        {
            "{\"entries\":8,\"version\":1,\"writtenAt\":\"2026-12-15T17:17:43Z\"}",
            $"{{\"installationId\":\"INST_BF\",\"artifactId\":\"2a86a842\",\"itemId\":\"ITEM_BF\",\"namespace\":\"ns_bf\",\"dir\":\"{Esc(gameDir1)}\",\"launchExecutable\":\"Bread&Fred.exe\",\"complete\":true}}",
            $"{{\"installationId\":\"INST_FN\",\"artifactId\":\"Fortnite\",\"itemId\":\"ITEM_FN\",\"namespace\":\"fn\",\"dir\":\"{Esc(gameDir2)}\",\"launchExecutable\":\"FortniteGame/Binaries/Win64/FortniteBootstrapper.exe\",\"complete\":false}}",
            $"{{\"installationId\":\"INST_FN\",\"artifactId\":\"Fortnite\",\"itemId\":\"ITEM_FN\",\"namespace\":\"fn\",\"dir\":\"{Esc(gameDir2)}\",\"launchExecutable\":\"FortniteGame/Binaries/Win64/FortniteBootstrapper.exe\",\"complete\":true}}",
            $"{{\"installationId\":\"INST_FN_STW\",\"artifactId\":\"stw\",\"itemId\":\"ITEM_STW\",\"namespace\":\"fn\",\"dir\":\"{Esc(gameDir2)}\",\"launchExecutable\":\"\",\"complete\":true,\"parentInstallationId\":\"INST_FN\"}}",
            $"{{\"installationId\":\"INST_REM\",\"artifactId\":\"RemApp\",\"itemId\":\"ITEM_REM\",\"namespace\":\"ns_r\",\"dir\":\"{Esc(removedGameDir)}\",\"launchExecutable\":\"rem.exe\",\"complete\":true}}",
            $"{{\"installationId\":\"INST_REM\",\"artifactId\":\"RemApp\",\"itemId\":\"ITEM_REM\",\"namespace\":\"ns_r\",\"dir\":\"{Esc(removedGameDir)}\",\"launchExecutable\":\"rem.exe\",\"complete\":false}}",
            $"{{\"installationId\":\"INST_UE\",\"artifactId\":\"UE_5.4\",\"itemId\":\"ITEM_UE\",\"namespace\":\"ue\",\"dir\":\"{Esc(ueDir)}\",\"launchExecutable\":\"\",\"complete\":true}}"
        });
        File.WriteAllText(Path.Combine(eglV2, "installations.jsonl"), jsonl);

        File.WriteAllText(Path.Combine(cacheProd, "catalog-cache.json"), """
        {
          "items": {
            "ITEM_BF": { "item": { "id": "ITEM_BF", "title": "Bread & Fred", "categories": [{"path":"games"}] } }
          }
        }
        """);

        File.WriteAllText(Path.Combine(eglV2, "cache", "disk-size-cache.json"), """
        {
          "entries": [
            { "app_id": { "namespaceId": "ns_bf", "itemId": "ITEM_BF", "appName": "2a86a842" }, "bytes": 1041794383.0 }
          ]
        }
        """);

        File.WriteAllText(Path.Combine(manifestSummaries, "INST_FN.json"), """
        { "installSize": 4417322025 }
        """);

        var results = EpicGamesLibraryScanner.ScanInstalledGamesFromSources([eglV2], [], null);

        results.Should().HaveCount(2);
        results[0].DisplayName.Should().Be("Bread & Fred");
        results[0].AppName.Should().Be("2a86a842");
        results[0].SizeOnDiskBytes.Should().Be(1041794383L);
        results[0].ExecutableFullPath.Should().Be(Path.Combine(gameDir1, "Bread&Fred.exe"));

        results[1].DisplayName.Should().Be("Fortnite");
        results[1].SizeOnDiskBytes.Should().Be(4417322025L);
        results[1].ExecutableFullPath.Should().Be(Path.Combine(gameDir2, "FortniteGame", "Binaries", "Win64", "FortniteBootstrapper.exe"));
    }

    [Fact]
    public void ScanInstalledGamesFromSources_MergesAndDeduplicatesV2AndLegacyManifests()
    {
        var eglV2 = Path.Combine(_root, "com.epicgames.eglv2");
        var legacyDir = Path.Combine(_root, "LegacyManifests");
        Directory.CreateDirectory(eglV2);
        Directory.CreateDirectory(legacyDir);

        var sharedDir = Path.Combine(_root, "Games", "SharedTitle");
        var legacyOnlyDir = Path.Combine(_root, "Games", "LegacyOnly");
        Directory.CreateDirectory(sharedDir);
        Directory.CreateDirectory(legacyOnlyDir);

        string Esc(string p) => p.Replace("\\", "\\\\");

        File.WriteAllText(Path.Combine(eglV2, "installations.jsonl"),
            $"{{\"installationId\":\"ID1\",\"artifactId\":\"SharedApp\",\"itemId\":\"IT1\",\"namespace\":\"ns\",\"dir\":\"{Esc(sharedDir)}\",\"launchExecutable\":\"Shared.exe\",\"complete\":true}}");

        File.WriteAllText(Path.Combine(legacyDir, "shared.item"), $$"""
        {
          "AppName": "SharedApp",
          "DisplayName": "Shared Title",
          "InstallLocation": "{{Esc(sharedDir)}}",
          "LaunchExecutable": "Shared.exe",
          "CatalogNamespace": "ns",
          "InstallSize": 5000
        }
        """);

        File.WriteAllText(Path.Combine(legacyDir, "legacy.item"), $$"""
        {
          "AppName": "LegacyApp",
          "DisplayName": "Legacy Only Game",
          "InstallLocation": "{{Esc(legacyOnlyDir)}}",
          "LaunchExecutable": "Legacy.exe",
          "CatalogNamespace": "ns2",
          "InstallSize": 2500000
        }
        """);

        var results = EpicGamesLibraryScanner.ScanInstalledGamesFromSources([eglV2], [legacyDir], null);

        results.Should().HaveCount(2);
        results.Should().ContainSingle(g => g.AppName == "SharedApp" && g.SizeOnDiskBytes == 5000);
        results.Should().ContainSingle(g => g.AppName == "LegacyApp" && g.DisplayName == "Legacy Only Game");
    }
}
