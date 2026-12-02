using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Instance;
using BlueStar.Infrastructure.Platforms;
using FluentAssertions;
using Moq;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public class PlatformImportAndVerificationTests
{
    [Fact]
    public async Task EpicGamesLibraryScanner_ScanInstalledGamesAsync_CompletesWithoutException()
    {
        var games = await EpicGamesLibraryScanner.ScanInstalledGamesAsync(CancellationToken.None);
        games.Should().NotBeNull();
    }

    [Fact]
    public async Task MicrosoftStoreLibraryScanner_ScanInstalledGamesAsync_CompletesWithoutException()
    {
        var games = await MicrosoftStoreLibraryScanner.ScanInstalledGamesAsync(CancellationToken.None);
        games.Should().NotBeNull();
    }

    [Theory]
    [InlineData(InstanceOrigin.Steam)]
    [InlineData(InstanceOrigin.EpicGames)]
    [InlineData(InstanceOrigin.MicrosoftStore)]
    public async Task PlatformInstallVerificationService_ReturnsFalse_WhenInstallPathDoesNotExist(InstanceOrigin origin)
    {
        var missingDir = Path.Combine(Path.GetTempPath(), $"bluestar-missing-{Guid.NewGuid():N}");
        var instance = new GameInstance
        {
            Name = "Missing Platform Game",
            Origin = origin,
            AppId = origin == InstanceOrigin.Steam ? 999999999u : 0u,
            PlatformAppId = "missing-app-id",
            InstallPath = missingDir,
            Status = InstanceStatus.Ready
        };

        var isPresent = await PlatformInstallVerificationService.IsPlatformInstallPresentAsync(instance, CancellationToken.None);
        isPresent.Should().BeFalse();
    }

    [Fact]
    public async Task PlatformInstallVerificationService_ReturnsTrue_ForNonExternalOrigin()
    {
        var instance = new GameInstance
        {
            Name = "BlueStar DepotBox Game",
            Origin = InstanceOrigin.DepotBox,
            InstallPath = Path.Combine(Path.GetTempPath(), $"bluestar-nonext-{Guid.NewGuid():N}"),
            Status = InstanceStatus.NotInstalled
        };

        var isPresent = await PlatformInstallVerificationService.IsPlatformInstallPresentAsync(instance, CancellationToken.None);
        isPresent.Should().BeTrue();
    }

    [Fact]
    public async Task GameImportService_ImportEpicGameAsync_ResolvesSteamAppIdAndMetadataByName()
    {
        var tempDir = Directory.CreateTempSubdirectory("bs-epic-import-");
        try
        {
            var exePath = Path.Combine(tempDir.FullName, "Celeste.exe");
            await File.WriteAllBytesAsync(exePath, []);

            var instances = new Mock<IInstanceManager>();
            instances.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<GameInstance>());
            instances.Setup(m => m.CreateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((GameInstance g, CancellationToken _) => g);

            var engines = new Mock<IEngineDetector>();
            engines.Setup(e => e.DetectEngineAsync(tempDir.FullName, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new EngineInfo { Id = "custom", Name = "Custom", Type = EngineType.Custom });
            engines.Setup(e => e.FindPrimaryExecutable(tempDir.FullName, "Celeste"))
                .Returns(exePath);

            var metadata = new Mock<IMetadataProvider>();
            metadata.Setup(m => m.SearchStoreAsync("Celeste", It.IsAny<CancellationToken>()))
                .ReturnsAsync([new SteamStoreSearchItem(504230, "Celeste", "https://example.com/capsule.jpg", "https://example.com/header.jpg")]);
            metadata.Setup(m => m.GetMetadataAsync(504230, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new GameMetadata { AppId = 504230, Name = "Celeste", HeaderImageUrl = "https://example.com/header.jpg" });
            metadata.Setup(m => m.GetDlcListAsync(504230, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<DlcInfo>());

            var service = new GameImportService(instances.Object, engines.Object, metadata.Object);
            var imported = await service.ImportEpicGameAsync(new InstalledEpicGame(
                AppName: "CelesteApp",
                DisplayName: "Celeste",
                InstallLocation: tempDir.FullName,
                LaunchExecutable: "Celeste.exe",
                SizeOnDiskBytes: 1024));

            imported.Origin.Should().Be(InstanceOrigin.EpicGames);
            imported.PlatformAppId.Should().Be("CelesteApp");
            imported.AppId.Should().Be(504230u);
            imported.Metadata.Should().NotBeNull();
            imported.Metadata!.HeaderImageUrl.Should().Be("https://example.com/header.jpg");
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task GameImportService_ImportEpicGameAsync_RetriesWithFallbackQueriesAndFuzzyMatch()
    {
        var tempDir = Directory.CreateTempSubdirectory("bs-epic-fuzzy-");
        try
        {
            var exePath = Path.Combine(tempDir.FullName, "BreadAndFread.exe");
            await File.WriteAllBytesAsync(exePath, []);

            var instances = new Mock<IInstanceManager>();
            instances.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<GameInstance>());
            instances.Setup(m => m.CreateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((GameInstance g, CancellationToken _) => g);

            var engines = new Mock<IEngineDetector>();
            engines.Setup(e => e.DetectEngineAsync(tempDir.FullName, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new EngineInfo { Id = "unity", Name = "Unity", Type = EngineType.Unity });
            engines.Setup(e => e.FindPrimaryExecutable(tempDir.FullName, "Bread and Fread"))
                .Returns(exePath);

            var metadata = new Mock<IMetadataProvider>();
            metadata.Setup(m => m.SearchStoreAsync("Bread and Fread", It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<SteamStoreSearchItem>());
            metadata.Setup(m => m.SearchStoreAsync("Bread & Fread", It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<SteamStoreSearchItem>());
            metadata.Setup(m => m.SearchStoreAsync("Bread and", It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<SteamStoreSearchItem>());
            metadata.Setup(m => m.SearchStoreAsync("Bread", It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new SteamStoreSearchItem(327890, "I Am Bread", null, null),
                    new SteamStoreSearchItem(1607680, "Bread & Fred", "https://example.com/bf_cap.jpg", "https://example.com/bf_hdr.jpg")
                ]);
            metadata.Setup(m => m.GetMetadataAsync(1607680, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new GameMetadata { AppId = 1607680, Name = "Bread & Fred", HeaderImageUrl = "https://example.com/bf_hdr.jpg" });
            metadata.Setup(m => m.GetDlcListAsync(1607680, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<DlcInfo>());

            var service = new GameImportService(instances.Object, engines.Object, metadata.Object);
            var imported = await service.ImportEpicGameAsync(new InstalledEpicGame(
                AppName: "BreadAndFread",
                DisplayName: "Bread and Fread",
                InstallLocation: tempDir.FullName,
                LaunchExecutable: "BreadAndFread.exe",
                SizeOnDiskBytes: 2048));

            imported.AppId.Should().Be(1607680u);
            imported.Metadata.Should().NotBeNull();
            imported.Metadata!.Name.Should().Be("Bread & Fred");
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }
}
