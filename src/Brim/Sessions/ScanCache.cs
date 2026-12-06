using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Brim.Core;
using Brim.Core.Protocol;

namespace Brim.Sessions;

/// <summary>
/// Keeps the last finished scan of every volume on disk, so that the app can show it again when it starts
/// or when the volume is chosen. Each file is a scan in the scanner's own stream format, compressed.
/// </summary>
internal sealed class ScanCache(string directory)
{
    private const int EntriesPerBatch = 2000;

    private const string FilePattern = "scan-*.brim";

    /// <summary>The file that holds the last scan of a volume. Spellings such as <c>c:</c> and <c>C:\</c> name the same file.</summary>
    public string PathFor(string volume)
    {
        var name = volume.Trim().TrimEnd('\\', '/');
        if (name.Length == 2 && char.IsAsciiLetter(name[0]) && name[1] == ':')
        {
            return Path.Combine(directory, $"scan-{char.ToUpperInvariant(name[0])}.brim");
        }

        // Anything else, such as a directory, cannot be part of a file name as it is.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        return Path.Combine(directory, $"scan-{Convert.ToHexString(hash, 0, 8)}.brim");
    }

    /// <summary>Writes a result, replacing the one saved before for the same volume. The result's tree must not change meanwhile.</summary>
    public void Save(ScanResult result)
    {
        Directory.CreateDirectory(directory);
        var path = PathFor(result.Description.Volume);

        // Written beside the old file and swapped in at the end, so a crash leaves the old result intact.
        var unfinished = path + ".writing";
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

        File.Move(unfinished, path, overwrite: true);
        File.SetLastWriteTime(path, result.ScannedAt.LocalDateTime);
    }

    /// <summary>Reads the saved result of a volume, or returns null when there is none or it cannot be read.</summary>
    public ScanResult? Load(string volume) => Read(PathFor(volume));

    /// <summary>Reads the most recent saved result of any volume, or returns null when none can be read.</summary>
    public ScanResult? LoadLatest()
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        foreach (var path in Directory.GetFiles(directory, FilePattern).OrderByDescending(File.GetLastWriteTimeUtc))
        {
            if (Read(path) is { } result)
            {
                return result;
            }
        }

        return null;
    }

    private static ScanResult? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var file = File.OpenRead(path);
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
                new DateTimeOffset(File.GetLastWriteTime(path)),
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
