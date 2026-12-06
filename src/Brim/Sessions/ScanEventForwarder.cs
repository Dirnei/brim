using Akka.Actor;

namespace Brim.Sessions;

/// <summary>Subscribes to a scan on behalf of code that is not an actor, such as the UI.</summary>
internal sealed class ScanEventForwarder : ReceiveActor
{
    /// <param name="forward">Called on an actor thread for every event; it must hand over quickly and not block.</param>
    public ScanEventForwarder(Action<ScanEvent> forward)
    {
        Receive<ScanEvent>(forward);
    }
}
