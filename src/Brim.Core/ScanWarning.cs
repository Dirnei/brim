namespace Brim.Core;

/// <summary>Something the scan had to skip.</summary>
/// <param name="Subject">What was skipped: a path, or a description of where it is stored.</param>
/// <param name="Reason">Why it was skipped.</param>
public readonly record struct ScanWarning(string Subject, string Reason);
