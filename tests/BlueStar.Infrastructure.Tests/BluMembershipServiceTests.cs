using System.Security.Cryptography;
using System.Text;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class BluMembershipServiceTests : IDisposable
{
    // Vectors from ReFix tests/blu_fixture.h (throwaway key): device = 64 x 'a', issued 1800000000,
    // Token: token_exp +7 d, member_exp +100 d. ShortToken: both +3 d.
    private static readonly byte[] TestKey = [107, 218, 134, 234, 167, 2, 27, 128, 234, 44, 114, 79, 186, 253, 185, 148, 81, 81, 5, 9, 87, 64, 228, 173, 131, 166, 207, 204, 95, 182, 197, 192, 34, 185, 214, 140, 23, 16, 162, 144, 89, 34, 223, 170, 254, 164, 245, 39, 252, 55, 42, 77, 156, 181, 220, 117, 102, 50, 171, 61, 71, 205, 178, 94];
    private const string Token = "BLU2.MnxhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhfDE4MDAwMDAwMDB8MTgwMDYwNDgwMHwxODA4NjQwMDAw.HyQY8ZEFrJ1c2AMLfvofseT111EIdg2uFIRNN7JThviC56j_4QEyNqPHWL9vYUMhoQcSbZYwdMp53Z19Su-ndg";
    private const string ShortToken = "BLU2.MnxhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhfDE4MDAwMDAwMDB8MTgwMDI1OTIwMHwxODAwMjU5MjAw.-UuIScpQobiyMb0UeJuroZm-TXIQ0sQOHRd4U4iNp0yaL5ztlz3ILCS-6vUKG96klBZyBgAxWQHyx6bh3Jnmrg";

    private const long Iat = 1800000000, Day = 86400, TokenExp = Iat + 7 * Day, MemberExp = Iat + 100 * Day;
    private const string Code = "BLU-0000-0000-0000-0000";
    private static readonly string Device = new('a', 64);
    private static readonly byte[] Machine = Encoding.ASCII.GetBytes("test-machine");

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"blu-{Guid.NewGuid():N}.lic");
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        File.Delete(_path);
        _key.Dispose();
    }

    private static BluMembershipInfo Verify(string token, long now, long lastSeen = 0, string? device = null, byte[]? key = null)
        => BluMembershipService.Verify(token, device ?? Device, key ?? TestKey, now, lastSeen);

    private static string Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private string Sign(string payload)
    {
        var head = "BLU2." + Url(Encoding.ASCII.GetBytes(payload));
        return head + "." + Url(_key.SignData(Encoding.ASCII.GetBytes(head), HashAlgorithmName.SHA256));
    }

    private static string MyDevice => BluMembershipService.DeviceTag(Machine, Code);

    private string MyToken() => Sign($"2|{MyDevice}|{Iat}|{TokenExp}|{MemberExp}");

    private BluMembershipService Service(byte[]? machine = null)
    {
        var p = _key.ExportParameters(false);
        byte[] publicKey = [.. p.Q.X!, .. p.Q.Y!];
        return new BluMembershipService(_path, () => DateTimeOffset.FromUnixTimeSeconds(Iat + Day), () => machine ?? Machine, publicKey);
    }

    [Fact]
    public void Verify_ValidToken_IsActiveUntilMembershipEnd()
    {
        var info = Verify(Token, Iat + Day);

        info.State.Should().Be(BluMembershipState.Active);
        info.IsActive.Should().BeTrue();
        info.MemberUntil.Should().Be(DateTimeOffset.FromUnixTimeSeconds(MemberExp));
        Verify(Token, TokenExp - 1).State.Should().Be(BluMembershipState.Active);
    }

    [Fact]
    public void Verify_OtherPc_IsWrongDevice()
    {
        Verify(Token, Iat + Day, device: new string('b', 64)).State.Should().Be(BluMembershipState.WrongDevice);
        Verify(Token, Iat + Day, device: "").State.Should().Be(BluMembershipState.WrongDevice);
    }

    [Theory]
    [InlineData(Token, TokenExp, 0)]
    [InlineData(Token, Iat + 400 * Day, 0)]
    [InlineData(Token, TokenExp - Day, TokenExp + 1)]
    [InlineData(ShortToken, Iat + 3 * Day, 0)]
    public void Verify_PastTokenEnd_IsExpired(string token, long now, long lastSeen)
        => Verify(token, now, lastSeen).State.Should().Be(BluMembershipState.Expired);

    [Theory]
    [InlineData(Iat - 30 * Day, 0)]
    [InlineData(Iat + Day, Iat + 100 * Day)]
    public void Verify_ClockRolledBack_IsClockWrong(long now, long lastSeen)
        => Verify(Token, now, lastSeen).State.Should().Be(BluMembershipState.ClockWrong);

    [Fact]
    public void Verify_TamperedTokenOrOtherKey_IsInvalid()
    {
        foreach (var at in new[] { 7, Token.Length - 5 })
        {
            var bad = Token.ToCharArray();
            bad[at] = bad[at] == 'A' ? 'B' : 'A';
            Verify(new string(bad), Iat + Day).State.Should().Be(BluMembershipState.Invalid);
        }

        var p = _key.ExportParameters(false);
        Verify(Token, Iat + Day, key: [.. p.Q.X!, .. p.Q.Y!]).State.Should().Be(BluMembershipState.Invalid);
        Verify("BLU1" + Token[4..], Iat + Day).State.Should().Be(BluMembershipState.Invalid);
        Verify(Token + "=", Iat + Day).State.Should().Be(BluMembershipState.Invalid);
        Verify(Token + "\r", Iat + Day).State.Should().Be(BluMembershipState.Invalid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("BLU2.")]
    [InlineData("BLU2..")]
    [InlineData("BLU2.abc")]
    [InlineData("BLU2.abcde.abc")] // impossible base64 length
    [InlineData("nonsense")]
    [InlineData("BLU2.!!.??")]
    public void Verify_Garbage_IsInvalid(string junk) => Verify(junk, Iat).State.Should().Be(BluMembershipState.Invalid);

    [Theory]
    [InlineData("3|{d}|1800000000|1800604800|1808640000")]
    [InlineData("2|{d}|1800000000|1800604800")]
    [InlineData("2|{d}|0|1800604800|1808640000")]
    [InlineData("2|{d}|1800000000|1800000000|1808640000")]
    [InlineData("2|{d}|1800000000|1800604800|1800604799")]
    [InlineData("2|{d}|1800000000|1800604800|99999999999999999999")]
    public void GetCurrent_SignedButBadPayload_IsNotActive(string payload)
    {
        File.WriteAllText(_path, $"{Code}\n{Sign(payload.Replace("{d}", MyDevice))}\n");

        Service().GetCurrent().IsActive.Should().BeFalse();
    }

    [Fact]
    public void GetCurrent_ValidFile_IsActiveAndLeavesFileUntouched()
    {
        var content = $" blu-oooo 0000-0000-0000\n{MyToken()}\n{Iat}\n2\n0\n";
        File.WriteAllText(_path, content);
        var written = File.GetLastWriteTimeUtc(_path);

        Service().GetCurrent().IsActive.Should().BeTrue();

        File.ReadAllText(_path).Should().Be(content);
        File.GetLastWriteTimeUtc(_path).Should().Be(written);
    }

    [Fact]
    public void GetCurrent_FileOpenForWritingElsewhere_StillReads()
    {
        File.WriteAllText(_path, $"{Code}\n{MyToken()}");
        using var writer = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        Service().GetCurrent().IsActive.Should().BeTrue();
    }

    [Fact]
    public void GetCurrent_OtherPcOrNoIdentifier_IsWrongDevice()
    {
        File.WriteAllText(_path, $"{Code}\n{MyToken()}\n");

        Service(machine: [1]).GetCurrent().State.Should().Be(BluMembershipState.WrongDevice);
        Service(machine: []).GetCurrent().State.Should().Be(BluMembershipState.WrongDevice);
    }

    [Fact]
    public void GetCurrent_LastSeenLine_DetectsClockRollback()
    {
        File.WriteAllText(_path, $"{Code}\n{MyToken()}\n{Iat + 50 * Day}\n");

        Service().GetCurrent().State.Should().Be(BluMembershipState.ClockWrong);
    }

    [Fact]
    public void GetCurrent_MissingFile_IsNone()
        => Service().GetCurrent().Should().Be(new BluMembershipInfo(BluMembershipState.None, null));

    [Theory]
    [InlineData("")]
    [InlineData("BLU-0000-0000-0000-0000")]
    [InlineData("BLU-0000-0000-0000-0000\n")]
    [InlineData("BLU-0000-0000-0000-0000\nBLU2.MnxhYW")]
    [InlineData("garbage\ngarbage\ngarbage\n")]
    [InlineData("\0\0\0\0")]
    public void GetCurrent_GarbageOrPartialFile_IsFree(string content)
    {
        File.WriteAllText(_path, content);

        Service().GetCurrent().IsActive.Should().BeFalse();
    }

    [Fact]
    public void GetCurrent_FailingDependency_IsFreeWithoutThrowing()
    {
        File.WriteAllText(_path, $"{Code}\n{MyToken()}\n");
        var failing = new BluMembershipService(_path, () => DateTimeOffset.UtcNow, () => throw new InvalidOperationException(), TestKey);

        failing.GetCurrent().State.Should().Be(BluMembershipState.None);
    }

    [Fact]
    [Trait("OS", "Windows")] // share locks are only enforced there
    public void GetCurrent_LockedFile_IsFreeWithoutThrowing()
    {
        File.WriteAllText(_path, $"{Code}\n{MyToken()}\n");
        using var locked = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Service().GetCurrent().State.Should().Be(BluMembershipState.None);
    }

    [Theory]
    [InlineData(" blu-abcd efgh-jkmn-pqrs\n", "BLU-ABCD-EFGH-JKMN-PQRS")]
    [InlineData("BLU-OOOO-IIII-LLLL-0000", "BLU-0000-1111-1111-0000")]
    [InlineData("BLU-ABCD", "")]
    [InlineData("XYZ-ABCD-EFGH-JKMN-PQRS", "")]
    [InlineData("BLU-ABCD-EFGH-JKMN-PQRU", "")]
    [InlineData("BLU-ABCD-EFGH-JKMN-PQR\"", "")]
    public void NormalizeCode_MatchesReFix(string typed, string expected)
        => BluMembershipService.NormalizeCode(typed).Should().Be(expected);

    [Fact]
    public void DeviceTag_HashesRawMachineBytes()
    {
        byte[] machine = [.. "guid|"u8, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

        // Computed independently with sha256sum.
        BluMembershipService.DeviceTag(machine, Code).Should()
            .Be("8e981ff28f58cd5a6e34401a523f3b3359f57eff8950335f14230096ebc4fbcd");
        BluMembershipService.DeviceTag([], Code).Should().BeEmpty();
        BluMembershipService.DeviceTag(null, Code).Should().BeEmpty();
    }

    // RawSMBIOSData: 8-byte header, then structures of [type, length, ...] + strings ended by a double zero.
    private static byte[] Smbios(params byte[][] structures) => [.. new byte[8], .. structures.SelectMany(s => s)];

    private static byte[] Structure(byte type, int length, string strings = "")
    {
        var s = new byte[length];
        s[0] = type;
        s[1] = (byte)length;
        for (var i = 8; i < length; i++) s[i] = (byte)i;
        return [.. s, .. Encoding.ASCII.GetBytes(strings), 0, 0];
    }

    [Fact]
    public void ParseSmbiosUuid_SkipsEarlierStructuresAndTheirStrings()
    {
        var raw = Smbios(Structure(0, 24, "Vendor\0Version"), Structure(1, 27, "Maker"));

        BluMembershipService.ParseSmbiosUuid(raw).Should().Equal(Enumerable.Range(8, 16).Select(i => (byte)i));
    }

    [Fact]
    public void ParseSmbiosUuid_MissingShortOrTruncated_IsNull()
    {
        BluMembershipService.ParseSmbiosUuid([]).Should().BeNull();
        BluMembershipService.ParseSmbiosUuid(new byte[8]).Should().BeNull();
        BluMembershipService.ParseSmbiosUuid(Smbios(Structure(0, 24))).Should().BeNull();
        BluMembershipService.ParseSmbiosUuid(Smbios(Structure(1, 23))).Should().BeNull();
        BluMembershipService.ParseSmbiosUuid(Smbios(Structure(1, 27))[..20]).Should().BeNull();
        BluMembershipService.ParseSmbiosUuid(Smbios([0, 2, 0, 0], Structure(1, 27))).Should().BeNull();
    }

    [Fact]
    public void AddBlueStar_RegistersMembershipWithTheEmbeddedKey()
    {
        var services = new ServiceCollection();
        services.AddBlueStar();

        services.Should().ContainSingle(d => d.ServiceType == typeof(IBluMembership)
            && d.ImplementationType == typeof(BluMembershipService) && d.Lifetime == ServiceLifetime.Singleton);
        // The production key is a real P-256 point, not the fixture one.
        BluMembershipService.PublicKey.Should().HaveCount(64);
        BluMembershipService.PublicKey.SequenceEqual(TestKey).Should().BeFalse();
        using var imported = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = BluMembershipService.PublicKey[..32], Y = BluMembershipService.PublicKey[32..] }
        });
    }
}
