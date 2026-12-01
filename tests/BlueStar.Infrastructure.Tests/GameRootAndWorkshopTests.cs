using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Mods;
using BlueStar.Infrastructure.Mods.Installation;
using BlueStar.Infrastructure.Workshop;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class GameRootAndWorkshopTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bluestar_root_" + Guid.NewGuid().ToString("N"));

    public GameRootAndWorkshopTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Touch(string relativePath, string content = "x")
    {
        var full = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private string P(string relativePath) => Path.Combine(_root, relativePath);

    // ── Game root detection ────────────────────────────────────────────────

    [Fact]
    public void Resolve_Unity_FindsFolderWithDataAndPlayer_BelowDepotFolders()
    {
        Touch("install/depot_123/GameName/Game.exe");
        Touch("install/depot_123/GameName/UnityPlayer.dll");
        Touch("install/depot_123/GameName/Game_Data/Managed/Assembly-CSharp.dll");
        Touch("install/Redist/vcredist.exe");

        var root = GameRootResolver.Resolve(P("install"));

        root.Should().NotBeNull();
        root!.Kind.Should().Be(GameRootKind.Unity);
        root.RootDirectory.Should().Be(P("install/depot_123/GameName").Replace('/', Path.DirectorySeparatorChar));
        root.ExePath.Should().EndWith("Game.exe");
    }

    [Fact]
    public void Resolve_Unity_PrefersTheShallowestMatch()
    {
        Touch("install/UnityPlayer.dll");
        Touch("install/Game.exe");
        Touch("install/Extras/Other/UnityPlayer.dll");

        GameRootResolver.FindUnityRoot(P("install")).Should().Be(P("install"));
    }

    [Theory]
    [InlineData("Win64")]
    [InlineData("WinGDK")]
    public void Resolve_Unreal_ReturnsBinariesFolderAndTheProjectFolderAboveIt(string platform)
    {
        Touch($"install/Pal/Binaries/{platform}/Palworld-{platform}-Shipping.exe");
        Directory.CreateDirectory(P("install/Pal/Content/Paks"));
        Touch("install/Palworld.exe");

        var root = GameRootResolver.Resolve(P("install"));

        root!.Kind.Should().Be(GameRootKind.Unreal);
        root.ExeDirectory.Should().Be(P($"install/Pal/Binaries/{platform}").Replace('/', Path.DirectorySeparatorChar));
        root.RootDirectory.Should().Be(P("install/Pal").Replace('/', Path.DirectorySeparatorChar));
        Directory.Exists(Path.Combine(root.RootDirectory, "Content", "Paks")).Should().BeTrue();
    }

    [Fact]
    public void Resolve_Generic_UsesTheBestExecutable_AndSkipsInstallers()
    {
        Touch("install/Sub/MyGame.exe");
        Touch("install/Sub/UnityCrashHandler64.exe");
        Touch("install/vc_redist.x64.exe");

        var root = GameRootResolver.Resolve(P("install"), "MyGame");

        root!.Kind.Should().Be(GameRootKind.Executable);
        root.ExePath.Should().EndWith("MyGame.exe");
    }

    [Fact]
    public void Resolve_ReturnsNull_ForEmptyOrMissingFolders()
    {
        Directory.CreateDirectory(P("empty"));

        GameRootResolver.Resolve(P("empty")).Should().BeNull();
        GameRootResolver.Resolve(P("nope")).Should().BeNull();
    }

    [Fact]
    public void ModPlacement_PutsUnityPluginsNextToTheNestedExe()
    {
        Touch("install/GameName/Game.exe");
        Touch("install/GameName/Game_Data/Managed/a.dll");
        Directory.CreateDirectory(P("install/GameName/BepInEx/plugins"));
        var package = Directory.CreateDirectory(P("pkg")).FullName;
        File.WriteAllText(Path.Combine(package, "Cool.dll"), "x");
        var instance = Instance(P("install"), 0);

        var plan = new ModPlacementResolver().Resolve(instance, package, new ModPlacementHints { ModName = "Cool" });

        plan.Strategy.Should().Be("UnityBepInExPlugins");
        plan.Confidence.Should().Be(PlacementConfidence.High);
        plan.Operations.Single().RelativeDestination.Should().Be(Path.Combine("GameName", "BepInEx", "plugins", "Cool", "Cool.dll"));
    }

    // ── Steam Workshop ─────────────────────────────────────────────────────

    private static GameInstance Instance(string installPath, uint appId, EngineType engine = EngineType.Generic) => new()
    {
        Id = Guid.Parse("11111111-2222-3333-4444-555555555555"),
        Name = "Test Game",
        InstallPath = installPath,
        AppId = appId,
        Engine = new EngineInfo { Id = engine.ToString().ToLowerInvariant(), Name = engine.ToString(), Type = engine }
    };

    [Fact]
    public void FindItems_ListsNumericItemFolders_AcrossEveryLibrary()
    {
        Directory.CreateDirectory(P("libA/steamapps/workshop/content/480/111"));
        Directory.CreateDirectory(P("libB/steamapps/workshop/content/480/222"));
        Directory.CreateDirectory(P("libB/steamapps/workshop/content/480/not-an-item"));
        Directory.CreateDirectory(P("libB/steamapps/workshop/content/999/333"));

        var items = SteamWorkshopContent.FindItems(480, [P("libA"), P("libB"), P("missing")]);

        items.Select(i => i.ItemId).Should().BeEquivalentTo(new ulong[] { 111, 222 });
        items.Select(i => i.Folder).Should().OnlyContain(f => Directory.Exists(f));
    }

    [Fact]
    public void FindItems_IgnoresAppIdZero()
    {
        Directory.CreateDirectory(P("libA/steamapps/workshop/content/0/111"));

        SteamWorkshopContent.FindItems(0, [P("libA")]).Should().BeEmpty();
    }

    private (GameInstance Instance, string Content) SteamGame()
    {
        var install = Directory.CreateDirectory(P("Steam/steamapps/common/Game")).FullName;
        var content = Directory.CreateDirectory(P("Steam/steamapps/workshop/content/480")).FullName;
        return (Instance(install, 480), content);
    }

    private static ModPackage WorkshopPackage(string path) => new()
    {
        Path = path,
        Name = "Cool Item",
        Layout = ModPackageLayout.SteamWorkshop,
        WorkshopItemId = 123,
        Source = new ModSourceRef { Provider = "workshop", RemoteId = "123", Version = "1" }
    };

    [Fact]
    public async Task WorkshopItem_GoesToSteamWorkshopFolder_WhenTheGameReadsItDirectly()
    {
        var (instance, content) = SteamGame();
        var item = Directory.CreateDirectory(P("download/123")).FullName;
        File.WriteAllText(Path.Combine(item, "data.bin"), "payload");
        var store = new JsonModLedgerStore(NullLogger<JsonModLedgerStore>.Instance, P("data"));
        var pipeline = new ModInstallPipeline(store, new ModPlacementResolver(), NullLogger<ModInstallPipeline>.Instance, P("staging"));

        var result = await pipeline.InstallAsync(instance, WorkshopPackage(item));

        result.Status.Should().Be(ModInstallStatus.Installed);
        result.Plan!.Strategy.Should().Be("SteamWorkshopFolder");
        File.ReadAllText(Path.Combine(content, "123", "data.bin")).Should().Be("payload");

        (await pipeline.UninstallAsync(instance, "workshop:123")).Should().BeTrue();
        File.Exists(Path.Combine(content, "123", "data.bin")).Should().BeFalse();
        Directory.Exists(Path.Combine(content, "123")).Should().BeFalse();
    }

    [Fact]
    public void WorkshopItem_FallsBackToEngineRules_WhenSteamNeverCreatedAWorkshopFolder()
    {
        var install = Directory.CreateDirectory(P("Steam/steamapps/common/Game")).FullName;
        Directory.CreateDirectory(Path.Combine(install, "Mods"));
        var item = Directory.CreateDirectory(P("download/123")).FullName;
        File.WriteAllText(Path.Combine(item, "data.bin"), "payload");

        var plan = new ModPlacementResolver().Resolve(Instance(install, 480), item,
            new ModPlacementHints { Layout = ModPackageLayout.SteamWorkshop, WorkshopItemId = 123, ModName = "Item" });

        plan.Strategy.Should().NotBe("SteamWorkshopFolder");
        plan.Operations.Single().RelativeDestination.Should().StartWith("Mods");
    }

    [Fact]
    public void ModFileTransaction_StillRejectsPathsOutsideTheGameAndTheWorkshopFolder()
    {
        var (instance, _) = SteamGame();
        var package = Directory.CreateDirectory(P("pkg")).FullName;
        File.WriteAllText(Path.Combine(package, "a.txt"), "x");
        using var tx = new ModFileTransaction(instance.InstallPath, P("backup"), P("journal"),
            [SteamWorkshopContent.OwnContentFolder(instance)!]);

        var escape = () => tx.Copy(Path.Combine(package, "a.txt"), Path.Combine("..", "..", "..", "elsewhere", "a.txt"), false);

        escape.Should().Throw<InvalidOperationException>().WithMessage("*escapes the game folder*");
    }

    // ── Microsoft Store / Xbox installs ────────────────────────────────────

    [Fact]
    public async Task Install_IntoWindowsApps_FailsWithAnExplanationBeforeTouchingFiles()
    {
        var install = Directory.CreateDirectory(P("WindowsApps/Publisher.Palworld_1.0_x64__abc/Content")).Parent!.FullName;
        Touch("WindowsApps/Publisher.Palworld_1.0_x64__abc/Pal/Binaries/WinGDK/Palworld-WinGDK-Shipping.exe");
        Directory.CreateDirectory(Path.Combine(install, "Pal", "Content", "Paks"));
        var package = Directory.CreateDirectory(P("pkg")).FullName;
        File.WriteAllText(Path.Combine(package, "Cool_P.pak"), "pak");
        var store = new JsonModLedgerStore(NullLogger<JsonModLedgerStore>.Instance, P("data"));
        var pipeline = new ModInstallPipeline(store, new ModPlacementResolver(), NullLogger<ModInstallPipeline>.Instance, P("staging"));

        var result = await pipeline.InstallAsync(Instance(install, 0, EngineType.UnrealEngine), new ModPackage
        {
            Path = package, Name = "Cool", Source = new ModSourceRef { Provider = "local", RemoteId = "cool" }
        });

        result.Status.Should().Be(ModInstallStatus.Failed);
        result.Error.Should().Contain("WindowsApps").And.Contain("advanced management features").And.Contain("XboxGames");
        result.ErrorText!.Key.Should().Be("String_ModAccessWindowsApps");
        Directory.EnumerateFiles(Path.Combine(install, "Pal", "Content", "Paks"), "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task Install_PaksOfAGameGdkBuild_GoToTheProjectFolderTildeMods()
    {
        var install = Directory.CreateDirectory(P("XboxGames/Palworld/Content")).FullName;
        Touch("XboxGames/Palworld/Content/Pal/Binaries/WinGDK/Palworld-WinGDK-Shipping.exe");
        Directory.CreateDirectory(P("XboxGames/Palworld/Content/Pal/Content/Paks"));
        var package = Directory.CreateDirectory(P("pkg")).FullName;
        File.WriteAllText(Path.Combine(package, "Cool_P.pak"), "pak");
        var store = new JsonModLedgerStore(NullLogger<JsonModLedgerStore>.Instance, P("data"));
        var pipeline = new ModInstallPipeline(store, new ModPlacementResolver(), NullLogger<ModInstallPipeline>.Instance, P("staging"));

        var result = await pipeline.InstallAsync(Instance(install, 0, EngineType.UnrealEngine), new ModPackage
        {
            Path = package, Name = "Cool", Source = new ModSourceRef { Provider = "local", RemoteId = "cool" }
        });

        result.Status.Should().Be(ModInstallStatus.Installed);
        File.Exists(Path.Combine(install, "Pal", "Content", "Paks", "~mods", "Cool_P.pak")).Should().BeTrue();
    }

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\Pub.Game_1.0_x64__abc", true)]
    [InlineData(@"D:\XboxGames\Palworld\Content", false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\WindowsAppsGame", false)]
    public void IsWindowsAppsPath_MatchesWholeSegmentsOnly(string path, bool expected)
    {
        GameInstallAccess.IsWindowsAppsPath(path).Should().Be(expected);
    }

    [Fact]
    public void LocalizedText_FormatsNestedTexts_ThroughTheStringTable()
    {
        var text = GameInstallAccess.Diagnose(P("WindowsApps/Game"))!;

        var spanish = text.Format((key, english) => key switch
        {
            "String_ModAccessWindowsApps" => "WA {0} | {1}",
            "String_ModAccessXboxAdvice" => "consejo",
            _ => english
        });

        spanish.Should().EndWith("| consejo").And.Contain("WindowsApps");
        text.ToString().Should().Contain("Allow advanced management features");
    }

    [Fact]
    public void ToModItem_UsesTitleAndPreview_OrTheLocalizedFallbackName()
    {
        var item = new SteamWorkshopItem(123, "x");

        var titled = SteamWorkshopContent.ToModItem(item, new WorkshopItemSummary("Cool Map", "https://img/1.jpg"));
        var plain = SteamWorkshopContent.ToModItem(item, null, "Elemento {0}");

        titled.Name.Should().Be("Cool Map");
        titled.IconPath.Should().Be("https://img/1.jpg");
        plain.Name.Should().Be("Elemento 123");
        plain.IconPath.Should().BeNull();
    }

    [Fact]
    public void Diagnose_ReturnsNull_ForAWritableFolder()
    {
        GameInstallAccess.Diagnose(Directory.CreateDirectory(P("plain")).FullName).Should().BeNull();
    }
}
