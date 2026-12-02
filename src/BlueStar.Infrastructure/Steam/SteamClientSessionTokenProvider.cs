using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Steam;

/// <summary>
/// Reads the active desktop Steam client's ConnectCache session token when Steam is running
/// and logged in, used solely as a last-resort download fallback when anonymous Steam sessions
/// cannot obtain a depot key or manifest request code.
/// </summary>
public sealed partial class SteamClientSessionTokenProvider : ISteamActiveUserTokenProvider
{
    private readonly ISteamStatusService _steamStatus;
    private readonly ILogger<SteamClientSessionTokenProvider> _logger;

    public SteamClientSessionTokenProvider(
        ISteamStatusService steamStatus,
        ILogger<SteamClientSessionTokenProvider> logger)
    {
        _steamStatus = steamStatus ?? throw new ArgumentNullException(nameof(steamStatus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [GeneratedRegex(@"""ConnectCache""\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ConnectCacheRegex();

    [GeneratedRegex(@"""(?<key>[^""]+)""\s+""(?<val>[^""]+)""")]
    private static partial Regex VdfPairRegex();

    public Task<SteamActiveUserToken?> TryGetActiveUserTokenAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        _steamStatus.CheckStatusNow();
        var status = _steamStatus.CurrentStatus;
        if (!status.IsRunning)
        {
            return Task.FromResult<SteamActiveUserToken?>(null);
        }

        var accountName = status.AccountName;
        if (string.IsNullOrWhiteSpace(accountName) || !Ascii.IsValid(accountName))
        {
            var steamPath = ShortcutHelper.GetSteamPath();
            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                var loginUsersFile = Path.Combine(steamPath, "config", "loginusers.vdf");
                if (File.Exists(loginUsersFile))
                {
                    var (_, vdfAccount) = SteamStatusService.ParseLoginUsers(loginUsersFile, status.SteamId64);
                    if (!string.IsNullOrWhiteSpace(vdfAccount))
                    {
                        accountName = vdfAccount;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(accountName))
        {
            return Task.FromResult<SteamActiveUserToken?>(null);
        }

        foreach (var path in GetCandidateLocalVdfPaths())
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(path)) continue;

            try
            {
                var content = File.ReadAllText(path, Encoding.UTF8);
                var token = TryReadTokenFromVdfContent(content, accountName, status.SteamId64);
                if (token != null)
                {
                    return Task.FromResult<SteamActiveUserToken?>(token);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not inspect Steam session file {Path}", path);
            }
        }

        return Task.FromResult<SteamActiveUserToken?>(null);
    }

    internal static SteamActiveUserToken? TryReadTokenFromVdfContent(
        string vdfContent,
        string accountName,
        ulong? steamId64,
        Func<byte[], byte[], byte[]>? decryptDpapi = null)
    {
        if (string.IsNullOrWhiteSpace(vdfContent) || string.IsNullOrWhiteSpace(accountName))
            return null;

        var cacheMatch = ConnectCacheRegex().Match(vdfContent);
        if (!cacheMatch.Success)
            return null;

        decryptDpapi ??= OperatingSystem.IsWindows() ? UnprotectWindowsDpapi : null;

        var entropies = BuildEntropyCandidates(accountName);
        foreach (Match pair in VdfPairRegex().Matches(cacheMatch.Groups["body"].Value))
        {
            var rawVal = pair.Groups["val"].Value.Trim();
            if (string.IsNullOrWhiteSpace(rawVal)) continue;

            // Plaintext JWT (some non-Windows Steam builds store unencrypted ConnectCache JWTs)
            if (IsMatchingValidClientJwt(rawVal, steamId64))
            {
                return new SteamActiveUserToken(accountName, rawVal);
            }

            if (decryptDpapi == null || rawVal.Length % 2 != 0) continue;

            byte[]? cipherBytes = TryDecodeHex(rawVal);
            if (cipherBytes == null) continue;

            foreach (var entropy in entropies)
            {
                try
                {
                    var plainBytes = decryptDpapi(cipherBytes, entropy);
                    var candidate = Encoding.UTF8.GetString(plainBytes).TrimEnd('\0', ' ', '\r', '\n');
                    if (IsMatchingValidClientJwt(candidate, steamId64))
                    {
                        return new SteamActiveUserToken(accountName, candidate);
                    }
                }
                catch
                {
                    // Entry belongs to another account or cannot be decrypted
                }
            }
        }

        return null;
    }

    private static byte[] UnprotectWindowsDpapi(byte[] cipherBytes, byte[] entropy)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        return ProtectedData.Unprotect(cipherBytes, entropy, DataProtectionScope.CurrentUser);
    }

    private static IEnumerable<byte[]> BuildEntropyCandidates(string accountName)
    {
        var lower = accountName.Trim().ToLowerInvariant();
        yield return Encoding.UTF8.GetBytes(lower);
        if (!string.Equals(lower, accountName.Trim(), StringComparison.Ordinal))
        {
            yield return Encoding.UTF8.GetBytes(accountName.Trim());
        }
    }

    private static byte[]? TryDecodeHex(string hex)
    {
        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static bool IsMatchingValidClientJwt(string token, ulong? expectedSteamId64)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var parts = token.Split('.');
        if (parts.Length != 3 || !parts[0].StartsWith("ey", StringComparison.Ordinal))
            return false;

        try
        {
            var padded = parts[1].Replace('-', '+').Replace('_', '/');
            var mod = padded.Length % 4;
            if (mod != 0) padded = padded.PadRight(padded.Length + (4 - mod), '=');

            var payloadBytes = Convert.FromBase64String(padded);
            using var doc = JsonDocument.Parse(payloadBytes);
            var root = doc.RootElement;

            if (!root.TryGetProperty("iss", out var iss) ||
                !string.Equals(iss.GetString(), "steam", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (root.TryGetProperty("exp", out var expProp) && expProp.TryGetInt64(out var expUnix))
            {
                if (expUnix <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                    return false;
            }

            var hasClientAud = false;
            if (root.TryGetProperty("aud", out var audProp) && audProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in audProp.EnumerateArray())
                {
                    if (string.Equals(a.GetString(), "client", StringComparison.OrdinalIgnoreCase))
                    {
                        hasClientAud = true;
                        break;
                    }
                }
            }
            if (!hasClientAud) return false;

            if (expectedSteamId64.HasValue && root.TryGetProperty("sub", out var subProp))
            {
                var sub = subProp.GetString();
                if (!string.Equals(sub, expectedSteamId64.Value.ToString(), StringComparison.Ordinal))
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<string> GetCandidateLocalVdfPaths()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                var winLocal = Path.Combine(localAppData, "Steam", "local.vdf");
                if (seen.Add(winLocal)) yield return winLocal;
            }
        }

        var steamPath = ShortcutHelper.GetSteamPath();
        if (!string.IsNullOrWhiteSpace(steamPath))
        {
            foreach (var rel in new[] { "config\\local.vdf", "local.vdf", "config\\config.vdf" })
            {
                var normalized = Path.Combine(steamPath, rel.Replace('\\', Path.DirectorySeparatorChar));
                if (seen.Add(normalized)) yield return normalized;
            }
        }

        if (OperatingSystem.IsLinux())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                foreach (var p in new[]
                {
                    Path.Combine(home, ".local", "share", "Steam", "config", "local.vdf"),
                    Path.Combine(home, ".local", "share", "Steam", "config", "config.vdf"),
                    Path.Combine(home, ".steam", "steam", "config", "local.vdf"),
                    Path.Combine(home, ".steam", "steam", "config", "config.vdf"),
                })
                {
                    if (seen.Add(p)) yield return p;
                }
            }
        }
    }
}
