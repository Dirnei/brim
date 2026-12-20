using Avalonia.Media;
using Avalonia.Styling;
using Brim.Core;
using Brim.Sessions;
using Brim.Usage;

namespace Brim.Tests;

/// <summary>The palette is one for the whole process, so these tests do not run alongside others.</summary>
[CollectionDefinition(nameof(PaletteTests), DisableParallelization = true)]
public sealed class PaletteCollection;

[Collection(nameof(PaletteTests))]
public sealed class PaletteTests : IDisposable
{
    private static readonly Color DarkBand = Color.Parse("#151A1D");
    private static readonly Color LightInk = Color.Parse("#33383D");

    public void Dispose() => Palette.Use(ThemeVariant.Light);

    [Fact]
    public void Dark_variant_takes_the_websites_dark_colours()
    {
        Palette.Use(ThemeVariant.Dark);

        Assert.Equal(ThemeVariant.Dark, Palette.Variant);
        Assert.Equal(Color.Parse("#1D2327"), ColourOf(Palette.Film));
        Assert.Equal(Color.Parse("#F1F5F9"), ColourOf(Palette.Ink));
        Assert.Equal(DarkBand, ColourOf(Palette.Band));
        Assert.Equal(Color.Parse("#5EEAD4"), Palette.MintDeepColor);
    }

    [Fact]
    public void Light_variant_keeps_todays_colours()
    {
        Palette.Use(ThemeVariant.Dark);
        Palette.Use(ThemeVariant.Light);

        Assert.Equal(ThemeVariant.Light, Palette.Variant);
        Assert.Equal(Color.Parse("#E7E8EA"), ColourOf(Palette.Film));
        Assert.Equal(LightInk, ColourOf(Palette.Ink));
        Assert.Equal(LightInk, ColourOf(Palette.Band));
        Assert.Equal(Color.Parse("#0F766E"), Palette.MintDeepColor);
    }

    [Fact]
    public void Any_variant_other_than_dark_is_light()
    {
        Palette.Use(ThemeVariant.Default);

        Assert.Equal(ThemeVariant.Light, Palette.Variant);
    }

    [Fact]
    public void Treemap_labels_sit_on_the_band_of_the_chosen_palette()
    {
        Palette.Use(ThemeVariant.Dark);

        var plate = Palette.LabelPlate;

        Assert.Equal(DarkBand, ColourOf(plate));
    }

    [Fact]
    public void Treemap_lines_follow_the_chosen_palette()
    {
        Palette.Use(ThemeVariant.Dark);

        var tree = Tree();
        var image = TreemapImage.Render(tree, tree.Root, 200, 100);

        var pixels = image.Pixels.Select(pixel => unchecked((uint)pixel)).ToHashSet();
        Assert.Contains(DarkBand.ToUInt32(), pixels);
        Assert.DoesNotContain(LightInk.ToUInt32(), pixels);
    }

    private static Color ColourOf(IBrush brush) => ((ISolidColorBrush)brush).Color;

    private static ScanTree Tree()
    {
        var builder = new ScanTreeBuilder();
        builder.Add(5, 5, EntryFlags.Directory, 0, 0, ".");
        builder.Add(10, 5, EntryFlags.Directory, 0, 0, "Users");
        builder.Add(11, 10, EntryFlags.None, 400, 400, "video.mp4");
        builder.Add(12, 10, EntryFlags.None, 300, 300, "notes.txt");
        builder.Add(20, 5, EntryFlags.None, 300, 300, "pagefile.sys");
        return builder.Build();
    }
}
