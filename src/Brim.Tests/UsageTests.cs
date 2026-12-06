using Brim.Core;
using Brim.Core.Protocol;
using Brim.Sessions;
using Brim.Usage;

namespace Brim.Tests;

public class UsageTests
{
    private const EntryFlags File = EntryFlags.None;
    private const EntryFlags Directory = EntryFlags.Directory;

    /// <summary>
    /// C:\ with Users (600: alice 500 with video.mp4 400 and notes.txt 100; bob 100 with a.zip 100),
    /// Windows (300: system.dll 300), a link of 0 bytes and pagefile.sys (100).
    /// </summary>
    private static UsageViewModel Usage(ScanStrategy strategy = ScanStrategy.FileTable)
    {
        var builder = new ScanTreeBuilder();
        builder.Add(5, 5, Directory, 0, 0, ".");
        builder.Add(10, 5, Directory, 0, 0, "Users");
        builder.Add(11, 10, Directory, 0, 0, "alice");
        builder.Add(12, 11, File, 400, 390, "video.mp4");
        builder.Add(13, 11, File, 100, 90, "notes.txt");
        builder.Add(14, 10, Directory, 0, 0, "bob");
        builder.Add(15, 14, File, 100, 100, "a.zip");
        builder.Add(20, 5, Directory, 0, 0, "Windows");
        builder.Add(21, 20, File, 300, 300, "system.dll");
        builder.Add(30, 5, File, 100, 100, "pagefile.sys");
        builder.Add(12, 5, EntryFlags.Link, 0, 0, "video-link.mp4");

        var description = new ScanDescription("C:", 2000, 1000, strategy, strategy.IsApproximate());
        return new UsageViewModel(new ScanResult(
            builder.Build(), description, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1.5), [new ScanWarning("x", "y")], DateTimeOffset.Now));
    }

    private static int Find(UsageViewModel usage, string name) =>
        Enumerable.Range(0, usage.Tree.NodeCount).Single(node => usage.Tree.Name(node).SequenceEqual(name));

    private static string[] RowNames(UsageViewModel usage) =>
        [.. usage.Rows.Select(row => new string(' ', row.Depth) + usage.NameOf(row.Node))];

    [Fact]
    public void List_starts_with_the_volume_open_and_its_entries_largest_first()
    {
        var usage = Usage();

        Assert.Equal(["C:", " Users", " Windows", " pagefile.sys", " video-link.mp4"], RowNames(usage));
        Assert.True(usage.Rows[0].IsExpanded);
    }

    [Fact]
    public void List_shows_each_entry_as_a_share_of_its_directory()
    {
        var usage = Usage();

        Assert.Equal(1.0, usage.ShareOfParent(usage.Tree.Root));
        Assert.Equal(0.6, usage.ShareOfParent(Find(usage, "Users")), 6);
        Assert.Equal(0.8, usage.ShareOfParent(Find(usage, "video.mp4")), 6);
        Assert.Equal(0.0, usage.ShareOfParent(Find(usage, "video-link.mp4")));
    }

    [Fact]
    public void Opening_and_closing_a_directory_adds_and_removes_everything_below_it()
    {
        var usage = Usage();

        usage.Toggle(1);
        usage.Toggle(2);
        Assert.Equal(
            ["C:", " Users", "  alice", "   video.mp4", "   notes.txt", "  bob", " Windows", " pagefile.sys", " video-link.mp4"],
            RowNames(usage));

        usage.Toggle(1);
        Assert.Equal(["C:", " Users", " Windows", " pagefile.sys", " video-link.mp4"], RowNames(usage));
        Assert.False(usage.Rows[1].IsExpanded);
    }

    [Fact]
    public void Toggling_a_file_does_nothing()
    {
        var usage = Usage();

        usage.Toggle(3);

        Assert.Equal(5, usage.Rows.Count);
    }

    [Fact]
    public void Selecting_in_the_treemap_opens_the_list_down_to_that_entry()
    {
        var usage = Usage();
        var notes = Find(usage, "notes.txt");
        var changes = 0;
        usage.SelectionChanged += () => changes++;

        usage.Select(notes);
        var rowIndex = usage.Reveal(notes);

        Assert.Equal(notes, usage.Rows[rowIndex].Node);
        Assert.Equal(["C:", " Users", "  alice", "   video.mp4", "   notes.txt", "  bob", " Windows", " pagefile.sys", " video-link.mp4"], RowNames(usage));
        Assert.Equal((notes, 1), (usage.Selected, changes));
        Assert.StartsWith(@"C:\Users\alice\notes.txt", usage.DescribeSelection());
        Assert.Contains("100 bytes on disk, 90 bytes stated", usage.DescribeSelection());
    }

    [Fact]
    public void Selecting_in_the_list_selects_the_same_entry_for_the_treemap()
    {
        var usage = Usage();
        var changes = 0;
        usage.SelectionChanged += () => changes++;

        usage.Select(usage.Rows[2].Node);
        usage.Select(usage.Rows[2].Node);

        Assert.Equal((Find(usage, "Windows"), 1), (usage.Selected, changes));
        Assert.StartsWith(@"C:\Windows", usage.DescribeSelection());
    }

    [Fact]
    public void Selection_of_a_link_says_that_its_data_is_counted_elsewhere()
    {
        var usage = Usage();

        usage.Select(Find(usage, "video-link.mp4"));

        Assert.Contains("link", usage.DescribeSelection());
    }

    [Fact]
    public void Zooming_into_a_directory_and_back_out_updates_root_and_path()
    {
        var usage = Usage();
        var changes = 0;
        usage.ZoomChanged += () => changes++;

        usage.ZoomInto(Find(usage, "alice"));
        Assert.Equal(Find(usage, "alice"), usage.ZoomRoot);
        Assert.Equal(["C:", "Users", "alice"], usage.ZoomPath.Select(usage.NameOf));

        usage.ZoomOutTo(1);
        Assert.Equal(Find(usage, "Users"), usage.ZoomRoot);

        usage.ZoomOut();
        Assert.Equal(usage.Tree.Root, usage.ZoomRoot);

        usage.ZoomOut();
        Assert.Equal((usage.Tree.Root, 3), (usage.ZoomRoot, changes));
    }

    [Fact]
    public void Zooming_into_a_file_shows_the_directory_holding_it()
    {
        var usage = Usage();

        usage.ZoomInto(Find(usage, "a.zip"));

        Assert.Equal(Find(usage, "bob"), usage.ZoomRoot);
    }

    [Fact]
    public void Summary_states_totals_duration_and_strategy_and_marks_an_approximate_result()
    {
        var exact = Usage().Summarize();
        var approximate = Usage(ScanStrategy.DirectoryWalk).Summarize();

        Assert.Contains("1000 bytes on disk of 1000 bytes in use", exact);
        Assert.Contains("6 files, 5 directories", exact);
        Assert.Contains("file table", exact);
        Assert.DoesNotContain("approximate", exact);
        Assert.Contains("directory walk", approximate);
        Assert.Contains("approximate", approximate);
    }

    [Fact]
    public void Treemap_gives_every_entry_an_area_in_proportion_to_its_size()
    {
        var usage = Usage();
        var tree = usage.Tree;

        var rects = TreemapLayout.Compute(tree, tree.Root, 400, 300).ToDictionary(rect => rect.Node);

        Assert.Equal(400.0 * 300, rects[tree.Root].Area, 3);
        foreach (var (node, rect) in rects)
        {
            if (node == tree.Root)
            {
                continue;
            }

            var parent = rects[tree.Parent(node)];
            var expected = parent.Area * tree.AllocatedBytes(node) / tree.AllocatedBytes(tree.Parent(node));
            Assert.Equal(expected, rect.Area, 3);

            // Inside the parent, allowing for rounding.
            Assert.True(rect.X >= parent.X - 1e-6 && rect.Y >= parent.Y - 1e-6);
            Assert.True(rect.X + rect.Width <= parent.X + parent.Width + 1e-6);
            Assert.True(rect.Y + rect.Height <= parent.Y + parent.Height + 1e-6);
        }

        // Everything with a size was placed; the link of zero bytes was not.
        Assert.Equal(tree.NodeCount - 1, rects.Count);
        Assert.False(rects.ContainsKey(Find(usage, "video-link.mp4")));
    }

    [Fact]
    public void Treemap_rectangles_of_one_directory_do_not_overlap()
    {
        var usage = Usage();
        var tree = usage.Tree;

        var rects = TreemapLayout.Compute(tree, tree.Root, 400, 300);
        var children = rects.Where(rect => tree.Parent(rect.Node) == tree.Root).ToList();

        for (var a = 0; a < children.Count; a++)
        {
            for (var b = a + 1; b < children.Count; b++)
            {
                var overlapX = Math.Min(children[a].X + children[a].Width, children[b].X + children[b].Width) - Math.Max(children[a].X, children[b].X);
                var overlapY = Math.Min(children[a].Y + children[a].Height, children[b].Y + children[b].Height) - Math.Max(children[a].Y, children[b].Y);
                Assert.True(overlapX <= 1e-6 || overlapY <= 1e-6);
            }
        }
    }

    [Fact]
    public void Treemap_leaves_out_what_would_be_smaller_than_a_pixel()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(1, 1, Directory, 0, 0, ".");
        builder.Add(2, 1, File, 1_000_000, 0, "huge.bin");
        for (var id = 3; id < 1000; id++)
        {
            builder.Add(id, 1, File, 1, 0, "tiny" + id);
        }

        var tree = builder.Build();

        var rects = TreemapLayout.Compute(tree, tree.Root, 100, 100);

        Assert.Equal(2, rects.Count);
        Assert.True(rects[0].IsDivided);
    }

    [Fact]
    public void Treemap_zoomed_into_a_directory_fills_the_whole_area_with_it()
    {
        var usage = Usage();
        var alice = Find(usage, "alice");

        var rects = TreemapLayout.Compute(usage.Tree, alice, 400, 300);

        Assert.Equal(new TreemapRect(alice, 0, 0, 400, 300, Depth: 0, IsDivided: true), rects[0]);
        Assert.Equal(400.0 * 300, rects.Skip(1).Sum(rect => rect.Area), 3);
    }

    [Fact]
    public void Treemap_image_knows_which_entry_lies_at_a_pixel()
    {
        var usage = Usage();
        var tree = usage.Tree;

        var image = TreemapImage.Render(tree, tree.Root, 400, 300);

        var video = image.RectOf(tree, Find(usage, "video.mp4"))!.Value;
        Assert.Equal(Find(usage, "video.mp4"), image.NodeAt((int)(video.X + video.Width / 2), (int)(video.Y + video.Height / 2)));
        Assert.Equal(-1, image.NodeAt(400, 10));
        Assert.Equal(400 * 300, image.Pixels.Length);
    }

    [Fact]
    public void Treemap_image_lists_the_entries_directly_inside_the_directory_shown()
    {
        var usage = Usage();

        var image = TreemapImage.Render(usage.Tree, usage.Tree.Root, 400, 300);

        Assert.Equal(["Users", "Windows", "pagefile.sys"], image.Parcels.Select(parcel => usage.NameOf(parcel.Node)));
    }

    [Theory]
    [InlineData("holiday.MP4", "Video")]
    [InlineData("photo.jpeg", "Images")]
    [InlineData("backup.tar.gz", "Archives")]
    [InlineData("kernel32.dll", "Programs")]
    [InlineData("windows.vhdx", "DiskImages")]
    [InlineData("Program.cs", "Code")]
    [InlineData("README", "Other")]
    [InlineData(".gitignore", "Other")]
    [InlineData("data.unknownkind", "Other")]
    public void Tells_the_kind_of_a_file_from_its_extension(string name, string expected)
    {
        Assert.Equal(Enum.Parse<FileKind>(expected), FileKinds.Of(name));
    }

    [Fact]
    public void Sums_the_space_of_each_kind_of_file_below_a_directory()
    {
        var usage = Usage();

        var whole = FileKinds.Sum(usage.Tree, usage.Tree.Root);
        var alice = FileKinds.Sum(usage.Tree, Find(usage, "alice"));

        Assert.Equal(400, whole[(int)FileKind.Video]);
        Assert.Equal(100, whole[(int)FileKind.Documents]);
        Assert.Equal(100, whole[(int)FileKind.Archives]);
        Assert.Equal(400, whole[(int)FileKind.Programs]);
        Assert.Equal(usage.Tree.AllocatedBytes(usage.Tree.Root), whole.Sum());
        Assert.Equal(500, alice.Sum());
    }

    [Fact]
    public void Formats_sizes_in_units_of_1024()
    {
        Assert.Equal("999 bytes", ByteSize.Format(999));
        Assert.StartsWith("1", ByteSize.Format(1024));
        Assert.EndsWith(" KB", ByteSize.Format(1024));
        Assert.EndsWith(" GB", ByteSize.Format(993L << 30));
        Assert.StartsWith("993", ByteSize.Format(993L << 30));
    }
}
