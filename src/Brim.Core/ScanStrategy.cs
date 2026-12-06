namespace Brim.Core;

/// <summary>How a volume is scanned.</summary>
public enum ScanStrategy : byte
{
    /// <summary>Reads the filesystem's own file table. Exact sizes; needs NTFS and administrator rights.</summary>
    FileTable = 1,

    /// <summary>Lists every directory. Works everywhere, but slower and with approximate sizes.</summary>
    DirectoryWalk = 2,
}

public static class ScanStrategySelection
{
    /// <summary>Picks the fastest strategy that the filesystem and the rights of the process allow.</summary>
    /// <param name="fileSystem">Name of the volume's filesystem, for example <c>NTFS</c>.</param>
    public static ScanStrategy Select(string fileSystem, bool hasAdministratorRights) =>
        hasAdministratorRights && string.Equals(fileSystem, "NTFS", StringComparison.OrdinalIgnoreCase)
            ? ScanStrategy.FileTable
            : ScanStrategy.DirectoryWalk;

    /// <summary>Picks the strategy for a volume given by its root directory, for example <c>C:\</c>.</summary>
    public static ScanStrategy SelectFor(string root) =>
        Select(new DriveInfo(root).DriveFormat, Environment.IsPrivilegedProcess);

    /// <summary>
    /// Whether the sizes of a scan are approximate: the strategy cannot tell the space a file occupies from
    /// the size it states, and counts data shared by several names once per name.
    /// </summary>
    public static bool IsApproximate(this ScanStrategy strategy) => strategy != ScanStrategy.FileTable;
}
