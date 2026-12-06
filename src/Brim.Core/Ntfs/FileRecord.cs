using System.Buffers.Binary;

namespace Brim.Core.Ntfs;

/// <summary>Reads the fixed parts of one file-table record.</summary>
internal static class FileRecord
{
    /// <summary>Records are protected by one check value per 512 bytes, whatever the sector size.</summary>
    private const int SequenceStride = 512;

    private const uint Signature = 0x454C4946; // "FILE"
    private const ushort InUseFlag = 0x0001;
    private const ushort DirectoryFlag = 0x0002;

    public const int HeaderLength = 48;

    public static bool HasSignature(ReadOnlySpan<byte> record) =>
        record.Length >= HeaderLength && BinaryPrimitives.ReadUInt32LittleEndian(record) == Signature;

    public static bool IsInUse(ReadOnlySpan<byte> record) =>
        (BinaryPrimitives.ReadUInt16LittleEndian(record[22..]) & InUseFlag) != 0;

    public static bool IsDirectory(ReadOnlySpan<byte> record) =>
        (BinaryPrimitives.ReadUInt16LittleEndian(record[22..]) & DirectoryFlag) != 0;

    /// <summary>Record number of the base record this one continues, or zero for a base record.</summary>
    public static long BaseRecordNumber(ReadOnlySpan<byte> record) =>
        (long)(BinaryPrimitives.ReadUInt64LittleEndian(record[32..]) & 0x0000_FFFF_FFFF_FFFF);

    public static int FirstAttributeOffset(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt16LittleEndian(record[20..]);

    public static int UsedLength(ReadOnlySpan<byte> record) =>
        (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(record[24..]), (uint)record.Length);

    /// <summary>
    /// Restores the bytes the filesystem replaced with a check value at the end of every 512-byte stride.
    /// Returns false when a check value does not match, which means the record is damaged or half-written.
    /// </summary>
    public static bool TryApplyFixup(Span<byte> record)
    {
        int arrayOffset = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]);
        int arrayCount = BinaryPrimitives.ReadUInt16LittleEndian(record[6..]);
        var strides = arrayCount - 1;

        if (strides < 1 || strides * SequenceStride > record.Length || arrayOffset + arrayCount * 2 > record.Length)
        {
            return false;
        }

        var checkValue = BinaryPrimitives.ReadUInt16LittleEndian(record[arrayOffset..]);
        for (var stride = 0; stride < strides; stride++)
        {
            var position = (stride + 1) * SequenceStride - 2;
            if (BinaryPrimitives.ReadUInt16LittleEndian(record[position..]) != checkValue)
            {
                return false;
            }

            record.Slice(arrayOffset + 2 + stride * 2, 2).CopyTo(record[position..]);
        }

        return true;
    }

    public static AttributeEnumerator Attributes(ReadOnlySpan<byte> record) => new(record);
}

internal enum AttributeType : uint
{
    StandardInformation = 0x10,
    AttributeList = 0x20,
    FileName = 0x30,
    Data = 0x80,
    End = 0xFFFFFFFF,
}

/// <summary>Walks the attributes of a record, stopping at the end marker or at the first malformed attribute.</summary>
internal ref struct AttributeEnumerator
{
    private readonly ReadOnlySpan<byte> _record;
    private readonly int _end;
    private int _offset;
    private int _length;

    public AttributeEnumerator(ReadOnlySpan<byte> record)
    {
        _record = record;
        _end = FileRecord.UsedLength(record);
        _offset = FileRecord.FirstAttributeOffset(record);
        _length = 0;
    }

    public readonly FileAttribute Current => new(_record.Slice(_offset, _length));

    public readonly AttributeEnumerator GetEnumerator() => this;

    public bool MoveNext()
    {
        _offset += _length;
        if (_offset < FileRecord.HeaderLength || _offset + 8 > _end)
        {
            return false;
        }

        var type = BinaryPrimitives.ReadUInt32LittleEndian(_record[_offset..]);
        if (type == (uint)AttributeType.End)
        {
            return false;
        }

        var length = BinaryPrimitives.ReadUInt32LittleEndian(_record[(_offset + 4)..]);
        if (length < 24 || length > (uint)(_end - _offset))
        {
            return false;
        }

        _length = (int)length;
        return true;
    }
}

/// <summary>One attribute of a record: either its content is inside the record, or it lists the clusters holding it.</summary>
internal readonly ref struct FileAttribute
{
    private readonly ReadOnlySpan<byte> _bytes;

    public FileAttribute(ReadOnlySpan<byte> bytes) => _bytes = bytes;

    public AttributeType Type => (AttributeType)BinaryPrimitives.ReadUInt32LittleEndian(_bytes);

    public bool IsStoredOutsideRecord => _bytes[8] != 0;

    public bool IsNamed => _bytes[9] != 0;

    /// <summary>Content of an attribute stored inside the record. Empty when malformed.</summary>
    public ReadOnlySpan<byte> Content
    {
        get
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(_bytes[16..]);
            int offset = BinaryPrimitives.ReadUInt16LittleEndian(_bytes[20..]);
            return offset + (long)length <= _bytes.Length ? _bytes.Slice(offset, (int)length) : default;
        }
    }

    /// <summary>First cluster number, within the attribute, that this piece describes. Zero for the first piece.</summary>
    public long StartCluster => _bytes.Length >= 64 ? BinaryPrimitives.ReadInt64LittleEndian(_bytes[16..]) : 0;

    /// <summary>Stated size of the content. Valid in the first piece of an attribute stored outside the record.</summary>
    public long DataSize => _bytes.Length >= 64 ? BinaryPrimitives.ReadInt64LittleEndian(_bytes[48..]) : 0;

    /// <summary>
    /// Clusters this piece of an attribute stored outside the record really occupies. Taken from the list of
    /// cluster runs, not from the size fields in the header: those state a reserved range, which for sparse
    /// content, and for the system's bad-cluster file, is far larger than what is in use.
    /// </summary>
    public long OccupiedClusters => ClusterRun.TryCountOccupied(RunList, out var clusters) ? clusters : 0;

    private int RunListOffset => BinaryPrimitives.ReadUInt16LittleEndian(_bytes[32..]);

    /// <summary>The encoded list of cluster runs of an attribute stored outside the record.</summary>
    public ReadOnlySpan<byte> RunList
    {
        get
        {
            var offset = RunListOffset;
            return _bytes.Length >= 64 && offset >= 64 && offset < _bytes.Length ? _bytes[offset..] : default;
        }
    }
}
