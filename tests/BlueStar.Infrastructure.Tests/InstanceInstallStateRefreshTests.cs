using BlueStar.Core.Models;
using BlueStar.Infrastructure.Instance;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

// Regression: finishing an installation left the instance showing "Install" until the
// app restarted. GameInstance is an immutable snapshot, so every view depends on
// InstancesChanged to swap in the persisted Ready record. A throwing subscriber used
// to cut the multicast chain (and double-release the manager lock), so later views
// never learned the new state; a stale pre-install snapshot could also overwrite the
// persisted Ready state on its next UpdateAsync.
public sealed class InstanceInstallStateRefreshTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bs-install-state-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private InstanceManager NewManager() =>
        new(NullLogger<InstanceManager>.Instance,
            rootPath: Path.Combine(_root, "instances"),
            depotsRootPath: Path.Combine(_root, "depots"));

    [Fact]
    public async Task UpdateAsync_ToReady_NotifiesEverySubscriber_EvenIfOneThrows()
    {
        var manager = NewManager();
        var created = await manager.CreateAsync(new GameInstance
        {
            Name = "Game",
            InstallPath = Path.Combine(_root, "game"),
            Status = InstanceStatus.NotInstalled,
            Depots = [new DepotInfo { DepotId = 10, IsDownloaded = false }]
        });

        var observed = new List<InstanceStatus>();
        manager.InstancesChanged += (_, _) => throw new InvalidOperationException("broken view");
        manager.InstancesChanged += (_, _) =>
        {
            // Views re-read the persisted record when notified.
            var current = manager.GetByIdAsync(created.Id).GetAwaiter().GetResult();
            if (current != null) observed.Add(current.Status);
        };

        var ready = created with
        {
            Status = InstanceStatus.Ready,
            Depots = [new DepotInfo { DepotId = 10, IsDownloaded = true }],
            InstalledManifestMap = new Dictionary<uint, ulong> { [10] = 123 }
        };

        var updated = await manager.UpdateAsync(ready);

        updated.Status.Should().Be(InstanceStatus.Ready);
        observed.Should().ContainSingle().Which.Should().Be(InstanceStatus.Ready);

        // The lock must still be usable (no double-release / SemaphoreFullException).
        (await manager.GetAllAsync()).Should().ContainSingle()
            .Which.Status.Should().Be(InstanceStatus.Ready);
    }

    [Fact]
    public async Task UpdateAsync_WithStalePreInstallSnapshot_DoesNotDowngradeReady()
    {
        var manager = NewManager();
        var stale = await manager.CreateAsync(new GameInstance
        {
            Name = "Game",
            InstallPath = Path.Combine(_root, "game"),
            Status = InstanceStatus.NotInstalled,
            Depots = [new DepotInfo { DepotId = 10, IsDownloaded = false }]
        });

        await manager.UpdateAsync(stale with
        {
            Status = InstanceStatus.Ready,
            Depots = [new DepotInfo { DepotId = 10, IsDownloaded = true }],
            InstalledManifestMap = new Dictionary<uint, ulong> { [10] = 123 }
        });

        // A view still holding the pre-install snapshot saves an unrelated change.
        var saved = await manager.UpdateAsync(stale with { Name = "Game renamed" });

        saved.Status.Should().Be(InstanceStatus.Ready);
        saved.Depots.Should().ContainSingle().Which.IsDownloaded.Should().BeTrue();
        (await manager.GetByIdAsync(stale.Id))!.Status.Should().Be(InstanceStatus.Ready);
    }
}
