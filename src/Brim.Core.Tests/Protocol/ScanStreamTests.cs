using System.Buffers.Binary;
using Brim.Core.Protocol;

namespace Brim.Core.Tests.Protocol;

public class ScanStreamTests
{
    private static readonly ScanDescription Description = new("C:", 999L << 30, 993L << 30, ScanStrategy.FileTable, false);

    private static byte[] Write(Action<ScanStreamWriter> write)
    {
        var stream = new MemoryStream();
        write(new ScanStreamWriter(stream));
        return stream.ToArray();
    }

    /// <summary>Decodes a stream delivered in pieces of the given size, the way a channel would deliver it.</summary>
    private static List<ScanMessage> Read(byte[] stream, int chunkLength = 4096)
    {
        var reader = new ScanStreamReader();
        var messages = new List<ScanMessage>();
        for (var offset = 0; offset < stream.Length; offset += chunkLength)
        {
            reader.Append(stream.AsSpan(offset, Math.Min(chunkLength, stream.Length - offset)));
            while (reader.TryRead(out var message))
            {
                messages.Add(message!);
            }
        }

        reader.Complete();
        return messages;
    }

    private static List<string> Describe(IEnumerable<ScanMessage> messages)
    {
        var lines = new List<string>();
        foreach (var message in messages)
        {
            if (message is ScanMessage.Entries entries)
            {
                foreach (ref readonly var entry in entries.Batch.Entries)
                {
                    var name = string.Join(' ', entries.Batch.NameOf(entry).ToArray().Select(unit => ((int)unit).ToString("X4")));
                    lines.Add($"{entry.Id} {entry.ParentId} {entry.Flags} {entry.AllocatedBytes} {entry.StatedBytes} {name}");
                }
            }
            else
            {
                lines.Add(message.ToString());
            }
        }

        return lines;
    }

    private static EntryBatch Batch(int count, int seed)
    {
        var random = new Random(seed);
        var batch = new EntryBatch();
        for (var i = 0; i < count; i++)
        {
            var name = string.Create(random.Next(1, 256), random, static (span, random) =>
            {
                for (var c = 0; c < span.Length; c++)
                {
                    span[c] = (char)random.Next(0x20, 0x3000);
                }
            });
            batch.Add(seed * 100_000L + i, random.NextInt64(1L << 48), (EntryFlags)random.Next(8), random.NextInt64(), random.NextInt64(), name);
        }

        return batch;
    }

    /// <summary>A stream with every kind of message, large enough to span many frames.</summary>
    private static byte[] FullStream() => Write(writer =>
    {
        writer.WriteGreeting();
        writer.WriteDescription(Description);
        writer.WriteEntries(Batch(3000, seed: 1));
        writer.WriteProgress(new ScanProgress(3000, 1 << 20, 4 << 20));
        writer.WriteWarning(new ScanWarning(@"C:\System Volume Information", "access was denied"));
        writer.WriteEntries(Batch(2500, seed: 2));
        writer.WriteOutcome(ScanStatus.Completed, TimeSpan.FromMilliseconds(3456));
    });

    [Fact]
    public void Round_trips_every_kind_of_message()
    {
        var first = Batch(3000, seed: 1);
        var second = Batch(2500, seed: 2);

        var messages = Read(FullStream());

        List<ScanMessage> expected =
        [
            new ScanMessage.Described(Description),
            new ScanMessage.Entries(first),
            new ScanMessage.Progressed(new ScanProgress(3000, 1 << 20, 4 << 20)),
            new ScanMessage.Warned(new ScanWarning(@"C:\System Volume Information", "access was denied")),
            new ScanMessage.Entries(second),
            new ScanMessage.Ended(new ScanOutcome(ScanStatus.Completed, 5500, TimeSpan.FromMilliseconds(3456), "")),
        ];
        Assert.Equal(Describe(expected), Describe(messages));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(64 * 1024)]
    public void Reads_the_same_messages_however_the_stream_is_cut_into_pieces(int chunkLength)
    {
        var stream = FullStream();

        Assert.Equal(Describe(Read(stream, stream.Length)), Describe(Read(stream, chunkLength)));
    }

    [Fact]
    public void Never_writes_a_frame_larger_than_the_limit()
    {
        var stream = Write(writer => writer.WriteEntries(Batch(20_000, seed: 3)));

        var frames = 0;
        var entries = 0;
        for (var offset = 0; offset < stream.Length;)
        {
            var frameLength = 4 + BinaryPrimitives.ReadInt32LittleEndian(stream.AsSpan(offset));
            Assert.InRange(frameLength, ScanProtocol.FrameHeaderLength + 2, ScanProtocol.FrameLimit);
            entries += BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(offset + ScanProtocol.FrameHeaderLength));
            offset += frameLength;
            frames++;
        }

        Assert.Equal(20_000, entries);

        // 20,000 entries of about 290 bytes each: full frames, not one frame per entry.
        Assert.InRange(frames, 80, 100);
    }

    [Fact]
    public void Keeps_names_that_are_not_valid_text()
    {
        var name = "caf\u00E9 \uD800 \uDFFF\uD800 \u65E5\u672C";
        var batch = new EntryBatch();
        batch.Add(7, 5, EntryFlags.None, 4096, 100, name);

        var stream = Write(writer =>
        {
            writer.WriteGreeting();
            writer.WriteDescription(Description);
            writer.WriteEntries(batch);
            writer.WriteOutcome(ScanStatus.Completed, TimeSpan.Zero);
        });

        var received = Read(stream).OfType<ScanMessage.Entries>().Single().Batch;
        Assert.Equal(name, new string(received.NameOf(received.Entries[0])));
    }

    [Fact]
    public void Rejects_a_stream_that_does_not_start_with_a_greeting()
    {
        var exception = Assert.Throws<ScanProtocolException>(() => Read("Access is denied.\r\n"u8.ToArray()));

        Assert.Contains("does not come from a scanner", exception.Message);
    }

    [Fact]
    public void Rejects_a_stream_that_starts_with_another_message()
    {
        var stream = Write(writer => writer.WriteDescription(Description));

        Assert.Throws<ScanProtocolException>(() => Read(stream));
    }

    [Fact]
    public void Rejects_a_version_it_does_not_support_and_states_both()
    {
        var stream = Write(writer => writer.WriteGreeting());
        BinaryPrimitives.WriteUInt16LittleEndian(stream.AsSpan(9), 7);

        var exception = Assert.Throws<ScanProtocolException>(() => Read(stream));

        Assert.Contains("version 7", exception.Message);
        Assert.Contains($"version {ScanProtocol.Version}", exception.Message);
    }

    [Fact]
    public void Rejects_a_message_of_unknown_kind_and_names_it()
    {
        var stream = Write(writer =>
        {
            writer.WriteGreeting();
            writer.WriteProgress(default);
        });
        stream[11 + 4] = 99;

        var exception = Assert.Throws<ScanProtocolException>(() => Read(stream));

        Assert.Contains("unknown kind 99", exception.Message);
    }

    [Fact]
    public void Rejects_a_stream_that_ends_inside_a_message()
    {
        var stream = FullStream();

        var exception = Assert.Throws<ScanProtocolException>(() => Read(stream[..^3]));

        Assert.Contains("in the middle of a message", exception.Message);
    }

    [Fact]
    public void Rejects_a_completed_outcome_whose_entry_count_differs_from_what_arrived()
    {
        var stream = Write(writer =>
        {
            writer.WriteGreeting();
            writer.WriteDescription(Description);
            writer.WriteEntries(Batch(10, seed: 4));
            writer.WriteOutcome(ScanStatus.Completed, TimeSpan.Zero);
        });

        // The outcome is the last frame: status, then the count.
        var outcomeStart = stream.Length - (ScanProtocol.FrameHeaderLength + 1 + 8 + 8 + 2);
        BinaryPrimitives.WriteInt64LittleEndian(stream.AsSpan(outcomeStart + ScanProtocol.FrameHeaderLength + 1), 11);

        var exception = Assert.Throws<ScanProtocolException>(() => Read(stream));

        Assert.Contains("11 entries, but 10 arrived", exception.Message);
    }

    [Fact]
    public void Treats_a_stream_that_ends_without_an_outcome_as_failed()
    {
        var stream = Write(writer =>
        {
            writer.WriteGreeting();
            writer.WriteDescription(Description);
            writer.WriteEntries(Batch(10, seed: 5));
        });

        var exception = Assert.Throws<ScanProtocolException>(() => Read(stream));

        Assert.Contains("without an outcome", exception.Message);
    }

    [Fact]
    public void Rejects_entries_before_the_description_and_anything_after_the_outcome()
    {
        var early = Write(writer =>
        {
            writer.WriteGreeting();
            writer.WriteEntries(Batch(1, seed: 6));
        });
        var late = Write(writer =>
        {
            writer.WriteGreeting();
            writer.WriteOutcome(ScanStatus.Failed, TimeSpan.Zero, "The volume does not exist.");
            writer.WriteProgress(default);
        });

        Assert.Throws<ScanProtocolException>(() => Read(early));
        Assert.Throws<ScanProtocolException>(() => Read(late));
    }

    [Fact]
    public void Accepts_a_failure_reported_before_any_description()
    {
        var stream = Write(writer =>
        {
            writer.WriteGreeting();
            writer.WriteOutcome(ScanStatus.Failed, TimeSpan.Zero, "Volume 'Q:' does not exist.");
        });

        var outcome = Assert.IsType<ScanMessage.Ended>(Assert.Single(Read(stream))).Outcome;

        Assert.Equal((ScanStatus.Failed, "Volume 'Q:' does not exist."), (outcome.Status, outcome.Message));
    }

    [Fact]
    public void Rejects_a_message_whose_fields_do_not_fit_its_length()
    {
        var stream = Write(writer =>
        {
            writer.WriteGreeting();
            writer.WriteProgress(default);
        });

        // Shorten the progress message by one byte, in its stated length and in the stream.
        BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(11), 24);

        Assert.Throws<ScanProtocolException>(() => Read(stream[..^1]));
    }
}
