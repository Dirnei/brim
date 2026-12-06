using Brim.Core;

namespace Brim.Sessions;

/// <summary>
/// The result of a scan as a tree, held in flat arrays indexed by node number instead of one object per
/// file. Immutable once built, so the UI can read it from any thread.
/// </summary>
internal sealed class ScanTree
{
    private readonly long[] _allocatedBytes;
    private readonly long[] _statedBytes;
    private readonly int[] _parents;
    private readonly EntryFlags[] _flags;
    private readonly int[] _nameStarts;
    private readonly char[] _names;
    private readonly int[] _childStarts;
    private readonly int[] _children;

    /// <summary>Per directory, how many of its children were removed; those sit at the end of its range.</summary>
    private int[]? _removedChildren;

    internal ScanTree(
        int root,
        int orphanage,
        long[] allocatedBytes,
        long[] statedBytes,
        int[] parents,
        EntryFlags[] flags,
        int[] nameStarts,
        char[] names,
        int[] childStarts,
        int[] children,
        int fileCount,
        int directoryCount,
        int orphanCount,
        int unreachableCount)
    {
        Root = root;
        Orphanage = orphanage;
        _allocatedBytes = allocatedBytes;
        _statedBytes = statedBytes;
        _parents = parents;
        _flags = flags;
        _nameStarts = nameStarts;
        _names = names;
        _childStarts = childStarts;
        _children = children;
        FileCount = fileCount;
        DirectoryCount = directoryCount;
        OrphanCount = orphanCount;
        UnreachableCount = unreachableCount;
    }

    /// <summary>Name shown for the node that collects entries whose directory was never reported.</summary>
    public const string OrphanageName = "[entries without a directory]";

    /// <summary>The node of the volume root.</summary>
    public int Root { get; }

    /// <summary>The node collecting entries whose directory was never reported, or -1 when there are none.</summary>
    public int Orphanage { get; }

    public int NodeCount => _parents.Length;

    /// <summary>Names that are files, links included.</summary>
    public int FileCount { get; private set; }

    public int DirectoryCount { get; private set; }

    /// <summary>Entries placed under <see cref="Orphanage"/>.</summary>
    public int OrphanCount { get; }

    /// <summary>Entries left out because their directories form a loop that never reaches the root.</summary>
    public int UnreachableCount { get; }

    /// <summary>Space occupied on the volume. For a directory: by everything below it.</summary>
    public long AllocatedBytes(int node) => _allocatedBytes[node];

    /// <summary>Size stated by the file. For a directory: summed over everything below it.</summary>
    public long StatedBytes(int node) => _statedBytes[node];

    /// <summary>The directory holding the node, or -1 for the root.</summary>
    public int Parent(int node) => _parents[node];

    public EntryFlags Flags(int node) => _flags[node];

    public bool IsDirectory(int node) => (_flags[node] & EntryFlags.Directory) != 0;

    public ReadOnlySpan<char> Name(int node) => _names.AsSpan(_nameStarts[node], _nameStarts[node + 1] - _nameStarts[node]);

    /// <summary>The nodes directly inside a directory, largest first.</summary>
    public ReadOnlySpan<int> Children(int node) => _children.AsSpan(_childStarts[node], ChildCount(node));

    private int ChildCount(int node) => _childStarts[node + 1] - _childStarts[node] - (_removedChildren?[node] ?? 0);

    /// <summary>
    /// Takes an entry and everything below it out of the tree, after it was deleted from the volume, and
    /// lowers the sizes of the directories above it. Call on one thread only; a reader on another thread
    /// may see the tree halfway through and should read again afterwards.
    /// </summary>
    public void Remove(int node)
    {
        var parent = _parents[node];
        if (parent < 0)
        {
            throw new InvalidOperationException("The root of the volume cannot be removed.");
        }

        var pending = new Stack<int>();
        pending.Push(node);
        while (pending.TryPop(out var current))
        {
            if (IsDirectory(current))
            {
                DirectoryCount--;
                foreach (var child in Children(current))
                {
                    pending.Push(child);
                }
            }
            else
            {
                FileCount--;
            }
        }

        var allocated = _allocatedBytes[node];
        var stated = _statedBytes[node];
        for (var above = parent; above >= 0; above = _parents[above])
        {
            _allocatedBytes[above] -= allocated;
            _statedBytes[above] -= stated;
        }

        // Move the entry behind its remaining siblings and shorten the range by one.
        var start = _childStarts[parent];
        var live = ChildCount(parent);
        var position = Array.IndexOf(_children, node, start, live);
        Array.Copy(_children, position + 1, _children, position, start + live - position - 1);
        _children[start + live - 1] = node;
        _removedChildren ??= new int[_parents.Length];
        _removedChildren[parent]++;

        // Every directory above became smaller and may now belong further down among its siblings.
        for (var above = parent; _parents[above] >= 0; above = _parents[above])
        {
            _children.AsSpan(_childStarts[_parents[above]], ChildCount(_parents[above])).Sort((left, right) =>
            {
                var bySize = _allocatedBytes[right].CompareTo(_allocatedBytes[left]);
                return bySize != 0 ? bySize : left.CompareTo(right);
            });
        }
    }

    /// <summary>The path from the root down to the node, the root first.</summary>
    public List<int> PathTo(int node)
    {
        var path = new List<int>();
        for (var current = node; current >= 0; current = _parents[current])
        {
            path.Add(current);
        }

        path.Reverse();
        return path;
    }

    /// <summary>The full path of a node below <paramref name="volume"/>, for example <c>C:\Users\me</c>.</summary>
    public string FullPath(int node, string volume)
    {
        var parts = new List<string>();
        for (var current = node; current >= 0 && current != Root; current = _parents[current])
        {
            parts.Add(new string(Name(current)));
        }

        parts.Add(volume.TrimEnd('\\', '/'));
        parts.Reverse();
        return parts.Count == 1 ? parts[0] + Path.DirectorySeparatorChar : string.Join(Path.DirectorySeparatorChar, parts);
    }
}
