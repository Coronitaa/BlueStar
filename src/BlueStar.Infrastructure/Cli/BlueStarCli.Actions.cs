using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;

namespace BlueStar.Infrastructure.Cli;

/// <summary>
/// The rest of BlueStar's surface, exposed the same way as the core commands:
/// downloads, import, emulator/ReFix lifecycle, catalog metadata, mods, workshop,
/// engine detection, DLC, app updates and settings writes. Every handler calls the
/// same service the GUI calls; destructive ones keep the --yes / --dry-run guards.
/// </summary>
public sealed partial class BlueStarCli
{
    private static string? Truncate(string? text, int max = 500)
        => text == null || text.Length <= max ? text : text[..max] + "…";

    private static CliException Unavailable(string what)
        => new("unavailable", $"{what} is not available in this host.", ExitError);

    private static CliException Confirmation(string what)
        => new("confirmation_required",
            $"Refusing to {what} without --yes. Re-run with --yes, or --dry-run to preview.",
            ExitUsage);

    private static uint ParseAppId(string text, string what = "appId")
        => uint.TryParse(text, out var appId) && appId > 0
            ? appId
            : throw new CliException("invalid_argument", $"'{text}' is not a valid {what}.", ExitUsage);

    // ------------------------------------------------------------- instances

    private async Task<CliResult> InstancesImportAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var folder = options.RequirePositional("folder");
        var name = options.Get("name");
        var appId = options.Get("app-id") is { } appIdText ? ParseAppId(appIdText) : 0;
        var exe = options.Get("exe");

        if (!Directory.Exists(folder))
            throw new CliException("folder_not_found", $"Folder '{folder}' does not exist.", ExitNotFound);

        if (options.Has("dry-run"))
        {
            return new CliResult("instances import",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["imported"] = false,
                    ["folder"] = folder, ["name"] = name, ["appId"] = appId, ["executable"] = exe,
                },
                $"Dry run: would import '{folder}' as a new instance.");
        }

        var import = _import ?? throw Unavailable("Game import");
        var instance = await import.ImportFolderAsync(folder, name, appId, exe, ct).ConfigureAwait(false);
        return new CliResult("instances import",
            new Dictionary<string, object?> { ["imported"] = true, ["instance"] = InstanceDetail(instance) },
            $"Imported {instance.Name} ({instance.Id}).");
    }

    private async Task<CliResult> InstancesCreateAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var appIdText = options.Get("app-id")
            ?? throw new CliException("usage", "instances create needs --app-id <id>.", ExitUsage);
        var appId = ParseAppId(appIdText);

        var existing = (await _instances.GetAllAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(i => i.AppId == appId);
        if (existing != null)
        {
            return new CliResult("instances create",
                new Dictionary<string, object?>
                {
                    ["created"] = false, ["alreadyExists"] = true,
                    ["instance"] = InstanceSummary(existing),
                },
                $"Already in library: {existing.Name} ({existing.Id})");
        }

        var name = options.Get("name");
        GameMetadata? metadata = null;
        if (_metadata != null)
        {
            try { metadata = await _metadata.GetMetadataAsync(appId, ct).ConfigureAwait(false); }
            catch { /* name falls back below */ }
        }
        name ??= metadata?.Name ?? $"App {appId}";

        var baseDir = options.Get("install-dir")
            ?? _settings?.DefaultDownloadDirectory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games");
        var safeName = string.Concat(name.Select(c =>
            Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        var installPath = Path.Combine(baseDir, safeName.Length > 0 ? safeName : $"app-{appId}");

        var instance = new GameInstance
        {
            Name = name,
            AppId = appId,
            InstallPath = installPath,
            Metadata = metadata,
            Status = InstanceStatus.NotInstalled,
        };

        if (options.Has("dry-run"))
        {
            return new CliResult("instances create",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["created"] = false,
                    ["instance"] = InstanceSummary(instance),
                },
                $"[dry-run] Would create {name} (app {appId}) at {installPath}");
        }

        await _instances.CreateAsync(instance, ct).ConfigureAwait(false);
        return new CliResult("instances create",
            new Dictionary<string, object?>
            {
                ["created"] = true, ["instance"] = InstanceSummary(instance),
                ["next"] = "Resolve depots in the BlueStar GUI (catalog download flow), then run: downloads start " + instance.Id + " --wait",
            },
            $"Created {name} (app {appId}) at {installPath}. Resolve depots in the BlueStar GUI before running downloads start {instance.Id} --wait.");
    }

    private async Task<CliResult> InstancesUpdateAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);

        var updated = instance with
        {
            Name = options.Get("name") ?? instance.Name,
            LaunchArguments = options.Get("launch-args") ?? instance.LaunchArguments,
            ExecutablePath = options.Get("exe") ?? instance.ExecutablePath,
        };
        if (updated == instance)
            throw new CliException("missing_option",
                "instances update needs --name, --launch-args or --exe.", ExitUsage);

        if (options.Has("dry-run"))
        {
            return new CliResult("instances update",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["updated"] = false, ["instance"] = InstanceDetail(updated),
                },
                $"Dry run: would update {instance.Name}.");
        }

        var saved = await _instances.UpdateAsync(updated, ct).ConfigureAwait(false);
        return new CliResult("instances update",
            new Dictionary<string, object?> { ["updated"] = true, ["instance"] = InstanceDetail(saved) },
            $"Updated {saved.Name}.");
    }

    private async Task<CliResult> InstancesKillAsync(string[] args, CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(Options.Parse(args).RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);
        var killed = await _launcher.KillAsync(instance.Id).ConfigureAwait(false);
        return new CliResult("instances kill",
            new Dictionary<string, object?>
            {
                ["killed"] = killed, ["instance"] = InstanceSummary(instance),
                ["note"] = killed ? null
                    : "No process for this instance is tracked by this BlueStar process; " +
                      "games launched from the GUI or a Steam shortcut are tracked by that process.",
            },
            killed ? $"Stopped {instance.Name}." : $"{instance.Name} is not running under this process.");
    }

    // ------------------------------------------------------------- downloads

    private DownloadQueueManager Downloads => _downloads ?? throw Unavailable("Downloads");

    private static Dictionary<string, object?> JobSummary(DownloadJobItem job) => new()
    {
        ["instanceId"] = job.Instance?.Id.ToString(),
        ["name"] = job.Instance?.Name,
        ["status"] = job.JobStatus.ToString(),
        ["phase"] = job.OperationPhase,
        ["percentage"] = Math.Round(job.Percentage, 1),
        ["downloadedBytes"] = job.DownloadedBytes,
        ["totalBytes"] = job.TotalBytes,
        ["speedBytesPerSec"] = (long)job.SpeedBytesPerSec,
        ["statusMessage"] = job.StatusMessage,
        ["error"] = job.ErrorDetail,
    };

    private CliResult DownloadsList()
    {
        var jobs = Downloads.Queue.Select(JobSummary).ToList();
        return new CliResult("downloads list",
            new Dictionary<string, object?> { ["count"] = jobs.Count, ["jobs"] = jobs },
            jobs.Count == 0 ? "No downloads in the queue."
                : string.Join('\n', Downloads.Queue.Select(j =>
                    $"{j.Instance?.Name}  {j.JobStatus}  {j.Percentage:0.0}%  {j.StatusMessage}")));
    }

    private CliResult DownloadsHistory()
    {
        var entries = Downloads.HistoryLog.Select(e => new Dictionary<string, object?>
        {
            ["gameName"] = e.GameName,
            ["status"] = e.Status.ToString(),
            ["message"] = e.Message,
            ["timestamp"] = e.Timestamp.ToString("o"),
            ["instanceId"] = e.InstanceId?.ToString(),
        }).ToList();
        return new CliResult("downloads history",
            new Dictionary<string, object?> { ["count"] = entries.Count, ["history"] = entries },
            entries.Count == 0 ? "No download history."
                : string.Join('\n', Downloads.HistoryLog.Select(e =>
                    $"{e.FormattedTime}  {e.GameName}  {e.Status}  {e.Message}")));
    }

    private async Task<CliResult> DownloadsStartAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);

        if (options.Has("dry-run"))
        {
            return new CliResult("downloads start",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["started"] = false, ["instance"] = InstanceSummary(instance),
                },
                $"Dry run: would start downloading {instance.Name}.");
        }

        if (options.Get("depots") is { } depotFilter)
        {
            var wanted = depotFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => uint.TryParse(x, out var id) ? id : throw new CliException(
                    "usage", $"'{x}' is not a depot id.", ExitUsage))
                .ToHashSet();
            var selected = instance.Depots.Where(d => wanted.Contains(d.DepotId)).ToList();
            if (selected.Count == 0)
                throw new CliException("no_depots",
                    $"None of the requested depots exist on '{instance.Name}'. Run depots list {instance.Id} first.",
                    ExitError);
            instance = instance with { Depots = selected.AsReadOnly() };
        }

        if (instance.Depots.Count == 0 && string.IsNullOrWhiteSpace(instance.SourceArchivePath))
        {
            throw new CliException("no_depots",
                $"'{instance.Name}' has no depots resolved, so there is nothing to download. " +
                "Resolve depots in the BlueStar GUI (catalog download flow) or import an installed folder with instances import.",
                ExitError,
                new Dictionary<string, object?> { ["instance"] = InstanceSummary(instance) });
        }

        // StartDownloadAsync returns the whole download task, not just the enqueue.
        var downloadTask = Downloads.StartDownloadAsync(instance);

        var waited = false;
        string? finalStatus = null;
        if (options.Has("wait"))
        {
            // The queue lives in this process; --wait keeps it alive until the job settles.
            if (options.Has("progress"))
            {
                while (!downloadTask.IsCompleted && !ct.IsCancellationRequested)
                {
                    var current = Downloads.Queue.FirstOrDefault(j => j.Instance?.Id == instance.Id);
                    if (current != null)
                        Console.Error.WriteLine(
                            $"[{current.OperationPhase}] {current.Percentage:F1}%  {current.OperationLabel}  {current.DownloadedBytes}/{current.TotalBytes} bytes  {current.StatusMessage}");
                    await Task.WhenAny(downloadTask, Task.Delay(1000, ct)).ConfigureAwait(false);
                }
            }
            try { await downloadTask.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { /* the job carries the error detail */ }
            var job = Downloads.Queue
                .FirstOrDefault(j => j.Instance?.Id == instance.Id);
            var historyEntry = job == null
                ? Downloads.HistoryLog.FirstOrDefault(h => h.InstanceId == instance.Id)
                : null;
            finalStatus = job?.JobStatus.ToString() ?? historyEntry?.Status.ToString() ?? "Completed";
            if (job?.JobStatus is DownloadJobStatus.Failed or DownloadJobStatus.Canceled)
            {
                throw new CliException("download_failed",
                    job.ErrorDetail ?? job.StatusMessage ?? $"Download {finalStatus.ToLowerInvariant()} for '{instance.Name}'.",
                    ExitError,
                    new Dictionary<string, object?>
                    {
                        ["instance"] = InstanceSummary(instance),
                        ["job"] = JobSummary(job),
                    });
            }
            if (historyEntry?.Status is DownloadJobStatus.Failed or DownloadJobStatus.Canceled)
            {
                throw new CliException("download_failed",
                    historyEntry.Message ?? $"Download {finalStatus.ToLowerInvariant()} for '{instance.Name}'.",
                    ExitError,
                    new Dictionary<string, object?>
                    {
                        ["instance"] = InstanceSummary(instance),
                        ["status"] = finalStatus,
                    });
            }
            waited = true;
        }
        else
        {
            _ = downloadTask.ContinueWith(
                t => { _ = t.Exception; },
                TaskContinuationOptions.OnlyOnFaulted);
        }

        return new CliResult("downloads start",
            new Dictionary<string, object?>
            {
                ["started"] = true, ["instance"] = InstanceSummary(instance),
                ["waitedForCompletion"] = waited, ["finalStatus"] = finalStatus,
                ["note"] = waited ? null
                    : "Downloads run inside this process; without --wait, exiting may stop the job. " +
                      "Use the GUI queue or --wait for long downloads.",
            },
            waited ? $"Download of {instance.Name} finished: {finalStatus ?? "done"}."
                : $"Started downloading {instance.Name}.");
    }

    private async Task<CliResult> DownloadsControlAsync(string action, string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);

        if (options.Has("dry-run"))
        {
            return new CliResult($"downloads {action}",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["instance"] = InstanceSummary(instance),
                },
                $"Dry run: would {action} the download of {instance.Name}.");
        }

        switch (action)
        {
            case "pause": await Downloads.PauseAsync(instance.Id).ConfigureAwait(false); break;
            case "resume": await Downloads.ResumeAsync(instance.Id).ConfigureAwait(false); break;
            case "retry": await Downloads.RetryAsync(instance.Id).ConfigureAwait(false); break;
            case "cancel": await Downloads.CancelAsync(instance.Id).ConfigureAwait(false); break;
        }

        var job = Downloads.Queue.FirstOrDefault(j => j.Instance?.Id == instance.Id);
        return new CliResult($"downloads {action}",
            new Dictionary<string, object?>
            {
                ["instance"] = InstanceSummary(instance),
                ["job"] = job == null ? null : JobSummary(job),
            },
            $"{action} applied to {instance.Name}{(job == null ? "" : $" ({job.JobStatus})")}.");
    }

    private CliResult DownloadsClearCompleted(string[] args)
    {
        var options = Options.Parse(args);
        var completed = Downloads.Queue.Count(j => j.JobStatus == DownloadJobStatus.Completed);
        if (!options.Has("dry-run"))
            Downloads.ClearCompleted();
        return new CliResult("downloads clear-completed",
            new Dictionary<string, object?>
            {
                ["dryRun"] = options.Has("dry-run"), ["cleared"] = completed,
            },
            $"Cleared {completed} completed download(s).");
    }

    // ---------------------------------------------------- emulator / ReFix

    private async Task<CliResult> EmulatorOptionsAsync(string[] args, CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(Options.Parse(args).RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);
        var optionsService = _emulatorOptions ?? throw Unavailable("Emulator options");
        var options = await optionsService.GetOptionsForInstanceAsync(instance, ct).ConfigureAwait(false);
        var items = options.Select(o => new Dictionary<string, object?>
        {
            ["id"] = o.Id, ["emulatorId"] = o.EmulatorId, ["name"] = o.Name, ["mode"] = o.Mode,
            ["description"] = o.Description, ["isActive"] = o.IsActive,
            ["isRecommended"] = o.IsRecommended, ["scorePercentage"] = Math.Round(o.ScorePercentage, 1),
            ["totalVotes"] = o.TotalVotes,
        }).ToList();
        return new CliResult("emulator options",
            new Dictionary<string, object?> { ["instance"] = InstanceSummary(instance), ["options"] = items },
            string.Join('\n', options.Select(o =>
                $"{o.Id}  {o.Name}{(o.IsActive ? "  (active)" : "")}{(o.IsRecommended ? "  (recommended)" : "")}")));
    }

    private async Task<CliResult> EmulatorDeployAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);
        var optionId = options.Get("option")
            ?? throw new CliException("missing_option",
                "emulator deploy needs --option <id> (see 'emulator options <ref>').", ExitUsage);

        if (options.Has("dry-run"))
        {
            return new CliResult("emulator deploy",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["deployed"] = false,
                    ["instance"] = InstanceSummary(instance), ["option"] = optionId,
                },
                $"Dry run: would deploy '{optionId}' on {instance.Name}.");
        }

        var lifecycle = _emulatorLifecycle ?? throw Unavailable("Emulator lifecycle");
        var ok = await lifecycle.DeployOrUpdateEmulatorWithDlcPreservationAsync(instance, optionId, null, ct)
            .ConfigureAwait(false);
        if (!ok)
            throw new CliException("deploy_failed", $"Could not deploy '{optionId}' on {instance.Name}.", ExitError);
        return new CliResult("emulator deploy",
            new Dictionary<string, object?>
            {
                ["deployed"] = true, ["instance"] = InstanceSummary(instance), ["option"] = optionId,
            },
            $"Deployed '{optionId}' on {instance.Name}.");
    }

    private async Task<CliResult> EmulatorUninstallAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);

        if (options.Has("dry-run"))
        {
            return new CliResult("emulator uninstall",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["uninstalled"] = false, ["instance"] = InstanceSummary(instance),
                },
                $"Dry run: would uninstall the emulator from {instance.Name}.");
        }
        if (!options.Has("yes"))
            throw Confirmation($"uninstall the emulator from '{instance.Name}'");

        var lifecycle = _emulatorLifecycle ?? throw Unavailable("Emulator lifecycle");
        var ok = await lifecycle.UninstallEmulatorWithDlcPreservationAsync(instance, null, ct)
            .ConfigureAwait(false);
        if (!ok)
            throw new CliException("uninstall_failed", $"Could not uninstall the emulator from {instance.Name}.", ExitError);
        return new CliResult("emulator uninstall",
            new Dictionary<string, object?> { ["uninstalled"] = true, ["instance"] = InstanceSummary(instance) },
            $"Uninstalled the emulator from {instance.Name}.");
    }

    private async Task<CliResult> ReFixCheckUpdateAsync(CancellationToken ct)
    {
        var updates = _refixUpdates ?? throw Unavailable("ReFix updates");
        var current = updates.GetCurrentInstalledVersion();
        var update = await updates.CheckForUpdatesAsync(ct).ConfigureAwait(false);
        return new CliResult("refix check-update",
            new Dictionary<string, object?>
            {
                ["currentVersion"] = current,
                ["updateAvailable"] = update != null,
                ["latest"] = update == null ? null : ReleaseSummary(update),
            },
            update == null ? $"ReFix {current} is up to date."
                : $"ReFix update available: {current} -> {update.Version}.");
    }

    private async Task<CliResult> ReFixReleasesAsync(CancellationToken ct)
    {
        var updates = _refixUpdates ?? throw Unavailable("ReFix updates");
        var releases = await updates.GetAvailableReleasesAsync(ct).ConfigureAwait(false);
        return new CliResult("refix releases",
            new Dictionary<string, object?>
            {
                ["currentVersion"] = updates.GetCurrentInstalledVersion(),
                ["releases"] = releases.Select(ReleaseSummary).ToList(),
            },
            string.Join('\n', releases.Select(r => $"{r.Version}  {r.PublishedAt:yyyy-MM-dd}  {r.FileSize} bytes")));
    }

    private static Dictionary<string, object?> ReleaseSummary(ReFixVersionInfo r) => new()
    {
        ["version"] = r.Version, ["tagName"] = r.TagName,
        ["publishedAt"] = r.PublishedAt.ToString("o"), ["fileSize"] = r.FileSize,
        ["releaseNotes"] = Truncate(r.ReleaseNotes),
    };

    private async Task<CliResult> ReFixUpdateOutdatedAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var updates = _refixUpdates ?? throw Unavailable("ReFix updates");
        var all = await _instances.GetAllAsync(ct).ConfigureAwait(false);
        var outdated = all.Where(updates.IsInstanceReFixOutdated).ToList();

        if (options.Has("dry-run") || !options.Has("yes"))
        {
            if (!options.Has("dry-run") && outdated.Count > 0)
                throw Confirmation($"update ReFix on {outdated.Count} outdated instance(s)");
            return new CliResult("refix update-outdated",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["updated"] = 0,
                    ["outdated"] = outdated.Select(InstanceSummary).ToList(),
                },
                outdated.Count == 0 ? "No instances have an outdated ReFix."
                    : $"Dry run: would update ReFix on {outdated.Count} instance(s).");
        }

        var updated = await updates.UpdateAllOutdatedInstancesAsync(outdated, ct).ConfigureAwait(false);
        return new CliResult("refix update-outdated",
            new Dictionary<string, object?>
            {
                ["updated"] = updated, ["outdated"] = outdated.Select(InstanceSummary).ToList(),
            },
            $"Updated ReFix on {updated} instance(s).");
    }

    private async Task<CliResult> UpdatesCheckAsync(CancellationToken ct)
    {
        var updates = _appUpdates ?? throw Unavailable("App updates");
        var update = await updates.CheckForUpdatesAsync(ct).ConfigureAwait(false);
        return new CliResult("updates check",
            new Dictionary<string, object?>
            {
                ["updateAvailable"] = update != null,
                ["isPackaged"] = updates.IsPackaged,
                ["latest"] = update == null ? null : new Dictionary<string, object?>
                {
                    ["version"] = update.Version,
                    ["publishedAt"] = update.PublishedAt.ToString("o"),
                    ["fileSize"] = update.FileSize,
                    ["releaseNotes"] = Truncate(update.ReleaseNotes),
                },
            },
            update == null ? "BlueStar is up to date." : $"BlueStar update available: {update.Version}.");
    }

    // --------------------------------------------------------------- catalog

    private async Task<CliResult> CatalogMetadataAsync(string[] args, CancellationToken ct)
    {
        var appId = ParseAppId(Options.Parse(args).RequirePositional("appId"));
        var metadata = _metadata ?? throw Unavailable("Metadata");
        var game = await metadata.GetMetadataAsync(appId, ct).ConfigureAwait(false)
            ?? throw new CliException("not_found", $"No metadata for app {appId}.", ExitNotFound);
        return new CliResult("catalog metadata",
            new Dictionary<string, object?>
            {
                ["appId"] = game.AppId, ["name"] = game.Name, ["developer"] = game.Developer,
                ["publisher"] = game.Publisher, ["description"] = game.Description,
                ["releaseDate"] = game.ReleaseDate, ["genres"] = game.Genres,
                ["categories"] = game.Categories, ["platforms"] = game.Platforms,
                ["metacriticScore"] = game.MetacriticScore, ["website"] = game.Website,
                ["headerImageUrl"] = game.HeaderImageUrl,
            },
            $"{game.Name} ({game.AppId}) — {game.Developer}, {game.ReleaseDate}\n{game.Description}");
    }

    private async Task<CliResult> CatalogDlcAsync(string[] args, CancellationToken ct)
    {
        var appId = ParseAppId(Options.Parse(args).RequirePositional("appId"));
        var metadata = _metadata ?? throw Unavailable("Metadata");
        var dlcs = await metadata.GetDlcListAsync(appId, ct).ConfigureAwait(false);
        return new CliResult("catalog dlc",
            new Dictionary<string, object?> { ["appId"] = appId, ["dlc"] = dlcs.Select(DlcSummary).ToList() },
            dlcs.Count == 0 ? $"No DLC listed for app {appId}."
                : string.Join('\n', dlcs.Select(d => $"{d.AppId}  {d.Name}")));
    }

    private static Dictionary<string, object?> DlcSummary(DlcInfo d) => new()
    {
        ["appId"] = d.AppId, ["name"] = d.Name, ["isInstalled"] = d.IsInstalled,
        ["category"] = d.Category, ["platform"] = d.Platform,
    };

    private async Task<CliResult> CatalogEventsAsync(CancellationToken ct)
    {
        var catalog = _catalog ?? throw Unavailable("Catalog search");
        var events = await catalog.GetStoreEventsAsync(ct).ConfigureAwait(false);
        var items = events.Select(e => new Dictionary<string, object?>
        {
            ["id"] = e.Id, ["title"] = e.Title, ["subtitle"] = e.Subtitle, ["url"] = e.Url,
        }).ToList();
        return new CliResult("catalog events",
            new Dictionary<string, object?> { ["count"] = items.Count, ["events"] = items },
            items.Count == 0 ? "No store events running."
                : string.Join('\n', events.Select(e => $"{e.Title} — {e.Subtitle}")));
    }

    private async Task<CliResult> CatalogTagsAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var tags = _tagCatalog ?? throw Unavailable("Tag catalog");
        var group = options.Get("group");
        var list = group == null
            ? (await tags.GetCatalogAsync(ct).ConfigureAwait(false)).Values.ToList()
            : (await tags.GetGroupAsync(group, ct).ConfigureAwait(false)).ToList();
        var items = list.OrderBy(t => t.Name).Select(t => new Dictionary<string, object?>
        {
            ["tagId"] = t.TagId, ["name"] = t.Name, ["productCount"] = t.ProductCount,
        }).ToList();
        return new CliResult("catalog tags",
            new Dictionary<string, object?> { ["group"] = group, ["count"] = items.Count, ["tags"] = items },
            string.Join('\n', list.OrderBy(t => t.Name).Select(t => $"{t.TagId}  {t.Name}")));
    }

    // ------------------------------------------------------------------ mods

    /// <summary>Mods are a BLU membership feature (the GUI locks the Mods tab the same way).</summary>
    private void RequireBlu(string feature)
    {
        var info = _blu?.GetCurrent();
        if (info?.IsActive != true)
        {
            throw new CliException("blu_required",
                $"{feature} requires an active BLU membership (current state: {info?.State.ToString() ?? "unknown"}). " +
                "Activate BLU in BlueStar, then retry.",
                ExitError,
                new Dictionary<string, object?> { ["blu"] = BluSummary() });
        }
    }

    private Dictionary<string, object?> BluSummary()
    {
        var info = _blu?.GetCurrent();
        return new Dictionary<string, object?>
        {
            ["state"] = info?.State.ToString() ?? "unknown",
            ["isActive"] = info?.IsActive ?? false,
            ["memberUntil"] = info?.MemberUntil?.ToString("o"),
        };
    }

    private CliResult BluStatus()
    {
        var summary = BluSummary();
        return new CliResult("blu status", summary,
            $"BLU membership: {summary["state"]}" +
            (summary["memberUntil"] is string until ? $" (until {until})" : ""));
    }

    private async Task<(GameInstance Instance, IModManager Manager)> ResolveModManagerAsync(
        Options options, CancellationToken ct)
    {
        RequireBlu("Mods");
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);
        var registry = _modManagers ?? throw Unavailable("Mod managers");
        var manager = registry.GetManagerForInstance(instance)
            ?? throw new CliException("unsupported", $"No mod manager supports '{instance.Name}'.", ExitError);
        return (instance, manager);
    }

    private async Task<CliResult> ModsListAsync(string[] args, CancellationToken ct)
    {
        var (instance, manager) = await ResolveModManagerAsync(Options.Parse(args), ct).ConfigureAwait(false);
        var mods = await manager.GetInstalledModsAsync(instance, ct).ConfigureAwait(false);
        var items = mods.Select(m => new Dictionary<string, object?>
        {
            ["id"] = m.Id, ["name"] = m.Name, ["version"] = m.Version, ["author"] = m.Author,
            ["isEnabled"] = m.IsEnabled, ["filePath"] = m.FilePath, ["sizeBytes"] = m.SizeBytes,
        }).ToList();
        return new CliResult("mods list",
            new Dictionary<string, object?>
            {
                ["instance"] = InstanceSummary(instance),
                ["manager"] = new Dictionary<string, object?>
                {
                    ["id"] = manager.Id, ["displayName"] = manager.DisplayName,
                    ["modsDirectory"] = manager.GetModsDirectory(instance),
                },
                ["count"] = items.Count, ["mods"] = items,
            },
            mods.Count == 0 ? $"No mods installed for {instance.Name}."
                : string.Join('\n', mods.Select(m => $"{m.Id}  {m.Name}{(m.IsEnabled ? "" : "  (disabled)")}")));
    }

    private async Task<CliResult> ModsInstallAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        if (options.Positional.Count < 2)
            throw new CliException("missing_argument", "mods install needs <ref> and a mod file.", ExitUsage);
        var file = options.Positional[^1];
        var refOptions = Options.Parse(options.Positional.Take(options.Positional.Count - 1).ToArray());
        var (instance, manager) = await ResolveModManagerAsync(refOptions, ct).ConfigureAwait(false);

        if (!File.Exists(file) && !Directory.Exists(file))
            throw new CliException("file_not_found", $"Mod file '{file}' does not exist.", ExitNotFound);

        if (options.Has("dry-run"))
        {
            return new CliResult("mods install",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["installed"] = false,
                    ["instance"] = InstanceSummary(instance), ["file"] = file, ["manager"] = manager.Id,
                },
                $"Dry run: would install '{file}' on {instance.Name} via {manager.DisplayName}.");
        }

        var ok = await manager.InstallModAsync(instance, file, ct).ConfigureAwait(false);
        if (!ok)
            throw new CliException("install_failed", $"Could not install '{file}' on {instance.Name}.", ExitError);
        return new CliResult("mods install",
            new Dictionary<string, object?>
            {
                ["installed"] = true, ["instance"] = InstanceSummary(instance), ["file"] = file,
            },
            $"Installed '{Path.GetFileName(file)}' on {instance.Name}.");
    }

    private async Task<CliResult> ModsUninstallAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        if (options.Positional.Count < 2)
            throw new CliException("missing_argument", "mods uninstall needs <ref> and a mod id.", ExitUsage);
        var modId = options.Positional[^1];
        var refOptions = Options.Parse(options.Positional.Take(options.Positional.Count - 1).ToArray());
        var (instance, manager) = await ResolveModManagerAsync(refOptions, ct).ConfigureAwait(false);

        if (options.Has("dry-run"))
        {
            return new CliResult("mods uninstall",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["uninstalled"] = false,
                    ["instance"] = InstanceSummary(instance), ["modId"] = modId,
                },
                $"Dry run: would uninstall mod '{modId}' from {instance.Name}.");
        }
        if (!options.Has("yes"))
            throw Confirmation($"uninstall mod '{modId}' from '{instance.Name}'");

        var ok = await manager.UninstallModAsync(instance, modId, ct).ConfigureAwait(false);
        if (!ok)
            throw new CliException("uninstall_failed", $"Could not uninstall mod '{modId}'.", ExitError);
        return new CliResult("mods uninstall",
            new Dictionary<string, object?>
            {
                ["uninstalled"] = true, ["instance"] = InstanceSummary(instance), ["modId"] = modId,
            },
            $"Uninstalled mod '{modId}' from {instance.Name}.");
    }

    private async Task<CliResult> ModsToggleAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        if (options.Positional.Count < 2)
            throw new CliException("missing_argument", "mods toggle needs <ref> and a mod id.", ExitUsage);
        if (options.Has("on") == options.Has("off"))
            throw new CliException("missing_option", "mods toggle needs exactly one of --on / --off.", ExitUsage);
        var modId = options.Positional[^1];
        var refOptions = Options.Parse(options.Positional.Take(options.Positional.Count - 1).ToArray());
        var (instance, manager) = await ResolveModManagerAsync(refOptions, ct).ConfigureAwait(false);

        var enabled = options.Has("on");
        var ok = await manager.ToggleModAsync(instance, modId, enabled, ct).ConfigureAwait(false);
        if (!ok)
            throw new CliException("toggle_failed", $"Could not toggle mod '{modId}'.", ExitError);
        return new CliResult("mods toggle",
            new Dictionary<string, object?>
            {
                ["instance"] = InstanceSummary(instance), ["modId"] = modId, ["isEnabled"] = enabled,
            },
            $"Mod '{modId}' is now {(enabled ? "enabled" : "disabled")} on {instance.Name}.");
    }

    // ---------------------------------------------- workshop / engine / dlc

    private async Task<CliResult> WorkshopInfoAsync(string[] args, CancellationToken ct)
    {
        var text = Options.Parse(args).RequirePositional("publishedFileId");
        if (!ulong.TryParse(text, out var id))
            throw new CliException("invalid_argument", $"'{text}' is not a published file id.", ExitUsage);
        var workshop = _workshop ?? throw Unavailable("Workshop");
        var item = await workshop.GetItemDetailsAsync(id, ct).ConfigureAwait(false)
            ?? throw new CliException("not_found", $"No workshop item {id}.", ExitNotFound);
        return new CliResult("workshop info",
            new Dictionary<string, object?>
            {
                ["publishedFileId"] = item.PublishedFileId.ToString(), ["appId"] = item.AppId,
                ["title"] = item.Title, ["description"] = item.Description,
                ["author"] = item.Author, ["fileSizeBytes"] = item.FileSizeBytes,
                ["updatedAt"] = item.UpdatedAt?.ToString("o"), ["previewUrl"] = item.PreviewUrl,
            },
            $"{item.Title} ({item.PublishedFileId}) for app {item.AppId}");
    }

    private async Task<CliResult> WorkshopSupportAsync(string[] args, CancellationToken ct)
    {
        var appId = ParseAppId(Options.Parse(args).RequirePositional("appId"));
        var workshop = _workshop ?? throw Unavailable("Workshop");
        var supported = await workshop.HasWorkshopSupportAsync(appId, ct).ConfigureAwait(false);
        return new CliResult("workshop support",
            new Dictionary<string, object?> { ["appId"] = appId, ["workshopSupported"] = supported },
            $"App {appId} {(supported ? "has" : "does not have")} Workshop support.");
    }

    private async Task<CliResult> EngineDetectAsync(string[] args, CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(Options.Parse(args).RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);
        var engines = _engines ?? throw Unavailable("Engine detection");
        var engine = await engines.DetectEngineAsync(instance.InstallPath, ct).ConfigureAwait(false);
        return new CliResult("engine detect",
            new Dictionary<string, object?>
            {
                ["instance"] = InstanceSummary(instance),
                ["engine"] = new Dictionary<string, object?>
                {
                    ["id"] = engine.Id, ["name"] = engine.Name, ["type"] = engine.Type.ToString(),
                    ["version"] = engine.Version, ["architecture"] = engine.Architecture.ToString(),
                    ["recommendedLoader"] = engine.RecommendedLoader.ToString(),
                },
                ["primaryExecutable"] = engines.FindPrimaryExecutable(instance.InstallPath, instance.Name),
            },
            $"{instance.Name}: {engine.Name} ({engine.Type}){engine.Version ?? ""}");
    }

    private async Task<CliResult> DlcListAsync(string[] args, CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(Options.Parse(args).RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);
        return new CliResult("dlc list",
            new Dictionary<string, object?>
            {
                ["instance"] = InstanceSummary(instance),
                ["dlc"] = instance.Dlcs.Select(DlcSummary).ToList(),
                ["dlcUnlockerInstalled"] = instance.DlcUnlockerInstalled,
                ["dlcUnlockerMethod"] = instance.DlcUnlockerMethod,
            },
            instance.Dlcs.Count == 0 ? $"No DLC recorded for {instance.Name}."
                : string.Join('\n', instance.Dlcs.Select(d =>
                    $"{d.AppId}  {d.Name}{(d.IsInstalled ? "  (installed)" : "")}")));
    }

    private async Task<CliResult> PrerequisitesCheckAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        GameInstance? instance = options.Positional.Count > 0
            ? await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct).ConfigureAwait(false)
            : null;

        if (OperatingSystem.IsLinux())
        {
            var results = BlueStar.Infrastructure.Platform.LinuxRequirements.Check();
            var items = results.Select(r => new Dictionary<string, object?>
            {
                ["name"] = r.Name, ["ok"] = r.Ok, ["detail"] = r.Detail, ["required"] = r.Required,
            }).ToList();
            return new CliResult("prerequisites check",
                new Dictionary<string, object?>
                {
                    ["platform"] = "linux",
                    ["instance"] = instance == null ? null : InstanceSummary(instance),
                    ["allRequiredOk"] = results.Where(r => r.Required).All(r => r.Ok),
                    ["requirements"] = items,
                },
                string.Join('\n', results.Select(r =>
                    $"{(r.Ok ? "OK " : "MISS")}  {r.Name} — {r.Detail}")));
        }

        var prerequisites = _prerequisites ?? throw Unavailable("Prerequisites");
        var detected = instance == null
            ? await prerequisites.DetectSystemPrerequisitesAsync(ct).ConfigureAwait(false)
            : await prerequisites.DetectPrerequisitesAsync(instance, ct).ConfigureAwait(false);
        var winItems = detected.Select(item => new Dictionary<string, object?>
        {
            ["name"] = item.Name,
            ["installed"] = prerequisites.IsSystemInstalled(item),
        }).ToList();
        return new CliResult("prerequisites check",
            new Dictionary<string, object?>
            {
                ["platform"] = "windows",
                ["instance"] = instance == null ? null : InstanceSummary(instance),
                ["requirements"] = winItems,
            },
            string.Join('\n', detected.Select(item =>
                $"{(prerequisites.IsSystemInstalled(item) ? "OK " : "MISS")}  {item.Name}")));
    }


    // ------------------------------------------------------------ blu / dlc

    private async Task<CliResult> BluActivateAsync(CancellationToken ct)
    {
        var activation = _bluActivation ?? throw Unavailable("BLU activation");
        var code = Environment.GetEnvironmentVariable("BLUESTAR_BLU_CODE");
        if (string.IsNullOrWhiteSpace(code) && Console.IsInputRedirected)
            code = (await Console.In.ReadToEndAsync(ct).ConfigureAwait(false)).Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new CliException("usage",
                "Pipe the BLU code via stdin or set BLUESTAR_BLU_CODE. Codes are never accepted as arguments (they would leak into shell history).",
                ExitUsage);
        }

        var result = await activation.ActivateAsync(code.Trim(), ct).ConfigureAwait(false);
        if (result != BluActivationResult.Success)
        {
            throw new CliException("blu_activation_failed",
                $"BLU activation failed: {result}. Nothing was changed.",
                ExitError,
                new Dictionary<string, object?> { ["result"] = result.ToString(), ["blu"] = BluSummary() });
        }
        return new CliResult("blu activate",
            new Dictionary<string, object?> { ["result"] = result.ToString(), ["blu"] = BluSummary() },
            "BLU membership activated.");
    }

    private async Task<CliResult> BluVerifyAsync(CancellationToken ct)
    {
        var activation = _bluActivation ?? throw Unavailable("BLU activation");
        var result = await activation.VerifyWithServerAsync(ct).ConfigureAwait(false);
        return new CliResult("blu verify",
            new Dictionary<string, object?>
            {
                ["serverResult"] = result?.ToString(),
                ["blu"] = BluSummary(),
            },
            result == null
                ? "No usable local BLU licence to verify."
                : $"BLU licence verified with the server: {result}.");
    }

    private const string DlcDisclaimer =
        "Import DLCs only imports DLCs you own. BlueStar's developers are not responsible for misuse of this tool.";

    private DlcInfo DlcContext(GameInstance instance)
        => instance.Dlcs.FirstOrDefault()
           ?? new DlcInfo { AppId = instance.AppId, Name = instance.Name, Category = "DLC" };

    private async Task<CliResult> DlcStatusAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct).ConfigureAwait(false);
        var installer = _dlcInstaller ?? throw Unavailable("Import DLCs");
        var installed = await installer.IsDlcInstalledAsync(instance, DlcContext(instance), ct).ConfigureAwait(false);
        return new CliResult("dlc status",
            new Dictionary<string, object?>
            {
                ["instance"] = InstanceSummary(instance),
                ["importDlcsInstalled"] = installed,
                ["dlcs"] = instance.Dlcs.Select(DlcSummary).ToList(),
                ["disclaimer"] = DlcDisclaimer,
            },
            $"{instance.Name}: Import DLCs {(installed ? "installed" : "not installed")} ({instance.Dlcs.Count} DLCs recorded).");
    }

    private async Task<CliResult> DlcInstallAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct).ConfigureAwait(false);
        var installer = _dlcInstaller ?? throw Unavailable("Import DLCs");
        if (!options.Has("yes") && !options.Has("dry-run"))
        {
            throw new CliException("confirmation_required",
                $"Refusing to install Import DLCs for '{instance.Name}' without --yes. {DlcDisclaimer}",
                ExitUsage);
        }
        if (options.Has("dry-run"))
        {
            return new CliResult("dlc install",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["installed"] = false,
                    ["instance"] = InstanceSummary(instance), ["disclaimer"] = DlcDisclaimer,
                },
                $"[dry-run] Would install Import DLCs for {instance.Name}. {DlcDisclaimer}");
        }
        var steps = new List<string>();
        var ok = await installer.InstallDlcAsync(instance, DlcContext(instance), ct,
            new Progress<string>(steps.Add)).ConfigureAwait(false);
        if (!ok)
            throw new CliException("dlc_install_failed",
                $"Import DLCs installation failed for '{instance.Name}'.", ExitError,
                new Dictionary<string, object?> { ["steps"] = steps });
        return new CliResult("dlc install",
            new Dictionary<string, object?>
            {
                ["installed"] = true, ["instance"] = InstanceSummary(instance),
                ["steps"] = steps, ["disclaimer"] = DlcDisclaimer,
            },
            $"Import DLCs installed for {instance.Name}. {DlcDisclaimer}");
    }

    private async Task<CliResult> DlcUninstallAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct).ConfigureAwait(false);
        var installer = _dlcInstaller ?? throw Unavailable("Import DLCs");
        if (!options.Has("yes") && !options.Has("dry-run"))
            throw Confirmation($"uninstall Import DLCs from '{instance.Name}'");
        if (options.Has("dry-run"))
        {
            return new CliResult("dlc uninstall",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["uninstalled"] = false, ["instance"] = InstanceSummary(instance),
                },
                $"[dry-run] Would uninstall Import DLCs from {instance.Name} and restore the original Steam API DLL.");
        }
        var steps = new List<string>();
        var ok = await installer.UninstallDlcAsync(instance, DlcContext(instance), ct,
            new Progress<string>(steps.Add)).ConfigureAwait(false);
        if (!ok)
            throw new CliException("dlc_uninstall_failed",
                $"Import DLCs uninstall failed for '{instance.Name}'.", ExitError,
                new Dictionary<string, object?> { ["steps"] = steps });
        return new CliResult("dlc uninstall",
            new Dictionary<string, object?>
            {
                ["uninstalled"] = true, ["instance"] = InstanceSummary(instance), ["steps"] = steps,
            },
            $"Import DLCs uninstalled from {instance.Name}; original Steam API DLL restored.");
    }

    private async Task<CliResult> DepotsListAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct).ConfigureAwait(false);
        var depots = instance.Depots.Select(d => new Dictionary<string, object?>
        {
            ["depotId"] = d.DepotId,
            ["manifestId"] = d.ManifestId.ToString(),
            ["name"] = d.Name,
            ["category"] = d.Category,
            ["platform"] = d.Platform,
            ["architecture"] = d.Architecture,
            ["sizeBytes"] = d.SizeBytes,
            ["downloadSizeBytes"] = d.DownloadSizeBytes,
            ["isSharedDepot"] = d.IsSharedDepot,
            ["isRecommended"] = d.IsRecommended,
            ["isDownloaded"] = d.IsDownloaded,
            // The GUI preselects recommended depots; mirror that as the default selection.
            ["preselected"] = d.IsRecommended,
        }).ToList();
        return new CliResult("depots list",
            new Dictionary<string, object?>
            {
                ["instance"] = InstanceSummary(instance),
                ["count"] = depots.Count,
                ["depots"] = depots,
                ["hint"] = depots.Count == 0
                    ? "No depots resolved yet; resolve them in the GUI catalog download flow."
                    : $"Download the preselected depots with downloads start {instance.Id} --wait, or choose with --depots <id,id>.",
            },
            depots.Count == 0
                ? $"{instance.Name}: no depots resolved yet."
                : string.Join('\n', instance.Depots.Select(d =>
                    $"{(d.IsRecommended ? "[x]" : "[ ]")} {d.DepotId}  {d.Name ?? d.Category}  {d.Platform}  {d.SizeBytes} bytes")));
    }

    private async Task<CliResult> ModsCommunitiesAsync(string[] args, CancellationToken ct)
    {
        RequireBlu("Mods");
        var options = Options.Parse(args);
        var thunderstore = _thunderstore ?? throw Unavailable("Thunderstore");
        var communities = await thunderstore.GetCommunitiesAsync(ct).ConfigureAwait(false);
        var search = options.Get("search");
        if (!string.IsNullOrWhiteSpace(search))
            communities = communities.Where(c =>
                c.Identifier.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        var limit = ParseLimit(options, 25);
        var items = communities.Take(limit).Select(c => new Dictionary<string, object?>
        {
            ["identifier"] = c.Identifier, ["name"] = c.Name,
            ["packages"] = c.Packages, ["downloadCount"] = c.DownloadCount,
        }).ToList();
        return new CliResult("mods communities",
            new Dictionary<string, object?> { ["count"] = communities.Count, ["communities"] = items },
            string.Join('\n', items.Select(c => $"{c["identifier"]}  {c["name"]}  ({c["packages"]} packages)")));
    }

    private async Task<CliResult> ModsSearchAsync(string[] args, CancellationToken ct)
    {
        RequireBlu("Mods");
        var options = Options.Parse(args);
        var thunderstore = _thunderstore ?? throw Unavailable("Thunderstore");
        if (options.Positional.Count == 0)
            throw new CliException("usage", "mods search needs an instance ref or a Thunderstore community id.", ExitUsage);

        string community;
        GameInstance? instance = null;
        try
        {
            instance = await ResolveInstanceAsync(options.Positional[0], ct).ConfigureAwait(false);
            community = await thunderstore.ResolveCommunityAsync(instance, ct).ConfigureAwait(false)
                ?? throw new CliException("not_found",
                    $"'{instance.Name}' has no Thunderstore community.", ExitNotFound);
        }
        catch (CliException ex) when (ex.Code == "instance_not_found")
        {
            community = options.Positional[0];
        }

        var query = options.Positional.Count > 1
            ? string.Join(' ', options.Positional.Skip(1)) : null;
        var packages = await thunderstore.SearchPackagesAsync(community, query, ct: ct).ConfigureAwait(false);
        var limit = ParseLimit(options, 25);
        var items = packages.Take(limit).Select(pkg => new Dictionary<string, object?>
        {
            ["fullName"] = pkg.FullName,
            ["name"] = pkg.Name,
            ["owner"] = pkg.Owner,
            ["version"] = pkg.LatestVersion?.VersionNumber,
            ["description"] = Truncate(pkg.Description, 200),
            ["totalDownloads"] = pkg.TotalDownloads,
            ["ratingScore"] = pkg.RatingScore,
            ["categories"] = pkg.Categories,
            ["dependencies"] = pkg.LatestVersion?.Dependencies ?? [],
            ["packageUrl"] = pkg.PackageUrl,
        }).ToList();
        return new CliResult("mods search",
            new Dictionary<string, object?>
            {
                ["community"] = community,
                ["instance"] = instance == null ? null : InstanceSummary(instance),
                ["query"] = query,
                ["count"] = packages.Count,
                ["packages"] = items,
            },
            items.Count == 0
                ? $"No mods found in {community}."
                : string.Join('\n', items.Select(x => $"{x["fullName"]}  v{x["version"]}  ({x["totalDownloads"]} downloads)")));
    }

    private static int ParseLimit(Options options, int fallback)
        => int.TryParse(options.Get("limit"), out var limit) && limit > 0 ? limit : fallback;

    // -------------------------------------------------------------- settings

    private async Task<CliResult> SettingsSetAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        if (options.Positional.Count < 2)
            throw new CliException("missing_argument", "settings set needs <key> and <value>.", ExitUsage);
        var key = options.Positional[0].ToLowerInvariant();
        var value = string.Join(' ', options.Positional.Skip(1));
        var settings = _settings ?? throw Unavailable("Settings");

        bool ParseBool() => value.ToLowerInvariant() switch
        {
            "true" or "on" or "yes" or "1" => true,
            "false" or "off" or "no" or "0" => false,
            _ => throw new CliException("invalid_argument",
                $"'{value}' is not a boolean (true/false).", ExitUsage),
        };

        // Whitelist only: secrets (API keys) are set in the GUI, never via CLI argv,
        // where they would land in shell history and process listings.
        switch (key)
        {
            case "language": await settings.SetLanguageAsync(value).ConfigureAwait(false); break;
            case "download-dir": await settings.SetDefaultDownloadDirectoryAsync(value).ConfigureAwait(false); break;
            case "delete-depots-after-install":
                await settings.SetDeleteDepotsAfterInstallAsync(ParseBool()).ConfigureAwait(false); break;
            case "show-nsfw": await settings.SetShowNsfwContentAsync(ParseBool()).ConfigureAwait(false); break;
            case "show-drm": await settings.SetShowDrmContentAsync(ParseBool()).ConfigureAwait(false); break;
            case "explore-grid-view":
                await settings.SetExploreGridViewAsync(ParseBool()).ConfigureAwait(false); break;
            default:
                throw new CliException("unknown_setting",
                    $"Unknown setting '{key}'. Valid: language, download-dir, delete-depots-after-install, " +
                    "show-nsfw, show-drm, explore-grid-view.", ExitUsage);
        }

        return new CliResult("settings set",
            new Dictionary<string, object?> { ["key"] = key, ["value"] = value },
            $"Set {key} = {value}.");
    }
}
