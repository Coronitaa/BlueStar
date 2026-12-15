using BlueStar.Core.Models;
using BlueStar.Infrastructure.Downloader;
using FluentAssertions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public class DownloadPhaseTests
{
    private static DownloadJobItem Job(string phase) => new()
    {
        Instance = new GameInstance { Name = "Game", InstallPath = "/tmp/game" },
        JobStatus = DownloadJobStatus.Downloading,
        Phase = phase,
        SpeedBytesPerSec = 2 * 1024 * 1024,
    };

    [Fact]
    public void OperationLabel_Validating() => AssertPhase("Validating", "Verifying", true);

    [Fact]
    public void OperationLabel_Installing() => AssertPhase("Installing", "Installing", true);

    [Fact]
    public void OperationLabel_Manifests() => AssertPhase("Manifests", "Fetching manifests", true);

    [Fact]
    public void OperationLabel_DownloadingShowsSpeed() => AssertPhase("Downloading", "2.0 MB/s", false);

    private static void AssertPhase(string phase, string label, bool nonDownload)
    {
        var job = Job(phase);
        job.OperationPhase.Should().Be(phase);
        job.OperationLabel.Should().Be(label);
        job.IsNonDownloadOperation.Should().Be(nonDownload);
    }

    [Fact]
    public void ManifestSizeCalculator_MissingFile_ReturnsNull()
    {
        ManifestSizeCalculator.TryCalculate("/tmp/does-not-exist-12345.manifest").Should().BeNull();
        ManifestSizeCalculator.TryCalculate(null).Should().BeNull();
    }
}
