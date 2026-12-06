using System.Runtime.Versioning;

namespace Brim.Core.Ntfs;

/// <summary>Reads the file table front to back in large blocks, following its fragments in order.</summary>
[SupportedOSPlatform("windows")]
internal sealed class MasterFileTableReader : IFileTableReader
{
    private readonly NtfsVolume _volume;
    private readonly List<ClusterRun> _runs;
    private int _runIndex;
    private long _offsetInRun;

    public MasterFileTableReader(NtfsVolume volume, List<ClusterRun> runs)
    {
        _volume = volume;
        _runs = runs;

        var located = 0L;
        foreach (var run in runs)
        {
            located += run.ClusterCount * volume.BytesPerCluster;
        }

        // Only the valid part of the table holds records; the rest is reserved space.
        var recordLength = volume.BytesPerFileRecord;
        TotalBytes = Math.Min(located, volume.FileTableValidLength) / recordLength * recordLength;
    }

    public long TotalBytes { get; }

    public long BytesRead { get; private set; }

    /// <summary>
    /// Fills <paramref name="block"/> with the next part of the table and returns the number of bytes holding
    /// whole records, or zero at the end. The block length must be a multiple of the cluster and record sizes.
    /// </summary>
    public int ReadNext(Span<byte> block)
    {
        var clusterLength = _volume.BytesPerCluster;
        var filled = 0;
        var wanted = (int)Math.Min(block.Length, TotalBytes - BytesRead);

        while (filled < wanted && _runIndex < _runs.Count)
        {
            var run = _runs[_runIndex];
            var leftInRun = run.ClusterCount * clusterLength - _offsetInRun;
            if (leftInRun <= 0)
            {
                _runIndex++;
                _offsetInRun = 0;
                continue;
            }

            // Reads from a raw volume must cover whole clusters, so the last read may run past the valid data.
            var needed = MasterFileTableLayout.RoundUp(wanted - filled, clusterLength);
            var take = (int)Math.Min(Math.Min(needed, leftInRun), block.Length - filled);

            _volume.Read(run.FirstCluster * clusterLength + _offsetInRun, block.Slice(filled, take));
            _offsetInRun += take;
            filled += take;
        }

        var valid = Math.Min(filled, wanted);
        BytesRead += valid;
        return valid;
    }
}
