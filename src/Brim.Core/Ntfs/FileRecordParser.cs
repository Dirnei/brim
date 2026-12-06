using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Brim.Core.Ntfs;

/// <summary>Turns the records of a part of the file table into entries. Works on bytes alone, on any platform.</summary>
internal static class FileRecordParser
{
    private const uint DamagedSignature = 0x44414142; // "BAAD"
    private const byte ShortNameOnly = 2;
    private const uint ReparsePointAttribute = 0x400;

    /// <summary>
    /// Parses every record in <paramref name="block"/> into <paramref name="result"/>.
    /// The block is modified: check values are replaced by the original bytes.
    /// </summary>
    /// <param name="firstRecordNumber">Number of the record the block starts with.</param>
    public static void Parse(Span<byte> block, long firstRecordNumber, int recordLength, int clusterLength, ParsedBlock result)
    {
        var recordNumber = firstRecordNumber - 1;
        for (var offset = 0; offset + recordLength <= block.Length; offset += recordLength)
        {
            recordNumber++;
            var record = block.Slice(offset, recordLength);

            if (!FileRecord.HasSignature(record))
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(record) == DamagedSignature)
                {
                    result.Warnings.Add(Damaged(recordNumber, "the filesystem marked it as damaged"));
                }

                continue;
            }

            if (!FileRecord.IsInUse(record))
            {
                continue;
            }

            if (!FileRecord.TryApplyFixup(record))
            {
                result.Warnings.Add(Damaged(recordNumber, "it failed its integrity check"));
                continue;
            }

            ParseRecord(record, recordNumber, clusterLength, result);
        }
    }

    private static void ParseRecord(ReadOnlySpan<byte> record, long recordNumber, int clusterLength, ParsedBlock result)
    {
        var flags = FileRecord.IsDirectory(record) ? EntryFlags.Directory : EntryFlags.None;
        var allocatedBytes = 0L;
        var statedBytes = 0L;

        // A record that continues another, or that lists further records, is only part of a file.
        var baseRecordNumber = FileRecord.BaseRecordNumber(record);
        var part = baseRecordNumber != 0
            ? new RecordPart { RecordNumber = recordNumber, BaseRecordNumber = baseRecordNumber }
            : null;

        var entries = result.Entries;
        var firstEntry = entries.Count;

        foreach (var attribute in FileRecord.Attributes(record))
        {
            if (attribute.IsStoredOutsideRecord)
            {
                allocatedBytes += attribute.OccupiedClusters * clusterLength;

                // The stated size is given once, in the piece that starts the attribute.
                if (attribute.StartCluster == 0 && attribute.Type == AttributeType.Data && !attribute.IsNamed)
                {
                    statedBytes += attribute.DataSize;
                }
            }

            switch (attribute.Type)
            {
                case AttributeType.AttributeList:
                    // Attributes are stored in order of type, so this is seen before any name.
                    part ??= new RecordPart { RecordNumber = recordNumber, BaseRecordNumber = recordNumber };
                    break;

                case AttributeType.StandardInformation when !attribute.IsStoredOutsideRecord:
                    var information = attribute.Content;
                    if (information.Length >= 36 && (BinaryPrimitives.ReadUInt32LittleEndian(information[32..]) & ReparsePointAttribute) != 0)
                    {
                        flags |= EntryFlags.ReparsePoint;
                    }

                    break;

                case AttributeType.Data when !attribute.IsStoredOutsideRecord && !attribute.IsNamed:
                    statedBytes += attribute.Content.Length;
                    break;

                case AttributeType.FileName when !attribute.IsStoredOutsideRecord:
                    var content = attribute.Content;
                    if (content.Length < 66 || content[65] == ShortNameOnly || 66 + content[64] * 2 > content.Length)
                    {
                        break;
                    }

                    var parentId = (long)(BinaryPrimitives.ReadUInt64LittleEndian(content) & 0x0000_FFFF_FFFF_FFFF);
                    var name = MemoryMarshal.Cast<byte, char>(content.Slice(66, content[64] * 2));
                    if (part is not null)
                    {
                        part.Names.Add((parentId, new string(name)));
                    }
                    else
                    {
                        // Sizes and flags are filled in below, once the whole record is read.
                        entries.Add(recordNumber, parentId, EntryFlags.None, 0, 0, name);
                    }

                    break;
            }
        }

        if (part is not null)
        {
            part.Flags = flags;
            part.AllocatedBytes = allocatedBytes;
            part.StatedBytes = statedBytes;
            result.Parts.Add(part);
            return;
        }

        if (entries.Count == firstEntry)
        {
            // A record without a name cannot be shown anywhere. That is worth saying for a file that
            // lost its name, but not for the records the filesystem keeps to itself, which never have one.
            if (allocatedBytes > 0 && !IsReservedForTheFileSystem(recordNumber))
            {
                result.Warnings.Add(new ScanWarning(Subject(recordNumber), $"it has no name; {allocatedBytes} bytes are not shown"));
            }

            return;
        }

        // The name stored first carries the sizes; every further name is a link to the same file.
        ref var first = ref entries.At(firstEntry);
        first.Flags = flags;
        first.AllocatedBytes = allocatedBytes;
        first.StatedBytes = statedBytes;
        for (var index = firstEntry + 1; index < entries.Count; index++)
        {
            entries.At(index).Flags = flags | EntryFlags.Link;
        }
    }

    /// <summary>
    /// Records 16 to 23 are set aside for the filesystem's own future use. They may hold data, but they
    /// are not files of anyone's.
    /// </summary>
    private static bool IsReservedForTheFileSystem(long recordNumber) => recordNumber is >= 16 and <= 23;

    public static string Subject(long recordNumber) => $"file-table record {recordNumber}";

    private static ScanWarning Damaged(long recordNumber, string reason) => new(Subject(recordNumber), reason);
}
