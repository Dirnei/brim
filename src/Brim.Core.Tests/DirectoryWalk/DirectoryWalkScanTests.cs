using System.Diagnostics;
using Brim.Core.DirectoryWalk;

namespace Brim.Core.Tests.DirectoryWalk;

public sealed class DirectoryWalkScanTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("brim-walk-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void CreateTree(int directories, int filesPerDirectory)
    {
        for (var d = 0; d < directories; d++)
        {
            var directory = Directory.CreateDirectory(Path.Combine(_root, "dir" + d % 5, "sub" + d)).FullName;
            for (var f = 0; f < filesPerDirectory; f++)
            {
                File.WriteAllBytes(Path.Combine(directory, f + ".bin"), new byte[f + 1]);
            }
        }
    }

    [Fact]
    public void Counts_every_file_and_directory_once()
    {
        CreateTree(directories: 10, filesPerDirectory: 3);

        var count = DirectoryWalkScan.Count(_root, threadCount: 1);

        // Root, 5 first-level directories, 10 second-level directories, 30 files of 1, 2 and 3 bytes.
        Assert.Equal(new ScanCount { Entries = 46, Files = 30, Directories = 16, StatedBytes = 10 * (1 + 2 + 3) }, count);
    }

    [Fact]
    public void Gives_the_same_count_with_one_thread_and_with_many()
    {
        CreateTree(directories: 60, filesPerDirectory: 7);

        var single = DirectoryWalkScan.Count(_root, threadCount: 1);
        var parallel = DirectoryWalkScan.Count(_root, threadCount: 8);

        Assert.Equal(single, parallel);
        Assert.Equal(60 * 7, single.Files);
    }

    [Fact]
    public void Lists_a_junction_without_entering_it()
    {
        CreateTree(directories: 2, filesPerDirectory: 4);
        CreateJunction(Path.Combine(_root, "link"), Path.Combine(_root, "dir0"));

        var count = DirectoryWalkScan.Count(_root, threadCount: 4);
        RemoveJunction(Path.Combine(_root, "link"));

        // Root, dir0, dir1, their two subdirectories and the link itself; files only at their real location.
        Assert.Equal((6, 8), (count.Directories, count.Files));
    }

    private (List<Found> Entries, List<ScanWarning> Warnings, List<ScanProgress> Progress) Scan(int threadCount)
    {
        var entries = new List<Found>();
        var warnings = new List<ScanWarning>();
        var progress = new List<ScanProgress>();
        DirectoryWalkScan.Scan(
            _root,
            threadCount,
            batch =>
            {
                foreach (ref readonly var entry in batch.Entries)
                {
                    entries.Add(new Found(entry.Id, entry.ParentId, entry.Flags, entry.AllocatedBytes, entry.StatedBytes, new string(batch.NameOf(entry))));
                }
            },
            progress.Add,
            warnings.Add);
        return (entries, warnings, progress);
    }

    /// <summary>Rebuilds each entry's path below the root from the parent identifiers.</summary>
    private static List<string> Paths(List<Found> entries)
    {
        var byId = entries.ToDictionary(entry => entry.Id);
        return [.. entries.Select(PathOf).Order(StringComparer.Ordinal)];

        string PathOf(Found entry) =>
            entry.Id == entry.ParentId ? entry.Name : Path.Combine(PathOf(byId[entry.ParentId]), entry.Name);
    }

    [Fact]
    public void Emits_every_file_and_directory_once_with_its_parent_and_stated_size()
    {
        CreateTree(directories: 60, filesPerDirectory: 7);

        var (entries, warnings, progress) = Scan(threadCount: 8);

        var expected = Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories)
            .Select(path => Path.Combine(".", Path.GetRelativePath(_root, path)))
            .Append(".")
            .Order(StringComparer.Ordinal);
        Assert.Equal(expected, Paths(entries));
        Assert.Equal(entries.Count, entries.Select(entry => entry.Id).Distinct().Count());
        Assert.Empty(warnings);

        var file = entries.First(entry => entry.Name == "6.bin");
        Assert.Equal((EntryFlags.None, 7, 7), (file.Flags, file.StatedBytes, file.AllocatedBytes));
        Assert.All(entries.Where(entry => entry.Name.StartsWith("sub")), entry => Assert.Equal(EntryFlags.Directory, entry.Flags));

        Assert.Equal(new ScanProgress(entries.Count, 0, 0), progress[^1]);
        Assert.Null(progress[^1].Fraction);
    }

    [Fact]
    public void Marks_a_junction_as_a_link_to_another_location()
    {
        CreateTree(directories: 1, filesPerDirectory: 1);
        CreateJunction(Path.Combine(_root, "link"), Path.Combine(_root, "dir0"));

        var entries = Scan(threadCount: 2).Entries;
        RemoveJunction(Path.Combine(_root, "link"));

        Assert.Equal(EntryFlags.Directory | EntryFlags.ReparsePoint, entries.Single(entry => entry.Name == "link").Flags);
    }

    [Fact]
    public void Warns_about_a_directory_it_may_not_list_and_goes_on()
    {
        CreateTree(directories: 10, filesPerDirectory: 3);
        var locked = Path.Combine(_root, "dir0", "sub0");
        var account = Environment.UserDomainName + "\\" + Environment.UserName;
        RunCommand("icacls", locked, "/deny", account + ":(RD)");

        try
        {
            var (entries, warnings, _) = Scan(threadCount: 4);

            Assert.Equal(new ScanWarning(locked, "access was denied"), Assert.Single(warnings));

            // Everything but the three files inside the directory that could not be listed.
            Assert.Equal(46 - 3, entries.Count);
            Assert.Contains(entries, entry => entry.Name == "sub0");
        }
        finally
        {
            RunCommand("icacls", locked, "/remove:d", account);
        }
    }

    [Fact]
    public void Stops_when_cancelled()
    {
        CreateTree(directories: 60, filesPerDirectory: 7);
        using var cancellation = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            DirectoryWalkScan.Scan(_root, 4, _ => cancellation.Cancel(), cancellationToken: cancellation.Token));
    }

    private static void RunCommand(string command, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(command, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{command} failed: {output}");
    }

    private sealed record Found(long Id, long ParentId, EntryFlags Flags, long AllocatedBytes, long StatedBytes, string Name);

    /// <summary>Junctions, unlike symbolic links, can be created without administrator rights.</summary>
    private static void CreateJunction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "mklink failed: " + process.StandardError.ReadToEnd());
    }

    private static void RemoveJunction(string link)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "rmdir", link]))!;
        process.WaitForExit();
    }

    [Fact]
    public void Fails_for_a_directory_that_does_not_exist()
    {
        Assert.Throws<DirectoryNotFoundException>(() => DirectoryWalkScan.Count(Path.Combine(_root, "missing"), 1));
    }
}
