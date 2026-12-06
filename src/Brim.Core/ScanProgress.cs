namespace Brim.Core;

/// <summary>How far a running scan has come.</summary>
/// <param name="Entries">Entries produced so far.</param>
/// <param name="WorkDone">Units of work finished, in the strategy's own unit.</param>
/// <param name="WorkTotal">Units of work in all, or zero when the strategy cannot know.</param>
public readonly record struct ScanProgress(long Entries, long WorkDone, long WorkTotal)
{
    /// <summary>Completed part between 0 and 1, or null when the total is unknown.</summary>
    public double? Fraction => WorkTotal > 0 ? Math.Min(1.0, (double)WorkDone / WorkTotal) : null;
}
