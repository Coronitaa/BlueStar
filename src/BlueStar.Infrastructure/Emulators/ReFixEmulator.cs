using BlueStar.Core.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Emulators;

/// <summary>
/// Emulator provider for ReFix (Universal Multi-Engine online and offline LAN emulator).
/// Integrates directly with the ReFix_deploy backend suite located at C:\Users\Valen\Desktop\STEAM_EMU\ReFix_deploy
/// and project tools, executing deploy_helper.ps1, detect_game.ps1, apply_firewall.ps1, and Uninstall_ReFix.bat.
/// </summary>
public sealed partial class ReFixEmulator : IEmulator
{
    private readonly ILogger<ReFixEmulator> _logger;

    public string Id => "refix";
    public string DisplayName => "ReFix Emulator";
    public string Description => "Universal game emulation backend: ReFix Mixed (LAN + Online), ReFix LAN Offline and ReFix Online Legacy (Steam Spacewar 480).";

    /// <summary>Option id of ReFix LAN Offline (bin\lan_offline). Contains "goldberg" so every LAN check still applies to it.</summary>
    public const string LanOfflineOptionId = "refix_goldberg_offline";

    /// <summary>
    /// Name of what is deployed in a game. Both LAN products deploy the same files, so for a LAN install the
    /// instance's option id says which one it is; <paramref name="detectedMode"/> comes from <see cref="GetInstalledMode"/>.
    /// </summary>
    public static string DescribeInstalledMode(string? detectedMode, string? optionId)
    {
        var optionIsLan = optionId?.Contains("goldberg", StringComparison.OrdinalIgnoreCase) == true;
        if (detectedMode == null || (optionIsLan && detectedMode.Contains("LAN", StringComparison.Ordinal)))
            return GetOptionDisplayName(optionId);
        return detectedMode;
    }

    /// <summary>
    /// The answers AutoDeploy would ask for, passed as environment variables (older deploy_helper.ps1 versions
    /// ignore unknown variables, unlike unknown parameters): portable runtime libraries always on, and the
    /// ReFix catalog mods the game's admin preset picked.
    /// </summary>
    public static Dictionary<string, string> BuildDeployEnvironment(GameInstance instance)
    {
        var env = new Dictionary<string, string> { ["REFIX_PORTABLE_RUNTIME"] = "Y" };
        if (instance.ReFixModIds != null)
            env["REFIX_GAME_MODS"] = instance.ReFixModIds.Count == 0 ? "none" : string.Join(",", instance.ReFixModIds);
        return env;
    }

    public static bool IsLanOfflineOption(string? optionId) =>
        string.Equals(optionId, LanOfflineOptionId, StringComparison.OrdinalIgnoreCase);

    /// <summary>User-facing name of a ReFix option id (refix_goldberg, refix_goldberg_offline, refix_valve).</summary>
    public static string GetOptionDisplayName(string? optionId) =>
        IsLanOfflineOption(optionId) ? "ReFix LAN Offline"
        : optionId?.Contains("goldberg", StringComparison.OrdinalIgnoreCase) == true ? "ReFix Mixed (LAN + Online)"
        : "ReFix Online Legacy (Steam)";

    public ReFixEmulator(ILogger<ReFixEmulator> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Resolves the absolute path to the ReFix_deploy directory dynamically.
    /// Checks AppData tools, AppContext BaseDirectory, AppDomain BaseDirectory, and workspace tools.
    /// </summary>
    public static string? GetReFixDeployPath(GameInstance? instance = null)
    {
        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var toolsRoot = Path.Combine(baseDir, "BlueStar", "tools");

        if (instance != null && !string.IsNullOrWhiteSpace(instance.InstalledEmulatorVersion))
        {
            var cleanVer = instance.InstalledEmulatorVersion.Trim().TrimStart('v', 'V');
            var versionCandidates = new[]
            {
                Path.Combine(toolsRoot, "ReFix_versions", $"v{cleanVer}", "ReFix_deploy"),
                Path.Combine(toolsRoot, "ReFix_versions", $"v{cleanVer}"),
                Path.Combine(AppContext.BaseDirectory, "tools", "ReFix_versions", $"v{cleanVer}", "ReFix_deploy"),
                Path.Combine(AppContext.BaseDirectory, "tools", "ReFix_versions", $"v{cleanVer}"),
                Path.Combine(Directory.GetCurrentDirectory(), "src", "BlueStar.App", "tools", "ReFix_versions", $"v{cleanVer}", "ReFix_deploy"),
                Path.Combine(Directory.GetCurrentDirectory(), "src", "BlueStar.App", "tools", "ReFix_versions", $"v{cleanVer}")
            };

            foreach (var vPath in versionCandidates)
            {
                if (Directory.Exists(Path.Combine(vPath, "bin")))
                {
                    return vPath;
                }
            }
        }

        var appDataTools = Path.Combine(toolsRoot, "ReFix_deploy");

        var candidates = new List<string>
        {
            appDataTools,
            Path.Combine(AppContext.BaseDirectory, "tools", "ReFix_deploy"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "ReFix_deploy"),
            Path.Combine(Directory.GetCurrentDirectory(), "src", "BlueStar.App", "tools", "ReFix_deploy"),
            Path.Combine(Directory.GetCurrentDirectory(), "tools", "ReFix_deploy")
        };

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            candidates.Add(Path.Combine(dir.FullName, "tools", "ReFix_deploy"));
            candidates.Add(Path.Combine(dir.FullName, "src", "BlueStar.App", "tools", "ReFix_deploy"));
            dir = dir.Parent;
        }

        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current != null)
        {
            candidates.Add(Path.Combine(current.FullName, "tools", "ReFix_deploy"));
            candidates.Add(Path.Combine(current.FullName, "src", "BlueStar.App", "tools", "ReFix_deploy"));
            current = current.Parent;
        }

        var suites = candidates.Where(IsDeploySuite).ToList();
        if (suites.Count == 0) return null;

        // A suite downloaded into AppData by an earlier ReFix update must not shadow a newer one bundled with the app.
        var chosen = suites[0];
        if (string.Equals(chosen, appDataTools, StringComparison.OrdinalIgnoreCase))
        {
            var bundled = suites.FirstOrDefault(p => !string.Equals(p, appDataTools, StringComparison.OrdinalIgnoreCase));
            if (bundled != null &&
                ParseSuiteVersion(GetCurrentVersionInternal(bundled)) > ParseSuiteVersion(GetCurrentVersionInternal(chosen)))
            {
                chosen = bundled;
            }
        }
        return chosen;
    }

    private static bool IsDeploySuite(string path)
    {
        if (!Directory.Exists(path)) return false;
        var binDir = Path.Combine(path, "bin");
        return File.Exists(Path.Combine(binDir, "steam_api64.dll")) ||
               File.Exists(Path.Combine(binDir, "deploy_helper.ps1")) ||
               File.Exists(Path.Combine(path, "AutoDeploy.bat")) ||
               File.Exists(Path.Combine(path, "Uninstall_ReFix.bat"));
    }

    /// <summary>
    /// Gets the current installed suite version.
    /// </summary>
    public static string GetCurrentVersion(GameInstance? instance = null)
    {
        var deployPath = GetReFixDeployPath(instance);
        if (deployPath == null) return "1.3";
        return GetCurrentVersionInternal(deployPath);
    }

    internal static string GetCurrentVersionInternal(string deployPath)
    {
        var versionFile = Path.Combine(deployPath, "refix_version.json");
        if (File.Exists(versionFile))
        {
            try
            {
                var json = File.ReadAllText(versionFile);
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("version", out var v) && v.GetString() is string ver)
                {
                    return ver.Trim().TrimStart('v', 'V');
                }
            }
            catch { }
        }

        return "1.3";
    }

    /// <summary>
    /// ReFix suite version the bundled ReFix_StandardDeploy scripts were taken from.
    /// </summary>
    private static readonly Version StandardDeployBaseline = new(1, 3, 3);

    /// <summary>
    /// Picks the deploy_helper.ps1 to run against <paramref name="binDir"/>.
    /// Suites newer than the standard scripts must run their own copy: the standard script does not know their
    /// ReFix.ini keys (e.g. v1.4.0's [Photon] Backend=ReFixCloud) and would write settings that break those games.
    /// </summary>
    internal static string ResolveDeployScript(GameInstance instance, string deployPath, string binDir, string scriptName)
    {
        var versionScript = Path.Combine(binDir, scriptName);
        if (UsesVersionDeployScripts(instance, deployPath) && File.Exists(versionScript)) return versionScript;

        var standardScript = StandardDeployScript(scriptName);
        return standardScript ?? versionScript;
    }

    /// <summary>
    /// Firewall rules always come from BlueStar's standard apply_firewall.ps1, which never prompts for UAC;
    /// the suites' own copies elevate with -Verb RunAs. Returns null (skip the step) when it is missing.
    /// </summary>
    internal static string? ResolveFirewallScript() => StandardDeployScript("apply_firewall.ps1");

    private static string? StandardDeployScript(string scriptName)
    {
        var standardDeployPath = Path.Combine(AppContext.BaseDirectory, "tools", "ReFix_StandardDeploy");
        if (!Directory.Exists(standardDeployPath))
        {
            standardDeployPath = Path.Combine(Directory.GetCurrentDirectory(), "src", "BlueStar.App", "tools", "ReFix_StandardDeploy");
        }
        var standardScript = Path.Combine(standardDeployPath, "bin", scriptName);
        return File.Exists(standardScript) ? standardScript : null;
    }

    private static bool UsesVersionDeployScripts(GameInstance instance, string deployPath)
    {
        if (instance.UseVersionDeployScript) return true;
        var suiteVersion = ParseSuiteVersion(GetCurrentVersionInternal(deployPath));
        return suiteVersion != null && suiteVersion > StandardDeployBaseline;
    }

    /// <summary>
    /// Early ReFix tags packed two digits into the minor part: v1.21 and v1.23 are 1.2.1 and 1.2.3, older than v1.3.1.
    /// </summary>
    internal static Version? ParseSuiteVersion(string version)
    {
        var parts = version.Trim().TrimStart('v', 'V').Split('.');
        if (parts.Length == 2 && parts[1].Length == 2 && parts[1].All(char.IsDigit))
        {
            parts = new[] { parts[0], parts[1][..1], parts[1][1..] };
        }
        return Version.TryParse(string.Join('.', parts), out var parsed) ? parsed : null;
    }

    public bool IsSupported(GameInstance instance)
    {
        return true;
    }

    public Task<EmulatorStatus> GetStatusAsync(GameInstance instance, CancellationToken ct = default)
    {
        bool isInstalled = IsEmulatorInstalled(instance.InstallPath);
        string installedMode = DescribeInstalledMode(GetInstalledMode(instance.InstallPath), instance.EmulatorId);
        bool isActive = instance.EmulatorEnabled || isInstalled;

        string statusMsg = isInstalled ? $"Installed ({installedMode}) ● Ready" : "Not Installed";
        string backendInfo = isInstalled ? $"ReFix Deploy Suite v{GetCurrentVersion(instance)} ({installedMode})" : "ReFix Suite Deployable";
        string networkInfo = !installedMode.Contains("LAN", StringComparison.Ordinal) ? "Steam Online Spacewar (AppID 480)"
            : installedMode.Contains("Offline", StringComparison.Ordinal) ? "LAN Broadcast / Local Peer-to-Peer"
            : "LAN Broadcast + optional Steam friends";

        var config = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(instance.InstallPath))
        {
            config["InstallPath"] = instance.InstallPath;
            config["Mode"] = installedMode;
        }

        return Task.FromResult(new EmulatorStatus
        {
            EmulatorId = instance.EmulatorId ?? Id,
            EmulatorName = DisplayName,
            IsConfigured = isInstalled,
            IsActive = isActive,
            StatusMessage = statusMsg,
            BackendInfo = backendInfo,
            NetworkInfo = networkInfo,
            ConfigValues = config
        });
    }

    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        MaxRecursionDepth = 6,
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false
    };

    public static bool IsEmulatorInstalled(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) return false;

        try
        {
            var hasReFixIni = Directory.GetFiles(installPath, "ReFix.ini", SafeEnumOptions).Length > 0;
            var hasValveBackup = Directory.GetFiles(installPath, "steam_api64_valve.dll", SafeEnumOptions).Length > 0 ||
                                 Directory.GetFiles(installPath, "steam_api_valve.dll", SafeEnumOptions).Length > 0 ||
                                 Directory.GetFiles(installPath, "steam_api64_original.dll", SafeEnumOptions).Length > 0 ||
                                 Directory.GetFiles(installPath, "steam_api_original.dll", SafeEnumOptions).Length > 0;

            var hasGoldbergBinary = Directory.GetFiles(installPath, "goldberg_steam_api64.dll", SafeEnumOptions).Length > 0 ||
                                    Directory.GetFiles(installPath, "goldberg_steam_api.dll", SafeEnumOptions).Length > 0 ||
                                    Directory.GetFiles(installPath, "local_save.txt", SafeEnumOptions).Length > 0;

            return hasReFixIni || hasValveBackup || hasGoldbergBinary;
        }
        catch
        {
            return false;
        }
    }

    public static string? GetInstalledMode(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) return null;

        try
        {
            // 1. If ReFix.ini exists, parse configured [Online] Mode
            var refixInis = Directory.GetFiles(installPath, "ReFix.ini", SafeEnumOptions);
            if (refixInis.Length > 0)
            {
                foreach (var iniFile in refixInis)
                {
                    try
                    {
                        var lines = File.ReadAllLines(iniFile);
                        foreach (var line in lines)
                        {
                            var trimmed = line.Trim();
                            if (trimmed.StartsWith("Mode=", StringComparison.OrdinalIgnoreCase))
                            {
                                var modeVal = trimmed.Substring(5).Trim();
                                if (modeVal.Equals("goldberg", StringComparison.OrdinalIgnoreCase) ||
                                    modeVal.Equals("offline", StringComparison.OrdinalIgnoreCase) ||
                                    modeVal.Equals("lan", StringComparison.OrdinalIgnoreCase))
                                {
                                    return "ReFix LAN";
                                }
                                if (modeVal.Equals("valve", StringComparison.OrdinalIgnoreCase))
                                {
                                    return "ReFix Online (Steam)";
                                }
                            }
                        }
                    }
                    catch { }
                }
            }

            // 2. Check for explicit Goldberg indicators
            var hasGoldberg = Directory.GetFiles(installPath, "goldberg_steam_api64.dll", SafeEnumOptions).Length > 0 ||
                              Directory.GetFiles(installPath, "goldberg_steam_api.dll", SafeEnumOptions).Length > 0 ||
                              Directory.GetFiles(installPath, "local_save.txt", SafeEnumOptions).Length > 0;
            if (hasGoldberg) return "ReFix LAN";

            // 3. Check for ReFix / Valve indicators
            var hasValveBackup = Directory.GetFiles(installPath, "steam_api64_valve.dll", SafeEnumOptions).Length > 0 ||
                                 Directory.GetFiles(installPath, "steam_api_valve.dll", SafeEnumOptions).Length > 0 ||
                                 Directory.GetFiles(installPath, "steam_api64_original.dll", SafeEnumOptions).Length > 0 ||
                                 Directory.GetFiles(installPath, "steam_api_original.dll", SafeEnumOptions).Length > 0;
            if (refixInis.Length > 0 || hasValveBackup) return "ReFix Online (Steam)";
        }
        catch { }

        return null;
    }

    public Task<bool> DeployOptionAsync(GameInstance instance, string optionId, CancellationToken ct = default)
    {
        return DeployOptionAsync(instance, optionId, null, ct);
    }

    public async Task<bool> DeployOptionAsync(
        GameInstance instance,
        string optionId,
        IProgress<DeployProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instance.InstallPath) || !Directory.Exists(instance.InstallPath))
        {
            _logger.LogError("Cannot deploy ReFix: Game is not installed at {Path}", instance.InstallPath);
            progress?.Report(new DeployProgress { Percentage = 0, Message = "Game is not installed in the specified path. Please install it first." });
            return false;
        }

        try
        {
            var files = Directory.GetFiles(instance.InstallPath, "*", SafeEnumOptions);
            if (files.Length == 0)
            {
                _logger.LogError("Cannot deploy ReFix: Install directory '{Path}' is empty.", instance.InstallPath);
                progress?.Report(new DeployProgress { Percentage = 0, Message = "Game folder is empty. Please download or install the game first." });
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to verify game install path {Path}", instance.InstallPath);
            progress?.Report(new DeployProgress { Percentage = 0, Message = $"Error verifying installation: {ex.Message}" });
            return false;
        }

        var deployPath = GetReFixDeployPath(instance);
        if (deployPath == null)
        {
            _logger.LogError("ReFix_deploy folder not found in known paths.");
            progress?.Report(new DeployProgress { Percentage = 0, Message = "ReFix_deploy suite was not found in application tools or AppData." });
            return false;
        }

        if (!OperatingSystem.IsWindows())
            return await DeployWithAutoDeployShAsync(instance, optionId, deployPath, progress, ct).ConfigureAwait(false);

        var binDir = Directory.Exists(Path.Combine(deployPath, "bin")) ? Path.Combine(deployPath, "bin") : deployPath;
        var isGoldberg = optionId.Contains("goldberg", StringComparison.OrdinalIgnoreCase);
        var onlineMode = isGoldberg ? "goldberg" : "valve";
        // deploy_helper.ps1 picks the product folder from this: goldberg = bin\lan, lanoffline = bin\lan_offline, valve = bin\online
        var helperMode = IsLanOfflineOption(optionId) ? "lanoffline" : onlineMode;
        var modeDisplayName = GetOptionDisplayName(optionId);

        _logger.LogInformation("Deploying ReFix ({Mode}) via ReFix_deploy scripts for {Name} at {Path}", helperMode, instance.Name, instance.InstallPath);

        // Verify that ReFix digital signature is installed in the system; if not, install it
        // try
        // {
        //     await BlueStar.Infrastructure.Services.ReFixCertificateHelper.EnsureCertificateInstalledAsync(_logger, ct).ConfigureAwait(false);
        // }
        // catch (Exception ex)
        // {
        //     _logger.LogWarning(ex, "Non-fatal error while ensuring ReFix certificate installation.");
        // }

        try
        {
            var targetDir = instance.InstallPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            // ─────────────────────────────────────────────────────────────
            // ETAPA 1: Análisis del juego mediante detect_game.ps1
            // ─────────────────────────────────────────────────────────────
            progress?.Report(new DeployProgress
            {
                Percentage = 10,
                Message = "Analyzing game directory with detect_game.ps1...",
                CurrentStep = "Detection"
            });

            var detection = await RunGameDetectorAsync(targetDir, binDir, instance.ExecutablePath, ct).ConfigureAwait(false);

            var gameName = !string.IsNullOrWhiteSpace(instance.Name) ? instance.Name : (!string.IsNullOrWhiteSpace(detection.GameName) ? detection.GameName : Path.GetFileName(targetDir));
            var engineType = !string.IsNullOrWhiteSpace(detection.EngineType) && detection.EngineType != "Native"
                ? detection.EngineType
                : (instance.Engine?.Type switch
                {
                    EngineType.Unity => "Unity",
                    EngineType.UnrealEngine => "Unreal",
                    EngineType.Godot => "Godot",
                    _ => !string.IsNullOrWhiteSpace(detection.EngineType) ? detection.EngineType : "Native"
                });

            var exeDir = !string.IsNullOrWhiteSpace(detection.ExeDir) && Directory.Exists(detection.ExeDir)
                ? detection.ExeDir
                : (!string.IsNullOrWhiteSpace(instance.ExecutablePath) && File.Exists(instance.ExecutablePath)
                    ? Path.GetDirectoryName(instance.ExecutablePath)!
                    : targetDir);

            var gameExePath = !string.IsNullOrWhiteSpace(detection.GameExePath) && File.Exists(detection.GameExePath)
                ? detection.GameExePath
                : (!string.IsNullOrWhiteSpace(instance.ExecutablePath) && File.Exists(instance.ExecutablePath)
                    ? instance.ExecutablePath
                    : null);

            var realAppIdStr = instance.AppId > 0
                ? instance.AppId.ToString()
                : (!string.IsNullOrWhiteSpace(detection.DetectedAppId) && detection.DetectedAppId != "0" ? detection.DetectedAppId : "480");
            var maskAppIdStr = isGoldberg ? realAppIdStr : "480";
            var userName = !string.IsNullOrWhiteSpace(instance.CustomEmulatorUsername)
                ? instance.CustomEmulatorUsername.Trim()
                : Environment.UserName;
            var lanPort = "47584";
            var dlcMode = "all";
            var dlcListStr = "all";

            _logger.LogInformation("[ReFix Detection] Engine: {Engine}, ExeDir: {ExeDir}, Exe: {Exe}, RealAppId: {RealAppId}, Mode: {Mode}",
                engineType, exeDir, gameExePath, realAppIdStr, onlineMode);

            // ─────────────────────────────────────────────────────────────
            // STAGE 2: Pre-cleanup and restoration with Uninstall_ReFix.bat
            // ─────────────────────────────────────────────────────────────
            progress?.Report(new DeployProgress
            {
                Percentage = 25,
                Message = "Cleaning previous installation with Uninstall_ReFix.bat...",
                CurrentStep = "Cleanup"
            });

            await UninstallAsync(instance, ct).ConfigureAwait(false);

            // ─────────────────────────────────────────────────────────────
            // STAGE 3: Run deploy_helper.ps1 with all parameters
            // ─────────────────────────────────────────────────────────────
            progress?.Report(new DeployProgress
            {
                Percentage = 50,
                Message = $"Running deploy_helper.ps1 ({modeDisplayName} - {engineType})...",
                CurrentStep = "DeployHelper"
            });

            var helperPs1 = ResolveDeployScript(instance, deployPath, binDir, "deploy_helper.ps1");
            _logger.LogInformation("[ReFix] Using deploy script {Script}", helperPs1);

            if (!File.Exists(helperPs1))
            {
                throw new FileNotFoundException($"Deployment script not found: {helperPs1}");
            }

            var helperArgs = new StringBuilder();
            helperArgs.Append("-NoProfile -ExecutionPolicy Bypass -File ");
            helperArgs.Append($"\"{helperPs1}\" ");
            helperArgs.Append($"-TargetDir \"{EscapePsArg(targetDir)}\" ");
            helperArgs.Append($"-BinDir \"{EscapePsArg(binDir)}\" ");
            helperArgs.Append($"-ExeDir \"{EscapePsArg(exeDir)}\" ");
            helperArgs.Append($"-EngineType \"{EscapePsArg(engineType)}\" ");
            helperArgs.Append($"-OnlineMode \"{EscapePsArg(helperMode)}\" ");
            helperArgs.Append($"-GameName \"{EscapePsArg(gameName)}\" ");
            helperArgs.Append($"-UserName \"{EscapePsArg(userName)}\" ");
            helperArgs.Append($"-RealAppId \"{EscapePsArg(realAppIdStr)}\" ");
            helperArgs.Append($"-MaskAppId \"{EscapePsArg(maskAppIdStr)}\" ");
            helperArgs.Append("-Language \"english\" ");
            helperArgs.Append($"-DLCs \"{EscapePsArg(dlcListStr)}\" ");
            helperArgs.Append($"-DLCMode \"{EscapePsArg(dlcMode)}\" ");
            helperArgs.Append($"-ListenPort \"{EscapePsArg(lanPort)}\" ");
            helperArgs.Append("-CustomBroadcasts \"\"");

            var envVars = BuildDeployEnvironment(instance);
            envVars["BLUESTAR_TARGET_DIR"] = targetDir;
            envVars["BLUESTAR_BIN_DIR"] = binDir;
            envVars["BLUESTAR_EXE_DIR"] = exeDir;
            envVars["BLUESTAR_GAME_NAME"] = gameName;
            envVars["BLUESTAR_USER_NAME"] = userName;
            envVars["BLUESTAR_APP_ID"] = realAppIdStr;

            var (helperExitCode, helperOutput, helperError) = await RunProcessAsync(
                "powershell.exe",
                helperArgs.ToString(),
                binDir,
                line =>
                {
                    _logger.LogInformation("[deploy_helper] {Line}", line);
                    progress?.Report(new DeployProgress
                    {
                        Percentage = 65,
                        Message = line,
                        CurrentStep = "DeployHelper"
                    });
                },
                ct,
                envVars).ConfigureAwait(false);

            if (helperExitCode != 0)
            {
                _logger.LogWarning("deploy_helper.ps1 exited with code {Code}: {Error}", helperExitCode, helperError);
            }

            // BlueStar launches the game itself: the suite's Steam shortcut scripts
            // (Install_ReFix_Steam_Shortcut.bat / add_steam_shortcut.ps1) are not copied into the game.

            // ─────────────────────────────────────────────────────────────
            // STAGE 5: Firewall rule configuration with apply_firewall.ps1
            // ─────────────────────────────────────────────────────────────
            progress?.Report(new DeployProgress
            {
                Percentage = 85,
                Message = "Configuring Windows Defender Firewall rules...",
                CurrentStep = "Firewall"
            });

            var firewallPs1 = ResolveFirewallScript();

            if (firewallPs1 != null &&!string.IsNullOrWhiteSpace(gameExePath) && File.Exists(gameExePath))
            {
                var fwArgs = $"-NoProfile -ExecutionPolicy Bypass -File \"{firewallPs1}\" -GameExe \"{EscapePsArg(gameExePath)}\" -GameName \"{EscapePsArg(gameName)}\" -LanPort \"{EscapePsArg(lanPort)}\" -Mode \"{EscapePsArg(onlineMode)}\"";
                var fwEnv = new Dictionary<string, string>
                {
                    ["BLUESTAR_EXE_PATH"] = gameExePath,
                    ["BLUESTAR_GAME_NAME"] = gameName
                };
                await RunProcessAsync(
                    "powershell.exe",
                    fwArgs,
                    binDir,
                    line => _logger.LogInformation("[apply_firewall] {Line}", line),
                    ct,
                    fwEnv).ConfigureAwait(false);
            }

            // ─────────────────────────────────────────────────────────────
            // STAGE 6: Final Verification
            // ─────────────────────────────────────────────────────────────
            progress?.Report(new DeployProgress
            {
                Percentage = 100,
                Message = $"Successfully deployed and configured {modeDisplayName}!",
                CurrentStep = "Complete"
            });

            EmulatorIniHelper.ApplyOverrides(targetDir, instance.CustomEmulatorUsername, instance.CustomEmulatorSteamId);
            if (Directory.Exists(exeDir) && !string.Equals(exeDir, targetDir, StringComparison.OrdinalIgnoreCase))
            {
                EmulatorIniHelper.ApplyOverrides(exeDir, instance.CustomEmulatorUsername, instance.CustomEmulatorSteamId);
            }

            AppendReFixLog(exeDir, $"Deployed Mode: {modeDisplayName} | Game: {gameName} | Engine: {engineType} | RealAppId: {realAppIdStr} | MaskAppId: {maskAppIdStr}");
            _logger.LogInformation("Successfully deployed ReFix ({OptionId}) for {Game}", optionId, instance.Name);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to deploy ReFix option {Option} for {Game}", optionId, instance.Name);
            progress?.Report(new DeployProgress
            {
                Percentage = 0,
                Message = $"Error during deployment: {ex.Message}",
                CurrentStep = "Error"
            });
            return false;
        }
    }

    public async Task<bool> UninstallAsync(GameInstance instance, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instance.InstallPath) || !Directory.Exists(instance.InstallPath))
            return true;

        _logger.LogInformation("Uninstalling ReFix and restoring original game files in {Path}", instance.InstallPath);

        try
        {
            var targetDir = instance.InstallPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var deployPath = GetReFixDeployPath(instance);

            if (deployPath != null && !OperatingSystem.IsWindows())
            {
                await RunUninstallShAsync(deployPath, targetDir, ct).ConfigureAwait(false);
            }
            // 1. Run Uninstall_ReFix.bat directly with targetDir parameter if available
            else if (deployPath != null)
            {
                var uninstallerBat = Path.Combine(deployPath, "Uninstall_ReFix.bat");
                if (File.Exists(uninstallerBat))
                {
                    SanitizeUninstallerScript(uninstallerBat);
                    _logger.LogInformation("Executing Uninstall_ReFix.bat for {Path}", targetDir);
                    var uninstEnv = new Dictionary<string, string>
                    {
                        ["BLUESTAR_TARGET_DIR"] = targetDir
                    };
                    await RunProcessAsync(
                        "cmd.exe",
                        $"/c \"call \"{uninstallerBat}\" \"{targetDir}\" <nul\"",
                        deployPath,
                        line => _logger.LogInformation("[Uninstall_ReFix] {Line}", line),
                        ct,
                        uninstEnv).ConfigureAwait(false);
                }
            }

            // 2. Comprehensive backup restoration & cleanup fallback to guarantee 100% clean state
            RestoreOriginalFilesFallback(targetDir);

            _logger.LogInformation("Successfully uninstalled ReFix and restored game files for {Name}", instance.Name);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to uninstall ReFix for {Game}", instance.Name);
            return false;
        }
    }

    /// <summary>
    /// Replaces recursive <c>rd /s /q "%%~dpL"</c> in upstream uninstallers with non-recursive <c>rd</c>
    /// so a <c>.refix_installed</c> marker inside the game folder cannot delete the game itself.
    /// </summary>
    internal static void SanitizeUninstallerScript(string uninstallerBatPath)
    {
        if (string.IsNullOrWhiteSpace(uninstallerBatPath) || !File.Exists(uninstallerBatPath))
            return;

        try
        {
            var content = File.ReadAllText(uninstallerBatPath, Encoding.UTF8);
            var sanitized = content
                .Replace("rd /s /q \"%%~dpL\"", "rd \"%%~dpL\"", StringComparison.OrdinalIgnoreCase)
                .Replace("rmdir /s /q \"%%~dpL\"", "rd \"%%~dpL\"", StringComparison.OrdinalIgnoreCase);

            if (!string.Equals(content, sanitized, StringComparison.Ordinal))
            {
                File.WriteAllText(uninstallerBatPath, sanitized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // Best-effort guard; read-only bundled scripts are already patched in source.
        }
    }

    /// <summary>
    /// BlueStar manages Steam shortcuts itself and never requests elevation, so downloaded ReFix
    /// suites are patched on arrival: shortcut scripts are not deployed into game folders and
    /// firewall helpers warn instead of self-elevating with -Verb RunAs.
    /// </summary>
    internal static void SanitizeDeployScripts(string deployPath)
    {
        if (string.IsNullOrWhiteSpace(deployPath) || !Directory.Exists(deployPath))
            return;

        try
        {
            foreach (var relative in new[]
                     {
                         "AutoDeploy.bat",
                         Path.Combine("bin", "deploy_helper.ps1"),
                         Path.Combine("bin", "apply_firewall.ps1"),
                     })
            {
                var path = Path.Combine(deployPath, relative);
                if (!File.Exists(path)) continue;
                var content = File.ReadAllText(path, Encoding.UTF8);
                var sanitized = content
                    .Replace("add_steam_shortcut.ps1", "add_steam_shortcut.ps1.disabled-by-bluestar", StringComparison.OrdinalIgnoreCase)
                    .Replace("Install_ReFix_Steam_Shortcut.bat", "Install_ReFix_Steam_Shortcut.bat.disabled-by-bluestar", StringComparison.OrdinalIgnoreCase);
                if (sanitized.Contains("-Verb RunAs", StringComparison.OrdinalIgnoreCase))
                {
                    sanitized = System.Text.RegularExpressions.Regex.Replace(
                        sanitized,
                        @"^.*-Verb\s+RunAs.*$",
                        "# [Disabled by BlueStar: elevation is never requested]",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline);
                }
                if (!string.Equals(content, sanitized, StringComparison.Ordinal))
                    File.WriteAllText(path, sanitized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // Best-effort guard; bundled scripts are already patched in source.
        }
    }

    public Task<bool> EnableAsync(GameInstance instance, CancellationToken ct = default)
    {
        return DeployOptionAsync(instance, instance.EmulatorId ?? "refix_valve", ct);
    }

    public Task<bool> DisableAsync(GameInstance instance, CancellationToken ct = default)
    {
        return UninstallAsync(instance, ct);
    }

    public Task<bool> ConfigureAsync(GameInstance instance, IDictionary<string, string> config, CancellationToken ct = default)
    {
        _logger.LogInformation("ReFix configuration updated for {Game}", instance.Name);
        return Task.FromResult(true);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Process Execution & Helper Methods
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Escapes double quotes for PowerShell CLI arguments.
    /// </summary>
    public static string EscapePsArg(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Replace("\"", "`\"");
    }

    /// <summary>
    /// Runs an external process asynchronously with redirected streams and non-blocking stdin.
    /// </summary>
    public static async Task<(int ExitCode, string Output, string Error)> RunProcessAsync(
        string fileName,
        string arguments,
        string workingDirectory,
        Action<string>? onOutputLine = null,
        CancellationToken ct = default,
        IDictionary<string, string>? environment = null)
    {
        var outputBuilder = new StringBuilder();
        var errorBuilder = new StringBuilder();

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };

        if (environment != null)
        {
            foreach (var (k, v) in environment)
            {
                process.StartInfo.EnvironmentVariables[k] = v;
            }
        }

        DataReceivedEventHandler? outHandler = null;
        DataReceivedEventHandler? errHandler = null;

        outHandler = (_, e) =>
        {
            if (e.Data != null)
            {
                outputBuilder.AppendLine(e.Data);
                onOutputLine?.Invoke(e.Data);
            }
        };

        errHandler = (_, e) =>
        {
            if (e.Data != null)
            {
                errorBuilder.AppendLine(e.Data);
            }
        };

        try
        {
            process.OutputDataReceived += outHandler;
            process.ErrorDataReceived += errHandler;

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // Close stdin immediately so batch scripts (pause >nul) or prompts never block
            process.StandardInput.Close();

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return (process.ExitCode, outputBuilder.ToString(), errorBuilder.ToString());
        }
        finally
        {
            try
            {
                process.OutputDataReceived -= outHandler;
                process.ErrorDataReceived -= errHandler;
            }
            catch { }
        }
    }

    public static async Task<(string EngineType, string ExeDir, string? GameExePath, string GameName, string DetectedAppId)> RunGameDetectorAsync(
        string targetDir,
        string binDir,
        string? configuredExePath,
        CancellationToken ct)
    {
        string engineType = "Native";
        string exeDir = targetDir;
        string? gameExePath = null;
        string gameName = Path.GetFileName(targetDir);
        string detectedAppId = "";

        var detectScript = Path.Combine(binDir, "detect_game.ps1");
        if (File.Exists(detectScript))
        {
            try
            {
                var detectEnv = new Dictionary<string, string>
                {
                    ["BLUESTAR_TARGET_DIR"] = targetDir
                };
                var (exitCode, stdout, _) = await RunProcessAsync(
                    "powershell.exe",
                    $"-NoProfile -ExecutionPolicy Bypass -File \"{detectScript}\" -TargetDir \"{EscapePsArg(targetDir)}\"",
                    binDir,
                    null,
                    ct,
                    detectEnv).ConfigureAwait(false);

                if (exitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
                {
                    foreach (var line in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var parts = line.Split('=', 2);
                        if (parts.Length == 2)
                        {
                            var key = parts[0].Trim().ToUpperInvariant();
                            var val = parts[1].Trim();
                            switch (key)
                            {
                                case "ENGINE_TYPE":
                                    if (!string.IsNullOrEmpty(val)) engineType = val;
                                    break;
                                case "EXE_DIR":
                                    if (!string.IsNullOrEmpty(val)) exeDir = val;
                                    break;
                                case "GAME_EXE_PATH":
                                    if (!string.IsNullOrEmpty(val)) gameExePath = val;
                                    break;
                                case "GAME_NAME":
                                    if (!string.IsNullOrEmpty(val)) gameName = val;
                                    break;
                                case "DETECTED_APPID":
                                    if (!string.IsNullOrEmpty(val) && val != "0" && val != "480") detectedAppId = val;
                                    break;
                            }
                        }
                    }
                }
            }
            catch { }
        }

        // A redistributable installer (e.g. _CommonRedist\DotNet\4.8\NDP48-...exe) is never
        // the game, even if an older detection stored it as the configured exe (issue #4).
        if (ShortcutHelper.IsInRedistributableDirectory(gameExePath, targetDir))
        {
            gameExePath = null;
            exeDir = targetDir;
        }
        if (ShortcutHelper.IsInRedistributableDirectory(configuredExePath, targetDir))
        {
            configuredExePath = null;
        }

        // Fallback detection if script was unavailable or did not find an executable
        if (string.IsNullOrWhiteSpace(gameExePath) || !File.Exists(gameExePath))
        {
            if (!string.IsNullOrWhiteSpace(configuredExePath) && File.Exists(configuredExePath))
            {
                gameExePath = configuredExePath;
                exeDir = Path.GetDirectoryName(configuredExePath) ?? targetDir;
            }
            else
            {
                try
                {
                    // Same ranking/exclusions as the rest of BlueStar (redist folders,
                    // runtime installers, crash handlers, game-name match, root bonus).
                    var detectedExe = ShortcutHelper
                        .FindGameExecutables(targetDir, Path.GetFileName(targetDir))
                        .FirstOrDefault();

                    if (!string.IsNullOrWhiteSpace(detectedExe))
                    {
                        gameExePath = detectedExe;
                        exeDir = Path.GetDirectoryName(gameExePath) ?? targetDir;
                    }
                }
                catch { }
            }
        }

        return (engineType, exeDir, gameExePath, gameName, detectedAppId);
    }

    /// <summary>
    /// Puts the game's own <paramref name="baseName"/>.dll back from the ReFix backups. *_original.dll is the game's pristine
    /// DLL (ReFix 2.x keeps it in both modes) and wins over *_valve.dll / *_o.dll, which may hold an emulator backend.
    /// </summary>
    private static void RestoreSteamApiBackups(string targetDir, string baseName)
    {
        var restoredDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var suffix in new[] { "_original", "_valve", "_o" })
        {
            foreach (var backup in Directory.GetFiles(targetDir, $"{baseName}{suffix}.dll", SafeEnumOptions))
            {
                var dir = Path.GetDirectoryName(backup);
                if (string.IsNullOrEmpty(dir)) continue;
                try
                {
                    if (restoredDirs.Contains(dir))
                    {
                        File.Delete(backup);
                        continue;
                    }
                    File.Move(backup, Path.Combine(dir, $"{baseName}.dll"), overwrite: true);
                    restoredDirs.Add(dir);
                }
                catch { }
            }
        }
    }

    private static void RestoreOriginalFilesFallback(string targetDir)
    {
        // 1. Restore winmm.dll from winmm_o.dll
        try
        {
            var winmmBackups = Directory.GetFiles(targetDir, "winmm_o.dll", SafeEnumOptions);
            foreach (var w in winmmBackups)
            {
                var dir = Path.GetDirectoryName(w);
                if (!string.IsNullOrEmpty(dir))
                {
                    var dest = Path.Combine(dir, "winmm.dll");
                    try
                    {
                        if (File.Exists(dest)) File.Delete(dest);
                        File.Move(w, dest, overwrite: true);
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 2. Restore original steam_api64.dll and steam_api.dll from backups
        try
        {
            RestoreSteamApiBackups(targetDir, "steam_api64");
            RestoreSteamApiBackups(targetDir, "steam_api");
        }
        catch { }

        // 3. Restore EOSSDK-Win64-Shipping.dll from EOSSDK_original.dll
        try
        {
            var eosBackups = Directory.GetFiles(targetDir, "EOSSDK_original.dll", SafeEnumOptions);
            foreach (var e in eosBackups)
            {
                var dir = Path.GetDirectoryName(e);
                if (!string.IsNullOrEmpty(dir))
                {
                    var dest = Path.Combine(dir, "EOSSDK-Win64-Shipping.dll");
                    try
                    {
                        if (File.Exists(dest)) File.Delete(dest);
                        File.Move(e, dest, overwrite: true);
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 4. Remove RedboneEOS.dll proxy files
        try
        {
            var redboneFiles = Directory.GetFiles(targetDir, "RedboneEOS*.dll", SafeEnumOptions);
            foreach (var r in redboneFiles)
            {
                try { File.Delete(r); } catch { }
            }
        }
        catch { }

        // 5. Restore original Unity Assembly-CSharp.dll.orig and com.rlabrecque.steamworks.net.dll.orig
        try
        {
            var asmOrigs = Directory.GetFiles(targetDir, "Assembly-CSharp.dll.orig", SafeEnumOptions);
            foreach (var a in asmOrigs)
            {
                var dir = Path.GetDirectoryName(a);
                if (!string.IsNullOrEmpty(dir))
                {
                    var dest = Path.Combine(dir, "Assembly-CSharp.dll");
                    try
                    {
                        if (File.Exists(dest)) File.Delete(dest);
                        File.Move(a, dest, overwrite: true);
                    }
                    catch { }
                }
            }

            var swOrigs = Directory.GetFiles(targetDir, "com.rlabrecque.steamworks.net.dll.orig", SafeEnumOptions);
            foreach (var s in swOrigs)
            {
                var dir = Path.GetDirectoryName(s);
                if (!string.IsNullOrEmpty(dir))
                {
                    var dest = Path.Combine(dir, "com.rlabrecque.steamworks.net.dll");
                    try
                    {
                        if (File.Exists(dest)) File.Delete(dest);
                        File.Move(s, dest, overwrite: true);
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 6. Restore original SteamStub protected executables if unpacked (*.steamstub.exe / *.steamstub)
        try
        {
            var stubFiles = Directory.GetFiles(targetDir, "*.steamstub.exe", SafeEnumOptions)
                .Concat(Directory.GetFiles(targetDir, "*.steamstub", SafeEnumOptions));

            foreach (var stub in stubFiles)
            {
                var dir = Path.GetDirectoryName(stub);
                var baseName = Path.GetFileNameWithoutExtension(stub);
                if (baseName.EndsWith(".steamstub", StringComparison.OrdinalIgnoreCase))
                {
                    baseName = baseName[..^10];
                }
                if (!string.IsNullOrEmpty(dir))
                {
                    var exeDest = Path.Combine(dir, $"{baseName}.exe");
                    try
                    {
                        if (File.Exists(exeDest)) File.Delete(exeDest);
                        File.Move(stub, exeDest, overwrite: true);
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 7. Remove ReFix proxies, DLC unlocker files, and artifacts
        // ReFix loader proxies and dropped steam_api/EOS DLLs only when they carry ReFix's marker (never delete the game's own DLLs).
        foreach (var proxyPattern in new[] { "winmm.dll", "winhttp.dll", "steam_api64.dll", "steam_api.dll", "EOSSDK-Win64-Shipping.dll" })
        {
            try
            {
                foreach (var f in Directory.GetFiles(targetDir, proxyPattern, SafeEnumOptions))
                {
                    if (ContainsReFixMarker(f))
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }
            catch { }
        }

        var artifactPatterns = new[]
        {
            "doorstop_config.ini", "Kirigiri.ini", "ReFix.ini", "ReFix.log",
            "ReFixFusionShared.log", "refix_steamlink64.dll", "refix_steamlink.dll", "refix_steamhost64.exe", "refix_steamhost.exe", "refixmod.exe",
            "steam_appid.txt", "local_save.txt", "steam_interfaces.txt",
            "add_steam_shortcut.ps1", "add_steam_shortcut.py", "Install_ReFix_Steam_Shortcut.bat",
            "Configure_LAN_Firewall.bat", "Configurar_Firewall_LAN.bat",
            "cream_api.ini", "smoke.config.zon", "smoke.log.jsonl", "SmokeAPI.config.json", "SmokeAPI.json", "SmokeAPI.log", "SmokeAPI.cache.json"
        };

        foreach (var pattern in artifactPatterns)
        {
            try
            {
                var files = Directory.GetFiles(targetDir, pattern, SafeEnumOptions);
                foreach (var f in files)
                {
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }

        // 7b. Game mods ReFix installed (.refix_installed) and game files they changed (*.refix_orig)
        try
        {
            var installedMarkers = Directory.GetFiles(targetDir, ".refix_installed", SafeEnumOptions);
            foreach (var marker in installedMarkers)
            {
                try
                {
                    var markerDir = Path.GetDirectoryName(marker);
                    if (!string.IsNullOrEmpty(markerDir))
                    {
                        var modFiles = File.ReadAllLines(marker);
                        foreach (var mf in modFiles)
                        {
                            var trimmedMf = mf.Trim();
                            if (!string.IsNullOrEmpty(trimmedMf))
                            {
                                var fullModFile = Path.Combine(markerDir, trimmedMf);
                                try { if (File.Exists(fullModFile)) File.Delete(fullModFile); } catch { }
                            }
                        }
                        File.Delete(marker);
                        if (string.Equals(Path.GetFileName(markerDir), "refix_mods", StringComparison.OrdinalIgnoreCase))
                        {
                            var catalog = Path.Combine(markerDir, "catalog.tsv");
                            try { if (File.Exists(catalog)) File.Delete(catalog); } catch { }
                        }
                        try { Directory.Delete(markerDir, recursive: false); } catch { }
                    }
                }
                catch { }
            }
        }
        catch { }

        try
        {
            var refixOrigs = Directory.GetFiles(targetDir, "*.refix_orig", SafeEnumOptions);
            foreach (var o in refixOrigs)
            {
                var dir = Path.GetDirectoryName(o);
                var origName = Path.GetFileName(o);
                if (!string.IsNullOrEmpty(dir) && origName.EndsWith(".refix_orig", StringComparison.OrdinalIgnoreCase))
                {
                    var restoredName = origName[..^11]; // strip .refix_orig
                    var dest = Path.Combine(dir, restoredName);
                    try
                    {
                        if (File.Exists(dest)) File.Delete(dest);
                        File.Move(o, dest, overwrite: true);
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 8. Remove ReFix directories recursively (steam_settings, saves, BepInEx)
        var directoryNames = new[] { "steam_settings", "saves", "BepInEx" };
        foreach (var dName in directoryNames)
        {
            try
            {
                var dirs = Directory.GetDirectories(targetDir, dName, SafeEnumOptions);
                foreach (var d in dirs)
                {
                    try { Directory.Delete(d, recursive: true); } catch { }
                }
            }
            catch { }
        }

        // 9. Remove ReFix support tools (FusionShared with ReFixFusionShared.exe)
        try
        {
            var fusionDirs = Directory.GetDirectories(targetDir, "FusionShared", SafeEnumOptions);
            foreach (var fDir in fusionDirs)
            {
                if (File.Exists(Path.Combine(fDir, "ReFixFusionShared.exe")))
                {
                    try { Directory.Delete(fDir, recursive: true); } catch { }
                    var parentDir = Path.GetDirectoryName(fDir);
                    if (!string.IsNullOrEmpty(parentDir) && Path.GetFileName(parentDir).Equals("ReFix", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            if (Directory.GetFileSystemEntries(parentDir).Length == 0)
                            {
                                Directory.Delete(parentDir, recursive: false);
                            }
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
    }

    private static bool ContainsReFixMarker(string filePath)
    {
        try
        {
            return File.ReadAllBytes(filePath).AsSpan().IndexOf("ReFix"u8) >= 0;
        }
        catch
        {
            return false;
        }
    }

    private static void AppendReFixLog(string exeDir, string message)
    {
        try
        {
            var logPath = Path.Combine(exeDir, "ReFix.log");
            var entry = $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}] [ReFix AutoDeploy] {message}\r\n";
            File.AppendAllText(logPath, entry);
        }
        catch { }
    }
}


