using Brim.Core;
using Brim.Core.Protocol;
using Brim.Sessions;
using Brim.Usage;

namespace Brim.Tests;

public sealed class SavedScanAndRemovalTests : IDisposable
{
    private const EntryFlags File = EntryFlags.None;
    private const EntryFlags Directory = EntryFlags.Directory;

    private readonly string _directory = System.IO.Directory.CreateTempSubdirectory("brim-saved-").FullName;

    public void Dispose() => System.IO.Directory.Delete(_directory, recursive: true);

    /// <summary>
    /// C:\ with Users (alice: video.mp4 400, notes.txt 100; bob: a.zip 100), Windows (system.dll 300, and 50 of
    /// its own), pagefile.sys 100, a junction and a second name of video.mp4.
    /// </summary>
    private static ScanResult Result()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(5, 5, Directory, 0, 0, ".");
        builder.Add(10, 5, Directory, 0, 0, "Users");
        builder.Add(11, 10, Directory, 0, 0, "alice");
        builder.Add(12, 11, File, 400, 390, "video.mp4");
        builder.Add(13, 11, File, 100, 90, "notes \uD800 odd.txt");
        builder.Add(14, 10, Directory, 0, 0, "bob");
        builder.Add(15, 14, File, 100, 100, "a.zip");
        builder.Add(20, 5, Directory, 50, 0, "Windows");
        builder.Add(21, 20, File, 300, 300, "system.dll");
        builder.Add(30, 5, File, 100, 100, "pagefile.sys");
        builder.Add(12, 5, EntryFlags.Link, 0, 0, "video-link.mp4");
        builder.Add(40, 5, Directory | EntryFlags.ReparsePoint, 0, 0, "Documents and Settings");

        return new ScanResult(
            builder.Build(),
            new ScanDescription("C:", 2000, 1050, ScanStrategy.FileTable, false),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromMilliseconds(1500),
            [new ScanWarning("file-table record 16", "it has no name")],
            new DateTimeOffset(2026, 12, 6, 19, 40, 0, TimeSpan.FromHours(1)));
    }

    private static int Find(ScanTree tree, string name) =>
        Enumerable.Range(0, tree.NodeCount).Single(node => tree.Name(node).SequenceEqual(name));

    /// <summary>Every entry as path, flags and sizes, so two trees can be compared whatever their node numbers.</summary>
    private static List<string> Describe(ScanTree tree)
    {
        var lines = new List<string>();
        Visit(tree.Root);
        lines.Sort(StringComparer.Ordinal);
        return lines;

        void Visit(int node)
        {
            lines.Add($"{tree.FullPath(node, "C:")}|{tree.Flags(node)}|{tree.AllocatedBytes(node)}|{tree.StatedBytes(node)}");
            foreach (var child in tree.Children(node))
            {
                Visit(child);
            }
        }
    }

    [Fact]
    public void Saved_scan_comes_back_as_it_was()
    {
        var cache = new ScanCache(_directory, smallestKeptBytes: 0);
        var result = Result();

        cache.Save(result);
        var loaded = cache.Load("C:");

        Assert.NotNull(loaded);
        Assert.Equal(Describe(result.Tree), Describe(loaded.Tree));
        Assert.Equal(result.Description, loaded.Description);
        Assert.Equal(result.Warnings, loaded.Warnings);
        Assert.Equal(result.TotalDuration, loaded.TotalDuration);
        Assert.Equal(result.ScanDuration, loaded.ScanDuration);
        Assert.Equal(result.ScannedAt, loaded.ScannedAt);
        Assert.True(loaded.IsSaved);
        Assert.False(result.IsSaved);
        Assert.Equal((result.Tree.FileCount, result.Tree.DirectoryCount), (loaded.Tree.FileCount, loaded.Tree.DirectoryCount));
    }

    [Fact]
    public void Saving_again_replaces_the_scan_saved_before()
    {
        var cache = new ScanCache(_directory, smallestKeptBytes: 0);
        cache.Save(Result());

        var smaller = new ScanTreeBuilder();
        smaller.Add(1, 1, Directory, 0, 0, ".");
        smaller.Add(2, 1, File, 10, 10, "only.txt");
        cache.Save(Result() with { Tree = smaller.Build() });

        Assert.Equal(2, cache.Load("C:")!.Tree.NodeCount);
        Assert.Equal([cache.PathFor("C:")], System.IO.Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(64)]
    public void Saved_scan_comes_back_when_its_arrays_span_many_blocks(int blockLength)
    {
        var cache = new ScanCache(_directory, blockLength, smallestKeptBytes: 0);
        var result = Result();

        cache.Save(result);
        var loaded = cache.Load("C:");

        Assert.NotNull(loaded);
        Assert.Equal(Describe(result.Tree), Describe(loaded.Tree));
        Assert.Equal(result.Warnings, loaded.Warnings);

        // The block length is the file's own; a cache set up differently still reads it.
        Assert.Equal(Describe(result.Tree), Describe(new ScanCache(_directory, smallestKeptBytes: 0).Load("C:")!.Tree));
    }

    [Fact]
    public void Scan_saved_after_entries_were_removed_comes_back_without_them()
    {
        var cache = new ScanCache(_directory, smallestKeptBytes: 0);
        var result = Result();
        result.Tree.Remove(Find(result.Tree, "alice"));

        cache.Save(result);
        var loaded = cache.Load("C:")!;

        Assert.Equal(Describe(result.Tree), Describe(loaded.Tree));
        Assert.Equal((result.Tree.FileCount, result.Tree.DirectoryCount), (loaded.Tree.FileCount, loaded.Tree.DirectoryCount));
        Assert.DoesNotContain(Describe(loaded.Tree), line => line.Contains("alice"));

        // What was read back can be changed further.
        loaded.Tree.Remove(Find(loaded.Tree, "bob"));
        Assert.Empty(loaded.Tree.Children(Find(loaded.Tree, "Users")).ToArray());
    }

    [Fact]
    public void A_file_of_another_format_version_or_with_indexes_out_of_range_gives_no_scan()
    {
        var cache = new ScanCache(_directory, smallestKeptBytes: 0);
        var path = cache.PathFor("C:");
        cache.Save(Result());
        var bytes = System.IO.File.ReadAllBytes(path);

        // The version follows the eight bytes that say what the file is.
        var newer = (byte[])bytes.Clone();
        newer[8]++;
        System.IO.File.WriteAllBytes(path, newer);
        Assert.Null(cache.Load("C:"));

        // A tree whose root lies outside it: the number is stored right after the warnings.
        var result = Result() with { Warnings = [] };
        cache.Save(result);
        bytes = System.IO.File.ReadAllBytes(path);
        var rootAt = FirstIndexOf(bytes, BitConverter.GetBytes(result.Tree.Root).Concat(BitConverter.GetBytes(result.Tree.Orphanage)).ToArray());
        BitConverter.GetBytes(1_000_000).CopyTo(bytes, rootAt);
        System.IO.File.WriteAllBytes(path, bytes);
        Assert.Null(cache.Load("C:"));
    }

    private static int FirstIndexOf(byte[] bytes, byte[] pattern) => bytes.AsSpan().IndexOf(pattern);

    [Fact]
    public void Each_volume_keeps_its_own_saved_scan()
    {
        var cache = new ScanCache(_directory, smallestKeptBytes: 0);
        var other = new ScanTreeBuilder();
        other.Add(1, 1, Directory, 0, 0, ".");
        other.Add(2, 1, File, 10, 10, "only.txt");
        var onD = Result() with
        {
            Tree = other.Build(),
            Description = new ScanDescription("D:", 500, 10, ScanStrategy.DirectoryWalk, true),
        };

        cache.Save(Result());
        cache.Save(onD);

        Assert.Equal("C:", cache.Load("C:")!.Description.Volume);
        Assert.Equal(12, cache.Load("C:")!.Tree.NodeCount);
        Assert.Equal("D:", cache.Load("D:")!.Description.Volume);
        Assert.Equal(2, cache.Load("D:")!.Tree.NodeCount);
        Assert.Null(cache.Load("E:"));
        Assert.Equal(2, System.IO.Directory.GetFiles(_directory).Length);
    }

    [Fact]
    public void A_volume_is_the_same_however_it_is_spelled()
    {
        var cache = new ScanCache(_directory, smallestKeptBytes: 0);
        cache.Save(Result());

        Assert.NotNull(cache.Load("c:"));
        Assert.NotNull(cache.Load("C:/"));
        Assert.Equal(cache.PathFor("C:"), cache.PathFor(" c:" + System.IO.Path.DirectorySeparatorChar));
        Assert.NotEqual(cache.PathFor("C:"), cache.PathFor("C:/Users"));
        Assert.NotEqual(cache.PathFor("C:/Users"), cache.PathFor("C:/Windows"));
    }

    [Fact]
    public void The_latest_saved_scan_is_the_one_scanned_last()
    {
        var cache = new ScanCache(_directory, smallestKeptBytes: 0);
        Assert.Null(cache.LoadLatest());

        var onD = Result() with { Description = new ScanDescription("D:", 500, 10, ScanStrategy.FileTable, false) };
        cache.Save(onD with { ScannedAt = Result().ScannedAt.AddHours(1) });
        cache.Save(Result());

        Assert.Equal("D:", cache.LoadLatest()!.Description.Volume);

        // A latest file that cannot be read does not hide the older one.
        System.IO.File.WriteAllText(cache.PathFor("D:"), "not a scan");
        System.IO.File.SetLastWriteTime(cache.PathFor("D:"), Result().ScannedAt.AddHours(2).LocalDateTime);
        Assert.Equal("C:", cache.LoadLatest()!.Description.Volume);
    }

    [Fact]
    public void Nothing_saved_or_a_damaged_file_gives_no_scan()
    {
        var cache = new ScanCache(_directory, smallestKeptBytes: 0);
        var path = cache.PathFor("C:");
        Assert.Null(cache.Load("C:"));
        Assert.Null(cache.LoadLatest());

        System.IO.Directory.CreateDirectory(_directory);
        System.IO.File.WriteAllText(path, "not a scan");
        Assert.Null(cache.Load("C:"));
        Assert.Null(cache.LoadLatest());

        cache.Save(Result());
        var bytes = System.IO.File.ReadAllBytes(path);
        System.IO.File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);
        Assert.Null(cache.Load("C:"));
    }

    [Fact]
    public void Removing_a_file_lowers_every_directory_above_it()
    {
        var tree = Result().Tree;
        var video = Find(tree, "video.mp4");

        tree.Remove(video);

        Assert.Equal(100, tree.AllocatedBytes(Find(tree, "alice")));
        Assert.Equal(200, tree.AllocatedBytes(Find(tree, "Users")));
        Assert.Equal(650, tree.AllocatedBytes(tree.Root));
        Assert.Equal(700 - 390, tree.StatedBytes(tree.Root) - 280);
        Assert.Equal(1, tree.Children(Find(tree, "alice")).Length);
        Assert.Equal(5, tree.FileCount);
    }

    [Fact]
    public void Removing_a_directory_takes_everything_below_it_and_reorders_what_shrank()
    {
        var tree = Result().Tree;
        Assert.Equal("Users", new string(tree.Name(tree.Children(tree.Root)[0])));

        tree.Remove(Find(tree, "alice"));

        // Users fell from 600 to 100 and now comes after Windows (350).
        var names = tree.Children(tree.Root).ToArray().Select(node => new string(tree.Name(node))).ToArray();
        Assert.Equal(["Windows", "Users", "pagefile.sys", "video-link.mp4", "Documents and Settings"], names);
        Assert.Equal(["bob"], tree.Children(Find(tree, "Users")).ToArray().Select(node => new string(tree.Name(node))));
        Assert.Equal((4, 5), (tree.FileCount, tree.DirectoryCount));
        Assert.Equal(550, tree.AllocatedBytes(tree.Root));
    }

    [Fact]
    public void Removing_several_entries_of_one_directory_leaves_the_rest_in_order()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(1, 1, Directory, 0, 0, ".");
        for (var id = 2; id <= 11; id++)
        {
            builder.Add(id, 1, File, id * 10, id * 10, "f" + id);
        }

        var tree = builder.Build();

        tree.Remove(Find(tree, "f11"));
        tree.Remove(Find(tree, "f5"));
        tree.Remove(Find(tree, "f2"));

        Assert.Equal(
            ["f10", "f9", "f8", "f7", "f6", "f4", "f3"],
            tree.Children(tree.Root).ToArray().Select(node => new string(tree.Name(node))));
        Assert.Equal(470, tree.AllocatedBytes(tree.Root));
    }

    [Fact]
    public void The_root_cannot_be_removed()
    {
        var tree = Result().Tree;

        Assert.Throws<InvalidOperationException>(() => tree.Remove(tree.Root));
    }

    [Fact]
    public void Offers_deleting_for_files_and_directories_but_not_for_the_volume_or_links_elsewhere()
    {
        var usage = new UsageViewModel(Result());
        var tree = usage.Tree;

        Assert.True(usage.CanDelete(Find(tree, "video.mp4")));
        Assert.True(usage.CanDelete(Find(tree, "Users")));
        Assert.True(usage.CanDelete(Find(tree, "video-link.mp4")));
        Assert.False(usage.CanDelete(tree.Root));
        Assert.False(usage.CanDelete(Find(tree, "Documents and Settings")));
        Assert.False(usage.CanDelete(-1));
    }

    [Fact]
    public void Removing_the_selected_entry_updates_list_selection_and_figures()
    {
        var usage = new UsageViewModel(Result());
        var tree = usage.Tree;
        var alice = Find(tree, "alice");
        usage.Select(alice);
        usage.Reveal(Find(tree, "video.mp4"));
        var treeChanges = 0;
        usage.TreeChanged += () => treeChanges++;
        var usersRevision = usage.Rows.Single(row => row.Node == Find(tree, "Users")).Revision;

        usage.Remove(alice);

        Assert.DoesNotContain(usage.Rows, row => row.Node == alice || tree.Parent(row.Node) == alice);
        Assert.Equal(Find(tree, "Users"), usage.Selected);
        Assert.Equal(1, treeChanges);
        Assert.True(usage.Rows.Single(row => row.Node == Find(tree, "Users")).Revision > usersRevision);
        Assert.Contains("4 files, 5 directories", usage.Summarize());
    }

    [Fact]
    public void Removing_the_directory_on_the_map_moves_the_map_to_the_directory_above()
    {
        var usage = new UsageViewModel(Result());
        var tree = usage.Tree;
        usage.ZoomInto(Find(tree, "alice"));
        var zoomChanges = 0;
        usage.ZoomChanged += () => zoomChanges++;

        usage.Remove(Find(tree, "alice"));

        Assert.Equal((Find(tree, "Users"), 1), (usage.ZoomRoot, zoomChanges));
    }

    [Fact]
    public void Deleting_permanently_removes_a_directory_with_its_content_and_reports_what_is_missing()
    {
        var target = System.IO.Directory.CreateDirectory(Path.Combine(_directory, "to-delete")).FullName;
        System.IO.File.WriteAllText(Path.Combine(target, "inside.txt"), "x");
        var file = Path.Combine(_directory, "single.txt");
        System.IO.File.WriteAllText(file, "x");

        Assert.Null(FileActions.DeletePermanently(target));
        Assert.Null(FileActions.DeletePermanently(file));

        Assert.False(System.IO.Directory.Exists(target));
        Assert.False(System.IO.File.Exists(file));
        Assert.Equal("It no longer exists.", FileActions.DeletePermanently(file));
    }
}
