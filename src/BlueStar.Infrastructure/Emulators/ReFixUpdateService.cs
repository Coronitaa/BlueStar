using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Emulators;

/// <summary>
/// Service responsible for automatic background updates of the ReFix emulator suite from GitHub.
/// </summary>
public sealed class ReFixUpdateService : IReFixUpdateService
{
    private const string GitHubApiUrl = "https://api.github.com/repos/Coronitaa/ReFix/releases/latest";
    private const string DefaultVersion = "1.3";

    private readonly HttpClient _httpClient;
    private readonly IInstanceManager? _instanceManager;
    private readonly INotificationService? _notificationService;
    private readonly IBackgroundTaskService? _backgroundTaskService;
    private readonly IEmulatorLifecycleService? _emulatorLifecycleService;
    private readonly IEmulatorRatingService? _emulatorRatingService;
    private readonly ILogger<ReFixUpdateService> _logger;
    private IReadOnlyList<string>? _cachedRecentVersions;
    private DateTimeOffset _recentVersionsFetchedAt = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _recentVersionsGate = new(1, 1);

    public ReFixUpdateService(
        HttpClient httpClient,
        ILogger<ReFixUpdateService> logger,
        INotificationService? notificationService = null,
        IInstanceManager? instanceManager = null,
        IBackgroundTaskService? backgroundTaskService = null,
        IEmulatorLifecycleService? emulatorLifecycleService = null,
        IEmulatorRatingService? emulatorRatingService = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _notificationService = notificationService;
        _instanceManager = instanceManager;
        _backgroundTaskService = backgroundTaskService;
        _emulatorLifecycleService = emulatorLifecycleService;
        _emulatorRatingService = emulatorRatingService;
    }

    /// <inheritdoc />
    public string GetCurrentInstalledVersion()
    {
        var deployPath = ReFixEmulator.GetReFixDeployPath();
        if (deployPath == null) return DefaultVersion;

        var versionFile = Path.Combine(deployPath, "refix_version.json");
        if (File.Exists(versionFile))
        {
            try
            {
                var json = File.ReadAllText(versionFile);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("version", out var v) && v.GetString() is string ver)
                {
                    return ver.Trim().TrimStart('v', 'V');
                }
            }
            catch { }
        }

        return DefaultVersion;
    }

    /// <inheritdoc />
    public async Task<ReFixVersionInfo?> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            _logger.LogInformation("[ReFix Emulator] Checking for updates from GitHub ({Url})...", GitHubApiUrl);

            GitHubReleaseDto? release = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, GitHubApiUrl);
                request.Headers.UserAgent.ParseAdd("BlueStar-Launcher/1.2.3");
                using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    release = await response.Content.ReadFromJsonAsync<GitHubReleaseDto>(cancellationToken: ct).ConfigureAwait(false);
                }
            }
            catch { }

            // Fallback to full releases list if /latest endpoint returned null or non-success
            if (release == null || string.IsNullOrWhiteSpace(release.TagName))
            {
                try
                {
                    const string fallbackUrl = "https://api.github.com/repos/Coronitaa/ReFix/releases";
                    using var request = new HttpRequestMessage(HttpMethod.Get, fallbackUrl);
                    request.Headers.UserAgent.ParseAdd("BlueStar-Launcher/1.2.3");
                    using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        var releases = await response.Content.ReadFromJsonAsync<List<GitHubReleaseDto>>(cancellationToken: ct).ConfigureAwait(false);
                        release = releases?.FirstOrDefault(r => !r.Draft && !string.IsNullOrWhiteSpace(r.TagName));
                    }
                }
                catch { }
            }

            if (release == null || string.IsNullOrWhiteSpace(release.TagName))
                return null;

            var remoteVersionStr = release.TagName.Trim().TrimStart('v', 'V');
            var localVersionStr = GetCurrentInstalledVersion();

            _logger.LogInformation("[ReFix Emulator] Version Check — Local: v{Local}, Remote: v{Remote}", localVersionStr, remoteVersionStr);

            if (IsNewerVersion(remoteVersionStr, localVersionStr))
            {
                var zipAsset = release.Assets?.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
                var downloadUrl = zipAsset?.BrowserDownloadUrl ?? release.ZipballUrl;

                if (!string.IsNullOrWhiteSpace(downloadUrl))
                {
                    return new ReFixVersionInfo
                    {
                        Version = remoteVersionStr,
                        TagName = release.TagName,
                        ReleaseNotes = release.Body ?? string.Empty,
                        DownloadUrl = downloadUrl,
                        FileSize = zipAsset?.Size ?? 0,
                        PublishedAt = release.PublishedAt ?? DateTimeOffset.UtcNow
                    };
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to check for ReFix updates");
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<bool> DownloadAndApplyUpdateAsync(
        ReFixVersionInfo update,
        IProgress<DownloadProgress>? progress = null,
        bool skipNotification = false,
        string? customTargetDirectory = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        _logger.LogInformation("Downloading ReFix update v{Version} from {Url}...", update.Version, update.DownloadUrl);

        var tempZipPath = Path.Combine(Path.GetTempPath(), "BlueStar_ReFix_Update", $"ReFix_v{update.Version}.zip");
        var tempExtractDir = Path.Combine(Path.GetTempPath(), "BlueStar_ReFix_Update", $"extract_{update.Version}");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(tempZipPath)!);
            if (Directory.Exists(tempExtractDir)) Directory.Delete(tempExtractDir, recursive: true);
            Directory.CreateDirectory(tempExtractDir);

            // 1. Download zip asset
            using var response = await _httpClient.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? update.FileSize;
            await using (var contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = new FileStream(tempZipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;

                while ((bytesRead = await contentStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                    totalRead += bytesRead;

                    if (totalBytes > 0 && progress != null)
                    {
                        var pct = (double)totalRead / totalBytes * 100.0;
                        progress.Report(new DownloadProgress
                        {
                            TotalBytes = totalBytes,
                            DownloadedBytes = totalRead,
                            Percentage = pct,
                            CurrentFile = $"ReFix_v{update.Version}.zip"
                        });
                    }
                }
            }

            _logger.LogInformation("Downloaded ReFix update zip ({Bytes} bytes). Extracting...", new FileInfo(tempZipPath).Length);

            // 2. Extract ZIP
            ZipFile.ExtractToDirectory(tempZipPath, tempExtractDir, overwriteFiles: true);

            // Locate the extracted files root (handle cases where zip contains a subfolder like ReFix_deploy or Coronitaa-ReFix-*)
            var sourceDeployDir = FindDeployRoot(tempExtractDir);

            // 3. Find target directories to update
            var targetDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(customTargetDirectory))
            {
                targetDirs.Add(customTargetDirectory);
            }
            else
            {
                // ALWAYS target the writable user AppData directory first
                var appDataDeployPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "BlueStar", "tools", "ReFix_deploy");
                targetDirs.Add(appDataDeployPath);

                // Never the repo's src/BlueStar.App/tools: running from the source tree must not rewrite tracked files.
                // If running portable (writable AppContext.BaseDirectory not in WindowsApps)
                var defaultToolsPath = Path.Combine(AppContext.BaseDirectory, "tools", "ReFix_deploy");
                if (!defaultToolsPath.Equals(appDataDeployPath, StringComparison.OrdinalIgnoreCase) &&
                    !defaultToolsPath.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase) &&
                    IsDirectoryWritable(defaultToolsPath))
                {
                    targetDirs.Add(defaultToolsPath);
                }
            }

            int successfulTargets = 0;
            foreach (var target in targetDirs)
            {
                if (!IsDirectoryWritable(target))
                {
                    _logger.LogInformation("Skipping non-writable or read-only target directory: {Target}", target);
                    continue;
                }

                try
                {
                    _logger.LogInformation("Applying ReFix v{Version} update to directory: {Target}", update.Version, target);
                    CopyDirectoryRecursive(sourceDeployDir, target);
                    MakeScriptsExecutable(target);
                    ReFixEmulator.SanitizeUninstallerScript(Path.Combine(target, "Uninstall_ReFix.bat"));
                    ReFixEmulator.SanitizeDeployScripts(target);

                    // Write refix_version.json
                    var versionInfoPath = Path.Combine(target, "refix_version.json");
                    var versionData = new
                    {
                        version = update.Version,
                        tag = update.TagName,
                        updatedAt = DateTimeOffset.UtcNow,
                        downloadUrl = update.DownloadUrl
                    };
                    File.WriteAllText(versionInfoPath, JsonSerializer.Serialize(versionData, new JsonSerializerOptions { WriteIndented = true }));
                    successfulTargets++;
                }
                catch (Exception targetEx)
                {
                    _logger.LogWarning(targetEx, "Failed to apply ReFix update to target {Target}", target);
                }
            }

            if (successfulTargets == 0)
            {
                _logger.LogError("Failed to apply ReFix update to any target directory.");
                return false;
            }

            _logger.LogInformation("ReFix update v{Version} successfully applied to {Count} location(s)!", update.Version, successfulTargets);

            // Reset community ratings to 0 for this emulator on version update
            if (_emulatorRatingService != null)
            {
                try
                {
                    await _emulatorRatingService.ResetRatingsForEmulatorAsync("refix", ct).ConfigureAwait(false);
                }
                catch (Exception rex)
                {
                    _logger.LogWarning(rex, "Failed to reset emulator ratings after ReFix update");
                }
            }

            if (!skipNotification)
            {
                _notificationService?.ShowSuccess(
                    "ReFix Updated",
                    $"ReFix emulator was successfully updated to v{update.Version} in the background.",
                    TimeSpan.FromSeconds(8));

                // Check if any instances are outdated and trigger aggregated notification
                await CheckAndNotifyOutdatedInstancesAsync(ct).ConfigureAwait(false);
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to download and apply ReFix update");
            return false;
        }
        finally
        {
            try { if (File.Exists(tempZipPath)) File.Delete(tempZipPath); } catch { }
            try { if (Directory.Exists(tempExtractDir)) Directory.Delete(tempExtractDir, recursive: true); } catch { }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReFixVersionInfo>> GetAvailableReleasesAsync(CancellationToken ct = default)
    {
        try
        {
            const string releasesUrl = "https://api.github.com/repos/Coronitaa/ReFix/releases";
            using var request = new HttpRequestMessage(HttpMethod.Get, releasesUrl);
            request.Headers.UserAgent.ParseAdd("BlueStar-Launcher/1.2.3");
            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            
            if (response.IsSuccessStatusCode)
            {
                var releases = await response.Content.ReadFromJsonAsync<List<GitHubReleaseDto>>(cancellationToken: ct).ConfigureAwait(false);
                if (releases != null)
                {
                    return releases
                        .Where(r => !r.Draft && !string.IsNullOrWhiteSpace(r.TagName) && r.Assets?.Count > 0)
                        .Select(r => new ReFixVersionInfo
                        {
                            Version = r.TagName!.TrimStart('v'),
                            TagName = r.TagName,
                            DownloadUrl = r.Assets!.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))?.BrowserDownloadUrl ?? r.ZipballUrl ?? "",
                            ReleaseNotes = "",
                            PublishedAt = DateTimeOffset.UtcNow
                        })
                        .Where(v => !string.IsNullOrWhiteSpace(v.DownloadUrl))
                        .ToList();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to fetch ReFix releases from GitHub.");
        }
        return Array.Empty<ReFixVersionInfo>();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetRecentVersionsAsync(int count = 5, CancellationToken ct = default)
    {
        if (count <= 0) return Array.Empty<string>();

        if (_cachedRecentVersions != null && (DateTimeOffset.UtcNow - _recentVersionsFetchedAt) < TimeSpan.FromMinutes(15))
        {
            return _cachedRecentVersions.Take(count).ToList();
        }

        await _recentVersionsGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cachedRecentVersions != null && (DateTimeOffset.UtcNow - _recentVersionsFetchedAt) < TimeSpan.FromMinutes(15))
            {
                return _cachedRecentVersions.Take(count).ToList();
            }

            var releases = await GetAvailableReleasesAsync(ct).ConfigureAwait(false);
            var list = releases
                .Select(r => NormalizeVersion(r.Version))
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var local = NormalizeVersion(GetCurrentInstalledVersion());
            if (!string.IsNullOrEmpty(local) && !list.Contains(local, StringComparer.OrdinalIgnoreCase))
            {
                list.Insert(0, local);
            }

            if (list.Count == 0 && !string.IsNullOrEmpty(local))
            {
                list.Add(local);
            }

            _cachedRecentVersions = list;
            _recentVersionsFetchedAt = DateTimeOffset.UtcNow;
            return list.Take(count).ToList();
        }
        finally
        {
            _recentVersionsGate.Release();
        }
    }

    private static string NormalizeVersion(string? raw)
        => string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Trim().TrimStart('v', 'V');

    /// <inheritdoc />
    public async Task CheckAndPerformAutoUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            var update = await CheckForUpdatesAsync(ct).ConfigureAwait(false);
            if (update != null)
            {
                _logger.LogInformation("[ReFix Emulator] New update detected: v{Version}. Starting background download...", update.Version);
                _notificationService?.ShowInfo(
                    "ReFix Update Detected",
                    $"New version v{update.Version} found. Downloading in the background...",
                    TimeSpan.FromSeconds(5));

                await DownloadAndApplyUpdateAsync(update, null, false, null, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error during ReFix auto-update check");
        }
    }

    /// <inheritdoc />
    public async Task CheckAndNotifyOutdatedInstancesAsync(CancellationToken ct = default)
    {
        if (_instanceManager == null) return;

        try
        {
            var instances = await _instanceManager.GetAllAsync(ct).ConfigureAwait(false);
            var outdated = instances.Where(IsInstanceReFixOutdated).ToList();

            if (outdated.Count == 0) return;

            var currentVersion = GetCurrentInstalledVersion();
            var count = outdated.Count;
            var title = count == 1 ? "Emulator Update Available" : "Emulator Updates Available";
            var message = count == 1
                ? $"Instance '{outdated[0].Name}' has ReFix v{outdated[0].InstalledEmulatorVersion ?? "older"}. New version v{currentVersion} is ready to install."
                : $"{count} instances have outdated emulators. Would you like to update all of them to v{currentVersion}?";

            var actionText = count == 1 ? "Update" : "Update All";

            _notificationService?.ShowWarning(
                title,
                message,
                TimeSpan.FromSeconds(20),
                actionText,
                () =>
                {
                    _logger.LogInformation("User clicked '{Action}' for {Count} outdated instance(s)", actionText, count);
                    _ = UpdateAllOutdatedInstancesAsync(outdated, CancellationToken.None);
                });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error scanning instances for outdated ReFix");
        }
    }

    /// <inheritdoc />
    public async Task<int> UpdateAllOutdatedInstancesAsync(IReadOnlyList<GameInstance>? targetInstances = null, CancellationToken ct = default)
    {
        if (_instanceManager == null) return 0;

        var instances = targetInstances?.ToList()
            ?? (await _instanceManager.GetAllAsync(ct).ConfigureAwait(false)).Where(IsInstanceReFixOutdated).ToList();

        if (instances.Count == 0) return 0;

        var total = instances.Count;
        _logger.LogInformation("Starting bulk update for {Count} outdated instance(s)...", total);

        if (_backgroundTaskService != null)
        {
            _backgroundTaskService.QueueTask(
                total == 1 ? $"Updating Emulator: {instances[0].Name}" : $"Bulk Emulator Update ({total} games)",
                total == 1 ? instances[0].Name : null,
                async (progress, taskCt) =>
                {
                    int updatedCount = 0;
                    for (int i = 0; i < instances.Count; i++)
                    {
                        taskCt.ThrowIfCancellationRequested();
                        var inst = instances[i];
                        var pct = (double)i / total * 100.0;
                        progress.Report(new BackgroundTaskProgress(pct, $"Updating {inst.Name} ({i + 1}/{total})...", "Updating"));

                        try
                        {
                            var optionId = inst.EmulatorId ?? "refix_valve";
                            if (_emulatorLifecycleService != null)
                            {
                                var success = await _emulatorLifecycleService.DeployOrUpdateEmulatorWithDlcPreservationAsync(inst, optionId, null, taskCt).ConfigureAwait(false);
                                if (success) updatedCount++;
                            }
                            else
                            {
                                var emu = new ReFixEmulator(LoggerFactory.Create(b => { }).CreateLogger<ReFixEmulator>());
                                var success = await emu.DeployOptionAsync(inst, optionId, null, taskCt).ConfigureAwait(false);
                                if (success)
                                {
                                    var updated = inst with { InstalledEmulatorVersion = GetCurrentInstalledVersion() };
                                    await _instanceManager.UpdateAsync(updated, taskCt).ConfigureAwait(false);
                                    updatedCount++;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Failed to update emulator for instance {Name} during bulk update", inst.Name);
                        }
                    }

                    progress.Report(new BackgroundTaskProgress(100, $"Successfully updated {updatedCount}/{total} instances.", "Complete"));
                    _notificationService?.ShowSuccess(
                        "Emulator Update Complete",
                        $"Successfully updated emulators on {updatedCount}/{total} instances.",
                        TimeSpan.FromSeconds(10));
                });

            return total;
        }

        // Direct sequential fallback
        int updated = 0;
        foreach (var inst in instances)
        {
            try
            {
                var optionId = inst.EmulatorId ?? "refix_valve";
                if (_emulatorLifecycleService != null)
                {
                    if (await _emulatorLifecycleService.DeployOrUpdateEmulatorWithDlcPreservationAsync(inst, optionId, null, ct).ConfigureAwait(false))
                        updated++;
                }
                else
                {
                    var emu = new ReFixEmulator(LoggerFactory.Create(b => { }).CreateLogger<ReFixEmulator>());
                    if (await emu.DeployOptionAsync(inst, optionId, null, ct).ConfigureAwait(false))
                    {
                        var updatedInst = inst with { InstalledEmulatorVersion = GetCurrentInstalledVersion() };
                        await _instanceManager.UpdateAsync(updatedInst, ct).ConfigureAwait(false);
                        updated++;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating {Game}", inst.Name);
            }
        }

        _notificationService?.ShowSuccess(
            "Emulator Update Complete",
            $"Updated emulators on {updated}/{total} instances.",
            TimeSpan.FromSeconds(8));

        return updated;
    }

    /// <inheritdoc />
    public bool IsInstanceReFixOutdated(GameInstance instance)
    {
        if (instance == null || string.IsNullOrWhiteSpace(instance.InstallPath)) return false;

        // If the instance has a game-specific online fix or another non-ReFix emulator, it is NOT ReFix
        if (instance.EmulatorId == "gamefix_online" || instance.InstalledFixLayers?.Any(l => l.IsOnline) == true)
        {
            return false;
        }

        if (instance.EmulatorId != null && !instance.EmulatorId.StartsWith("refix", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (instance.DisableEmulatorUpdates)
        {
            return false;
        }

        // Check if emulator is installed on disk or enabled
        bool isInstalled = ReFixEmulator.IsEmulatorInstalled(instance.InstallPath) || instance.EmulatorEnabled;
        if (!isInstalled) return false;

        var currentVersion = GetCurrentInstalledVersion();
        var installedVersion = instance.InstalledEmulatorVersion;

        if (string.IsNullOrWhiteSpace(installedVersion))
        {
            return false;
        }

        if (installedVersion == "1.0" || installedVersion == "v1.0")
        {
            if (_instanceManager != null)
            {
                var updated = instance with { InstalledEmulatorVersion = currentVersion };
                _ = _instanceManager.UpdateAsync(updated, CancellationToken.None);
            }
            return false;
        }

        return IsNewerVersion(currentVersion, installedVersion);
    }

    /// <summary>
    /// Compares two semver-like version strings using normalized component comparison.
    /// Returns true ONLY if candidate is strictly newer than baseline.
    /// </summary>
    public static bool IsNewerVersion(string? candidate, string? baseline)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        if (string.IsNullOrWhiteSpace(baseline)) return true;

        if (string.Equals(candidate.Trim(), baseline.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;

        var vCand = NormalizeVersion(candidate, baseline);
        var vBase = NormalizeVersion(baseline, candidate);

        return vCand > vBase;
    }

    private static Version NormalizeVersion(string ver, string? referenceVer = null)
    {
        if (string.IsNullOrWhiteSpace(ver)) return new Version(0, 0, 0, 0);

        ver = ver.Trim().TrimStart('v', 'V');
        var parts = ver.Split(new[] { '.', '-', '+', '_' }, StringSplitOptions.RemoveEmptyEntries);

        int major = parts.Length > 0 && int.TryParse(parts[0], out var maj) ? maj : 0;
        int minor = 0;

        if (parts.Length > 1)
        {
            var p1 = parts[1];
            if (int.TryParse(p1, out var min))
            {
                if (p1.Length == 1 && !string.IsNullOrWhiteSpace(referenceVer))
                {
                    var refParts = referenceVer.Trim().TrimStart('v', 'V').Split(new[] { '.', '-', '+', '_' }, StringSplitOptions.RemoveEmptyEntries);
                    if (refParts.Length > 1 && refParts[1].Length == 2 && int.TryParse(refParts[1], out _))
                    {
                        min *= 10;
                    }
                }
                minor = min;
            }
        }

        int build = parts.Length > 2 && int.TryParse(parts[2], out var bld) ? bld : 0;
        int rev = parts.Length > 3 && int.TryParse(parts[3], out var r) ? r : 0;

        return new Version(major, minor, build, rev);
    }

    private static string FindDeployRoot(string extractedFolder)
    {
        // 1. Direct match with bin/steam_api64.dll
        if (File.Exists(Path.Combine(extractedFolder, "bin", "steam_api64.dll")))
            return extractedFolder;

        // 2. Subfolder ReFix_deploy
        var subDeploy = Path.Combine(extractedFolder, "ReFix_deploy");
        if (Directory.Exists(subDeploy) && File.Exists(Path.Combine(subDeploy, "bin", "steam_api64.dll")))
            return subDeploy;

        // 3. Search child directories
        var match = Directory.GetFiles(extractedFolder, "steam_api64.dll", SearchOption.AllDirectories)
            .FirstOrDefault(f => Path.GetFileName(Path.GetDirectoryName(f) ?? "") == "bin");

        if (match != null)
        {
            var binDir = Path.GetDirectoryName(match);
            var parent = Path.GetDirectoryName(binDir);
            if (!string.IsNullOrEmpty(parent)) return parent;
        }

        return extractedFolder;
    }

    private static bool IsDirectoryWritable(string dirPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return false;
            if (dirPath.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) return false;

            Directory.CreateDirectory(dirPath);
            var testFile = Path.Combine(dirPath, $".write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(testFile, "test");
            File.Delete(testFile);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Zip archives drop the exec bit; AutoDeploy.sh and Uninstall_ReFix.sh must stay runnable on their own.</summary>
    internal static void MakeScriptsExecutable(string dir)
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists(dir))
            return;

        foreach (var script in Directory.EnumerateFiles(dir, "*.sh", SearchOption.AllDirectories))
            File.SetUnixFileMode(script, File.GetUnixFileMode(script) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var targetFile = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, targetFile, overwrite: true);
        }

        foreach (var directory in Directory.GetDirectories(sourceDir))
        {
            var targetSubDir = Path.Combine(targetDir, Path.GetFileName(directory));
            CopyDirectoryRecursive(directory, targetSubDir);
        }
    }

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("published_at")]
        public DateTimeOffset? PublishedAt { get; set; }

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }

        [JsonPropertyName("zipball_url")]
        public string? ZipballUrl { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }
    }
}

