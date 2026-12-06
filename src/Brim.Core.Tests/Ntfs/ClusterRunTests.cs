using Brim.Core.Ntfs;

namespace Brim.Core.Tests.Ntfs;

public class ClusterRunTests
{
    [Fact]
    public void Decodes_runs_with_offsets_relative_to_the_previous_run()
    {
        // 0x30 clusters at 0x1000, then 0x10 clusters 0x100 further on, then 0x08 clusters 0x200 back.
        byte[] encoded = [0x21, 0x30, 0x00, 0x10, 0x21, 0x10, 0x00, 0x01, 0x21, 0x08, 0x00, 0xFE, 0x00];
        var runs = new List<ClusterRun>();

        Assert.True(ClusterRun.TryDecode(encoded, runs));

        Assert.Equal([new ClusterRun(0x1000, 0x30), new ClusterRun(0x1100, 0x10), new ClusterRun(0x0F00, 0x08)], runs);
    }

    [Fact]
    public void Skips_a_run_without_location()
    {
        // A hole of 0x20 clusters between two real runs does not move the position.
        byte[] encoded = [0x11, 0x04, 0x50, 0x01, 0x20, 0x11, 0x04, 0x10, 0x00];
        var runs = new List<ClusterRun>();

        Assert.True(ClusterRun.TryDecode(encoded, runs));

        Assert.Equal([new ClusterRun(0x50, 4), new ClusterRun(0x60, 4)], runs);
    }

    [Fact]
    public void Rejects_a_run_list_cut_off_in_the_middle_of_a_run()
    {
        byte[] encoded = [0x21, 0x30, 0x00];

        Assert.False(ClusterRun.TryDecode(encoded, []));
    }
}
