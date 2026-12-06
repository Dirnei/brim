using System.Buffers.Binary;
using System.Text;

namespace Brim.Core.Tests.Ntfs;

/// <summary>Builds file-table records byte by byte, the way the filesystem lays them out, for parser tests.</summary>
internal sealed class FileRecordBuilder
{
    public const int RecordLength = 1024;
    private const int UpdateSequenceOffset = 48;
    private const int FirstAttributeOffset = 56;

    private readonly byte[] _record = new byte[RecordLength];
    private int _position = FirstAttributeOffset;
    private ushort _nextAttributeId;

    public FileRecordBuilder(bool inUse = true, bool directory = false, long baseRecord = 0)
    {
        "FILE"u8.CopyTo(_record);
        BinaryPrimitives.WriteUInt16LittleEndian(_record.AsSpan(4), UpdateSequenceOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(_record.AsSpan(6), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(_record.AsSpan(20), FirstAttributeOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(_record.AsSpan(22), (ushort)((inUse ? 1 : 0) | (directory ? 2 : 0)));
        BinaryPrimitives.WriteUInt32LittleEndian(_record.AsSpan(28), RecordLength);
        BinaryPrimitives.WriteUInt64LittleEndian(_record.AsSpan(32), (ulong)baseRecord);
    }

    public FileRecordBuilder FileName(string name, long parentRecord = 5, byte nameSpace = 1)
    {
        var content = new byte[66 + name.Length * 2];
        BinaryPrimitives.WriteUInt64LittleEndian(content, (ulong)parentRecord);
        content[64] = (byte)name.Length;
        content[65] = nameSpace;
        // Copied code unit by code unit: an encoder would replace what is not valid text.
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(name.AsSpan()).CopyTo(content.AsSpan(66));
        return Inside(0x30, content);
    }

    /// <summary>Adds the attribute holding timestamps and the file's attribute flags.</summary>
    public FileRecordBuilder StandardInformation(uint fileAttributes = 0)
    {
        var content = new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(32), fileAttributes);
        return Inside(0x10, content);
    }

    /// <summary>Adds the attribute that says the file's attributes are spread over further records.</summary>
    public FileRecordBuilder AttributeList() => Inside(0x20, new byte[32]);

    /// <summary>Adds an attribute whose content is stored inside the record.</summary>
    public FileRecordBuilder Inside(uint type, ReadOnlySpan<byte> content, string attributeName = "")
    {
        var nameBytes = Encoding.Unicode.GetBytes(attributeName);
        var contentOffset = Align(24 + nameBytes.Length);
        var length = Align(contentOffset + content.Length);
        var attribute = Begin(type, length, storedOutside: false, attributeName, nameBytes);

        BinaryPrimitives.WriteUInt32LittleEndian(attribute[16..], (uint)content.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(attribute[20..], (ushort)contentOffset);
        content.CopyTo(attribute[contentOffset..]);
        return this;
    }

    /// <summary>Adds an attribute whose content is stored in clusters outside the record.</summary>
    /// <param name="runs">Cluster runs in order. A run without a first cluster is a hole.</param>
    /// <param name="reservedSize">The size the header claims; the scan must not rely on it.</param>
    public FileRecordBuilder Outside(
        uint type,
        long dataSize,
        (long Clusters, long? FirstCluster)[] runs,
        long startCluster = 0,
        string attributeName = "",
        long reservedSize = 0)
    {
        var nameBytes = Encoding.Unicode.GetBytes(attributeName);
        const int headerLength = 64;
        var runListOffset = Align(headerLength + nameBytes.Length);
        var runList = EncodeRuns(runs);
        var length = Align(runListOffset + runList.Length);
        var attribute = Begin(type, length, storedOutside: true, attributeName, nameBytes, nameOffset: headerLength);

        BinaryPrimitives.WriteInt64LittleEndian(attribute[16..], startCluster);
        BinaryPrimitives.WriteUInt16LittleEndian(attribute[32..], (ushort)runListOffset);
        BinaryPrimitives.WriteInt64LittleEndian(attribute[40..], reservedSize);
        BinaryPrimitives.WriteInt64LittleEndian(attribute[48..], dataSize);
        runList.CopyTo(attribute[runListOffset..]);
        return this;
    }

    /// <summary>Encodes runs the way the filesystem does: each located run relative to the one before.</summary>
    public static byte[] EncodeRuns(params (long Clusters, long? FirstCluster)[] runs)
    {
        var encoded = new List<byte>();
        long previous = 0;
        Span<byte> number = stackalloc byte[8];

        foreach (var (clusters, firstCluster) in runs)
        {
            encoded.Add((byte)(firstCluster is null ? 0x04 : 0x84));
            BinaryPrimitives.WriteInt64LittleEndian(number, clusters);
            encoded.AddRange(number[..4]);

            if (firstCluster is not null)
            {
                BinaryPrimitives.WriteInt64LittleEndian(number, firstCluster.Value - previous);
                encoded.AddRange(number);
                previous = firstCluster.Value;
            }
        }

        encoded.Add(0);
        return [.. encoded];
    }

    /// <summary>Finishes the record and protects it with check values, as it would be stored on disk.</summary>
    public byte[] Build(bool damaged = false)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_record.AsSpan(_position), 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(_record.AsSpan(24), (uint)(_position + 8));

        const ushort checkValue = 0x4D2;
        BinaryPrimitives.WriteUInt16LittleEndian(_record.AsSpan(UpdateSequenceOffset), checkValue);
        for (var stride = 0; stride < 2; stride++)
        {
            var end = (stride + 1) * 512 - 2;
            _record.AsSpan(end, 2).CopyTo(_record.AsSpan(UpdateSequenceOffset + 2 + stride * 2));
            BinaryPrimitives.WriteUInt16LittleEndian(_record.AsSpan(end), checkValue);
        }

        if (damaged)
        {
            _record[511] ^= 0xFF;
        }

        return _record;
    }

    private Span<byte> Begin(uint type, int length, bool storedOutside, string attributeName, byte[] nameBytes, int nameOffset = 24)
    {
        var attribute = _record.AsSpan(_position, length);
        BinaryPrimitives.WriteUInt32LittleEndian(attribute, type);
        BinaryPrimitives.WriteUInt32LittleEndian(attribute[4..], (uint)length);
        attribute[8] = (byte)(storedOutside ? 1 : 0);
        attribute[9] = (byte)attributeName.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(attribute[10..], (ushort)nameOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(attribute[14..], _nextAttributeId++);
        nameBytes.CopyTo(attribute[nameOffset..]);
        _position += length;
        return attribute;
    }

    private static int Align(int value) => (value + 7) & ~7;
}
