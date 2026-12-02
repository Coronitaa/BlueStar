using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Emulators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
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
}
