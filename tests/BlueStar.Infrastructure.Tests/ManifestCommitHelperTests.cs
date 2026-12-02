using System;
using System.IO;
using BlueStar.Infrastructure.Downloader;
using FluentAssertions;
using Xunit;

namespace BlueStar.Infrastructure.Tests;

public sealed class ManifestCommitHelperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bs_mf_" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void CommitStagedManifests_CommitsEveryDepot_EvenWhenOneFileIsLocked()
    {
        // Arrange
        var work = Path.Combine(_root, "work");
        var dest = Path.Combine(_root, "dest");
        Directory.CreateDirectory(work);
        for (uint i = 1; i <= 5; i++) File.WriteAllText(Path.Combine(work, $"{i}_{i * 1000}.manifest"), "x");
        using var lockStream = new FileStream(Path.Combine(work, "3_3000.manifest"), FileMode.Open, FileAccess.Read, FileShare.None);

        // Act
        var committed = ManifestCommitHelper.CommitStagedManifests(work, dest);

        // Assert: the locked depot fails alone, the other four are still committed
        committed.Should().HaveCount(4).And.NotContainKey(3u);
        Directory.GetFiles(dest, "*.manifest").Should().HaveCount(4);
    }

    [Fact]
    public void MergeManifestMap_KeepsExistingAndFillsLatestDepotsFromDisk()
    {
        var existing = new System.Collections.Generic.Dictionary<uint, ulong> { [1] = 11, [9] = 99 };
        var committed = new System.Collections.Generic.Dictionary<uint, ulong> { [2] = 22, [3] = 33 };

        var map = ManifestCommitHelper.MergeManifestMap(existing, [(1u, 12UL), (2u, 0UL), (3u, 0UL)], committed);

        map.Should().BeEquivalentTo(new System.Collections.Generic.Dictionary<uint, ulong> { [1] = 12, [2] = 22, [3] = 33, [9] = 99 });
    }
}
