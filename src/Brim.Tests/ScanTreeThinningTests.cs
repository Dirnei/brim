using Brim.Core;
using Brim.Core.Protocol;
using Brim.Sessions;
using Brim.Usage;

namespace Brim.Tests;

public sealed class ScanTreeThinningTests : IDisposable
{
    private const EntryFlags Directory = EntryFlags.Directory;
    private const EntryFlags File = EntryFlags.None;

    private readonly string _directory = System.IO.Directory.CreateTempSubdirectory("brim-thin-").FullName;

    public void Dispose() => System.IO.Directory.Delete(_directory, recursive: true);

    /// <summary>
    /// Users 600 (alice 500: video.mp4 400, notes.txt 100; bob 100: a.zip 100), Windows 350 (system.dll 300
    /// and 50 of its own), pagefile.sys 100, a second name of video.mp4 and a junction, both without size.
    /// </summary>
    private static ScanTree Tree()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(5, 5, Directory, 0, 0, ".");
        builder.Add(10, 5, Directory, 0, 0, "Users");
        builder.Add(11, 10, Directory, 0, 0, "alice");
        builder.Add(12, 11, File, 400, 390, "video.mp4");
        builder.Add(13, 11, File, 100, 90, "notes.txt");
        builder.Add(14, 10, Directory, 0, 0, "bob");
        builder.Add(15, 14, File, 100, 100, "a.zip");
        builder.Add(20, 5, Directory, 50, 0, "Windows");
        builder.Add(21, 20, File, 300, 300, "system.dll");
        builder.Add(30, 5, File, 100, 100, "pagefile.sys");
        builder.Add(12, 5, EntryFlags.Link, 0, 0, "video-link.mp4");
        builder.Add(40, 5, Directory | EntryFlags.ReparsePoint, 0, 0, "Documents and Settings");
        return builder.Build();
    }

    private static int Find(ScanTree tree, string name) =>
        Enumerable.Range(0, tree.NodeCount).Single(node => tree.Name(node).SequenceEqual(name));

    private static string[] Names(ScanTree tree, int directory) =>
        tree.Children(directory).ToArray().Select(node => new string(tree.Name(node))).ToArray();

    [Fact]
    public void Small_entries_are_summed_up_per_directory_and_every_total_stays()
    {
        var full = Tree();

        var thin = ScanTreeThinning.Thin(full, 150);

        Assert.True(thin.IsThinned);
        Assert.False(full.IsThinned);
        Assert.Equal(["Users", "Windows", "[2 smaller files]"], Names(thin, thin.Root));
        Assert.Equal(["alice", "[1 smaller file]"], Names(thin, Find(thin, "Users")));
        Assert.Equal(["system.dll"], Names(thin, Find(thin, "Windows")));

        Assert.Equal(full.AllocatedBytes(full.Root), thin.AllocatedBytes(thin.Root));
        Assert.Equal(full.StatedBytes(full.Root), thin.StatedBytes(thin.Root));
        foreach (var name in new[] { "Users", "alice", "Windows", "video.mp4", "system.dll" })
        {
            Assert.Equal(full.AllocatedBytes(Find(full, name)), thin.AllocatedBytes(Find(thin, name)));
            Assert.Equal(full.StatedBytes(Find(full, name)), thin.StatedBytes(Find(thin, name)));
            Assert.Equal(full.Flags(Find(full, name)), thin.Flags(Find(thin, name)));
        }

        // The counts are those of the volume, not of what is left in the tree.
        Assert.Equal((full.FileCount, full.DirectoryCount), (thin.FileCount, thin.DirectoryCount));
        Assert.Equal(9, thin.NodeCount);
    }

    [Fact]
    public void A_summary_knows_what_it_stands_for()
    {
        var thin = ScanTreeThinning.Thin(Tree(), 150);

        // pagefile.sys, the second name of the video and the junction.
        var atRoot = Find(thin, "[2 smaller files]");
        Assert.True(thin.IsSummary(atRoot));
        Assert.False(thin.IsDirectory(atRoot));
        Assert.Equal((2, 1), (thin.SummarizedFiles(atRoot), thin.SummarizedDirectories(atRoot)));
        Assert.Equal(100, thin.AllocatedBytes(atRoot));

        // bob went as a whole, with the file in it.
        var inUsers = Find(thin, "[1 smaller file]");
        Assert.Equal((1, 1), (thin.SummarizedFiles(inUsers), thin.SummarizedDirectories(inUsers)));
        Assert.Equal(100, thin.AllocatedBytes(inUsers));

        Assert.False(thin.IsSummary(Find(thin, "Users")));
        Assert.False(thin.IsSummary(Find(thin, "video.mp4")));
    }

    [Fact]
    public void One_small_file_by_itself_keeps_its_name()
    {
        var thin = ScanTreeThinning.Thin(Tree(), 150);

        // notes.txt is below the threshold, but a sum of one file would save nothing.
        Assert.Equal(["video.mp4", "notes.txt"], Names(thin, Find(thin, "alice")));
        Assert.False(thin.IsSummary(Find(thin, "notes.txt")));
    }

    [Fact]
    public void Directories_holding_only_empty_directories_are_named_as_such()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(1, 1, Directory, 0, 0, ".");
        builder.Add(2, 1, File, 500, 500, "big.bin");
        builder.Add(3, 1, Directory, 0, 0, "empty");
        builder.Add(4, 3, Directory, 0, 0, "also empty");

        var thin = ScanTreeThinning.Thin(builder.Build(), 150);

        Assert.Equal(["big.bin", "[2 small directories]"], Names(thin, thin.Root));
    }

    [Fact]
    public void Keeping_everything_only_leaves_out_what_was_removed()
    {
        var full = Tree();
        full.Remove(Find(full, "bob"));

        var copy = ScanTreeThinning.Thin(full, 0);

        Assert.False(copy.IsThinned);
        Assert.Equal(full.NodeCount - 2, copy.NodeCount);
        Assert.Equal(["alice"], Names(copy, Find(copy, "Users")));
        Assert.Equal(full.AllocatedBytes(full.Root), copy.AllocatedBytes(copy.Root));
        Assert.Equal((full.FileCount, full.DirectoryCount), (copy.FileCount, copy.DirectoryCount));
    }

    [Fact]
    public void Thinning_a_thinned_tree_again_changes_nothing_and_a_higher_threshold_merges_the_sums()
    {
        var thin = ScanTreeThinning.Thin(Tree(), 150);

        var again = ScanTreeThinning.Thin(thin, 150);
        Assert.Equal(Names(thin, thin.Root), Names(again, again.Root));
        Assert.Equal(thin.NodeCount, again.NodeCount);

        // At 450 only Users, alice and the root are large enough; Windows joins what was summed before.
        var coarser = ScanTreeThinning.Thin(thin, 450);
        Assert.Equal(["Users", "[3 smaller files]"], Names(coarser, coarser.Root));
        var summary = Find(coarser, "[3 smaller files]");
        Assert.Equal((3, 2), (coarser.SummarizedFiles(summary), coarser.SummarizedDirectories(summary)));
        Assert.Equal(450, coarser.AllocatedBytes(summary));
        Assert.Equal(1050, coarser.AllocatedBytes(coarser.Root));
    }

    [Fact]
    public void Removing_a_directory_with_a_summary_lowers_the_counts_by_what_the_summary_stood_for()
    {
        var thin = ScanTreeThinning.Thin(Tree(), 150);
        var (files, directories) = (thin.FileCount, thin.DirectoryCount);

        // Users holds alice with two files, and the sum of bob with one.
        thin.Remove(Find(thin, "Users"));

        Assert.Equal((files - 3, directories - 3), (thin.FileCount, thin.DirectoryCount));
        Assert.Equal(450, thin.AllocatedBytes(thin.Root));
    }

    [Fact]
    public void A_summary_cannot_be_deleted_but_what_is_next_to_it_can()
    {
        var thin = ScanTreeThinning.Thin(Tree(), 150);
        var usage = new UsageViewModel(Result(thin));

        Assert.False(usage.CanDelete(Find(thin, "[2 smaller files]")));
        Assert.True(usage.CanDelete(Find(thin, "Windows")));
    }

    [Fact]
    public void The_cache_saves_a_thinned_copy_and_leaves_the_scan_in_memory_complete()
    {
        var full = Tree();
        var cache = new ScanCache(_directory, smallestKeptBytes: 150);

        cache.Save(Result(full));
        var loaded = cache.Load("C:")!;

        Assert.Equal(12, full.NodeCount);
        Assert.False(full.IsThinned);
        Assert.True(loaded.Tree.IsThinned);
        Assert.Equal(["Users", "Windows", "[2 smaller files]"], Names(loaded.Tree, loaded.Tree.Root));
        var summary = Find(loaded.Tree, "[2 smaller files]");
        Assert.Equal((2, 1), (loaded.Tree.SummarizedFiles(summary), loaded.Tree.SummarizedDirectories(summary)));
        Assert.Equal(1050, loaded.Tree.AllocatedBytes(loaded.Tree.Root));
        Assert.Equal((full.FileCount, full.DirectoryCount), (loaded.Tree.FileCount, loaded.Tree.DirectoryCount));
    }

    [Fact]
    public void By_default_the_cache_sums_up_what_is_below_64_KB()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(1, 1, Directory, 0, 0, ".");
        builder.Add(2, 1, File, 64 << 10, 64 << 10, "kept.bin");
        builder.Add(3, 1, File, (64 << 10) - 4096, 60000, "small-1.bin");
        builder.Add(4, 1, File, 4096, 10, "small-2.bin");
        var cache = new ScanCache(_directory);

        cache.Save(Result(builder.Build()));

        var tree = cache.Load("C:")!.Tree;
        Assert.Equal(64 << 10, cache.SmallestKeptBytes);
        Assert.Equal(["kept.bin", "[2 smaller files]"], Names(tree, tree.Root));
        Assert.Equal(2 * (64 << 10), tree.AllocatedBytes(tree.Root));
        Assert.Equal((64 << 10) + 60010, tree.StatedBytes(tree.Root));
    }

    private static ScanResult Result(ScanTree tree) => new(
        tree,
        new ScanDescription("C:", 2000, 1050, ScanStrategy.FileTable, false),
        TimeSpan.FromSeconds(1),
        TimeSpan.FromMilliseconds(1500),
        [],
        new DateTimeOffset(2026, 12, 6, 19, 40, 0, TimeSpan.FromHours(1)));
}
