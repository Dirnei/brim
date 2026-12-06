using System.Runtime.Versioning;

namespace Brim.Core.Ntfs;

/// <summary>Scans a volume by reading its file table instead of walking its directories.</summary>
[SupportedOSPlatform("windows")]
public static class MasterFileTableScan
{
    /// <summary>Reads every file and directory of a volume from its file table.</summary>
    /// <param name="volume">The volume to read. It is opened for reading only.</param>
    /// <param name="parserCount">Number of threads that parse records while one thread reads.</param>
    /// <param name="sink">Receives the entries, always on the calling thread. The batch is reused after the call.</param>
    /// <param name="progress">Called on the calling thread; work is counted in bytes of the table read.</param>
    /// <param name="warning">Called on the calling thread for every record that had to be skipped.</param>
    public static void Scan(
        NtfsVolume volume,
        int parserCount,
        Action<EntryBatch> sink,
        Action<ScanProgress>? progress = null,
        Action<ScanWarning>? warning = null,
        CancellationToken cancellationToken = default)
    {
        var reader = new MasterFileTableReader(volume, MasterFileTableLayout.Locate(volume));
        FileTableScan.Run(reader, volume.BytesPerFileRecord, volume.BytesPerCluster, parserCount, sink, progress, warning, cancellationToken);
    }

    /// <summary>Counts the names, files and directories on a volume and the space they occupy.</summary>
    public static ScanCount Count(NtfsVolume volume, int parserCount, CancellationToken cancellationToken = default)
    {
        var count = default(ScanCount);
        Scan(
            volume,
            parserCount,
            batch =>
            {
                foreach (ref readonly var entry in batch.Entries)
                {
                    count.Entries++;
                    if (entry.IsDirectory)
                    {
                        count.Directories++;
                    }
                    else
                    {
                        count.Files++;
                    }

                    count.AllocatedBytes += entry.AllocatedBytes;
                    count.StatedBytes += entry.StatedBytes;
                }
            },
            warning: _ => count.Skipped++,
            cancellationToken: cancellationToken);
        return count;
    }
}
