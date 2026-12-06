namespace Brim.Core.Protocol;

/// <summary>The bytes received are not a stream a scanner of a supported version would send.</summary>
public sealed class ScanProtocolException(string message) : Exception(message);
