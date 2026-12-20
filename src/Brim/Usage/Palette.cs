using Avalonia.Media;
using Avalonia.Styling;

namespace Brim.Usage;

/// <summary>
/// The colours and typefaces of the app, in one place. There is a light and a dark set; <see cref="Use"/> picks
/// one at startup, before any window is built, and it stays for the session. Until then the light set applies.
/// </summary>
internal static class Palette
{
    static Palette() => Use(ThemeVariant.Light);

    public static ThemeVariant Variant { get; private set; } = ThemeVariant.Light;

    public static Color MintColor { get; } = Color.Parse("#2DD4BF");

    public static Color OrangeColor { get; } = Color.Parse("#F97316");

    public static Color MintDeepColor { get; private set; }

    public static Color BandColor { get; private set; }

    /// <summary>The window's ground.</summary>
    public static IBrush Film { get; private set; } = null!;

    /// <summary>Panels that hold content.</summary>
    public static IBrush Sheet { get; private set; } = null!;

    /// <summary>Text.</summary>
    public static IBrush Ink { get; private set; } = null!;

    /// <summary>Secondary text.</summary>
    public static IBrush Graphite { get; private set; } = null!;

    /// <summary>Hairlines between areas.</summary>
    public static IBrush Rule { get; private set; } = null!;

    /// <summary>Bars and marks, and anything mint that sits on the band.</summary>
    public static IBrush Mint { get; } = Brush(MintColor);

    /// <summary>Mint that reads as text on the ground: links and quiet actions. Also the accent.</summary>
    public static IBrush MintDeep { get; private set; } = null!;

    /// <summary>The one thing to look at: the main action, and what is selected in the map.</summary>
    public static IBrush Orange { get; } = Brush(OrangeColor);

    /// <summary>A dark ground in both themes: the header band, and the plates of labels in the map.</summary>
    public static IBrush Band { get; private set; } = null!;

    /// <summary>The plate under labels in the map: the band, slightly see-through.</summary>
    public static IBrush LabelPlate { get; private set; } = null!;

    /// <summary>Text on the band.</summary>
    public static IBrush OnBand { get; } = Brush("#F6F6F7");

    /// <summary>Quiet text on the band.</summary>
    public static IBrush OnBandQuiet { get; } = Brush("#A4A9AE");

    /// <summary>Text on orange.</summary>
    public static IBrush OnOrange { get; } = Brush("#33383D");

    /// <summary>Text on the accent (<see cref="MintDeep"/>) as a ground.</summary>
    public static IBrush OnAccent { get; private set; } = null!;

    /// <summary>A ground for failures, under <see cref="OnBand"/> text.</summary>
    public static IBrush Failure { get; } = Brush("#A8321F");

    public static IBrush OrangeHover { get; } = Brush("#FB923C");

    /// <summary>A button on the band, under the pointer.</summary>
    public static IBrush BandHover { get; private set; } = null!;

    /// <summary>A disabled button on the band.</summary>
    public static IBrush BandDisabled { get; private set; } = null!;

    /// <summary>A quiet action on the ground, under the pointer.</summary>
    public static IBrush AccentHover { get; private set; } = null!;

    /// <summary>The map's ground for what is too small to draw as a tile of its own. 0xAARRGGBB.</summary>
    public static uint TreemapGround { get; private set; }

    /// <summary>Lines between tiles in the map and around its top-level directories. 0xAARRGGBB.</summary>
    public static uint TreemapLine { get; private set; }

    /// <summary>Figures and headings: narrow, even digits, like the lettering on a drive label.</summary>
    public static readonly FontFamily Figures = new("Bahnschrift, Segoe UI Variable Text, Segoe UI, Inter, sans-serif");

    public static readonly FontFamily Text = new("Segoe UI Variable Text, Segoe UI, Inter, sans-serif");

    /// <summary>Picks the set of colours for <paramref name="variant"/>: dark for dark, light for anything else.</summary>
    public static void Use(ThemeVariant variant)
    {
        var dark = variant == ThemeVariant.Dark;
        Variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

        // The dark values are the website's (site/src/styles/global.css), so the app and the site look alike.
        MintDeepColor = Color.Parse(dark ? "#5EEAD4" : "#0F766E");
        BandColor = Color.Parse(dark ? "#151A1D" : "#33383D");
        Film = Brush(dark ? "#1D2327" : "#E7E8EA");
        Sheet = Brush(dark ? "#262E33" : "#F6F6F7");
        Ink = Brush(dark ? "#F1F5F9" : "#33383D");
        Graphite = Brush(dark ? "#A7B2BA" : "#4F555B");
        Rule = Brush(dark ? "#364047" : "#CCCFD2");
        MintDeep = Brush(MintDeepColor);
        Band = Brush(BandColor);
        LabelPlate = new SolidColorBrush(BandColor, 0.82).ToImmutable();
        OnAccent = Brush(dark ? "#1D2327" : "#F6F6F7");
        BandHover = Brush(dark ? "#2A3237" : "#454A50");
        BandDisabled = Brush(dark ? "#2F383E" : "#4A4F55");
        AccentHover = Brush(dark ? "#1F4A46" : "#C5F2EA");
        TreemapGround = dark ? 0xFF4A555Cu : 0xFF94989Cu;
        TreemapLine = BandColor.ToUInt32();
    }

    private static IBrush Brush(string colour) => Brush(Color.Parse(colour));

    private static IBrush Brush(Color colour) => new SolidColorBrush(colour).ToImmutable();
}
