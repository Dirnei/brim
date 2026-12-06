namespace Brim.Core;

/// <summary>Totals of a scan that only counts what it finds.</summary>
public record struct ScanCount
{
    /// <summary>Names found: one per file or directory name on the volume.</summary>
    public long Entries;

    public long Files;

    public long Directories;

    /// <summary>Directories or records that could not be read.</summary>
    public long Skipped;

    /// <summary>Stated file sizes, summed.</summary>
    public long StatedBytes;

    /// <summary>Space occupied on disk, summed. Zero when the strategy cannot tell.</summary>
    public long AllocatedBytes;

    public void Add(in ScanCount other)
    {
        Entries += other.Entries;
        Files += other.Files;
        Directories += other.Directories;
        Skipped += other.Skipped;
        StatedBytes += other.StatedBytes;
        AllocatedBytes += other.AllocatedBytes;
    }
}
