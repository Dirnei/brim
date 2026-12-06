using System.Globalization;
using Brim.Core;

namespace Brim.Sessions;

/// <summary>
/// Makes a smaller copy of a scan for keeping. Directories keep their exact sizes, so the picture of where
/// the space went stays the same; what goes is the long tail of small entries, which in each directory
/// are replaced by one node that sums them up.
/// </summary>
internal static class ScanTreeThinning
{
    /// <summary>
    /// Copies the tree without the entries that occupy less than <paramref name="smallestKeptBytes"/> and
    /// without the entries that were removed from it. A directory below that size goes together with
    /// everything in it. Zero keeps every entry.
    /// </summary>
    public static ScanTree Thin(ScanTree tree, long smallestKeptBytes)
    {
        var count = tree.NodeCount;

        // Every entry still in the tree, each directory before what is in it.
        var order = new int[count];
        var visited = 0;
        order[visited++] = tree.Root;
        for (var next = 0; next < visited; next++)
        {
            foreach (var child in tree.Children(order[next]))
            {
                order[visited++] = child;
            }
        }

        // Files and directories at and below each entry, itself included, added up from the leaves.
        var files = new int[count];
        var directories = new int[count];
        for (var index = visited - 1; index >= 0; index--)
        {
            var node = order[index];
            if (tree.IsSummary(node))
            {
                files[node] += tree.SummarizedFiles(node);
                directories[node] += tree.SummarizedDirectories(node);
            }
            else if (tree.IsDirectory(node))
            {
                directories[node]++;
            }
            else
            {
                files[node]++;
            }

            var parent = tree.Parent(node);
            if (parent >= 0)
            {
                files[parent] += files[node];
                directories[parent] += directories[node];
            }
        }

        var builder = new ScanTreeBuilder();
        var summarizedFiles = new List<int>();
        var summarizedDirectories = new List<int>();
        var anySummary = false;
        var orphanage = -1;

        // Identifiers for the builder: an entry's node number plus one; a summary gets one past all of those.
        var pending = new Stack<int>();
        pending.Push(tree.Root);
        Add(tree.Root, tree.Root, OwnBytes(tree, tree.Root));
        while (pending.TryPop(out var directory))
        {
            var children = tree.Children(directory);
            var small = 0;
            foreach (var child in children)
            {
                if (IsSmall(child))
                {
                    small++;
                }
            }

            long summedAllocated = 0, summedStated = 0;
            int summedFiles = 0, summedDirectories = 0;
            foreach (var child in children)
            {
                // One small file by itself is kept: a sum of one entry would save nothing and lose its name.
                var summed = IsSmall(child) && (small > 1 || tree.IsDirectory(child) || tree.IsSummary(child));
                if (summed)
                {
                    summedAllocated += tree.AllocatedBytes(child);
                    summedStated += tree.StatedBytes(child);
                    summedFiles += files[child];
                    summedDirectories += directories[child];
                    continue;
                }

                if (tree.IsSummary(child))
                {
                    AddSummary(directory, tree.AllocatedBytes(child), tree.StatedBytes(child), files[child], directories[child]);
                    continue;
                }

                Add(child, directory, OwnBytes(tree, child));
                if (child == tree.Orphanage)
                {
                    orphanage = builder.Count - 1;
                }

                if (tree.IsDirectory(child))
                {
                    pending.Push(child);
                }
            }

            if (summedFiles + summedDirectories > 0)
            {
                AddSummary(directory, summedAllocated, summedStated, summedFiles, summedDirectories);
            }
        }

        var built = builder.Build();
        var arrays = built.Arrays;
        return new ScanTree(
            built.Root,
            orphanage,
            arrays.AllocatedBytes,
            arrays.StatedBytes,
            arrays.Parents,
            arrays.Flags,
            arrays.NameStarts,
            arrays.Names,
            arrays.ChildStarts,
            arrays.Children,
            tree.FileCount,
            tree.DirectoryCount,
            tree.OrphanCount,
            tree.UnreachableCount,
            anySummary ? [.. summarizedFiles] : null,
            anySummary ? [.. summarizedDirectories] : null);

        bool IsSmall(int node) => tree.AllocatedBytes(node) < smallestKeptBytes;

        void Add(int node, int parent, (long Allocated, long Stated) own)
        {
            builder.Add(node + 1, parent + 1, tree.Flags(node), own.Allocated, own.Stated, tree.Name(node));
            summarizedFiles.Add(0);
            summarizedDirectories.Add(0);
        }

        void AddSummary(int parent, long allocated, long stated, int fileCount, int directoryCount)
        {
            // The builder takes the nodes in the order they are added, so the lists stay in step with it.
            builder.Add(count + 1 + parent, parent + 1, EntryFlags.None, allocated, stated, SummaryName(fileCount, directoryCount));
            summarizedFiles.Add(fileCount);
            summarizedDirectories.Add(directoryCount);
            anySummary = true;
        }
    }

    /// <summary>The name a summary node goes by, for example <c>[1,204 smaller files]</c>.</summary>
    public static string SummaryName(int files, int directories)
    {
        var culture = CultureInfo.InvariantCulture;
        return files > 0
            ? string.Create(culture, $"[{files:N0} smaller {(files == 1 ? "file" : "files")}]")
            : string.Create(culture, $"[{directories:N0} small {(directories == 1 ? "directory" : "directories")}]");
    }

    /// <summary>What an entry occupies by itself: the tree holds totals, the builder adds them up again.</summary>
    private static (long Allocated, long Stated) OwnBytes(ScanTree tree, int node)
    {
        var allocated = tree.AllocatedBytes(node);
        var stated = tree.StatedBytes(node);
        foreach (var child in tree.Children(node))
        {
            allocated -= tree.AllocatedBytes(child);
            stated -= tree.StatedBytes(child);
        }

        return (allocated, stated);
    }
}
