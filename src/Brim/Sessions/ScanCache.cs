using System.Buffers;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Brim.Core;
using Brim.Core.Protocol;
using Microsoft.Win32.SafeHandles;

namespace Brim.Sessions;

/// <summary>
/// Keeps the last finished scan of every volume on disk, so that the app can show it again when it starts
/// or when the volume is chosen.
/// </summary>
/// <remarks>
/// <para>
/// What is kept is a thinned copy: entries smaller than a threshold are left out and summed up per
/// directory (see <see cref="ScanTreeThinning"/>). Directories keep their exact sizes, so the picture is
/// the same; only a new scan shows the small entries one by one again.
/// </para>
/// <para>
/// A file holds that tree as it is in memory: each of its arrays cut into blocks that are compressed one
/// by one. Reading therefore needs no decoding of entries and no rebuilding of the tree, and the blocks
/// are decompressed on all processors at once. The format is the app's own and may change with any
/// version; a file that cannot be read counts as no saved scan.
/// </para>
/// </remarks>
/// <param name="directory">Where the files are kept.</param>
/// <param name="blockLength">Bytes of an array that go into one block, before compression.</param>
/// <param name="smallestKeptBytes">Entries that occupy less than this are summed up instead of kept. Zero keeps all.</param>
/// <param name="compressionQuality">Brotli quality from 0 to 11. Higher makes smaller files and slower saving; reading is not affected.</param>
internal sealed class ScanCache(
    string directory,
    int blockLength = 1 << 20,
    long smallestKeptBytes = ScanCache.DefaultSmallestKeptBytes,
    int compressionQuality = 5)
{
    /// <summary>At the size of a whole volume an entry below this is a fraction of a pixel on the map.</summary>
    public const long DefaultSmallestKeptBytes = 64 << 10;

    private const string FilePattern = "scan-*.brim";
    private const int FormatVersion = 2;

    /// <summary>
    /// The version before: every entry kept, sizes and name positions stored plainly. Still read, so that
    /// scans saved by it are not lost; the next scan of the volume replaces the file with the current form.
    /// </summary>
    private const int FullTreeVersion = 1;
    private const int LongestBlock = 1 << 28;
    private const int CompressionWindow = 22;

    /// <summary>Entries below this size are only present as sums in what this cache saves.</summary>
    public long SmallestKeptBytes => smallestKeptBytes;

    private static ReadOnlySpan<byte> Magic => "BRIMTREE"u8;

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
        using (var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
        {
            var tree = ScanTreeThinning.Thin(result.Tree, smallestKeptBytes);
            var arrays = tree.Arrays;

            writer.Write(Magic);
            writer.Write(FormatVersion);
            writer.Write(blockLength);

            writer.Write(result.Description.Volume);
            writer.Write(result.Description.CapacityBytes);
            writer.Write(result.Description.UsedBytes);
            writer.Write((byte)result.Description.Strategy);
            writer.Write(result.Description.IsApproximate);
            writer.Write(result.ScanDuration.Ticks);
            writer.Write(result.TotalDuration.Ticks);
            writer.Write(result.ScannedAt.Ticks);
            writer.Write(result.ScannedAt.Offset.Ticks);

            writer.Write(result.Warnings.Count);
            foreach (var warning in result.Warnings)
            {
                writer.Write(warning.Subject);
                writer.Write(warning.Reason);
            }

            writer.Write(tree.Root);
            writer.Write(tree.Orphanage);
            writer.Write(tree.FileCount);
            writer.Write(tree.DirectoryCount);
            writer.Write(tree.OrphanCount);
            writer.Write(tree.UnreachableCount);
            writer.Write(tree.NodeCount);
            writer.Write(tree.IsThinned);

            // Two arrays are written in a form that compresses better and is undone when reading:
            // the stated size as its distance from the allocated size, which is small for most files,
            // and the lengths of the names instead of where each begins.
            var statedBelowAllocated = new long[tree.NodeCount];
            var nameLengths = new ushort[tree.NodeCount];
            for (var node = 0; node < tree.NodeCount; node++)
            {
                statedBelowAllocated[node] = arrays.AllocatedBytes[node] - arrays.StatedBytes[node];
                nameLengths[node] = checked((ushort)(arrays.NameStarts[node + 1] - arrays.NameStarts[node]));
            }

            List<PendingArray> pending =
            [
                Pending(arrays.AllocatedBytes),
                Pending(statedBelowAllocated),
                Pending(arrays.Parents),
                Pending(arrays.Flags),
                Pending(nameLengths),
                Pending(arrays.Names),
                Pending(arrays.ChildStarts),
                Pending(arrays.Children),
            ];
            if (tree.IsThinned)
            {
                pending.Add(Pending(arrays.SummarizedFiles!));
                pending.Add(Pending(arrays.SummarizedDirectories!));
            }

            WriteArrays(writer, pending);
        }

        File.Move(unfinished, path, overwrite: true);

        // The file's time is what tells which scan was made last.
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

    /// <summary>The bytes of an array. A delegate, because a span cannot be kept in a field.</summary>
    private delegate ReadOnlySpan<byte> ArrayBytes();

    /// <summary>An array on its way into the file: where its bytes are, and its blocks once they are compressed.</summary>
    private sealed class PendingArray(int length, int blockCount, ArrayBytes bytes)
    {
        public int Length { get; } = length;

        public ArrayBytes Bytes { get; } = bytes;

        public byte[]?[] Blocks { get; } = new byte[blockCount][];

        public int[] BlockLengths { get; } = new int[blockCount];
    }

    private PendingArray Pending<T>(T[] array)
        where T : unmanaged
    {
        var byteLength = (long)array.Length * Unsafe.SizeOf<T>();
        return new PendingArray(
            array.Length,
            (int)((byteLength + blockLength - 1) / blockLength),
            () => MemoryMarshal.AsBytes(array.AsSpan()));
    }

    /// <summary>
    /// Writes each array as its length, a table of its blocks, and the blocks, each compressed by itself.
    /// The blocks of all arrays are compressed together, so that every processor has work even though
    /// most arrays are only a few blocks long.
    /// </summary>
    private void WriteArrays(BinaryWriter writer, List<PendingArray> arrays)
    {
        var blocks = new List<(PendingArray Array, int Block)>();
        foreach (var array in arrays)
        {
            for (var block = 0; block < array.Blocks.Length; block++)
            {
                blocks.Add((array, block));
            }
        }

        try
        {
            Parallel.ForEach(blocks, item =>
            {
                var (array, block) = item;
                var bytes = array.Bytes();
                var start = block * blockLength;
                var raw = bytes.Slice(start, Math.Min(blockLength, bytes.Length - start));
                var buffer = ArrayPool<byte>.Shared.Rent(BrotliEncoder.GetMaxCompressedLength(raw.Length));
                array.Blocks[block] = buffer;
                if (!BrotliEncoder.TryCompress(raw, buffer, out array.BlockLengths[block], compressionQuality, CompressionWindow))
                {
                    throw new IOException("A block of the scan could not be compressed.");
                }
            });

            foreach (var array in arrays)
            {
                writer.Write(array.Length);
                foreach (var length in array.BlockLengths)
                {
                    writer.Write(length);
                }

                for (var block = 0; block < array.Blocks.Length; block++)
                {
                    writer.Write(array.Blocks[block]!, 0, array.BlockLengths[block]);
                }
            }
        }
        finally
        {
            foreach (var array in arrays)
            {
                foreach (var buffer in array.Blocks)
                {
                    if (buffer is not null)
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
            }
        }
    }

    private static ScanResult? Read(string path)
    {
        // The arrays are stored as this kind of machine holds them.
        if (!File.Exists(path) || !BitConverter.IsLittleEndian)
        {
            return null;
        }

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1 << 16);
            using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);

            Span<byte> magic = stackalloc byte[Magic.Length];
            file.ReadExactly(magic);
            if (!magic.SequenceEqual(Magic))
            {
                return null;
            }

            var version = reader.ReadInt32();
            if (version is not (FullTreeVersion or FormatVersion))
            {
                return null;
            }

            var blockLength = reader.ReadInt32();
            if (blockLength is <= 0 or > LongestBlock)
            {
                return null;
            }

            var description = new ScanDescription(
                reader.ReadString(),
                reader.ReadInt64(),
                reader.ReadInt64(),
                (ScanStrategy)reader.ReadByte(),
                reader.ReadBoolean());
            var scanDuration = new TimeSpan(reader.ReadInt64());
            var totalDuration = new TimeSpan(reader.ReadInt64());
            var scannedAt = new DateTimeOffset(reader.ReadInt64(), new TimeSpan(reader.ReadInt64()));

            var warningCount = reader.ReadInt32();
            if (warningCount < 0)
            {
                return null;
            }

            var warnings = new List<ScanWarning>();
            for (var index = 0; index < warningCount; index++)
            {
                warnings.Add(new ScanWarning(reader.ReadString(), reader.ReadString()));
            }

            var root = reader.ReadInt32();
            var orphanage = reader.ReadInt32();
            var fileCount = reader.ReadInt32();
            var directoryCount = reader.ReadInt32();
            var orphanCount = reader.ReadInt32();
            var unreachableCount = reader.ReadInt32();
            var nodeCount = reader.ReadInt32();
            var isThinned = reader.ReadBoolean();
            if (nodeCount <= 0 || nodeCount == int.MaxValue)
            {
                return null;
            }

            var allocatedBytes = ReadArray<long>(file, reader, blockLength, nodeCount);
            var statedBytes = ReadArray<long>(file, reader, blockLength, nodeCount);
            var parents = ReadArray<int>(file, reader, blockLength, nodeCount);
            var flags = ReadArray<EntryFlags>(file, reader, blockLength, nodeCount);
            int[] nameStarts;
            if (version == FullTreeVersion)
            {
                nameStarts = ReadArray<int>(file, reader, blockLength, nodeCount + 1);
                isThinned = false;
            }
            else
            {
                // Undo the two forms that were chosen for compressing well: see Save.
                var nameLengths = ReadArray<ushort>(file, reader, blockLength, nodeCount);
                nameStarts = new int[nodeCount + 1];
                for (var node = 0; node < nodeCount; node++)
                {
                    statedBytes[node] = allocatedBytes[node] - statedBytes[node];
                    nameStarts[node + 1] = nameStarts[node] + nameLengths[node];
                }
            }

            var arrays = new ScanTreeArrays(
                allocatedBytes,
                statedBytes,
                parents,
                flags,
                nameStarts,
                ReadArray<char>(file, reader, blockLength, null),
                ReadArray<int>(file, reader, blockLength, nodeCount + 1),
                ReadArray<int>(file, reader, blockLength, null),
                isThinned ? ReadArray<int>(file, reader, blockLength, nodeCount) : null,
                isThinned ? ReadArray<int>(file, reader, blockLength, nodeCount) : null);

            if (!IsConsistent(arrays, root, orphanage))
            {
                return null;
            }

            var tree = new ScanTree(
                root,
                orphanage,
                arrays.AllocatedBytes,
                arrays.StatedBytes,
                arrays.Parents,
                arrays.Flags,
                arrays.NameStarts,
                arrays.Names,
                arrays.ChildStarts,
                arrays.Children,
                fileCount,
                directoryCount,
                orphanCount,
                unreachableCount,
                arrays.SummarizedFiles,
                arrays.SummarizedDirectories);
            return new ScanResult(tree, description, scanDuration, totalDuration, warnings, scannedAt, IsSaved: true);
        }
        catch (Exception exception) when (exception
            is IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or ArgumentException
            or FormatException
            or AggregateException)
        {
            // A saved result that cannot be read is as good as none; the next scan replaces it.
            return null;
        }
    }

    /// <summary>Reads an array written by <see cref="WriteArrays"/>, decompressing its blocks on several threads.</summary>
    /// <param name="expectedLength">The length the array must have, or null when any length is right.</param>
    private static T[] ReadArray<T>(FileStream file, BinaryReader reader, int blockLength, int? expectedLength)
        where T : unmanaged
    {
        var length = reader.ReadInt32();
        if (length < 0 || (expectedLength is { } expected && length != expected))
        {
            throw new InvalidDataException("An array of the saved scan has the wrong length.");
        }

        var byteLength = (long)length * Unsafe.SizeOf<T>();
        if (byteLength > int.MaxValue)
        {
            throw new InvalidDataException("An array of the saved scan is too long.");
        }

        var blockCount = (int)((byteLength + blockLength - 1) / blockLength);

        // The table and the blocks must fit into what is left of the file before memory is set aside for them.
        var remaining = file.Length - file.Position;
        if ((long)blockCount * sizeof(int) > remaining)
        {
            throw new InvalidDataException("The saved scan ends inside a block table.");
        }

        var offsets = new long[blockCount];
        var lengths = new int[blockCount];
        long compressedLength = 0;
        for (var block = 0; block < blockCount; block++)
        {
            lengths[block] = reader.ReadInt32();
            if (lengths[block] <= 0)
            {
                throw new InvalidDataException("A block of the saved scan has no length.");
            }

            compressedLength += lengths[block];
        }

        var position = file.Position;
        if (compressedLength > file.Length - position)
        {
            throw new InvalidDataException("The saved scan ends inside a block.");
        }

        for (var block = 0; block < blockCount; block++)
        {
            offsets[block] = position;
            position += lengths[block];
        }

        var array = GC.AllocateUninitializedArray<T>(length);
        var handle = file.SafeFileHandle;
        Parallel.For(0, blockCount, block =>
        {
            var buffer = ArrayPool<byte>.Shared.Rent(lengths[block]);
            try
            {
                var compressed = buffer.AsSpan(0, lengths[block]);
                ReadExactly(handle, compressed, offsets[block]);

                var bytes = MemoryMarshal.AsBytes(array.AsSpan());
                var start = block * blockLength;
                var raw = bytes.Slice(start, Math.Min(blockLength, bytes.Length - start));
                if (!BrotliDecoder.TryDecompress(compressed, raw, out var written) || written != raw.Length)
                {
                    throw new InvalidDataException("A block of the saved scan is damaged.");
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        });

        file.Position = position;
        return array;
    }

    private static void ReadExactly(SafeFileHandle handle, Span<byte> buffer, long offset)
    {
        while (buffer.Length > 0)
        {
            var read = RandomAccess.Read(handle, buffer, offset);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            buffer = buffer[read..];
            offset += read;
        }
    }

    /// <summary>
    /// Whether the arrays fit together as a tree: every index points into the array it is meant for.
    /// The tree is read without further checks afterwards, so a file that was damaged without the
    /// decompression noticing must not get past this.
    /// </summary>
    private static bool IsConsistent(ScanTreeArrays arrays, int root, int orphanage)
    {
        var count = arrays.Parents.Length;
        if (root < 0 || root >= count || arrays.Parents[root] != -1 || orphanage < -1 || orphanage >= count)
        {
            return false;
        }

        var nameStarts = arrays.NameStarts;
        var childStarts = arrays.ChildStarts;
        if (nameStarts[0] != 0 || nameStarts[count] != arrays.Names.Length
            || childStarts[0] != 0 || childStarts[count] != arrays.Children.Length)
        {
            return false;
        }

        var summarizedFiles = arrays.SummarizedFiles;
        var summarizedDirectories = arrays.SummarizedDirectories;
        for (var node = 0; node < count; node++)
        {
            if (nameStarts[node + 1] < nameStarts[node]
                || childStarts[node + 1] < childStarts[node]
                || arrays.Parents[node] < -1
                || arrays.Parents[node] >= count
                || (summarizedFiles is not null && (summarizedFiles[node] < 0 || summarizedDirectories![node] < 0)))
            {
                return false;
            }
        }

        foreach (var child in arrays.Children)
        {
            if ((uint)child >= (uint)count)
            {
                return false;
            }
        }

        return true;
    }
}
