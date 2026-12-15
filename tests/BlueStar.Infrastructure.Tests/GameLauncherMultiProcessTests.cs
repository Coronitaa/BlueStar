using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Launcher;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class GameLauncherMultiProcessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bluestar_launch_test_" + Guid.NewGuid().ToString("N"));

    public GameLauncherMultiProcessTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static string SleepExe() => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.SystemDirectory, "cmd.exe")
        : "/bin/sleep";

    private static string SleepArgs(int seconds) => OperatingSystem.IsWindows()
        ? $"/c powershell -NoProfile -Command \"Start-Sleep -Milliseconds {seconds * 1000}\""
        : seconds.ToString();

    [Fact]
    public async Task LaunchAsync_AllowMultipleInstances_TracksConcurrentProcessesAndCountsPlaytimeOnce()
    {
        var baseTime = TimeSpan.FromMinutes(10);
        var current = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "MultiGame",
            InstallPath = _root,
            ExecutablePath = SleepExe(),
            LaunchArguments = SleepArgs(2),
            TotalPlayTime = baseTime,
            Status = InstanceStatus.Ready
        };

        var mockManager = new Mock<IInstanceManager>();
        mockManager.Setup(m => m.GetByIdAsync(current.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current);
        mockManager.Setup(m => m.UpdateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameInstance updated, CancellationToken _) =>
            {
                current = updated;
                return updated;
            });

        using var launcher = new GameLauncherService(NullLogger<GameLauncherService>.Instance, mockManager.Object);

        var exitedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runningEvents = 0;
        var stopEvents = 0;
        launcher.RunningStateChanged += (_, e) =>
        {
            if (e.InstanceId != current.Id) return;
            if (e.IsRunning) Interlocked.Increment(ref runningEvents);
            else
            {
                Interlocked.Increment(ref stopEvents);
                exitedTcs.TrySetResult();
            }
        };

        var first = await launcher.LaunchAsync(current);
        first.Success.Should().BeTrue(first.Message);
        launcher.IsRunning(current.Id).Should().BeTrue();

        // Standard single-instance launch must still refuse while running.
        var duplicateSingle = await launcher.LaunchAsync(current);
        duplicateSingle.Success.Should().BeFalse();

        // Launch a second concurrent window (staggered by ~400ms).
        await Task.Delay(400);
        var second = await launcher.LaunchAsync(current, allowMultipleInstances: true);
        second.Success.Should().BeTrue(second.Message);
        second.ProcessId.Should().NotBeNull();
        second.ProcessId.Should().NotBe(first.ProcessId);

        // Terminate both concurrently and wait for finalization.
        var killed = await launcher.KillAsync(current.Id);
        killed.Should().BeTrue();
        await exitedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        launcher.IsRunning(current.Id).Should().BeFalse();
        runningEvents.Should().Be(1);
        stopEvents.Should().Be(1);
        current.Status.Should().Be(InstanceStatus.Ready);
        current.TotalPlayTime.Should().BeGreaterThanOrEqualTo(baseTime);
        // Wall-clock duration for a ~0.5s session must never double-count into multiple seconds.
        (current.TotalPlayTime - baseTime).Should().BeLessThan(TimeSpan.FromSeconds(5));
    }
    [Fact]
    public async Task LaunchAsync_LauncherStubExits_SessionSurvivesUntilSuccessorGameExits()
    {
        if (OperatingSystem.IsWindows())
            return; // Shell-script launcher stub; the handoff logic itself is platform-neutral.

        // A launcher that spawns the real game (here: sleep, outside the install root and not a
        // child we track) and immediately exits, like a Microsoft Store gamelaunchhelper handoff.
        var launcherExe = Path.Combine(_root, "launcher");
        File.WriteAllText(launcherExe, "#!/bin/sh\n/bin/sleep 3 &\nexit 0\n");
        File.SetUnixFileMode(launcherExe, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        // The known game executable name BlueStar should adopt when it appears.
        File.WriteAllText(Path.Combine(_root, "sleep.exe"), "dummy");

        var current = new GameInstance
        {
            Id = Guid.NewGuid(),
            Name = "LauncherGame",
            InstallPath = _root,
            ExecutablePath = launcherExe,
            Status = InstanceStatus.Ready
        };

        var mockManager = new Mock<IInstanceManager>();
        mockManager.Setup(m => m.GetByIdAsync(current.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current);
        mockManager.Setup(m => m.UpdateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameInstance updated, CancellationToken _) =>
            {
                current = updated;
                return updated;
            });

        using var launcher = new GameLauncherService(NullLogger<GameLauncherService>.Instance, mockManager.Object);
        var exitedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        launcher.RunningStateChanged += (_, e) =>
        {
            if (e.InstanceId == current.Id && !e.IsRunning)
                exitedTcs.TrySetResult();
        };

        var started = DateTimeOffset.UtcNow;
        var result = await launcher.LaunchAsync(current);
        result.Success.Should().BeTrue(result.Message);

        // The stub exits almost immediately; the session must still be running (this is what keeps
        // a headless Steam shortcut alive) and must not end until the successor game exits.
        await Task.Delay(1200);
        launcher.IsRunning(current.Id).Should().BeTrue("the successor game is still running");
        exitedTcs.Task.IsCompleted.Should().BeFalse();

        await exitedTcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
        launcher.IsRunning(current.Id).Should().BeFalse();
        (DateTimeOffset.UtcNow - started).Should().BeGreaterThan(TimeSpan.FromSeconds(2.5));
        current.TotalPlayTime.Should().BeGreaterThan(TimeSpan.FromSeconds(2));
    }
}
