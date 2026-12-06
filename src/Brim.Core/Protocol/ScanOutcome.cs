namespace Brim.Core.Protocol;

public enum ScanStatus : byte
{
    Completed = 1,
    Cancelled = 2,
    Failed = 3,
}

/// <summary>How a scan ended. The last message of every stream.</summary>
/// <param name="Entries">Entries the scanner sent.</param>
/// <param name="Message">Why the scan failed; empty otherwise.</param>
public sealed record ScanOutcome(ScanStatus Status, long Entries, TimeSpan Duration, string Message);
