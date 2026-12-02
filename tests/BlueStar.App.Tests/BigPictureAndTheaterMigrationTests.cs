using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using BlueStar.Infrastructure.Emulators;
using BlueStar.Infrastructure.Services;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

public class BigPictureAndTheaterMigrationTests : IDisposable
{
    private readonly string _dir;

    public BigPictureAndTheaterMigrationTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "BlueStar_BPTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void AppSettings_MigratesLegacyBigPictureLayoutToTheaterOnLoad()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """
        {
          "layoutId": "bigpicture",
          "pageLayouts": {
            "bigpicture/home": "compact",
            "classic/home": "panel"
          }
        }
        """);

        var settings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, path);

        settings.LayoutId.Should().Be("theater");
        settings.PageLayouts.Should().ContainKey("theater/home").WhoseValue.Should().Be("compact");
        settings.PageLayouts.Should().NotContainKey("bigpicture/home");
        settings.PageLayouts.Should().ContainKey("classic/home");
    }

    [Fact]
    public void GamepadInputService_EdgeDetection_FiresOncePerPress()
    {
        using var gamepad = new GamepadInputService(NullLogger<GamepadInputService>.Instance);
        var pressed = new List<GamepadButton>();
        gamepad.ButtonPressed += (_, e) => pressed.Add(e.Button);

        // Press A (0x1000) across multiple poll frames: should fire only once
        gamepad.ProcessRawState(0x1000, 0, 0, 100);
        gamepad.ProcessRawState(0x1000, 0, 0, 116);
        gamepad.ProcessRawState(0x1000, 0, 0, 132);
        gamepad.ProcessRawState(0, 0, 0, 148);
        gamepad.ProcessRawState(0x1000, 0, 0, 164);

        pressed.Should().Equal(GamepadButton.A, GamepadButton.A);
    }

    [Fact]
    public async Task BigPictureViewModel_NavigatesAndSwitchesReFixProfile_WithoutBluMembership()
    {
        var g1 = new GameInstance { Name = "Alpha Game", AppId = 10, InstallPath = Path.Combine(_dir, "g1") };
        var g2 = new GameInstance { Name = "Beta Game", AppId = 20, InstallPath = Path.Combine(_dir, "g2") };

        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([g1, g2]);

        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(
            new Mock<IDownloadProvider>().Object,
            NullLogger<DownloadQueueManager>.Instance);

        var refixRoot = Path.Combine(_dir, "ReFix");
        var backupsRoot = Path.Combine(_dir, "Backups");
        var profSvc = new ReFixProfileSaveService(NullLogger<ReFixProfileSaveService>.Instance, refixRoot, backupsRoot);
        var p1 = await profSvc.CreateProfileAsync("Main");
        var p2 = await profSvc.CreateProfileAsync("Guest");

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue, profSvc, gamepad: null);
        await vm.InitializeAsync();

        vm.Games.Should().HaveCount(2);
        vm.SelectedGame!.Name.Should().Be("Alpha Game");
        vm.MoveRight();
        vm.SelectedGame!.Name.Should().Be("Beta Game");

        await vm.CycleReFixProfileAsync();
        var activeAfter = await profSvc.GetActiveProfileForGameAsync("Beta Game");
        activeAfter.Should().BeOneOf(p1.Id, p2.Id);
    }
}
