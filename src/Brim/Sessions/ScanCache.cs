using System.IO.Compression;
using Brim.Core;
using Brim.Core.Protocol;

namespace Brim.Sessions;

/// <summary>
/// Keeps the last finished scan on disk so that the app can show it again when it starts.
/// The file is a scan in the scanner's own stream format, compressed.
/// </summary>
internal sealed class ScanCache(string directory)
{
    private const int EntriesPerBatch = 2000;

    public string FilePath { get; } = Path.Combine(directory, "last-scan.brim");

    /// <summary>Writes a result, replacing the one saved before. The result's tree must not change meanwhile.</summary>
    public void Save(ScanResult result)
    {
        Directory.CreateDirectory(directory);

        // Written beside the old file and swapped in at the end, so a crash leaves the old result intact.
        var unfinished = FilePath + ".writing";
        using (var file = File.Create(unfinished))
        using (var compressed = new BrotliStream(file, CompressionLevel.Fastest))
        {
            var writer = new ScanStreamWriter(compressed);
            var tree = result.Tree;
            writer.WriteGreeting();
            writer.WriteDescription(result.Description);

            var batch = new EntryBatch(EntriesPerBatch, EntriesPerBatch * 24);
            for (var node = 0; node < tree.NodeCount; node++)
            {
                var parent = tree.Parent(node);

                // The tree holds totals; the stream wants what each entry occupies by itself.
                var allocated = tree.AllocatedBytes(node);
                var stated = tree.StatedBytes(node);
                foreach (var child in tree.Children(node))
                {
                    allocated -= tree.AllocatedBytes(child);
                    stated -= tree.StatedBytes(child);
                }

                batch.Add(node + 1, (parent < 0 ? node : parent) + 1, tree.Flags(node), allocated, stated, tree.Name(node));
                if (batch.Count == EntriesPerBatch)
                {
                    writer.WriteEntries(batch);
                    batch.Clear();
                }
            }

            writer.WriteEntries(batch);
            foreach (var warning in result.Warnings)
            {
                writer.WriteWarning(warning);
            }

            writer.WriteOutcome(ScanStatus.Completed, result.TotalDuration);
        }

        File.Move(unfinished, FilePath, overwrite: true);
        File.SetLastWriteTime(FilePath, result.ScannedAt.LocalDateTime);
    }

    /// <summary>Reads the saved result, or returns null when there is none or it cannot be read.</summary>
    public ScanResult? Load()
    {
        if (!File.Exists(FilePath))
        {
            return null;
        }

        try
        {
            using var file = File.OpenRead(FilePath);
            using var compressed = new BrotliStream(file, CompressionMode.Decompress);
            var reader = new ScanStreamReader();
            var builder = new ScanTreeBuilder();
            var warnings = new List<ScanWarning>();
            ScanDescription? description = null;
            ScanOutcome? outcome = null;
            var chunk = new byte[256 * 1024];

            int length;
            while ((length = compressed.Read(chunk)) > 0)
            {
                reader.Append(chunk.AsSpan(0, length));
                while (reader.TryRead(out var message))
                {
                    switch (message)
                    {
                        case ScanMessage.Described described:
                            description = described.Description;
                            break;
                        case ScanMessage.Entries entries:
                            builder.Add(entries.Batch);
                            break;
                        case ScanMessage.Warned warned:
                            warnings.Add(warned.Warning);
                            break;
                        case ScanMessage.Ended ended:
                            outcome = ended.Outcome;
                            break;
                    }
                }
            }

            reader.Complete();
            if (description is null || outcome is not { Status: ScanStatus.Completed })
            {
                return null;
            }

            return new ScanResult(
                builder.Build(),
                description,
                outcome.Duration,
                outcome.Duration,
                warnings,
                new DateTimeOffset(File.GetLastWriteTime(FilePath)),
                IsSaved: true);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or ScanProtocolException or UnauthorizedAccessException)
        {
            // A saved result that cannot be read is as good as none; the next scan replaces it.
            // The decompressor reports damaged data as an invalid operation.
            return null;
        }
    }
}
