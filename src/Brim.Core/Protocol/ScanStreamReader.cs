using System.Buffers.Binary;

namespace Brim.Core.Protocol;

/// <summary>
/// Reads a scanner's stream from bytes that arrive in pieces of any size. Feed pieces with
/// <see cref="Append"/>, take messages with <see cref="TryRead"/>, and call <see cref="Complete"/>
/// when the channel closes. Anything that is not a valid stream ends in a <see cref="ScanProtocolException"/>.
/// </summary>
public sealed class ScanStreamReader
{
    /// <summary>Longest frame accepted. Writers stay far below it.</summary>
    private const int LongestFrame = 1024 * 1024;

    private readonly char[] _text = new char[ushort.MaxValue];
    private byte[] _buffer = new byte[2 * ScanProtocol.FrameLimit];
    private int _start;
    private int _end;
    private Stage _stage = Stage.Greeting;

    private enum Stage
    {
        Greeting,
        Description,
        Entries,
        Ended,
    }

    /// <summary>Entries read so far.</summary>
    public long EntriesRead { get; private set; }

    /// <summary>Adds bytes received from the channel.</summary>
    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (_end + bytes.Length > _buffer.Length)
        {
            var pending = _end - _start;
            if (pending + bytes.Length > _buffer.Length)
            {
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, pending + bytes.Length));
            }

            _buffer.AsSpan(_start, pending).CopyTo(_buffer);
            _start = 0;
            _end = pending;
        }

        bytes.CopyTo(_buffer.AsSpan(_end));
        _end += bytes.Length;
    }

    /// <summary>Reads the next message if all of its bytes have arrived.</summary>
    /// <exception cref="ScanProtocolException">The bytes are not a valid stream.</exception>
    public bool TryRead(out ScanMessage? message)
    {
        while (true)
        {
            message = null;
            var pending = _buffer.AsSpan(_start, _end - _start);

            if (_stage == Stage.Greeting && pending.Length > 0)
            {
                // A stream from anything but a scanner is recognised by its first bytes, before trusting a length.
                var expected = ScanProtocol.FrameHeaderLength + ScanProtocol.Magic.Length;
                var seen = Math.Min(pending.Length, expected);
                if (!pending[..seen].SequenceEqual(GreetingStart[..seen]))
                {
                    throw new ScanProtocolException("The stream does not start with a greeting; it does not come from a scanner.");
                }
            }

            if (pending.Length < ScanProtocol.FrameHeaderLength)
            {
                return false;
            }

            var length = BinaryPrimitives.ReadUInt32LittleEndian(pending);
            if (length is < 1 or > LongestFrame)
            {
                throw new ScanProtocolException($"A message states an impossible length of {length} bytes.");
            }

            var frameLength = 4 + (int)length;
            if (pending.Length < frameLength)
            {
                return false;
            }

            if (_stage == Stage.Ended)
            {
                throw new ScanProtocolException("The stream continues after its outcome.");
            }

            var kind = pending[4];
            var payload = new FrameReader(pending[ScanProtocol.FrameHeaderLength..frameLength]);
            _start += frameLength;

            message = Decode(kind, ref payload);
            if (!payload.IsAtEnd)
            {
                throw new ScanProtocolException($"A message of kind {kind} is longer than the fields it contains.");
            }

            // The greeting is checked here and not passed on; go on with the message after it.
            if (message is not null)
            {
                return true;
            }
        }
    }

    /// <summary>States that the channel closed.</summary>
    /// <exception cref="ScanProtocolException">The stream stopped inside a message or before its outcome.</exception>
    public void Complete()
    {
        if (_end > _start)
        {
            throw new ScanProtocolException("The stream ended in the middle of a message.");
        }

        if (_stage != Stage.Ended)
        {
            throw new ScanProtocolException("The stream ended without an outcome; the scanner stopped unexpectedly.");
        }
    }

    private static ReadOnlySpan<byte> GreetingStart => [7, 0, 0, 0, (byte)MessageKind.Greeting, (byte)'B', (byte)'R', (byte)'I', (byte)'M'];

    private ScanMessage? Decode(byte kind, ref FrameReader payload)
    {
        if (_stage == Stage.Greeting)
        {
            // The first bytes were checked already; what is left is the version.
            payload.ReadBytes(ScanProtocol.Magic.Length);
            var version = payload.ReadUInt16();
            if (version != ScanProtocol.Version)
            {
                throw new ScanProtocolException(
                    $"The scanner speaks protocol version {version}; this application supports version {ScanProtocol.Version}.");
            }

            _stage = Stage.Description;
            return null;
        }

        switch ((MessageKind)kind)
        {
            case MessageKind.Description when _stage == Stage.Description:
                var strategy = (ScanStrategy)payload.ReadByte();
                var isApproximate = payload.ReadByte() != 0;
                var capacityBytes = payload.ReadInt64();
                var usedBytes = payload.ReadInt64();
                var volume = new string(payload.ReadText(_text));
                _stage = Stage.Entries;
                return new ScanMessage.Described(new ScanDescription(volume, capacityBytes, usedBytes, strategy, isApproximate));

            case MessageKind.Entries when _stage == Stage.Entries:
                return new ScanMessage.Entries(ReadEntries(ref payload));

            case MessageKind.Progress:
                return new ScanMessage.Progressed(new ScanProgress(payload.ReadInt64(), payload.ReadInt64(), payload.ReadInt64()));

            case MessageKind.Warning:
                var subject = new string(payload.ReadText(_text));
                var reason = new string(payload.ReadText(_text));
                return new ScanMessage.Warned(new ScanWarning(subject, reason));

            case MessageKind.Outcome:
                var status = (ScanStatus)payload.ReadByte();
                var entries = payload.ReadInt64();
                var duration = TimeSpan.FromMilliseconds(payload.ReadInt64());
                var message = new string(payload.ReadText(_text));
                if (status is not (ScanStatus.Completed or ScanStatus.Cancelled or ScanStatus.Failed))
                {
                    throw new ScanProtocolException($"The outcome states an unknown status {(byte)status}.");
                }

                if (status == ScanStatus.Completed && entries != EntriesRead)
                {
                    throw new ScanProtocolException(
                        $"The scanner states it sent {entries} entries, but {EntriesRead} arrived.");
                }

                _stage = Stage.Ended;
                return new ScanMessage.Ended(new ScanOutcome(status, entries, duration, message));

            case MessageKind.Greeting:
                throw new ScanProtocolException("The stream contains a second greeting.");

            case MessageKind.Description:
                throw new ScanProtocolException("The stream contains a second scan description.");

            case MessageKind.Entries:
                throw new ScanProtocolException("Entries arrived before the scan description.");

            default:
                throw new ScanProtocolException($"The stream contains a message of unknown kind {kind}.");
        }
    }

    private EntryBatch ReadEntries(ref FrameReader payload)
    {
        int count = payload.ReadUInt16();
        var batch = new EntryBatch(count, count * 24);

        for (var i = 0; i < count; i++)
        {
            var id = payload.ReadInt64();
            var parentId = payload.ReadInt64();
            var flags = (EntryFlags)payload.ReadByte();
            var allocatedBytes = payload.ReadInt64();
            var statedBytes = payload.ReadInt64();
            batch.Add(id, parentId, flags, allocatedBytes, statedBytes, payload.ReadText(_text));
        }

        EntriesRead += count;
        return batch;
    }
}
