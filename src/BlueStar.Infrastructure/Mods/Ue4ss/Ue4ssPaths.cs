using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace BlueStar.Infrastructure.Mods.Ue4ss;

/// <summary>Where the Unreal shipping executable lives and where UE4SS files go relative to it.</summary>
public sealed record UnrealTarget(string Directory, string ExePath, string Platform)
{
    /// <summary>The "&lt;Project&gt;" folder (parent of Binaries) that owns Content\Paks.</summary>
    public string ProjectDirectory => Path.GetFullPath(Path.Combine(Directory, "..", ".."));

    public string PaksDirectory => Path.Combine(ProjectDirectory, "Content", "Paks");
}

public static class Ue4ssPaths
{
    public const string SettingsFileName = "UE4SS-settings.ini";
    public const string ManifestFileName = "bluestar-ue4ss.json";

    private static readonly Regex ShippingExe = new(@"-(Win64|WinGDK)-Shipping\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private const int MaxDepth = 6;

    /// <summary>
    /// Finds the folder containing "&lt;Project&gt;-Win64-Shipping.exe" (or WinGDK for Game Pass builds).
    /// Prefers Binaries\Win64 / Binaries\WinGDK outside the Engine folder, then the biggest exe.
    /// </summary>
    public static UnrealTarget? ResolveTarget(string? gameInstallPath)
    {
        if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath)) return null;

        var root = Path.GetFullPath(gameInstallPath);
        var candidates = new List<(string Path, int Score, long Size)>();
        Walk(root, 0);
        if (candidates.Count == 0) return null;

        var best = candidates.OrderByDescending(c => c.Score).ThenByDescending(c => c.Size).First();
        var platform = ShippingExe.Match(best.Path).Groups[1].Value;
        return new UnrealTarget(Path.GetDirectoryName(best.Path)!, best.Path, platform);

        void Walk(string dir, int depth)
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*-Shipping.exe"); }
            catch { return; }

            foreach (var f in files)
            {
                if (!ShippingExe.IsMatch(f)) continue;
                var rel = Path.GetRelativePath(root, f);
                var parent = Path.GetFileName(Path.GetDirectoryName(f)) ?? "";
                var grand = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(f)) ?? "") ?? "";
                var score = 0;
                if (grand.Equals("Binaries", StringComparison.OrdinalIgnoreCase) &&
                    (parent.Equals("Win64", StringComparison.OrdinalIgnoreCase) || parent.Equals("WinGDK", StringComparison.OrdinalIgnoreCase)))
                    score += 10;
                if (rel.StartsWith("Engine" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) score -= 20;
                if (parent.Equals("Win64", StringComparison.OrdinalIgnoreCase)) score += 1;
                long size = 0;
                try { size = new FileInfo(f).Length; } catch { }
                candidates.Add((f, score, size));
            }

            if (depth >= MaxDepth) return;
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(dir); }
            catch { return; }
            foreach (var s in subs)
            {
                var name = Path.GetFileName(s);
                if (name.StartsWith('.') || name.Equals("Content", StringComparison.OrdinalIgnoreCase)) continue;
                try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                Walk(s, depth + 1);
            }
        }
    }

    /// <summary>Folder that holds UE4SS.dll: "ue4ss" for v3+, the exe folder for v2.x layouts.</summary>
    public static string BaseDirectory(string targetDirectory)
    {
        var modern = Path.Combine(targetDirectory, "ue4ss");
        if (Directory.Exists(modern)) return modern;
        return File.Exists(Path.Combine(targetDirectory, "UE4SS.dll")) ? targetDirectory : modern;
    }

    public static string SettingsPath(string targetDirectory) => Path.Combine(BaseDirectory(targetDirectory), SettingsFileName);

    public static string ModsDirectory(string targetDirectory) => Path.Combine(BaseDirectory(targetDirectory), "Mods");

    public static bool IsInstalled(string targetDirectory) =>
        File.Exists(Path.Combine(targetDirectory, "dwmapi.dll")) &&
        File.Exists(Path.Combine(BaseDirectory(targetDirectory), "UE4SS.dll"));

    /// <summary>Major.minor read from the exe's version resource, or null when it does not look like an Unreal version (4.x / 5.x).</summary>
    public static (int Major, int Minor)? DetectEngineVersion(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return null;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(exePath);
            return ParseEngineVersion(vi.ProductVersion) ?? ParseEngineVersion(vi.FileVersion);
        }
        catch
        {
            return null;
        }
    }

    public static (int Major, int Minor)? ParseEngineVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = Regex.Match(raw, @"^\s*(\d+)\.(\d+)");
        if (!m.Success) return null;
        var major = int.Parse(m.Groups[1].Value);
        var minor = int.Parse(m.Groups[2].Value);
        return major is 4 or 5 ? (major, minor) : null;
    }
}
