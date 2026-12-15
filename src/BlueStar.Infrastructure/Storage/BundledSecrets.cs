using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlueStar.Infrastructure.Storage;

/// <summary>
/// API keys that release builds ship with (DepotBox and the mod providers). build-release.ps1 encrypts them into
/// <see cref="FileName"/> next to the executable with a random per-build key that only exists inside this assembly
/// (AssemblyMetadata "BundledSecretsKey"), so they are never written in plain text to settings.json, the user's
/// AppData or the repository. They are only decrypted in memory.
/// </summary>
public sealed record BundledSecrets
{
    /// <summary>Encrypted secrets file shipped next to BlueStar.exe.</summary>
    public const string FileName = "bluestar.dat";

    private const string KeyMetadataName = "BundledSecretsKey";
    private const int IvLength = 16;
    private const int MacLength = 32;

    [JsonPropertyName("defaultApiKey")] public string? DefaultApiKey { get; init; }
    [JsonPropertyName("curseForge")] public string? CurseForge { get; init; }
    [JsonPropertyName("nexusMods")] public string? NexusMods { get; init; }
    [JsonPropertyName("modIo")] public string? ModIo { get; init; }
    [JsonPropertyName("thunderstore")] public string? Thunderstore { get; init; }
    [JsonPropertyName("modIoApiUrl")] public string? ModIoApiUrl { get; init; }
    [JsonPropertyName("communityStatsUrl")] public string? CommunityStatsUrl { get; init; }
    [JsonPropertyName("emulatorRatingsUrl")] public string? EmulatorRatingsUrl { get; init; }
    [JsonPropertyName("bluActivateUrl")] public string? BluActivateUrl { get; init; }
    [JsonPropertyName("workshopWorkerUrl")] public string? WorkshopWorkerUrl { get; init; }

    /// <summary>Loads the secrets shipped with this build, or null for builds without them (e.g. development).</summary>
    public static BundledSecrets? Load(string? baseDirectory = null)
    {
        var key = BuildKey();
        if (key != null)
        {
            var path = Path.Combine(baseDirectory ?? AppContext.BaseDirectory, FileName);
            if (File.Exists(path))
            {
                try
                {
                    var secrets = Decrypt(File.ReadAllText(path).Trim(), key);
                    if (secrets != null)
                    {
                        return secrets;
                    }
                }
                catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException)
                {
                    // Fall back to modkeys.json below
                }
            }
        }

        // Development fallback: check for modkeys.json and depotbox.key in app directory or parent directories
        return LoadFromDevelopmentSecrets(baseDirectory);
    }

    private static BundledSecrets? LoadFromDevelopmentSecrets(string? baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            return SearchUpwardsForDevelopmentSecrets(baseDirectory);
        }

        var found = SearchUpwardsForDevelopmentSecrets(AppContext.BaseDirectory);
        if (found != null) return found;

        found = SearchUpwardsForDevelopmentSecrets(Directory.GetCurrentDirectory());
        if (found != null) return found;

        return SearchUpwardsForDevelopmentSecrets(AppDomain.CurrentDomain.BaseDirectory);
    }

    private static BundledSecrets? SearchUpwardsForDevelopmentSecrets(string startDirectory)
    {
        try
        {
            var dir = Path.GetFullPath(startDirectory);
            BundledSecrets? secrets = null;
            string? depotKey = null;
            string? gitMainWorktreeRoot = null;

            for (int i = 0; i < 12 && !string.IsNullOrEmpty(dir); i++)
            {
                TryReadSecretsInDirectory(dir, ref secrets, ref depotKey);

                if (gitMainWorktreeRoot == null)
                {
                    gitMainWorktreeRoot = TryResolveGitMainWorktreeRoot(dir);
                }

                if (secrets != null && !string.IsNullOrWhiteSpace(depotKey))
                {
                    break;
                }

                var parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }

            if ((secrets == null || string.IsNullOrWhiteSpace(depotKey)) && !string.IsNullOrWhiteSpace(gitMainWorktreeRoot))
            {
                TryReadSecretsInDirectory(gitMainWorktreeRoot, ref secrets, ref depotKey);
            }

            if (!string.IsNullOrWhiteSpace(depotKey))
            {
                var existingKey = secrets?.DefaultApiKey?.Trim();
                bool existingIsReal = !string.IsNullOrWhiteSpace(existingKey) &&
                                      !string.Equals(existingKey, "YOUR-API-KEY", StringComparison.OrdinalIgnoreCase);
                secrets = (secrets ?? new BundledSecrets()) with
                {
                    DefaultApiKey = existingIsReal ? existingKey : depotKey
                };
            }

            return secrets;
        }
        catch
        {
            // Ignore dev read errors
        }
        return null;
    }

    private static void TryReadSecretsInDirectory(string dir, ref BundledSecrets? secrets, ref string? depotKey)
    {
        if (secrets == null)
        {
            var modKeysCandidate = Path.Combine(dir, "modkeys.json");
            if (File.Exists(modKeysCandidate))
            {
                var json = File.ReadAllText(modKeysCandidate).TrimStart('\uFEFF');
                secrets = JsonSerializer.Deserialize<BundledSecrets>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
        }

        if (string.IsNullOrWhiteSpace(depotKey))
        {
            var depotJsonCandidate = Path.Combine(dir, "depotkey.json");
            if (File.Exists(depotJsonCandidate))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(depotJsonCandidate));
                    if (doc.RootElement.TryGetProperty("DepotBox", out var prop) || doc.RootElement.TryGetProperty("defaultApiKey", out prop))
                    {
                        var val = prop.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val) && val != "YOUR-API-KEY")
                        {
                            depotKey = val;
                        }
                    }
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(depotKey))
            {
                var depotKeyCandidate = Path.Combine(dir, "depotbox.key");
                if (File.Exists(depotKeyCandidate))
                {
                    var val = File.ReadAllText(depotKeyCandidate).Trim();
                    if (!string.IsNullOrWhiteSpace(val) && val != "YOUR-API-KEY")
                    {
                        depotKey = val;
                    }
                }
            }
        }
    }

    private static string? TryResolveGitMainWorktreeRoot(string directory)
    {
        try
        {
            var dotGitFile = Path.Combine(directory, ".git");
            if (!File.Exists(dotGitFile)) return null;

            var firstLine = File.ReadLines(dotGitFile).FirstOrDefault()?.Trim();
            if (string.IsNullOrWhiteSpace(firstLine) || !firstLine.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                return null;

            var rawGitDir = firstLine["gitdir:".Length..].Trim();
            var resolvedGitDir = Path.IsPathRooted(rawGitDir)
                ? Path.GetFullPath(rawGitDir)
                : Path.GetFullPath(Path.Combine(directory, rawGitDir));

            // Standard git worktree layout: <mainRepo>/.git/worktrees/<worktreeName>
            var worktreesDir = Directory.GetParent(resolvedGitDir);
            if (worktreesDir != null && string.Equals(worktreesDir.Name, "worktrees", StringComparison.OrdinalIgnoreCase))
            {
                var commonGitDir = worktreesDir.Parent;
                if (commonGitDir != null && string.Equals(commonGitDir.Name, ".git", StringComparison.OrdinalIgnoreCase))
                {
                    return commonGitDir.Parent?.FullName;
                }
            }
        }
        catch { }

        return null;
    }

    /// <summary>
    /// Decrypts base64(iv | AES-256-CBC ciphertext | HMAC-SHA256(iv | ciphertext)). The 64-byte key holds the AES key
    /// followed by the HMAC key. Throws <see cref="CryptographicException"/> when the MAC does not match.
    /// </summary>
    internal static BundledSecrets? Decrypt(string payload, byte[] key)
    {
        if (key.Length != 64) throw new CryptographicException("Invalid bundled secrets key.");

        var data = Convert.FromBase64String(payload);
        if (data.Length < IvLength + 16 + MacLength) throw new CryptographicException("Bundled secrets are truncated.");

        var signed = data.AsSpan(0, data.Length - MacLength);
        var mac = data.AsSpan(data.Length - MacLength);
        if (!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key.AsSpan(32, 32), signed), mac))
        {
            throw new CryptographicException("Bundled secrets failed verification.");
        }

        using var aes = Aes.Create();
        aes.Key = key[..32];
        var plain = aes.DecryptCbc(signed[IvLength..], signed[..IvLength], PaddingMode.PKCS7);
        return JsonSerializer.Deserialize<BundledSecrets>(Encoding.UTF8.GetString(plain));
    }

    /// <summary>Counterpart of <see cref="Decrypt"/>; build-release.ps1 does the same in PowerShell.</summary>
    internal static string Encrypt(BundledSecrets secrets, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key[..32];
        var iv = RandomNumberGenerator.GetBytes(IvLength);
        var cipher = aes.EncryptCbc(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(secrets)), iv, PaddingMode.PKCS7);
        var signed = iv.Concat(cipher).ToArray();
        return Convert.ToBase64String(signed.Concat(HMACSHA256.HashData(key.AsSpan(32, 32), signed)).ToArray());
    }

    private static byte[]? BuildKey()
    {
        var value = typeof(BundledSecrets).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == KeyMetadataName)?.Value
            ?? Assembly.GetEntryAssembly()?
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == KeyMetadataName)?.Value
            ?? AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a =>
            {
                try { return a.GetCustomAttributes<AssemblyMetadataAttribute>(); }
                catch { return []; }
            })
            .FirstOrDefault(a => a.Key == KeyMetadataName)?.Value
            ?? Environment.GetEnvironmentVariable("BLUESTAR_SECRETS_KEY");

        if (string.IsNullOrWhiteSpace(value)) return null;

        try
        {
            var key = Convert.FromBase64String(value);
            return key.Length == 64 ? key : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
