using Brim.Core.Protocol;

namespace Brim.Core.Tests;

public sealed class VolumeScannerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("brim-volume-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static List<ScanMessage> Decode(MemoryStream stream)
    {
        var reader = new ScanStreamReader();
        reader.Append(stream.ToArray());
        var messages = new List<ScanMessage>();
        while (reader.TryRead(out var message))
        {
            messages.Add(message!);
        }

        reader.Complete();
        return messages;
    }

    [Fact]
    public void Ends_a_cancelled_scan_with_a_cancelled_outcome()
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "a");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var stream = new MemoryStream();

        var status = VolumeScanner.Run(new ScanRequest(_root, null, 2), stream, cancellation.Token);

        Assert.Equal(ScanStatus.Cancelled, status);
        Assert.Equal(ScanStatus.Cancelled, Assert.IsType<ScanMessage.Ended>(Decode(stream)[^1]).Outcome.Status);
    }

    [Fact]
    public void Refuses_to_read_the_file_table_of_a_directory()
    {
        var stream = new MemoryStream();

        var status = VolumeScanner.Run(new ScanRequest(_root, ScanStrategy.FileTable, 2), stream);

        Assert.Equal(ScanStatus.Failed, status);
        var outcome = Assert.IsType<ScanMessage.Ended>(Assert.Single(Decode(stream))).Outcome;
        Assert.Contains("whole volume", outcome.Message);
    }
}
