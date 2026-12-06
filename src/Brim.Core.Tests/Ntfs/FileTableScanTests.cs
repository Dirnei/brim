using System.Diagnostics;
using Brim.Core.Ntfs;

namespace Brim.Core.Tests.Ntfs;

public class FileTableScanTests
{
    private const uint Data = 0x80;
    private const int ClusterLength = 4096;
    private const int RecordLength = FileRecordBuilder.RecordLength;

    /// <summary>Four records per block, so even a small table passes through the pipeline in many blocks.</summary>
    private const int BlockLength = 4 * RecordLength;

    private static byte[] Image(params byte[][] records) => records.SelectMany(record => record).ToArray();

    private static (List<ScannedEntry> Entries, List<ScanWarning> Warnings, List<ScanProgress> Progress) Scan(byte[] image, int parserCount)
    {
        var entries = new List<ScannedEntry>();
        var warnings = new List<ScanWarning>();
        var progress = new List<ScanProgress>();
        FileTableScan.Run(
            new MemoryFileTableReader(image),
            RecordLength,
            ClusterLength,
            parserCount,
            batch => ScannedEntry.CopyTo(entries, batch),
            progress.Add,
            warnings.Add,
            blockLength: BlockLength);
        return (entries, warnings, progress);
    }

    /// <summary>A table of plain files, files with two names, directories, unused records and files spread over two records.</summary>
    private static byte[] MixedImage(int recordCount)
    {
        var records = new byte[recordCount][];
        for (var number = 0; number < recordCount; number++)
        {
            records[number] = (number % 10) switch
            {
                0 => new FileRecordBuilder(directory: true).FileName($"dir{number}").Build(),
                1 => new FileRecordBuilder().FileName($"a{number}", 10).FileName($"b{number}", 20).Outside(Data, 9000, [(3, 100 + number)]).Build(),
                2 => new byte[RecordLength],
                // A file spread over two records, with the continuation stored before or after its base record.
                3 => new FileRecordBuilder().AttributeList().FileName($"split{number}").Outside(Data, 50_000, [(8, 5000)]).Build(),
                4 => new FileRecordBuilder(baseRecord: number - 1).Outside(Data, 0, [(5, 7000)], startCluster: 8).Build(),
                5 => new FileRecordBuilder(baseRecord: number + 1).Outside(Data, 0, [(2, 8000)], startCluster: 1).FileName($"late{number}", 30).Build(),
                6 => new FileRecordBuilder().AttributeList().FileName($"early{number}").Outside(Data, 12_000, [(1, 6000)]).Build(),
                _ => new FileRecordBuilder().FileName($"file{number}").Outside(Data, number * 100, [(number % 7 + 1, 900)]).Build(),
            };
        }

        return Image(records);
    }

    [Fact]
    public void Folds_a_continuation_record_into_the_file_it_belongs_to()
    {
        var image = Image(
            new FileRecordBuilder().AttributeList().FileName("fragmented.db", parentRecord: 40).Outside(Data, 50_000, [(8, 5000)]).Build(),
            new FileRecordBuilder(baseRecord: 0).FileName("other.txt").Build(),
            new FileRecordBuilder(baseRecord: 0).FileName("filler.txt").Build(),
            new FileRecordBuilder(baseRecord: 0).FileName("filler2.txt").Build(),
            new FileRecordBuilder(baseRecord: 4).Outside(Data, 0, [(5, 7000)], startCluster: 8).Build());

        // Record 0 cannot be continued (zero means "not a continuation"), so the file under test sits at record 4.
        image = Image(new byte[4 * RecordLength], image[..RecordLength], image[(4 * RecordLength)..]);

        var (entries, warnings, _) = Scan(image, parserCount: 2);

        Assert.Empty(warnings);
        Assert.Equal(new ScannedEntry(4, 40, EntryFlags.None, 13 * ClusterLength, 50_000, "fragmented.db"), Assert.Single(entries));
    }

    [Fact]
    public void Takes_further_names_from_continuation_records_as_links()
    {
        var image = Image(
            new byte[RecordLength],
            new FileRecordBuilder().AttributeList().FileName("first", 10).Outside(Data, 4096, [(1, 500)]).Build(),
            new FileRecordBuilder(baseRecord: 1).FileName("third", 30).Build(),
            new FileRecordBuilder(baseRecord: 1).FileName("second", 20).Build());

        // The continuation with the lower record number comes first, whatever order the parsers finish in.
        var (entries, _, _) = Scan(image, parserCount: 3);

        Assert.Equal(
            [
                new ScannedEntry(1, 10, EntryFlags.None, ClusterLength, 4096, "first"),
                new ScannedEntry(1, 30, EntryFlags.Link, 0, 0, "third"),
                new ScannedEntry(1, 20, EntryFlags.Link, 0, 0, "second"),
            ],
            entries);
    }

    [Fact]
    public void Warns_about_a_continuation_whose_file_is_missing()
    {
        var image = Image(
            new byte[RecordLength],
            new FileRecordBuilder(baseRecord: 900).Outside(Data, 0, [(5, 7000)], startCluster: 8).Build());

        var (entries, warnings, _) = Scan(image, parserCount: 1);

        Assert.Empty(entries);
        Assert.Equal("file-table record 1", Assert.Single(warnings).Subject);
    }

    [Fact]
    public void Emits_the_same_entries_with_several_parsers_as_with_one()
    {
        var image = MixedImage(recordCount: 2000);

        var single = Scan(image, parserCount: 1).Entries;
        var parallel = Scan(image, parserCount: 8).Entries;

        // Of every ten records, one is unused and one only continues another; one file has two names.
        Assert.Equal(1800, single.Count);
        Assert.Equal(Sorted(single), Sorted(parallel));

        static List<ScannedEntry> Sorted(List<ScannedEntry> entries) =>
            [.. entries.OrderBy(entry => entry.Id).ThenBy(entry => entry.Name, StringComparer.Ordinal)];
    }

    [Fact]
    public void Accounts_for_every_occupied_cluster_exactly_once()
    {
        var recordCount = 2000;
        var expected = 0L;
        for (var number = 0; number < recordCount; number++)
        {
            expected += (number % 10) switch
            {
                0 or 2 => 0,
                1 => 3,
                3 => 8,
                4 => 5,
                5 => 2,
                6 => 1,
                _ => number % 7 + 1,
            };
        }

        var entries = Scan(MixedImage(recordCount), parserCount: 4).Entries;

        Assert.Equal(expected * ClusterLength, entries.Sum(entry => entry.AllocatedBytes));
    }

    [Fact]
    public void Skips_a_damaged_record_and_emits_all_others()
    {
        var records = Enumerable.Range(0, 40)
            .Select(number => new FileRecordBuilder().FileName($"file{number}").Build(damaged: number == 17))
            .ToArray();

        var (entries, warnings, _) = Scan(Image(records), parserCount: 4);

        Assert.Equal(
            Enumerable.Range(0, 40).Where(number => number != 17).Select(number => $"file{number}"),
            entries.OrderBy(entry => entry.Id).Select(entry => entry.Name));
        Assert.Equal(new ScanWarning("file-table record 17", "it failed its integrity check"), Assert.Single(warnings));
    }

    [Fact]
    public void Reports_progress_that_never_goes_backwards_and_ends_at_the_whole_table()
    {
        var image = MixedImage(recordCount: 2000);

        var (entries, _, progress) = Scan(image, parserCount: 8);

        Assert.True(progress.Count > 1);
        for (var index = 1; index < progress.Count; index++)
        {
            Assert.True(progress[index].Entries >= progress[index - 1].Entries);
            Assert.True(progress[index].WorkDone >= progress[index - 1].WorkDone);
        }

        Assert.Equal(new ScanProgress(entries.Count, image.Length, image.Length), progress[^1]);
        Assert.Equal(1.0, progress[^1].Fraction);
    }

    [Fact]
    public void Stops_within_a_second_when_cancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var reader = new EndlessFileTableReader();
        var stopwatch = new Stopwatch();

        Assert.ThrowsAny<OperationCanceledException>(() => FileTableScan.Run(
            reader,
            RecordLength,
            ClusterLength,
            parserCount: 4,
            sink: _ =>
            {
                if (!stopwatch.IsRunning)
                {
                    stopwatch.Start();
                    cancellation.Cancel();
                }
            },
            cancellationToken: cancellation.Token,
            blockLength: BlockLength));

        Assert.True(stopwatch.IsRunning, "The scan ended before it produced an entry.");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Stopping took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void Passes_on_a_failure_of_the_receiver_and_stops()
    {
        var image = MixedImage(recordCount: 2000);

        var exception = Assert.Throws<InvalidOperationException>(() => FileTableScan.Run(
            new MemoryFileTableReader(image),
            RecordLength,
            ClusterLength,
            parserCount: 4,
            sink: _ => throw new InvalidOperationException("receiver failed"),
            blockLength: BlockLength));

        Assert.Equal("receiver failed", exception.Message);
    }

    /// <summary>A table that never ends, read slowly, as a volume would be.</summary>
    private sealed class EndlessFileTableReader : IFileTableReader
    {
        private readonly byte[] _record = new FileRecordBuilder().FileName("again.txt").Build();

        public long TotalBytes => long.MaxValue;

        public int ReadNext(Span<byte> block)
        {
            Thread.Sleep(5);
            for (var offset = 0; offset + RecordLength <= block.Length; offset += RecordLength)
            {
                _record.CopyTo(block[offset..]);
            }

            return block.Length;
        }
    }
}
