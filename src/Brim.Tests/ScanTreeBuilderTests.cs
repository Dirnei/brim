using Brim.Core;
using Brim.Sessions;

namespace Brim.Tests;

public class ScanTreeBuilderTests
{
    private const EntryFlags File = EntryFlags.None;
    private const EntryFlags Directory = EntryFlags.Directory;

    private static string[] Names(ScanTree tree, ReadOnlySpan<int> nodes)
    {
        var names = new string[nodes.Length];
        for (var i = 0; i < nodes.Length; i++)
        {
            names[i] = new string(tree.Name(nodes[i]));
        }

        return names;
    }

    private static int Find(ScanTree tree, string name) =>
        Enumerable.Range(0, tree.NodeCount).Single(node => tree.Name(node).SequenceEqual(name));

    [Fact]
    public void Links_children_that_arrive_before_their_directory()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(30, 20, File, 4096, 100, "deep.txt");
        builder.Add(20, 10, Directory, 0, 0, "inner");
        builder.Add(10, 5, Directory, 0, 0, "outer");
        builder.Add(5, 5, Directory, 0, 0, ".");

        var tree = builder.Build();

        Assert.Equal(["outer"], Names(tree, tree.Children(tree.Root)));
        Assert.Equal(["inner"], Names(tree, tree.Children(Find(tree, "outer"))));
        Assert.Equal(["deep.txt"], Names(tree, tree.Children(Find(tree, "inner"))));
        Assert.Equal(-1, tree.Parent(tree.Root));
        Assert.Equal(@"C:\outer\inner\deep.txt", tree.FullPath(Find(tree, "deep.txt"), "C:"));
        Assert.Equal(@"C:\", tree.FullPath(tree.Root, "C:"));
        Assert.Equal((1, 3, 0, 0), (tree.FileCount, tree.DirectoryCount, tree.OrphanCount, tree.UnreachableCount));
        Assert.Equal(-1, tree.Orphanage);
    }

    [Fact]
    public void Sums_sizes_upwards_so_every_directory_equals_its_children_plus_its_own_space()
    {
        var random = new Random(7);
        var builder = new ScanTreeBuilder();
        var directoryIds = new List<long> { 1 };
        var own = new Dictionary<string, (long Allocated, long Stated)> { ["."] = (0, 0) };
        builder.Add(1, 1, Directory, 0, 0, ".");
        for (var id = 2; id <= 5000; id++)
        {
            var parent = directoryIds[random.Next(directoryIds.Count)];
            var isDirectory = id % 3 == 0;
            var sizes = (Allocated: (long)random.Next(0, 100_000), Stated: (long)random.Next(0, 100_000));
            builder.Add(id, parent, isDirectory ? Directory : File, sizes.Allocated, sizes.Stated, "n" + id);
            own["n" + id] = sizes;
            if (isDirectory)
            {
                directoryIds.Add(id);
            }
        }

        var tree = builder.Build();

        Assert.Equal((0, 0, 5000), (tree.OrphanCount, tree.UnreachableCount, tree.NodeCount));
        for (var node = 0; node < tree.NodeCount; node++)
        {
            var expected = own[new string(tree.Name(node))];
            foreach (var child in tree.Children(node))
            {
                expected.Allocated += tree.AllocatedBytes(child);
                expected.Stated += tree.StatedBytes(child);
                Assert.Equal(node, tree.Parent(child));
            }

            Assert.Equal(expected, (tree.AllocatedBytes(node), tree.StatedBytes(node)));
        }

        Assert.Equal(own.Values.Sum(sizes => sizes.Allocated), tree.AllocatedBytes(tree.Root));
    }

    [Fact]
    public void Gives_a_directory_the_sum_of_its_children_plus_its_own_space()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(5, 5, Directory, 0, 0, ".");
        builder.Add(10, 5, Directory, 4096, 0, "docs");
        builder.Add(11, 10, File, 8192, 5000, "a.pdf");
        builder.Add(12, 10, File, 12288, 9000, "b.pdf");
        builder.Add(13, 10, Directory, 0, 0, "empty");
        builder.Add(14, 5, File, 100, 50, "root.txt");

        var tree = builder.Build();

        var docs = Find(tree, "docs");
        Assert.Equal((4096 + 8192 + 12288, 14000), (tree.AllocatedBytes(docs), tree.StatedBytes(docs)));
        Assert.Equal((4096 + 8192 + 12288 + 100, 14050), (tree.AllocatedBytes(tree.Root), tree.StatedBytes(tree.Root)));
        Assert.Equal(0, tree.AllocatedBytes(Find(tree, "empty")));
    }

    [Fact]
    public void Orders_children_by_size_largest_first()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(5, 5, Directory, 0, 0, ".");
        builder.Add(10, 5, File, 100, 100, "small");
        builder.Add(11, 5, Directory, 0, 0, "folder");
        builder.Add(12, 11, File, 5000, 5000, "inside");
        builder.Add(13, 5, File, 900, 900, "medium");
        builder.Add(14, 5, File, 900, 900, "medium-too");

        var tree = builder.Build();

        Assert.Equal(["folder", "medium", "medium-too", "small"], Names(tree, tree.Children(tree.Root)));
    }

    [Fact]
    public void Keeps_an_entry_whose_directory_never_arrived_under_a_placeholder()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(5, 5, Directory, 0, 0, ".");
        builder.Add(10, 5, File, 100, 100, "known.txt");
        builder.Add(20, 999, File, 7000, 6000, "lost.txt");
        builder.Add(21, 998, Directory, 0, 0, "lost-folder");
        builder.Add(22, 21, File, 3000, 3000, "inside-lost-folder.txt");

        var tree = builder.Build();

        Assert.Equal(2, tree.OrphanCount);
        Assert.Equal(ScanTree.OrphanageName, new string(tree.Name(tree.Orphanage)));
        Assert.Equal(tree.Root, tree.Parent(tree.Orphanage));
        Assert.Equal(["lost.txt", "lost-folder"], Names(tree, tree.Children(tree.Orphanage)));
        Assert.Equal(10_000, tree.AllocatedBytes(tree.Orphanage));
        Assert.Equal(10_100, tree.AllocatedBytes(tree.Root));
    }

    [Fact]
    public void Gives_every_name_of_a_file_its_own_node()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(5, 5, Directory, 0, 0, ".");
        builder.Add(10, 5, Directory, 0, 0, "a");
        builder.Add(11, 5, Directory, 0, 0, "b");
        builder.Add(50, 10, File, 1 << 20, 1 << 20, "original.bin");
        builder.Add(50, 11, EntryFlags.Link, 0, 0, "second-name.bin");

        var tree = builder.Build();

        Assert.Equal(1 << 20, tree.AllocatedBytes(Find(tree, "a")));
        Assert.Equal(0, tree.AllocatedBytes(Find(tree, "b")));
        Assert.Equal(EntryFlags.Link, tree.Flags(Find(tree, "second-name.bin")));
        Assert.Equal(1 << 20, tree.AllocatedBytes(tree.Root));
    }

    [Fact]
    public void Leaves_out_directories_that_only_contain_each_other()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(5, 5, Directory, 0, 0, ".");
        builder.Add(10, 11, Directory, 0, 0, "loop-a");
        builder.Add(11, 10, Directory, 0, 0, "loop-b");
        builder.Add(12, 5, File, 10, 10, "fine.txt");

        var tree = builder.Build();

        Assert.Equal(2, tree.UnreachableCount);
        Assert.Equal(["fine.txt"], Names(tree, tree.Children(tree.Root)));
    }

    [Fact]
    public void Fails_when_the_scan_reported_no_root()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(10, 5, File, 100, 100, "alone.txt");

        Assert.Throws<InvalidDataException>(() => builder.Build());
    }

    [Fact]
    public void Grows_past_its_first_capacity()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(1, 1, Directory, 0, 0, ".");
        for (var id = 2; id <= 200_000; id++)
        {
            builder.Add(id, 1, File, 1, 1, "file-with-a-longer-name-" + id);
        }

        var tree = builder.Build();

        Assert.Equal(199_999, tree.Children(tree.Root).Length);
        Assert.Equal(199_999, tree.AllocatedBytes(tree.Root));
    }
}
