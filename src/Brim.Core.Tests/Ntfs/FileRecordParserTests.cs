using Brim.Core.Ntfs;

namespace Brim.Core.Tests.Ntfs;

public class FileRecordParserTests
{
    private const uint Data = 0x80;
    private const uint ReparsePoint = 0x400;
    private const int ClusterLength = 4096;
    private const long FirstRecordNumber = 100;

    private static ParsedBlock ParseBlock(params byte[][] records)
    {
        // Parsing changes the block, so every parse gets its own copy of the records.
        var block = records.SelectMany(record => record).ToArray();
        var result = new ParsedBlock();
        FileRecordParser.Parse(block, FirstRecordNumber, FileRecordBuilder.RecordLength, ClusterLength, result);
        return result;
    }

    private static List<ScannedEntry> Parse(params byte[][] records)
    {
        var entries = new List<ScannedEntry>();
        ScannedEntry.CopyTo(entries, ParseBlock(records).Entries);
        return entries;
    }

    [Fact]
    public void Reads_a_file_with_its_name_parent_and_record_number()
    {
        var file = new FileRecordBuilder().StandardInformation().FileName("report.pdf", parentRecord: 77).Build();

        var entry = Assert.Single(Parse(file));

        Assert.Equal(new ScannedEntry(FirstRecordNumber, 77, EntryFlags.None, 0, 0, "report.pdf"), entry);
    }

    [Fact]
    public void Reads_a_directory_as_a_directory()
    {
        var directory = new FileRecordBuilder(directory: true).StandardInformation().FileName("Windows").Build();

        Assert.Equal(EntryFlags.Directory, Assert.Single(Parse(directory)).Flags);
    }

    [Fact]
    public void Numbers_records_by_their_position_in_the_table()
    {
        var first = new FileRecordBuilder().FileName("a.txt").Build();
        var unused = new byte[FileRecordBuilder.RecordLength];
        var third = new FileRecordBuilder().FileName("c.txt").Build();

        Assert.Equal([FirstRecordNumber, FirstRecordNumber + 2], Parse(first, unused, third).Select(entry => entry.Id));
    }

    [Fact]
    public void Skips_a_record_that_fails_its_integrity_check_with_a_warning_and_reads_the_next()
    {
        var damaged = new FileRecordBuilder().FileName("broken.bin").Outside(Data, 4096, [(1, 50)]).Build(damaged: true);
        var intact = new FileRecordBuilder().FileName("fine.bin").Outside(Data, 4096, [(1, 60)]).Build();

        var result = ParseBlock(damaged, intact);

        Assert.Equal(1, result.Entries.Count);
        Assert.Equal(new ScanWarning("file-table record 100", "it failed its integrity check"), Assert.Single(result.Warnings));
    }

    [Fact]
    public void Ignores_records_not_in_use_and_blocks_without_a_record()
    {
        var deleted = new FileRecordBuilder(inUse: false).FileName("gone.txt").Outside(Data, 4096, [(1, 50)]).Build();
        var empty = new byte[FileRecordBuilder.RecordLength];

        var result = ParseBlock(deleted, empty);

        Assert.Equal((0, 0, 0), (result.Entries.Count, result.Parts.Count, result.Warnings.Count));
    }

    [Fact]
    public void Ignores_short_names()
    {
        var directory = new FileRecordBuilder(directory: true)
            .FileName("PROGRA~1", nameSpace: 2)
            .FileName("Program Files", nameSpace: 1)
            .Build();

        Assert.Equal("Program Files", Assert.Single(Parse(directory)).Name);
    }

    [Fact]
    public void Keeps_a_name_that_is_not_valid_text()
    {
        var name = "bad\uD800name";

        var file = new FileRecordBuilder().FileName(name).Build();

        Assert.Equal(name, Assert.Single(Parse(file)).Name);
    }

    [Fact]
    public void Restores_bytes_replaced_by_check_values_before_reading_a_record()
    {
        // A name long enough to run across the end of the first 512-byte stride.
        var name = new string('n', 240);

        var file = new FileRecordBuilder().FileName(name).Build();

        Assert.Equal(name, Assert.Single(Parse(file)).Name);
    }

    [Fact]
    public void Says_so_when_a_record_that_occupies_space_has_no_name()
    {
        var nameless = new FileRecordBuilder().Outside(Data, dataSize: 40_000, runs: [(10, 9000)]).Build();

        var result = ParseBlock(nameless);

        Assert.Equal(0, result.Entries.Count);
        Assert.Equal(
            new ScanWarning("file-table record 100", $"it has no name; {10 * ClusterLength} bytes are not shown"),
            Assert.Single(result.Warnings));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(23)]
    public void Says_nothing_about_the_nameless_records_the_filesystem_keeps_to_itself(long recordNumber)
    {
        var nameless = new FileRecordBuilder().Outside(Data, dataSize: 40_000, runs: [(10, 9000)]).Build();
        var result = new ParsedBlock();

        FileRecordParser.Parse(nameless.ToArray(), recordNumber, FileRecordBuilder.RecordLength, ClusterLength, result);

        Assert.Equal((0, 0), (result.Entries.Count, result.Warnings.Count));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(24)]
    public void Still_says_so_for_nameless_records_next_to_the_reserved_ones(long recordNumber)
    {
        var nameless = new FileRecordBuilder().Outside(Data, dataSize: 40_000, runs: [(10, 9000)]).Build();
        var result = new ParsedBlock();

        FileRecordParser.Parse(nameless.ToArray(), recordNumber, FileRecordBuilder.RecordLength, ClusterLength, result);

        Assert.Equal(FileRecordParser.Subject(recordNumber), Assert.Single(result.Warnings).Subject);
    }

    [Fact]
    public void Reports_a_file_stored_outside_the_record_with_the_clusters_it_occupies()
    {
        var file = new FileRecordBuilder()
            .FileName("big.iso")
            .Outside(Data, dataSize: 40_000, runs: [(4, 9000), (3, 200), (3, 70_000)])
            .Build();

        var entry = Assert.Single(Parse(file));

        Assert.Equal((10 * ClusterLength, 40_000), (entry.AllocatedBytes, entry.StatedBytes));
    }

    [Fact]
    public void Reports_a_small_file_stored_inside_the_record_as_occupying_nothing()
    {
        var file = new FileRecordBuilder().FileName("note.txt").Inside(Data, new byte[300]).Build();

        var entry = Assert.Single(Parse(file));

        Assert.Equal((0, 300), (entry.AllocatedBytes, entry.StatedBytes));
    }

    [Fact]
    public void Reports_a_sparse_file_with_the_space_it_really_occupies()
    {
        // 10 GB stated and reserved, but only 256 clusters hold data; the rest is a hole.
        var file = new FileRecordBuilder()
            .FileName("disk.vhdx")
            .Outside(Data, dataSize: 10L << 30, runs: [(256, 5000), (2_621_184, null)], reservedSize: 10L << 30)
            .Build();

        var entry = Assert.Single(Parse(file));

        Assert.Equal((256 * ClusterLength, 10L << 30), (entry.AllocatedBytes, entry.StatedBytes));
    }

    [Fact]
    public void Reports_a_compressed_file_with_the_space_it_really_occupies()
    {
        // Compression stores each 16-cluster unit in fewer clusters and leaves the rest of the unit as a hole.
        var file = new FileRecordBuilder()
            .FileName("log.txt")
            .Outside(Data, dataSize: 32 * ClusterLength, runs: [(5, 1000), (11, null), (3, 2000), (13, null)], reservedSize: 32 * ClusterLength)
            .Build();

        var entry = Assert.Single(Parse(file));

        Assert.Equal((8 * ClusterLength, 32 * ClusterLength), (entry.AllocatedBytes, entry.StatedBytes));
    }

    [Fact]
    public void Reports_an_alternate_stream_as_occupied_space_but_not_as_stated_size()
    {
        var file = new FileRecordBuilder()
            .FileName("download.zip")
            .Outside(Data, dataSize: 4000, runs: [(1, 100)])
            .Outside(Data, dataSize: 8000, runs: [(2, 300)], attributeName: "extra")
            .Build();

        var entry = Assert.Single(Parse(file));

        Assert.Equal((3 * ClusterLength, 4000), (entry.AllocatedBytes, entry.StatedBytes));
    }

    [Fact]
    public void Reports_nothing_for_content_that_reserves_a_range_without_occupying_any_of_it()
    {
        // The system's bad-cluster file claims the whole volume in its header and occupies none of it.
        var badClusters = new FileRecordBuilder()
            .FileName("$BadClus")
            .Outside(Data, dataSize: 0, runs: [(243_919_615, null)], attributeName: "$Bad", reservedSize: 999L << 30)
            .Build();

        Assert.Equal(0, Assert.Single(Parse(badClusters)).AllocatedBytes);
    }

    [Fact]
    public void Gives_the_sizes_to_the_first_name_and_marks_further_names_as_links()
    {
        var file = new FileRecordBuilder()
            .FileName("original.bin", parentRecord: 40)
            .FileName("second-name.bin", parentRecord: 77)
            .Outside(Data, dataSize: 100 << 20, runs: [(25_600, 9000)])
            .Build();

        var entries = Parse(file);

        Assert.Equal(
            [
                new ScannedEntry(FirstRecordNumber, 40, EntryFlags.None, 100 << 20, 100 << 20, "original.bin"),
                new ScannedEntry(FirstRecordNumber, 77, EntryFlags.Link, 0, 0, "second-name.bin"),
            ],
            entries);
        Assert.Equal(entries, Parse(file));
    }

    [Fact]
    public void Marks_a_junction_as_a_link_to_another_location()
    {
        var junction = new FileRecordBuilder(directory: true)
            .StandardInformation(ReparsePoint)
            .FileName("Documents and Settings")
            .Build();

        Assert.Equal(EntryFlags.Directory | EntryFlags.ReparsePoint, Assert.Single(Parse(junction)).Flags);
    }

    [Fact]
    public void Holds_back_a_record_that_lists_further_records()
    {
        var file = new FileRecordBuilder().AttributeList().FileName("fragmented.db").Build();

        var result = ParseBlock(file);

        Assert.Equal(0, result.Entries.Count);
        var part = Assert.Single(result.Parts);
        Assert.True(part.IsBase);
        Assert.Equal((5L, "fragmented.db"), Assert.Single(part.Names));
    }

    [Fact]
    public void Holds_back_a_record_that_continues_another_without_stating_the_size_again()
    {
        var continuation = new FileRecordBuilder(baseRecord: 1234)
            .Outside(Data, dataSize: 999_999, runs: [(5, 800)], startCluster: 500)
            .Build();

        var part = Assert.Single(ParseBlock(continuation).Parts);

        Assert.Equal((1234, false, 5 * ClusterLength, 0), (part.BaseRecordNumber, part.IsBase, part.AllocatedBytes, part.StatedBytes));
    }

    [Fact]
    public void Warns_about_occupied_space_that_has_no_name()
    {
        var nameless = new FileRecordBuilder().Outside(Data, dataSize: 4096, runs: [(1, 50)]).Build();

        var result = ParseBlock(nameless);

        Assert.Equal(0, result.Entries.Count);
        Assert.Equal("file-table record 100", Assert.Single(result.Warnings).Subject);
    }
}
