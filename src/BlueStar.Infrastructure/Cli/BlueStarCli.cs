using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using BlueStar.Core.Helpers;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using BlueStar.Infrastructure.Instance;
using BlueStar.Infrastructure.Storage;

namespace BlueStar.Infrastructure.Cli;

/// <summary>
/// Agent-native command line for BlueStar, following the CLI-Anything harness
/// principles (HKUDS/CLI-Anything): command groups matching the app's domains,
/// introspection before mutation, <c>--json</c> on every command, a REPL when no
/// subcommand is given, loud structured errors agents can self-correct from, and
/// <c>--dry-run</c> previews for mutations.
///
/// Unlike CLI-Anything's Python harnesses this is native: it calls the same
/// services the GUI uses, so there is no reimplementation to drift. Started as
/// <c>BlueStar cli &lt;group&gt; &lt;command&gt; [options] [--json]</c> from either
/// head (WPF on Windows, Avalonia on Linux). stdout carries only command output;
/// logging stays in the log file so JSON is never corrupted.
/// </summary>
public sealed partial class BlueStarCli
{
    public const string Switch = "cli";
    public const string AltSwitch = "--cli";

    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitUsage = 2;
    public const int ExitNotFound = 3;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly IInstanceManager _instances;
    private readonly IGameLauncher _launcher;
    private readonly ISteamCatalogSearchService? _catalog;
    private readonly IReFixManager? _refix;
    private readonly AppSettingsService? _settings;
    private readonly DownloadQueueManager? _downloads;
    private readonly GameImportService? _import;
    private readonly IEmulatorLifecycleService? _emulatorLifecycle;
    private readonly IEmulatorRatingService? _emulatorOptions;
    private readonly IReFixUpdateService? _refixUpdates;
    private readonly IUpdateService? _appUpdates;
    private readonly IMetadataProvider? _metadata;
    private readonly ISteamTagCatalogService? _tagCatalog;
    private readonly IModManagerRegistry? _modManagers;
    private readonly IWorkshopService? _workshop;
    private readonly IEngineDetector? _engines;
    private readonly IBluMembership? _blu;
    private readonly IPrerequisiteService? _prerequisites;
    private readonly IBluActivation? _bluActivation;
    private readonly IDlcInstaller? _dlcInstaller;
    private readonly IThunderstoreService? _thunderstore;

    public BlueStarCli(
        IInstanceManager instances,
        IGameLauncher launcher,
        ISteamCatalogSearchService? catalog = null,
        IReFixManager? refix = null,
        AppSettingsService? settings = null,
        DownloadQueueManager? downloads = null,
        GameImportService? import = null,
        IEmulatorLifecycleService? emulatorLifecycle = null,
        IEmulatorRatingService? emulatorOptions = null,
        IReFixUpdateService? refixUpdates = null,
        IUpdateService? appUpdates = null,
        IMetadataProvider? metadata = null,
        ISteamTagCatalogService? tagCatalog = null,
        IModManagerRegistry? modManagers = null,
        IWorkshopService? workshop = null,
        IEngineDetector? engines = null,
        IBluMembership? blu = null,
        IPrerequisiteService? prerequisites = null,
        IBluActivation? bluActivation = null,
        IDlcInstaller? dlcInstaller = null,
        IThunderstoreService? thunderstore = null)
    {
        _instances = instances;
        _launcher = launcher;
        _catalog = catalog;
        _refix = refix;
        _settings = settings;
        _downloads = downloads;
        _import = import;
        _emulatorLifecycle = emulatorLifecycle;
        _emulatorOptions = emulatorOptions;
        _refixUpdates = refixUpdates;
        _appUpdates = appUpdates;
        _metadata = metadata;
        _tagCatalog = tagCatalog;
        _modManagers = modManagers;
        _workshop = workshop;
        _engines = engines;
        _blu = blu;
        _prerequisites = prerequisites;
        _bluActivation = bluActivation;
        _dlcInstaller = dlcInstaller;
        _thunderstore = thunderstore;
    }

    public static bool IsCliInvocation(string[] args)
        => args.Length > 0 && (args[0] == Switch || args[0] == AltSwitch);

    /// <summary>Runs one CLI invocation. No arguments (or <c>repl</c>) enters the REPL.</summary>
    public async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        TextReader? stdin = null,
        bool interactive = false,
        CancellationToken ct = default)
    {
        var json = args.Contains("--json");
        var rest = args.Where(a => a != "--json").ToArray();

        if (rest.Length == 0 || rest is ["repl"])
            return await RunReplAsync(stdout, stderr, stdin ?? Console.In, interactive, json, ct).ConfigureAwait(false);

        return await ExecuteAsync(rest, json, stdout, stderr, ct).ConfigureAwait(false);
    }

    private async Task<int> RunReplAsync(
        TextWriter stdout, TextWriter stderr, TextReader stdin, bool interactive, bool json, CancellationToken ct)
    {
        if (interactive)
        {
            await stdout.WriteLineAsync("BlueStar CLI — type 'help' for commands, 'json on' for JSON output, 'exit' to quit.")
                .ConfigureAwait(false);
        }

        while (!ct.IsCancellationRequested)
        {
            if (interactive)
            {
                await stdout.WriteAsync("bluestar> ").ConfigureAwait(false);
                await stdout.FlushAsync(ct).ConfigureAwait(false);
            }

            var line = await stdin.ReadLineAsync(ct).ConfigureAwait(false);
            if (line == null)
                return ExitOk; // EOF

            var tokens = Tokenize(line);
            if (tokens.Count == 0)
                continue;

            switch (tokens[0].ToLowerInvariant())
            {
                case "exit":
                case "quit":
                    return ExitOk;
                case "json" when tokens.Count == 2 && tokens[1] is "on" or "off":
                    json = tokens[1] == "on";
                    if (!json)
                        await stdout.WriteLineAsync($"JSON output {(json ? "on" : "off")}.").ConfigureAwait(false);
                    continue;
            }

            var lineJson = json || tokens.Contains("--json");
            var rest = tokens.Where(t => t != "--json").ToArray();
            if (rest.Length > 0)
                await ExecuteAsync(rest, lineJson, stdout, stderr, ct).ConfigureAwait(false);
        }

        return ExitOk;
    }

    private async Task<int> ExecuteAsync(
        string[] args, bool json, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var command = string.Join(' ', args.Take(2)).ToLowerInvariant();
        try
        {
            var result = await DispatchAsync(args, ct).ConfigureAwait(false);
            if (json)
            {
                await stdout.WriteLineAsync(JsonSerializer.Serialize(
                    new Dictionary<string, object?>
                    {
                        ["ok"] = true,
                        ["command"] = result.Command,
                        ["data"] = result.Data,
                    }, JsonOptions)).ConfigureAwait(false);
            }
            else
            {
                await stdout.WriteLineAsync(result.Human).ConfigureAwait(false);
            }
            return ExitOk;
        }
        catch (CliException ex)
        {
            await WriteErrorAsync(stderr, json, command, ex.Code, ex.Message, ex.Details).ConfigureAwait(false);
            return ex.ExitCode;
        }
        catch (OperationCanceledException)
        {
            await WriteErrorAsync(stderr, json, command, "cancelled", "The command was cancelled.", null)
                .ConfigureAwait(false);
            return ExitError;
        }
        catch (Exception ex)
        {
            await WriteErrorAsync(stderr, json, command, "error", ex.Message, null).ConfigureAwait(false);
            return ExitError;
        }
    }

    private static async Task WriteErrorAsync(
        TextWriter stderr, bool json, string command, string code, string message, object? details)
    {
        if (json)
        {
            await stderr.WriteLineAsync(JsonSerializer.Serialize(
                new Dictionary<string, object?>
                {
                    ["ok"] = false,
                    ["command"] = command,
                    ["error"] = new Dictionary<string, object?>
                    {
                        ["code"] = code,
                        ["message"] = message,
                        ["details"] = details,
                    },
                }, JsonOptions)).ConfigureAwait(false);
        }
        else
        {
            await stderr.WriteLineAsync($"error [{code}]: {message}").ConfigureAwait(false);
        }
    }

    private async Task<CliResult> DispatchAsync(string[] args, CancellationToken ct)
    {
        var group = args[0].ToLowerInvariant();
        var verb = args.Length > 1 ? args[1].ToLowerInvariant() : "";
        var tail = args.Skip(2).ToArray();

        return (group, verb) switch
        {
            ("help", _) or ("--help", _) or ("-h", _) => Help(),
            ("version", _) or ("--version", _) => Version(),
            ("doctor", _) => await DoctorAsync(ct).ConfigureAwait(false),
            ("instances", "list") or ("instance", "list") or ("games", "list") => await InstancesListAsync(tail, ct).ConfigureAwait(false),
            ("instances", "show") or ("instance", "show") or ("games", "show") => await InstancesShowAsync(tail, ct).ConfigureAwait(false),
            ("instances", "launch") or ("instance", "launch") or ("games", "launch") => await InstancesLaunchAsync(tail, ct).ConfigureAwait(false),
            ("instances", "clone") or ("instance", "clone") => await InstancesCloneAsync(tail, ct).ConfigureAwait(false),
            ("instances", "delete") or ("instance", "delete") or ("instances", "remove") => await InstancesDeleteAsync(tail, ct).ConfigureAwait(false),
            ("catalog", "search") => await CatalogSearchAsync(tail, ct).ConfigureAwait(false),
            ("catalog", "suggest") => await CatalogSuggestAsync(tail, ct).ConfigureAwait(false),
            ("search", _) => await CatalogSearchAsync(args.Skip(1).ToArray(), ct).ConfigureAwait(false),
            ("refix", "show") => await ReFixShowAsync(tail, ct).ConfigureAwait(false),
            ("shortcuts", "add") or ("shortcut", "add") => await ShortcutsAddAsync(tail, ct).ConfigureAwait(false),
            ("settings", "show") => SettingsShow(),
            ("settings", "set") => await SettingsSetAsync(tail, ct).ConfigureAwait(false),
            ("instances", "import") => await InstancesImportAsync(tail, ct).ConfigureAwait(false),
            ("instances", "create") => await InstancesCreateAsync(tail, ct).ConfigureAwait(false),
            ("instances", "update") => await InstancesUpdateAsync(tail, ct).ConfigureAwait(false),
            ("instances", "kill") => await InstancesKillAsync(tail, ct).ConfigureAwait(false),
            ("downloads", "list") => DownloadsList(),
            ("downloads", "history") => DownloadsHistory(),
            ("downloads", "start") => await DownloadsStartAsync(tail, ct).ConfigureAwait(false),
            ("downloads", "pause") => await DownloadsControlAsync("pause", tail, ct).ConfigureAwait(false),
            ("downloads", "resume") => await DownloadsControlAsync("resume", tail, ct).ConfigureAwait(false),
            ("downloads", "retry") => await DownloadsControlAsync("retry", tail, ct).ConfigureAwait(false),
            ("downloads", "cancel") => await DownloadsControlAsync("cancel", tail, ct).ConfigureAwait(false),
            ("downloads", "clear-completed") => DownloadsClearCompleted(tail),
            ("emulator", "options") => await EmulatorOptionsAsync(tail, ct).ConfigureAwait(false),
            ("emulator", "deploy") => await EmulatorDeployAsync(tail, ct).ConfigureAwait(false),
            ("emulator", "uninstall") => await EmulatorUninstallAsync(tail, ct).ConfigureAwait(false),
            ("refix", "check-update") => await ReFixCheckUpdateAsync(ct).ConfigureAwait(false),
            ("refix", "releases") => await ReFixReleasesAsync(ct).ConfigureAwait(false),
            ("refix", "update-outdated") => await ReFixUpdateOutdatedAsync(tail, ct).ConfigureAwait(false),
            ("updates", "check") => await UpdatesCheckAsync(ct).ConfigureAwait(false),
            ("catalog", "metadata") => await CatalogMetadataAsync(tail, ct).ConfigureAwait(false),
            ("catalog", "dlc") => await CatalogDlcAsync(tail, ct).ConfigureAwait(false),
            ("catalog", "events") => await CatalogEventsAsync(ct).ConfigureAwait(false),
            ("catalog", "tags") => await CatalogTagsAsync(tail, ct).ConfigureAwait(false),
            ("mods", "list") => await ModsListAsync(tail, ct).ConfigureAwait(false),
            ("mods", "install") => await ModsInstallAsync(tail, ct).ConfigureAwait(false),
            ("mods", "uninstall") => await ModsUninstallAsync(tail, ct).ConfigureAwait(false),
            ("mods", "toggle") => await ModsToggleAsync(tail, ct).ConfigureAwait(false),
            ("workshop", "info") => await WorkshopInfoAsync(tail, ct).ConfigureAwait(false),
            ("workshop", "support") => await WorkshopSupportAsync(tail, ct).ConfigureAwait(false),
            ("engine", "detect") => await EngineDetectAsync(tail, ct).ConfigureAwait(false),
            ("dlc", "list") => await DlcListAsync(tail, ct).ConfigureAwait(false),
            ("prerequisites", "check") => await PrerequisitesCheckAsync(tail, ct).ConfigureAwait(false),
            ("blu", "status") => BluStatus(),
            ("blu", "activate") => await BluActivateAsync(ct).ConfigureAwait(false),
            ("blu", "verify") => await BluVerifyAsync(ct).ConfigureAwait(false),
            ("dlc", "install") => await DlcInstallAsync(tail, ct).ConfigureAwait(false),
            ("dlc", "uninstall") => await DlcUninstallAsync(tail, ct).ConfigureAwait(false),
            ("dlc", "status") => await DlcStatusAsync(tail, ct).ConfigureAwait(false),
            ("depots", "list") => await DepotsListAsync(tail, ct).ConfigureAwait(false),
            ("mods", "search") => await ModsSearchAsync(tail, ct).ConfigureAwait(false),
            ("mods", "communities") => await ModsCommunitiesAsync(tail, ct).ConfigureAwait(false),
            _ => throw new CliException("unknown_command",
                $"Unknown command '{string.Join(' ', args.Take(2))}'. Run 'BlueStar cli help' for the command list.",
                ExitUsage),
        };
    }

    // ------------------------------------------------------------------ meta

    private static CliResult Help() => new("help",
        new Dictionary<string, object?> { ["usage"] = UsageLines },
        string.Join('\n', UsageLines));

    private static readonly string[] UsageLines =
    [
        "BlueStar CLI — agent-native command line (add --json to any command)",
        "",
        "Usage: BlueStar cli <group> <command> [options] [--json]",
        "       BlueStar cli                      start the interactive REPL",
        "",
        "Meta:",
        "  help                                   this help",
        "  version                                BlueStar and CLI version",
        "  doctor                                 environment, Steam and library summary",
        "",
        "Instances (a <ref> is an instance id, exact name, or unique name substring):",
        "  instances list [--search <text>] [--status <status>]",
        "  instances show <ref>",
        "  instances launch <ref> [--wait] [--allow-multiple] [--dry-run]",
        "  instances clone <ref> --name <new name> [--dry-run]",
        "  instances delete <ref> --yes [--delete-files] [--dry-run]",
        "  instances import <folder> [--name <n>] [--app-id <id>] [--exe <path>] [--dry-run]",
        "  instances create --app-id <id> [--name <n>] [--install-dir <path>] [--dry-run]",
        "  instances update <ref> [--name <n>] [--launch-args <args>] [--exe <path>] [--dry-run]",
        "  instances kill <ref>                   stop a game this process launched",
        "",
        "Downloads:",
        "  downloads list | history",
        "  downloads start <ref> [--depots <id,id>] [--wait] [--progress] [--dry-run]",
        "  downloads pause|resume|retry|cancel <ref> [--dry-run]",
        "  downloads clear-completed [--dry-run]",
        "",
        "Catalog (Steam store):",
        "  catalog search <query...> [--limit <n>] | catalog suggest <term...>",
        "  catalog metadata <appId> | catalog dlc <appId> | catalog events | catalog tags [--group <key>]",
        "",
        "Emulator / ReFix:",
        "  emulator options <ref>                 ranked emulator options for the instance",
        "  emulator deploy <ref> --option <id> [--dry-run]",
        "  emulator uninstall <ref> --yes [--dry-run]",
        "  refix show <ref> | refix check-update | refix releases",
        "  refix update-outdated --yes [--dry-run]",
        "",
        "Mods / workshop / engine / dlc:",
        "  mods list <ref> | mods install <ref> <file> [--dry-run]",
        "  mods uninstall <ref> <modId> --yes [--dry-run] | mods toggle <ref> <modId> --on|--off",
        "  workshop info <publishedFileId> | workshop support <appId>",
        "  engine detect <ref> | dlc list|status|install|uninstall <ref> | prerequisites check [<ref>]",
        "  blu status | blu activate (code via stdin or BLUESTAR_BLU_CODE) | blu verify",
        "  depots list <ref>   (choose with downloads start --depots <id,id>)",
        "  mods search <ref|community> [query...] [--limit <n>] | mods communities [--search <text>]",
        "",
        "App / shortcuts / settings:",
        "  updates check                          BlueStar update check",
        "  shortcuts add <ref> [--steam] [--desktop] [--start-menu] [--dry-run]",
        "  settings show                          settings (secrets redacted)",
        "  settings set <key> <value>             language, download-dir, show-nsfw, show-drm,",
        "                                         delete-depots-after-install, explore-grid-view",
        "",
        "Exit codes: 0 ok, 1 error, 2 usage/confirmation required, 3 not found/ambiguous.",
        "Mutations accept --dry-run to preview without changing anything.",
    ];

    private static CliResult Version()
    {
        var version = typeof(BlueStarCli).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(BlueStarCli).Assembly.GetName().Version?.ToString()
            ?? "unknown";
        return new CliResult("version",
            new Dictionary<string, object?> { ["blueStar"] = version, ["cli"] = 1 },
            $"BlueStar {version} (cli v1)");
    }

    private async Task<CliResult> DoctorAsync(CancellationToken ct)
    {
        var instances = await _instances.GetAllAsync(ct).ConfigureAwait(false);
        string? steamPath = null;
        try { steamPath = ShortcutHelper.GetSteamPath(); } catch { /* doctor reports, never fails */ }

        var data = new Dictionary<string, object?>
        {
            ["version"] = Version().Data["blueStar"],
            ["os"] = RuntimeInformation.OSDescription,
            ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
            ["appData"] = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar"),
            ["steamInstalled"] = !string.IsNullOrWhiteSpace(steamPath),
            ["steamPath"] = steamPath,
            ["instanceCount"] = instances.Count,
            ["readyCount"] = instances.Count(i => i.Status == InstanceStatus.Ready),
            ["blu"] = BluSummary(),
        };
        var human = string.Join('\n',
            $"BlueStar {data["version"]} on {data["os"]} ({data["architecture"]})",
            $"App data: {data["appData"]}",
            $"Steam: {(steamPath ?? "not found")}",
            $"Instances: {instances.Count} ({data["readyCount"]} ready)");
        return new CliResult("doctor", data, human);
    }

    // ------------------------------------------------------------- instances

    private async Task<CliResult> InstancesListAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var all = await _instances.GetAllAsync(ct).ConfigureAwait(false);
        IEnumerable<GameInstance> filtered = all;

        if (options.Get("search") is { } search)
            filtered = filtered.Where(i => i.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
        if (options.Get("status") is { } status)
        {
            if (!Enum.TryParse<InstanceStatus>(status, ignoreCase: true, out var parsed))
                throw new CliException("invalid_option",
                    $"Unknown status '{status}'. Valid: {string.Join(", ", Enum.GetNames<InstanceStatus>())}.",
                    ExitUsage);
            filtered = filtered.Where(i => i.Status == parsed);
        }

        var list = filtered.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var data = new Dictionary<string, object?>
        {
            ["count"] = list.Count,
            ["instances"] = list.Select(InstanceSummary).ToList(),
        };
        var human = list.Count == 0
            ? "No instances."
            : string.Join('\n', list.Select(i =>
                $"{i.Id}  {i.Name}  (app {i.AppId}, {i.Status}, {FormatPlayTime(i.TotalPlayTime)})"));
        return new CliResult("instances list", data, human);
    }

    private async Task<CliResult> InstancesShowAsync(string[] args, CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(Options.Parse(args).RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);
        var data = InstanceDetail(instance);
        data["running"] = _launcher.IsRunning(instance.Id);
        data["processId"] = _launcher.GetProcessId(instance.Id);
        var human = string.Join('\n',
            $"{instance.Name} ({instance.Id})",
            $"  AppId: {instance.AppId}   Status: {instance.Status}   Origin: {instance.Origin}",
            $"  Install: {instance.InstallPath}",
            $"  Executable: {instance.ExecutablePath ?? "(auto-detect)"}",
            $"  Emulator: {(instance.EmulatorEnabled ? instance.EmulatorId ?? "enabled" : "disabled")}",
            $"  Playtime: {FormatPlayTime(instance.TotalPlayTime)}   Last played: {instance.LastPlayedAt?.ToString("u") ?? "never"}");
        return new CliResult("instances show", data, human);
    }

    private async Task<CliResult> InstancesLaunchAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);

        if (options.Has("dry-run"))
        {
            return new CliResult("instances launch",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["launched"] = false, ["instance"] = InstanceSummary(instance),
                },
                $"Dry run: would launch {instance.Name} ({instance.Id}).");
        }

        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnState(object? sender, (Guid InstanceId, bool IsRunning) e)
        {
            if (e.InstanceId == instance.Id && !e.IsRunning)
                exited.TrySetResult();
        }

        _launcher.RunningStateChanged += OnState;
        try
        {
            var result = await _launcher.LaunchAsync(instance, options.Has("allow-multiple"), onLog: null, ct).ConfigureAwait(false);
            if (!result.Success)
                throw new CliException("launch_failed", result.Message, ExitError);

            var waited = false;
            if (options.Has("wait") && _launcher.IsRunning(instance.Id))
            {
                await exited.Task.WaitAsync(ct).ConfigureAwait(false);
                waited = true;
            }

            var data = new Dictionary<string, object?>
            {
                ["launched"] = true,
                ["instance"] = InstanceSummary(instance),
                ["processId"] = result.ProcessId ?? _launcher.GetProcessId(instance.Id),
                ["waitedForExit"] = waited,
                ["message"] = result.Message,
            };
            var human = waited
                ? $"{instance.Name} exited."
                : $"Launched {instance.Name}. Playtime is only tracked while this process waits; use --wait to track the session.";
            return new CliResult("instances launch", data, human);
        }
        finally
        {
            _launcher.RunningStateChanged -= OnState;
        }
    }

    private async Task<CliResult> InstancesCloneAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);
        var name = options.Get("name")
            ?? throw new CliException("missing_option", "instances clone needs --name <new name>.", ExitUsage);

        if (options.Has("dry-run"))
        {
            return new CliResult("instances clone",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["cloned"] = false,
                    ["source"] = InstanceSummary(instance), ["newName"] = name,
                },
                $"Dry run: would clone {instance.Name} as '{name}'.");
        }

        var clone = await _instances.CloneInstanceAsync(instance.Id, name, ct).ConfigureAwait(false);
        return new CliResult("instances clone",
            new Dictionary<string, object?> { ["cloned"] = true, ["instance"] = InstanceDetail(clone) },
            $"Cloned {instance.Name} as {clone.Name} ({clone.Id}).");
    }

    private async Task<CliResult> InstancesDeleteAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);

        var deleteFiles = options.Has("delete-files");
        if (options.Has("dry-run"))
        {
            return new CliResult("instances delete",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["deleted"] = false, ["filesDeleted"] = false,
                    ["instance"] = InstanceSummary(instance),
                },
                deleteFiles
                    ? $"Dry run: would remove {instance.Name} ({instance.Id}) and delete its files at {instance.InstallPath}."
                    : $"Dry run: would remove {instance.Name} ({instance.Id}) from the library (files kept).");
        }

        if (!options.Has("yes"))
        {
            throw new CliException("confirmation_required",
                $"Refusing to delete '{instance.Name}' ({instance.Id}) without --yes. " +
                (deleteFiles
                    ? $"Re-run with --yes --delete-files to remove it and delete its files at {instance.InstallPath}, or --dry-run to preview."
                    : "Re-run with --yes to remove it from the library (game files are kept), or --dry-run to preview."),
                ExitUsage,
                new Dictionary<string, object?> { ["instance"] = InstanceSummary(instance) });
        }

        var filesDeleted = false;
        if (deleteFiles && Directory.Exists(instance.InstallPath))
        {
            var full = Path.GetFullPath(instance.InstallPath);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (full.Length < 4 || string.Equals(full, home, StringComparison.OrdinalIgnoreCase)
                || string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase))
            {
                throw new CliException("unsafe_path",
                    $"Refusing to delete files at '{full}': it does not look like a game folder.", ExitError);
            }
            Directory.Delete(full, recursive: true);
            filesDeleted = true;
        }

        var deleted = await _instances.DeleteAsync(instance.Id, ct).ConfigureAwait(false);
        if (!deleted)
            throw new CliException("delete_failed", $"Could not delete '{instance.Name}'.", ExitError);

        return new CliResult("instances delete",
            new Dictionary<string, object?>
            {
                ["deleted"] = true, ["filesDeleted"] = filesDeleted, ["instance"] = InstanceSummary(instance),
            },
            filesDeleted
                ? $"Removed {instance.Name} from the library and deleted its files at {instance.InstallPath}."
                : $"Removed {instance.Name} from the library (files kept).");
    }

    // --------------------------------------------------------------- catalog

    private async Task<CliResult> CatalogSearchAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var query = string.Join(' ', options.Positional).Trim();
        if (query.Length == 0)
            throw new CliException("missing_argument", "catalog search needs a query, e.g. catalog search hades.", ExitUsage);
        var catalog = _catalog ?? throw new CliException("unavailable", "Catalog search is not available in this host.", ExitError);

        var limit = 10;
        if (options.Get("limit") is { } limitText
            && (!int.TryParse(limitText, out limit) || limit is < 1 or > 50))
            throw new CliException("invalid_option", "--limit must be between 1 and 50.", ExitUsage);

        var page = await catalog.SearchAsync(
            new SteamSearchQuery { Term = query, Count = limit }, ct).ConfigureAwait(false);
        var limited = page.Items.Take(limit).ToList();
        var items = limited.Select(r => new Dictionary<string, object?>
        {
            ["appId"] = r.AppId,
            ["name"] = r.Name,
            ["type"] = r.AppType,
            ["priceCents"] = r.PriceCents,
            ["discountPercent"] = r.DiscountPercent,
            ["reviewPercent"] = r.ReviewPercent,
            ["releaseDate"] = r.ReleaseDateText,
        }).ToList();

        var human = items.Count == 0
            ? $"No results for '{query}'."
            : string.Join('\n', limited.Select(r =>
                $"{r.AppId}  {r.Name}{(r.PriceText != null ? $"  {r.PriceText}" : "")}"));
        return new CliResult("catalog search",
            new Dictionary<string, object?>
            {
                ["query"] = query, ["totalCount"] = page.TotalCount, ["results"] = items,
            },
            human);
    }

    private async Task<CliResult> CatalogSuggestAsync(string[] args, CancellationToken ct)
    {
        var term = string.Join(' ', Options.Parse(args).Positional).Trim();
        if (term.Length == 0)
            throw new CliException("missing_argument", "catalog suggest needs a term.", ExitUsage);
        var catalog = _catalog ?? throw new CliException("unavailable", "Catalog search is not available in this host.", ExitError);

        var suggestions = await catalog.SuggestTitlesAsync(term, ct).ConfigureAwait(false);
        var items = suggestions.Select(s => new Dictionary<string, object?>
        {
            ["appId"] = s.AppId, ["name"] = s.Name,
        }).ToList();
        return new CliResult("catalog suggest",
            new Dictionary<string, object?> { ["term"] = term, ["suggestions"] = items },
            items.Count == 0 ? $"No suggestions for '{term}'."
                : string.Join('\n', suggestions.Select(s => $"{s.AppId}  {s.Name}")));
    }

    // ---------------------------------------------------- refix / shortcuts

    private async Task<CliResult> ReFixShowAsync(string[] args, CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(Options.Parse(args).RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);
        var refix = _refix ?? throw new CliException("unavailable", "ReFix manager is not available in this host.", ExitError);

        var config = await refix.ReadInstanceSettingsAsync(instance.InstallPath, ct).ConfigureAwait(false);

        // Current ReFix deploys write ReFix.ini next to the game; the steam_settings
        // layout above is the legacy Goldberg one. Report both.
        var iniPath = Path.Combine(instance.InstallPath, "ReFix.ini");
        Dictionary<string, object?>? ini = null;
        if (File.Exists(iniPath))
        {
            ini = new Dictionary<string, object?> { ["path"] = iniPath };
            string? section = null;
            foreach (var rawLine in await File.ReadAllLinesAsync(iniPath, ct).ConfigureAwait(false))
            {
                var line = rawLine.Trim();
                if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1]; continue; }
                var eq = line.IndexOf('=');
                if (eq <= 0 || line.StartsWith(';')) continue;
                var key = line[..eq].Trim();
                if (key is "Mode" or "MaskAppId" or "RealAppId" or "GameName")
                    ini[$"{section}.{key}"] = line[(eq + 1)..].Trim();
            }
        }

        var configured = config != null || ini != null || instance.EmulatorEnabled;
        var data = new Dictionary<string, object?>
        {
            ["instance"] = InstanceSummary(instance),
            ["configured"] = configured,
            ["emulatorEnabled"] = instance.EmulatorEnabled,
            ["emulatorId"] = instance.EmulatorId,
            ["refixIni"] = ini,
            ["config"] = config == null ? null : new Dictionary<string, object?>
            {
                ["appId"] = config.AppId,
                ["steamId"] = config.SteamId.ToString(),
                ["accountName"] = config.AccountName,
                ["listenPort"] = config.ListenPort,
                ["disableOverlay"] = config.DisableOverlay,
                ["localSave"] = config.LocalSave,
                ["disableNetworking"] = config.DisableNetworking,
            },
        };
        var human = configured
            ? $"{instance.Name}: emulator {instance.EmulatorId ?? "configured"}" +
              (ini != null ? $", ReFix.ini mode {ini.GetValueOrDefault("Online.Mode") ?? "?"}" : "") + "."
            : $"{instance.Name}: no ReFix configuration found in {instance.InstallPath}.";
        return new CliResult("refix show", data, human);
    }

    private async Task<CliResult> ShortcutsAddAsync(string[] args, CancellationToken ct)
    {
        var options = Options.Parse(args);
        var instance = await ResolveInstanceAsync(options.RequirePositional("instance ref"), ct)
            .ConfigureAwait(false);

        var steam = options.Has("steam");
        var desktop = options.Has("desktop");
        var startMenu = options.Has("start-menu");
        if (!steam && !desktop && !startMenu)
            steam = true; // default destination

        var exe = ResolveExecutable(instance)
            ?? throw new CliException("executable_not_found",
                $"No executable found for '{instance.Name}' in {instance.InstallPath}.", ExitNotFound);

        if (options.Has("dry-run"))
        {
            return new CliResult("shortcuts add",
                new Dictionary<string, object?>
                {
                    ["dryRun"] = true, ["created"] = false,
                    ["instance"] = InstanceSummary(instance), ["executable"] = exe,
                    ["destinations"] = Destinations(steam, desktop, startMenu),
                },
                $"Dry run: would create {string.Join(", ", Destinations(steam, desktop, startMenu))} shortcut(s) for {instance.Name}.");
        }

        var result = await ShortcutHelper.CreateShortcutsAsync(
            exe, instance.Name, desktop, startMenu, steam,
            originalGameAppId: instance.AppId, instanceId: instance.Id, ct: ct).ConfigureAwait(false);
        if (!result.Success)
            throw new CliException("shortcut_failed", result.Message, ExitError);

        return new CliResult("shortcuts add",
            new Dictionary<string, object?>
            {
                ["created"] = true,
                ["instance"] = InstanceSummary(instance),
                ["destinations"] = result.CreatedPaths,
                ["message"] = result.Message,
            },
            result.Message);
    }

    private static List<string> Destinations(bool steam, bool desktop, bool startMenu)
    {
        var list = new List<string>();
        if (steam) list.Add("steam");
        if (desktop) list.Add("desktop");
        if (startMenu) list.Add("start-menu");
        return list;
    }

    private static string? ResolveExecutable(GameInstance instance)
    {
        if (!string.IsNullOrWhiteSpace(instance.ExecutablePath))
        {
            var path = Path.IsPathRooted(instance.ExecutablePath)
                ? instance.ExecutablePath
                : Path.Combine(instance.InstallPath, instance.ExecutablePath);
            if (File.Exists(path))
                return path;
        }
        return ShortcutHelper.FindGameExecutables(instance.InstallPath, instance.Name).FirstOrDefault();
    }

    // -------------------------------------------------------------- settings

    private CliResult SettingsShow()
    {
        var settings = _settings
            ?? throw new CliException("unavailable", "Settings are not available in this host.", ExitError);

        // Deliberately a whitelist: API keys and other secrets never reach stdout,
        // where an agent (or a log) could pick them up. Only their presence is reported.
        var data = new Dictionary<string, object?>
        {
            ["language"] = settings.Language,
            ["lastInstallDirectory"] = settings.LastInstallDirectory,
            ["defaultDownloadDirectory"] = settings.DefaultDownloadDirectory,
            ["deleteDepotsAfterInstall"] = settings.DeleteDepotsAfterInstall,
            ["showNsfwContent"] = settings.ShowNsfwContent,
            ["showDrmContent"] = settings.ShowDrmContent,
            ["apiKeyConfigured"] = settings.UserDefaultApiKey != null,
        };
        var human = string.Join('\n',
            $"Language: {settings.Language}",
            $"Download directory: {settings.DefaultDownloadDirectory}",
            $"API key configured: {(settings.UserDefaultApiKey != null ? "yes" : "no")}");
        return new CliResult("settings show", data, human);
    }

    // --------------------------------------------------------------- helpers

    private async Task<GameInstance> ResolveInstanceAsync(string reference, CancellationToken ct)
    {
        var all = await _instances.GetAllAsync(ct).ConfigureAwait(false);

        if (Guid.TryParse(reference, out var id))
        {
            return all.FirstOrDefault(i => i.Id == id)
                ?? throw new CliException("instance_not_found", $"No instance with id {id}.", ExitNotFound);
        }

        var exact = all.Where(i => string.Equals(i.Name, reference, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1)
            return exact[0];

        var partial = all.Where(i => i.Name.Contains(reference, StringComparison.OrdinalIgnoreCase)).ToList();
        return partial.Count switch
        {
            1 => partial[0],
            0 => throw new CliException("instance_not_found",
                $"No instance matches '{reference}'. Run 'instances list' to see the library.", ExitNotFound),
            _ => throw new CliException("ambiguous_instance",
                $"'{reference}' matches {partial.Count} instances; use an id or a more specific name.",
                ExitNotFound,
                new Dictionary<string, object?>
                {
                    ["candidates"] = partial.Select(InstanceSummary).ToList(),
                }),
        };
    }

    private static Dictionary<string, object?> InstanceSummary(GameInstance i) => new()
    {
        ["id"] = i.Id.ToString(),
        ["name"] = i.Name,
        ["appId"] = i.AppId,
        ["status"] = i.Status.ToString(),
        ["origin"] = i.Origin.ToString(),
        ["playTimeSeconds"] = (long)i.TotalPlayTime.TotalSeconds,
        ["lastPlayedAt"] = i.LastPlayedAt?.ToString("o"),
    };

    private static Dictionary<string, object?> InstanceDetail(GameInstance i)
    {
        var data = InstanceSummary(i);
        data["installPath"] = i.InstallPath;
        data["executablePath"] = i.ExecutablePath;
        data["launchArguments"] = i.LaunchArguments;
        data["emulatorEnabled"] = i.EmulatorEnabled;
        data["emulatorId"] = i.EmulatorId;
        data["installedEmulatorVersion"] = i.InstalledEmulatorVersion;
        data["activeBuildId"] = i.ActiveBuildId;
        data["activeBranch"] = i.ActiveBranch;
        data["hasUpdateAvailable"] = i.HasUpdateAvailable;
        data["createdAt"] = i.CreatedAt.ToString("o");
        data["updatedAt"] = i.UpdatedAt.ToString("o");
        return data;
    }

    private static string FormatPlayTime(TimeSpan time)
        => time.TotalHours >= 1 ? $"{time.TotalHours:0.0}h played" : $"{(int)time.TotalMinutes}m played";

    /// <summary>Splits a REPL line, honouring single/double quotes.</summary>
    internal static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        foreach (var ch in line)
        {
            if (quote is { } q)
            {
                if (ch == q) quote = null;
                else current.Append(ch);
            }
            else if (ch is '"' or '\'')
            {
                quote = ch;
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }
        if (current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }

    private sealed record CliResult(string Command, Dictionary<string, object?> Data, string Human);

    private sealed class CliException(string code, string message, int exitCode, object? details = null)
        : Exception(message)
    {
        public string Code { get; } = code;
        public int ExitCode { get; } = exitCode;
        public object? Details { get; } = details;
    }

    /// <summary>Minimal `--flag value` / `--flag` / positional parsing, shared by every command.</summary>
    private sealed class Options
    {
        private readonly Dictionary<string, string?> _flags = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Positional { get; } = [];

        public static Options Parse(string[] args)
        {
            var options = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg.StartsWith("--", StringComparison.Ordinal) && arg.Length > 2)
                {
                    var name = arg[2..];
                    var eq = name.IndexOf('=');
                    if (eq >= 0)
                    {
                        options._flags[name[..eq]] = name[(eq + 1)..];
                    }
                    else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                             && TakesValue(name))
                    {
                        options._flags[name] = args[++i];
                    }
                    else
                    {
                        options._flags[name] = null;
                    }
                }
                else
                {
                    options.Positional.Add(arg);
                }
            }
            return options;
        }

        // Boolean switches must not swallow the positional that follows them
        // (e.g. `instances delete --yes hades`).
        private static bool TakesValue(string name) => name.ToLowerInvariant() is
            "search" or "status" or "name" or "limit" or "app-id" or "exe"
            or "launch-args" or "option" or "group" or "depots" or "install-dir";

        public bool Has(string name) => _flags.ContainsKey(name);
        public string? Get(string name) => _flags.GetValueOrDefault(name);

        public string RequirePositional(string what)
            => Positional.Count > 0
                ? string.Join(' ', Positional)
                : throw new CliException("missing_argument", $"Missing {what}.", ExitUsage);
    }
}
