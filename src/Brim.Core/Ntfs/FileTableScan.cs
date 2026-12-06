using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Brim.Core.Ntfs;

/// <summary>Supplies the file table front to back.</summary>
internal interface IFileTableReader
{
    /// <summary>Length of the part of the table that holds records.</summary>
    long TotalBytes { get; }

    /// <summary>Fills <paramref name="block"/> with the next whole records and returns their length, or zero at the end.</summary>
    int ReadNext(Span<byte> block);
}

/// <summary>
/// Turns a file table into entries: one thread reads, several parse, and the calling thread hands out the entries.
/// Works on any platform; where the table comes from is the reader's business.
/// </summary>
internal static class FileTableScan
{
    /// <summary>Size of one read. A multiple of every cluster and record size in use.</summary>
    public const int DefaultBlockLength = 4 * 1024 * 1024;

    /// <param name="sink">Receives the entries, always on the calling thread. The batch is reused after the call.</param>
    /// <param name="progress">Called on the calling thread with entries produced and bytes of the table read.</param>
    /// <param name="warning">Called on the calling thread for every record that had to be skipped.</param>
    public static void Run(
        IFileTableReader reader,
        int recordLength,
        int clusterLength,
        int parserCount,
        Action<EntryBatch> sink,
        Action<ScanProgress>? progress = null,
        Action<ScanWarning>? warning = null,
        CancellationToken cancellationToken = default,
        int blockLength = DefaultBlockLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(parserCount, 1);

        // Every wait in the pipeline ends when this is cancelled, whether by the caller or by a failure.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = stop.Token;

        // A fixed set of blocks and results circulates, so a slow stage holds the stages before it back.
        var poolSize = parserCount + 2;
        using var freeBlocks = new BlockingCollection<AlignedBuffer>(poolSize);
        using var filledBlocks = new BlockingCollection<(AlignedBuffer Block, int Length, long FirstRecordNumber)>(poolSize);
        using var freeResults = new BlockingCollection<ParsedBlock>(poolSize);
        using var parsedResults = new BlockingCollection<ParsedBlock>(poolSize);

        var blocks = new List<AlignedBuffer>(poolSize);
        for (var i = 0; i < poolSize; i++)
        {
            var block = new AlignedBuffer(blockLength);
            blocks.Add(block);
            freeBlocks.Add(block);
            freeResults.Add(new ParsedBlock());
        }

        Exception? failure = null;
        var bytesRead = 0L;
        var parsersRunning = parserCount;
        var totalBytes = reader.TotalBytes;

        void Stop(Exception exception)
        {
            // A cancellation nobody asked for is a failure like any other.
            if (exception is not OperationCanceledException || !stop.IsCancellationRequested)
            {
                Interlocked.CompareExchange(ref failure, exception, null);
            }

            stop.Cancel();
        }

        var threads = new List<Thread>(parserCount + 1)
        {
            new(() =>
            {
                try
                {
                    var position = 0L;
                    while (true)
                    {
                        var block = freeBlocks.Take(token);
                        var length = reader.ReadNext(block.Span);
                        if (length == 0)
                        {
                            break;
                        }

                        filledBlocks.Add((block, length, position / recordLength), token);
                        position += length;
                        Volatile.Write(ref bytesRead, position);
                    }

                    filledBlocks.CompleteAdding();
                }
                catch (Exception exception)
                {
                    Stop(exception);
                }
            })
            {
                IsBackground = true,
                Name = "File table reader",
            },
        };

        for (var i = 0; i < parserCount; i++)
        {
            threads.Add(new Thread(() =>
            {
                try
                {
                    foreach (var (block, length, firstRecordNumber) in filledBlocks.GetConsumingEnumerable(token))
                    {
                        var result = freeResults.Take(token);
                        FileRecordParser.Parse(block.Span[..length], firstRecordNumber, recordLength, clusterLength, result);
                        freeBlocks.Add(block, token);
                        parsedResults.Add(result, token);
                    }

                    if (Interlocked.Decrement(ref parsersRunning) == 0)
                    {
                        parsedResults.CompleteAdding();
                    }
                }
                catch (Exception exception)
                {
                    Stop(exception);
                }
            })
            {
                IsBackground = true,
                Name = "File table parser " + i,
            });
        }

        foreach (var thread in threads)
        {
            thread.Start();
        }

        try
        {
            var fold = new ContinuationFold();
            var entries = 0L;

            foreach (var result in parsedResults.GetConsumingEnumerable(token))
            {
                if (warning is not null)
                {
                    foreach (var item in result.Warnings)
                    {
                        warning(item);
                    }
                }

                foreach (var part in result.Parts)
                {
                    fold.Add(part);
                }

                if (result.Entries.Count > 0)
                {
                    entries += result.Entries.Count;
                    sink(result.Entries);
                }

                result.Clear();
                freeResults.Add(result, token);
                progress?.Invoke(new ScanProgress(entries, Volatile.Read(ref bytesRead), totalBytes));
            }

            var folded = new EntryBatch();
            fold.Complete(folded, warning);
            if (folded.Count > 0)
            {
                entries += folded.Count;
                sink(folded);
                progress?.Invoke(new ScanProgress(entries, Volatile.Read(ref bytesRead), totalBytes));
            }
        }
        catch (Exception exception)
        {
            Stop(exception);
        }
        finally
        {
            stop.Cancel();
            foreach (var thread in threads)
            {
                thread.Join();
            }

            foreach (var block in blocks)
            {
                block.Dispose();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
