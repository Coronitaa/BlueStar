using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BlueStar.Core.Helpers;

/// <summary>
/// Result of a shortcut creation operation.
/// </summary>
public record ShortcutCreationResult(bool Success, string Message, IReadOnlyList<string> CreatedPaths);

/// <summary>
/// Helper methods for discovering game executables and creating Windows shell shortcuts (.lnk) and Steam shortcuts (shortcuts.vdf + grid artwork).
/// </summary>
public static class ShortcutHelper
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        DefaultRequestHeaders =
        {
            { "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36" }
        }
    };

    private static readonly string[] ExcludedExePrefixes =
    [
        "unitycrashhandler",
        "crashpad_handler",
        "dxsetup",
        "vcredist",
        "dotnetfx",
        "unins",
        "setup",
        "easyanticheat",
        "epiconlineservices",
        "ue4prereqsetup",
        "ue5prereqsetup",
        "steam_api",
        "steamclient",
        "installer",
        "cleanup",
        "touchup",
        "support",
        "redist",
        // .NET / runtime installers shipped under _CommonRedist (e.g. Overcooked AYCE, issue #4):
        // NDP48-x86-x64-AllOS-ENU.exe, windowsdesktop-runtime-*.exe, dotnet-*-win-x64.exe
        "ndp4",
        "ndp35",
        "dotnet",
        "windowsdesktop",
        "aspnetcore",
        "dxwebsetup",
        "oalinst",
        "xnafx",
        "vc_redist",
        "webview2"
    ];

    // Directory names that only ever hold prerequisite installers, never the game itself.
    // Matching by path segment (not substring) so a game folder like "Redistopia" stays valid.
    private static readonly HashSet<string> RedistributableDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "_commonredist", "commonredist", "_redist", "redist", "redists",
        "redistributable", "redistributables", "prerequisite", "prerequisites",
        "prereq", "prereqs", "dotnet", "directx", "vcredist"
    };

    /// <summary>
    /// True when <paramref name="path"/> lives inside a prerequisite/redistributable folder
    /// (e.g. <c>_CommonRedist\DotNet\4.8\NDP48-...exe</c>). Such executables and any stray
    /// ReFix.ini next to them must never be treated as the game (BlueStar issue #4).
    /// When <paramref name="installPath"/> is given only segments below it are considered,
    /// so a game installed under a folder literally named e.g. "DotNet" is unaffected.
    /// </summary>
    public static bool IsInRedistributableDirectory(string? path, string? installPath = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var candidate = path;
        if (!string.IsNullOrWhiteSpace(installPath))
        {
            try { candidate = Path.GetRelativePath(installPath, path); }
            catch { candidate = path; }
        }
        var segments = candidate.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '\\', '/'],
            StringSplitOptions.RemoveEmptyEntries);
        // The last segment is the file name itself; only directory segments count.
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (RedistributableDirectoryNames.Contains(segments[i]))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Optional platform-specific delegate to convert image bytes (PNG, JPG, BMP, etc.) into a valid multi-size Windows .ico container.
    /// Signature: (inputImageBytes) -> icoBytes
    /// </summary>
    public static Func<byte[], byte[]>? ImageToIcoConverter { get; set; }

    /// <summary>
    /// Ensures that the provided icon path resolves to a valid .ico file. If the path points to
    /// an image format that Windows shortcuts cannot use (such as .png or .jpg), attempts to find a
    /// sibling .ico file or convert the image to .ico using ImageToIcoConverter.
    /// </summary>
    public static string? EnsureIcoPath(string? candidatePath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || !File.Exists(candidatePath))
            return candidatePath;

        if (candidatePath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            return candidatePath;

        var dir = Path.GetDirectoryName(candidatePath) ?? "";
        var nameNoExt = Path.GetFileNameWithoutExtension(candidatePath);

        var siblingIco = Path.Combine(dir, $"{nameNoExt}.ico");
        if (File.Exists(siblingIco))
            return siblingIco;

        var slotIco = Path.Combine(dir, "icon.ico");
        if (File.Exists(slotIco))
            return slotIco;

        if (ImageToIcoConverter != null)
        {
            try
            {
                var rawBytes = File.ReadAllBytes(candidatePath);
                var icoBytes = ImageToIcoConverter(rawBytes);
                if (icoBytes != null && icoBytes.Length > 0)
                {
                    File.WriteAllBytes(siblingIco, icoBytes);
                    return siblingIco;
                }
            }
            catch { }
        }

        return candidatePath;
    }

    /// <summary>
    /// Computes the IEEE 802.3 CRC32 hash of a UTF-8 string.
    /// </summary>
    public static uint ComputeCrc32(string input)
    {
        if (string.IsNullOrEmpty(input)) return 0;
        var bytes = Encoding.UTF8.GetBytes(input);
        uint crc = 0xFFFFFFFF;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                if ((crc & 1) != 0)
                    crc = (crc >> 1) ^ 0xEDB88320;
                else
                    crc >>= 1;
            }
        }
        return ~crc;
    }

    /// <summary>
    /// Finds all likely game executables inside the specified installation path.
    /// Filters out common crash handlers, redistributables, and uninstaller executables,
    /// and orders candidates so the most likely game executable appears first.
    /// </summary>
    public static List<string> FindGameExecutables(string installPath, string? gameName = null)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
            return [];

        try
        {
            var enumOptions = new EnumerationOptions
            {
                MaxRecursionDepth = 3,
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false
            };

            var exeFiles = Directory.GetFiles(installPath, "*.exe", enumOptions);
            var candidates = new List<string>();

            foreach (var exePath in exeFiles)
            {
                if (IsInRedistributableDirectory(exePath, installPath))
                {
                    continue;
                }

                var fileName = Path.GetFileNameWithoutExtension(exePath).ToLowerInvariant();
                if (ExcludedExePrefixes.Any(prefix => fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                                                      fileName.Contains(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                candidates.Add(exePath);
            }

            var cleanGameName = Regex.Replace(gameName ?? "", @"[^\p{L}\p{Nd}]", "").ToLowerInvariant();

            return candidates
                .OrderByDescending(path =>
                {
                    var name = Regex.Replace(Path.GetFileNameWithoutExtension(path) ?? "", @"[^\p{L}\p{Nd}]", "").ToLowerInvariant();
                    int score = 0;

                    // Root folder exe gets a bonus
                    var parentDir = Path.GetDirectoryName(path);
                    if (string.Equals(parentDir, installPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    {
                        score += 50;
                    }

                    // Game name matching bonus
                    if (!string.IsNullOrEmpty(cleanGameName))
                    {
                        if (name == cleanGameName) score += 100;
                        else if (name.Contains(cleanGameName) || cleanGameName.Contains(name)) score += 40;
                    }

                    // "Shipping" or "Win64" game binary bonus (common in Unreal / Unity games)
                    if (path.Contains("Win64", StringComparison.OrdinalIgnoreCase) || path.Contains("Shipping", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 30;
                    }

                    return score;
                })
                .ThenBy(path => path.Length)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static bool IsValidSteamDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return false;

        return File.Exists(Path.Combine(dir, "steam.exe")) || File.Exists(Path.Combine(dir, "Steam.exe"));
    }

    private static readonly string[] LinuxSteamCandidates =
    [
        ".steam/steam",
        ".steam/root",
        ".local/share/Steam",
        ".var/app/com.valvesoftware.Steam/.local/share/Steam",
        ".var/app/com.valvesoftware.Steam/data/Steam",
    ];

    /// <summary>
    /// Native Steam first, then Flatpak. Snap Steam is left out on purpose: its confinement cannot run Proton
    /// launched from outside, so BlueStar reports it as unsupported instead of half-working.
    /// </summary>
    public static string? FindLinuxSteamPath(string home)
    {
        foreach (var candidate in LinuxSteamCandidates)
        {
            var dir = Path.Combine(home, candidate);
            if (Directory.Exists(Path.Combine(dir, "steamapps")) || File.Exists(Path.Combine(dir, "steam.sh")))
                return dir;
        }

        return null;
    }

    /// <summary>
    /// Gets the Steam installation directory from the running process, Windows registry, or common directory locations.
    /// </summary>
    public static string? GetSteamPath()
    {
        if (OperatingSystem.IsLinux())
            return FindLinuxSteamPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        if (OperatingSystem.IsWindows())
        {
            // 1. Live running Steam process is 100% authoritative
            try
            {
                var steamProcesses = Process.GetProcessesByName("steam");
                if (steamProcesses.Length > 0 && steamProcesses[0].MainModule?.FileName is string exePath)
                {
                    var dir = Path.GetDirectoryName(exePath);
                    if (IsValidSteamDirectory(dir))
                        return dir;
                }
            }
            catch { }

            // 2. ActiveProcess SteamClientDll
            try
            {
                using var activeKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
                var clientDll = activeKey?.GetValue("SteamClientDll")?.ToString() ?? activeKey?.GetValue("SteamClientDll64")?.ToString();
                if (!string.IsNullOrWhiteSpace(clientDll))
                {
                    var dir = Path.GetDirectoryName(clientDll);
                    if (IsValidSteamDirectory(dir))
                        return dir;
                }
            }
            catch { }

            // 3. User registry SteamPath (must contain steam.exe to prevent hijacked/emulator paths)
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                var path = key?.GetValue("SteamPath")?.ToString();
                if (IsValidSteamDirectory(path))
                    return path;
            }
            catch { }

            // 4. Machine 32-bit registry
            try
            {
                using var keyLM = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
                var pathLM = keyLM?.GetValue("InstallPath")?.ToString();
                if (IsValidSteamDirectory(pathLM))
                    return pathLM;
            }
            catch { }

            // 5. Machine 64-bit registry
            try
            {
                using var keyLM64 = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
                var pathLM64 = keyLM64?.GetValue("InstallPath")?.ToString();
                if (IsValidSteamDirectory(pathLM64))
                    return pathLM64;
            }
            catch { }
        }

        // Common directory fallbacks
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        string?[] commonPaths =
        [
            string.IsNullOrWhiteSpace(programFilesX86) ? null : Path.Combine(programFilesX86, "Steam"),
            string.IsNullOrWhiteSpace(programFiles) ? null : Path.Combine(programFiles, "Steam"),
            @"C:\Steam", @"D:\Steam", @"E:\Steam", @"F:\Steam", @"G:\Steam"
        ];

        foreach (var p in commonPaths)
        {
            if (IsValidSteamDirectory(p))
                return p;
        }

        // Last resort: return any existing directory if steam.exe was not strictly verified
        foreach (var p in commonPaths)
        {
            if (!string.IsNullOrEmpty(p) && Directory.Exists(p))
                return p;
        }

        return null;
    }

    /// <summary>
    /// Checks whether a local Steam installation exists with a valid userdata directory.
    /// </summary>
    public static bool IsSteamInstalled()
    {
        var steamPath = GetSteamPath();
        if (string.IsNullOrWhiteSpace(steamPath)) return false;
        var userdata = Path.Combine(steamPath, "userdata");
        return Directory.Exists(userdata);
    }

    /// <summary>
    /// Builds a binary VDF entry for Steam's shortcuts.vdf file.
    /// </summary>
    public static byte[] BuildVdfEntry(int index, string appName, string exePath, string startDir, string? iconPath = null, string? launchOptions = null, uint? shortcutAppId = null)
    {
        // Steam keys a non-Steam shortcut's local playtime and grid artwork by this id. Callers that
        // retarget an existing shortcut (game exe -> BlueStar --launch) pass the original id so the
        // entry keeps its accumulated playtime instead of starting over as a new shortcut.
        uint appId = shortcutAppId ?? (ComputeCrc32(exePath + appName) | 0x80000000);

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        // Entry header: \x00 + index string + \x00
        bw.Write((byte)0);
        bw.Write(Encoding.UTF8.GetBytes(index.ToString()));
        bw.Write((byte)0);

        void WriteString(string key, string val)
        {
            bw.Write((byte)1);
            bw.Write(Encoding.UTF8.GetBytes(key));
            bw.Write((byte)0);
            bw.Write(Encoding.UTF8.GetBytes(val));
            bw.Write((byte)0);
        }

        void WriteInt(string key, uint val)
        {
            bw.Write((byte)2);
            bw.Write(Encoding.UTF8.GetBytes(key));
            bw.Write((byte)0);
            bw.Write(val);
        }

        WriteInt("appid", appId);
        WriteString("AppName", appName);
        WriteString("Exe", $"\"{exePath}\"");
        WriteString("StartDir", $"\"{FormatStartDir(startDir)}\"");
        WriteString("icon", iconPath ?? "");
        WriteString("ShortcutPath", "");
        WriteString("LaunchOptions", launchOptions ?? "");
        WriteInt("IsHidden", 0);
        WriteInt("AllowDesktopConfig", 1);
        WriteInt("AllowOverlay", 1);
        WriteInt("OpenVR", 0);
        WriteInt("Devkit", 0);
        WriteString("DevkitGameID", "");
        WriteInt("DevkitOverrideAppID", 0);
        WriteInt("LastPlayTime", 0);
        WriteString("FlatpakAppID", "");

        // tags sub-section: \x00 + "tags" + \x00 + \x08
        bw.Write((byte)0);
        bw.Write(Encoding.UTF8.GetBytes("tags"));
        bw.Write((byte)0);
        bw.Write((byte)8);

        // End of entry
        bw.Write((byte)8);

        bw.Flush();
        return ms.ToArray();
    }

    private static string FormatStartDir(string startDir)
    {
        var cleanDir = startDir.TrimEnd('\\', '/');
        if (cleanDir.Length == 0) return cleanDir;
        // Steam expects a trailing separator; keep the style of the path it was given
        // (a Linux launcher path must not gain a Windows backslash).
        var separator = cleanDir.Contains('/') && !cleanDir.Contains('\\') ? "/" : "\\";
        return cleanDir + separator;
    }

    /// <summary>
    /// The BlueStar executable a Steam shortcut should start so the game runs inside the process
    /// tree Steam launched: Steam then credits playtime to the shortcut itself, even when the game
    /// (or a fix layer inside it) presents a different AppID. Null when this process is not the
    /// installed BlueStar binary (tests, dotnet host), so callers fall back to the game exe.
    /// </summary>
    public static string? ResolveBlueStarLauncherPath()
    {
        // Inside an AppImage, ProcessPath points into a temporary mount that is gone after exit.
        var appImage = Environment.GetEnvironmentVariable("APPIMAGE");
        if (!string.IsNullOrWhiteSpace(appImage) && File.Exists(appImage))
            return appImage;

        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath))
            return null;

        var fileName = Path.GetFileNameWithoutExtension(processPath);
        return fileName.StartsWith("BlueStar", StringComparison.OrdinalIgnoreCase) ? processPath : null;
    }

    // ── Binary shortcuts.vdf editing ─────────────────────────────────────────
    // Steam rewrites shortcuts.vdf itself, so entries can carry fields BlueStar never wrote
    // (LastPlayTime, tags, user edits). Updating an entry therefore rewrites only the fields
    // BlueStar owns and copies every other field through byte for byte.

    private sealed class VdfField
    {
        public required byte Type { get; init; }
        public required string Key { get; init; }
        public string? StringValue { get; set; }
        public uint IntValue { get; set; }
        public List<VdfField>? Children { get; set; }
        public byte[]? RawBytes { get; init; }
    }

    private static string ReadVdfCString(byte[] raw, ref int pos)
    {
        var start = pos;
        while (pos < raw.Length && raw[pos] != 0) pos++;
        if (pos >= raw.Length) throw new InvalidDataException("Unterminated VDF string");
        var value = Encoding.UTF8.GetString(raw, start, pos - start);
        pos++; // NUL terminator
        return value;
    }

    private static List<VdfField> ReadVdfFields(byte[] raw, ref int pos)
    {
        var fields = new List<VdfField>();
        while (true)
        {
            if (pos >= raw.Length) throw new InvalidDataException("Truncated VDF object");
            var fieldStart = pos;
            var type = raw[pos++];
            if (type == 8) return fields; // end of object

            var key = ReadVdfCString(raw, ref pos);
            var field = new VdfField { Type = type, Key = key };
            switch (type)
            {
                case 0: // nested object
                    field.Children = ReadVdfFields(raw, ref pos);
                    break;
                case 1: // string
                    field.StringValue = ReadVdfCString(raw, ref pos);
                    break;
                case 2: // int32
                case 3: // float32 (kept raw)
                case 4: // pointer (kept raw)
                case 6: // color (kept raw)
                    if (pos + 4 > raw.Length) throw new InvalidDataException("Truncated VDF number");
                    field.IntValue = BitConverter.ToUInt32(raw, pos);
                    pos += 4;
                    break;
                case 5: // wide string, double-NUL terminated (kept raw)
                    while (pos + 1 < raw.Length && (raw[pos] != 0 || raw[pos + 1] != 0)) pos += 2;
                    if (pos + 1 >= raw.Length) throw new InvalidDataException("Unterminated VDF wide string");
                    pos += 2;
                    break;
                case 7: // uint64 (kept raw)
                case 9: // int64 (kept raw)
                    if (pos + 8 > raw.Length) throw new InvalidDataException("Truncated VDF number");
                    pos += 8;
                    break;
                default:
                    throw new InvalidDataException($"Unsupported VDF field type {type}");
            }

            field = new VdfField
            {
                Type = field.Type,
                Key = field.Key,
                StringValue = field.StringValue,
                IntValue = field.IntValue,
                Children = field.Children,
                RawBytes = raw[fieldStart..pos],
            };
            fields.Add(field);
        }
    }

    private static void WriteVdfField(BinaryWriter bw, VdfField field, bool modified)
    {
        if (!modified && field.RawBytes != null)
        {
            bw.Write(field.RawBytes);
            return;
        }

        bw.Write(field.Type);
        bw.Write(Encoding.UTF8.GetBytes(field.Key));
        bw.Write((byte)0);
        switch (field.Type)
        {
            case 0:
                foreach (var child in field.Children ?? [])
                    WriteVdfField(bw, child, modified: false);
                bw.Write((byte)8);
                break;
            case 1:
                bw.Write(Encoding.UTF8.GetBytes(field.StringValue ?? ""));
                bw.Write((byte)0);
                break;
            default:
                bw.Write(field.IntValue);
                break;
        }
    }

    private static VdfField StringField(string key, string value)
        => new() { Type = 1, Key = key, StringValue = value };

    /// <summary>
    /// Rewrites the entry for <paramref name="appName"/>/<paramref name="shortcutAppId"/> in place,
    /// or appends a new entry when none matches. Matching by appid is what lets a shortcut created
    /// against the game exe be retargeted at BlueStar without duplicating it or losing its playtime.
    /// Returns null when the existing file cannot be parsed, so the caller leaves it untouched.
    /// </summary>
    private static byte[]? UpsertSteamShortcutEntry(
        byte[] raw, string appName, string exePath, string startDir,
        string? iconPath, string? launchOptions, uint shortcutAppId)
    {
        try
        {
            var pos = 0;
            if (raw.Length == 0 || raw[pos++] != 0) return null;
            if (!string.Equals(ReadVdfCString(raw, ref pos), "shortcuts", StringComparison.OrdinalIgnoreCase))
                return null;
            var entries = ReadVdfFields(raw, ref pos);

            VdfField? match = null;
            foreach (var entry in entries)
            {
                var fields = entry.Children ?? [];
                var entryAppId = fields.FirstOrDefault(f => f.Type == 2 &&
                    string.Equals(f.Key, "appid", StringComparison.OrdinalIgnoreCase))?.IntValue;
                var entryName = fields.FirstOrDefault(f => f.Type == 1 &&
                    string.Equals(f.Key, "AppName", StringComparison.OrdinalIgnoreCase))?.StringValue;
                var entryExe = fields.FirstOrDefault(f => f.Type == 1 &&
                    string.Equals(f.Key, "Exe", StringComparison.OrdinalIgnoreCase))?.StringValue;
                var entryLaunchOptions = fields.FirstOrDefault(f => f.Type == 1 &&
                    string.Equals(f.Key, "LaunchOptions", StringComparison.OrdinalIgnoreCase))?.StringValue;

                if (entryAppId == shortcutAppId
                    || (string.Equals(entryName, appName, StringComparison.OrdinalIgnoreCase)
                        && (string.Equals(entryExe?.Trim('"'), exePath, StringComparison.OrdinalIgnoreCase)
                            || (!string.IsNullOrWhiteSpace(launchOptions)
                                && string.Equals(entryLaunchOptions, launchOptions, StringComparison.Ordinal)))))
                {
                    match = entry;
                    break;
                }
            }

            if (match == null)
            {
                // Append before the root terminator, leaving every existing entry byte-identical.
                var nextIndex = entries
                    .Select(e => int.TryParse(e.Key, out var n) ? n + 1 : 0)
                    .DefaultIfEmpty(0)
                    .Max();
                var entryBytes = BuildVdfEntry(nextIndex, appName, exePath, startDir, iconPath, launchOptions, shortcutAppId);
                // The file ends with two terminators: one closes "shortcuts", one closes the root.
                // The new entry goes before both, inside the shortcuts object.
                if (raw.Length < 2 || raw[^1] != 8 || raw[^2] != 8) return null;
                return [.. raw[..^2], .. entryBytes, 8, 8];
            }
            else
            {
                var fields = match.Children ??= [];
                var owned = new Dictionary<string, VdfField>(StringComparer.OrdinalIgnoreCase)
                {
                    ["appid"] = new() { Type = 2, Key = "appid", IntValue = shortcutAppId },
                    ["AppName"] = StringField("AppName", appName),
                    ["Exe"] = StringField("Exe", $"\"{exePath}\""),
                    ["StartDir"] = StringField("StartDir", $"\"{FormatStartDir(startDir)}\""),
                    ["LaunchOptions"] = StringField("LaunchOptions", launchOptions ?? ""),
                };
                if (!string.IsNullOrWhiteSpace(iconPath))
                    owned["icon"] = StringField("icon", iconPath);

                for (var i = 0; i < fields.Count; i++)
                {
                    if (owned.TryGetValue(fields[i].Key, out var replacement))
                    {
                        fields[i] = replacement;
                        owned.Remove(fields[i].Key);
                    }
                }
                // Fields Steam dropped (or never wrote) go before the tags object, where Steam puts them.
                var insertAt = fields.FindIndex(f => f.Type == 0);
                if (insertAt < 0) insertAt = fields.Count;
                foreach (var missing in owned.Values)
                    fields.Insert(insertAt++, missing);
            }

            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);
            bw.Write((byte)0);
            bw.Write(Encoding.UTF8.GetBytes("shortcuts"));
            bw.Write((byte)0);
            foreach (var entry in entries)
            {
                // Only the matched entry is rewritten; every other entry keeps its exact bytes.
                var isMatch = ReferenceEquals(entry, match);
                bw.Write(entry.Type);
                bw.Write(Encoding.UTF8.GetBytes(entry.Key));
                bw.Write((byte)0);
                foreach (var field in entry.Children ?? [])
                    WriteVdfField(bw, field, modified: isMatch && field.RawBytes == null);
                bw.Write((byte)8);
            }
            bw.Write((byte)8); // end of "shortcuts"
            bw.Write((byte)8); // end of root
            bw.Flush();
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Adds or updates a non-Steam game shortcut in a specific user's shortcuts.vdf.
    /// </summary>
    public static bool AddSteamShortcutToUser(string vdfPath, string appName, string exePath, string startDir, string? iconPath = null, string? launchOptions = null, uint? shortcutAppId = null)
    {
        try
        {
            var configDir = Path.GetDirectoryName(vdfPath);
            if (!string.IsNullOrEmpty(configDir) && !Directory.Exists(configDir))
            {
                Directory.CreateDirectory(configDir);
            }

            byte[] raw;
            if (File.Exists(vdfPath))
            {
                raw = File.ReadAllBytes(vdfPath);
                var backupPath = $"{vdfPath}.bak";
                if (!File.Exists(backupPath))
                {
                    File.Copy(vdfPath, backupPath, overwrite: false);
                }
            }
            else
            {
                // Minimum empty shortcuts.vdf: \x00shortcuts\x00\x08\x08
                raw = [0x00, 0x73, 0x68, 0x6f, 0x72, 0x74, 0x63, 0x75, 0x74, 0x73, 0x00, 0x08, 0x08];
            }

            var appId = shortcutAppId ?? (ComputeCrc32(exePath + appName) | 0x80000000);
            var updated = UpsertSteamShortcutEntry(raw, appName, exePath, startDir, iconPath, launchOptions, appId);
            if (updated == null)
                return false; // Unparseable shortcuts.vdf: leave Steam's file exactly as it was.

            if (!updated.AsSpan().SequenceEqual(raw))
                File.WriteAllBytes(vdfPath, updated);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Downloads and installs Steam grid artwork (vertical capsule, hero, logo, header)
    /// into Steam's userdata/userId/config/grid/ folder for the given shortcut.
    /// </summary>
    private static string? ExtractAssetRelPath(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String) return element.GetString();
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("english", out var en) && en.ValueKind == JsonValueKind.String)
                return en.GetString();
            if (element.TryGetProperty("en", out var en2) && en2.ValueKind == JsonValueKind.String)
                return en2.GetString();
            foreach (var prop in element.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                    return prop.Value.GetString();
            }
        }
        return null;
    }

    /// <summary>
    /// Downloads and installs Steam grid artwork (vertical capsule, hero, logo, header, clienticon)
    /// into Steam's userdata/userId/config/grid/ folder for the given shortcut.
    /// Returns the path to the downloaded icon if available.
    /// </summary>
    public static async Task<string?> InstallSteamGridArtworkAsync(
        string userFolder,
        uint shortcutAppId32,
        uint originalGameAppId,
        string? customHeaderUrl = null,
        string? customCapsuleUrl = null,
        CancellationToken ct = default)
    {
        try
        {
            var gridDir = Path.Combine(userFolder, "config", "grid");
            Directory.CreateDirectory(gridDir);

            ulong appId64 = ((ulong)shortcutAppId32 << 32) | 0x02000000;
            string id32 = shortcutAppId32.ToString();
            string idSigned32 = unchecked((int)shortcutAppId32).ToString();
            string id64 = appId64.ToString();

            var http = SharedHttpClient;

            async Task<byte[]?> DownloadFirstAvailableAsset(IEnumerable<string?> sourceUrls)
            {
                foreach (var url in sourceUrls)
                {
                    if (string.IsNullOrWhiteSpace(url)) continue;
                    try
                    {
                        var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode)
                        {
                            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                            if (bytes != null && bytes.Length > 100)
                            {
                                return bytes;
                            }
                        }
                    }
                    catch { }
                }
                return null;
            }

            async Task SaveAssetToGrid(byte[]? data, string[] destFileNames)
            {
                if (data is null || data.Length <= 100) return;
                foreach (var destName in destFileNames)
                {
                    try
                    {
                        var destPath = Path.Combine(gridDir, destName);
                        await File.WriteAllBytesAsync(destPath, data, ct).ConfigureAwait(false);
                    }
                    catch { }
                }
            }

            string? cmdCapsuleRel = null;
            string? cmdHeroRel = null;
            string? cmdLogoRel = null;
            string? cmdMainCapsuleRel = null;
            string? cmdHeaderImageRel = null;
            string? cmdClientIcon = null;

            // Query Steam PICS / SteamDB data for exact library_assets_full relative paths and clienticon
            if (originalGameAppId > 0)
            {
                try
                {
                    var cmdUrl = $"https://api.steamcmd.net/v1/info/{originalGameAppId}";
                    var cmdJson = await http.GetStringAsync(cmdUrl, ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(cmdJson);
                    var appKey = originalGameAppId.ToString();
                    if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
                        dataEl.TryGetProperty(appKey, out var appEntry))
                    {
                        JsonElement commonEl = default;
                        if (appEntry.TryGetProperty("common", out var c1)) commonEl = c1;
                        else if (appEntry.TryGetProperty("appinfo", out var ai) && ai.TryGetProperty("common", out var c2)) commonEl = c2;

                        if (commonEl.ValueKind == JsonValueKind.Object)
                        {
                            if (commonEl.TryGetProperty("library_assets_full", out var laf) && laf.ValueKind == JsonValueKind.Object)
                            {
                                if (laf.TryGetProperty("library_capsule", out var lc))
                                {
                                    if (lc.TryGetProperty("image2x", out var i2x)) cmdCapsuleRel = ExtractAssetRelPath(i2x);
                                    if (string.IsNullOrWhiteSpace(cmdCapsuleRel) && lc.TryGetProperty("image", out var i1x)) cmdCapsuleRel = ExtractAssetRelPath(i1x);
                                }

                                if (laf.TryGetProperty("library_hero", out var lh))
                                {
                                    if (lh.TryGetProperty("image2x", out var i2x)) cmdHeroRel = ExtractAssetRelPath(i2x);
                                    if (string.IsNullOrWhiteSpace(cmdHeroRel) && lh.TryGetProperty("image", out var i1x)) cmdHeroRel = ExtractAssetRelPath(i1x);
                                }

                                if (laf.TryGetProperty("library_logo", out var ll))
                                {
                                    if (ll.TryGetProperty("image2x", out var i2x)) cmdLogoRel = ExtractAssetRelPath(i2x);
                                    if (string.IsNullOrWhiteSpace(cmdLogoRel) && ll.TryGetProperty("image", out var i1x)) cmdLogoRel = ExtractAssetRelPath(i1x);
                                }

                                if (laf.TryGetProperty("main_capsule", out var lmc))
                                {
                                    if (lmc.TryGetProperty("image2x", out var i2x)) cmdMainCapsuleRel = ExtractAssetRelPath(i2x);
                                    if (string.IsNullOrWhiteSpace(cmdMainCapsuleRel) && lmc.TryGetProperty("image", out var i1x)) cmdMainCapsuleRel = ExtractAssetRelPath(i1x);
                                    if (string.IsNullOrWhiteSpace(cmdMainCapsuleRel)) cmdMainCapsuleRel = ExtractAssetRelPath(lmc);
                                }
                            }

                            if (string.IsNullOrWhiteSpace(cmdMainCapsuleRel) && commonEl.TryGetProperty("main_capsule", out var mc))
                            {
                                if (mc.TryGetProperty("image2x", out var i2x)) cmdMainCapsuleRel = ExtractAssetRelPath(i2x);
                                if (string.IsNullOrWhiteSpace(cmdMainCapsuleRel) && mc.TryGetProperty("image", out var i1x)) cmdMainCapsuleRel = ExtractAssetRelPath(i1x);
                                if (string.IsNullOrWhiteSpace(cmdMainCapsuleRel)) cmdMainCapsuleRel = ExtractAssetRelPath(mc);
                            }

                            if (commonEl.TryGetProperty("header_image", out var hi))
                            {
                                cmdHeaderImageRel = ExtractAssetRelPath(hi);
                            }

                            if (commonEl.TryGetProperty("clienticon", out var ci) && ci.ValueKind == JsonValueKind.String)
                            {
                                cmdClientIcon = ci.GetString();
                            }
                            else if (commonEl.TryGetProperty("icon", out var ico) && ico.ValueKind == JsonValueKind.String)
                            {
                                cmdClientIcon = ico.GetString();
                            }
                        }
                    }
                }
                catch { }
            }

            var cdns = originalGameAppId > 0
                ? new[]
                {
                    $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{originalGameAppId}",
                    $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{originalGameAppId}",
                    $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{originalGameAppId}",
                    $"https://cdn.cloudflare.steamstatic.com/steam/apps/{originalGameAppId}",
                    $"https://cdn.akamai.steamstatic.com/steam/apps/{originalGameAppId}"
                }
                : Array.Empty<string>();

            // 1. Portada (library_capsule -> 600x900 vertical poster)
            var verticalUrls = new List<string?>();
            if (!string.IsNullOrWhiteSpace(cmdCapsuleRel))
            {
                foreach (var cdn in cdns) verticalUrls.Add($"{cdn}/{cmdCapsuleRel}");
            }
            foreach (var cdn in cdns)
            {
                verticalUrls.Add($"{cdn}/library_600x900_2x.jpg");
                verticalUrls.Add($"{cdn}/library_600x900.jpg");
                verticalUrls.Add($"{cdn}/library_capsule_2x.jpg");
                verticalUrls.Add($"{cdn}/library_capsule.jpg");
            }
            if (!string.IsNullOrWhiteSpace(customCapsuleUrl)) verticalUrls.Add(customCapsuleUrl);

            var verticalData = await DownloadFirstAvailableAsset(verticalUrls).ConfigureAwait(false);
            await SaveAssetToGrid(verticalData, [
                $"{id32}p.jpg", $"{id32}_p.jpg", $"{id32}p.png", $"{id32}_p.png",
                $"{idSigned32}p.jpg", $"{idSigned32}_p.jpg", $"{idSigned32}p.png", $"{idSigned32}_p.png",
                $"{id64}p.jpg", $"{id64}_p.jpg", $"{id64}p.png", $"{id64}_p.png"
            ]).ConfigureAwait(false);

            // 2. Fondo (library_hero -> 1920x620 hero banner)
            var heroUrls = new List<string?>();
            if (!string.IsNullOrWhiteSpace(cmdHeroRel))
            {
                foreach (var cdn in cdns) heroUrls.Add($"{cdn}/{cmdHeroRel}");
            }
            foreach (var cdn in cdns)
            {
                heroUrls.Add($"{cdn}/library_hero_2x.jpg");
                heroUrls.Add($"{cdn}/library_hero.jpg");
            }

            var heroData = await DownloadFirstAvailableAsset(heroUrls).ConfigureAwait(false);
            await SaveAssetToGrid(heroData, [
                $"{id32}_hero.jpg", $"{id32}hero.jpg", $"{id32}_hero.png", $"{id32}hero.png",
                $"{idSigned32}_hero.jpg", $"{idSigned32}hero.jpg", $"{idSigned32}_hero.png", $"{idSigned32}hero.png",
                $"{id64}_hero.jpg", $"{id64}hero.jpg", $"{id64}_hero.png", $"{id64}hero.png"
            ]).ConfigureAwait(false);

            // 3. Logo (library_logo -> transparent logo.png)
            var logoUrls = new List<string?>();
            if (!string.IsNullOrWhiteSpace(cmdLogoRel))
            {
                foreach (var cdn in cdns) logoUrls.Add($"{cdn}/{cmdLogoRel}");
            }
            foreach (var cdn in cdns)
            {
                logoUrls.Add($"{cdn}/logo_2x.png");
                logoUrls.Add($"{cdn}/logo.png");
            }

            var logoData = await DownloadFirstAvailableAsset(logoUrls).ConfigureAwait(false);
            await SaveAssetToGrid(logoData, [
                $"{id32}_logo.png", $"{id32}logo.png", $"{id32}_logo.jpg", $"{id32}logo.jpg",
                $"{idSigned32}_logo.png", $"{idSigned32}logo.png", $"{idSigned32}_logo.jpg", $"{idSigned32}logo.jpg",
                $"{id64}_logo.png", $"{id64}logo.png", $"{id64}_logo.jpg", $"{id64}logo.jpg"
            ]).ConfigureAwait(false);

            // 4. Portada Ancha / Main Capsule (616x353 / 1232x706, fallback to header)
            var headerUrls = new List<string?>();
            if (!string.IsNullOrWhiteSpace(cmdMainCapsuleRel))
            {
                foreach (var cdn in cdns) headerUrls.Add($"{cdn}/{cmdMainCapsuleRel}");
            }
            foreach (var cdn in cdns)
            {
                headerUrls.Add($"{cdn}/capsule_616x353_2x.jpg");
                headerUrls.Add($"{cdn}/capsule_616x353.jpg");
                headerUrls.Add($"{cdn}/main_capsule_2x.jpg");
                headerUrls.Add($"{cdn}/main_capsule.jpg");
            }
            if (!string.IsNullOrWhiteSpace(cmdHeaderImageRel))
            {
                foreach (var cdn in cdns) headerUrls.Add($"{cdn}/{cmdHeaderImageRel}");
            }
            foreach (var cdn in cdns)
            {
                headerUrls.Add($"{cdn}/header_2x.jpg");
                headerUrls.Add($"{cdn}/header.jpg");
            }
            if (!string.IsNullOrWhiteSpace(customHeaderUrl)) headerUrls.Add(customHeaderUrl);

            var headerData = await DownloadFirstAvailableAsset(headerUrls).ConfigureAwait(false);
            await SaveAssetToGrid(headerData, [
                $"{id32}.jpg", $"{id32}.png", $"{id32}_header.jpg", $"{id32}_grid.jpg",
                $"{idSigned32}.jpg", $"{idSigned32}.png", $"{idSigned32}_header.jpg", $"{idSigned32}_grid.jpg",
                $"{id64}.jpg", $"{id64}.png", $"{id64}_header.jpg", $"{id64}_grid.jpg"
            ]).ConfigureAwait(false);

            // 5. Ícono (clienticon -> .ico)
            string? resolvedIconPath = null;
            var iconUrls = new List<string?>();
            if (!string.IsNullOrWhiteSpace(cmdClientIcon))
            {
                iconUrls.Add($"https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps/{originalGameAppId}/{cmdClientIcon}.ico");
                iconUrls.Add($"https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/{originalGameAppId}/{cmdClientIcon}.ico");
                iconUrls.Add($"https://steamcdn-a.akamaihd.net/steamcommunity/public/images/apps/{originalGameAppId}/{cmdClientIcon}.ico");
                iconUrls.Add($"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{originalGameAppId}/{cmdClientIcon}.ico");
            }

            var iconData = await DownloadFirstAvailableAsset(iconUrls).ConfigureAwait(false);
            if (iconData != null && iconData.Length > 100)
            {
                await SaveAssetToGrid(iconData, [
                    $"{id32}_icon.ico", $"{id32}.ico",
                    $"{idSigned32}_icon.ico", $"{idSigned32}.ico",
                    $"{id64}_icon.ico", $"{id64}.ico"
                ]).ConfigureAwait(false);

                var primaryIcon = Path.Combine(gridDir, $"{id32}_icon.ico");
                if (File.Exists(primaryIcon))
                {
                    resolvedIconPath = primaryIcon;
                }
            }

            return resolvedIconPath;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>What a Steam shortcut entry should point at, and the id Steam keys its playtime by.</summary>
    public sealed record SteamShortcutTarget(
        string ExePath, string StartDir, string? LaunchOptions, uint ShortcutAppId, bool ViaBlueStar);

    /// <summary>
    /// Decides the target of a Steam shortcut. With an instance id, the shortcut starts BlueStar
    /// headless (<c>--launch &lt;instanceId&gt; --via-steam-shortcut</c>) instead of the game exe: BlueStar stays alive for
    /// the whole session (including launcher handoffs), so Steam credits playtime to the shortcut
    /// rather than to a temporary entry for the game's real AppID. The shortcut id is still derived
    /// from the game exe and name, preserving playtime/artwork of shortcuts created the old way.
    /// Custom launch options are arguments for the game exe, so they keep the direct target.
    /// </summary>
    public static SteamShortcutTarget ResolveSteamShortcutTarget(
        string targetExePath, string shortcutName, string? launchOptions, Guid? instanceId, string? blueStarLauncherPath)
    {
        var shortcutAppId = ComputeCrc32(targetExePath + shortcutName) | 0x80000000;
        if (instanceId.HasValue
            && string.IsNullOrWhiteSpace(launchOptions)
            && !string.IsNullOrWhiteSpace(blueStarLauncherPath)
            && File.Exists(blueStarLauncherPath))
        {
            return new SteamShortcutTarget(
                blueStarLauncherPath,
                Path.GetDirectoryName(blueStarLauncherPath) ?? "",
                $"--launch {instanceId.Value} --via-steam-shortcut",
                shortcutAppId,
                ViaBlueStar: true);
        }

        return new SteamShortcutTarget(
            targetExePath,
            Path.GetDirectoryName(targetExePath) ?? "",
            launchOptions,
            shortcutAppId,
            ViaBlueStar: false);
    }

    /// <summary>
    /// Adds a shortcut for the game across all local Steam user profiles, along with downloaded artwork and icon.
    /// When the instance is known, the shortcut launches through BlueStar (see ResolveSteamShortcutTarget).
    /// </summary>
    public static async Task<(bool Success, int UpdatedUsers, string Message)> AddSteamShortcutsAsync(
        string targetExePath,
        string shortcutName,
        uint originalGameAppId = 0,
        string? customHeaderUrl = null,
        string? customCapsuleUrl = null,
        string? iconPath = null,
        string? launchOptions = null,
        Guid? instanceId = null,
        CancellationToken ct = default)
    {
        iconPath = EnsureIcoPath(iconPath);
        var steamPath = GetSteamPath();
        if (string.IsNullOrWhiteSpace(steamPath))
        {
            return (false, 0, "Steam installation could not be found.");
        }

        var userdataDir = Path.Combine(steamPath, "userdata");
        if (!Directory.Exists(userdataDir))
        {
            return (false, 0, "Steam userdata directory not found.");
        }

        var userFolders = Directory.GetDirectories(userdataDir)
            .Where(d => Path.GetFileName(d).All(char.IsDigit))
            .ToList();

        if (userFolders.Count == 0)
        {
            return (false, 0, "No Steam user profiles found in userdata.");
        }

        var target = ResolveSteamShortcutTarget(
            targetExePath, shortcutName, launchOptions, instanceId, ResolveBlueStarLauncherPath());
        uint shortcutAppId32 = target.ShortcutAppId;
        int successCount = 0;

        // If an instanceId is provided, first check / deploy from instance artwork directory
        if (instanceId.HasValue)
        {
            try
            {
                var cachedIcon = InstanceArtworkService.GetArtworkFilePath(instanceId.Value, SteamArtworkType.Icon)
                              ?? InstanceArtworkService.GetArtworkFilePath(instanceId.Value, SteamArtworkType.InstanceLogo);
                if (string.IsNullOrWhiteSpace(iconPath) && !string.IsNullOrWhiteSpace(cachedIcon) && File.Exists(cachedIcon))
                {
                    iconPath = cachedIcon;
                }

                var cachedHeader = InstanceArtworkService.GetArtworkFilePath(instanceId.Value, SteamArtworkType.InstanceBanner)
                                ?? InstanceArtworkService.GetArtworkFilePath(instanceId.Value, SteamArtworkType.Header);
                if (string.IsNullOrWhiteSpace(customHeaderUrl) && !string.IsNullOrWhiteSpace(cachedHeader) && File.Exists(cachedHeader))
                {
                    customHeaderUrl = cachedHeader;
                }

                // If no artworks downloaded yet and AppID provided, download them to instance artworks
                var existingCapsule = InstanceArtworkService.GetArtworkFilePath(instanceId.Value, SteamArtworkType.Capsule);
                if (string.IsNullOrWhiteSpace(existingCapsule) && originalGameAppId > 0)
                {
                    await InstanceArtworkService.DownloadArtworkForInstanceAsync(
                        instanceId.Value,
                        originalGameAppId,
                        customHeaderUrl,
                        customCapsuleUrl,
                        targetExePath,
                        shortcutName,
                        ct).ConfigureAwait(false);
                }
                else
                {
                    await InstanceArtworkService.DeployArtworksToSteamGridAsync(
                        instanceId.Value,
                        targetExePath,
                        shortcutName,
                        ct).ConfigureAwait(false);
                }
            }
            catch { }
        }

        foreach (var userFolder in userFolders)
        {
            var vdfPath = Path.Combine(userFolder, "config", "shortcuts.vdf");
            string? effectiveIconPath = iconPath;

            // 1. Download artwork & clienticon if AppID is provided and not already deployed via instanceId
            if (originalGameAppId > 0 && !instanceId.HasValue)
            {
                var downloadedIcon = await InstallSteamGridArtworkAsync(
                    userFolder,
                    shortcutAppId32,
                    originalGameAppId,
                    customHeaderUrl,
                    customCapsuleUrl,
                    ct).ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(downloadedIcon) && File.Exists(downloadedIcon))
                {
                    effectiveIconPath = downloadedIcon;
                }
            }

            // 2. If no clienticon downloaded and no custom icon provided, use the target .exe path
            if (string.IsNullOrWhiteSpace(effectiveIconPath))
            {
                effectiveIconPath = targetExePath;
            }

            // 3. Add to shortcuts.vdf with effectiveIconPath
            if (AddSteamShortcutToUser(vdfPath, shortcutName, target.ExePath, target.StartDir, effectiveIconPath, target.LaunchOptions, target.ShortcutAppId))
            {
                successCount++;
            }
        }

        if (successCount > 0)
        {
            return (true, successCount, $"Steam shortcut & artwork added to {successCount} user profile(s).");
        }

        return (false, 0, "Failed to update Steam shortcuts.");
    }

    /// <summary>
    /// Restarts the Steam client if installed.
    /// Closes any running Steam processes and launches steam.exe again.
    /// </summary>
    public static bool RestartSteam()
    {
        try
        {
            var steamPath = GetSteamPath();
            if (string.IsNullOrWhiteSpace(steamPath)) return false;

            var steamExe = Path.Combine(steamPath, "steam.exe");
            if (!File.Exists(steamExe)) return false;

            var steamProcs = Process.GetProcessesByName("steam");
            if (steamProcs.Length > 0)
            {
                try
                {
                    var shutdownPsi = new ProcessStartInfo
                    {
                        FileName = steamExe,
                        Arguments = "-shutdown",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var p = Process.Start(shutdownPsi);
                    p?.WaitForExit(3000);
                }
                catch { }

                foreach (var proc in Process.GetProcessesByName("steam"))
                {
                    try
                    {
                        proc.Kill();
                        proc.WaitForExit(2000);
                    }
                    catch { }
                }
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = steamExe,
                UseShellExecute = true
            });

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Creates Windows shortcuts (.lnk) and/or Steam shortcut (.vdf + grid artwork) for a game executable.
    /// </summary>
    public static async Task<ShortcutCreationResult> CreateShortcutsAsync(
        string targetExePath,
        string shortcutName,
        bool createDesktop,
        bool createStartMenu,
        bool createSteam = false,
        uint originalGameAppId = 0,
        string? customHeaderUrl = null,
        string? customCapsuleUrl = null,
        string? arguments = null,
        string? iconPath = null,
        Guid? instanceId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetExePath) || !File.Exists(targetExePath))
        {
            return new ShortcutCreationResult(false, "The target executable file does not exist.", []);
        }

        if (!createDesktop && !createStartMenu && !createSteam)
        {
            return new ShortcutCreationResult(false, "Please select at least one shortcut destination (Desktop, Start Menu, or Steam).", []);
        }

        var rawName = string.IsNullOrWhiteSpace(shortcutName)
            ? Path.GetFileNameWithoutExtension(targetExePath)
            : shortcutName;

        var safeName = SanitizeShortcutFileName(rawName);
        var steamShortcutName = CleanSteamShortcutName(rawName);

        var workingDir = Path.GetDirectoryName(targetExePath) ?? "";
        var created = new List<string>();
        var errors = new List<string>();

        iconPath = EnsureIcoPath(iconPath);

        if (createDesktop)
        {
            try
            {
                var desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (string.IsNullOrWhiteSpace(desktopPath) || !Directory.Exists(desktopPath))
                {
                    desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                }

                if (!string.IsNullOrWhiteSpace(desktopPath))
                {
                    var shortcutFile = Path.Combine(desktopPath, $"{safeName}.lnk");
                    if (CreateSingleShortcut(shortcutFile, targetExePath, workingDir, rawName, arguments, iconPath))
                    {
                        created.Add("Desktop");
                    }
                    else
                    {
                        errors.Add("Desktop");
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Desktop ({ex.Message})");
            }
        }

        if (createStartMenu)
        {
            try
            {
                var startMenuPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                if (!string.IsNullOrWhiteSpace(startMenuPrograms))
                {
                    Directory.CreateDirectory(startMenuPrograms);
                    var shortcutFile = Path.Combine(startMenuPrograms, $"{safeName}.lnk");
                    if (CreateSingleShortcut(shortcutFile, targetExePath, workingDir, rawName, arguments, iconPath))
                    {
                        created.Add("Start Menu");
                    }
                    else
                    {
                        errors.Add("Start Menu");
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Start Menu ({ex.Message})");
            }
        }

        if (createSteam)
        {
            try
            {
                var steamRes = await AddSteamShortcutsAsync(
                    targetExePath,
                    steamShortcutName,
                    originalGameAppId,
                    customHeaderUrl,
                    customCapsuleUrl,
                    iconPath,
                    arguments,
                    instanceId,
                    ct).ConfigureAwait(false);

                if (steamRes.Success)
                {
                    created.Add("Steam");
                }
                else
                {
                    errors.Add($"Steam ({steamRes.Message})");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Steam ({ex.Message})");
            }
        }

        if (created.Count > 0)
        {
            var msg = $"✅ Shortcut created successfully for: {string.Join(", ", created)}!";
            return new ShortcutCreationResult(true, msg, created);
        }

        return new ShortcutCreationResult(false, $"❌ Failed to create shortcuts: {string.Join(", ", errors)}", []);
    }

    /// <summary>
    /// Cleans a shortcut name for Steam's shortcuts.vdf without stripping legitimate symbols
    /// (e.g. colons, hyphens, trademarks, quotes, slashes, unicode) unlike filesystem folder sanitization.
    /// Only null control characters (\0) are filtered to preserve VDF binary structure.
    /// </summary>
    public static string CleanSteamShortcutName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Game";
        var cleaned = name.Replace("\0", "").Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Game" : cleaned;
    }

    /// <summary>
    /// Sanitizes a shortcut name for filesystem .lnk and .url creation.
    /// Preserves all NTFS-valid characters and symbols (™, ®, ', &, !, (, ), [, ], -, +, =, @, #, $, %, ~, accents, etc.)
    /// and replaces only the 9 Win32 forbidden characters (\ / : * ? " &lt; &gt; |) with their visual Unicode homoglyphs
    /// (∶, ∕, ＊, ？, ”, ＜, ＞, ｜) instead of "_". Only null control characters (\0) are stripped.
    /// </summary>
    public static string SanitizeShortcutFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Game";
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            switch (c)
            {
                case ':': sb.Append('∶'); break; // U+2236 Ratio
                case '/': sb.Append('∕'); break; // U+2215 Division Slash
                case '\\': sb.Append('∕'); break; // U+2215 Division Slash
                case '*': sb.Append('＊'); break; // U+FF0A Fullwidth Asterisk
                case '?': sb.Append('？'); break; // U+FF1F Fullwidth Question Mark
                case '"': sb.Append('”'); break; // U+201D Right Double Quotation Mark
                case '<': sb.Append('＜'); break; // U+FF1C Fullwidth Less-Than
                case '>': sb.Append('＞'); break; // U+FF1E Fullwidth Greater-Than
                case '|': sb.Append('｜'); break; // U+FF5C Fullwidth Vertical Line
                case '\0': break; // Filter null character
                default:
                    sb.Append(c);
                    break;
            }
        }
        var sanitized = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "Game" : sanitized;
    }

    /// <summary>
    /// Synchronous wrapper for backwards compatibility and unit tests.
    /// </summary>
    public static ShortcutCreationResult CreateShortcuts(
        string targetExePath,
        string shortcutName,
        bool createDesktop,
        bool createStartMenu,
        bool createSteam = false,
        string? arguments = null,
        string? iconPath = null)
    {
        return CreateShortcutsAsync(
            targetExePath,
            shortcutName,
            createDesktop,
            createStartMenu,
            createSteam,
            originalGameAppId: 0,
            arguments: arguments,
            iconPath: iconPath).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Creates a single .lnk shortcut using Windows Script Host COM.
    /// </summary>
    public static bool CreateSingleShortcut(
        string shortcutFilePath,
        string targetPath,
        string workingDirectory,
        string description,
        string? arguments = null,
        string? iconPath = null)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                return false;

            var destinationDir = Path.GetDirectoryName(shortcutFilePath);
            if (!string.IsNullOrEmpty(destinationDir) && !Directory.Exists(destinationDir))
            {
                Directory.CreateDirectory(destinationDir);
            }

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return false;

            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(shortcutFilePath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Path.GetDirectoryName(targetPath) ?? ""
                : workingDirectory;

            if (!string.IsNullOrWhiteSpace(description))
                shortcut.Description = description;

            if (!string.IsNullOrWhiteSpace(arguments))
                shortcut.Arguments = arguments;

            iconPath = EnsureIcoPath(iconPath);
            if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
            {
                shortcut.IconLocation = $"{iconPath},0";
            }
            else if (File.Exists(targetPath))
            {
                shortcut.IconLocation = $"{targetPath},0";
            }

            shortcut.Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes game shortcuts (.lnk) from Desktop and Start Menu (both current user and common profiles).
    /// Matches by candidate file names and by inspecting shortcut TargetPath against game executable or installation folder.
    /// </summary>
    public static void RemoveGameShortcuts(string? gameName, string? executablePath = null, string? installPath = null)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var targetDirectories = new List<string>();

            void AddDir(Environment.SpecialFolder folder)
            {
                try
                {
                    var p = Environment.GetFolderPath(folder);
                    if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p) && !targetDirectories.Contains(p, StringComparer.OrdinalIgnoreCase))
                    {
                        targetDirectories.Add(p);
                    }
                }
                catch { }
            }

            AddDir(Environment.SpecialFolder.DesktopDirectory);
            AddDir(Environment.SpecialFolder.Desktop);
            AddDir(Environment.SpecialFolder.CommonDesktopDirectory);
            AddDir(Environment.SpecialFolder.Programs);
            AddDir(Environment.SpecialFolder.CommonPrograms);

            var candidateFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(gameName))
            {
                candidateFileNames.Add($"{SanitizeShortcutFileName(gameName)}.lnk");
                candidateFileNames.Add($"{PathHelper.SanitizeFolderName(gameName)}.lnk");
                candidateFileNames.Add($"{gameName}.lnk");
            }

            if (!string.IsNullOrWhiteSpace(executablePath))
            {
                var exeName = Path.GetFileNameWithoutExtension(executablePath);
                if (!string.IsNullOrWhiteSpace(exeName))
                {
                    candidateFileNames.Add($"{SanitizeShortcutFileName(exeName)}.lnk");
                    candidateFileNames.Add($"{PathHelper.SanitizeFolderName(exeName)}.lnk");
                    candidateFileNames.Add($"{exeName}.lnk");
                }
            }

            // 1. Remove direct name matches
            foreach (var dir in targetDirectories)
            {
                foreach (var candidate in candidateFileNames)
                {
                    var fullFile = Path.Combine(dir, candidate);
                    if (File.Exists(fullFile))
                    {
                        try
                        {
                            File.Delete(fullFile);
                        }
                        catch { }
                    }
                }
            }

            // 2. Inspect remaining shortcuts to find any pointing into the install folder or to the executable
            if (!string.IsNullOrWhiteSpace(installPath) || !string.IsNullOrWhiteSpace(executablePath))
            {
                var normalizedInstall = !string.IsNullOrWhiteSpace(installPath)
                    ? Path.GetFullPath(installPath).TrimEnd('\\', '/')
                    : null;
                var normalizedExe = !string.IsNullOrWhiteSpace(executablePath)
                    ? Path.GetFullPath(executablePath)
                    : null;

                dynamic? shell = null;
                try
                {
                    var shellType = Type.GetTypeFromProgID("WScript.Shell");
                    if (shellType != null)
                    {
                        shell = Activator.CreateInstance(shellType);
                    }
                }
                catch { }

                if (shell != null)
                {
                    foreach (var dir in targetDirectories)
                    {
                        try
                        {
                            var lnkFiles = Directory.GetFiles(dir, "*.lnk", SearchOption.TopDirectoryOnly);
                            foreach (var lnk in lnkFiles)
                            {
                                try
                                {
                                    dynamic shortcut = shell.CreateShortcut(lnk);
                                    string target = shortcut.TargetPath;
                                    if (!string.IsNullOrWhiteSpace(target))
                                    {
                                        var normTarget = Path.GetFullPath(target);
                                        bool isMatch = false;

                                        if (normalizedExe != null && string.Equals(normTarget, normalizedExe, StringComparison.OrdinalIgnoreCase))
                                        {
                                            isMatch = true;
                                        }
                                        else if (normalizedInstall != null && normTarget.StartsWith(normalizedInstall, StringComparison.OrdinalIgnoreCase))
                                        {
                                            isMatch = true;
                                        }

                                        if (isMatch)
                                        {
                                            File.Delete(lnk);
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
    }
}
