using Brim.Core.Ntfs;

namespace Brim.Core.Tests.Ntfs;

/// <summary>An entry copied out of a batch, so tests can keep and compare it.</summary>
internal sealed record ScannedEntry(long Id, long ParentId, EntryFlags Flags, long AllocatedBytes, long StatedBytes, string Name)
{
    public static void CopyTo(List<ScannedEntry> target, EntryBatch batch)
    {
        foreach (ref readonly var entry in batch.Entries)
        {
            target.Add(new ScannedEntry(
                entry.Id, entry.ParentId, entry.Flags, entry.AllocatedBytes, entry.StatedBytes, new string(batch.NameOf(entry))));
        }
    }
}

/// <summary>Serves a file table held in memory.</summary>
internal sealed class MemoryFileTableReader(byte[] image) : IFileTableReader
{
    private int _position;

    public long TotalBytes => image.Length;

    public int ReadNext(Span<byte> block)
    {
        var length = Math.Min(block.Length, image.Length - _position);
        image.AsSpan(_position, length).CopyTo(block);
        _position += length;
        return length;
    }
}
