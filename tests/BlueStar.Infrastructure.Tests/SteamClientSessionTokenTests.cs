using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using BlueStar.Infrastructure.Mods;
using BlueStar.Infrastructure.Steam;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class SteamClientSessionTokenTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bluestar_tok_tests_" + Guid.NewGuid().ToString("N"));

    public SteamClientSessionTokenTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static string BuildJwt(object payloadObj)
    {
        static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = B64Url(Encoding.UTF8.GetBytes("""{"typ": "JWT", "alg": "EdDSA"}"""));
        var payload = B64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payloadObj)));
        return $"{header}.{payload}.c2ln";
    }

    [Fact]
    public void TryReadTokenFromVdfContent_DecryptsClientJwt_AndRejectsExpiredOrWebOnlyTokens()
    {
        var futureExp = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        var validJwt = BuildJwt(new
        {
            iss = "steam",
            sub = "76561198000000001",
            aud = new[] { "client", "web" },
            exp = futureExp
        });
        var webOnlyJwt = BuildJwt(new
        {
            iss = "steam",
            sub = "76561198000000001",
            aud = new[] { "web" },
            exp = futureExp
        });
        var expiredJwt = BuildJwt(new
        {
            iss = "steam",
            sub = "76561198000000001",
            aud = new[] { "client" },
            exp = DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds()
        });

        static byte[] XorTransform(byte[] data, byte[] entropy)
        {
            var output = new byte[data.Length];
            for (var i = 0; i < data.Length; i++)
                output[i] = (byte)(data[i] ^ entropy[i % entropy.Length]);
            return output;
        }

        var keyEntropy = Encoding.UTF8.GetBytes("testuser");
        var hexValid = Convert.ToHexString(XorTransform(Encoding.UTF8.GetBytes(validJwt), keyEntropy));
        var hexWeb = Convert.ToHexString(XorTransform(Encoding.UTF8.GetBytes(webOnlyJwt), keyEntropy));
        var hexExpired = Convert.ToHexString(XorTransform(Encoding.UTF8.GetBytes(expiredJwt), keyEntropy));

        var vdf =
            "\"LocalConfig\"\n{\n  \"ConnectCache\"\n  {\n" +
            $"    \"0001\" \"{hexWeb}\"\n" +
            $"    \"0002\" \"{hexExpired}\"\n" +
            $"    \"0003\" \"{hexValid}\"\n" +
            "  }\n}";

        var resolved = SteamClientSessionTokenProvider.TryReadTokenFromVdfContent(
            vdf,
            "TestUser",
            76561198000000001UL,
            XorTransform);

        resolved.Should().NotBeNull();
        resolved!.AccountName.Should().Be("TestUser");
        resolved.AccessToken.Should().Be(validJwt);
    }

    [Fact]
    public async Task TryGetActiveUserTokenAsync_ReturnsNull_WhenSteamNotRunning()
    {
        var mockStatus = new Mock<ISteamStatusService>();
        mockStatus.SetupGet(s => s.CurrentStatus).Returns(new SteamStatus(false, "User", "User", 76561198000000001UL));

        var provider = new SteamClientSessionTokenProvider(mockStatus.Object, NullLogger<SteamClientSessionTokenProvider>.Instance);
        var token = await provider.TryGetActiveUserTokenAsync();

        token.Should().BeNull();
    }

    [Fact]
    public void IsSteamAuthOrAccessFailure_MatchesCsgoManifestRefusal()
    {
        var ex = new Exception(
            "Unable to download manifest 6314304446937576250 for depot 732: Steam refused to issue a manifest request code for this depot. That means this exact manifest ID is no longer published on this branch, or the app is not accessible to an anonymous Steam session.");

        DepotDownloaderProvider.IsSteamAuthOrAccessFailure(ex).Should().BeTrue();
        DepotDownloaderProvider.IsSteamAuthOrAccessFailure(new IOException("Disk full")).Should().BeFalse();
    }

    [Fact]
    public async Task UnrealModManager_DiscoversUe4ssLuaAndDllMods_SkippingInternalFolders()
    {
        var gameDir = Path.Combine(_root, "PalworldWinGDK");
        var ue4ssMods = Path.Combine(gameDir, "Pal", "Binaries", "WinGDK", "ue4ss", "Mods");
        Directory.CreateDirectory(Path.Combine(gameDir, "Engine", "Binaries"));
        Directory.CreateDirectory(Path.Combine(gameDir, "Pal", "Content", "Paks"));
        Directory.CreateDirectory(Path.Combine(ue4ssMods, "shared"));
        Directory.CreateDirectory(Path.Combine(ue4ssMods, "RemoveRevive", "Scripts"));
        File.WriteAllBytes(Path.Combine(gameDir, "Pal", "Binaries", "WinGDK", "Palworld-WinGDK-Shipping.exe"), [1]);
        File.WriteAllBytes(Path.Combine(gameDir, "Pal", "Binaries", "WinGDK", "UE4SS.dll"), [1]);

        File.WriteAllText(Path.Combine(ue4ssMods, "RemoveRevive", "Scripts", "main.lua"), "-- lua");
        File.WriteAllText(Path.Combine(ue4ssMods, "RemoveRevive", "enabled.txt"), "");

        var manager = new UnrealModManager(NullLogger<UnrealModManager>.Instance);
        var inst = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "Palworld",
            AppId = 1623730,
            InstallPath = gameDir,
            Engine = new EngineInfo { Id = "unreal", Name = "Unreal Engine", Type = EngineType.UnrealEngine }
        };

        var mods = await manager.GetInstalledModsAsync(inst);
        mods.Should().ContainSingle(m => m.Id == "RemoveRevive" && m.Category == "UE4SS Plugin" && m.IsEnabled);
        mods.Should().NotContain(m => m.Id == "shared");
    }
}
