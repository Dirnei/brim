using Brim.Core;

namespace Brim.Sessions;

/// <summary>
/// Collects entries in the order a scan delivers them, parents before or after their children, and
/// turns them into a <see cref="ScanTree"/> once the scan is complete.
/// </summary>
internal sealed class ScanTreeBuilder
{
    private long[] _ids = new long[1 << 16];
    private long[] _parentIds = new long[1 << 16];
    private long[] _allocatedBytes = new long[1 << 16];
    private long[] _statedBytes = new long[1 << 16];
    private EntryFlags[] _flags = new EntryFlags[1 << 16];
    private int[] _nameStarts = new int[(1 << 16) + 1];
    private char[] _names = new char[1 << 20];
    private int _nameLength;

    /// <summary>Entries added so far.</summary>
    public int Count { get; private set; }

    public void Add(EntryBatch batch)
    {
        foreach (ref readonly var entry in batch.Entries)
        {
            Add(entry.Id, entry.ParentId, entry.Flags, entry.AllocatedBytes, entry.StatedBytes, batch.NameOf(entry));
        }
    }

    public void Add(long id, long parentId, EntryFlags flags, long allocatedBytes, long statedBytes, ReadOnlySpan<char> name)
    {
        // Two spare slots: the build may add a node for entries without a directory.
        if (Count + 2 >= _ids.Length)
        {
            var capacity = _ids.Length * 2;
            Array.Resize(ref _ids, capacity);
            Array.Resize(ref _parentIds, capacity);
            Array.Resize(ref _allocatedBytes, capacity);
            Array.Resize(ref _statedBytes, capacity);
            Array.Resize(ref _flags, capacity);
            Array.Resize(ref _nameStarts, capacity + 1);
        }

        if (_nameLength + name.Length + ScanTree.OrphanageName.Length > _names.Length)
        {
            Array.Resize(ref _names, Math.Max(_names.Length * 2, _nameLength + name.Length + ScanTree.OrphanageName.Length));
        }

        _ids[Count] = id;
        _parentIds[Count] = parentId;
        _allocatedBytes[Count] = allocatedBytes;
        _statedBytes[Count] = statedBytes;
        _flags[Count] = flags;
        _nameStarts[Count] = _nameLength;
        name.CopyTo(_names.AsSpan(_nameLength));
        _nameLength += name.Length;
        Count++;
    }

    /// <summary>
    /// Links every entry to its directory, sums sizes upwards and orders children by size.
    /// The builder must not be used afterwards: the tree takes over its arrays.
    /// </summary>
    /// <exception cref="InvalidDataException">The entries contain no volume root.</exception>
    public ScanTree Build()
    {
        var count = Count;

        // Only directories are ever referred to as a parent, and a directory has exactly one name.
        var directories = new Dictionary<long, int>();
        var root = -1;
        var fileCount = 0;
        for (var node = 0; node < count; node++)
        {
            if ((_flags[node] & EntryFlags.Directory) == 0)
            {
                fileCount++;
                continue;
            }

            directories.TryAdd(_ids[node], node);
            if (root < 0 && _ids[node] == _parentIds[node])
            {
                root = node;
            }
        }

        if (root < 0)
        {
            throw new InvalidDataException("The scan did not report the root of the volume.");
        }

        var directoryCount = count - fileCount;
        var parents = new int[count + 1];
        var orphanCount = 0;
        for (var node = 0; node < count; node++)
        {
            if (node == root)
            {
                parents[node] = -1;
            }
            else if (directories.TryGetValue(_parentIds[node], out var parent) && parent != node)
            {
                parents[node] = parent;
            }
            else
            {
                parents[node] = count;
                orphanCount++;
            }
        }

        var orphanage = -1;
        if (orphanCount > 0)
        {
            orphanage = count;
            parents[orphanage] = root;
            _flags[orphanage] = EntryFlags.Directory;
            _allocatedBytes[orphanage] = 0;
            _statedBytes[orphanage] = 0;
            _nameStarts[orphanage] = _nameLength;
            ScanTree.OrphanageName.CopyTo(_names.AsSpan(_nameLength));
            _nameLength += ScanTree.OrphanageName.Length;
            count++;
        }

        _nameStarts[count] = _nameLength;

        // Children of a node sit next to each other in one array; a node's range starts where the one before ends.
        var childStarts = new int[count + 1];
        for (var node = 0; node < count; node++)
        {
            if (parents[node] >= 0)
            {
                childStarts[parents[node] + 1]++;
            }
        }

        for (var node = 0; node < count; node++)
        {
            childStarts[node + 1] += childStarts[node];
        }

        var children = new int[childStarts[count]];
        var filled = new int[count];
        for (var node = 0; node < count; node++)
        {
            var parent = parents[node];
            if (parent >= 0)
            {
                children[childStarts[parent] + filled[parent]++] = node;
            }
        }

        // Walk down from the root without recursion; adding sizes in reverse order visits children before parents.
        var order = filled;
        var visited = 0;
        order[visited++] = root;
        for (var next = 0; next < visited; next++)
        {
            var node = order[next];
            for (var child = childStarts[node]; child < childStarts[node + 1]; child++)
            {
                order[visited++] = children[child];
            }
        }

        for (var index = visited - 1; index > 0; index--)
        {
            var node = order[index];
            _allocatedBytes[parents[node]] += _allocatedBytes[node];
            _statedBytes[parents[node]] += _statedBytes[node];
        }

        var allocatedBytes = _allocatedBytes;
        Parallel.For(0, count, node =>
        {
            var range = children.AsSpan(childStarts[node], childStarts[node + 1] - childStarts[node]);
            if (range.Length > 1)
            {
                // Largest first; the node number settles ties, so the order is the same on every build.
                range.Sort((left, right) =>
                {
                    var bySize = allocatedBytes[right].CompareTo(allocatedBytes[left]);
                    return bySize != 0 ? bySize : left.CompareTo(right);
                });
            }
        });

        return new ScanTree(
            root,
            orphanage,
            Trim(_allocatedBytes, count),
            Trim(_statedBytes, count),
            Trim(parents, count),
            Trim(_flags, count),
            Trim(_nameStarts, count + 1),
            Trim(_names, _nameLength),
            childStarts,
            children,
            fileCount,
            directoryCount,
            orphanCount,
            unreachableCount: count - visited);
    }

    private static T[] Trim<T>(T[] array, int length)
    {
        Array.Resize(ref array, length);
        return array;
    }
}
