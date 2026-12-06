using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Brim.Core.Protocol;

/// <summary>Writes the fields of a frame one after another. All numbers are little-endian.</summary>
internal ref struct FrameWriter(Span<byte> frame)
{
    private readonly Span<byte> _frame = frame;

    public int Position { get; private set; } = ScanProtocol.FrameHeaderLength;

    public void WriteByte(byte value) => _frame[Position++] = value;

    public void WriteUInt16(ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(_frame[Position..], value);
        Position += 2;
    }

    public void WriteInt64(long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(_frame[Position..], value);
        Position += 8;
    }

    public void WriteBytes(ReadOnlySpan<byte> value)
    {
        value.CopyTo(_frame[Position..]);
        Position += value.Length;
    }

    /// <summary>Writes the length in code units, then the code units as they are, valid text or not.</summary>
    public void WriteText(ReadOnlySpan<char> value)
    {
        WriteUInt16((ushort)value.Length);
        if (BitConverter.IsLittleEndian)
        {
            WriteBytes(MemoryMarshal.AsBytes(value));
            return;
        }

        foreach (var unit in value)
        {
            WriteUInt16(unit);
        }
    }

    /// <summary>Fills in the header and returns the finished frame.</summary>
    public readonly ReadOnlySpan<byte> Finish(MessageKind kind)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_frame, (uint)(Position - 4));
        _frame[4] = (byte)kind;
        return _frame[..Position];
    }
}

/// <summary>Reads the fields of a frame's payload one after another, refusing to read past its end.</summary>
internal ref struct FrameReader(ReadOnlySpan<byte> payload)
{
    private ReadOnlySpan<byte> _rest = payload;

    public readonly bool IsAtEnd => _rest.IsEmpty;

    public byte ReadByte() => Take(1)[0];

    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));

    public ReadOnlySpan<byte> ReadBytes(int length) => Take(length);

    /// <summary>Reads a text into <paramref name="buffer"/> and returns the part of it that was filled.</summary>
    public ReadOnlySpan<char> ReadText(Span<char> buffer)
    {
        int length = ReadUInt16();
        var bytes = Take(length * 2);
        var text = buffer[..length];
        if (BitConverter.IsLittleEndian)
        {
            bytes.CopyTo(MemoryMarshal.AsBytes(text));
        }
        else
        {
            for (var i = 0; i < length; i++)
            {
                text[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes[(i * 2)..]);
            }
        }

        return text;
    }

    private ReadOnlySpan<byte> Take(int length)
    {
        if (length > _rest.Length)
        {
            throw new ScanProtocolException("A message is shorter than the fields it must contain.");
        }

        var taken = _rest[..length];
        _rest = _rest[length..];
        return taken;
    }
}
