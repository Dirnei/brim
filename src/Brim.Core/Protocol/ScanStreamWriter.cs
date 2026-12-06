namespace Brim.Core.Protocol;

/// <summary>
/// Writes a scan as the stream of frames the application reads. Every frame goes to the output in one write.
/// Not safe for use from several threads at once.
/// </summary>
public sealed class ScanStreamWriter(Stream output)
{
    private readonly byte[] _frame = new byte[ScanProtocol.FrameLimit];

    /// <summary>Entries written so far.</summary>
    public long EntriesWritten { get; private set; }

    /// <summary>Must be the first thing written.</summary>
    public void WriteGreeting()
    {
        var frame = new FrameWriter(_frame);
        frame.WriteBytes(ScanProtocol.Magic);
        frame.WriteUInt16(ScanProtocol.Version);
        output.Write(frame.Finish(MessageKind.Greeting));
    }

    /// <summary>Must be written before the first entry.</summary>
    public void WriteDescription(ScanDescription description)
    {
        var frame = new FrameWriter(_frame);
        frame.WriteByte((byte)description.Strategy);
        frame.WriteByte((byte)(description.IsApproximate ? 1 : 0));
        frame.WriteInt64(description.CapacityBytes);
        frame.WriteInt64(description.UsedBytes);
        frame.WriteText(Limited(description.Volume));
        output.Write(frame.Finish(MessageKind.Description));
    }

    /// <summary>Writes the entries of a batch in as few frames as the frame size limit allows.</summary>
    public void WriteEntries(EntryBatch batch)
    {
        var entries = batch.Entries;
        var index = 0;

        while (index < entries.Length)
        {
            var frame = new FrameWriter(_frame);
            frame.WriteUInt16(0);
            var count = 0;

            while (index < entries.Length && count < ushort.MaxValue)
            {
                ref readonly var entry = ref entries[index];
                var name = batch.NameOf(entry);
                if (frame.Position + ScanProtocol.EntryFixedLength + name.Length * 2 > _frame.Length)
                {
                    if (count == 0)
                    {
                        throw new ArgumentException($"A name of {name.Length} characters does not fit into a frame.", nameof(batch));
                    }

                    break;
                }

                frame.WriteInt64(entry.Id);
                frame.WriteInt64(entry.ParentId);
                frame.WriteByte((byte)entry.Flags);
                frame.WriteInt64(entry.AllocatedBytes);
                frame.WriteInt64(entry.StatedBytes);
                frame.WriteText(name);
                count++;
                index++;
            }

            // The count is known only now; it sits right after the header.
            var finished = frame.Finish(MessageKind.Entries);
            new FrameWriter(_frame).WriteUInt16((ushort)count);
            output.Write(finished);
            EntriesWritten += count;
        }
    }

    public void WriteProgress(ScanProgress progress)
    {
        var frame = new FrameWriter(_frame);
        frame.WriteInt64(progress.Entries);
        frame.WriteInt64(progress.WorkDone);
        frame.WriteInt64(progress.WorkTotal);
        output.Write(frame.Finish(MessageKind.Progress));
    }

    public void WriteWarning(ScanWarning warning)
    {
        var frame = new FrameWriter(_frame);
        frame.WriteText(Limited(warning.Subject));
        frame.WriteText(Limited(warning.Reason));
        output.Write(frame.Finish(MessageKind.Warning));
    }

    /// <summary>Must be the last thing written, exactly once.</summary>
    public void WriteOutcome(ScanStatus status, TimeSpan duration, string message = "")
    {
        var frame = new FrameWriter(_frame);
        frame.WriteByte((byte)status);
        frame.WriteInt64(EntriesWritten);
        frame.WriteInt64((long)duration.TotalMilliseconds);
        frame.WriteText(Limited(message));
        output.Write(frame.Finish(MessageKind.Outcome));
        output.Flush();
    }

    private static ReadOnlySpan<char> Limited(string text) =>
        text.AsSpan(0, Math.Min(text.Length, ScanProtocol.TextLimit));
}
