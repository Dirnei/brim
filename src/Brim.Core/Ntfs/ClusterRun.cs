namespace Brim.Core.Ntfs;

/// <summary>A contiguous range of clusters on the volume.</summary>
internal readonly record struct ClusterRun(long FirstCluster, long ClusterCount)
{
    /// <summary>
    /// Decodes an encoded run list and appends its runs. Runs without a location (holes) are skipped.
    /// Returns false when the list is malformed.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> runList, List<ClusterRun> runs)
    {
        return TryRead(runList, runs, out _);
    }

    /// <summary>
    /// Counts the clusters a run list really occupies on the volume. Holes, which reserve a range without
    /// occupying it, count as nothing. Returns false when the list is malformed.
    /// </summary>
    public static bool TryCountOccupied(ReadOnlySpan<byte> runList, out long clusters) => TryRead(runList, null, out clusters);

    private static bool TryRead(ReadOnlySpan<byte> runList, List<ClusterRun>? runs, out long occupied)
    {
        occupied = 0;
        long cluster = 0;
        var position = 0;

        while (position < runList.Length && runList[position] != 0)
        {
            var header = runList[position++];
            var countLength = header & 0x0F;
            var offsetLength = header >> 4;

            if (countLength == 0 || countLength > 8 || offsetLength > 8 || position + countLength + offsetLength > runList.Length)
            {
                return false;
            }

            long count = 0;
            for (var i = 0; i < countLength; i++)
            {
                count |= (long)runList[position + i] << (8 * i);
            }

            position += countLength;

            if (offsetLength == 0)
            {
                continue;
            }

            long offset = 0;
            for (var i = 0; i < offsetLength; i++)
            {
                offset |= (long)runList[position + i] << (8 * i);
            }

            // The offset is signed and relative to the previous run.
            var shift = 64 - 8 * offsetLength;
            offset = offset << shift >> shift;
            position += offsetLength;

            cluster += offset;
            if (count <= 0 || cluster < 0)
            {
                return false;
            }

            occupied += count;
            runs?.Add(new ClusterRun(cluster, count));
        }

        return true;
    }
}
