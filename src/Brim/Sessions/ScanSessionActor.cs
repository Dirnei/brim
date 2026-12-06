using System.Diagnostics;
using Akka.Actor;
using Akka.Event;
using Akka.Streams;
using Akka.Streams.Dsl;
using Brim.Core;
using Brim.Core.Protocol;
using Brim.Scanners;

namespace Brim.Sessions;

/// <summary>
/// One scan from start to end. Starts the scanner, takes in its messages one at a time, owns the tree
/// while it grows, and tells subscribers about progress and the outcome.
/// </summary>
internal sealed class ScanSessionActor : ReceiveActor
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(200);

    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly string _volume;
    private readonly IScannerLauncher _launcher;
    private readonly HashSet<IActorRef> _subscribers = [];
    private readonly CancellationTokenSource _launch = new();
    private readonly Stopwatch _elapsed = new();
    private readonly List<ScanWarning> _warnings = [];

    private ScanTreeBuilder _builder = new();
    private ScannerConnection? _connection;
    private ScanDescription? _description;
    private ScanOutcome? _outcome;
    private double? _fraction;
    private TimeSpan? _lastProgress;
    private ScanSessionState _state = ScanSessionState.Starting;
    private ScanEvent? _final;

    public ScanSessionActor(string volume, IScannerLauncher launcher, IActorRef? subscriber = null)
    {
        _volume = volume;
        _launcher = launcher;
        if (subscriber is not null)
        {
            _subscribers.Add(subscriber);
        }

        Starting();
    }

    /// <summary>Adds a subscriber. One that comes after the end is told the outcome at once.</summary>
    public sealed record Subscribe(IActorRef Subscriber);

    public sealed record Cancel
    {
        public static readonly Cancel Instance = new();
    }

    public sealed record GetState
    {
        public static readonly GetState Instance = new();
    }

    private sealed record Connected(ScannerConnection Connection);

    private sealed record LaunchFailed(Exception Cause);

    private sealed record StreamStarted;

    private sealed record StreamAck;

    private sealed record StreamCompleted;

    private sealed record StreamFailed(Exception Cause);

    private sealed record TreeBuilt(ScanTree Tree);

    private sealed record TreeFailed(Exception Cause);

    protected override void PreStart()
    {
        _launcher.LaunchAsync(_volume, _launch.Token).PipeTo(
            Self,
            success: connection => new Connected(connection),
            failure: cause => new LaunchFailed(cause));
    }

    protected override void PostStop()
    {
        // Stopped without an outcome, for example after an error in this actor: subscribers must not wait forever.
        if (_final is null)
        {
            Publish(new ScanEvent.Failed("The scan stopped unexpectedly."));
        }

        _launch.Cancel();
        _launch.Dispose();
        _connection?.Dispose();
    }

    private void Starting()
    {
        Common();

        Receive<Connected>(connected =>
        {
            _connection = connected.Connection;

            // Time counts from here: before, the system may have been waiting for the user to grant rights.
            _elapsed.Start();
            _state = ScanSessionState.Receiving;
            Become(Receiving);

            // The sink hands over one message and waits for the acknowledgement before the next, so the
            // scanner is slowed down through the pipe when the tree cannot keep up.
            ScanIngest.From(connected.Connection.Output).RunWith(
                Sink.ActorRefWithAck<ScanMessage>(
                    Self,
                    new StreamStarted(),
                    new StreamAck(),
                    new StreamCompleted(),
                    cause => new StreamFailed(cause)),
                Context.Materializer());
        });

        Receive<LaunchFailed>(failed => Fail(Describe(failed.Cause)));

        Receive<Cancel>(_ => EndCancelled());
    }

    private void Receiving()
    {
        Common();

        Receive<StreamStarted>(_ => Sender.Tell(new StreamAck()));

        Receive<ScanMessage.Entries>(entries =>
        {
            _builder.Add(entries.Batch);
            Sender.Tell(new StreamAck());
            PublishProgress();
        });

        Receive<ScanMessage.Progressed>(progressed =>
        {
            _fraction = progressed.Progress.Fraction;
            Sender.Tell(new StreamAck());
            PublishProgress();
        });

        Receive<ScanMessage.Described>(described =>
        {
            _description = described.Description;
            Sender.Tell(new StreamAck());
            PublishProgress();
        });

        Receive<ScanMessage.Warned>(warned =>
        {
            _warnings.Add(warned.Warning);
            Sender.Tell(new StreamAck());
        });

        Receive<ScanMessage.Ended>(ended =>
        {
            _outcome = ended.Outcome;
            Sender.Tell(new StreamAck());
        });

        Receive<StreamCompleted>(_ =>
        {
            _connection?.Dispose();
            switch (_outcome)
            {
                case { Status: ScanStatus.Completed } when _description is not null:
                    // Building takes a moment for millions of entries; the actor stays free to be cancelled.
                    var builder = _builder;
                    Task.Run(builder.Build).PipeTo(
                        Self,
                        success: tree => new TreeBuilt(tree),
                        failure: cause => new TreeFailed(cause));
                    break;
                case { Status: ScanStatus.Cancelled }:
                    EndCancelled();
                    break;
                case { Status: ScanStatus.Failed } failed:
                    Fail(failed.Message);
                    break;
                default:
                    Fail("The scanner ended its scan without describing it.");
                    break;
            }
        });

        Receive<StreamFailed>(failed => Fail(Describe(failed.Cause)));

        Receive<TreeBuilt>(built =>
        {
            if (built.Tree.OrphanCount > 0)
            {
                _warnings.Add(new ScanWarning(
                    ScanTree.OrphanageName,
                    $"{built.Tree.OrphanCount} entries name a directory the scan did not report"));
            }

            if (built.Tree.UnreachableCount > 0)
            {
                _warnings.Add(new ScanWarning(
                    _volume,
                    $"{built.Tree.UnreachableCount} entries are left out because their directories do not lead to the root"));
            }

            var result = new ScanResult(built.Tree, _description!, _outcome!.Duration, _elapsed.Elapsed, _warnings, DateTimeOffset.Now);
            _log.Info(
                "Scan of {0} completed by {1}{2}: {3} entries, scanner {4:F2} s, until the tree was ready {5:F2} s",
                _volume,
                result.Description.Strategy,
                _connection?.IsElevated == true ? " with administrator rights" : "",
                built.Tree.NodeCount,
                result.ScanDuration.TotalSeconds,
                result.TotalDuration.TotalSeconds);
            End(ScanSessionState.Completed, new ScanEvent.Completed(result));
        });

        Receive<TreeFailed>(failed => Fail(Describe(failed.Cause)));

        Receive<Cancel>(_ => EndCancelled());
    }

    /// <summary>After the end: answers questions, ignores whatever still arrives from the scan.</summary>
    private void Ended()
    {
        Common();

        Receive<Connected>(connected => connected.Connection.Dispose());
        ReceiveAny(_ => { });
    }

    private void Common()
    {
        Receive<Subscribe>(subscribe =>
        {
            _subscribers.Add(subscribe.Subscriber);
            if (_final is not null)
            {
                subscribe.Subscriber.Tell(_final);
            }
        });

        Receive<GetState>(_ => Sender.Tell(_state));
    }

    private void PublishProgress()
    {
        var now = _elapsed.Elapsed;
        if (_lastProgress is { } last && now - last < ProgressInterval)
        {
            return;
        }

        _lastProgress = now;
        Publish(new ScanEvent.Progressed(_builder.Count, _fraction, now, _description));
    }

    private void EndCancelled() => End(ScanSessionState.Cancelled, new ScanEvent.Cancelled());

    private void Fail(string reason)
    {
        _log.Warning("Scan of {0} failed: {1}", _volume, reason);
        End(ScanSessionState.Failed, new ScanEvent.Failed(reason));
    }

    private void End(ScanSessionState state, ScanEvent final)
    {
        _launch.Cancel();
        _connection?.Dispose();

        // A scan that did not complete leaves nothing behind that could be mistaken for a result.
        _builder = new ScanTreeBuilder();
        _state = state;
        _final = final;
        Become(Ended);
        Publish(final);
    }

    private void Publish(ScanEvent message)
    {
        foreach (var subscriber in _subscribers)
        {
            subscriber.Tell(message);
        }
    }

    private static string Describe(Exception cause)
    {
        var inner = cause is AggregateException { InnerExceptions.Count: 1 } aggregate ? aggregate.InnerExceptions[0] : cause;
        return inner.Message;
    }
}
