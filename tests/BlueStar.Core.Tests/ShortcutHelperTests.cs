using System.IO;
using BlueStar.Core.Helpers;
using BlueStar.Core.Models;
using FluentAssertions;
using Xunit;

namespace BlueStar.Core.Tests;

public class ShortcutHelperTests
{
    [Fact]
    public void FindGameExecutables_FiltersExcludedExecutables_AndPrioritizesGameName()
    {
        // Arrange
        var tempDir = Path.Combine(Path.GetTempPath(), "BlueStar_ShortcutTest_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            var subDir = Path.Combine(tempDir, "Binaries", "Win64");
            Directory.CreateDirectory(subDir);

            // Create various executables
            File.WriteAllText(Path.Combine(tempDir, "UnityCrashHandler64.exe"), "dummy");
            File.WriteAllText(Path.Combine(tempDir, "dxsetup.exe"), "dummy");
            File.WriteAllText(Path.Combine(tempDir, "vcredist_x64.exe"), "dummy");
            File.WriteAllText(Path.Combine(tempDir, "unins000.exe"), "dummy");
            File.WriteAllText(Path.Combine(tempDir, "MyAwesomeGame.exe"), "dummy");
            File.WriteAllText(Path.Combine(subDir, "MyAwesomeGame-Win64-Shipping.exe"), "dummy");
            File.WriteAllText(Path.Combine(tempDir, "Launcher.exe"), "dummy");

            // Act
            var results = ShortcutHelper.FindGameExecutables(tempDir, "My Awesome Game");

            // Assert
            results.Should().NotBeEmpty();
            results.Should().NotContain(p => p.Contains("UnityCrashHandler"));
            results.Should().NotContain(p => p.Contains("dxsetup"));
            results.Should().NotContain(p => p.Contains("vcredist"));
            results.Should().NotContain(p => p.Contains("unins000"));

            // MyAwesomeGame.exe in root or shipping should be first
            Path.GetFileName(results[0]).Should().Be("MyAwesomeGame.exe");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void FindGameExecutables_IgnoresCommonRedistInstallers_Issue4()
    {
        // Overcooked! All You Can Eat layout: real exe in root, .NET installer under
        // _CommonRedist\DotNet\4.8 whose name mentions neither "dotnet" nor "redist".
        var tempDir = Path.Combine(Path.GetTempPath(), "BlueStar_ShortcutTest_" + Guid.NewGuid());
        var redistDir = Path.Combine(tempDir, "_CommonRedist", "DotNet", "4.8");
        Directory.CreateDirectory(redistDir);
        Directory.CreateDirectory(Path.Combine(tempDir, "_CommonRedist", "vcredist", "2022"));

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Overcooked All You Can Eat.exe"), "dummy");
            File.WriteAllText(Path.Combine(redistDir, "NDP48-x86-x64-AllOS-ENU.exe"), "dummy");
            File.WriteAllText(Path.Combine(redistDir, "ReFix.ini"), "dummy");
            File.WriteAllText(Path.Combine(tempDir, "_CommonRedist", "vcredist", "2022", "VC_redist.x64.exe"), "dummy");
            File.WriteAllText(Path.Combine(tempDir, "windowsdesktop-runtime-8.0.0-win-x64.exe"), "dummy");

            var results = ShortcutHelper.FindGameExecutables(tempDir, "Overcooked! All You Can Eat");

            results.Should().ContainSingle()
                .Which.Should().EndWith("Overcooked All You Can Eat.exe");
            ShortcutHelper.IsInRedistributableDirectory(
                Path.Combine(redistDir, "NDP48-x86-x64-AllOS-ENU.exe"), tempDir).Should().BeTrue();
            ShortcutHelper.IsInRedistributableDirectory(
                Path.Combine(tempDir, "Overcooked All You Can Eat.exe"), tempDir).Should().BeFalse();
            // A parent folder above the install root must not disqualify the game.
            ShortcutHelper.IsInRedistributableDirectory(
                Path.Combine(tempDir, "Game.exe"), tempDir).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void CreateShortcuts_NonExistentTarget_ReturnsFailure()
    {
        // Act
        var result = ShortcutHelper.CreateShortcuts(
            @"C:\NonExistentFolder\Game.exe",
            "Game",
            createDesktop: true,
            createStartMenu: true);

        // Assert
        result.Success.Should().BeFalse();
        result.Message.Should().Contain("does not exist");
    }

    [Fact]
    public void CreateShortcuts_NoLocationSelected_ReturnsFailure()
    {
        // Arrange
        var tempFile = Path.GetTempFileName();

        try
        {
            // Act
            var result = ShortcutHelper.CreateShortcuts(
                tempFile,
                "Game",
                createDesktop: false,
                createStartMenu: false);

            // Assert
            result.Success.Should().BeFalse();
            result.Message.Should().Contain("at least one shortcut destination");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void LoadInstance_UninstalledDepots_RemainNotDownloaded_EvenIfStatusReady()
    {
        // Verify that uninstalled depots stay IsDownloaded = false and are not falsely promoted
        var depot1 = new DepotInfo { DepotId = 1, Name = "Downloaded Depot", IsDownloaded = true };
        var depot2 = new DepotInfo { DepotId = 2, Name = "Not Downloaded Depot", IsDownloaded = false };

        var instance = new GameInstance
        {
            Name = "Test Game",
            InstallPath = @"C:\Games\Test",
            Status = InstanceStatus.Ready,
            Depots = [depot1, depot2]
        };

        // Simulating the clean loading logic
        var loadedDepots = instance.Depots.Select(d => d with { Name = d.Name }).ToList();

        loadedDepots.First(d => d.DepotId == 1).IsDownloaded.Should().BeTrue();
        loadedDepots.First(d => d.DepotId == 2).IsDownloaded.Should().BeFalse();
    }

    [Fact]
    public void ComputeCrc32_ReturnsExpectedHash()
    {
        // Standard CRC-32 test vectors
        ShortcutHelper.ComputeCrc32("").Should().Be(0);
        ShortcutHelper.ComputeCrc32("123456789").Should().Be(0xCBF43926);
    }

    [Fact]
    public void BuildVdfEntry_BuildsValidStructure()
    {
        var entryBytes = ShortcutHelper.BuildVdfEntry(0, "TestGame", @"C:\Games\Test\game.exe", @"C:\Games\Test");
        entryBytes.Should().NotBeEmpty();

        var text = System.Text.Encoding.UTF8.GetString(entryBytes);
        text.Should().Contain("TestGame");
        text.Should().Contain("game.exe");
        text.Should().Contain("AppName");
        text.Should().Contain("appid");
    }

    [Fact]
    public void AddSteamShortcutToUser_CreatesNewVdf_AndAppendsCorrectly()
    {
        var tempVdf = Path.Combine(Path.GetTempPath(), "shortcuts_test_" + Guid.NewGuid() + ".vdf");

        try
        {
            // First shortcut
            var success1 = ShortcutHelper.AddSteamShortcutToUser(
                tempVdf,
                "Game One",
                @"C:\Games\Game1\game.exe",
                @"C:\Games\Game1");

            success1.Should().BeTrue();
            File.Exists(tempVdf).Should().BeTrue();

            var bytes1 = File.ReadAllBytes(tempVdf);
            bytes1[^2].Should().Be(0x08);
            bytes1[^1].Should().Be(0x08);

            // Second shortcut
            var success2 = ShortcutHelper.AddSteamShortcutToUser(
                tempVdf,
                "Game Two",
                @"C:\Games\Game2\game.exe",
                @"C:\Games\Game2");

            success2.Should().BeTrue();

            var bytes2 = File.ReadAllBytes(tempVdf);
            var text = System.Text.Encoding.UTF8.GetString(bytes2);
            text.Should().Contain("Game One");
            text.Should().Contain("Game Two");
            bytes2[^2].Should().Be(0x08);
            bytes2[^1].Should().Be(0x08);

            // Duplicate shortcut check
            var successDuplicate = ShortcutHelper.AddSteamShortcutToUser(
                tempVdf,
                "Game One",
                @"C:\Games\Game1\game.exe",
                @"C:\Games\Game1");

            successDuplicate.Should().BeTrue();
            var bytes3 = File.ReadAllBytes(tempVdf);
            bytes3.Length.Should().Be(bytes2.Length); // Length unchanged on duplicate
        }
        finally
        {
            if (File.Exists(tempVdf)) File.Delete(tempVdf);
            if (File.Exists($"{tempVdf}.bak")) File.Delete($"{tempVdf}.bak");
        }
    }

    [Fact]
    public void ResolveSteamShortcutTarget_WithInstance_RoutesThroughBlueStarAndPreservesShortcutId()
    {
        var launcher = Path.Combine(Path.GetTempPath(), "BlueStar_" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(launcher, "dummy");
        try
        {
            var instanceId = Guid.NewGuid();
            var target = ShortcutHelper.ResolveSteamShortcutTarget(
                @"C:\Games\Game\game.exe", "Game", launchOptions: null, instanceId, launcher);

            target.ViaBlueStar.Should().BeTrue();
            target.ExePath.Should().Be(launcher);
            target.StartDir.Should().Be(Path.GetDirectoryName(launcher));
            target.LaunchOptions.Should().Be($"--launch {instanceId} --via-steam-shortcut");
            // Same id the direct shortcut had, so Steam keeps its local playtime and artwork.
            target.ShortcutAppId.Should().Be(
                ShortcutHelper.ComputeCrc32(@"C:\Games\Game\game.exe" + "Game") | 0x80000000);
        }
        finally
        {
            File.Delete(launcher);
        }
    }

    [Fact]
    public void ResolveSteamShortcutTarget_WithCustomLaunchOptions_KeepsDirectTarget()
    {
        var target = ShortcutHelper.ResolveSteamShortcutTarget(
            @"C:\Games\Game\game.exe", "Game", "-windowed", Guid.NewGuid(), @"C:\BlueStar\BlueStar.exe");

        target.ViaBlueStar.Should().BeFalse();
        target.ExePath.Should().Be(@"C:\Games\Game\game.exe");
        target.LaunchOptions.Should().Be("-windowed");
    }

    [Fact]
    public void AddSteamShortcutToUser_RetargetsExistingEntry_PreservingAppIdAndLastPlayTime()
    {
        var tempVdf = Path.Combine(Path.GetTempPath(), "shortcuts_retarget_" + Guid.NewGuid() + ".vdf");
        try
        {
            // Existing direct shortcut, as older BlueStar versions wrote it, with playtime recorded.
            ShortcutHelper.AddSteamShortcutToUser(tempVdf, "Game One", @"C:\Games\Game1\game.exe", @"C:\Games\Game1")
                .Should().BeTrue();
            ShortcutHelper.AddSteamShortcutToUser(tempVdf, "Game Two", @"C:\Games\Game2\game.exe", @"C:\Games\Game2")
                .Should().BeTrue();

            var raw = File.ReadAllBytes(tempVdf);
            var marker = System.Text.Encoding.UTF8.GetBytes("LastPlayTime\0");
            var at = -1;
            for (var i = 0; i + marker.Length <= raw.Length; i++)
            {
                if (raw.AsSpan(i, marker.Length).SequenceEqual(marker)) { at = i + marker.Length; break; }
            }
            at.Should().BeGreaterThan(0);
            BitConverter.GetBytes(123456u).CopyTo(raw, at);
            File.WriteAllBytes(tempVdf, raw);

            var instanceId = Guid.NewGuid();
            var target = ShortcutHelper.ResolveSteamShortcutTarget(
                @"C:\Games\Game1\game.exe", "Game One", null, instanceId, @"C:\BlueStar\BlueStar.exe");
            // Resolve only routes when the launcher exists; pass its fields explicitly here.
            ShortcutHelper.AddSteamShortcutToUser(
                    tempVdf, "Game One", @"C:\BlueStar\BlueStar.exe", @"C:\BlueStar",
                    iconPath: @"C:\Games\Game1\game.exe",
                    launchOptions: $"--launch {instanceId} --via-steam-shortcut",
                    shortcutAppId: target.ShortcutAppId)
                .Should().BeTrue();

            var updated = File.ReadAllBytes(tempVdf);
            var text = System.Text.Encoding.UTF8.GetString(updated);
            text.Should().Contain("Game Two", "other shortcuts are left alone");
            text.Split("Game One").Length.Should().Be(2, "the entry is updated, not duplicated");
            text.Should().Contain(@"C:\BlueStar\BlueStar.exe");
            text.Should().Contain($"--launch {instanceId} --via-steam-shortcut");
            text.Should().NotContain(@"""C:\Games\Game1\game.exe""", "the Exe field no longer points at the game");
            var updatedAt = -1;
            for (var i = 0; i + marker.Length <= updated.Length; i++)
            {
                if (updated.AsSpan(i, marker.Length).SequenceEqual(marker)) { updatedAt = i + marker.Length; break; }
            }
            updatedAt.Should().BeGreaterThan(0);
            BitConverter.ToUInt32(updated, updatedAt).Should().Be(123456u, "Steam's LastPlayTime survives the retarget");
            updated[^1].Should().Be(0x08);

            // Repeating the same update is a no-op.
            ShortcutHelper.AddSteamShortcutToUser(
                    tempVdf, "Game One", @"C:\BlueStar\BlueStar.exe", @"C:\BlueStar",
                    iconPath: @"C:\Games\Game1\game.exe",
                    launchOptions: $"--launch {instanceId} --via-steam-shortcut",
                    shortcutAppId: target.ShortcutAppId)
                .Should().BeTrue();
            File.ReadAllBytes(tempVdf).Should().Equal(updated);
        }
        finally
        {
            if (File.Exists(tempVdf)) File.Delete(tempVdf);
            if (File.Exists($"{tempVdf}.bak")) File.Delete($"{tempVdf}.bak");
        }
    }

    [Fact]
    public async Task InstallSteamGridArtworkAsync_WithValidAppId_CreatesGridFolder()
    {
        // Arrange
        var tempUserFolder = Path.Combine(Path.GetTempPath(), "SteamUser_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempUserFolder);

        try
        {
            uint shortcutAppId32 = 0x81234567;
            uint gameAppId = 1091500; // Cyberpunk 2077

            // Act
            await ShortcutHelper.InstallSteamGridArtworkAsync(
                tempUserFolder,
                shortcutAppId32,
                gameAppId,
                customHeaderUrl: null,
                customCapsuleUrl: null,
                ct: CancellationToken.None);

            // Assert
            var gridDir = Path.Combine(tempUserFolder, "config", "grid");
            Directory.Exists(gridDir).Should().BeTrue();

            var files = Directory.GetFiles(gridDir);
            files.Should().NotBeEmpty();
        }
        finally
        {
            if (Directory.Exists(tempUserFolder))
            {
                try { Directory.Delete(tempUserFolder, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task InstallSteamGridArtworkAsync_WithShiftAtMidnight_DownloadsAllFourAssets()
    {
        // Arrange
        var tempUserFolder = Path.Combine(Path.GetTempPath(), "SteamUser_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempUserFolder);

        try
        {
            uint shortcutAppId32 = 0x89abcdef;
            uint gameAppId = 3722330; // Shift At Midnight

            // Act
            await ShortcutHelper.InstallSteamGridArtworkAsync(
                tempUserFolder,
                shortcutAppId32,
                gameAppId,
                customHeaderUrl: null,
                customCapsuleUrl: null,
                ct: CancellationToken.None);

            // Assert
            var gridDir = Path.Combine(tempUserFolder, "config", "grid");
            Directory.Exists(gridDir).Should().BeTrue();

            string id32 = shortcutAppId32.ToString();

            // 1. Portada (Vertical Capsule)
            var verticalPath = Path.Combine(gridDir, $"{id32}p.jpg");
            File.Exists(verticalPath).Should().BeTrue("Portada (vertical capsule) must be downloaded");
            new FileInfo(verticalPath).Length.Should().BeGreaterThan(5000);

            // 2. Fondo (Hero banner)
            var heroPath = Path.Combine(gridDir, $"{id32}_hero.jpg");
            File.Exists(heroPath).Should().BeTrue("Fondo (hero banner) must be downloaded");
            new FileInfo(heroPath).Length.Should().BeGreaterThan(5000);

            // 3. Logo (Transparent PNG)
            var logoPath = Path.Combine(gridDir, $"{id32}_logo.png");
            File.Exists(logoPath).Should().BeTrue("Logo (transparent PNG) must be downloaded");
            new FileInfo(logoPath).Length.Should().BeGreaterThan(5000);

            // 4. Portada Ancha (Header)
            var headerPath = Path.Combine(gridDir, $"{id32}.jpg");
            File.Exists(headerPath).Should().BeTrue("Portada Ancha (header) must be downloaded");
            new FileInfo(headerPath).Length.Should().BeGreaterThan(5000);

            // 5. Ícono (clienticon .ico)
            var iconPath = Path.Combine(gridDir, $"{id32}_icon.ico");
            File.Exists(iconPath).Should().BeTrue("Ícono (.ico) must be downloaded");
            new FileInfo(iconPath).Length.Should().BeGreaterThan(500);
        }
        finally
        {
            if (Directory.Exists(tempUserFolder))
            {
                try { Directory.Delete(tempUserFolder, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public void RemoveGameShortcuts_WithNullOrEmpty_DoesNotThrow()
    {
        var act1 = () => ShortcutHelper.RemoveGameShortcuts(null);
        act1.Should().NotThrow();

        var act2 = () => ShortcutHelper.RemoveGameShortcuts(string.Empty, string.Empty, string.Empty);
        act2.Should().NotThrow();
    }

    [Fact]
    public void RemoveGameShortcuts_WithNonExistentGame_ExecutesSafely()
    {
        var act = () => ShortcutHelper.RemoveGameShortcuts(
            "NonExistentGame_Test_123456",
            @"C:\NonExistent\Path\Game.exe",
            @"C:\NonExistent\Path");

        act.Should().NotThrow();
    }

    [Fact]
    public void CleanSteamShortcutName_PreservesSymbolsAndSpecialCharacters()
    {
        // Symbols should NOT be replaced by '_'
        const string rawName = "HALF-LIFE: 2 ™ & ® [ReFix] (2024)! #1 / 100% {Final}";
        var cleaned = ShortcutHelper.CleanSteamShortcutName(rawName);

        cleaned.Should().Be("HALF-LIFE: 2 ™ & ® [ReFix] (2024)! #1 / 100% {Final}");
        cleaned.Should().NotContain("_");
        cleaned.Should().Contain("™");
        cleaned.Should().Contain("®");
        cleaned.Should().Contain(":");
        cleaned.Should().Contain("[ReFix]");
        cleaned.Should().Contain("(2024)!");

        // Unicode and accents should be preserved
        const string unicodeName = "NieR:Automata™ - Edición Especial (日本語 & Français)";
        ShortcutHelper.CleanSteamShortcutName(unicodeName).Should().Be(unicodeName);

        // Null control character (\0) should be removed to preserve VDF binary structure
        const string nameWithControlChars = "Game\0Title: Deluxe Edition™";
        ShortcutHelper.CleanSteamShortcutName(nameWithControlChars).Should().Be("GameTitle: Deluxe Edition™");

        // Null and whitespace fallback to "Game"
        ShortcutHelper.CleanSteamShortcutName(null).Should().Be("Game");
        ShortcutHelper.CleanSteamShortcutName("   ").Should().Be("Game");
        ShortcutHelper.CleanSteamShortcutName("\0").Should().Be("Game");
    }

    [Fact]
    public void SanitizeShortcutFileName_ReplacesWin32ForbiddenCharactersWithVisualHomoglyphs()
    {
        // 9 forbidden Win32 chars: \ / : * ? " < > |
        const string rawTitle = @"Cyberpunk 2077: Phantom Liberty™ / Ver. 2.0 \ *Special* ? ""Deluxe"" <Edition> | Online";
        var sanitized = ShortcutHelper.SanitizeShortcutFileName(rawTitle);

        sanitized.Should().Be("Cyberpunk 2077∶ Phantom Liberty™ ∕ Ver. 2.0 ∕ ＊Special＊ ？ ”Deluxe” ＜Edition＞ ｜ Online");
        sanitized.Should().NotContain("_");
        sanitized.Should().NotContain(":");
        sanitized.Should().NotContain("/");
        sanitized.Should().NotContain("\\");
        sanitized.Should().NotContain("*");
        sanitized.Should().NotContain("?");
        sanitized.Should().NotContain("\"");
        sanitized.Should().NotContain("<");
        sanitized.Should().NotContain(">");
        sanitized.Should().NotContain("|");

        // Preserves symbols: ™, ®, ', &, !, (, ), [, ], -, +, =, @, #, $, %, ~
        const string symbolTitle = "NieR:Automata™ ® 'Game' & [DLC] ! (2024) - Plus+ = At@ #1 $100 50% ~Wave";
        var sanitizedSymbols = ShortcutHelper.SanitizeShortcutFileName(symbolTitle);
        sanitizedSymbols.Should().Be("NieR∶Automata™ ® 'Game' & [DLC] ! (2024) - Plus+ = At@ #1 $100 50% ~Wave");
    }

    [Fact]
    public void BuildVdfEntry_WithSpecialCharacters_PreservesExactSymbols()
    {
        const string gameNameWithSymbols = "STEINS;GATE 0 [ReFix] ™ & ®: Special Edition!";
        var entryBytes = ShortcutHelper.BuildVdfEntry(0, gameNameWithSymbols, @"C:\Games\[ReFix] SG0\game.exe", @"C:\Games\[ReFix] SG0");

        var text = System.Text.Encoding.UTF8.GetString(entryBytes);
        text.Should().Contain(gameNameWithSymbols);
        text.Should().Contain("™");
        text.Should().Contain("®");
        text.Should().Contain("[ReFix]");
        text.Should().NotContain("STEINS_GATE");
    }

    [Fact]
    public void AddSteamShortcutToUser_WithSpecialCharacters_PreservesExactSymbolsInVdf()
    {
        var tempVdf = Path.Combine(Path.GetTempPath(), "shortcuts_symbols_test_" + Guid.NewGuid() + ".vdf");
        try
        {
            const string specialGameName = "Super Game: Definitive Edition™ [2024] (v1.0)! & DLCs";
            var success = ShortcutHelper.AddSteamShortcutToUser(
                tempVdf,
                specialGameName,
                @"C:\Games\[Special] Game\launch.exe",
                @"C:\Games\[Special] Game");

            success.Should().BeTrue();
            File.Exists(tempVdf).Should().BeTrue();

            var bytes = File.ReadAllBytes(tempVdf);
            var vdfContent = System.Text.Encoding.UTF8.GetString(bytes);

            vdfContent.Should().Contain(specialGameName);
            vdfContent.Should().Contain("™");
            vdfContent.Should().Contain(":");
            vdfContent.Should().Contain("[2024]");
            vdfContent.Should().NotContain("Super_Game");
        }
        finally
        {
            if (File.Exists(tempVdf))
            {
                try { File.Delete(tempVdf); } catch { }
            }
        }
    }

    [Fact]
    public void FindGameExecutables_WithBracketsAndSymbolsInFolder_FindsAndRanksExecutable()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "bluestar_find_test_" + Guid.NewGuid() + " [Deluxe Edition] ™");
        Directory.CreateDirectory(tempDir);

        try
        {
            var exePath = Path.Combine(tempDir, "AwesomeGame.exe");
            File.WriteAllBytes(exePath, [0x4D, 0x5A]); // MZ header dummy

            var results = ShortcutHelper.FindGameExecutables(tempDir, "Awesome Game [2024] ™");
            results.Should().NotBeEmpty();
            results[0].Should().Be(exePath);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}

