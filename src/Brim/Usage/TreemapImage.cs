using Brim.Sessions;

namespace Brim.Usage;

/// <summary>A treemap drawn into pixels, together with which node each pixel belongs to.</summary>
internal sealed class TreemapImage
{
    /// <summary>Ground for what is too small to draw as a tile of its own.</summary>
    private const uint Ground = 0xFF94989C;

    /// <summary>Lines between tiles and around the top-level directories.</summary>
    private const uint Ink = 0xFF33383D;

    private readonly Dictionary<int, TreemapRect> _rects;

    private TreemapImage(int width, int height, int[] pixels, int[] nodes, Dictionary<int, TreemapRect> rects, List<TreemapRect> parcels, int root)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
        Nodes = nodes;
        _rects = rects;
        Parcels = parcels;
        Root = root;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The directory the image shows.</summary>
    public int Root { get; }

    /// <summary>Pixels row by row, each as 0xAARRGGBB.</summary>
    public int[] Pixels { get; }

    /// <summary>The rectangles of the entries directly inside <see cref="Root"/>, largest first.</summary>
    public List<TreemapRect> Parcels { get; }

    private int[] Nodes { get; }

    /// <summary>The innermost node drawn at a pixel, or -1 outside the image.</summary>
    public int NodeAt(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height ? Nodes[y * Width + x] : -1;

    /// <summary>The rectangle of a node, or of its nearest directory that was drawn. Null when it lies outside the image's root.</summary>
    public TreemapRect? RectOf(ScanTree tree, int node)
    {
        for (var current = node; current >= 0; current = tree.Parent(current))
        {
            if (_rects.TryGetValue(current, out var rect))
            {
                return rect;
            }
        }

        return null;
    }

    /// <summary>Lays out and draws the treemap of <paramref name="root"/>. Safe to call off the UI thread.</summary>
    public static TreemapImage Render(ScanTree tree, int root, int width, int height, CancellationToken cancellationToken = default)
    {
        var rects = TreemapLayout.Compute(tree, root, width, height, 1.0, cancellationToken);
        var pixels = new int[width * height];
        var nodes = new int[width * height];
        Array.Fill(pixels, unchecked((int)Ground));
        Array.Fill(nodes, root);
        var byNode = new Dictionary<int, TreemapRect>(rects.Count);
        var parcels = new List<TreemapRect>();
        var ink = unchecked((int)Ink);

        foreach (var rect in rects)
        {
            byNode[rect.Node] = rect;
            if (rect.Depth == 1)
            {
                parcels.Add(rect);
            }

            if (rect.IsDivided || !Clip(rect, width, height, out var left, out var top, out var right, out var bottom))
            {
                continue;
            }

            // A tile, with a hairline on its right and lower side so that neighbours stay apart.
            var colour = unchecked((int)ColourOf(tree, rect.Node));
            var hasLine = right - left >= 3 && bottom - top >= 3;
            for (var y = top; y < bottom; y++)
            {
                var row = y * width;
                pixels.AsSpan(row + left, right - left).Fill(hasLine && y == bottom - 1 ? ink : colour);
                nodes.AsSpan(row + left, right - left).Fill(rect.Node);
                if (hasLine)
                {
                    pixels[row + right - 1] = ink;
                }
            }
        }

        // The entries directly inside the root get a heavier boundary, like parcels on a survey map.
        foreach (var parcel in parcels)
        {
            if (!Clip(parcel, width, height, out var left, out var top, out var right, out var bottom) || right - left < 6 || bottom - top < 6)
            {
                continue;
            }

            for (var y = top; y < bottom; y++)
            {
                var row = y * width;
                if (y < top + 1 || y >= bottom - 2)
                {
                    pixels.AsSpan(row + left, right - left).Fill(ink);
                }
                else
                {
                    pixels[row + left] = ink;
                    pixels[row + right - 1] = ink;
                    pixels[row + right - 2] = ink;
                }
            }
        }

        return new TreemapImage(width, height, pixels, nodes, byNode, parcels, root);
    }

    private static bool Clip(TreemapRect rect, int width, int height, out int left, out int top, out int right, out int bottom)
    {
        left = Math.Clamp((int)Math.Round(rect.X), 0, width);
        top = Math.Clamp((int)Math.Round(rect.Y), 0, height);
        right = Math.Clamp((int)Math.Round(rect.X + rect.Width), 0, width);
        bottom = Math.Clamp((int)Math.Round(rect.Y + rect.Height), 0, height);
        return right > left && bottom > top;
    }

    /// <summary>The colour of a file's kind. A directory drawn as one tile takes the colour of its largest file.</summary>
    private static uint ColourOf(ScanTree tree, int node)
    {
        for (var depth = 0; depth < 8 && tree.IsDirectory(node); depth++)
        {
            var children = tree.Children(node);
            if (children.IsEmpty)
            {
                return Ground;
            }

            node = children[0];
        }

        return tree.IsDirectory(node) ? Ground : FileKinds.ColourOf(FileKinds.Of(tree.Name(node)));
    }
}
