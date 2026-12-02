using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Downloader;

/// <summary>
/// Moves the manifests staged by a download (<c>{depotId}_{manifestId}.manifest</c>) into the
/// instance manifest folder. Each file is committed on its own so one locked or failing file
/// can no longer abort the commit of the remaining depots.
/// </summary>
public static partial class ManifestCommitHelper
{
    [GeneratedRegex(@"^(\d+)_(\d+)\.manifest$")]
    private static partial Regex ManifestNameRegex();

    /// <summary>
    /// Copies every staged manifest from <paramref name="workingDir"/> and optional
    /// <paramref name="secondaryDepotDir"/> to <paramref name="destDir"/>, returning the
    /// depot to manifest map of committed files, and optionally deletes <paramref name="workingDir"/>
    /// afterward so staging data never wipes manifests before commit completes.
    /// </summary>
    public static IReadOnlyDictionary<uint, ulong> CommitAndCleanStagedManifests(
        string workingDir,
        string destDir,
        string? secondaryDepotDir = null,
        bool deleteWorkingDir = false,
        ILogger? logger = null)
    {
        var committed = CommitStagedManifests(workingDir, destDir, logger);

        if (!string.IsNullOrWhiteSpace(secondaryDepotDir) && Directory.Exists(secondaryDepotDir))
        {
            var merged = new Dictionary<uint, ulong>(committed);
            var secondaryCommitted = CommitStagedManifests(secondaryDepotDir, destDir, logger);
            foreach (var (depotId, manifestId) in secondaryCommitted)
            {
                if (!merged.ContainsKey(depotId) && manifestId > 0)
                {
                    merged[depotId] = manifestId;
                }
            }
            committed = merged;
        }

        if (deleteWorkingDir && !string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir))
        {
            try
            {
                Directory.Delete(workingDir, recursive: true);
            }
            catch (Exception ex)
            {
                logger?.LogDebug(ex, "Failed to delete depot staging directory {WorkingDir} after commit", workingDir);
            }
        }

        return committed;
    }

    /// <summary>
    /// Copies every staged manifest to <paramref name="destDir"/> and returns the depot to manifest
    /// map of the files that were committed (newest staged file wins per depot).
    /// </summary>
    public static IReadOnlyDictionary<uint, ulong> CommitStagedManifests(
        string workingDir, string destDir, ILogger? logger = null)
    {
        var committed = new Dictionary<uint, ulong>();
        Directory.CreateDirectory(destDir);
        if (!Directory.Exists(workingDir)) return committed;

        var staged = Directory.GetFiles(workingDir, "*.manifest")
            .OrderBy(f => File.GetLastWriteTimeUtc(f));

        foreach (var file in staged)
        {
            try
            {
                var name = Path.GetFileName(file);
                File.Copy(file, Path.Combine(destDir, name), overwrite: true);

                var m = ManifestNameRegex().Match(name);
                if (m.Success && uint.TryParse(m.Groups[1].Value, out var depotId) &&
                    ulong.TryParse(m.Groups[2].Value, out var manifestId) && manifestId > 0)
                {
                    committed[depotId] = manifestId;
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to commit staged manifest {File}", file);
            }
        }

        return committed;
    }

    /// <summary>
    /// Merges manifest ids per depot into <paramref name="existing"/>: ids declared by the plan win,
    /// depots planned without a manifest id (0 = latest) take the one committed from disk.
    /// </summary>
    public static Dictionary<uint, ulong> MergeManifestMap(
        IReadOnlyDictionary<uint, ulong> existing,
        IEnumerable<(uint DepotId, ulong ManifestId)> planned,
        IReadOnlyDictionary<uint, ulong> committed)
    {
        var map = new Dictionary<uint, ulong>(existing);
        foreach (var (depotId, manifestId) in planned)
        {
            if (manifestId > 0) map[depotId] = manifestId;
            else if (committed.TryGetValue(depotId, out var diskId)) map[depotId] = diskId;
        }
        return map;
    }
}
