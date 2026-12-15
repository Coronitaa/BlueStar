using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Emulators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public class ReFixProfileAndCommunityTests : IDisposable
{
    private readonly string _dir;

    public ReFixProfileAndCommunityTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "BlueStar_Hito4Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static bool HasUtf16LeBom(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE;
    }

    [Fact]
    public async Task ReFixProfileSaveService_PreservesUtf16LeBom_AndSwapsSavesSafely()
    {
        var refixRoot = Path.Combine(_dir, "ReFix");
        var backupsRoot = Path.Combine(_dir, "Backups");
        var liveSaveDir = Path.Combine(_dir, "AppData", "RiskOfRain2_Save");
        Directory.CreateDirectory(liveSaveDir);
        await File.WriteAllTextAsync(Path.Combine(liveSaveDir, "save.dat"), "profileA_save");

        var pA = Path.Combine(refixRoot, "Profiles", "aaaa1111");
        var pB = Path.Combine(refixRoot, "Profiles", "bbbb2222");
        Directory.CreateDirectory(Path.Combine(pA, "Saves"));
        Directory.CreateDirectory(Path.Combine(pB, "Saves", "RiskOfRain2"));
        await File.WriteAllTextAsync(Path.Combine(pB, "Saves", "RiskOfRain2", "save.dat"), "profileB_save");

        var utf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        await File.WriteAllTextAsync(Path.Combine(pA, "profile.ini"), "[Profile]\r\nName=Alice\r\nSteamId=76561198000000001\r\n", utf16Le);
        await File.WriteAllTextAsync(Path.Combine(pB, "profile.ini"), "[Profile]\r\nName=Bob\r\nSteamId=76561198000000002\r\n", utf16Le);
        await File.WriteAllTextAsync(Path.Combine(refixRoot, "profiles.ini"), "[General]\r\nLastProfile=aaaa1111\r\n[LastProfile]\r\nRiskOfRain2_exe=aaaa1111\r\n", utf16Le);
        await File.WriteAllTextAsync(Path.Combine(refixRoot, "saves.ini"), $"[Owners]\r\nRiskOfRain2=aaaa1111\r\n[Paths]\r\nRiskOfRain2={liveSaveDir}\r\n", utf16Le);
        await File.WriteAllTextAsync(Path.Combine(refixRoot, "sync.ini"), "[aaaa1111]\r\nLastSync=2026-12-01\r\nLastHash=abc\r\n", new UTF8Encoding(false));

        var svc = new ReFixProfileSaveService(NullLogger<ReFixProfileSaveService>.Instance, refixRoot, backupsRoot);

        var profiles = await svc.GetProfilesAsync();
        profiles.Should().HaveCount(2);
        profiles.Should().Contain(p => p.Id == "aaaa1111" && p.HasSyncMetadata);

        var active = await svc.GetActiveProfileForGameAsync("Risk of Rain 2", "RiskOfRain2.exe");
        active.Should().Be("aaaa1111");

        await svc.SetActiveProfileForGameAsync(632360, "Risk of Rain 2", "RiskOfRain2.exe", "bbbb2222");

        File.ReadAllText(Path.Combine(liveSaveDir, "save.dat")).Should().Be("profileB_save");
        File.ReadAllText(Path.Combine(pA, "Saves", "RiskOfRain2", "save.dat")).Should().Be("profileA_save");
        HasUtf16LeBom(Path.Combine(refixRoot, "profiles.ini")).Should().BeTrue();
        HasUtf16LeBom(Path.Combine(refixRoot, "saves.ini")).Should().BeTrue();

        var created = await svc.CreateProfileAsync("Charlie");
        await svc.RenameProfileAsync(created.Id, "Carlos");
        HasUtf16LeBom(Path.Combine(refixRoot, "Profiles", created.Id, "profile.ini")).Should().BeTrue();

        var backup = await svc.CreateBackupZipAsync(632360, "Risk of Rain 2", "RiskOfRain2.exe", "bbbb2222");
        backup.Should().NotBeNull();
        int restoredCount = await svc.RestoreBackupZipAsync(backup!.FilePath, created.Id);
        restoredCount.Should().BeGreaterThan(0);
        File.ReadAllText(Path.Combine(refixRoot, "Profiles", created.Id, "Saves", "RiskOfRain2", "save.dat")).Should().Be("profileB_save");
    }

    [Fact]
    public async Task ReFixProfileSaveService_BlocksZipSlipOnRestore()
    {
        var refixRoot = Path.Combine(_dir, "ReFixZip");
        var backupsRoot = Path.Combine(_dir, "BackupsZip");
        var svc = new ReFixProfileSaveService(NullLogger<ReFixProfileSaveService>.Instance, refixRoot, backupsRoot);
        var profile = await svc.CreateProfileAsync("Tester");

        var evilZip = Path.Combine(_dir, "evil.zip");
        using (var zip = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../../pwned.txt");
            using var s = entry.Open();
            var bytes = Encoding.UTF8.GetBytes("bad");
            s.Write(bytes, 0, bytes.Length);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => svc.RestoreBackupZipAsync(evilZip, profile.Id));
        File.Exists(Path.Combine(_dir, "pwned.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task EmulatorRatingService_PrioritizesReFixMixed_AndEvaluatesLast5VersionsCommunityTested()
    {
        var dataDir = Path.Combine(_dir, "RatingsData");
        var svc = new EmulatorRatingService(NullLogger<EmulatorRatingService>.Instance, dataDirectory: dataDir);
        var instance = new GameInstance { Name = "Coop Game", AppId = 7777, InstallPath = Path.Combine(_dir, "game") };

        var options = await svc.GetOptionsForInstanceAsync(instance);
        options.Should().NotBeEmpty();
        options[0].Id.Should().Be("refix_goldberg");

        string[] last5 = ["2.6.2", "2.6.1", "2.6.0", "2.5.9", "2.5.8"];

        // Votes only in older 6th version must NOT qualify as community tested
        await svc.SubmitVoteAsync(8888, "refix_goldberg", isPositive: true, emulatorVersion: "2.5.0");
        await svc.SubmitVoteAsync(8888, "refix_goldberg", isPositive: true, emulatorVersion: "2.5.0");
        svc.IsCommunityTested(8888, last5).Should().BeFalse();

        // Votes inside last 5 versions: tie -> false; strict majority positive -> true
        await svc.SubmitVoteAsync(8888, "refix_goldberg", isPositive: true, emulatorVersion: "v2.6.2");
        await svc.SubmitVoteAsync(8888, "refix_goldberg", isPositive: false, emulatorVersion: "2.6.1");
        svc.IsCommunityTested(8888, last5).Should().BeFalse();

        await svc.SubmitVoteAsync(8888, "refix_goldberg", isPositive: true, emulatorVersion: "2.6.0");
        svc.IsCommunityTested(8888, last5).Should().BeTrue();
    }

    [Fact]
    public async Task ReFixProfileSaveService_IsolatesPerGameLastProfile_ResolvesCustomAvatars_AndSkipsScratchDirs()
    {
        var refixRoot = Path.Combine(_dir, "ReFixIsolation");
        var backupsRoot = Path.Combine(_dir, "BackupsIsolation");
        var utf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);

        var p1 = Path.Combine(refixRoot, "Profiles", "29e87514");
        var p2 = Path.Combine(refixRoot, "Profiles", "297913d9");
        Directory.CreateDirectory(p1);
        Directory.CreateDirectory(p2);
        Directory.CreateDirectory(Path.Combine(refixRoot, "Profiles", "Guest_Slot0")); // no profile.ini

        await File.WriteAllTextAsync(Path.Combine(p1, "profile.ini"), "[Profile]\r\nName=Corønita\r\nSteamId=76561198000000010\r\nAvatar=custom\r\n", utf16Le);
        await File.WriteAllBytesAsync(Path.Combine(p1, "avatar.png"), new byte[] { 137, 80, 78, 71 });
        await File.WriteAllTextAsync(Path.Combine(p2, "profile.ini"), "[Profile]\r\nName=Pisita\r\nSteamId=76561198000000011\r\nAvatar=9\r\n", utf16Le);

        await File.WriteAllTextAsync(
            Path.Combine(refixRoot, "profiles.ini"),
            "[General]\r\nLastProfile=29e87514\r\n[LastProfile]\r\namong_us_exe=29e87514\r\n",
            utf16Le);

        var svc = new ReFixProfileSaveService(NullLogger<ReFixProfileSaveService>.Instance, refixRoot, backupsRoot);
        var profiles = await svc.GetProfilesAsync();
        profiles.Should().HaveCount(2);

        var customProf = profiles.Should().ContainSingle(p => p.Id == "29e87514").Subject;
        customProf.HasAvatarImage.Should().BeTrue();
        customProf.AvatarImagePath.Should().Be(Path.Combine(p1, "avatar.png"));

        var presetProf = profiles.Should().ContainSingle(p => p.Id == "297913d9").Subject;
        presetProf.HasAvatarImage.Should().BeFalse();
        presetProf.AvatarPresetIndex.Should().Be(9);
        presetProf.AvatarInitial.Should().Be("P");

        // Switch Palworld (Unreal Shipping exe inside installPath) to p2
        var palworldDir = Path.Combine(_dir, "Games", "Palworld", "Pal", "Binaries", "Win64");
        Directory.CreateDirectory(palworldDir);
        await File.WriteAllBytesAsync(Path.Combine(palworldDir, "Palworld-Win64-Shipping.exe"), []);

        await svc.SetActiveProfileForGameAsync(1623730, "Palworld", null, "297913d9", installPath: Path.Combine(_dir, "Games", "Palworld"));

        // Game A ("Among Us") must still return p1, NOT p2!
        (await svc.GetActiveProfileForGameAsync("Among Us", "Among Us.exe")).Should().Be("29e87514");
        // Palworld must return p2 via palworld_win64_shipping_exe
        (await svc.GetActiveProfileForGameAsync("Palworld", null, installPath: Path.Combine(_dir, "Games", "Palworld"))).Should().Be("297913d9");
    }

    [Fact]
    public async Task ReFixProfileSaveService_FiltersProfilesPerGame_AndImportsCrossGame()
    {
        var refixRoot = Path.Combine(_dir, "ReFixFilter");
        var backupsRoot = Path.Combine(_dir, "BackupsFilter");
        var utf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);

        var pAmong = Path.Combine(refixRoot, "Profiles", "aaaa0001");
        var pLethal = Path.Combine(refixRoot, "Profiles", "bbbb0002");
        Directory.CreateDirectory(pAmong);
        Directory.CreateDirectory(pLethal);

        await File.WriteAllTextAsync(Path.Combine(pAmong, "profile.ini"),
            "[Profile]\r\nName=Player\r\nSteamId=76561198000000101\r\nOriginGame=among_us_exe\r\n[Games]\r\namong_us_exe=Among Us\r\n",
            utf16Le);
        await File.WriteAllTextAsync(Path.Combine(pLethal, "profile.ini"),
            "[Profile]\r\nName=Scavenger\r\nSteamId=76561198000000102\r\nOriginGame=lethal_company_exe\r\n[Games]\r\nlethal_company_exe=Lethal Company\r\n",
            utf16Le);

        var svc = new ReFixProfileSaveService(NullLogger<ReFixProfileSaveService>.Instance, refixRoot, backupsRoot);

        // Before import: Lethal Company lists ONLY Scavenger, while Player is in ImportableProfiles
        var lethalBefore = await svc.GetGameProfilesAsync(1966720, "Lethal Company", "Lethal Company.exe");
        lethalBefore.GameProfiles.Should().ContainSingle(p => p.Id == "bbbb0002");
        lethalBefore.ImportableProfiles.Should().ContainSingle(p => p.Id == "aaaa0001" && p.GameHintLabel == "Among Us");

        // Import Player into Lethal Company
        await svc.ImportProfileForGameAsync(1966720, "Lethal Company", "Lethal Company.exe", "aaaa0001", setActive: true);

        var lethalAfter = await svc.GetGameProfilesAsync(1966720, "Lethal Company", "Lethal Company.exe");
        lethalAfter.GameProfiles.Select(p => p.Id).Should().BeEquivalentTo(["bbbb0002", "aaaa0001"]);
        lethalAfter.ImportableProfiles.Should().BeEmpty();
        lethalAfter.ActiveProfileId.Should().Be("aaaa0001");

        // Player still belongs to Among Us as well
        var amongResult = await svc.GetGameProfilesAsync(945360, "Among Us", "Among Us.exe");
        amongResult.GameProfiles.Should().ContainSingle(p => p.Id == "aaaa0001");
    }

    [Fact]
    public async Task ReFixProfileSaveService_ReadsProfileAchievementsAndProgress()
    {
        var refixRoot = Path.Combine(_dir, "ReFixAch");
        var backupsRoot = Path.Combine(_dir, "BackupsAch");
        var utf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);

        var pDir = Path.Combine(refixRoot, "Profiles", "cccc0003");
        var statsDir = Path.Combine(pDir, "Stats", "1607680");
        var achIconsDir = Path.Combine(refixRoot, "Achievements", "1607680", "icons");
        Directory.CreateDirectory(statsDir);
        Directory.CreateDirectory(achIconsDir);

        await File.WriteAllTextAsync(Path.Combine(pDir, "profile.ini"),
            "[Profile]\r\nName=Hunter\r\nSteamId=76561198000000103\r\nPlaytimeSeconds=4200\r\n[Games]\r\ngame_exe=Demo Game\r\n",
            utf16Le);
        await File.WriteAllBytesAsync(Path.Combine(achIconsDir, "kobe.jpg"), new byte[] { 1, 2, 3 });
        await File.WriteAllBytesAsync(Path.Combine(achIconsDir, "locked.jpg"), new byte[] { 4, 5, 6 });

        var schemaJson = """
            {
              "response": {
                "achievements": [
                  { "internal_name": "kobe_achievement", "localized_name": "KOBE", "localized_desc": "Encesta la bola", "icon": "kobe.jpg", "icon_gray": "locked.jpg", "hidden": false, "player_percent_unlocked": "12.5" },
                  { "internal_name": "secret_ach", "localized_name": "Secreto", "localized_desc": "Descubierto", "icon": "kobe.jpg", "icon_gray": "locked.jpg", "hidden": true, "player_percent_unlocked": "1.2" }
                ]
              }
            }
            """;
        await File.WriteAllTextAsync(Path.Combine(refixRoot, "Achievements", "1607680", "spanish.json"), schemaJson, new UTF8Encoding(false));
        await File.WriteAllTextAsync(
            Path.Combine(statsDir, "stats.ini"),
            "[IntStats]\r\nmatches=14\r\n[Achievements]\r\nkobe_achievement=1794162170\r\n[AchievementProgress]\r\nsecret_ach=3/5\r\n",
            utf16Le);

        var svc = new ReFixProfileSaveService(NullLogger<ReFixProfileSaveService>.Instance, refixRoot, backupsRoot);
        var progress = await svc.GetProfileGameProgressAsync(1607680, "cccc0003", preferSpanish: true);

        progress.HasSchema.Should().BeTrue();
        progress.HasStatsFile.Should().BeTrue();
        progress.PlaytimeSeconds.Should().Be(4200);
        progress.StatCount.Should().Be(1);
        progress.UnlockedCount.Should().Be(1);
        progress.TotalCount.Should().Be(2);
        progress.CompletionPercent.Should().Be(50.0);

        progress.UnlockedAchievements.Should().ContainSingle(a =>
            a.InternalName == "kobe_achievement"
            && a.Name == "KOBE"
            && a.UnlockedAt.HasValue
            && a.DisplayIconPath == Path.Combine(achIconsDir, "kobe.jpg"));
        progress.LockedAchievements.Should().ContainSingle(a =>
            a.InternalName == "secret_ach"
            && a.ProgressText == "3/5"
            && a.DisplayIconPath == Path.Combine(achIconsDir, "locked.jpg"));
    }

    [Fact]
    public async Task EmulatorRatingService_ReturnsWorksBrokenOrUnknown_AcrossRecentVersions()
    {
        var dataDir = Path.Combine(_dir, "VerdictData");
        var svc = new EmulatorRatingService(NullLogger<EmulatorRatingService>.Instance, dataDirectory: dataDir);
        string[] recent = ["2.6.2", "2.6.1", "2.6.0", "2.5.9", "2.5.8"];

        svc.GetCommunityVerdict(101, recent).Should().Be(CommunityEmulatorVerdict.Unknown);

        await svc.SubmitVoteAsync(101, "refix_goldberg", isPositive: true, emulatorVersion: "2.6.2");
        await svc.SubmitVoteAsync(101, "refix_goldberg", isPositive: true, emulatorVersion: "2.6.1");
        svc.GetCommunityVerdict(101, recent).Should().Be(CommunityEmulatorVerdict.Works);

        // App 102 with majority negative votes across recent versions -> DoesNotWork
        await svc.SubmitVoteAsync(102, "refix_goldberg", isPositive: false, emulatorVersion: "2.6.2");
        await svc.SubmitVoteAsync(102, "refix_goldberg", isPositive: false, emulatorVersion: "2.6.1");
        await svc.SubmitVoteAsync(102, "refix_goldberg", isPositive: true, emulatorVersion: "2.6.0");
        svc.GetCommunityVerdict(102, recent).Should().Be(CommunityEmulatorVerdict.DoesNotWork);
        svc.IsCommunityTested(102, recent).Should().BeFalse();
    }

    [Fact]
    public void CommunityStatsService_PersistsPermanentRecommended_WhenThresholdReached()
    {
        var recFile = Path.Combine(_dir, "community_recommended.json");
        var http = new HttpClient();
        var cache = new Mock<BlueStar.Core.Interfaces.ICacheService>();
        var settings = new BlueStar.Infrastructure.Storage.AppSettingsService(NullLogger<BlueStar.Infrastructure.Storage.AppSettingsService>.Instance, Path.Combine(_dir, "settings.json"));

        var svc1 = new BlueStar.Infrastructure.Services.CommunityStatsService(
            http, cache.Object, settings, NullLogger<BlueStar.Infrastructure.Services.CommunityStatsService>.Instance, recommendedStorePath: recFile);

        svc1.RecordCommunityDownloadCount(555, BlueStar.Infrastructure.Services.CommunityStatsService.RecommendedDownloadThreshold - 1);
        svc1.IsCommunityRecommended(555).Should().BeFalse();

        svc1.RecordCommunityDownloadCount(555, BlueStar.Infrastructure.Services.CommunityStatsService.RecommendedDownloadThreshold);
        svc1.IsCommunityRecommended(555).Should().BeTrue();

        // Reload in a brand-new service instance -> badge remains permanent!
        var svc2 = new BlueStar.Infrastructure.Services.CommunityStatsService(
            http, cache.Object, settings, NullLogger<BlueStar.Infrastructure.Services.CommunityStatsService>.Instance, recommendedStorePath: recFile);
        svc2.IsCommunityRecommended(555).Should().BeTrue();
    }

    [Fact]
    public void HiddenGemScore_PrioritizesHighReplayabilityAndGoodReviews()
    {
        var replayableGem = new SearchResult
        {
            AppId = 1,
            Name = "Balatro-like",
            ReviewPercent = 94,
            ReviewCount = 1200,
            TagIds = [1716, 4711, 492] // Roguelike, Replay Value, Indie
        };
        var oneShotLinear = new SearchResult
        {
            AppId = 2,
            Name = "Short Linear",
            ReviewPercent = 94,
            ReviewCount = 1200,
            TagIds = []
        };
        var mainstreamHit = new SearchResult
        {
            AppId = 3,
            Name = "Megahit",
            ReviewPercent = 94,
            ReviewCount = 150_000,
            TagIds = [1716]
        };

        var scoreGem = BlueStar.Infrastructure.Search.SearchPipeline.ComputeHiddenGemScore(replayableGem);
        var scoreLinear = BlueStar.Infrastructure.Search.SearchPipeline.ComputeHiddenGemScore(oneShotLinear);
        var scoreMainstream = BlueStar.Infrastructure.Search.SearchPipeline.ComputeHiddenGemScore(mainstreamHit);

        scoreGem.Should().BeGreaterThan(scoreLinear);
        scoreGem.Should().BeGreaterThan(scoreMainstream);
    }
}
