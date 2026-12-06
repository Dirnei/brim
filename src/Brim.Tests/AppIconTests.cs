namespace Brim.Tests;

public class AppIconTests
{
    [Fact]
    public void Icon_is_embedded_as_an_ico_file_with_several_sizes()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream(AppIcon.ResourceName);

        Assert.NotNull(stream);
        var header = new byte[6];
        stream.ReadExactly(header);
        Assert.Equal(new byte[] { 0, 0, 1, 0 }, header[..4]);
        Assert.True(BitConverter.ToUInt16(header, 4) > 1);
    }
}
