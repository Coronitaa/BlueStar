using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Mods.Installation;
using BlueStar.Infrastructure.Mods.Ue4ss;
using BlueStar.Infrastructure.Mods.Unreal;
using FluentAssertions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class Ue4ssAndUnrealRoutingTests : IDisposable
{
    private readonly ModInstallTestFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private static string[] Norm(params string[] paths) => paths.Select(p => p.Replace('\\', '/')).OrderBy(p => p).ToArray();

    // ── Classification ──────────────────────────────────────────────────

    [Fact]
    public void Classify_PakOnly_HasNoUe4ssMods()
    {
        var c = UnrealArchiveClassifier.Classify(["Mod_P.pak", "Mod_P.ucas", "Mod_P.utoc", "readme.txt"], "X");

        c.HasPaks.Should().BeTrue();
        c.HasUe4ssMods.Should().BeFalse();
        c.HasLogicMods.Should().BeFalse();
    }

    [Fact]
    public void Classify_LuaMod_UsesFolderNameAndKeepsScriptsLayout()
    {
        var c = UnrealArchiveClassifier.Classify(["Nihil/Scripts/main.lua", "Nihil/Scripts/util.lua"], "Nihil - Nexus title");

        var mod = c.Ue4ssMods.Should().ContainSingle().Subject;
        mod.Name.Should().Be("Nihil");
        mod.HasRuntime.Should().BeTrue();
        mod.Files.Select(f => f.Destination).Should().BeEquivalentTo("Scripts\\main.lua", "Scripts\\util.lua");
    }

    [Fact]
    public void Classify_LuaAtArchiveRoot_UsesFallbackName()
    {
        var c = UnrealArchiveClassifier.Classify(["Scripts/main.lua"], "Cool Mod");

        c.Ue4ssMods.Should().ContainSingle().Which.Name.Should().Be("Cool Mod");
    }

    [Fact]
    public void Classify_DllMod_IsUe4ssMod()
    {
        var c = UnrealArchiveClassifier.Classify(["MyDll/dlls/main.dll"], null);

        c.Ue4ssMods.Should().ContainSingle().Which.Name.Should().Be("MyDll");
    }

    [Fact]
    public void Classify_ModsTree_AndUe4ssModsTree_MapToModFolder()
    {
        var c = UnrealArchiveClassifier.Classify(
            ["Mods/Alpha/Scripts/main.lua", "Mods/Alpha/enabled.txt", "Game/Binaries/Win64/ue4ss/Mods/Beta/Scripts/main.lua", "ue4ss/UE4SS.dll"], null);

        c.Ue4ssMods.Select(m => m.Name).Should().Equal("Alpha", "Beta");
        c.Ue4ssMods.First(m => m.Name == "Beta").Files.Single().Destination.Should().Be("Scripts\\main.lua");
    }

    [Fact]
    public void Classify_Mixed_SplitsLogicModsFromLua()
    {
        var c = UnrealArchiveClassifier.Classify(
            ["Content/Paks/LogicMods/Foo.pak", "Content/Paks/~mods/Bar.pak", "Foo/Scripts/main.lua"], null);

        c.Paks.Single(p => p.FileName == "Foo.pak").IsLogicMod.Should().BeTrue();
        c.Paks.Single(p => p.FileName == "Bar.pak").IsLogicMod.Should().BeFalse();
        c.Ue4ssMods.Should().ContainSingle().Which.Name.Should().Be("Foo");
    }

    // ── Path resolution ─────────────────────────────────────────────────

    [Theory]
    [InlineData("Win64", "Win64")]
    [InlineData("WinGDK", "WinGDK")]
    public void ResolveTarget_FindsShippingExe_NextToBinaries(string folder, string platform)
    {
        _fx.GameFile($"MyGame/Binaries/{folder}/MyGame-{folder}-Shipping.exe", "exe");
        _fx.GameFile("MyGame.exe", "launcher");
        _fx.GameFile("Engine/Binaries/Win64/Other-Win64-Shipping.exe", "engine");

        var t = Ue4ssPaths.ResolveTarget(_fx.GameDir);

        t.Should().NotBeNull();
        t!.Platform.Should().Be(platform);
        t.Directory.Should().EndWith(Path.Combine("Binaries", folder));
        t.PaksDirectory.Should().Be(Path.Combine(_fx.GameDir, "MyGame", "Content", "Paks"));
    }

    [Fact]
    public void ResolveTarget_ReturnsNull_WithoutShippingExe()
    {
        _fx.GameFile("Game.exe", "x");
        Ue4ssPaths.ResolveTarget(_fx.GameDir).Should().BeNull();
    }

    [Theory]
    [InlineData("4.27.2.0", 4, 27)]
    [InlineData("5.3.2-29314046+++UE5+Release-5.3", 5, 3)]
    [InlineData("1.0.3.1", null, null)]
    public void ParseEngineVersion_OnlyAcceptsUnrealVersions(string raw, int? major, int? minor)
    {
        var v = Ue4ssPaths.ParseEngineVersion(raw);
        if (major == null) v.Should().BeNull();
        else v.Should().Be((major.Value, minor!.Value));
    }

    // ── Release selection ───────────────────────────────────────────────

    [Fact]
    public void ReleaseParser_PicksUe4ssAsset_NotZDev_AndKeepsExperimentalLast()
    {
        const string json = """
        [
          { "tag_name": "experimental-latest", "prerelease": true, "published_at": "2025-01-01T00:00:00Z",
            "assets": [ { "name": "zDEV-UE4SS_v3.0.1-1.zip", "browser_download_url": "https://x/zdev", "size": 9 },
                        { "name": "UE4SS_v3.0.1-1-gabc.zip", "browser_download_url": "https://x/exp", "size": 5 } ] },
          { "tag_name": "v3.0.1", "prerelease": false, "published_at": "2024-06-01T00:00:00Z",
            "assets": [ { "name": "zDEV-UE4SS_v3.0.1.zip", "browser_download_url": "https://x/zdev2", "size": 9 },
                        { "name": "UE4SS_v3.0.1.zip", "browser_download_url": "https://x/stable", "size": 7 },
                        { "name": "zMapGenBP.zip", "browser_download_url": "https://x/map", "size": 1 } ] },
          { "tag_name": "v2.5.2", "prerelease": false, "published_at": "2023-01-01T00:00:00Z",
            "assets": [ { "name": "UE4SS_v2.5.2.zip", "browser_download_url": "https://x/old", "size": 3 } ] },
          { "tag_name": "v9-draft", "draft": true, "assets": [ { "name": "UE4SS_v9.zip", "browser_download_url": "https://x/d" } ] },
          { "tag_name": "other-pre", "prerelease": true, "assets": [ { "name": "UE4SS_vX.zip", "browser_download_url": "https://x/p" } ] }
        ]
        """;
        using var doc = JsonDocument.Parse(json);

        var releases = Ue4ssReleaseParser.Parse(doc.RootElement);

        releases.Select(r => r.DownloadUrl).Should().Equal("https://x/stable", "https://x/old", "https://x/exp");
        releases.Select(r => r.Version).Should().Equal("3.0.1", "2.5.2", "experimental");
    }

    [Theory]
    [InlineData("UE4SS_v3.0.1.zip", true)]
    [InlineData("zDEV-UE4SS_v3.0.1.zip", false)]
    [InlineData("UE4SS_v3.0.1.tar", false)]
    public void IsRuntimeAsset_MatchesOnlyRuntimeZip(string name, bool expected) =>
        Ue4ssReleaseParser.IsRuntimeAsset(name).Should().Be(expected);

    // ── INI ─────────────────────────────────────────────────────────────

    private const string SampleIni = "; header comment\r\n[General]\r\nbUseUObjectArrayCache = true\r\n\r\n; engine\r\n[EngineVersionOverride]\r\nMajorVersion = -1\r\nMinorVersion=-1\r\n\r\n[Debug]\r\nConsoleEnabled = 0\r\n";

    [Fact]
    public void Ini_RoundTrip_IsByteIdentical()
    {
        Ue4ssIniDocument.Parse(SampleIni).ToString().Should().Be(SampleIni);
    }

    [Fact]
    public void Ini_Set_ChangesOnlyThatValue_AndCanAddKeysAndSections()
    {
        var doc = Ue4ssIniDocument.Parse(SampleIni);

        doc.Set("EngineVersionOverride", "MajorVersion", "4");
        doc.Set("Debug", "GuiConsoleEnabled", "1");
        doc.Set("New", "Key", "v");

        doc.Get("EngineVersionOverride", "MajorVersion").Should().Be("4");
        doc.Get("EngineVersionOverride", "MinorVersion").Should().Be("-1");
        var text = doc.ToString();
        text.Should().Contain("; header comment").And.Contain("; engine");
        text.Should().Contain("MajorVersion = 4\r\n").And.Contain("MinorVersion=-1");
        text.IndexOf("GuiConsoleEnabled", StringComparison.Ordinal).Should().BeGreaterThan(text.IndexOf("ConsoleEnabled = 0", StringComparison.Ordinal));
        text.Should().EndWith("[New]\r\nKey = v\r\n");
    }

    [Fact]
    public void IniFile_SaveAtomic_KeepsBackup()
    {
        var path = Path.Combine(_fx.Root, "ue4ss", "UE4SS-settings.ini");
        Ue4ssSettingsFile.SaveAtomic(path, "one");
        Ue4ssSettingsFile.SaveAtomic(path, "two");

        File.ReadAllText(path).Should().Be("two");
        File.ReadAllText(path + ".bak").Should().Be("one");
        File.Exists(path + ".tmp").Should().BeFalse();
    }

    // ── Install / uninstall manifest ────────────────────────────────────

    private string MakeZip(string name, params string[] entries)
    {
        var zip = Path.Combine(_fx.Root, name);
        using var fs = File.Create(zip);
        using var a = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var e in entries)
        {
            var entry = a.CreateEntry(e);
            using var w = new StreamWriter(entry.Open());
            w.Write("data:" + e);
        }
        return zip;
    }

    [Theory]
    [InlineData("")]
    [InlineData("UE4SS_v3.0.1/")]
    public void InstallFromZip_HandlesRootAndNestedLayouts(string prefix)
    {
        var target = Directory.CreateDirectory(Path.Combine(_fx.GameDir, "G", "Binaries", "Win64")).FullName;
        File.WriteAllText(Path.Combine(target, "G-Win64-Shipping.exe"), "exe");
        var zip = MakeZip("u.zip", prefix + "dwmapi.dll", prefix + "ue4ss/UE4SS.dll", prefix + "ue4ss/UE4SS-settings.ini", prefix + "ue4ss/Mods/shared/a.lua");

        var manifest = Ue4ssService.InstallFromZip(zip, target, "3.0.1");

        File.Exists(Path.Combine(target, "dwmapi.dll")).Should().BeTrue();
        File.Exists(Path.Combine(target, "ue4ss", "UE4SS.dll")).Should().BeTrue();
        Ue4ssPaths.IsInstalled(target).Should().BeTrue();
        manifest.Files.Should().HaveCount(4);
        Ue4ssService.ReadManifest(target)!.Version.Should().Be("3.0.1");
    }

    [Fact]
    public void InstallFromZip_RejectsZipWithoutDwmapi()
    {
        var target = Directory.CreateDirectory(Path.Combine(_fx.GameDir, "t")).FullName;
        var act = () => Ue4ssService.InstallFromZip(MakeZip("bad.zip", "foo.txt"), target, "1");
        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void Uninstall_RemovesOnlyManifestFiles_AndKeepsUserMods()
    {
        var target = Directory.CreateDirectory(Path.Combine(_fx.GameDir, "G", "Binaries", "Win64")).FullName;
        var zip = MakeZip("u.zip", "dwmapi.dll", "ue4ss/UE4SS.dll", "ue4ss/UE4SS-settings.ini", "ue4ss/Mods/shared/a.lua");
        Ue4ssService.InstallFromZip(zip, target, "3.0.1");
        var userMod = Path.Combine(target, "ue4ss", "Mods", "Nihil", "Scripts", "main.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(userMod)!);
        File.WriteAllText(userMod, "user");
        var other = Path.Combine(target, "G-Win64-Shipping.exe");
        File.WriteAllText(other, "exe");

        Ue4ssService.UninstallFromManifest(target).Should().BeTrue();

        File.Exists(Path.Combine(target, "dwmapi.dll")).Should().BeFalse();
        File.Exists(Path.Combine(target, "ue4ss", "UE4SS.dll")).Should().BeFalse();
        File.Exists(Path.Combine(target, Ue4ssPaths.ManifestFileName)).Should().BeFalse();
        File.Exists(userMod).Should().BeTrue();
        File.Exists(other).Should().BeTrue();
        Directory.Exists(Path.Combine(target, "ue4ss", "Mods", "shared")).Should().BeFalse();
    }

    [Fact]
    public void Update_PreservesUserSettings_AndKeepsThemInManifest()
    {
        var target = Directory.CreateDirectory(Path.Combine(_fx.GameDir, "G", "Binaries", "Win64")).FullName;
        Ue4ssService.InstallFromZip(MakeZip("a.zip", "dwmapi.dll", "ue4ss/UE4SS.dll", "ue4ss/UE4SS-settings.ini"), target, "3.0.0");
        var ini = Path.Combine(target, "ue4ss", "UE4SS-settings.ini");
        File.WriteAllText(ini, "edited");

        var manifest = Ue4ssService.InstallFromZip(MakeZip("b.zip", "dwmapi.dll", "ue4ss/UE4SS.dll", "ue4ss/UE4SS-settings.ini"), target, "3.0.1");

        File.ReadAllText(ini).Should().Be("edited");
        manifest.Files.Should().Contain(Path.Combine("ue4ss", "UE4SS-settings.ini"));
        manifest.Version.Should().Be("3.0.1");
    }

    // ── Placement through the resolver ──────────────────────────────────

    private ModInstallPlan Resolve(string package, string name = "Nihil mod title") =>
        new ModPlacementResolver().Resolve(_fx.Instance(EngineType.UnrealEngine), package, new ModPlacementHints { ModName = name });

    private void GameWithUe4ss(bool installed)
    {
        _fx.GameFile("G/Binaries/Win64/G-Win64-Shipping.exe", "exe");
        if (installed)
        {
            _fx.GameFile("G/Binaries/Win64/dwmapi.dll");
            _fx.GameFile("G/Binaries/Win64/ue4ss/UE4SS.dll");
        }
    }

    [Fact]
    public void Resolve_LuaMod_GoesToUe4ssMods_WithEnabledTxt()
    {
        GameWithUe4ss(installed: true);
        var package = _fx.Package("nihil", ("Nihil/Scripts/main.lua", "x"));

        var plan = Resolve(package);

        plan.Strategy.Should().Be("UnrealUe4ss");
        plan.Confidence.Should().Be(PlacementConfidence.High);
        plan.RequiredLoader.Should().BeNull();
        plan.Operations.Select(o => o.RelativeDestination).Should().BeEquivalentTo(
            Path.Combine("G", "Binaries", "Win64", "ue4ss", "Mods", "Nihil", "Scripts", "main.lua"),
            Path.Combine("G", "Binaries", "Win64", "ue4ss", "Mods", "Nihil", "enabled.txt"));
    }

    [Fact]
    public void Resolve_MixedArchive_RoutesLogicModsAndLua_AndFlagsMissingLoader()
    {
        GameWithUe4ss(installed: false);
        var package = _fx.Package("mixed", ("Content/Paks/LogicMods/Foo.pak", "p"), ("Content/Paks/~mods/Bar.pak", "p"), ("Foo/Scripts/main.lua", "l"));

        var plan = Resolve(package);

        plan.RequiredLoader.Should().Be("UE4SS");
        plan.Confidence.Should().Be(PlacementConfidence.Medium);
        Norm(plan.Operations.Select(o => o.RelativeDestination).ToArray()).Should().Equal(Norm(
            "G/Content/Paks/LogicMods/Foo.pak", "G/Content/Paks/~mods/Bar.pak",
            "G/Binaries/Win64/ue4ss/Mods/Foo/Scripts/main.lua", "G/Binaries/Win64/ue4ss/Mods/Foo/enabled.txt"));
    }

    [Fact]
    public void Resolve_PakOnly_GoesToTildeMods_CreatingMissingPaksFolder()
    {
        GameWithUe4ss(installed: false);
        var package = _fx.Package("paks", ("Cool_P.pak", "p"), ("Cool_P.utoc", "p"));

        var plan = Resolve(package);

        plan.Strategy.Should().Be("UnrealPaks");
        Norm(plan.Operations.Select(o => o.RelativeDestination).ToArray())
            .Should().Equal(Norm("G/Content/Paks/~mods/Cool_P.pak", "G/Content/Paks/~mods/Cool_P.utoc"));
    }

    [Fact]
    public void Resolve_Ue4ssModWithoutShippingExe_NeedsConfirmation()
    {
        var package = _fx.Package("nihil2", ("Nihil/Scripts/main.lua", "x"));

        Resolve(package).Confidence.Should().Be(PlacementConfidence.Low);
    }
}
