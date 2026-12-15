using Microsoft.Extensions.Logging;

namespace BlueStar.Infrastructure.Downloader;

/// <summary>
/// Exact depot sizes read from the .manifest itself: installed (uncompressed) bytes and
/// download (compressed chunk) bytes. Depot metadata from archives/lua scripts is often
/// stale or mixes the two, which made the UI promise e.g. 15 GB and then download 33 GB.
/// </summary>
public static class ManifestSizeCalculator
{
    public sealed record ManifestSizes(long InstalledBytes, long DownloadBytes, int FileCount, int ChunkCount);

    public static ManifestSizes? TryCalculate(string? manifestFilePath, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(manifestFilePath) || !File.Exists(manifestFilePath))
            return null;
        try
        {
            var manifest = SteamKit2.DepotManifest.LoadFromFile(manifestFilePath);
            if (manifest?.Files == null) return null;
            long installed = 0, download = 0;
            var chunks = 0;
            foreach (var file in manifest.Files)
            {
                installed += (long)file.TotalSize;
                if (file.Chunks == null) continue;
                foreach (var chunk in file.Chunks)
                {
                    download += (long)chunk.CompressedLength;
                    chunks++;
                }
            }
            return new ManifestSizes(installed, download, manifest.Files.Count, chunks);
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Could not parse manifest {Path} for exact sizes", manifestFilePath);
            return null;
        }
    }
}
