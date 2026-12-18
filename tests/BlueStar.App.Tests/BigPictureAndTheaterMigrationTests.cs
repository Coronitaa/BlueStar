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
                if ((q.MinReleaseDateUtc.HasValue || q.SortBy == "released") && q.Limit <= 24)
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
    public void GamepadInputService_HoldOneSecond_ReportsProgressDrainAndFiresOnce()
    {
        using var gamepad = new GamepadInputService(NullLogger<GamepadInputService>.Instance);
        var progresses = new List<double>();
        int completedCount = 0;
        int activityCount = 0;
        gamepad.BigPictureHoldProgressChanged += (_, p) => progresses.Add(p);
        gamepad.BigPictureHoldCompleted += (_, _) => completedCount++;
        gamepad.InputActivityDetected += (_, _) => activityCount++;

        // Partial hold + early release drains smoothly back to 0 without launching
        gamepad.ProcessRawState(0x0020, 0, 0, 100); // Select/Back down -> start charge
        gamepad.IsControllerConnected.Should().BeTrue();
        gamepad.ProcessRawState(0x0020, 0, 0, 500); // +400ms -> ~0.42
        gamepad.ProcessRawState(0, 0, 0, 620);      // released -> partial drain
        gamepad.ProcessRawState(0, 0, 0, 1100);     // fully drained to 0.0
        completedCount.Should().Be(0);
        progresses[^1].Should().Be(0.0);

        // Idle state must NEVER raise InputActivityDetected (prevents keyboard/gamepad flicker)
        int idleActivity = 0;
        gamepad.InputActivityDetected += (_, _) => idleActivity++;
        gamepad.ProcessRawState(0, 0, 0, 10);
        gamepad.ProcessRawState(0, 1200, -1200, 30);
        idleActivity.Should().Be(0);

        // Full 1000ms hold fires completion once using documented Select (0x0020)
        gamepad.ProcessRawState(0x0020, 0, 0, 2000); // Select down -> start hold
        gamepad.ProcessRawState(0x0020, 0, 0, 2500); // 500ms -> ~52%
        gamepad.ProcessRawState(0x0020, 0, 0, 3000); // 1000ms -> complete!
        gamepad.ProcessRawState(0x0020, 0, 0, 3200); // still held -> does not fire twice
        gamepad.ProcessRawState(0, 0, 0, 3700);      // released + drained -> 0

        completedCount.Should().Be(1);
        activityCount.Should().BeGreaterThan(0);
        progresses.Should().Contain(p => p >= 0.45 && p <= 0.56);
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
        for (int i = 0; i < 24; i++)
        {
            popList.Add(new CatalogAppItem { AppId = (uint)(1000 + i), Name = $"Popular {i}", ReviewPercent = 90 });
        }

        var repo = new Mock<ILocalCatalogRepository>();
        repo.Setup(r => r.QueryAsync(It.IsAny<LocalCatalogQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalCatalogQuery q, CancellationToken _) =>
            {
                if (q.MinReleaseDateUtc.HasValue && q.Limit == 24) return (popList, 24, 0);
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
        vm.NavigationHints.Should().Contain(h => !h.IsGamepad && h.KeyCap == "Enter");

        // Any genuine stick/button input immediately switches back to Gamepad hints
        gamepadMock.Raise(g => g.InputActivityDetected += null, gamepadMock.Object, EventArgs.Empty);
        await Task.Delay(30);
        vm.IsGamepadMode.Should().BeTrue();
        vm.NavigationHints.Should().Contain(h => h.IsGamepad && h.KeyCap == "A");

        await vm.InitializeAsync();
        vm.PopularNewItems.Should().HaveCount(24);
        vm.PopularNewCarouselColumns.Should().Be(8);
        vm.SelectedPopularNewIndex = 0;
        vm.MoveDown();
        vm.SelectedPopularNewIndex.Should().Be(8);
        vm.MoveDown();
        vm.SelectedPopularNewIndex.Should().Be(16);
        vm.MoveDown();
        vm.ActiveFocusZone.Should().Be("Catalog");
        vm.MoveUp();
        vm.ActiveFocusZone.Should().Be("PopularNew");
        vm.ScrollPopularCarouselRight();
        vm.SelectedPopularNewIndex.Should().Be(3);
        vm.ScrollPopularCarouselLeft();
        vm.SelectedPopularNewIndex.Should().Be(0);
    }

    [Fact]
    public async Task BigPictureViewModel_PowerMenu_BackSettingsExitAndHoldToShutdown()
    {
        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        int exitCount = 0;
        int settingsCount = 0;
        int shutdownCount = 0;

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue);
        vm.OnExitRequested = () => exitCount++;
        vm.OnOpenDesktopSettingsRequested = () => settingsCount++;
        vm.OnShutdownPcRequested = () => shutdownCount++;
        await vm.InitializeAsync();

        // Top-level BackOrExit opens Steam-style PowerMenu with semantic tones instead of abruptly exiting
        vm.BackOrExit();
        vm.IsPowerMenuOpen.Should().BeTrue();
        vm.IsPowerMenuListVisible.Should().BeTrue();
        exitCount.Should().Be(0);
        vm.PowerMenuActions.Select(a => a.Id).Should().ContainInOrder("back", "settings", "exit", "shutdown");
        vm.PowerMenuActions.Select(a => a.Tone).Should().ContainInOrder("Accent", "Info", "Warning", "Danger");

        // Selecting shutdown opens Hold-to-Confirm panel without calling OnShutdownPcRequested yet
        vm.ExecutePowerMenuActionById("shutdown");
        vm.IsShutdownConfirmOpen.Should().BeTrue();
        vm.IsPowerMenuListVisible.Should().BeFalse();
        shutdownCount.Should().Be(0);

        // Partial hold (600ms) charges > 35%, releasing early drains back without triggering shutdown
        vm.SetShutdownHoldActive(true);
        vm.StepShutdownHold(600).Should().BeFalse();
        vm.ShutdownHoldProgress.Should().BeInRange(35.0, 45.0);
        vm.HasShutdownHoldProgress.Should().BeTrue();
        shutdownCount.Should().Be(0);
        vm.SetShutdownHoldActive(false);
        vm.StepShutdownHold(200).Should().BeFalse();
        vm.ShutdownHoldProgress.Should().Be(0.0);

        // Esc / Back while hold confirm is open returns to PowerMenu list first
        vm.BackOrExit();
        vm.IsShutdownConfirmOpen.Should().BeFalse();
        vm.IsPowerMenuListVisible.Should().BeTrue();
        vm.BackOrExit();
        vm.IsPowerMenuOpen.Should().BeFalse();

        // Full 1500ms hold fires OnShutdownPcRequested once and closes PowerMenu
        vm.OpenPowerMenu();
        vm.ExecutePowerMenuActionById("shutdown");
        vm.SetShutdownHoldActive(true);
        vm.StepShutdownHold(750).Should().BeFalse();
        vm.StepShutdownHold(800).Should().BeTrue();
        shutdownCount.Should().Be(1);
        vm.IsPowerMenuOpen.Should().BeFalse();

        // Settings and Exit actions invoke their respective host callbacks
        vm.OpenPowerMenu();
        vm.ExecutePowerMenuActionById("settings");
        settingsCount.Should().Be(1);
        vm.IsPowerMenuOpen.Should().BeFalse();

        vm.OpenPowerMenu();
        vm.ExecutePowerMenuActionById("exit");
        exitCount.Should().Be(1);
        vm.IsPowerMenuOpen.Should().BeFalse();
    }

    [Fact]
    public void GamepadInputService_PlayStationClassificationAndDualSenseMapping_WorksAndFiresRelease()
    {
        GamepadInputService.ClassifyController(0x054C, 0x0CE6, "Wireless Controller")
            .Should().Be(GamepadControllerType.PlayStation);
        GamepadInputService.ClassifyController(0, 0, "DualSense Wireless Controller")
            .Should().Be(GamepadControllerType.PlayStation);
        GamepadInputService.ClassifyController(0x045E, 0x02EA, "Xbox Wireless Controller")
            .Should().Be(GamepadControllerType.Xbox);

        // Sony DualSense HID bits: Cross=bit1, Circle=bit2, Square=bit0, Triangle=bit3, Create=bit8, Options=bit9
        uint psButtons = (1u << 1) | (1u << 4) | (1u << 8) | (1u << 9);
        GamepadInputService.MapWinMmState(
            0x054C, 0x0CE6, "DualSense Wireless Controller",
            psButtons, 0xFFFF,
            32767, 0, 65535,
            32767, 0, 65535,
            32767, 0, 65535,
            32767, 0, 65535,
            out ushort xButtons, out _, out _, out _, out _, out _, out _, out var ctype).Should().BeTrue();

        ctype.Should().Be(GamepadControllerType.PlayStation);
        (xButtons & 0x1000).Should().NotBe(0); // Cross -> A
        (xButtons & 0x0100).Should().NotBe(0); // L1 -> LeftShoulder
        (xButtons & 0x0020).Should().NotBe(0); // Create -> Back
        (xButtons & 0x0010).Should().NotBe(0); // Options -> Start

        using var svc = new GamepadInputService();
        var pressed = new List<GamepadButton>();
        var released = new List<GamepadButton>();
        svc.ButtonPressed += (_, e) => pressed.Add(e.Button);
        svc.ButtonReleased += (_, e) => released.Add(e.Button);

        svc.ProcessRawState(0x1000, 0, 0, 100);
        svc.IsButtonDown(GamepadButton.A).Should().BeTrue();
        svc.ProcessRawState(0, 0, 0, 130);
        svc.IsButtonDown(GamepadButton.A).Should().BeFalse();

        pressed.Should().Contain(GamepadButton.A);
        released.Should().Contain(GamepadButton.A);
    }

    [Fact]
    public async Task BigPictureViewModel_HintColors_ReflectXboxPlayStationAndKeyboardModes()
    {
        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var launcher = new Mock<IGameLauncher>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);

        var gamepadMock = new Mock<IGamepadInputService>();
        gamepadMock.SetupGet(g => g.IsControllerConnected).Returns(true);
        gamepadMock.SetupGet(g => g.ActiveControllerType).Returns(GamepadControllerType.Xbox);

        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue, gamepad: gamepadMock.Object);
        await vm.InitializeAsync();

        // Keyboard hints use semantic colored badges
        vm.NotifyKeyboardOrMouseInput();
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "Enter" && h.BadgeBorderHex == "#3B82F6");
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "Esc" && h.BadgeBorderHex == "#EF4444");

        // Xbox hints use green A, red B, blue X, yellow Y
        gamepadMock.Raise(g => g.InputActivityDetected += null, gamepadMock.Object, EventArgs.Empty);
        await Task.Delay(30);
        vm.IsGamepadMode.Should().BeTrue();
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "A" && h.BadgeBgHex == "#15803D" && h.IsCircular);
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "B" && h.BadgeBgHex == "#B91C1C" && h.IsCircular);
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "X" && h.BadgeBgHex == "#1D4ED8" && h.IsCircular);
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "Y" && h.BadgeBgHex == "#B45309" && h.IsCircular);

        // Switching to PlayStation controller updates glyphs & Sony button colors immediately
        gamepadMock.Raise(g => g.ControllerTypeChanged += null, gamepadMock.Object, GamepadControllerType.PlayStation);
        await Task.Delay(30);
        vm.IsPlayStationController.Should().BeTrue();
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "✕" && h.BadgeFgHex == "#7DD3FC" && h.IsCircular);
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "○" && h.BadgeFgHex == "#FCA5A5" && h.IsCircular);
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "□" && h.BadgeFgHex == "#F5D0FE" && h.IsCircular);
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "△" && h.BadgeFgHex == "#6EE7B7" && h.IsCircular);
        vm.NavigationHints.Should().Contain(h => h.KeyCap == "Create");
    }

    [Fact]
    public async Task BigPictureViewModel_PlayFeedbackAndRunningState_TogglesPlayLaunchingStopCleanly()
    {
        var game = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Co-op Runner",
            AppId = 480,
            InstallPath = _dir,
            Status = InstanceStatus.Ready
        };

        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([game]);

        bool running = false;
        var launchStarted = new TaskCompletionSource<bool>();
        var releaseLaunch = new TaskCompletionSource<GameLaunchResult>();

        var launcher = new Mock<IGameLauncher>();
        launcher.Setup(l => l.IsRunning(game.Id)).Returns(() => running);
        launcher.Setup(l => l.LaunchAsync(game, null, It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                launchStarted.TrySetResult(true);
                return await releaseLaunch.Task;
            });
        launcher.Setup(l => l.KillAsync(game.Id))
            .ReturnsAsync(() =>
            {
                running = false;
                launcher.Raise(l => l.RunningStateChanged += null, launcher.Object, (game.Id, false));
                return true;
            });

        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance);
        using var vm = new BigPictureViewModel(mgr.Object, launcher.Object, queue);
        await vm.InitializeAsync();

        vm.IsSelectedGameRunning.Should().BeFalse();
        vm.IsSelectedGameLaunching.Should().BeFalse();
        vm.SelectedGamePlayIconKey.Should().Be("IconPlay");

        // Trigger Play -> enters Launching feedback while launch is in flight
        var launchTask = vm.LaunchSelectedAsync();
        await launchStarted.Task;
        vm.IsSelectedGameLaunching.Should().BeTrue();
        vm.IsPlayActionEnabled.Should().BeFalse();
        vm.PlayFeedbackState.Should().Be("Launching");
        vm.SelectedGamePlayIconKey.Should().Be("IconRefresh");

        running = true;
        releaseLaunch.SetResult(new GameLaunchResult(true, "Launched"));
        await launchTask;

        vm.IsSelectedGameLaunching.Should().BeFalse();
        vm.IsSelectedGameRunning.Should().BeTrue();
        vm.PlayFeedbackState.Should().Be("Running");
        vm.SelectedGamePlayIconKey.Should().Be("IconStop");

        // Instance drawer reflects Danger Stop tone while running
        vm.OpenInstanceDrawer();
        vm.InstanceActions[0].Id.Should().Be("play");
        vm.InstanceActions[0].Tone.Should().Be("Danger");
        vm.InstanceActions[0].IconKey.Should().Be("IconStop");

        // Executing Play/Stop again stops the process and restores Success Play state
        await vm.LaunchSelectedAsync();
        vm.IsSelectedGameRunning.Should().BeFalse();
        vm.PlayFeedbackState.Should().Be("Idle");
        vm.SelectedGamePlayIconKey.Should().Be("IconPlay");
        launcher.Verify(l => l.KillAsync(game.Id), Times.Once);
    }

    [Fact]
    public async Task InstanceDetailViewModel_EmulatorInstallWithStaleRunningStatus_DoesNotFlipPlayToStop()
    {
        var inst = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Emulator Test Game",
            AppId = 480,
            InstallPath = _dir,
            Status = InstanceStatus.Running // Stale Running state persisted from an unclean exit
        };

        var currentStored = inst;
        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetByIdAsync(inst.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => currentStored);
        mgr.Setup(m => m.UpdateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameInstance g, CancellationToken _) => { currentStored = g; return g; });

        var launcher = new Mock<IGameLauncher>();
        launcher.Setup(l => l.IsRunning(inst.Id)).Returns(false);

        var dlc = new Mock<IDlcInstaller>();
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance, mgr.Object, new Mock<INotificationService>().Object);
        var settings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, Path.Combine(_dir, "settings.json"));

        var vm = new InstanceDetailViewModel(
            mgr.Object,
            dlc.Object,
            queue,
            settings,
            new Mock<IEngineDetector>().Object,
            new Mock<IModManagerRegistry>().Object,
            new Mock<IBepInExService>().Object,
            new Mock<IWorkshopService>().Object,
            new Mock<IEmulatorRegistry>().Object,
            new Mock<IEmulatorRatingService>().Object,
            launcher.Object,
            NullLogger<InstanceDetailViewModel>.Instance);

        vm.Instance = inst;
        vm.IsGameRunning = false;

        // Simulate emulator lifecycle save normalizing stale Running -> Ready and firing InstancesChanged
        var lifecycle = new EmulatorLifecycleService(
            dlc.Object,
            NullLogger<EmulatorLifecycleService>.Instance,
            mgr.Object,
            (_, _, _, _) => Task.FromResult(true));

        var ok = await lifecycle.DeployOrUpdateEmulatorWithDlcPreservationAsync(inst, "refix_online_lan");
        ok.Should().BeTrue();
        currentStored.Status.Should().Be(InstanceStatus.Ready);

        // Even if storage had still returned Running, InstancesChanged must never set IsGameRunning=true when _gameLauncher.IsRunning is false
        currentStored = inst with { EmulatorEnabled = true, EmulatorId = "refix_online_lan", Status = InstanceStatus.Running };
        mgr.Raise(m => m.InstancesChanged += null, mgr.Object, EventArgs.Empty);
        await Task.Delay(50);

        vm.IsGameRunning.Should().BeFalse();
        vm.Instance?.Status.Should().Be(InstanceStatus.Ready);
    }

    [Fact]
    public void GamepadInputService_AnalogHysteresis_DisconnectReset_AndWinMmCapsGuard()
    {
        using var svc = new GamepadInputService();
        int presses = 0;
        int releases = 0;
        svc.ButtonPressed += (_, e) => { if (e.Button == GamepadButton.DPadRight) presses++; };
        svc.ButtonReleased += (_, e) => { if (e.Button == GamepadButton.DPadRight) releases++; };

        // Moderate drift (14000) below 18000 engage threshold must NOT trigger navigation
        svc.ProcessRawState(0, thumbLx: 14000, thumbLy: 0, nowMs: 100);
        presses.Should().Be(0);

        // Deliberate deflection (19000) engages, 13000 stays held via hysteresis, 10000 releases cleanly
        svc.ProcessRawState(0, thumbLx: 19000, thumbLy: 0, nowMs: 200);
        svc.IsButtonDown(GamepadButton.DPadRight).Should().BeTrue();
        presses.Should().Be(1);

        svc.ProcessRawState(0, thumbLx: 13000, thumbLy: 0, nowMs: 250);
        svc.IsButtonDown(GamepadButton.DPadRight).Should().BeTrue();

        svc.ProcessRawState(0, thumbLx: 10000, thumbLy: 0, nowMs: 300);
        svc.IsButtonDown(GamepadButton.DPadRight).Should().BeFalse();
        releases.Should().Be(1);

        // If held while disconnected/stopped, Stop() releases held buttons cleanly
        svc.ProcessRawState(0, thumbLx: 22000, thumbLy: 0, nowMs: 400);
        svc.IsButtonDown(GamepadButton.DPadRight).Should().BeTrue();
        svc.Stop();
        svc.IsButtonDown(GamepadButton.DPadRight).Should().BeFalse();
        releases.Should().Be(2);

        // Unsupported WinMM axes (wCaps == 0) reporting 0 must never produce phantom Rx/Ry deflection or DPadUp
        GamepadInputService.MapWinMmState(
            vendorId: 0x054C, productId: 0x0CE6, productName: "DualSense",
            dwButtons: 0, dwPov: 0, wCaps: 0,
            x: 32768, xmin: 0, xmax: 65535,
            y: 32768, ymin: 0, ymax: 65535,
            z: 0, zmin: 0, zmax: 65535,
            r: 0, rmin: 0, rmax: 65535,
            out var wButtons, out _, out _, out var wRx, out var wRy, out _, out _, out _);
        wRx.Should().Be(0);
        wRy.Should().Be(0);
        wButtons.Should().Be(0);
    }

    [Fact]
    public async Task BigPictureViewModel_RepeatGamepadNavStopsAtRecentBoundary_AndIgnoresInactiveWindow()
    {
        var games = Enumerable.Range(0, 4).Select(i => new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = $"Recent Game {i}",
            InstallPath = _dir,
            LastPlayedAt = DateTimeOffset.UtcNow.AddMinutes(-i),
            Status = InstanceStatus.Ready
        }).ToList();

        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(games);
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance, mgr.Object, new Mock<INotificationService>().Object);
        var gamepad = new Mock<IGamepadInputService>();

        using var vm = new BigPictureViewModel(
            mgr.Object,
            new Mock<IGameLauncher>().Object,
            queue,
            gamepad: gamepad.Object);

        await vm.InitializeAsync();
        vm.ActiveFocusZone.Should().Be("Recent");
        vm.SelectedRecentIndex.Should().Be(0);

        // Hold-repeat right moves across items and stops cleanly at the last Recent card (no infinite wrap loop)
        for (int i = 0; i < 8; i++)
        {
            gamepad.Raise(g => g.ButtonPressed += null, gamepad.Object, new GamepadButtonEventArgs(GamepadButton.DPadRight, isRepeat: true));
        }
        vm.SelectedRecentIndex.Should().Be(3);

        // Fresh non-repeat press wraps intentionally, then inactive window ignores input completely
        gamepad.Raise(g => g.ButtonPressed += null, gamepad.Object, new GamepadButtonEventArgs(GamepadButton.DPadRight, isRepeat: false));
        vm.SelectedRecentIndex.Should().Be(0);

        vm.IsWindowActive = false;
        gamepad.Raise(g => g.ButtonPressed += null, gamepad.Object, new GamepadButtonEventArgs(GamepadButton.DPadRight, isRepeat: false));
        vm.SelectedRecentIndex.Should().Be(0);
    }

    [Fact]
    public async Task BigPictureViewModel_OpenContextDrawer_SwitchesBetweenInstanceAndExploreFilters()
    {
        var game = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Context Test Game",
            AppId = 480,
            InstallPath = _dir,
            Status = InstanceStatus.Ready
        };

        var mgr = new Mock<IInstanceManager>();
        mgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([game]);
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance, mgr.Object, new Mock<INotificationService>().Object);

        using var vm = new BigPictureViewModel(mgr.Object, new Mock<IGameLauncher>().Object, queue);
        await vm.InitializeAsync();

        // Owned Recent focus -> OpenContextDrawer opens Instance drawer
        vm.ActiveFocusZone.Should().Be("Recent");
        vm.OpenContextDrawer();
        vm.IsInstanceDrawerOpen.Should().BeTrue();
        vm.IsExploreFilterDrawerOpen.Should().BeFalse();
        vm.CloseOverlay();

        // Move to Explore -> OpenContextDrawer opens Explore Filter drawer with categories & tags
        vm.SelectSection("Explore");
        vm.ActiveFocusIsOwned.Should().BeFalse();
        vm.OpenContextDrawer();
        vm.IsExploreFilterDrawerOpen.Should().BeTrue();
        vm.IsInstanceDrawerOpen.Should().BeFalse();
        vm.ExploreCategoryOptions.Should().NotBeEmpty();

        var tagOption = vm.ExploreTagOptions.FirstOrDefault();
        if (tagOption is not null)
        {
            await vm.ToggleExploreFilterItemAsync(tagOption);
            vm.HasActiveExploreFilters.Should().BeTrue();
            vm.ActiveExploreFilterCount.Should().BeGreaterThanOrEqualTo(1);
            await vm.ClearExploreFiltersAsync();
            vm.HasActiveExploreFilters.Should().BeFalse();
            vm.ActiveExploreFilterCount.Should().Be(0);
        }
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
