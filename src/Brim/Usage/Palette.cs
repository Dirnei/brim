using Avalonia.Media;

namespace Brim.Usage;

/// <summary>The colours and typefaces of the app, in one place.</summary>
internal static class Palette
{
    public static readonly Color FilmColor = Color.Parse("#E7E8EA");
    public static readonly Color InkColor = Color.Parse("#33383D");
    public static readonly Color MintColor = Color.Parse("#2DD4BF");
    public static readonly Color MintDeepColor = Color.Parse("#0F766E");
    public static readonly Color OrangeColor = Color.Parse("#F97316");

    /// <summary>The window's ground.</summary>
    public static readonly IBrush Film = new SolidColorBrush(FilmColor).ToImmutable();

    /// <summary>Panels that hold content.</summary>
    public static readonly IBrush Sheet = new SolidColorBrush(Color.Parse("#F6F6F7")).ToImmutable();

    /// <summary>Text, and the header band.</summary>
    public static readonly IBrush Ink = new SolidColorBrush(InkColor).ToImmutable();

    /// <summary>Secondary text.</summary>
    public static readonly IBrush Graphite = new SolidColorBrush(Color.Parse("#4F555B")).ToImmutable();

    /// <summary>Hairlines between areas.</summary>
    public static readonly IBrush Rule = new SolidColorBrush(Color.Parse("#CCCFD2")).ToImmutable();

    /// <summary>Bars and marks, and anything mint that sits on the header band.</summary>
    public static readonly IBrush Mint = new SolidColorBrush(MintColor).ToImmutable();

    /// <summary>Mint dark enough to read as text on a light ground: links and quiet actions.</summary>
    public static readonly IBrush MintDeep = new SolidColorBrush(MintDeepColor).ToImmutable();

    /// <summary>The one thing to look at: the main action, and what is selected in the map.</summary>
    public static readonly IBrush Orange = new SolidColorBrush(OrangeColor).ToImmutable();

        public static readonly IBrush OnInk = new SolidColorBrush(Color.Parse("#F6F6F7")).ToImmutable();

    public static readonly IBrush OnInkQuiet = new SolidColorBrush(Color.Parse("#A4A9AE")).ToImmutable();

    public static readonly IBrush Failure = new SolidColorBrush(Color.Parse("#A8321F")).ToImmutable();

    /// <summary>Figures and headings: narrow, even digits, like the lettering on a drive label.</summary>
    public static readonly FontFamily Figures = new("Bahnschrift, Segoe UI Variable Text, Segoe UI, Inter, sans-serif");

    public static readonly FontFamily Text = new("Segoe UI Variable Text, Segoe UI, Inter, sans-serif");
}
