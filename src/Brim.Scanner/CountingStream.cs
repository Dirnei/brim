using Brim.Core;
using Brim.Core.Protocol;

namespace Brim.Scanner;

/// <summary>Reads a scan back as it is written and keeps only totals, for measuring a scan without a receiver.</summary>
internal sealed class CountingStream : Stream
{
    private readonly ScanStreamReader _reader = new();
    private readonly System.Diagnostics.Stopwatch _sinceProgress = new();
    private readonly System.Diagnostics.Stopwatch _sinceDescription = new();
    private long _length;

    public ScanDescription? Description { get; private set; }

    public ScanOutcome? Outcome { get; private set; }

    public List<ScanWarning> Warnings { get; } = [];

    public long Entries { get; private set; }

    public int ProgressReports { get; private set; }

    /// <summary>Time from the description to the first entries.</summary>
    public TimeSpan? FirstEntriesAfter { get; private set; }

    /// <summary>Longest time between two progress reports, or between the description and the first.</summary>
    public TimeSpan LongestProgressGap { get; private set; }

    public long Directories { get; private set; }

    public long Links { get; private set; }

    public long AllocatedBytes { get; private set; }

    public long StatedBytes { get; private set; }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => _length;

    public override long Position
    {
        get => _length;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _length += buffer.Length;
        _reader.Append(buffer);
        while (_reader.TryRead(out var message))
        {
            switch (message)
            {
                case ScanMessage.Described described:
                    Description = described.Description;
                    _sinceProgress.Restart();
                    _sinceDescription.Restart();
                    break;
                case ScanMessage.Progressed:
                    ProgressReports++;
                    if (_sinceProgress.Elapsed > LongestProgressGap)
                    {
                        LongestProgressGap = _sinceProgress.Elapsed;
                    }

                    _sinceProgress.Restart();
                    break;
                case ScanMessage.Warned warned:
                    Warnings.Add(warned.Warning);
                    break;
                case ScanMessage.Ended ended:
                    Outcome = ended.Outcome;
                    break;
                case ScanMessage.Entries entries:
                    FirstEntriesAfter ??= _sinceDescription.Elapsed;
                    foreach (ref readonly var entry in entries.Batch.Entries)
                    {
                        Entries++;
                        Directories += entry.IsDirectory ? 1 : 0;
                        Links += entry.IsLink ? 1 : 0;
                        AllocatedBytes += entry.AllocatedBytes;
                        StatedBytes += entry.StatedBytes;
                    }

                    break;
            }
        }
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
