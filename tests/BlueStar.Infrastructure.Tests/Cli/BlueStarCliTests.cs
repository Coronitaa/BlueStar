using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Core.Storage;
using BlueStar.Infrastructure.Cli;
using BlueStar.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueStar.Infrastructure.Tests.Cli;

/// <summary>
/// The agent CLI driven in-process with fake services: envelope shape, instance
/// resolution, mutation guards (--yes / --dry-run), secret redaction and the REPL.
/// Plan and manual E2E live in agent-harness/tests/TEST.md.
/// </summary>
public sealed class BlueStarCliTests
{
    private static GameInstance Instance(string name, uint appId = 1145360) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        AppId = appId,
        InstallPath = Path.Combine(Path.GetTempPath(), name),
        Status = InstanceStatus.Ready,
        TotalPlayTime = TimeSpan.FromHours(2.5),
    };

    private sealed class FakeInstances(params GameInstance[] seed) : IInstanceManager
    {
        public List<GameInstance> Items { get; } = [.. seed];
        public List<Guid> Deleted { get; } = [];
        public List<(Guid Source, string Name)> Cloned { get; } = [];
        public event EventHandler? InstancesChanged { add { } remove { } }

        public Task<IReadOnlyList<GameInstance>> GetAllAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<GameInstance>>(Items.ToList());

        public Task<GameInstance?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Items.FirstOrDefault(i => i.Id == id));

        public Task<GameInstance> CreateAsync(GameInstance instance, CancellationToken ct = default)
        {
            Items.Add(instance);
            return Task.FromResult(instance);
        }

        public Task<GameInstance> UpdateAsync(GameInstance instance, CancellationToken ct = default)
            => Task.FromResult(instance);

        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
        {
            Deleted.Add(id);
            return Task.FromResult(Items.RemoveAll(i => i.Id == id) > 0);
        }

        public Task<GameInstance> MoveInstanceAsync(
            Guid id, string newInstallPath, IProgress<double>? progress = null, CancellationToken ct = default)
        {
            var inst = Items.First(i => i.Id == id) with { InstallPath = newInstallPath };
            return Task.FromResult(inst);
        }

        public Task<GameInstance> CreateInstanceFromDepotAsync(
            uint appId, string instanceName, string depotPath,
            string? customInstancePath = null, InstanceDeployOptions? deployOptions = null,
            CancellationToken ct = default)
            => throw new NotImplementedException();

        public Task<GameInstance> CloneInstanceAsync(
            Guid sourceInstanceId, string newInstanceName, CancellationToken ct = default)
        {
            Cloned.Add((sourceInstanceId, newInstanceName));
            var source = Items.Single(i => i.Id == sourceInstanceId);
            var clone = source with { Id = Guid.NewGuid(), Name = newInstanceName };
            Items.Add(clone);
            return Task.FromResult(clone);
        }

        public string GetBaseDepotPath(uint appId) => Path.Combine(Path.GetTempPath(), appId.ToString());
    }

    private sealed class FakeLauncher : IGameLauncher
    {
        public List<Guid> Launched { get; } = [];
        public event EventHandler<(Guid InstanceId, bool IsRunning)>? RunningStateChanged { add { } remove { } }
        public event EventHandler<(Guid InstanceId, string LogLine)>? LogReceived { add { } remove { } }

        public Task<GameLaunchResult> LaunchAsync(
            GameInstance instance, Action<string>? onLog = null, CancellationToken ct = default)
        {
            Launched.Add(instance.Id);
            return Task.FromResult(new GameLaunchResult(true, "ok", 4242));
        }

        public Task<bool> KillAsync(Guid instanceId) => Task.FromResult(true);
        public bool IsRunning(Guid instanceId) => false;
        public int? GetProcessId(Guid instanceId) => null;
    }

    private static async Task<(int Exit, string Out, string Err)> Run(
        BlueStarCli cli, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await cli.RunAsync(args, stdout, stderr, new StringReader(""));
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public async Task InstancesList_Json_EnvelopeWithEveryInstance()
    {
        var cli = new BlueStarCli(
            new FakeInstances(Instance("Hades"), Instance("Hades II", 1145350)), new FakeLauncher());

        var (exit, stdout, _) = await Run(cli, "instances", "list", "--json");

        exit.Should().Be(0);
        var root = Json(stdout);
        root.GetProperty("ok").GetBoolean().Should().BeTrue();
        root.GetProperty("command").GetString().Should().Be("instances list");
        var data = root.GetProperty("data");
        data.GetProperty("count").GetInt32().Should().Be(2);
        data.GetProperty("instances")[0].GetProperty("name").GetString().Should().Be("Hades");
        data.GetProperty("instances")[0].GetProperty("status").GetString().Should().Be("Ready");
    }

    [Fact]
    public async Task InstancesList_Human_OneLinePerInstance()
    {
        var cli = new BlueStarCli(new FakeInstances(Instance("Hades")), new FakeLauncher());

        var (exit, stdout, _) = await Run(cli, "instances", "list");

        exit.Should().Be(0);
        stdout.Should().Contain("Hades").And.Contain("Ready");
    }

    [Fact]
    public async Task JsonFlag_AcceptedBeforeTheCommand()
    {
        var cli = new BlueStarCli(new FakeInstances(Instance("Hades")), new FakeLauncher());

        var (exit, stdout, _) = await Run(cli, "--json", "instances", "list");

        exit.Should().Be(0);
        Json(stdout).GetProperty("ok").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task InstancesShow_UniqueSubstringResolves()
    {
        var hades = Instance("Hades");
        var cli = new BlueStarCli(
            new FakeInstances(hades, Instance("Celeste", 504230)), new FakeLauncher());

        var (exit, stdout, _) = await Run(cli, "instances", "show", "had", "--json");

        exit.Should().Be(0);
        Json(stdout).GetProperty("data").GetProperty("id").GetString()
            .Should().Be(hades.Id.ToString());
    }

    [Fact]
    public async Task InstancesShow_AmbiguousName_ListsCandidates()
    {
        var cli = new BlueStarCli(
            new FakeInstances(Instance("Hades"), Instance("Hades II", 1145350)), new FakeLauncher());

        var (exit, _, stderr) = await Run(cli, "instances", "show", "hades", "--json");

        // "hades" is an exact name too, so use a substring that matches both.
        exit.Should().Be(0);
        stderr.Should().BeEmpty();

        var (exit2, _, stderr2) = await Run(cli, "instances", "show", "had", "--json");
        exit2.Should().Be(BlueStarCli.ExitNotFound);
        var error = Json(stderr2).GetProperty("error");
        error.GetProperty("code").GetString().Should().Be("ambiguous_instance");
        error.GetProperty("details").GetProperty("candidates").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task InstancesShow_Unknown_ExitNotFound()
    {
        var cli = new BlueStarCli(new FakeInstances(Instance("Hades")), new FakeLauncher());

        var (exit, _, stderr) = await Run(cli, "instances", "show", "nope", "--json");

        exit.Should().Be(BlueStarCli.ExitNotFound);
        Json(stderr).GetProperty("error").GetProperty("code").GetString()
            .Should().Be("instance_not_found");
    }

    [Fact]
    public async Task Doctor_Json_ReportsLibraryAndSteam()
    {
        var cli = new BlueStarCli(new FakeInstances(Instance("Hades")), new FakeLauncher());

        var (exit, stdout, _) = await Run(cli, "doctor", "--json");

        exit.Should().Be(0);
        var data = Json(stdout).GetProperty("data");
        data.GetProperty("instanceCount").GetInt32().Should().Be(1);
        data.TryGetProperty("steamInstalled", out _).Should().BeTrue();
    }

    [Fact]
    public async Task SettingsShow_NeverLeaksTheApiKey()
    {
        var dir = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "bluestar_cli_test_" + Guid.NewGuid().ToString("N")));
        try
        {
            var settings = new AppSettingsService(
                NullLogger<AppSettingsService>.Instance,
                Path.Combine(dir.FullName, "settings.json"));
            await settings.SetDefaultApiKeyAsync("sk-super-secret-value-1234567890");
            var cli = new BlueStarCli(
                new FakeInstances(), new FakeLauncher(), settings: settings);

            var (exit, stdout, _) = await Run(cli, "settings", "show", "--json");

            exit.Should().Be(0);
            stdout.Should().NotContain("sk-super-secret-value");
            Json(stdout).GetProperty("data").GetProperty("apiKeyConfigured")
                .GetBoolean().Should().BeTrue();
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Delete_WithoutYes_RefusesAndDeletesNothing()
    {
        var hades = Instance("Hades");
        var instances = new FakeInstances(hades);
        var cli = new BlueStarCli(instances, new FakeLauncher());

        var (exit, _, stderr) = await Run(cli, "instances", "delete", "Hades", "--json");

        exit.Should().Be(BlueStarCli.ExitUsage);
        Json(stderr).GetProperty("error").GetProperty("code").GetString()
            .Should().Be("confirmation_required");
        instances.Deleted.Should().BeEmpty();
    }

    [Fact]
    public async Task Delete_WithYes_DeletesExactlyThatInstance()
    {
        var hades = Instance("Hades");
        var instances = new FakeInstances(hades, Instance("Celeste", 504230));
        var cli = new BlueStarCli(instances, new FakeLauncher());

        var (exit, stdout, _) = await Run(cli, "instances", "delete", "Hades", "--yes", "--json");

        exit.Should().Be(0);
        Json(stdout).GetProperty("data").GetProperty("deleted").GetBoolean().Should().BeTrue();
        instances.Deleted.Should().Equal(hades.Id);
    }

    [Fact]
    public async Task Delete_DryRun_DeletesNothing()
    {
        var instances = new FakeInstances(Instance("Hades"));
        var cli = new BlueStarCli(instances, new FakeLauncher());

        var (exit, stdout, _) = await Run(
            cli, "instances", "delete", "Hades", "--yes", "--dry-run", "--json");

        exit.Should().Be(0);
        Json(stdout).GetProperty("data").GetProperty("dryRun").GetBoolean().Should().BeTrue();
        instances.Deleted.Should().BeEmpty();
    }

    [Fact]
    public async Task Clone_DryRun_ClonesNothing()
    {
        var instances = new FakeInstances(Instance("Hades"));
        var cli = new BlueStarCli(instances, new FakeLauncher());

        var (exit, stdout, _) = await Run(
            cli, "instances", "clone", "Hades", "--name", "Hades P2", "--dry-run", "--json");

        exit.Should().Be(0);
        Json(stdout).GetProperty("data").GetProperty("newName").GetString().Should().Be("Hades P2");
        instances.Cloned.Should().BeEmpty();
    }

    [Fact]
    public async Task Launch_DryRun_LaunchesNothing_RealRunLaunches()
    {
        var hades = Instance("Hades");
        var launcher = new FakeLauncher();
        var cli = new BlueStarCli(new FakeInstances(hades), launcher);

        var (dryExit, _, _) = await Run(cli, "instances", "launch", "Hades", "--dry-run", "--json");
        dryExit.Should().Be(0);
        launcher.Launched.Should().BeEmpty();

        var (exit, stdout, _) = await Run(cli, "instances", "launch", "Hades", "--json");
        exit.Should().Be(0);
        Json(stdout).GetProperty("data").GetProperty("processId").GetInt32().Should().Be(4242);
        launcher.Launched.Should().Equal(hades.Id);
    }

    [Fact]
    public async Task UnknownCommand_UsageExitWithJsonError()
    {
        var cli = new BlueStarCli(new FakeInstances(), new FakeLauncher());

        var (exit, _, stderr) = await Run(cli, "frobnicate", "everything", "--json");

        exit.Should().Be(BlueStarCli.ExitUsage);
        Json(stderr).GetProperty("error").GetProperty("code").GetString()
            .Should().Be("unknown_command");
    }

    [Fact]
    public async Task Repl_JsonToggleAndExit()
    {
        var cli = new BlueStarCli(new FakeInstances(Instance("Hades")), new FakeLauncher());
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var stdin = new StringReader("json on\ninstances list\nexit\ninstances list\n");

        var exit = await cli.RunAsync([], stdout, stderr, stdin, interactive: false);

        exit.Should().Be(0);
        var root = Json(stdout.ToString());
        root.GetProperty("command").GetString().Should().Be("instances list");
        // The line after exit never ran: exactly one JSON document was printed.
        stdout.ToString().Split("\"command\"").Should().HaveCount(2);
    }

    [Fact]
    public void Tokenize_HonoursQuotes()
    {
        BlueStarCli.Tokenize("instances show \"Hades II\" --json")
            .Should().Equal("instances", "show", "Hades II", "--json");
    }

    private sealed class FakeModManager : IModManager
    {
        public string Id => "generic";
        public string DisplayName => "Generic";
        public List<string> Uninstalled { get; } = [];
        public bool IsSupported(GameInstance instance) => true;
        public Task<IReadOnlyList<ModItem>> GetInstalledModsAsync(GameInstance instance, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ModItem>>(
                [new ModItem { Id = "mod1", Name = "Cool Mod", FilePath = "/mods/mod1.zip" }]);
        public Task<bool> InstallModAsync(GameInstance instance, string sourceFilePath, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<bool> UninstallModAsync(GameInstance instance, string modId, CancellationToken ct = default)
        {
            Uninstalled.Add(modId);
            return Task.FromResult(true);
        }
        public Task<bool> ToggleModAsync(GameInstance instance, string modId, bool isEnabled, CancellationToken ct = default)
            => Task.FromResult(true);
        public string GetModsDirectory(GameInstance instance) => "/mods";
    }

    private sealed class FakeModRegistry(IModManager manager) : IModManagerRegistry
    {
        public IModManager? GetManagerForInstance(GameInstance instance) => manager;
        public IReadOnlyList<IModManager> GetAllManagers() => [manager];
    }

    [Fact]
    public async Task ModsList_AndUninstallGuard()
    {
        var manager = new FakeModManager();
        var cli = new BlueStarCli(new FakeInstances(Instance("Hades")), new FakeLauncher(),
            modManagers: new FakeModRegistry(manager), blu: new FakeBlu(active: true));

        var (exit, stdout, _) = await Run(cli, "mods", "list", "Hades", "--json");
        exit.Should().Be(0);
        Json(stdout).GetProperty("data").GetProperty("mods")[0]
            .GetProperty("id").GetString().Should().Be("mod1");

        var (guardExit, _, stderr) = await Run(cli, "mods", "uninstall", "Hades", "mod1", "--json");
        guardExit.Should().Be(BlueStarCli.ExitUsage);
        Json(stderr).GetProperty("error").GetProperty("code").GetString()
            .Should().Be("confirmation_required");
        manager.Uninstalled.Should().BeEmpty();

        var (okExit, _, _) = await Run(cli, "mods", "uninstall", "Hades", "mod1", "--yes", "--json");
        okExit.Should().Be(0);
        manager.Uninstalled.Should().Equal("mod1");
    }

    [Fact]
    public async Task InstancesUpdate_DryRun_ChangesNothing()
    {
        var instances = new FakeInstances(Instance("Hades"));
        var cli = new BlueStarCli(instances, new FakeLauncher());

        var (exit, stdout, _) = await Run(
            cli, "instances", "update", "Hades", "--name", "Hades GOTY", "--dry-run", "--json");

        exit.Should().Be(0);
        Json(stdout).GetProperty("data").GetProperty("dryRun").GetBoolean().Should().BeTrue();
        instances.Items[0].Name.Should().Be("Hades");
    }

    [Fact]
    public async Task SettingsSet_WhitelistOnly_SecretsRejected()
    {
        var dir = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "bluestar_cli_test_" + Guid.NewGuid().ToString("N")));
        try
        {
            var settings = new AppSettingsService(
                NullLogger<AppSettingsService>.Instance,
                Path.Combine(dir.FullName, "settings.json"));
            var cli = new BlueStarCli(new FakeInstances(), new FakeLauncher(), settings: settings);

            var (exit, _, _) = await Run(cli, "settings", "set", "language", "es", "--json");
            exit.Should().Be(0);
            settings.Language.Should().Be("es");

            var (badExit, _, stderr) = await Run(
                cli, "settings", "set", "api-key", "sk-whatever", "--json");
            badExit.Should().Be(BlueStarCli.ExitUsage);
            Json(stderr).GetProperty("error").GetProperty("code").GetString()
                .Should().Be("unknown_setting");
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task DownloadsList_WithoutService_StructuredUnavailable()
    {
        var cli = new BlueStarCli(new FakeInstances(), new FakeLauncher());

        var (exit, _, stderr) = await Run(cli, "downloads", "list", "--json");

        exit.Should().Be(BlueStarCli.ExitError);
        Json(stderr).GetProperty("error").GetProperty("code").GetString()
            .Should().Be("unavailable");
    }

    private sealed class FakeBlu(bool active) : IBluMembership
    {
        public BluMembershipInfo GetCurrent() => new(
            active ? BluMembershipState.Active : BluMembershipState.None,
            active ? DateTimeOffset.UtcNow.AddDays(30) : null);
    }

    [Fact]
    public async Task Mods_WithoutBlu_AreLocked()
    {
        var cli = new BlueStarCli(new FakeInstances(Instance("Hades")), new FakeLauncher(),
            modManagers: new FakeModRegistry(new FakeModManager()), blu: new FakeBlu(active: false));

        var (exit, _, stderr) = await Run(cli, "mods", "list", "Hades", "--json");

        exit.Should().Be(BlueStarCli.ExitError);
        Json(stderr).GetProperty("error").GetProperty("code").GetString()
            .Should().Be("blu_required");
    }
}
