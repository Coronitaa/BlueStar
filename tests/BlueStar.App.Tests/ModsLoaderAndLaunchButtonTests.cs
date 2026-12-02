using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.App.ViewModels;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using BlueStar.Infrastructure.Mods.Ue4ss;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.App.Tests;

public sealed class ModsLoaderAndLaunchButtonTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bluestar_modloader_ui_" + Guid.NewGuid().ToString("N"));

    public ModsLoaderAndLaunchButtonTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void OpenFolder_DoesNotCreateBepInEx_AndOnlyEnablesWhenMatchingDirectoryExists()
    {
        var unrealDir = Directory.CreateDirectory(Path.Combine(_root, "UnrealGame")).FullName;
        var unityDir = Directory.CreateDirectory(Path.Combine(_root, "UnityGame")).FullName;

        var tab = new ModsTabViewModel(null, null, null, NullLogger<ModsTabViewModel>.Instance);

        var unreal = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Palworld",
            InstallPath = unrealDir,
            Engine = new EngineInfo { Id = "unreal", Name = "Unreal Engine", Type = EngineType.UnrealEngine }
        };

        tab.SetInstance(unreal);
        tab.CanOpenEngineFolder.Should().BeFalse();
        tab.OpenEngineFolder();
        tab.OpenBepInExFolder();
        Directory.Exists(Path.Combine(unrealDir, "BepInEx")).Should().BeFalse();

        // Even if a stray BepInEx directory exists in an Unreal game, OpenEngineFolder must NOT enable for Unreal.
        Directory.CreateDirectory(Path.Combine(unrealDir, "BepInEx", "plugins"));
        tab.CanOpenEngineFolder.Should().BeFalse();

        // Create proper Unreal shipping exe + ue4ss\Mods -> now OpenEngineFolder enables & resolves ue4ss\Mods.
        var win64Dir = Directory.CreateDirectory(Path.Combine(unrealDir, "Game", "Binaries", "Win64")).FullName;
        File.WriteAllBytes(Path.Combine(win64Dir, "Game-Win64-Shipping.exe"), [1]);
        var ue4ssMods = Directory.CreateDirectory(Ue4ssPaths.ModsDirectory(win64Dir)).FullName;

        tab.SetInstance(unreal);
        // Trigger path notification on an existing instance without waiting on network
        tab.ExistingEngineFolderPath.Should().Be(ue4ssMods);
        tab.CanOpenEngineFolder.Should().BeTrue();

        // Unity game without BepInEx folder stays disabled and never creates it on click.
        var unity = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Barotrauma",
            InstallPath = unityDir,
            Engine = new EngineInfo { Id = "unity", Name = "Unity", Type = EngineType.Unity, Capabilities = EngineCapabilities.BepInExSupported }
        };
        tab.SetInstance(unity);
        tab.CanOpenEngineFolder.Should().BeFalse();
        tab.OpenBepInExFolder();
        Directory.Exists(Path.Combine(unityDir, "BepInEx")).Should().BeFalse();

        var bepPlugins = Directory.CreateDirectory(Path.Combine(unityDir, "BepInEx", "plugins")).FullName;
        tab.ExistingEngineFolderPath.Should().Be(bepPlugins);
        tab.CanOpenEngineFolder.Should().BeTrue();
    }

    [Fact]
    public Task SwitchingFromUnrealToNonUnreal_ClearsStaleEngineNameAndReleases() => StaTestHelper.RunAsync(async () =>
    {
        var unrealDir = Directory.CreateDirectory(Path.Combine(_root, "Unreal")).FullName;
        var genericDir = Directory.CreateDirectory(Path.Combine(_root, "Generic")).FullName;

        var ue4ss = new Mock<IUe4ssService>();
        ue4ss.Setup(u => u.GetAvailableReleasesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new BepInExRelease("v4.0.0", "4.0.0", "http://example.invalid/ue4ss.zip", "x64", 100, DateTimeOffset.UtcNow)]);

        var bep = new Mock<IBepInExService>();
        var tab = new ModsTabViewModel(null, null, null, NullLogger<ModsTabViewModel>.Instance,
            bepInExService: bep.Object, ue4ssService: ue4ss.Object);

        var unreal = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Unreal",
            InstallPath = unrealDir,
            Engine = new EngineInfo { Id = "unreal", Name = "Unreal Engine", Type = EngineType.UnrealEngine }
        };
        tab.SetInstance(unreal);
        await tab.CheckAndLoadEngineAsync();
        tab.EngineName.Should().Be("UE4SS");
        tab.AvailableEngineReleases.Should().ContainSingle(r => r.Version == "4.0.0");

        var generic = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Other",
            InstallPath = genericDir,
            Engine = new EngineInfo { Id = "generic", Name = "Generic", Type = EngineType.Generic }
        };
        tab.SetInstance(generic);
        await tab.CheckAndLoadEngineAsync();

        tab.EngineName.Should().BeNull();
        tab.AvailableEngineReleases.Should().BeEmpty();
        tab.IsEngineInstalled.Should().BeFalse();
    });

    [Fact]
    public void ModsSummaryText_ShowsUe4ssAndBreakdownAcrossTwoLoaders()
    {
        var mockInstanceManager = new Mock<IInstanceManager>();
        var downloadQueue = new DownloadQueueManager(
            new Mock<IDownloadProvider>().Object,
            NullLogger<DownloadQueueManager>.Instance,
            mockInstanceManager.Object,
            new Mock<INotificationService>().Object);
        var settingsPath = Path.Combine(_root, "settings.json");
        var appSettings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, settingsPath);

        var vm = new InstanceDetailViewModel(
            mockInstanceManager.Object,
            new Mock<IDlcInstaller>().Object,
            downloadQueue,
            appSettings,
            new Mock<IEngineDetector>().Object,
            new Mock<IModManagerRegistry>().Object,
            new Mock<IBepInExService>().Object,
            new Mock<IWorkshopService>().Object,
            new Mock<IEmulatorRegistry>().Object,
            new Mock<IEmulatorRatingService>().Object,
            new Mock<IGameLauncher>().Object,
            NullLogger<InstanceDetailViewModel>.Instance);

        var unrealInst = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Palworld",
            InstallPath = _root,
            Engine = new EngineInfo { Id = "unreal", Name = "Unreal Engine", Type = EngineType.UnrealEngine }
        };

        vm.Instance = unrealInst;
        vm.ModsTab.SetInstance(unrealInst);
        // Simulate stale BepInEx state if ever set, ensure Unreal never says "BepInEx".
        vm.IsBepInExInstalled = true;
        vm.InstalledBepInExVersion = "5.4.23.2";

        vm.ModsTab.UpdateEngineStatus("UE4SS", "v4.0.0", isInstalled: true, isSupported: true);
        vm.ModsTab.Items.Add(new ModListItem { Id = "p1", Name = "PakMod1", SourceLabel = "Local", IsBepInEx = false, LoaderKind = null });
        vm.ModsTab.Items.Add(new ModListItem { Id = "p2", Name = "PakMod2", SourceLabel = "Local", IsBepInEx = false, LoaderKind = null });
        vm.ModsTab.Items.Add(new ModListItem { Id = "u1", Name = "Ue4ssPlugin", SourceLabel = "UE4SS", IsBepInEx = true, LoaderKind = "UE4SS" });

        vm.ModsSummaryText.Should().NotContain("BepInEx");
        vm.ModsSummaryText.Should().StartWith("UE4SS 4.0.0 · 3 mod(s)");
        vm.ModsSummaryText.Should().Contain("2 native");
        vm.ModsSummaryText.Should().Contain("1 UE4SS");
    }

    [Theory]
    [InlineData("refix_goldberg", null, true, true)]
    [InlineData("refix_goldberg_offline", null, true, true)]
    [InlineData("refix_goldberg", null, false, false)]
    [InlineData("refix_valve", "ReFix Online (Steam)", true, false)]
    [InlineData("gamefix_online", "Online Fix", true, false)]
    [InlineData(null, "ReFix LAN", true, true)]
    [InlineData(null, "ReFix Online (Steam)", true, false)]
    public void CanLaunchAdditionalInstance_OnlyEnabledWhenRunningWithRefixLanOrMixed(
        string? emulatorId,
        string? installedMode,
        bool isRunning,
        bool expectedVisible)
    {
        var mockInstanceManager = new Mock<IInstanceManager>();
        var downloadQueue = new DownloadQueueManager(
            new Mock<IDownloadProvider>().Object,
            NullLogger<DownloadQueueManager>.Instance,
            mockInstanceManager.Object,
            new Mock<INotificationService>().Object);
        var settingsPath = Path.Combine(_root, $"settings_{Guid.NewGuid():N}.json");
        var appSettings = new AppSettingsService(NullLogger<AppSettingsService>.Instance, settingsPath);

        var vm = new InstanceDetailViewModel(
            mockInstanceManager.Object,
            new Mock<IDlcInstaller>().Object,
            downloadQueue,
            appSettings,
            new Mock<IEngineDetector>().Object,
            new Mock<IModManagerRegistry>().Object,
            new Mock<IBepInExService>().Object,
            new Mock<IWorkshopService>().Object,
            new Mock<IEmulatorRegistry>().Object,
            new Mock<IEmulatorRatingService>().Object,
            new Mock<IGameLauncher>().Object,
            NullLogger<InstanceDetailViewModel>.Instance);

        vm.Instance = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "LanGame",
            InstallPath = _root,
            EmulatorId = emulatorId,
            EmulatorEnabled = true
        };
        vm.IsEmulatorInstalled = installedMode != null;
        vm.InstalledEmulatorMode = installedMode;
        vm.IsGameRunning = isRunning;

        vm.CanLaunchAdditionalInstance.Should().Be(expectedVisible);
    }

    [Fact]
    public Task NestedDepotUnity_ClassifiesNestedBepInExMod_AndDisablesNativeModsFolder() => StaTestHelper.RunAsync(async () =>
    {
        var installRoot = Directory.CreateDirectory(Path.Combine(_root, "HowToFishOuter")).FullName;
        var nestedRoot = Directory.CreateDirectory(Path.Combine(installRoot, "How to Fish")).FullName;
        var bepPlugins = Directory.CreateDirectory(Path.Combine(nestedRoot, "BepInEx", "plugins")).FullName;
        Directory.CreateDirectory(Path.Combine(installRoot, ".DepotDownloader"));
        Directory.CreateDirectory(Path.Combine(nestedRoot, "How to Fish_Data"));
        File.WriteAllBytes(Path.Combine(nestedRoot, "How to Fish.exe"), [1]);
        File.WriteAllBytes(Path.Combine(nestedRoot, "UnityPlayer.dll"), [1]);
        var modDll = Path.Combine(bepPlugins, "NestedPlugin.dll");
        File.WriteAllBytes(modDll, [1, 2, 3]);

        var instanceId = Guid.NewGuid();
        var record = new InstalledModRecord
        {
            Id = "thunderstore-mod-1",
            Name = "Nested Plugin",
            Source = new ModSourceRef
            {
                Provider = "thunderstore",
                RemoteId = "NestedPlugin",
                Version = "1.0.0"
            },
            Strategy = "copy",
            IsEnabled = true,
            Files = [new InstalledModFile("How to Fish/BepInEx/plugins/NestedPlugin.dll", 3, "abc")]
        };

        var mockPipeline = new Mock<IModInstallPipeline>();
        mockPipeline.Setup(p => p.GetLedgerAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ModLedger { Mods = [record] });

        var mockRegistry = new Mock<IModManagerRegistry>();
        var tab = new ModsTabViewModel(mockPipeline.Object, mockRegistry.Object, null, NullLogger<ModsTabViewModel>.Instance);

        var inst = new GameInstance
        {
            Id = instanceId,
            Name = "How to Fish",
            AppId = 4001890,
            InstallPath = installRoot,
            Engine = new EngineInfo { Id = "unity", Name = "Unity", Type = EngineType.Unity, Capabilities = EngineCapabilities.BepInExSupported }
        };

        tab.SetInstance(inst);
        await tab.LoadAsync();

        tab.Items.Should().ContainSingle();
        tab.BepInExModsCount.Should().Be(1);
        tab.NativeModsCount.Should().Be(0);
        tab.CanOpenNativeModsFolder.Should().BeFalse();
        tab.ExistingNativeModsFolderPath.Should().BeNullOrEmpty();
        tab.ExistingEngineFolderPath.Should().Be(bepPlugins);
        tab.CanOpenEngineFolder.Should().BeTrue();
    });
}
