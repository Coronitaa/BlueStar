using BlueStar.Core.Interfaces;
using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public class DownloadQueueManagerTests
{
    [Fact]
    public async Task DownloadCompletion_UpdatesDepotIsDownloadedAndDlcIsInstalled()
    {
        // Arrange
        var instanceId = Guid.NewGuid();
        var baseDepot1 = new DepotInfo { DepotId = 101, Name = "Base Depot 1", IsDownloaded = false };
        var baseDepot2 = new DepotInfo { DepotId = 102, Name = "Base Depot 2", IsDownloaded = false };
        var dlcDepot = new DepotInfo { DepotId = 103, Name = "DLC Depot", IsDownloaded = false };

        var dlc = new DlcInfo
        {
            AppId = 5001,
            Name = "DLC 1",
            Depots = [dlcDepot],
            IsInstalled = false
        };

        var fullInstance = new GameInstance
        {
            Id = instanceId,
            Name = "Test Game",
            AppId = 1000,
            InstallPath = @"C:\Games\Test",
            Status = InstanceStatus.NotInstalled,
            Depots = [baseDepot1, baseDepot2],
            Dlcs = [dlc]
        };

        GameInstance? updatedStoredInstance = null;

        var mockInstanceManager = new Mock<IInstanceManager>();
        mockInstanceManager
            .Setup(m => m.GetByIdAsync(instanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fullInstance);

        mockInstanceManager
            .Setup(m => m.UpdateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
            .Callback<GameInstance, CancellationToken>((inst, _) => updatedStoredInstance = inst)
            .ReturnsAsync((GameInstance inst, CancellationToken _) => inst);

        var mockDownloadProvider = new Mock<IDownloadProvider>();
        mockDownloadProvider
            .Setup(p => p.DownloadAsync(It.IsAny<GameInstance>(), It.IsAny<IProgress<DownloadProgress>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var queueManager = new DownloadQueueManager(
            mockDownloadProvider.Object,
            NullLogger<DownloadQueueManager>.Instance,
            mockInstanceManager.Object);

        // Act - Download baseDepot1 and dlcDepot
        var downloadInstance = fullInstance with
        {
            Depots = [baseDepot1, dlcDepot]
        };

        await queueManager.StartDownloadAsync(downloadInstance);

        // Assert
        updatedStoredInstance.Should().NotBeNull();
        updatedStoredInstance!.Status.Should().Be(InstanceStatus.Ready);

        // baseDepot1 should be downloaded, baseDepot2 should not
        updatedStoredInstance.Depots.Should().HaveCount(2);
        updatedStoredInstance.Depots.First(d => d.DepotId == 101).IsDownloaded.Should().BeTrue();
        updatedStoredInstance.Depots.First(d => d.DepotId == 102).IsDownloaded.Should().BeFalse();

        // DLC depot was downloaded, so DLC IsInstalled should be true
        updatedStoredInstance.Dlcs.Should().HaveCount(1);
        var updatedDlc = updatedStoredInstance.Dlcs[0];
        updatedDlc.IsInstalled.Should().BeTrue();
        updatedDlc.Depots[0].IsDownloaded.Should().BeTrue();
    }

    [Fact]
    public async Task Reinstall_ResetsExistingCompletedJob_AndStartsDownloadFresh()
    {
        // Arrange
        var instanceId = Guid.NewGuid();
        var depot = new DepotInfo { DepotId = 101, Name = "Base Depot", IsDownloaded = true, SizeBytes = 1000 };

        var instance = new GameInstance
        {
            Id = instanceId,
            Name = "Test Game",
            AppId = 1000,
            InstallPath = @"C:\Games\Test",
            Status = InstanceStatus.Ready,
            Depots = [depot]
        };

        var mockInstanceManager = new Mock<IInstanceManager>();
        mockInstanceManager
            .Setup(m => m.GetByIdAsync(instanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(instance);

        mockInstanceManager
            .Setup(m => m.UpdateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameInstance inst, CancellationToken _) => inst);

        int downloadCallCount = 0;

        var mockDownloadProvider = new Mock<IDownloadProvider>();
        mockDownloadProvider
            .Setup(p => p.DownloadAsync(It.IsAny<GameInstance>(), It.IsAny<IProgress<DownloadProgress>>(), It.IsAny<CancellationToken>()))
            .Returns<GameInstance, IProgress<DownloadProgress>, CancellationToken>((_, progress, _) =>
            {
                downloadCallCount++;
                progress?.Report(new DownloadProgress
                {
                    Percentage = 50,
                    DownloadedBytes = 500,
                    TotalBytes = 1000
                });
                return Task.CompletedTask;
            });

        var queueManager = new DownloadQueueManager(
            mockDownloadProvider.Object,
            NullLogger<DownloadQueueManager>.Instance,
            mockInstanceManager.Object);

        // First download run
        await queueManager.StartDownloadAsync(instance);
        downloadCallCount.Should().Be(1);

        var log = queueManager.HistoryLog.First(h => h.Instance?.Id == instanceId);
        log.Status.Should().Be(DownloadJobStatus.Completed);

        // Reinstallation run
        var reinstallTask = queueManager.StartDownloadAsync(instance);
        await reinstallTask;

        // Assert
        downloadCallCount.Should().Be(2);
        queueManager.HistoryLog.Last(h => h.Instance?.Id == instanceId).Status.Should().Be(DownloadJobStatus.Completed);
    }

    [Fact]
    public void HistoryPersistence_SavesAndLoadsHistory_WithInstanceResolution()
    {
        var instanceId = Guid.NewGuid();
        var instance = new GameInstance
        {
            Id = instanceId,
            Name = "History Test Game",
            AppId = 4000,
            InstallPath = @"C:\Games\HistoryTest",
            Status = InstanceStatus.Ready
        };

        var mockInstanceManager = new Mock<IInstanceManager>();
        mockInstanceManager
            .Setup(m => m.GetByIdAsync(instanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(instance);

        var mockDownloadProvider = new Mock<IDownloadProvider>();

        var historyFilePath = Path.Combine(
            Path.GetTempPath(),
            $"bluestar_history_test_{Guid.NewGuid():N}.json");

        try
        {
            if (File.Exists(historyFilePath)) File.Delete(historyFilePath);

            var queueManager = new DownloadQueueManager(
                mockDownloadProvider.Object,
                NullLogger<DownloadQueueManager>.Instance,
                mockInstanceManager.Object,
                historyFilePath: historyFilePath);

            queueManager.HistoryLog.Add(new DownloadLogEntry
            {
                GameName = "History Test Game " + instanceId,
                Status = DownloadJobStatus.Completed,
                Message = "Installed nicely",
                InstanceId = instanceId,
                Instance = instance,
                Timestamp = DateTimeOffset.UtcNow
            });

            // Save manually to test serialization
            queueManager.SaveHistory();

            File.Exists(historyFilePath).Should().BeTrue();

            // Create new queue manager which loads history on construction
            var newQueueManager = new DownloadQueueManager(
                mockDownloadProvider.Object,
                NullLogger<DownloadQueueManager>.Instance,
                mockInstanceManager.Object,
                historyFilePath: historyFilePath);

            newQueueManager.HistoryLog.Should().NotBeEmpty();
            var entry = newQueueManager.HistoryLog.First(e => e.GameName == "History Test Game " + instanceId);
            entry.Status.Should().Be(DownloadJobStatus.Completed);
            entry.InstanceId.Should().Be(instanceId);
            entry.Instance.Should().NotBeNull();
            entry.Instance!.Name.Should().Be("History Test Game");
        }
        finally
        {
            try { if (File.Exists(historyFilePath)) File.Delete(historyFilePath); } catch { }
        }
    }

    [Fact]
    public async Task CancelAsync_WhenUpdateWasInProgress_RevertsInstanceAndBuildHistory()
    {
        var instanceId = Guid.NewGuid();
        var oldManifestId = 111111UL;
        var newManifestId = 999999UL;

        var prevSnapshot = new InstalledBuildSnapshot
        {
            BuildId = "PreviousBuild",
            BranchName = "public",
            ManifestMap = new Dictionary<uint, ulong> { [501] = oldManifestId }
        };

        var instanceBeingUpdated = new GameInstance
        {
            Id = instanceId,
            Name = "Updating Game",
            AppId = 500,
            InstallPath = @"C:\Games\UpdatingGame",
            Status = InstanceStatus.Downloading,
            AwaitingPostUpdateRedeploy = true,
            Depots = [new DepotInfo { DepotId = 501, ManifestId = newManifestId, IsDownloaded = false }],
            InstalledManifestMap = new Dictionary<uint, ulong> { [501] = newManifestId },
            BuildHistory = [prevSnapshot]
        };

        GameInstance? updatedInstance = null;

        var mockInstanceManager = new Mock<IInstanceManager>();
        mockInstanceManager
            .Setup(m => m.GetByIdAsync(instanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(instanceBeingUpdated);

        mockInstanceManager
            .Setup(m => m.UpdateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
            .Callback<GameInstance, CancellationToken>((inst, _) => updatedInstance = inst)
            .ReturnsAsync((GameInstance inst, CancellationToken _) => inst);

        var mockDownloadProvider = new Mock<IDownloadProvider>();
        mockDownloadProvider
            .Setup(p => p.CancelAsync(instanceId))
            .Returns(Task.CompletedTask);

        var queueManager = new DownloadQueueManager(
            mockDownloadProvider.Object,
            NullLogger<DownloadQueueManager>.Instance,
            mockInstanceManager.Object);

        // Cancel
        await queueManager.CancelAsync(instanceId);

        // Allow async revert task to complete
        await Task.Delay(300);

        updatedInstance.Should().NotBeNull();
        updatedInstance!.Status.Should().Be(InstanceStatus.Ready);
        updatedInstance.AwaitingPostUpdateRedeploy.Should().BeFalse();
        updatedInstance.Depots.Should().HaveCount(1);
        updatedInstance.Depots[0].ManifestId.Should().Be(oldManifestId);
        updatedInstance.Depots[0].IsDownloaded.Should().BeTrue();
        updatedInstance.InstalledManifestMap[501].Should().Be(oldManifestId);
        updatedInstance.BuildHistory.Should().BeEmpty(); // unapplied BuildHistory[0] removed!
    }

    [Fact]
    public async Task CancelAsync_WhenNotInstalledWithNoRestoredDepots_KeepsNotInstalledStatus()
    {
        var instanceId = Guid.NewGuid();
        var freshInstance = new GameInstance
        {
            Id = instanceId,
            Name = "Fresh Canceled Game",
            AppId = 502,
            InstallPath = Path.Combine(Path.GetTempPath(), "BlueStar_Revert_" + instanceId.ToString("N")),
            Status = InstanceStatus.NotInstalled,
            Depots = [new DepotInfo { DepotId = 503, ManifestId = 0, IsDownloaded = false }]
        };

        GameInstance? updatedInstance = null;
        var mockInstanceManager = new Mock<IInstanceManager>();
        mockInstanceManager
            .Setup(m => m.GetByIdAsync(instanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(freshInstance);
        mockInstanceManager
            .Setup(m => m.UpdateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
            .Callback<GameInstance, CancellationToken>((inst, _) => updatedInstance = inst)
            .ReturnsAsync((GameInstance inst, CancellationToken _) => inst);

        var mockDownloadProvider = new Mock<IDownloadProvider>();
        mockDownloadProvider.Setup(p => p.CancelAsync(instanceId)).Returns(Task.CompletedTask);

        var queueManager = new DownloadQueueManager(
            mockDownloadProvider.Object,
            NullLogger<DownloadQueueManager>.Instance,
            mockInstanceManager.Object);

        await queueManager.CancelAsync(instanceId);

        updatedInstance.Should().NotBeNull();
        updatedInstance!.Status.Should().Be(InstanceStatus.NotInstalled);
    }

    [Fact]
    public void CommitAndCleanStagedManifests_CommitsFromBothDirsBeforeDeletingWorkingDir()
    {
        var root = Path.Combine(Path.GetTempPath(), "BlueStar_CommitClean_" + Guid.NewGuid().ToString("N"));
        var workDir = Path.Combine(root, "work");
        var stagingDir = Path.Combine(root, "game", ".DepotDownloader");
        var destDir = Path.Combine(root, "manifests");
        try
        {
            Directory.CreateDirectory(workDir);
            Directory.CreateDirectory(stagingDir);
            File.WriteAllBytes(Path.Combine(workDir, "1001_2002.manifest"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(stagingDir, "1002_3003.manifest"), new byte[] { 5, 6, 7, 8 });

            var committed = ManifestCommitHelper.CommitAndCleanStagedManifests(
                workDir, destDir, stagingDir, deleteWorkingDir: true, NullLogger.Instance);

            committed.Should().ContainKey(1001u).WhoseValue.Should().Be(2002UL);
            committed.Should().ContainKey(1002u).WhoseValue.Should().Be(3003UL);
            File.Exists(Path.Combine(destDir, "1001_2002.manifest")).Should().BeTrue();
            File.Exists(Path.Combine(destDir, "1002_3003.manifest")).Should().BeTrue();
            Directory.Exists(workDir).Should().BeFalse();
            Directory.Exists(stagingDir).Should().BeTrue();
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PauseThenImmediateResume_DoesNotCancelOrRevertResumedDownload()
    {
        var instanceId = Guid.NewGuid();
        var instance = new GameInstance
        {
            Id = instanceId,
            Name = "Quick Resume Game",
            AppId = 505,
            InstallPath = Path.Combine(Path.GetTempPath(), "BlueStar_QuickResume_" + instanceId.ToString("N")),
            Status = InstanceStatus.NotInstalled,
            Depots = [new DepotInfo { DepotId = 506, ManifestId = 777UL, SizeBytes = 1024 }]
        };

        var firstRunStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowSecondRunFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int runCount = 0;

        var mockDownloadProvider = new Mock<IDownloadProvider>();
        mockDownloadProvider
            .Setup(p => p.DownloadAsync(It.IsAny<GameInstance>(), It.IsAny<IProgress<DownloadProgress>>(), It.IsAny<CancellationToken>()))
            .Returns<GameInstance, IProgress<DownloadProgress>, CancellationToken>(async (_, _, ct) =>
            {
                var attempt = Interlocked.Increment(ref runCount);
                if (attempt == 1)
                {
                    firstRunStarted.TrySetResult();
                    await Task.Delay(Timeout.Infinite, ct);
                }
                else
                {
                    await allowSecondRunFinish.Task.WaitAsync(ct);
                }
            });

        var mockInstanceManager = new Mock<IInstanceManager>();
        mockInstanceManager
            .Setup(m => m.GetByIdAsync(instanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(instance);
        mockInstanceManager
            .Setup(m => m.UpdateAsync(It.IsAny<GameInstance>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameInstance inst, CancellationToken _) => inst);

        var queueManager = new DownloadQueueManager(
            mockDownloadProvider.Object,
            NullLogger<DownloadQueueManager>.Instance,
            mockInstanceManager.Object);

        var run1Task = queueManager.StartDownloadAsync(instance);
        await firstRunStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await queueManager.PauseAsync(instanceId);
        var resumeTask = queueManager.ResumeAsync(instanceId);

        // Give run1 teardown time to race if broken
        await Task.Delay(100);
        mockDownloadProvider.Verify(p => p.CancelAsync(instanceId), Times.Never);

        var job = queueManager.Queue.Single(q => q.Instance.Id == instanceId);
        job.JobStatus.Should().NotBe(DownloadJobStatus.Canceled);

        allowSecondRunFinish.TrySetResult();
        await Task.WhenAll(run1Task, resumeTask).WaitAsync(TimeSpan.FromSeconds(5));

        job.JobStatus.Should().Be(DownloadJobStatus.Completed);
    }
}

