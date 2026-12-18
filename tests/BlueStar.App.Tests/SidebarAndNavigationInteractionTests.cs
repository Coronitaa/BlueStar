using System;
using System.IO;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

public class SidebarAndNavigationInteractionTests
{
    private static void RunOnStaThread(Action action) => StaTestHelper.Run(action);

    private static (MainViewModel MainVm, HomeViewModel HomeVm) CreateTestViewModels()
    {
        var mockDownloadProvider = new Mock<IDownloadProvider>();
        var mockInstanceManager = new Mock<IInstanceManager>();
        mockInstanceManager.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameInstance>());

        var mockNotifications = new Mock<INotificationService>();
        var downloadQueueManager = new DownloadQueueManager(
            mockDownloadProvider.Object,
            NullLogger<DownloadQueueManager>.Instance,
            mockInstanceManager.Object,
            mockNotifications.Object);

        var mockSteamStatus = new Mock<ISteamStatusService>();
        mockSteamStatus.SetupGet(s => s.CurrentStatus).Returns(new SteamStatus(false, null, null, null));

        var mockUpdateService = new Mock<IUpdateService>();

        var taskCollection = new ObservableCollection<BackgroundTaskItem>();
        var mockBackgroundTaskService = new Mock<IBackgroundTaskService>();
        mockBackgroundTaskService.SetupGet(b => b.Tasks).Returns(new ReadOnlyObservableCollection<BackgroundTaskItem>(taskCollection));

        var mockApiClient = new Mock<IDepotBoxApiClient>();
        var mockArchiveParser = new Mock<IDepotBoxArchiveParser>();
        var mockEngineDetector = new Mock<IEngineDetector>();
        var mockGameLauncher = new Mock<IGameLauncher>();

        // Build DI container for App.Services
        var services = new ServiceCollection();

        var homeVm = new HomeViewModel(
            mockInstanceManager.Object,
            downloadQueueManager,
            mockGameLauncher.Object,
            mockApiClient.Object,
            mockArchiveParser.Object,
            mockEngineDetector.Object,
            NullLogger<HomeViewModel>.Instance,
            notificationService: mockNotifications.Object);

        services.AddSingleton(homeVm);
        services.AddTransient<LibraryViewModel>(_ => new LibraryViewModel(
            mockInstanceManager.Object,
            mockArchiveParser.Object,
            mockEngineDetector.Object,
            mockGameLauncher.Object,
            NullLogger<LibraryViewModel>.Instance));
        services.AddTransient<InstanceDetailViewModel>(_ => new InstanceDetailViewModel(
            mockInstanceManager.Object,
            new Mock<IDlcInstaller>().Object,
            downloadQueueManager,
            new BlueStar.Infrastructure.Storage.AppSettingsService(NullLogger<BlueStar.Infrastructure.Storage.AppSettingsService>.Instance),
            mockEngineDetector.Object,
            new Mock<IModManagerRegistry>().Object,
            new Mock<IBepInExService>().Object,
            new Mock<IWorkshopService>().Object,
            new Mock<IEmulatorRegistry>().Object,
            new Mock<IEmulatorRatingService>().Object,
            mockGameLauncher.Object,
            NullLogger<InstanceDetailViewModel>.Instance));
        services.AddTransient<BrowseViewModel>(_ => new BrowseViewModel(
            mockApiClient.Object,
            mockInstanceManager.Object,
            mockArchiveParser.Object,
            mockEngineDetector.Object,
            NullLogger<BrowseViewModel>.Instance));
        services.AddTransient<DownloadsViewModel>(_ => new DownloadsViewModel(
            downloadQueueManager,
            mockInstanceManager.Object));
        var mockLocalization = new Mock<ILocalizationService>();
        mockLocalization.Setup(l => l.CurrentLanguage).Returns("en");
        mockLocalization.Setup(l => l.GetString(It.IsAny<string>(), It.IsAny<string>())).Returns<string, string>((_, def) => def);

        services.AddTransient<SettingsViewModel>(_ => new SettingsViewModel(
            new Mock<IDepotBoxAuthService>().Object,
            mockApiClient.Object,
            mockNotifications.Object,
            new BlueStar.Infrastructure.Storage.AppSettingsService(NullLogger<BlueStar.Infrastructure.Storage.AppSettingsService>.Instance),
            mockLocalization.Object,
            NullLogger<SettingsViewModel>.Instance,
            prerequisiteService: null,
            debugLogService: new Mock<IDebugLogService>().Object));
        services.AddTransient<AboutViewModel>();

        var sp = services.BuildServiceProvider();
        App.SetTestServices(sp);

        var mainVm = new MainViewModel(
            downloadQueueManager,
            mockSteamStatus.Object,
            mockNotifications.Object,
            mockUpdateService.Object,
            mockInstanceManager.Object,
            mockBackgroundTaskService.Object,
            gameLauncher: mockGameLauncher.Object,
            apiClient: mockApiClient.Object);

        return (mainVm, homeVm);
    }

    [Fact]
    public void SidebarImportToggle_TogglesIsSidebarImportMenuOpen()
    {
        RunOnStaThread(() =>
        {
            var (mainVm, _) = CreateTestViewModels();
            Assert.False(mainVm.IsSidebarImportMenuOpen);

            mainVm.ToggleSidebarImportMenuCommand.Execute(null);
            Assert.True(mainVm.IsSidebarImportMenuOpen);

            mainVm.ToggleSidebarImportMenuCommand.Execute(null);
            Assert.False(mainVm.IsSidebarImportMenuOpen);

            mainVm.IsSidebarImportMenuOpen = true;
            mainVm.CloseSidebarImportMenuCommand.Execute(null);
            Assert.False(mainVm.IsSidebarImportMenuOpen);
        });
    }

    [Fact]
    public void HomeImportToggle_TogglesIsImportMenuOpen()
    {
        RunOnStaThread(() =>
        {
            var (_, homeVm) = CreateTestViewModels();
            Assert.False(homeVm.IsImportMenuOpen);

            homeVm.ToggleImportMenuCommand.Execute(null);
            Assert.True(homeVm.IsImportMenuOpen);

            homeVm.ToggleImportMenuCommand.Execute(null);
            Assert.False(homeVm.IsImportMenuOpen);
        });
    }

    [Fact]
    public void SidebarImportZip_OpensModalOnHomeViewModel_WithoutNavigatingAwayFromActiveTab()
    {
        RunOnStaThread(() =>
        {
            var (mainVm, homeVm) = CreateTestViewModels();

            // Simulate user being on Library tab
            mainVm.Navigate("Library");
            Assert.Equal("Library", mainVm.SelectedNavigation);

            mainVm.IsSidebarImportMenuOpen = true;

            // Trigger ZIP import from Sidebar "+"
            mainVm.SidebarImportZipCommand.Execute(null);

            // Active tab and navigation must remain Library!
            Assert.Equal("Library", mainVm.SelectedNavigation);
            Assert.False(mainVm.IsSidebarImportMenuOpen);

            // Modal must be open on HomeViewModel
            Assert.True(homeVm.IsZipImportModalOpen);
        });
    }

    [Fact]
    public void SidebarImportFolder_OpensModalOnHomeViewModel_WithoutNavigatingAwayFromActiveTab()
    {
        RunOnStaThread(() =>
        {
            var (mainVm, homeVm) = CreateTestViewModels();

            // Simulate user being on Library tab
            mainVm.Navigate("Library");
            Assert.Equal("Library", mainVm.SelectedNavigation);

            mainVm.IsSidebarImportMenuOpen = true;

            // Trigger Folder import from Sidebar "+"
            mainVm.SidebarImportFolderCommand.Execute(null);

            // Active tab and navigation must remain Library!
            Assert.Equal("Library", mainVm.SelectedNavigation);
            Assert.False(mainVm.IsSidebarImportMenuOpen);

            // Modal must be open on HomeViewModel
            Assert.True(homeVm.IsFolderImportModalOpen);
        });
    }

    [Fact]
    public void SelectedRecentInstanceId_TracksActiveInstance_AndSynchronizesWithNavigation()
    {
        RunOnStaThread(() =>
        {
            var (mainVm, _) = CreateTestViewModels();
            var instanceId = Guid.NewGuid();
            var testInstance = new GameInstance
            {
                Id = instanceId,
                Name = "Test Game",
                AppId = 12345,
                InstallPath = @"C:\Games\Test"
            };

            // Initially on Home, no instance selected
            Assert.Null(mainVm.SelectedRecentInstanceId);

            // Open instance detail
            mainVm.OpenInstanceDetail(testInstance);
            Assert.Equal(instanceId, mainVm.SelectedRecentInstanceId);
            Assert.Equal("Test Game", mainVm.CurrentInstanceTitle);

            // Navigate to Library
            mainVm.Navigate("Library");
            Assert.Null(mainVm.SelectedRecentInstanceId);
            Assert.Null(mainVm.CurrentInstanceTitle);

            // Go back in history -> should restore InstanceDetail selection!
            Assert.True(mainVm.CanGoBack);
            mainVm.GoBackCommand.Execute(null);
            Assert.Equal(instanceId, mainVm.SelectedRecentInstanceId);
            Assert.Equal("Test Game", mainVm.CurrentInstanceTitle);

            // Go forward in history -> should clear selection again!
            Assert.True(mainVm.CanGoForward);
            mainVm.GoForwardCommand.Execute(null);
            Assert.Null(mainVm.SelectedRecentInstanceId);
        });
    }

    [Fact]
    public void NavigationStressTest_MultipleTabSwitchesAndMouseBackForward_MemoryRemainsStable()
    {
        RunOnStaThread(() =>
        {
            var (mainVm, _) = CreateTestViewModels();
            var testInstance = new GameInstance
            {
                Id = Guid.NewGuid(),
                Name = "Stress Test Game",
                AppId = 730,
                InstallPath = @"C:\Games\Test"
            };

            // Initial baseline
            mainVm.Navigate("Home");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long initialMemory = GC.GetTotalMemory(true);

            // Simulate rapid tab switching and mouse 4 & 5 forward/back 50 times
            string[] tabs = ["Library", "Browse", "Downloads", "Settings", "About", "Home"];
            for (int i = 0; i < 50; i++)
            {
                var tab = tabs[i % tabs.Length];
                mainVm.Navigate(tab);

                if (i % 5 == 0)
                {
                    mainVm.OpenInstanceDetail(testInstance);
                }

                // Simulate mouse button 4 (GoBack)
                if (mainVm.CanGoBack && (i % 2 == 0))
                {
                    mainVm.GoBack();
                }

                // Simulate mouse button 5 (GoForward)
                if (mainVm.CanGoForward && (i % 3 == 0))
                {
                    mainVm.GoForward();
                }
            }

            // Return to Home
            mainVm.Navigate("Home");

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long finalMemory = GC.GetTotalMemory(true);

            long deltaMb = (finalMemory - initialMemory) / (1024 * 1024);
            // Delta must be small (under 15 MB) after 50 intense tab switches and back/forward navigations
            Assert.True(deltaMb < 15, $"Memory increased by {deltaMb} MB across 50 tab switches and back/forward navigations.");
        });
    }

    [Fact]
    public void SwitchingInstances_SynchronouslyResetsInstanceDetailState_AndPreventsModalAndBannerDesync()
    {
        RunOnStaThread(() =>
        {
            var (mainVm, _) = CreateTestViewModels();
            var instanceA = new GameInstance
            {
                Id = Guid.NewGuid(),
                Name = "Game Alpha",
                AppId = 100,
                InstallPath = @"C:\Games\GameAlpha"
            };
            var instanceB = new GameInstance
            {
                Id = Guid.NewGuid(),
                Name = "Game Beta",
                AppId = 200,
                InstallPath = @"C:\Games\GameBeta"
            };

            // 1. Open Game A
            mainVm.OpenInstanceDetail(instanceA);
            Assert.Equal(instanceA.Id, mainVm.SelectedRecentInstanceId);
            Assert.Equal("Game Alpha", mainVm.CurrentInstanceTitle);
            Assert.NotNull(mainVm.CurrentView);

            // Access ViewModel and simulate opening install modal
            var idvm = mainVm.CurrentView.DataContext as InstanceDetailViewModel;
            Assert.NotNull(idvm);
            Assert.Equal("Game Alpha", idvm.InstallModalGameTitle);
            idvm.IsInstallModalOpen = true;

            // 2. Open Game B -> must reset modal state synchronously
            mainVm.OpenInstanceDetail(instanceB);
            Assert.Equal(instanceB.Id, mainVm.SelectedRecentInstanceId);
            Assert.Equal("Game Beta", mainVm.CurrentInstanceTitle);
            Assert.Equal("Game Beta", idvm.InstallModalGameTitle);
            Assert.False(idvm.IsInstallModalOpen);

            // 3. Navigate back to Game A
            Assert.True(mainVm.CanGoBack);
            mainVm.GoBackCommand.Execute(null);
            Assert.Equal(instanceA.Id, mainVm.SelectedRecentInstanceId);
            Assert.Equal("Game Alpha", mainVm.CurrentInstanceTitle);
            Assert.Equal("Game Alpha", idvm.InstallModalGameTitle);
            Assert.False(idvm.IsInstallModalOpen);

            // 4. Navigate forward to Game B
            Assert.True(mainVm.CanGoForward);
            mainVm.GoForwardCommand.Execute(null);
            Assert.Equal(instanceB.Id, mainVm.SelectedRecentInstanceId);
            Assert.Equal("Game Beta", mainVm.CurrentInstanceTitle);
            Assert.Equal("Game Beta", idvm.InstallModalGameTitle);
        });
    }

    [Fact]
    public async Task DepotBoxMigration_AppSettingsService_AutomaticallyMigratesLegacyDomain()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempFile, "{\"defaultApiUrl\": \"https://depotbox.org\"}");
            var settings = new BlueStar.Infrastructure.Storage.AppSettingsService(
                NullLogger<BlueStar.Infrastructure.Storage.AppSettingsService>.Instance,
                settingsPath: tempFile);

            Assert.Equal("https://depotbox.lol", settings.DefaultApiUrl);

            var savedJson = await File.ReadAllTextAsync(tempFile);
            Assert.Contains("https://depotbox.lol", savedJson);
            Assert.DoesNotContain("https://depotbox.org", savedJson);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void MainViewModel_BigPictureCue_ShowsHomeWithoutGamepadAndSelectOrCreateWithGamepad_AndKeyboardHomeHoldWorks()
    {
        RunOnStaThread(() =>
        {
            var (mainVm, _) = CreateTestViewModels();
            using (mainVm)
            {
                Assert.True(mainVm.IsBigPictureEnabled);
                mainVm.IsGamepadConnected = false;
                Assert.True(mainVm.ShowGamepadBigPictureCue);
                Assert.Equal("Home", mainVm.BigPictureCueKeyLabel);

                mainVm.IsGamepadConnected = true;
                mainVm.ActiveGamepadType = GamepadControllerType.Xbox;
                Assert.Equal("Select", mainVm.BigPictureCueKeyLabel);

                mainVm.ActiveGamepadType = GamepadControllerType.PlayStation;
                Assert.Equal("Create", mainVm.BigPictureCueKeyLabel);

                // Keyboard Home hold charges 1000ms and drains smoothly when released early
                mainVm.IsGamepadConnected = false;
                mainVm.SetKeyboardBigPictureHoldActive(true);
                Assert.False(mainVm.StepKeyboardBigPictureHold(500));
                Assert.InRange(mainVm.BigPictureHoldProgress, 45.0, 55.0);
                mainVm.SetKeyboardBigPictureHoldActive(false);
                Assert.False(mainVm.StepKeyboardBigPictureHold(400));
                Assert.Equal(0.0, mainVm.BigPictureHoldProgress);
            }
        });
    }

    [Fact]
    public async Task MainViewModel_CalculateNavRecentCapacity_LeavesOneButtonGapBeforeSettings()
    {
        // Compact viewport (505px): 505 - 222 - 48 = 235 -> 4 items (leaves >= 48px before Settings)
        Assert.Equal(4, MainViewModel.CalculateNavRecentCapacity(505.0, isHorizontal: false));
        // Tall viewport (750px): 750 - 222 - 48 = 480 -> 10 items (grows smoothly past old limit of 5!)
        Assert.Equal(10, MainViewModel.CalculateNavRecentCapacity(750.0, isHorizontal: false));
        // Tight viewport (260px): fits 0 recent items cleanly
        Assert.Equal(0, MainViewModel.CalculateNavRecentCapacity(260.0, isHorizontal: false));

        var games = new List<GameInstance>();
        for (int i = 0; i < 12; i++)
        {
            games.Add(new GameInstance
            {
                Id = Guid.NewGuid(),
                Name = $"Game {i:D2}",
                InstallPath = Path.GetTempPath(),
                LastPlayedAt = DateTimeOffset.UtcNow.AddMinutes(-i),
                Status = InstanceStatus.Ready
            });
        }

        var mockInstanceMgr = new Mock<IInstanceManager>();
        mockInstanceMgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(games);
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance, mockInstanceMgr.Object, new Mock<INotificationService>().Object);
        var mockSteam = new Mock<ISteamStatusService>();
        mockSteam.SetupGet(s => s.CurrentStatus).Returns(new SteamStatus(false, null, null, null));

        MainViewModel? mainVm = null;
        RunOnStaThread(() =>
        {
            var (_, _) = CreateTestViewModels();
            mainVm = new MainViewModel(
                queue,
                mockSteam.Object,
                new Mock<INotificationService>().Object,
                new Mock<IUpdateService>().Object,
                mockInstanceMgr.Object,
                new Mock<IBackgroundTaskService>().Object);
        });

        Assert.NotNull(mainVm);
        try
        {
            await mainVm.RefreshRecentShortcutsAsync();
            await Task.Delay(50);

            RunOnStaThread(() =>
            {
                mainVm.UpdateRecentShortcutsCapacity(9);
                Assert.Equal(9, mainVm.RecentShortcuts.Count);

                mainVm.UpdateRecentShortcutsCapacity(3);
                Assert.Equal(3, mainVm.RecentShortcuts.Count);
            });
        }
        finally
        {
            RunOnStaThread(() => mainVm.Dispose());
        }
    }

    [Fact]
    public async Task MainViewModel_RefreshRecentShortcuts_UpdatesInPlaceWithoutResetFlicker()
    {
        var g1 = new GameInstance { Id = Guid.NewGuid(), Name = "Alpha", InstallPath = Path.GetTempPath(), LastPlayedAt = DateTimeOffset.UtcNow, Status = InstanceStatus.Ready };
        var g2 = new GameInstance { Id = Guid.NewGuid(), Name = "Beta", InstallPath = Path.GetTempPath(), LastPlayedAt = DateTimeOffset.UtcNow.AddMinutes(-5), Status = InstanceStatus.Ready };
        var currentList = new List<GameInstance> { g1, g2 };

        var mockInstanceMgr = new Mock<IInstanceManager>();
        mockInstanceMgr.Setup(m => m.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => currentList.ToList());
        var queue = new DownloadQueueManager(new Mock<IDownloadProvider>().Object, NullLogger<DownloadQueueManager>.Instance, mockInstanceMgr.Object, new Mock<INotificationService>().Object);
        var mockSteam = new Mock<ISteamStatusService>();
        mockSteam.SetupGet(s => s.CurrentStatus).Returns(new SteamStatus(false, null, null, null));

        MainViewModel? mainVm = null;
        RunOnStaThread(() =>
        {
            var (_, _) = CreateTestViewModels();
            mainVm = new MainViewModel(
                queue,
                mockSteam.Object,
                new Mock<INotificationService>().Object,
                new Mock<IUpdateService>().Object,
                mockInstanceMgr.Object,
                new Mock<IBackgroundTaskService>().Object);
        });

        Assert.NotNull(mainVm);
        try
        {
            await mainVm.RefreshRecentShortcutsAsync();
            await Task.Delay(50);

            int resetEvents = 0;
            int mutatingEventsAfterSecondRefresh = 0;
            RunOnStaThread(() =>
            {
                mainVm.RecentShortcuts.CollectionChanged += (_, e) =>
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                        resetEvents++;
                    mutatingEventsAfterSecondRefresh++;
                };
            });

            // Re-sync with metadata-only changes (like startup update scan): must emit 0 collection change events
            currentList = [g1 with { HasUpdateAvailable = true }, g2 with { HasUpdateAvailable = true }];
            await mainVm.RefreshRecentShortcutsAsync();
            await Task.Delay(50);

            RunOnStaThread(() =>
            {
                Assert.Equal(0, resetEvents);
                Assert.Equal(0, mutatingEventsAfterSecondRefresh);
            });
        }
        finally
        {
            RunOnStaThread(() => mainVm.Dispose());
        }
    }
}
