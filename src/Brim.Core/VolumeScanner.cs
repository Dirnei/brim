using System.Diagnostics;
using System.Runtime.Versioning;
using Brim.Core.DirectoryWalk;
using Brim.Core.Ntfs;
using Brim.Core.Protocol;

namespace Brim.Core;

/// <summary>What to scan and how.</summary>
/// <param name="Target">A volume such as <c>C:</c>, or a directory.</param>
/// <param name="Strategy">The strategy to use, or null to pick the fastest one possible.</param>
/// <param name="ThreadCount">Threads for parsing the file table or for listing directories.</param>
public sealed record ScanRequest(string Target, ScanStrategy? Strategy, int ThreadCount);

/// <summary>Runs one scan from start to end and writes it as a scanner stream.</summary>
public static class VolumeScanner
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Scans the target and writes greeting, description, entries, progress, warnings and exactly one outcome
    /// to <paramref name="output"/>. Failures of the scan are reported in the stream, not thrown.
    /// </summary>
    /// <returns>How the scan ended.</returns>
    public static ScanStatus Run(ScanRequest request, Stream output, CancellationToken cancellationToken = default)
    {
        var writer = new ScanStreamWriter(output);
        var stopwatch = Stopwatch.StartNew();

        // The scan writes entries on this thread while a timer writes progress; this keeps frames whole.
        var gate = new Lock();
        var latest = default(ScanProgress);
        var hasProgress = false;
        var ended = false;

        writer.WriteGreeting();

        using var timer = new Timer(_ =>
        {
            try
            {
                lock (gate)
                {
                    // Also before the scan has reported anything: the receiver learns that the scanner is alive.
                    if (!ended)
                    {
                        writer.WriteProgress(latest);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // The output is gone. The scanning thread finds out with its next write.
            }
        });

        ScanStatus status;
        var message = "";
        try
        {
            var target = ScanTarget.Resolve(request);
            lock (gate)
            {
                writer.WriteDescription(target.Describe());
            }

            timer.Change(ProgressInterval, ProgressInterval);
            target.Scan(
                request.ThreadCount,
                batch =>
                {
                    lock (gate)
                    {
                        writer.WriteEntries(batch);
                    }
                },
                progress =>
                {
                    lock (gate)
                    {
                        latest = progress;
                        hasProgress = true;
                    }
                },
                warning =>
                {
                    lock (gate)
                    {
                        writer.WriteWarning(warning);
                    }
                },
                cancellationToken);
            status = ScanStatus.Completed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            status = ScanStatus.Cancelled;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidDataException)
        {
            status = ScanStatus.Failed;
            message = exception.Message;
        }

        lock (gate)
        {
            ended = true;
            if (status == ScanStatus.Completed && hasProgress)
            {
                writer.WriteProgress(latest);
            }

            writer.WriteOutcome(status, stopwatch.Elapsed, message);
        }

        return status;
    }

    /// <summary>The target of a request, checked and ready to scan.</summary>
    private abstract class ScanTarget
    {
        public static ScanTarget Resolve(ScanRequest request)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(request.ThreadCount, 1);

            var target = request.Target.Trim();
            var isVolume = target.Length is 1 or 2 or 3
                && char.IsAsciiLetter(target[0])
                && (target.Length < 2 || target[1] == ':')
                && (target.Length < 3 || target[2] is '\\' or '/');

            string name;
            string root;
            if (isVolume)
            {
                name = char.ToUpperInvariant(target[0]) + ":";
                root = name + "\\";
            }
            else
            {
                root = Path.GetFullPath(target);
                name = root;
            }

            if (!Directory.Exists(root))
            {
                throw new DirectoryNotFoundException(isVolume
                    ? $"Volume '{name}' does not exist or is not ready."
                    : $"Directory '{name}' does not exist.");
            }

            var drive = new DriveInfo(Path.GetPathRoot(root) ?? root);
            var strategy = request.Strategy
                ?? (isVolume ? ScanStrategySelection.Select(drive.DriveFormat, Environment.IsPrivilegedProcess) : ScanStrategy.DirectoryWalk);

            if (strategy != ScanStrategy.FileTable)
            {
                return new Walk(name, root, drive);
            }

            if (!isVolume)
            {
                throw new NotSupportedException($"The file table can only be read for a whole volume, not for '{name}'.");
            }

            if (!OperatingSystem.IsWindows())
            {
                throw new NotSupportedException("Reading the file table is only supported on Windows.");
            }

            return new FileTable(name);
        }

        public abstract ScanDescription Describe();

        public abstract void Scan(
            int threadCount,
            Action<EntryBatch> sink,
            Action<ScanProgress> progress,
            Action<ScanWarning> warning,
            CancellationToken cancellationToken);

        private sealed class Walk(string name, string root, DriveInfo drive) : ScanTarget
        {
            public override ScanDescription Describe() => new(
                name,
                drive.TotalSize,
                drive.TotalSize - drive.TotalFreeSpace,
                ScanStrategy.DirectoryWalk,
                ScanStrategy.DirectoryWalk.IsApproximate());

            public override void Scan(
                int threadCount,
                Action<EntryBatch> sink,
                Action<ScanProgress> progress,
                Action<ScanWarning> warning,
                CancellationToken cancellationToken) =>
                DirectoryWalkScan.Scan(root, threadCount, sink, progress, warning, cancellationToken);
        }

        [SupportedOSPlatform("windows")]
        private sealed class FileTable(string name) : ScanTarget
        {
            private readonly NtfsVolume _volume = NtfsVolume.Open(name);

            public override ScanDescription Describe() => new(
                name,
                _volume.CapacityBytes,
                _volume.UsedBytes,
                ScanStrategy.FileTable,
                ScanStrategy.FileTable.IsApproximate());

            public override void Scan(
                int threadCount,
                Action<EntryBatch> sink,
                Action<ScanProgress> progress,
                Action<ScanWarning> warning,
                CancellationToken cancellationToken)
            {
                using (_volume)
                {
                    MasterFileTableScan.Scan(_volume, threadCount, sink, progress, warning, cancellationToken);
                }
            }
        }
    }
}
