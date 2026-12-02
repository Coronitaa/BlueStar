using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Mods;

/// <summary>
/// Dedicated mod manager for Unity games supporting BepInEx plugins (BepInEx/plugins) and custom mods.
/// </summary>
public sealed class UnityModManager : IModManager
{
    private readonly ILogger<UnityModManager> _logger;

    public string Id => "unity";
    public string DisplayName => "Unity BepInEx Plugins Manager (BepInEx/plugins)";

    public UnityModManager(ILogger<UnityModManager> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsSupported(GameInstance instance) => instance.Engine?.Type == EngineType.Unity;

    public string GetModsDirectory(GameInstance instance)
    {
        if (string.IsNullOrWhiteSpace(instance.InstallPath) || !Directory.Exists(instance.InstallPath))
            return string.Empty;

        var gameRoot = GameModPathResolver.FindGameRoot(instance.InstallPath, instance.ExecutablePath);
        var effectiveRoot = !string.IsNullOrWhiteSpace(gameRoot) ? gameRoot : instance.InstallPath;
        var resolution = GameModPathResolver.ResolveModPaths(instance);
        if (!string.IsNullOrWhiteSpace(resolution.WorkshopDirectory) &&
            !GenericModManager.IsBaseOrGameRootDirectory(resolution.WorkshopDirectory, instance.InstallPath, gameRoot))
        {
            return resolution.WorkshopDirectory;
        }
        if (!string.IsNullOrWhiteSpace(resolution.PrimaryDirectory) &&
            !GenericModManager.IsBaseOrGameRootDirectory(resolution.PrimaryDirectory, instance.InstallPath, gameRoot))
        {
            return resolution.PrimaryDirectory;
        }

        var bepPlugins = Path.Combine(effectiveRoot, "BepInEx", "plugins");
        if (Directory.Exists(Path.Combine(effectiveRoot, "BepInEx")))
        {
            return bepPlugins;
        }

        return Path.Combine(effectiveRoot, "mods");
    }

    public Task<IReadOnlyList<ModItem>> GetInstalledModsAsync(GameInstance instance, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instance.InstallPath) || !Directory.Exists(instance.InstallPath))
            return Task.FromResult<IReadOnlyList<ModItem>>([]);

        var gameRoot = GameModPathResolver.FindGameRoot(instance.InstallPath, instance.ExecutablePath);
        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddCandidate(string? dir)
        {
            if (!string.IsNullOrWhiteSpace(dir) &&
                Directory.Exists(dir) &&
                !GenericModManager.IsBaseOrGameRootDirectory(dir, instance.InstallPath, gameRoot))
            {
                candidateDirs.Add(dir);
            }
        }

        var resolution = GameModPathResolver.ResolveModPaths(instance);

        AddCandidate(resolution.WorkshopDirectory);
        AddCandidate(resolution.BepInExDirectory);

        foreach (var dir in resolution.ScanDirectories)
        {
            AddCandidate(dir);
        }

        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { instance.InstallPath };
        if (!string.IsNullOrWhiteSpace(gameRoot))
            roots.Add(gameRoot);

        foreach (var root in roots)
        {
            AddCandidate(Path.Combine(root, "BepInEx", "plugins"));
            AddCandidate(Path.Combine(root, "BepInEx", "patchers"));
            AddCandidate(Path.Combine(root, "mods"));
            AddCandidate(Path.Combine(root, "Mods"));
            AddCandidate(Path.Combine(root, "Mods", "Workshop"));
            AddCandidate(Path.Combine(root, "mods", "workshop"));
        }


        var result = new List<ModItem>();
        try
        {
            result = GenericModManager.ScanCandidateDirectories(candidateDirs, resolution);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read Unity mods for {Game}", instance.Name);
        }

        return Task.FromResult<IReadOnlyList<ModItem>>(result.AsReadOnly());
    }

    public async Task<bool> InstallModAsync(GameInstance instance, string sourceFilePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return false;

        var modsDir = GetModsDirectory(instance);
        if (string.IsNullOrWhiteSpace(modsDir)) return false;

        return await Task.Run(() =>
        {
            try
            {
                var ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
                if (ext is ".zip" or ".rar" or ".7z" or ".tar" or ".gz")
                {
                    var pluginFolder = Path.Combine(modsDir, Path.GetFileNameWithoutExtension(sourceFilePath));
                    BlueStar.Infrastructure.Common.ArchiveExtractor.ExtractToDirectory(sourceFilePath, pluginFolder, overwrite: true);
                    return true;
                }
                else
                {
                    var dest = Path.Combine(modsDir, Path.GetFileName(sourceFilePath));
                    File.Copy(sourceFilePath, dest, overwrite: true);
                    return true;
                }

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to install Unity plugin {Path}", sourceFilePath);
                return false;
            }
        }, ct).ConfigureAwait(false);
    }

    public Task<bool> UninstallModAsync(GameInstance instance, string modId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instance.InstallPath) || string.IsNullOrWhiteSpace(modId))
            return Task.FromResult(false);

        // 1. Direct path check
        if (File.Exists(modId))
        {
            try { File.Delete(modId); return Task.FromResult(true); } catch { }
        }
        if (Directory.Exists(modId))
        {
            try { Directory.Delete(modId, recursive: true); return Task.FromResult(true); } catch { }
        }

        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolution = GameModPathResolver.ResolveModPaths(instance);
        if (!string.IsNullOrWhiteSpace(resolution.PrimaryDirectory)) candidateDirs.Add(resolution.PrimaryDirectory);
        foreach (var s in resolution.ScanDirectories) candidateDirs.Add(s);

        if (!string.IsNullOrWhiteSpace(instance.InstallPath))
        {
            candidateDirs.Add(Path.Combine(instance.InstallPath, "BepInEx", "plugins"));
            candidateDirs.Add(Path.Combine(instance.InstallPath, "mods"));
            candidateDirs.Add(Path.Combine(instance.InstallPath, "Mods"));
        }

        bool deletedAny = false;
        var cleanModId = modId.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? modId.Substring(0, modId.Length - 9)
            : modId;

        try
        {
            foreach (var modsDir in candidateDirs)
            {
                if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir)) continue;

                var fileCandidates = new[]
                {
                    Path.Combine(modsDir, modId),
                    Path.Combine(modsDir, cleanModId),
                    Path.Combine(modsDir, cleanModId + ".disabled")
                };

                foreach (var f in fileCandidates)
                {
                    if (File.Exists(f))
                    {
                        File.Delete(f);
                        deletedAny = true;

                        var baseName = Path.GetFileNameWithoutExtension(cleanModId);
                        var infoJson = Path.Combine(modsDir, $"{baseName}_info.json");
                        if (File.Exists(infoJson)) File.Delete(infoJson);

                        var thumbPng = Path.Combine(modsDir, $"{baseName}.png");
                        if (File.Exists(thumbPng)) try { File.Delete(thumbPng); } catch { }

                        // If Tabletop Simulator, remove entry from WorkshopFileInfos.json
                        if (resolution.GameCategory == "TabletopSimulator")
                        {
                            var ttsIndex = Path.Combine(modsDir, "WorkshopFileInfos.json");
                            if (File.Exists(ttsIndex))
                            {
                                try
                                {
                                    var text = File.ReadAllText(ttsIndex);
                                    if (!string.IsNullOrWhiteSpace(text))
                                    {
                                        using var doc = System.Text.Json.JsonDocument.Parse(text);
                                        if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                                        {
                                            var remaining = new List<Dictionary<string, string>>();
                                            foreach (var el in doc.RootElement.EnumerateArray())
                                            {
                                                var dirStr = el.TryGetProperty("Directory", out var d) ? d.GetString() ?? "" : "";
                                                var idStr = el.TryGetProperty("Id", out var i) ? i.GetString() ?? "" : "";
                                                var nameStr = el.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";

                                                if (idStr == baseName || dirStr.Contains(baseName))
                                                    continue;

                                                remaining.Add(new Dictionary<string, string>
                                                {
                                                    ["Directory"] = dirStr,
                                                    ["Name"] = nameStr,
                                                    ["Id"] = idStr
                                                });
                                            }

                                            var newJson = System.Text.Json.JsonSerializer.Serialize(remaining, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                                            File.WriteAllText(ttsIndex, newJson);
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    else if (Directory.Exists(f))
                    {
                        Directory.Delete(f, recursive: true);
                        deletedAny = true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to uninstall Unity plugin {Id}", modId);
        }

        return Task.FromResult(deletedAny);
    }

    public Task<bool> ToggleModAsync(GameInstance instance, string modId, bool isEnabled, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instance.InstallPath) || string.IsNullOrWhiteSpace(modId))
            return Task.FromResult(false);

        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolution = GameModPathResolver.ResolveModPaths(instance);
        if (!string.IsNullOrWhiteSpace(resolution.PrimaryDirectory)) candidateDirs.Add(resolution.PrimaryDirectory);
        foreach (var s in resolution.ScanDirectories) candidateDirs.Add(s);

        if (!string.IsNullOrWhiteSpace(instance.InstallPath))
        {
            candidateDirs.Add(Path.Combine(instance.InstallPath, "BepInEx", "plugins"));
            candidateDirs.Add(Path.Combine(instance.InstallPath, "mods"));
            candidateDirs.Add(Path.Combine(instance.InstallPath, "Mods"));
        }

        var cleanModId = modId.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? modId.Substring(0, modId.Length - 9)
            : modId;

        bool toggledAny = false;

        try
        {
            foreach (var modsDir in candidateDirs)
            {
                if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir)) continue;

                var normalPath = Path.Combine(modsDir, cleanModId);
                var disabledPath = Path.Combine(modsDir, cleanModId + ".disabled");

                // Directory toggle
                if (Directory.Exists(normalPath) && !isEnabled)
                {
                    Directory.Move(normalPath, disabledPath);
                    toggledAny = true;
                }
                else if (Directory.Exists(disabledPath) && isEnabled)
                {
                    Directory.Move(disabledPath, normalPath);
                    toggledAny = true;
                }

                // File toggle
                if (File.Exists(normalPath) && !isEnabled)
                {
                    File.Move(normalPath, disabledPath, overwrite: true);
                    toggledAny = true;
                }
                else if (File.Exists(disabledPath) && isEnabled)
                {
                    File.Move(disabledPath, normalPath, overwrite: true);
                    toggledAny = true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to toggle Unity plugin {Id}", modId);
        }

        return Task.FromResult(toggledAny);
    }

    private static long CalculateDirectorySize(string directoryPath)
    {
        try
        {
            var files = Directory.GetFiles(directoryPath, "*", SearchOption.AllDirectories);
            long total = 0;
            foreach (var f in files)
            {
                try { total += new FileInfo(f).Length; } catch { }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }
}
