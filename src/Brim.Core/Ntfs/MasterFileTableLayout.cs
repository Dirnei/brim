using System.Buffers.Binary;
using System.Runtime.Versioning;

namespace Brim.Core.Ntfs;

/// <summary>Finds where the file table lies on the volume. The table is a file itself and can be fragmented.</summary>
[SupportedOSPlatform("windows")]
internal static class MasterFileTableLayout
{
    /// <summary>Returns the cluster runs of the file table in the order of its content.</summary>
    public static List<ClusterRun> Locate(NtfsVolume volume)
    {
        var recordLength = volume.BytesPerFileRecord;
        var readLength = RoundUp(recordLength, volume.BytesPerCluster);
        using var buffer = new AlignedBuffer(readLength);

        // The table's first record describes the table itself.
        volume.Read(volume.FileTableStartCluster * volume.BytesPerCluster, buffer.Span);
        var record = buffer.Span[..recordLength];
        if (!FileRecord.HasSignature(record) || !FileRecord.TryApplyFixup(record))
        {
            throw new InvalidDataException($"The first file-table record of {volume.Name} is damaged.");
        }

        var runs = new List<ClusterRun>();
        byte[]? attributeList = null;

        foreach (var attribute in FileRecord.Attributes(record))
        {
            if (attribute.Type == AttributeType.Data && !attribute.IsNamed && attribute.IsStoredOutsideRecord)
            {
                AppendRuns(volume, attribute, runs);
            }
            else if (attribute.Type == AttributeType.AttributeList)
            {
                attributeList = ReadWholeAttribute(volume, attribute);
            }
        }

        if (runs.Count == 0)
        {
            throw new InvalidDataException($"The file table of {volume.Name} does not describe its own location.");
        }

        if (attributeList is not null)
        {
            AppendContinuationRuns(volume, attributeList, runs);
        }

        return runs;
    }

    /// <summary>
    /// A heavily fragmented table continues its run list in further records. They are listed in order, and each
    /// lies in a part of the table already located by the runs before it.
    /// </summary>
    private static void AppendContinuationRuns(NtfsVolume volume, ReadOnlySpan<byte> attributeList, List<ClusterRun> runs)
    {
        var recordLength = volume.BytesPerFileRecord;
        using var buffer = new AlignedBuffer(RoundUp(recordLength, volume.BytesPerCluster));
        var seen = new HashSet<long> { 0 };
        var position = 0;

        while (position + 26 <= attributeList.Length)
        {
            var entry = attributeList[position..];
            var type = (AttributeType)BinaryPrimitives.ReadUInt32LittleEndian(entry);
            int entryLength = BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]);
            if (entryLength < 26)
            {
                break;
            }

            var isNamed = entry[6] != 0;
            var recordNumber = (long)(BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]) & 0x0000_FFFF_FFFF_FFFF);
            position += entryLength;

            if (type != AttributeType.Data || isNamed || !seen.Add(recordNumber))
            {
                continue;
            }

            ReadTableBytes(volume, runs, recordNumber * recordLength, buffer.Span[..recordLength]);
            var record = buffer.Span[..recordLength];
            if (!FileRecord.HasSignature(record) || !FileRecord.TryApplyFixup(record))
            {
                throw new InvalidDataException($"File-table record {recordNumber} of {volume.Name}, which continues the table's location, is damaged.");
            }

            foreach (var attribute in FileRecord.Attributes(record))
            {
                if (attribute.Type == AttributeType.Data && !attribute.IsNamed && attribute.IsStoredOutsideRecord)
                {
                    AppendRuns(volume, attribute, runs);
                }
            }
        }
    }

    private static void AppendRuns(NtfsVolume volume, FileAttribute attribute, List<ClusterRun> runs)
    {
        if (!ClusterRun.TryDecode(attribute.RunList, runs))
        {
            throw new InvalidDataException($"The file table of {volume.Name} has a malformed location list.");
        }
    }

    private static byte[] ReadWholeAttribute(NtfsVolume volume, FileAttribute attribute)
    {
        if (!attribute.IsStoredOutsideRecord)
        {
            return attribute.Content.ToArray();
        }

        var runs = new List<ClusterRun>();
        AppendRuns(volume, attribute, runs);
        var content = new byte[attribute.DataSize];
        ReadTableBytes(volume, runs, 0, content);
        return content;
    }

    /// <summary>Reads bytes at a position within content described by <paramref name="runs"/>.</summary>
    private static void ReadTableBytes(NtfsVolume volume, List<ClusterRun> runs, long contentOffset, Span<byte> destination)
    {
        var clusterLength = volume.BytesPerCluster;
        using var cluster = new AlignedBuffer(clusterLength);
        var runStart = 0L;

        foreach (var run in runs)
        {
            var runLength = run.ClusterCount * clusterLength;
            while (destination.Length > 0 && contentOffset >= runStart && contentOffset < runStart + runLength)
            {
                var offsetInRun = contentOffset - runStart;
                var clusterIndex = offsetInRun / clusterLength;
                var offsetInCluster = (int)(offsetInRun % clusterLength);

                volume.Read((run.FirstCluster + clusterIndex) * clusterLength, cluster.Span);
                var take = Math.Min(destination.Length, clusterLength - offsetInCluster);
                cluster.Span.Slice(offsetInCluster, take).CopyTo(destination);

                destination = destination[take..];
                contentOffset += take;
            }

            runStart += runLength;
        }

        if (destination.Length > 0)
        {
            throw new InvalidDataException($"The file table of {volume.Name} refers to a part of itself that is not located yet.");
        }
    }

    internal static int RoundUp(int value, int multiple) => (value + multiple - 1) / multiple * multiple;
}
