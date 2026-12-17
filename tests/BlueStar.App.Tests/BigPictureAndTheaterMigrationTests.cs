using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using BlueStar.App.Services;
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

[Collection("Accent")]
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

    [Fact]
    public void GamepadInputService_Triggers_FireAndRepeatProperly()
    {
        using var gamepad = new GamepadInputService(NullLogger<GamepadInputService>.Instance);
        var pressed = new List<GamepadButton>();
        gamepad.ButtonPressed += (_, e) => pressed.Add(e.Button);

        gamepad.ProcessRawState(0, 0, 0, 100, leftTrigger: 200, rightTrigger: 50);
        gamepad.ProcessRawState(0, 0, 0, 200, leftTrigger: 200, rightTrigger: 180);

        pressed.Should().Equal(GamepadButton.LeftTrigger, GamepadButton.RightTrigger);
    }

    [Fact]
    public async Task BigPictureViewModel_UnifiedScroll_PartitionsRecentAndInstalled_AndNavigatesZones()
    {
        var gRecent = new GameInstance
        {
            Name = "Alpha Recent",
            AppId = 100,
            Origin = InstanceOrigin.Steam,
            Status = InstanceStatus.Ready,
            InstallPath = Path.Combine(_dir, "s"),
            LastPlayedAt = DateTimeOffset.UtcNow.AddHours(-2),
            TotalPlayTime = TimeSpan.FromHours(10)
        };
        var gInstalled = new GameInstance
        {
            Name = "Beta Installed",
            AppId = 101,
            Origin = InstanceOrigin.EpicGames,
            Status = InstanceStatus.Ready,
            InstallPath = Path.Combine(_dir, "e"),
            TotalPlayTime = TimeSpan.FromHours(2)
        };
        var gNotInst = new GameInstance
        {
            Name = "Pending Game",
            AppId = 200,
            Origin = InstanceOrigin.DepotBox,
            Status = InstanceStatus.NotInstalled,
            InstallPath = Path.Combine(_dir, "p")
        };

        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([gInstalled, gRecent, gNotInst]);

        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue);
        await vm.InitializeAsync();

        vm.Games.Should().HaveCount(3);
        vm.RecentGames.Should().ContainSingle(g => g.Name == "Alpha Recent");
        vm.InstalledGames.Should().HaveCount(2);
        vm.InstalledGames.Should().Contain(g => g.Name == "Beta Installed");
        vm.InstalledGames.Should().Contain(g => g.Name == "Pending Game");

        vm.ActiveFocusZone.Should().Be("Recent");
        vm.SelectedGame.Should().Be(gRecent);

        vm.MoveDown();
        vm.ActiveFocusZone.Should().Be("Installed");
        vm.SelectedInstalledIndex.Should().Be(0);

        vm.MoveUp();
        vm.ActiveFocusZone.Should().Be("Recent");
        vm.SelectedRecentIndex.Should().Be(0);
    }

    [Fact]
    public async Task BigPictureViewModel_CompactStatusBars_ReflectDownloadsAndTasks()
    {
        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        var tcs = new TaskCompletionSource<bool>();
        var bgTasks = new BackgroundTaskService(NullLogger<BackgroundTaskService>.Instance);

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue, backgroundTasks: bgTasks);
        await vm.InitializeAsync();

        queue.Queue.Add(new DownloadJobItem
        {
            Instance = new GameInstance { Name = "Cyber Game", AppId = 77, InstallPath = _dir },
            JobStatus = DownloadJobStatus.Downloading,
            Percentage = 45.0,
            SpeedBytesPerSec = 10 * 1024 * 1024
        });

        vm.HasActiveDownload.Should().BeTrue();
        vm.ActiveDownloadCount.Should().Be(1);
        vm.CompactDownloadTitle.Should().Be("Cyber Game");
        vm.CompactDownloadPercentText.Should().Be("45%");
        vm.HasAnyActivity.Should().BeTrue();
        vm.ActiveActivityCount.Should().BeGreaterThanOrEqualTo(1);
        vm.CombinedActivityProgress.Should().BeGreaterThan(0);

        vm.IsActivityDropdownOpen.Should().BeFalse();
        vm.ToggleActivityDropdown();
        vm.IsActivityDropdownOpen.Should().BeTrue();

        bgTasks.QueueTask("Resolving manifests", "Hollow Test", async (progress, ct) =>
        {
            progress.Report(new BackgroundTaskProgress(60, "Fetching depots"));
            await tcs.Task.WaitAsync(ct);
        });

        await Task.Delay(80);
        vm.HasActiveBackgroundTask.Should().BeTrue();
        vm.CompactTaskTitle.Should().Be("Hollow Test");
        tcs.TrySetResult(true);
    }

    [Fact]
    public async Task BigPictureViewModel_SimplifiedInstanceDrawer_OpensBuildsActionsAndPopsOnBack()
    {
        var gameDir = Path.Combine(_dir, "g1");
        Directory.CreateDirectory(gameDir);
        var g1 = new GameInstance { Name = "Alpha Game", AppId = 10, InstallPath = gameDir, Status = InstanceStatus.Ready, HasUpdateAvailable = true };

        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([g1]);
        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        GameInstance? openedDesktop = null;
        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue);
        vm.OnOpenDesktopInstanceRequested = inst => openedDesktop = inst;
        await vm.InitializeAsync();

        vm.OpenInstanceDrawer();
        vm.IsInstanceDrawerOpen.Should().BeTrue();
        vm.InstanceActions.Should().Contain(a => a.Id == "play");
        vm.InstanceActions.Should().Contain(a => a.Id == "update");
        vm.InstanceActions.Should().Contain(a => a.Id == "desktop");

        vm.BackOrExit();
        vm.IsInstanceDrawerOpen.Should().BeFalse();
        vm.HasOverlay.Should().BeFalse();

        vm.OpenInstanceDrawer();
        await vm.ExecuteInstanceActionByIdAsync("desktop");
        openedDesktop.Should().Be(g1);
    }

    [Fact]
    public async Task BigPictureViewModel_CatalogAndOsk_SearchWithoutKeyboardAndOpenInstallSheet()
    {
        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        var localRepo = new Mock<ILocalCatalogRepository>();
        localRepo.Setup(r => r.QueryAsync(It.IsAny<LocalCatalogQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalCatalogQuery q, CancellationToken _) =>
            {
                if ((q.MinReleaseDateUtc.HasValue || q.SortBy == "released") && q.Limit <= 15)
                {
                    var pop = new List<CatalogAppItem>
                    {
                        new() { AppId = 1145360, Name = "Hades", ReviewPercent = 98, ReviewCount = 240000, StorageMb = 15000, PriceCents = 2499 }
                    };
                    return (pop, 1, 0);
                }

                var items = new List<CatalogAppItem>
                {
                    new() { AppId = 504230, Name = "Celeste", ReviewPercent = 97, ReviewCount = 90000, StorageMb = 1200, PriceCents = 1999 }
                };
                return (items, 1, 0);
            });

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue, localCatalog: localRepo.Object);
        await vm.InitializeAsync();
        await vm.LoadExploreFeedAsync(reset: true);

        vm.PopularNewItems.Should().ContainSingle(c => c.Name == "Hades");
        vm.CatalogItems.Should().ContainSingle(c => c.Name == "Celeste");
        vm.OpenVirtualKeyboard();
        vm.IsVirtualKeyboardOpen.Should().BeTrue();

        // Type 'c' from OSK row 3, col 2 ('C')
        vm.UpdateOskAndTypeTestHelper();
        await vm.SubmitOskSearchAsync();
        vm.CatalogSearchTerm.Should().Be("c");
        vm.IsVirtualKeyboardOpen.Should().BeFalse();

        vm.OpenCatalogSheet(vm.CatalogItems[0]);
        vm.IsCatalogSheetOpen.Should().BeTrue();
        vm.CatalogSheetActions.Should().Contain(a => a.Id == "install_now");
    }

    [Fact]
    public async Task BigPictureViewModel_SmartExplore_FrequentedTags_Discover_And_FindSimilar()
    {
        var g1 = new GameInstance { Name = "Owned One", AppId = 10, Status = InstanceStatus.Ready, InstallPath = Path.Combine(_dir, "o1") };
        var g2 = new GameInstance { Name = "Owned Two", AppId = 20, Status = InstanceStatus.Ready, InstallPath = Path.Combine(_dir, "o2") };
        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([g1, g2]);
        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        var localRepo = new Mock<ILocalCatalogRepository>();
        localRepo.Setup(r => r.GetByAppIdAsync(10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogAppItem { AppId = 10, Name = "Owned One", TagIds = [1716, 492] });
        localRepo.Setup(r => r.QueryAsync(It.IsAny<LocalCatalogQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalCatalogQuery q, CancellationToken _) =>
            {
                if (q.RestrictToAppIds != null)
                {
                    return ([
                        new() { AppId = 10, Name = "Owned One", TagIds = [1716, 492] },
                        new() { AppId = 20, Name = "Owned Two", TagIds = [1716, 19] }
                    ], 2, 0);
                }

                return ([
                    new() { AppId = 999, Name = "Similar Hit", ReviewPercent = 95, ReviewCount = 12000, TagIds = [1716, 492] }
                ], 1, 0);
            });

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue, localCatalog: localRepo.Object);
        await vm.InitializeAsync();
        await vm.BuildSmartExploreTagsAsync();

        vm.CatalogPresets.Should().Contain(p => p.IsPersonalTag && p.TagId == 1716 && p.Label == "Roguelike");
        vm.CatalogPresets.Should().Contain(p => p.IsDiscover);

        await vm.DiscoverRandomTagAsync();
        vm.CatalogPresets.Should().Contain(p => p.IsSelected && p.TagId.HasValue);

        await vm.FindSimilarToGameAsync(g1);
        vm.HasSimilarFilter.Should().BeTrue();
        vm.CatalogItems.Should().ContainSingle(c => c.Name == "Similar Hit");
    }

    [Fact]
    public void BigPictureViewModel_AdaptiveMorph_DerivesContrastSafeAccent()
    {
        var darkTint = Color.FromRgb(28, 42, 74);
        var fallback = Color.FromRgb(0x1B, 0x90, 0xFF);
        var derived = BigPictureViewModel.DeriveContrastSafeAccent(darkTint, fallback);

        ColourMath.Contrast(derived, Color.FromRgb(0x12, 0x14, 0x1C)).Should().BeGreaterThanOrEqualTo(4.5);
    }

    [Fact]
    public async Task BigPictureViewModel_PertinentOnlyDetails_HidesMissingAndShowsPresentMetadata()
    {
        var minimalDir = Path.Combine(_dir, "minimal");
        var richDir = Path.Combine(_dir, "rich");
        Directory.CreateDirectory(minimalDir);
        Directory.CreateDirectory(richDir);

        var minimal = new GameInstance
        {
            Name = "Plain Game",
            AppId = 100,
            Origin = InstanceOrigin.DepotBox,
            Status = InstanceStatus.Ready,
            InstallPath = minimalDir,
            TotalPlayTime = TimeSpan.Zero,
            LastPlayedAt = null,
            EmulatorEnabled = false,
            DlcUnlockerInstalled = false
        };

        var rich = new GameInstance
        {
            Name = "Rich Steam Game",
            AppId = 200,
            Origin = InstanceOrigin.Steam,
            Status = InstanceStatus.Ready,
            InstallPath = richDir,
            TotalPlayTime = TimeSpan.FromMinutes(150),
            LastPlayedAt = DateTimeOffset.UtcNow.AddDays(-1),
            Engine = new EngineInfo { Id = "unreal-5", Name = "Unreal Engine 5", Type = EngineType.UnrealEngine },
            EmulatorEnabled = true,
            EmulatorId = "refix",
            InstalledEmulatorVersion = "2.4.1",
            DlcUnlockerInstalled = true,
            UnlockedDlcIds = [201, 202, 203]
        };

        var modManager = new Mock<IModManager>();
        modManager.SetupGet(m => m.Id).Returns("bepinex");
        modManager.Setup(m => m.GetInstalledModsAsync(rich, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new ModItem { Id = "m1", Name = "HD Textures", FilePath = Path.Combine(richDir, "m1.dll"), IsEnabled = true },
                new ModItem { Id = "m2", Name = "Disabled Mod", FilePath = Path.Combine(richDir, "m2.dll"), IsEnabled = false }
            ]);
        var modRegistry = new Mock<IModManagerRegistry>();
        modRegistry.Setup(r => r.GetManagerForInstance(rich)).Returns(modManager.Object);

        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([minimal, rich]);
        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue, modManagerRegistry: modRegistry.Object);
        await vm.InitializeAsync();

        vm.SelectedIndex = vm.Games.IndexOf(minimal);
        await Task.Delay(50);

        vm.HasImportedPlatform.Should().BeFalse();
        vm.HasPlayTime.Should().BeFalse();
        vm.HasLastPlayed.Should().BeFalse();
        vm.HasEngineInfo.Should().BeFalse();
        vm.HasEmulatorInfo.Should().BeFalse();
        vm.HasActiveDlcs.Should().BeFalse();
        vm.HasActiveMods.Should().BeFalse();

        vm.SelectedIndex = vm.Games.IndexOf(rich);
        await Task.Delay(120);

        vm.HasImportedPlatform.Should().BeTrue();
        vm.ImportedPlatformIconKey.Should().Be("IconSteam");
        vm.HasPlayTime.Should().BeTrue();
        vm.SelectedGamePlayTimeText.Should().Contain("2").And.Contain("5").And.EndWith("h");
        vm.HasLastPlayed.Should().BeTrue();
        vm.HasEngineInfo.Should().BeTrue();
        vm.SelectedGameEngineText.Should().Be("Unreal Engine 5");
        vm.HasEmulatorInfo.Should().BeTrue();
        vm.EmulatorInfoText.Should().Be("ReFix v2.4.1");
        vm.HasActiveDlcs.Should().BeTrue();
        vm.ActiveDlcsText.Should().Be("3");
        vm.HasActiveMods.Should().BeTrue();
        vm.ActiveModsText.Should().StartWith("1");
    }

    [Fact]
    public async Task BigPictureViewModel_BluLayouts_SwitchBetweenAllFivePacksLive()
    {
        var settingsPath = Path.Combine(_dir, "layout_settings.json");
        var settings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, settingsPath);
        var appearance = new AppearanceService(new Mock<IBluMembership>().Object, settings);
        using var layoutService = new PageLayoutService(settings, appearance);
        appearance.NotifyMembership(true);

        var mgr = new Mock<IInstanceManager>();
        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue);

        await layoutService.SetAsync(PageLayoutCatalog.BigPicture, "horizon");
        vm.IsHorizonLayout.Should().BeTrue();
        vm.UsesDualRings.Should().BeTrue();
        vm.UsesRightDrawer.Should().BeTrue();
        vm.ShowsTopJumpTabs.Should().BeTrue();
        vm.IsMorphRecentEnabled.Should().BeTrue();

        await layoutService.SetAsync(PageLayoutCatalog.BigPicture, "steam");
        vm.IsSteamLayout.Should().BeTrue();
        vm.UsesSingleRing.Should().BeTrue();
        vm.UsesCenterModal.Should().BeTrue();
        vm.ShowsTopJumpTabs.Should().BeTrue();
        vm.IsMorphRecentEnabled.Should().BeFalse();

        await layoutService.SetAsync(PageLayoutCatalog.BigPicture, "inline");
        vm.IsInlineLayout.Should().BeTrue();
        vm.ShowsHeroStage.Should().BeFalse();
        vm.UsesInlineShelfLayout.Should().BeTrue();
        vm.IsMorphRecentEnabled.Should().BeTrue();

        await layoutService.SetAsync(PageLayoutCatalog.BigPicture, "spotlight");
        vm.IsSpotlightLayout.Should().BeTrue();
        vm.UsesBottomSheet.Should().BeTrue();
        vm.ShowsTopJumpTabs.Should().BeFalse();

        await layoutService.SetAsync(PageLayoutCatalog.BigPicture, "dock");
        vm.IsDockLayout.Should().BeTrue();
        vm.UsesDualRings.Should().BeTrue();
    }

    [Fact]
    public void BigPictureWindow_ConstructsAndMeasuresWithoutXamlErrors()
    {
        StaTestHelper.Run(() =>
        {
            var settingsPath = Path.Combine(_dir, "win_layout_settings.json");
            var settings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, settingsPath);
            var appearance = new AppearanceService(new Mock<IBluMembership>().Object, settings);
            using var layoutService = new PageLayoutService(settings, appearance);
            appearance.NotifyMembership(true);

            var sampleGame = new GameInstance
            {
                Name = "Sample Game",
                AppId = 400,
                Origin = InstanceOrigin.Steam,
                Status = InstanceStatus.Ready,
                InstallPath = _dir,
                TotalPlayTime = TimeSpan.FromMinutes(90),
                LastPlayedAt = DateTimeOffset.UtcNow
            };
            var mgr = new Mock<IInstanceManager>();
            mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([sampleGame]);
            var launcher = new Mock<IGameLauncher>();
            var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);
            var bgTasks = new BackgroundTaskService(NullLogger<BackgroundTaskService>.Instance);
            var tcs = new TaskCompletionSource<bool>();

            queue.Queue.Add(new DownloadJobItem
            {
                Instance = sampleGame,
                JobStatus = DownloadJobStatus.Downloading,
                Percentage = 48.0,
                SpeedBytesPerSec = 5 * 1024 * 1024
            });
            bgTasks.QueueTask("Verifying", "Sample Task", async (p, ct) =>
            {
                p.Report(new BackgroundTaskProgress(65, "Checking"));
                await tcs.Task.WaitAsync(ct);
            });

            using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue, backgroundTasks: bgTasks);
            var win = new BlueStar.App.Views.BigPictureWindow(vm);
            win.Show();

            foreach (var variant in new[] { "horizon", "steam", "inline", "spotlight", "dock" })
            {
                Task.Run(() => layoutService.SetAsync(PageLayoutCatalog.BigPicture, variant)).GetAwaiter().GetResult();
                win.Measure(new System.Windows.Size(1920, 1080));
                win.Arrange(new System.Windows.Rect(0, 0, 1920, 1080));
                win.UpdateLayout();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
            }

            vm.AdaptiveWashColor = Color.FromArgb(114, 30, 140, 255);
            vm.AdaptiveAccentColor = Color.FromRgb(100, 180, 255);
            vm.AdaptiveOnAccentColor = Color.FromRgb(9, 9, 11);
            win.UpdateLayout();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);

            tcs.TrySetResult(true);
            win.Close();
        });
    }

    [Fact]
    public void GamepadInputService_HoldOneSecond_ReportsProgressAndFiresOnce()
    {
        using var gamepad = new GamepadInputService(NullLogger<GamepadInputService>.Instance);
        var progresses = new List<double>();
        int completedCount = 0;
        gamepad.BigPictureHoldProgressChanged += (_, p) => progresses.Add(p);
        gamepad.BigPictureHoldCompleted += (_, _) => completedCount++;

        gamepad.ProcessRawState(0x0400, 0, 0, 100); // Guide down -> start hold
        gamepad.IsControllerConnected.Should().BeTrue();
        gamepad.ProcessRawState(0x0400, 0, 0, 600); // 500ms -> 50%
        gamepad.ProcessRawState(0x0400, 0, 0, 1100); // 1000ms -> complete!
        gamepad.ProcessRawState(0x0400, 0, 0, 1300); // still held -> does not fire twice
        gamepad.ProcessRawState(0, 0, 0, 1400); // released -> reset to 0

        completedCount.Should().Be(1);
        progresses.Should().Contain(p => p >= 0.45 && p <= 0.55);
        progresses.Should().Contain(1.0);
        progresses[^1].Should().Be(0.0);
    }

    [Fact]
    public async Task BigPictureViewModel_InputModeSwitchCarouselAndSkeletons_WorkCleanly()
    {
        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        var gamepadMock = new Mock<IGamepadInputService>();
        gamepadMock.SetupGet(g => g.IsControllerConnected).Returns(false);

        var popList = new List<CatalogAppItem>();
        for (int i = 0; i < 15; i++)
        {
            popList.Add(new CatalogAppItem { AppId = (uint)(1000 + i), Name = $"Popular {i}", ReviewPercent = 90 });
        }

        var repo = new Mock<ILocalCatalogRepository>();
        repo.Setup(r => r.QueryAsync(It.IsAny<LocalCatalogQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalCatalogQuery q, CancellationToken _) =>
            {
                if (q.MinReleaseDateUtc.HasValue && q.Limit == 15) return (popList, 15, 0);
                return ([new CatalogAppItem { AppId = 9001, Name = "Regular Game" }], 1, 0);
            });

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue, gamepad: gamepadMock.Object, localCatalog: repo.Object);
        vm.IsGamepadMode.Should().BeFalse();
        vm.NavigationHints.Should().Contain(h => !h.IsGamepad && h.KeyCap == "Enter");

        gamepadMock.Raise(g => g.ConnectionChanged += null, gamepadMock.Object, true);
        await Task.Delay(30);
        vm.IsControllerConnected.Should().BeTrue();
        vm.IsGamepadMode.Should().BeTrue();
        vm.NavigationHints.Should().Contain(h => h.IsGamepad && h.KeyCap == "A");

        vm.NotifyKeyboardOrMouseInput();
        vm.IsGamepadMode.Should().BeFalse();

        await vm.InitializeAsync();
        vm.PopularNewItems.Should().HaveCount(15);
        vm.SelectedPopularNewIndex = 0;
        vm.ScrollPopularCarouselRight();
        vm.SelectedPopularNewIndex.Should().Be(3);
        vm.ScrollPopularCarouselLeft();
        vm.SelectedPopularNewIndex.Should().Be(0);
    }
}

internal static class BigPictureTestExtensions
{
    public static void UpdateOskAndTypeTestHelper(this BigPictureViewModel vm)
    {
        // Row 3 Col 2 is 'C'
        var key = vm.OskKeys[3 * 10 + 2];
        vm.ActivateOskKeyCommand.Execute(key);
    }
}
