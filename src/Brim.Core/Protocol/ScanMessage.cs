namespace Brim.Core.Protocol;

/// <summary>One message read from a scanner's stream.</summary>
public abstract record ScanMessage
{
    private ScanMessage()
    {
    }

    public sealed record Described(ScanDescription Description) : ScanMessage;

    /// <summary>A batch of entries. The batch belongs to the receiver.</summary>
    public sealed record Entries(EntryBatch Batch) : ScanMessage;

    public sealed record Progressed(ScanProgress Progress) : ScanMessage;

    public sealed record Warned(ScanWarning Warning) : ScanMessage;

    public sealed record Ended(ScanOutcome Outcome) : ScanMessage;
}
