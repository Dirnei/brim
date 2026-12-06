namespace Brim.Core.Protocol;

/// <summary>The fixed values of the stream a scanner sends. The format is described in docs/protocol.md.</summary>
public static class ScanProtocol
{
    /// <summary>The version this code writes and reads.</summary>
    public const ushort Version = 1;

    /// <summary>Bytes a frame starts with: its length and its kind.</summary>
    public const int FrameHeaderLength = 5;

    /// <summary>Largest frame a writer produces, header included.</summary>
    public const int FrameLimit = 64 * 1024;

    /// <summary>Longest text, in UTF-16 code units, a writer puts into a description, warning or outcome.</summary>
    public const int TextLimit = 4096;

    /// <summary>Bytes of one entry in a frame, without its name.</summary>
    internal const int EntryFixedLength = 8 + 8 + 1 + 8 + 8 + 2;

    internal static ReadOnlySpan<byte> Magic => "BRIM"u8;
}

internal enum MessageKind : byte
{
    Greeting = 1,
    Description = 2,
    Entries = 3,
    Progress = 4,
    Warning = 5,
    Outcome = 6,
}
