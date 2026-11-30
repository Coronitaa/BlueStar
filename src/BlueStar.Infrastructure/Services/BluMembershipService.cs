using System.Buffers.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using BlueStar.Core.Interfaces;
using Microsoft.Win32;

namespace BlueStar.Infrastructure.Services;

/// <summary>
/// Offline, read-only check of the BLU licence ReFix writes to %APPDATA%\ReFix\blu.lic.
/// Port of ReFix's src/overlay/blu_license.cpp (GPL-3.0-or-later). Nothing here logs, writes or uses the network.
/// </summary>
public sealed class BluMembershipService : IBluMembership
{
    private const long ClockSlack = 2 * 24 * 60 * 60;
    private const int MaxToken = 1024, MaxFile = 4096, CodeChars = 16;
    private const string CodeAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // Crockford base32: no I, L, O, U

    // Public half of the BLU signing key (ReFix blu_keys.h): it can only check licences, never create them.
    internal static readonly byte[] PublicKey =
        Convert.FromHexString(
            "10f5f3c9716b7fe551121a987518c8081dfbec47dc4f70d698b0b821adfbd1de" +
            "6a5f0014dbc8ac6a2588b1ba8013317cd3893b6c498ab4eb811d7b0655d0469f");

    private static readonly BluMembershipInfo Free = new(BluMembershipState.None, null);
    private static readonly BluMembershipInfo Invalid = new(BluMembershipState.Invalid, null);

    private readonly string? _path;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<byte[]?> _machineId;
    private readonly byte[] _publicKey;

    public BluMembershipService()
        : this(DefaultPath(), () => DateTimeOffset.UtcNow, CurrentMachineId, PublicKey)
    {
    }

    /// <summary>The licence file shared with ReFix; null where there is none.</summary>
    internal static string? DefaultPath() => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReFix", "blu.lic")
        : null;

    internal static byte[]? CurrentMachineId() => OperatingSystem.IsWindows() ? ReadMachineId() : null;

    internal BluMembershipService(string? path, Func<DateTimeOffset> now, Func<byte[]?> machineId, byte[] publicKey)
    {
        _path = path;
        _now = now;
        _machineId = machineId;
        _publicKey = publicKey;
    }

    public BluMembershipInfo GetCurrent()
    {
        try
        {
            if (_path is null || !File.Exists(_path)) return Free;

            // Lines: code, token, lastSeen, slots, slotLost (the last two do not change the state).
            var lines = ReadShared(_path).Split('\n');
            if (lines.Length < 2 || lines is [_, ""]) return Free; // no token line yet

            var code = NormalizeCode(lines[0]);
            if (code.Length == 0) return Invalid;

            var lastSeen = lines.Length > 2 ? ParseLeadingNumber(lines[2]) : 0;
            var info = Verify(lines[1], DeviceTag(_machineId(), code), _publicKey, _now().ToUnixTimeSeconds(), lastSeen);
            return lines.Length > 4 && lines[4] == "1" ? info with { SlotLost = true } : info;
        }
        catch (Exception)
        {
            // Deliberately silent: any failure is the free tier, and the details could include licence data.
            return Free;
        }
    }

    // ReFix may be rewriting the file: never block it. A partial read just fails verification.
    internal static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[MaxFile];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    /// <summary>Canonical "BLU-XXXX-XXXX-XXXX-XXXX", or "" if it is not a code.</summary>
    internal static string NormalizeCode(string typed)
    {
        var plain = new StringBuilder();
        foreach (var c in typed)
        {
            if (char.IsAsciiLetterOrDigit(c)) plain.Append(char.ToUpperInvariant(c));
            else if (c is not ('-' or ' ' or '\t' or '\r' or '\n')) return "";
            if (plain.Length > 3 + CodeChars) return "";
        }

        if (plain.Length != 3 + CodeChars || !plain.ToString().StartsWith("BLU", StringComparison.Ordinal)) return "";

        var code = new StringBuilder("BLU");
        for (var i = 0; i < CodeChars; i++)
        {
            var c = plain[3 + i] switch { 'O' => '0', 'I' or 'L' => '1', var other => other }; // usual misreadings
            if (!CodeAlphabet.Contains(c)) return "";
            if (i % 4 == 0) code.Append('-');
            code.Append(c);
        }

        return code.ToString();
    }

    /// <summary>SHA-256 of this PC's identifier and the code, as 64 hex characters; "" without an identifier.</summary>
    internal static string DeviceTag(byte[]? machineId, string code)
    {
        if (machineId is not { Length: > 0 }) return "";
        byte[] data = [.. "ReFix-BLU-device|"u8, .. machineId, (byte)'|', .. Encoding.ASCII.GetBytes(code)];
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    /// <summary>Token "BLU2.payload.signature"; payload "2|device|issued|token_exp|member_exp" (unix seconds).</summary>
    internal static BluMembershipInfo Verify(string token, string deviceTag, byte[] publicKey, long now, long lastSeen)
        => Verify(token, deviceTag, publicKey, now, lastSeen, out _);

    /// <summary>As above; <paramref name="issued"/> is the token's server time once its signature checks out.</summary>
    internal static BluMembershipInfo Verify(string token, string deviceTag, byte[] publicKey, long now, long lastSeen, out long issued)
    {
        issued = 0;
        if (token.Length > MaxToken || !token.StartsWith("BLU2.", StringComparison.Ordinal)) return Invalid;
        var dot = token.IndexOf('.', 5);
        if (dot < 0) return Invalid;
        var payload = FromBase64Url(token[5..dot]);
        var signature = FromBase64Url(token[(dot + 1)..]);
        if (payload is null || signature is not { Length: 64 }) return Invalid;

        using var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = publicKey[..32], Y = publicKey[32..] }
        });
        // The signature covers everything before the second dot, version prefix included.
        if (!key.VerifyData(Encoding.ASCII.GetBytes(token[..dot]), signature, HashAlgorithmName.SHA256)) return Invalid;

        var fields = Encoding.UTF8.GetString(payload).Split('|');
        if (fields.Length < 5 || fields[0] != "2") return Invalid;
        issued = ParseLeadingNumber(fields[2]);
        long tokenExp = ParseLeadingNumber(fields[3]), memberExp = ParseLeadingNumber(fields[4]);
        if (issued <= 0 || tokenExp <= issued || memberExp < tokenExp) return Invalid;
        if (deviceTag.Length == 0 || fields[1] != deviceTag) return new(BluMembershipState.WrongDevice, null);

        // `issued` is the server's time of this activation, so a clock set before it is wrong.
        var state = now + ClockSlack < Math.Max(issued, lastSeen) ? BluMembershipState.ClockWrong
            : now < tokenExp && lastSeen < tokenExp ? BluMembershipState.Active
            : BluMembershipState.Expired;
        return new(state, DateTimeOffset.FromUnixTimeSeconds(memberExp));
    }

    private static byte[]? FromBase64Url(string text)
    {
        // The decoder alone would also accept padding and whitespace, which ReFix rejects.
        if (text.Length == 0 || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
        var bytes = new byte[Base64Url.GetMaxDecodedLength(text.Length)];
        try
        {
            return Base64Url.TryDecodeFromChars(text, bytes, out var written) ? bytes[..written] : null;
        }
        catch (FormatException) // it still throws on an impossible length or stray trailing bits
        {
            return null;
        }
    }

    // Like C's atoll: leading blanks, optional sign, digits up to the first other character; 0 if none.
    internal static long ParseLeadingNumber(string text)
    {
        var s = text.AsSpan().TrimStart();
        var end = s.Length > 0 && s[0] is '+' or '-' ? 1 : 0;
        while (end < s.Length && char.IsAsciiDigit(s[end])) end++;
        if (long.TryParse(s[..end], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)) return value;
        if (end == 0 || !char.IsAsciiDigit(s[end - 1])) return 0;
        return s[0] == '-' ? long.MinValue : long.MaxValue; // overflow saturates
    }

    // This PC's identifier: MachineGuid, plus "|" and the 16 raw bytes of the SMBIOS UUID when there is one.
    [SupportedOSPlatform("windows")]
    private static byte[]? ReadMachineId()
    {
        // Every Wine / Proton prefix has its own MachineGuid: ReFix uses the Linux machine's there.
        const string linuxIdFile = @"Z:\etc\machine-id";
        if (NativeLibrary.TryLoad("ntdll.dll", out var ntdll) && NativeLibrary.TryGetExport(ntdll, "wine_get_version", out _)
            && File.Exists(linuxIdFile)
            && File.ReadAllText(linuxIdFile).Split('\n')[0] is { Length: > 0 } linuxId)
            return Encoding.UTF8.GetBytes("linux|" + linuxId);

        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var cryptography = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        if (cryptography?.GetValue("MachineGuid") is not string { Length: > 0 } guid) return null;

        const uint rawSmbios = 0x52534D42; // 'RSMB'
        var raw = new byte[GetSystemFirmwareTable(rawSmbios, 0, null, 0)];
        var uuid = GetSystemFirmwareTable(rawSmbios, 0, raw, (uint)raw.Length) == raw.Length ? ParseSmbiosUuid(raw) : null;
        byte[] id = Encoding.UTF8.GetBytes(guid);
        return uuid is null ? id : [.. id, (byte)'|', .. uuid];
    }

    /// <summary>The UUID of the "system information" (type 1) structure in a RawSMBIOSData table, or null.</summary>
    internal static byte[]? ParseSmbiosUuid(byte[] raw)
    {
        for (var p = 8; p + 4 <= raw.Length;) // 8: the RawSMBIOSData header
        {
            int type = raw[p], length = raw[p + 1];
            if (length < 4 || p + length > raw.Length) break;
            if (type == 1 && length >= 24) return raw[(p + 8)..(p + 24)];

            var next = p + length; // skip the strings that follow, ended by a double zero
            while (next + 1 < raw.Length && (raw[next] != 0 || raw[next + 1] != 0)) next++;
            p = next + 2;
        }

        return null;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetSystemFirmwareTable(uint provider, uint tableId, byte[]? buffer, uint size);
}
