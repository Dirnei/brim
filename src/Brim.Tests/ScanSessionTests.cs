using System.Threading.Channels;
using Akka.Actor;
using Akka.Streams;
using Akka.Streams.Dsl;
using Brim.Core;
using Brim.Core.Protocol;
using Brim.Scanners;
using Brim.Sessions;

namespace Brim.Tests;

public sealed class ScanSessionTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly ScanDescription Description = new("T:", 1000, 600, ScanStrategy.FileTable, false);

    private readonly ActorSystem _system = ActorSystem.Create("session-tests");

    public void Dispose() => _system.Terminate().Wait(Patience);

    /// <summary>A scan as a scanner would send it: a root, directories and files, children before their parents.</summary>
    private static byte[] RecordedScan(int directories = 20, int filesPerDirectory = 50, int progressReports = 3, bool withOutcome = true)
    {
        var stream = new MemoryStream();
        var writer = new ScanStreamWriter(stream);
        writer.WriteGreeting();
        writer.WriteDescription(Description);

        var batch = new EntryBatch();
        for (var d = 0; d < directories; d++)
        {
            for (var f = 0; f < filesPerDirectory; f++)
            {
                batch.Add(10_000 + d * 1000 + f, 100 + d, EntryFlags.None, 4096, 1000, $"file-{d}-{f}.bin");
            }

            writer.WriteEntries(batch);
            batch.Clear();
        }

        for (var p = 0; p < progressReports; p++)
        {
            writer.WriteProgress(new ScanProgress(p, p, progressReports));
        }

        for (var d = 0; d < directories; d++)
        {
            batch.Add(100 + d, 5, EntryFlags.Directory, 0, 0, "dir" + d);
        }

        batch.Add(5, 5, EntryFlags.Directory, 0, 0, ".");
        writer.WriteEntries(batch);
        writer.WriteWarning(new ScanWarning("file-table record 99", "it failed its integrity check"));

        if (withOutcome)
        {
            writer.WriteOutcome(ScanStatus.Completed, TimeSpan.FromMilliseconds(1234));
        }

        return stream.ToArray();
    }

    private (IActorRef Session, ChannelReader<object> Events) Start(IScannerLauncher launcher)
    {
        var events = Channel.CreateUnbounded<object>();
        var subscriber = _system.ActorOf(Props.Create(() => new Collector(events.Writer)));
        var session = _system.ActorOf(Props.Create(() => new ScanSessionActor("T:", launcher, subscriber)));
        return (session, events.Reader);
    }

    /// <summary>Reads events up to and including the first that is not progress.</summary>
    private static async Task<List<ScanEvent>> UntilEnd(ChannelReader<object> events)
    {
        using var timeout = new CancellationTokenSource(Patience);
        var received = new List<ScanEvent>();
        while (true)
        {
            var message = (ScanEvent)await events.ReadAsync(timeout.Token);
            received.Add(message);
            if (message is not ScanEvent.Progressed)
            {
                return received;
            }
        }
    }

    private static Task<ScanSessionState> StateOf(IActorRef session) =>
        session.Ask<ScanSessionState>(ScanSessionActor.GetState.Instance, Patience);

    [Fact]
    public async Task Ingest_delivers_every_entry_in_the_order_it_was_sent()
    {
        var scan = RecordedScan();

        var messages = await ScanIngest.From(new SlowStream(scan, pieceLength: 777)).RunWith(Sink.Seq<ScanMessage>(), _system.Materializer());

        var names = new List<string>();
        foreach (var batch in messages.OfType<ScanMessage.Entries>().Select(entries => entries.Batch))
        {
            foreach (ref readonly var entry in batch.Entries)
            {
                names.Add(new string(batch.NameOf(entry)));
            }
        }

        var expected = Enumerable.Range(0, 20).SelectMany(d => Enumerable.Range(0, 50).Select(f => $"file-{d}-{f}.bin"))
            .Concat(Enumerable.Range(0, 20).Select(d => "dir" + d))
            .Append(".");
        Assert.Equal(expected, names);
        Assert.IsType<ScanMessage.Described>(messages[0]);
        Assert.IsType<ScanMessage.Ended>(messages[^1]);
    }

    [Fact]
    public async Task Ingest_fails_when_the_channel_closes_before_the_outcome()
    {
        var scan = RecordedScan(withOutcome: false);

        var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
            ScanIngest.From(new MemoryStream(scan)).RunWith(Sink.Seq<ScanMessage>(), _system.Materializer()));

        Assert.Contains("without an outcome", exception.GetBaseException().Message);
    }

    [Fact]
    public async Task Completes_with_the_tree_of_everything_the_scanner_sent()
    {
        var (session, events) = Start(new FakeLauncher(new MemoryStream(RecordedScan())));

        var received = await UntilEnd(events);

        var result = Assert.IsType<ScanEvent.Completed>(received[^1]).Result;
        Assert.Equal(1 + 20 + 20 * 50, result.Tree.NodeCount);
        Assert.Equal(20 * 50 * 4096, result.Tree.AllocatedBytes(result.Tree.Root));
        Assert.Equal(20, result.Tree.Children(result.Tree.Root).Length);
        Assert.Equal(Description, result.Description);
        Assert.Equal(TimeSpan.FromMilliseconds(1234), result.ScanDuration);
        Assert.True(result.TotalDuration > TimeSpan.Zero);
        Assert.Equal(new ScanWarning("file-table record 99", "it failed its integrity check"), Assert.Single(result.Warnings));
        Assert.Equal(ScanSessionState.Completed, await StateOf(session));
    }

    [Fact]
    public async Task Publishes_progress_a_few_times_per_second_and_the_result_exactly_once()
    {
        // Thousands of progress reports, delivered slowly enough that the scan lasts about a second.
        var scan = RecordedScan(progressReports: 5000);
        var (_, events) = Start(new FakeLauncher(new SlowStream(scan, pieceLength: scan.Length / 100, delay: TimeSpan.FromMilliseconds(10))));

        var received = await UntilEnd(events);
        await Task.Delay(300);

        var progress = received.OfType<ScanEvent.Progressed>().ToList();
        var result = Assert.IsType<ScanEvent.Completed>(received[^1]).Result;
        Assert.InRange(progress.Count, 2, (int)(result.TotalDuration.TotalSeconds * 5) + 2);
        for (var index = 1; index < progress.Count; index++)
        {
            Assert.True(progress[index].Elapsed - progress[index - 1].Elapsed >= TimeSpan.FromMilliseconds(200));
            Assert.True(progress[index].Entries >= progress[index - 1].Entries);
        }

        Assert.Equal(Description, progress[^1].Description);
        Assert.False(events.TryRead(out _), "Something was published after the result.");
    }

    [Fact]
    public async Task Tells_a_subscriber_that_comes_late_the_outcome()
    {
        var (session, events) = Start(new FakeLauncher(new MemoryStream(RecordedScan())));
        await UntilEnd(events);

        var late = Channel.CreateUnbounded<object>();
        session.Tell(new ScanSessionActor.Subscribe(_system.ActorOf(Props.Create(() => new Collector(late.Writer)))));

        Assert.IsType<ScanEvent.Completed>(Assert.Single(await UntilEnd(late.Reader)));
    }

    [Fact]
    public async Task Cancels_a_running_scan_and_closes_the_channel_to_the_scanner()
    {
        var stream = new EndlessStream(RecordedScan(withOutcome: false));
        var (session, events) = Start(new FakeLauncher(stream));
        using (var timeout = new CancellationTokenSource(Patience))
        {
            Assert.IsType<ScanEvent.Progressed>(await events.ReadAsync(timeout.Token));
        }

        Assert.Equal(ScanSessionState.Receiving, await StateOf(session));
        session.Tell(ScanSessionActor.Cancel.Instance);

        Assert.IsType<ScanEvent.Cancelled>((await UntilEnd(events))[^1]);
        Assert.Equal(ScanSessionState.Cancelled, await StateOf(session));
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task Cancels_while_the_scanner_is_still_starting()
    {
        var launcher = new FakeLauncher(new TaskCompletionSource<ScannerConnection>().Task);
        var (session, events) = Start(launcher);
        Assert.Equal(ScanSessionState.Starting, await StateOf(session));

        session.Tell(ScanSessionActor.Cancel.Instance);

        Assert.IsType<ScanEvent.Cancelled>(Assert.Single(await UntilEnd(events)));
        Assert.True(launcher.Cancellation.IsCancellationRequested);
    }

    [Fact]
    public async Task Fails_without_a_result_when_the_scanner_stops_before_its_outcome()
    {
        var (session, events) = Start(new FakeLauncher(new MemoryStream(RecordedScan(withOutcome: false))));

        var received = await UntilEnd(events);

        var failed = Assert.IsType<ScanEvent.Failed>(received[^1]);
        Assert.Contains("without an outcome", failed.Reason);
        Assert.DoesNotContain(received, message => message is ScanEvent.Completed);
        Assert.Equal(ScanSessionState.Failed, await StateOf(session));
    }

    [Fact]
    public async Task Fails_with_the_reason_the_scanner_gives()
    {
        var stream = new MemoryStream();
        var writer = new ScanStreamWriter(stream);
        writer.WriteGreeting();
        writer.WriteOutcome(ScanStatus.Failed, TimeSpan.Zero, "Volume 'T:' does not exist or is not ready.");
        var (_, events) = Start(new FakeLauncher(new MemoryStream(stream.ToArray())));

        var failed = Assert.IsType<ScanEvent.Failed>((await UntilEnd(events))[^1]);

        Assert.Equal("Volume 'T:' does not exist or is not ready.", failed.Reason);
    }

    [Fact]
    public async Task Fails_when_the_scanner_cannot_be_started()
    {
        var launcher = new FakeLauncher(Task.FromException<ScannerConnection>(new IOException("The scanner program could not be started.")));
        var (session, events) = Start(launcher);

        var failed = Assert.IsType<ScanEvent.Failed>(Assert.Single(await UntilEnd(events)));

        Assert.Equal("The scanner program could not be started.", failed.Reason);
        Assert.Equal(ScanSessionState.Failed, await StateOf(session));
    }

    [Fact]
    public async Task Fails_when_the_bytes_do_not_come_from_a_scanner()
    {
        var (_, events) = Start(new FakeLauncher(new MemoryStream("Access is denied."u8.ToArray())));

        var failed = Assert.IsType<ScanEvent.Failed>((await UntilEnd(events))[^1]);

        Assert.Contains("does not come from a scanner", failed.Reason);
    }

    private sealed class Collector : ReceiveActor
    {
        public Collector(ChannelWriter<object> events) => ReceiveAny(message => events.TryWrite(message));
    }

    private sealed class FakeLauncher(Task<ScannerConnection> connection) : IScannerLauncher
    {
        public FakeLauncher(Stream scan)
            : this(Task.FromResult(new ScannerConnection(scan, isElevated: false)))
        {
        }

        public CancellationToken Cancellation { get; private set; }

        public Task<ScannerConnection> LaunchAsync(string volume, CancellationToken cancellationToken)
        {
            Cancellation = cancellationToken;
            return connection;
        }
    }

    /// <summary>Delivers a recorded scan in small pieces, optionally with a pause before each.</summary>
    private sealed class SlowStream(byte[] scan, int pieceLength, TimeSpan delay = default) : MemoryStream(scan)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            return Read(buffer.Span[..Math.Min(buffer.Length, pieceLength)]);
        }
    }

    /// <summary>Delivers a recorded scan and then stays open without sending more, like a scanner still at work.</summary>
    private sealed class EndlessStream(byte[] scan) : MemoryStream(scan)
    {
        private readonly TaskCompletionSource<int> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsDisposed { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = IsDisposed ? 0 : Read(buffer.Span);
            return read > 0 ? read : await _closed.Task;
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            _closed.TrySetException(new ObjectDisposedException(nameof(EndlessStream)));
            base.Dispose(disposing);
        }
    }
}
