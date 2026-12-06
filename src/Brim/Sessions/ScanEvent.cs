using Brim.Core;
using Brim.Core.Protocol;

namespace Brim.Sessions;

/// <summary>What a scan session tells its subscribers.</summary>
internal abstract record ScanEvent
{
    private ScanEvent()
    {
    }

    /// <summary>Sent a few times per second while the scan runs.</summary>
    /// <param name="Fraction">Completed part between 0 and 1, or null when the scanner cannot know.</param>
    /// <param name="Description">What is being scanned and how, once the scanner has said so.</param>
    public sealed record Progressed(long Entries, double? Fraction, TimeSpan Elapsed, ScanDescription? Description) : ScanEvent;

    /// <summary>Sent once, when the scan is complete and its tree is ready.</summary>
    public sealed record Completed(ScanResult Result) : ScanEvent;

    public sealed record Cancelled : ScanEvent;

    public sealed record Failed(string Reason) : ScanEvent;
}

/// <summary>A finished scan.</summary>
/// <param name="ScanDuration">How long the scanner took, by its own account.</param>
/// <param name="ScannedAt">When the scan finished.</param>
/// <param name="IsSaved">Whether this is a result saved earlier and read back, not a scan just made.</param>
/// <param name="TotalDuration">From the scanner connecting until the tree was ready to show.</param>
internal sealed record ScanResult(
    ScanTree Tree,
    ScanDescription Description,
    TimeSpan ScanDuration,
    TimeSpan TotalDuration,
    IReadOnlyList<ScanWarning> Warnings,
    DateTimeOffset ScannedAt,
    bool IsSaved = false);

internal enum ScanSessionState
{
    Starting,
    Receiving,
    Completed,
    Cancelled,
    Failed,
}
