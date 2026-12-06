namespace Brim.Core.Protocol;

/// <summary>What a scan is about to deliver, sent before the first entry.</summary>
/// <param name="Volume">The volume as the scanner names it, for example <c>C:</c>.</param>
/// <param name="IsApproximate">Whether sizes are approximate and shared data may be counted more than once.</param>
public sealed record ScanDescription(string Volume, long CapacityBytes, long UsedBytes, ScanStrategy Strategy, bool IsApproximate);
