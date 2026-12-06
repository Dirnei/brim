namespace Brim.Core.Ntfs;

/// <summary>What one block of the file table yielded. Reused from block to block.</summary>
internal sealed class ParsedBlock
{
    /// <summary>Entries of files described by a single record.</summary>
    public EntryBatch Entries { get; } = new();

    /// <summary>Records of files spread over several records; these wait until the whole table is read.</summary>
    public List<RecordPart> Parts { get; } = [];

    public List<ScanWarning> Warnings { get; } = [];

    public void Clear()
    {
        Entries.Clear();
        Parts.Clear();
        Warnings.Clear();
    }
}

/// <summary>One record of a file whose attributes are spread over several records.</summary>
internal sealed class RecordPart
{
    public long RecordNumber { get; init; }

    /// <summary>The file's first record. Equal to <see cref="RecordNumber"/> for that record itself.</summary>
    public long BaseRecordNumber { get; init; }

    public bool IsBase => RecordNumber == BaseRecordNumber;

    public EntryFlags Flags { get; set; }

    public long AllocatedBytes { get; set; }

    public long StatedBytes { get; set; }

    public List<(long ParentId, string Name)> Names { get; } = [];
}
