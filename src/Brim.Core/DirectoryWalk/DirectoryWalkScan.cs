using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Runtime.ExceptionServices;

namespace Brim.Core.DirectoryWalk;

/// <summary>
/// Scans a directory tree by listing every directory. Works on any filesystem without special rights, but
/// its sizes are approximate: it only sees the size a file states, reports that as the space the file
/// occupies, and counts data shared by several names once per name.
/// </summary>
public static class DirectoryWalkScan
{
    /// <summary>Identifier of the root entry, which names itself as its parent.</summary>
    public const long RootId = 1;

    private const int EntriesPerHandover = 2048;
    private const int IdsPerClaim = 4096;

    private static readonly EnumerationOptions ListOneDirectory = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <summary>Lists every file and directory below <paramref name="root"/>, the root itself included.</summary>
    /// <param name="root">Directory to start from, for example <c>C:\</c>.</param>
    /// <param name="threadCount">Number of threads listing directories at the same time.</param>
    /// <param name="sink">Receives the entries, always on the calling thread. The batch is reused after the call.</param>
    /// <param name="progress">Called on the calling thread. The amount of work is not known in advance.</param>
    /// <param name="warning">Called on the calling thread for every directory that could not be listed.</param>
    public static void Scan(
        string root,
        int threadCount,
        Action<EntryBatch> sink,
        Action<ScanProgress>? progress = null,
        Action<ScanWarning>? warning = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threadCount, 1);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Directory '{root}' does not exist.");
        }

        // Every wait ends when this is cancelled, whether by the caller or by a failure.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = stop.Token;

        // A fixed set of outputs circulates between the listing threads and the caller.
        var poolSize = threadCount * 2 + 2;
        using var free = new BlockingCollection<Output>(poolSize);
        using var filled = new BlockingCollection<Output>(poolSize);
        for (var i = 0; i < poolSize; i++)
        {
            free.Add(new Output());
        }

        var shared = new Shared();
        shared.Pending.Push((root, RootId));

        Exception? failure = null;
        var running = threadCount;

        void Stop(Exception exception)
        {
            // A cancellation nobody asked for is a failure like any other.
            if (exception is not OperationCanceledException || !stop.IsCancellationRequested)
            {
                Interlocked.CompareExchange(ref failure, exception, null);
            }

            stop.Cancel();
        }

        void Work()
        {
            try
            {
                var worker = new Worker(shared, free.Take(token));
                var wait = new SpinWait();
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (shared.Pending.TryPop(out var directory))
                    {
                        wait.Reset();
                        worker.List(directory.Path, directory.Id);
                        Interlocked.Decrement(ref shared.Unfinished);

                        if (worker.Output.Entries.Count >= EntriesPerHandover)
                        {
                            filled.Add(worker.Output, token);
                            worker.Output = free.Take(token);
                        }
                    }
                    else if (Interlocked.Read(ref shared.Unfinished) == 0)
                    {
                        break;
                    }
                    else
                    {
                        wait.SpinOnce();
                    }
                }

                filled.Add(worker.Output, token);
                if (Interlocked.Decrement(ref running) == 0)
                {
                    filled.CompleteAdding();
                }
            }
            catch (Exception exception)
            {
                Stop(exception);
            }
        }

        var threads = new Thread[threadCount];
        for (var i = 0; i < threadCount; i++)
        {
            threads[i] = new Thread(Work) { IsBackground = true, Name = "Directory walk " + i };
            threads[i].Start();
        }

        try
        {
            var rootEntry = new EntryBatch();
            rootEntry.Add(RootId, RootId, EntryFlags.Directory, 0, 0, ".");
            sink(rootEntry);
            var entries = 1L;

            foreach (var output in filled.GetConsumingEnumerable(token))
            {
                if (warning is not null)
                {
                    foreach (var item in output.Warnings)
                    {
                        warning(item);
                    }
                }

                if (output.Entries.Count > 0)
                {
                    entries += output.Entries.Count;
                    sink(output.Entries);
                    progress?.Invoke(new ScanProgress(entries, 0, 0));
                }

                output.Entries.Clear();
                output.Warnings.Clear();
                free.Add(output, token);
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
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>Counts names, files and directories below <paramref name="root"/>, the root itself included.</summary>
    public static ScanCount Count(string root, int threadCount, CancellationToken cancellationToken = default)
    {
        var count = default(ScanCount);
        Scan(
            root,
            threadCount,
            batch =>
            {
                foreach (ref readonly var entry in batch.Entries)
                {
                    count.Entries++;
                    if (entry.IsDirectory)
                    {
                        count.Directories++;
                    }
                    else
                    {
                        count.Files++;
                    }

                    count.StatedBytes += entry.StatedBytes;
                }
            },
            warning: _ => count.Skipped++,
            cancellationToken: cancellationToken);
        return count;
    }

    private sealed class Output
    {
        public EntryBatch Entries { get; } = new();

        public List<ScanWarning> Warnings { get; } = [];
    }

    private sealed class Shared
    {
        public readonly ConcurrentStack<(string Path, long Id)> Pending = new();

        /// <summary>Directories found but not yet listed to the end.</summary>
        public long Unfinished = 1;

        public long LastClaimedId = RootId;
    }

    /// <summary>The state of one listing thread.</summary>
    private sealed class Worker(Shared shared, Output output)
    {
        private long _nextId;
        private long _idsLeft;

        public Output Output { get; set; } = output;

        public void List(string directory, long directoryId)
        {
            try
            {
                using var lister = new Lister(directory, directoryId, this);
                while (lister.MoveNext())
                {
                }
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                var reason = exception is UnauthorizedAccessException ? "access was denied" : exception.Message;
                Output.Warnings.Add(new ScanWarning(directory, reason));
            }
        }

        public void Add(ref FileSystemEntry entry, long parentId)
        {
            var id = ClaimId();
            var flags = EntryFlags.None;
            var isLinkElsewhere = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
            if (isLinkElsewhere)
            {
                flags |= EntryFlags.ReparsePoint;
            }

            if (entry.IsDirectory)
            {
                flags |= EntryFlags.Directory;
                Output.Entries.Add(id, parentId, flags, 0, 0, entry.FileName);

                // Junctions, symbolic links and mount points are listed but never entered.
                if (!isLinkElsewhere)
                {
                    Interlocked.Increment(ref shared.Unfinished);
                    shared.Pending.Push((entry.ToFullPath(), id));
                }
            }
            else
            {
                // The space a file occupies is not known here; the size it states stands in for it.
                var length = entry.Length;
                Output.Entries.Add(id, parentId, flags, length, length, entry.FileName);
            }
        }

        private long ClaimId()
        {
            if (_idsLeft == 0)
            {
                _nextId = Interlocked.Add(ref shared.LastClaimedId, IdsPerClaim) - IdsPerClaim + 1;
                _idsLeft = IdsPerClaim;
            }

            _idsLeft--;
            return _nextId++;
        }
    }

    /// <summary>Lists one directory straight into the worker's output, without creating an object per entry.</summary>
    private sealed class Lister(string directory, long directoryId, Worker worker)
        : FileSystemEnumerator<bool>(directory, ListOneDirectory)
    {
        protected override bool TransformEntry(ref FileSystemEntry entry)
        {
            worker.Add(ref entry, directoryId);
            return true;
        }
    }
}
