namespace Brim.Core.Tests;

public class ScanStrategySelectionTests
{
    [Theory]
    [InlineData("NTFS", true, ScanStrategy.FileTable)]
    [InlineData("NTFS", false, ScanStrategy.DirectoryWalk)]
    [InlineData("exFAT", true, ScanStrategy.DirectoryWalk)]
    [InlineData("exFAT", false, ScanStrategy.DirectoryWalk)]
    public void Reads_the_file_table_only_on_ntfs_with_administrator_rights(string fileSystem, bool hasRights, ScanStrategy expected)
    {
        Assert.Equal(expected, ScanStrategySelection.Select(fileSystem, hasRights));
    }

    [Fact]
    public void Declares_only_the_directory_walk_approximate()
    {
        Assert.False(ScanStrategy.FileTable.IsApproximate());
        Assert.True(ScanStrategy.DirectoryWalk.IsApproximate());
    }
}
