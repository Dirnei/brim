using Akka;
using Akka.Streams.Dsl;
using Akka.Util;
using Brim.Core.Protocol;

namespace Brim.Sessions;

/// <summary>Turns the bytes a scanner sends into a stream of its messages.</summary>
internal static class ScanIngest
{
    private const int ChunkLength = 256 * 1024;

    /// <summary>
    /// Reads <paramref name="channel"/> to its end and emits every message of the scan. The stream fails with a
    /// <see cref="ScanProtocolException"/> when the bytes are not a valid scan, which includes a channel
    /// that closes before the scan's outcome. Reading only goes on as fast as the messages are taken.
    /// </summary>
    public static Source<ScanMessage, NotUsed> From(Stream channel) =>
        Source.UnfoldResourceAsync<List<ScanMessage>, Decoder>(
                () => Task.FromResult(new Decoder(channel)),
                decoder => decoder.ReadAsync(),
                _ => Task.FromResult(Done.Instance))
            .SelectMany(messages => messages);

    private sealed class Decoder(Stream channel)
    {
        private readonly ScanStreamReader _reader = new();
        private readonly byte[] _chunk = new byte[ChunkLength];

        /// <summary>Reads the next piece and returns the messages it completed, or nothing at the end.</summary>
        public async Task<Option<List<ScanMessage>>> ReadAsync()
        {
            var length = await channel.ReadAsync(_chunk);
            if (length == 0)
            {
                _reader.Complete();
                return Option<List<ScanMessage>>.None;
            }

            _reader.Append(_chunk.AsSpan(0, length));
            var messages = new List<ScanMessage>();
            while (_reader.TryRead(out var message))
            {
                messages.Add(message!);
            }

            return messages;
        }
    }
}
