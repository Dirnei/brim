using System.Diagnostics;
using System.IO.Pipes;
using Brim.Core;
using Brim.Core.Protocol;

namespace Brim.Scanner.Tests;

/// <summary>Runs the built scanner as a process, the way the application does.</summary>
public sealed class ScannerProcessTests : IDisposable
{
    private static readonly string Scanner = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Brim.Scanner.exe" : "Brim.Scanner");

    private readonly string _root = Directory.CreateTempSubdirectory("brim-scanner-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void CreateTree(int directories, int filesPerDirectory)
    {
        for (var d = 0; d < directories; d++)
        {
            var directory = Directory.CreateDirectory(Path.Combine(_root, "dir" + d)).FullName;
            for (var f = 0; f < filesPerDirectory; f++)
            {
                File.WriteAllBytes(Path.Combine(directory, $"file-{f}-日本.bin"), new byte[f + 1]);
            }
        }
    }

    private static Process Start(params string[] arguments) => Process.Start(new ProcessStartInfo(Scanner, arguments)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    })!;

    private static List<ScanMessage> Decode(Stream stream)
    {
        var reader = new ScanStreamReader();
        var messages = new List<ScanMessage>();
        var buffer = new byte[8192];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            reader.Append(buffer.AsSpan(0, read));
            while (reader.TryRead(out var message))
            {
                messages.Add(message!);
            }
        }

        reader.Complete();
        return messages;
    }

    /// <summary>Checks everything the protocol asks of a sender for a scan that completes.</summary>
    private void AssertCompleteScan(List<ScanMessage> messages, int directories, int filesPerDirectory)
    {
        var description = Assert.IsType<ScanMessage.Described>(messages[0]).Description;
        Assert.Equal(_root, description.Volume);
        Assert.Equal(ScanStrategy.DirectoryWalk, description.Strategy);
        Assert.True(description.IsApproximate);
        Assert.True(description.CapacityBytes > 0);
        Assert.InRange(description.UsedBytes, 1, description.CapacityBytes);

        var outcome = Assert.IsType<ScanMessage.Ended>(messages[^1]).Outcome;
        Assert.Single(messages.OfType<ScanMessage.Ended>());
        Assert.Equal(ScanStatus.Completed, outcome.Status);

        var names = new Dictionary<long, (long ParentId, string Name, EntryFlags Flags, long StatedBytes)>();
        foreach (var batch in messages.OfType<ScanMessage.Entries>().Select(entries => entries.Batch))
        {
            foreach (ref readonly var entry in batch.Entries)
            {
                names.Add(entry.Id, (entry.ParentId, new string(batch.NameOf(entry)), entry.Flags, entry.StatedBytes));
            }
        }

        Assert.Equal(1 + directories + directories * filesPerDirectory, names.Count);
        Assert.Equal(names.Count, outcome.Entries);

        // Every entry but the root has a parent that was sent.
        Assert.Single(names, entry => entry.Key == entry.Value.ParentId);
        Assert.All(names.Values, entry => Assert.True(names.ContainsKey(entry.ParentId)));

        var file = names.Values.First(entry => entry.Name == "file-2-日本.bin");
        Assert.Equal((EntryFlags.None, 3), (file.Flags, file.StatedBytes));
        Assert.StartsWith("dir", names[file.ParentId].Name);
        Assert.True(names[file.ParentId].Flags.HasFlag(EntryFlags.Directory));

        var progress = messages.OfType<ScanMessage.Progressed>().Select(progressed => progressed.Progress).ToList();
        Assert.NotEmpty(progress);
        Assert.Equal(names.Count, progress[^1].Entries);
        Assert.Null(progress[^1].Fraction);
    }

    [Fact]
    public async Task Writes_the_scan_of_a_directory_to_standard_output_and_nothing_else()
    {
        CreateTree(directories: 12, filesPerDirectory: 5);

        using var process = Start("scan", _root);
        var errors = process.StandardError.ReadToEndAsync();
        var messages = Decode(process.StandardOutput.BaseStream);
        process.WaitForExit();

        Assert.Equal(0, process.ExitCode);
        Assert.Equal("", await errors);
        AssertCompleteScan(messages, directories: 12, filesPerDirectory: 5);
    }

    [Fact]
    public void Writes_the_same_scan_to_a_named_pipe()
    {
        CreateTree(directories: 12, filesPerDirectory: 5);
        var pipeName = "brim-test-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);

        using var process = Start("scan", _root, "--pipe", pipeName);
        pipe.WaitForConnection();
        var messages = Decode(pipe);
        process.WaitForExit();

        Assert.Equal(0, process.ExitCode);
        Assert.Equal("", process.StandardOutput.ReadToEnd());
        AssertCompleteScan(messages, directories: 12, filesPerDirectory: 5);
    }

    [Fact]
    public void Reports_a_target_that_does_not_exist_as_a_failed_scan_naming_it()
    {
        var missing = Path.Combine(_root, "missing");

        using var process = Start("scan", missing);
        var messages = Decode(process.StandardOutput.BaseStream);
        process.WaitForExit();

        var outcome = Assert.IsType<ScanMessage.Ended>(Assert.Single(messages)).Outcome;
        Assert.Equal(ScanStatus.Failed, outcome.Status);
        Assert.Contains(missing, outcome.Message);
        Assert.Equal(1, process.ExitCode);
    }

    [Fact]
    public void Stops_within_a_second_when_the_pipe_is_closed_during_the_scan()
    {
        // Enough entries that the scanner cannot finish before the reader stops reading.
        CreateTree(directories: 150, filesPerDirectory: 40);
        var pipeName = "brim-test-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly, 4096, 4096);

        using var process = Start("scan", _root, "--pipe", pipeName, "--threads", "2");
        pipe.WaitForConnection();
        pipe.ReadExactly(new byte[64]);
        Thread.Sleep(300);
        Assert.False(process.HasExited, "The scanner finished although nobody read its output.");

        var stopwatch = Stopwatch.StartNew();
        pipe.Dispose();
        var exited = process.WaitForExit(TimeSpan.FromSeconds(5));
        stopwatch.Stop();

        Assert.True(exited, "The scanner kept running after its output was closed.");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Stopping took {stopwatch.Elapsed}.");
        Assert.Equal(3, process.ExitCode);
    }

    [Fact]
    public void Changes_nothing_in_the_directory_it_scans()
    {
        CreateTree(directories: 12, filesPerDirectory: 5);
        var before = Snapshot();

        using var process = Start("scan", _root);
        Decode(process.StandardOutput.BaseStream);
        process.WaitForExit();

        var after = Snapshot();
        var changed = before.Except(after).Concat(after.Except(before)).ToList();
        Assert.True(changed.Count == 0, "Changed by the scan:" + Environment.NewLine + string.Join(Environment.NewLine, changed.Take(10)));
    }

    /// <summary>
    /// Everything about every file and directory that a scan could change. The time of last access is left
    /// out: where the system maintains it, reading a directory updates it whoever reads.
    /// Each item is asked for its own details. A directory listing alone would not do: the filesystem
    /// brings the copy of the details it keeps in the listing up to date only later, so a listing taken
    /// right after creating the files can show a time that is about to be corrected.
    /// </summary>
    private List<string> Snapshot() =>
    [
        .. new DirectoryInfo(_root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
            .Append(new DirectoryInfo(_root))
            .Select(info =>
            {
                info.Refresh();
                return info;
            })
            .Select(info => string.Join('|',
                info.FullName,
                info is FileInfo file ? file.Length : -1,
                info.Attributes,
                info.CreationTimeUtc.Ticks,
                info.LastWriteTimeUtc.Ticks))
            .Order(StringComparer.Ordinal),
    ];

    [Fact]
    public void States_its_version_and_the_protocol_version()
    {
        using var process = Start("--version");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.Equal(0, process.ExitCode);
        Assert.Matches($@"^Brim\.Scanner \S+ protocol {ScanProtocol.Version}\r?\n$", output);
    }

    [Fact]
    public void Refuses_to_ask_for_administrator_rights_when_writing_to_standard_output()
    {
        if (Environment.IsPrivilegedProcess)
        {
            return;
        }

        using var process = Start("scan", _root, "--elevate");
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.Equal(2, process.ExitCode);
        Assert.Contains("--elevate needs --pipe or --discard", errors);
    }
}
