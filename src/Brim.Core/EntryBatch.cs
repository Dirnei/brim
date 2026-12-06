namespace Brim.Core;

/// <summary>
/// A run of entries with their names in one shared buffer, so that a scan creates no object per entry.
/// A batch handed to a callback is reused afterwards: copy what must outlive the call.
/// </summary>
public sealed class EntryBatch
{
    private ScanEntry[] _entries;
    private char[] _names;
    private int _nameLength;

    public EntryBatch()
        : this(256, 4096)
    {
    }

    /// <param name="entryCapacity">Entries the batch holds before it has to grow.</param>
    /// <param name="nameCapacity">Characters of names the batch holds before it has to grow.</param>
    public EntryBatch(int entryCapacity, int nameCapacity)
    {
        _entries = new ScanEntry[Math.Max(entryCapacity, 1)];
        _names = new char[Math.Max(nameCapacity, 1)];
    }

    public int Count { get; private set; }

    public ReadOnlySpan<ScanEntry> Entries => _entries.AsSpan(0, Count);

    /// <summary>The name as stored on the volume. It may contain unpaired surrogates.</summary>
    public ReadOnlySpan<char> NameOf(in ScanEntry entry) => _names.AsSpan(entry.NameStart, entry.NameLength);

    public void Add(long id, long parentId, EntryFlags flags, long allocatedBytes, long statedBytes, ReadOnlySpan<char> name)
    {
        if (Count == _entries.Length)
        {
            Array.Resize(ref _entries, _entries.Length * 2);
        }

        if (_nameLength + name.Length > _names.Length)
        {
            Array.Resize(ref _names, Math.Max(_names.Length * 2, _nameLength + name.Length));
        }

        name.CopyTo(_names.AsSpan(_nameLength));
        _entries[Count++] = new ScanEntry
        {
            Id = id,
            ParentId = parentId,
            Flags = flags,
            AllocatedBytes = allocatedBytes,
            StatedBytes = statedBytes,
            NameStart = _nameLength,
            NameLength = name.Length,
        };
        _nameLength += name.Length;
    }

    public void Clear()
    {
        Count = 0;
        _nameLength = 0;
    }

    internal ref ScanEntry At(int index) => ref _entries[index];
}
