using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Brim.Core;
using Brim.Sessions;

namespace Brim.Usage;

/// <summary>One line of the directory list.</summary>
/// <param name="Depth">How far below the volume root the node lies.</param>
/// <param name="Revision">Raised when the line must be drawn again because its figures changed.</param>
internal sealed record UsageRow(int Node, int Depth, bool IsExpanded, int Revision = 0);

/// <summary>A list that can take in or drop many rows with one notification.</summary>
internal sealed class UsageRowCollection : ObservableCollection<UsageRow>
{
    public void InsertRange(int index, List<UsageRow> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        ((List<UsageRow>)Items).InsertRange(index, rows);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, rows, index));
    }

    public void RemoveRange(int index, int count)
    {
        if (count == 0)
        {
            return;
        }

        var items = (List<UsageRow>)Items;
        var removed = items.GetRange(index, count);
        items.RemoveRange(index, count);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
    }
}

/// <summary>
/// What the user sees of a finished scan and does with it: which directory the treemap shows, which
/// entry is selected, and which directories are open in the list. Knows nothing about controls.
/// </summary>
internal sealed class UsageViewModel
{
    public UsageViewModel(ScanResult result)
    {
        Result = result;
        Tree = result.Tree;
        ZoomRoot = Tree.Root;
        Rows.Add(new UsageRow(Tree.Root, 0, IsExpanded: false));
        Toggle(0);
    }

    public ScanResult Result { get; }

    public ScanTree Tree { get; }

    /// <summary>The lines of the directory list: the root and whatever is open below it, largest first.</summary>
    public UsageRowCollection Rows { get; } = [];

    /// <summary>The directory the treemap shows.</summary>
    public int ZoomRoot { get; private set; }

    /// <summary>The directories from the volume root down to <see cref="ZoomRoot"/>.</summary>
    public List<int> ZoomPath => Tree.PathTo(ZoomRoot);

    /// <summary>The selected entry, or -1.</summary>
    public int Selected { get; private set; } = -1;

    public event Action? ZoomChanged;

    public event Action? SelectionChanged;

    /// <summary>An entry was removed; sizes and counts are different now.</summary>
    public event Action? TreeChanged;

    /// <summary>
    /// Whether an entry can be deleted from here: not the volume itself, not a placeholder, not a link to
    /// elsewhere, and not a sum of smaller entries, which names nothing on the volume.
    /// </summary>
    public bool CanDelete(int node) =>
        node >= 0
        && node != Tree.Root
        && !Tree.IsSummary(node)
        && node != Tree.Orphanage
        && Tree.Parent(node) != Tree.Orphanage
        && (Tree.Flags(node) & EntryFlags.ReparsePoint) == 0;

    /// <summary>Takes an entry that was deleted from the volume out of the result.</summary>
    public void Remove(int node)
    {
        var parent = Tree.Parent(node);
        var zoomMoves = Tree.PathTo(ZoomRoot).Contains(node);

        var rowIndex = -1;
        for (var index = 0; index < Rows.Count; index++)
        {
            if (Rows[index].Node == node)
            {
                rowIndex = index;
                break;
            }
        }

        if (rowIndex >= 0)
        {
            var end = rowIndex + 1;
            while (end < Rows.Count && Rows[end].Depth > Rows[rowIndex].Depth)
            {
                end++;
            }

            Rows.RemoveRange(rowIndex, end - rowIndex);
        }

        Tree.Remove(node);

        // The lines of the directories above show sizes that have just changed.
        var above = new HashSet<int>(Tree.PathTo(parent));
        for (var index = 0; index < Rows.Count; index++)
        {
            if (above.Contains(Rows[index].Node))
            {
                Rows[index] = Rows[index] with { Revision = Rows[index].Revision + 1 };
            }
        }

        if (zoomMoves)
        {
            ZoomRoot = parent;
        }

        Selected = parent;
        TreeChanged?.Invoke();
        if (zoomMoves)
        {
            ZoomChanged?.Invoke();
        }

        SelectionChanged?.Invoke();
    }

    public string NameOf(int node) =>
        node == Tree.Root ? Result.Description.Volume : new string(Tree.Name(node));

    public string PathOf(int node) => Tree.FullPath(node, Result.Description.Volume);

    /// <summary>The node's share of the directory holding it, between 0 and 1. The root holds all of itself.</summary>
    public double ShareOfParent(int node)
    {
        var parent = Tree.Parent(node);
        if (parent < 0)
        {
            return 1;
        }

        var whole = Tree.AllocatedBytes(parent);
        return whole > 0 ? (double)Tree.AllocatedBytes(node) / whole : 0;
    }

    /// <summary>Path and sizes of the selected entry, for display.</summary>
    public string DescribeSelection()
    {
        if (Selected < 0)
        {
            return "";
        }

        var kind = (Tree.Flags(Selected) & EntryFlags.Link) != 0 ? "  (link: its data is counted at another name)"
            : (Tree.Flags(Selected) & EntryFlags.ReparsePoint) != 0 ? "  (link to another location)"
            : "";
        return $"{PathOf(Selected)}    {ByteSize.Format(Tree.AllocatedBytes(Selected))} on disk, {ByteSize.Format(Tree.StatedBytes(Selected))} stated{kind}";
    }

    public void Select(int node)
    {
        if (node == Selected)
        {
            return;
        }

        Selected = node;
        SelectionChanged?.Invoke();
    }

    /// <summary>Shows a directory in the treemap. For a file, the directory holding it.</summary>
    public void ZoomInto(int node)
    {
        var directory = Tree.IsDirectory(node) ? node : Tree.Parent(node);
        if (directory < 0 || directory == ZoomRoot)
        {
            return;
        }

        ZoomRoot = directory;
        ZoomChanged?.Invoke();
    }

    /// <summary>Goes back to a directory on <see cref="ZoomPath"/>.</summary>
    public void ZoomOutTo(int pathIndex)
    {
        var path = ZoomPath;
        if (pathIndex >= 0 && pathIndex < path.Count)
        {
            ZoomInto(path[pathIndex]);
        }
    }

    /// <summary>Goes one directory up, if there is one.</summary>
    public void ZoomOut()
    {
        var parent = Tree.Parent(ZoomRoot);
        if (parent >= 0)
        {
            ZoomInto(parent);
        }
    }

    /// <summary>Opens or closes the directory in a line of the list.</summary>
    public void Toggle(int rowIndex)
    {
        var row = Rows[rowIndex];
        if (!Tree.IsDirectory(row.Node) || Tree.Children(row.Node).IsEmpty)
        {
            return;
        }

        if (row.IsExpanded)
        {
            var end = rowIndex + 1;
            while (end < Rows.Count && Rows[end].Depth > row.Depth)
            {
                end++;
            }

            Rows.RemoveRange(rowIndex + 1, end - rowIndex - 1);
        }
        else
        {
            var children = Tree.Children(row.Node);
            var rows = new List<UsageRow>(children.Length);
            foreach (var child in children)
            {
                rows.Add(new UsageRow(child, row.Depth + 1, IsExpanded: false));
            }

            Rows.InsertRange(rowIndex + 1, rows);
        }

        Rows[rowIndex] = row with { IsExpanded = !row.IsExpanded };
    }

    /// <summary>Opens every directory above a node so that its line exists, and returns that line's index.</summary>
    public int Reveal(int node)
    {
        var path = Tree.PathTo(node);
        var rowIndex = 0;
        for (var step = 0; step < path.Count; step++)
        {
            while (rowIndex < Rows.Count && Rows[rowIndex].Node != path[step])
            {
                rowIndex++;
            }

            if (rowIndex == Rows.Count)
            {
                return -1;
            }

            if (step < path.Count - 1 && !Rows[rowIndex].IsExpanded)
            {
                Toggle(rowIndex);
            }
        }

        return rowIndex;
    }

    /// <summary>The result in a few words: totals, duration, how it was scanned.</summary>
    public string Summarize()
    {
        var description = Result.Description;
        var strategy = description.Strategy == ScanStrategy.FileTable ? "file table" : "directory walk";
        var approximate = description.IsApproximate ? "  ·  sizes are approximate" : "";
        return $"{ByteSize.Format(Tree.AllocatedBytes(Tree.Root))} on disk{(description.IsApproximate ? " (approximate)" : "")} of {ByteSize.Format(description.UsedBytes)} in use"
            + $"  ·  {Tree.FileCount:N0} files, {Tree.DirectoryCount:N0} directories"
            + $"  ·  {Result.TotalDuration.TotalSeconds:F1} s by {strategy}{approximate}";
    }
}
