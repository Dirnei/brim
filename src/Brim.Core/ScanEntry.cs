namespace Brim.Core;

[Flags]
public enum EntryFlags : byte
{
    None = 0,
    Directory = 1,

    /// <summary>A further name of a file whose sizes are carried by another entry.</summary>
    Link = 2,

    /// <summary>A junction, symbolic link or mount point. Its target is not part of the scan.</summary>
    ReparsePoint = 4,
}

/// <summary>One name of a file or directory on the scanned volume. Its name is held by the batch it belongs to.</summary>
public struct ScanEntry
{
    /// <summary>Identifies the file or directory within one scan. Names of the same file share it.</summary>
    public long Id { get; internal set; }

    /// <summary>Identifier of the directory holding this name. The volume root names itself.</summary>
    public long ParentId { get; internal set; }

    public EntryFlags Flags { get; internal set; }

    /// <summary>Space occupied on the volume, in bytes.</summary>
    public long AllocatedBytes { get; internal set; }

    /// <summary>Size the file states, in bytes.</summary>
    public long StatedBytes { get; internal set; }

    internal int NameStart;

    internal int NameLength;

    public readonly bool IsDirectory => (Flags & EntryFlags.Directory) != 0;

    public readonly bool IsLink => (Flags & EntryFlags.Link) != 0;
}
