using Akka.Actor;
using Akka.DependencyInjection;
using Brim.Scanners;

namespace Brim.Sessions;

/// <summary>Parent of the scans in progress, one child per scan.</summary>
internal sealed class ScanSessionsActor : ReceiveActor
{
    public ScanSessionsActor(ScannerExecutable scanner)
    {
        Receive<StartScan>(start =>
        {
            var session = Context.ActorOf(
                DependencyResolver.For(Context.System).Props<ScanSessionActor>(start.Volume, start.Subscriber));
            Sender.Tell(new ScanStarted(session));
        });

        Receive<GetStatus>(_ => Sender.Tell(new Status(scanner.Path, Context.GetChildren().Count())));
    }

    /// <summary>A scan that fails in its actor is over; starting the scanner a second time would not repair it.</summary>
    protected override SupervisorStrategy SupervisorStrategy() => new OneForOneStrategy(_ => Directive.Stop);

    /// <summary>Starts a scan of a volume. Answered with <see cref="ScanStarted"/>.</summary>
    /// <param name="Subscriber">Receives the <see cref="ScanEvent"/>s of the scan.</param>
    public sealed record StartScan(string Volume, IActorRef Subscriber);

    /// <param name="Session">The scan; accepts <see cref="ScanSessionActor.Cancel"/>.</param>
    public sealed record ScanStarted(IActorRef Session);

    public sealed record GetStatus
    {
        public static readonly GetStatus Instance = new();
    }

    /// <param name="ScannerPath">The scanner program sessions are started with.</param>
    /// <param name="Sessions">Scans started and not yet removed.</param>
    public sealed record Status(string ScannerPath, int Sessions);
}
