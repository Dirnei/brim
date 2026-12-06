using Brim.Sessions;

namespace Brim.Usage;

/// <summary>The rectangle of one file or directory in a treemap.</summary>
/// <param name="Depth">Levels below the directory the treemap shows; that directory itself is 0.</param>
/// <param name="IsDivided">Whether the rectangles of the node's children follow; otherwise it is drawn as one block.</param>
internal readonly record struct TreemapRect(int Node, double X, double Y, double Width, double Height, int Depth, bool IsDivided)
{
    public double Area => Width * Height;
}

/// <summary>
/// Lays a directory out as a squarified treemap: every child gets a rectangle whose area is its share of
/// the parent's, with rectangles kept as close to squares as the order by size allows.
/// </summary>
internal static class TreemapLayout
{
    /// <summary>
    /// Computes the rectangles below <paramref name="root"/>, each parent before its children.
    /// Children that would be smaller than <paramref name="smallestSide"/> squared are left out;
    /// their space stays part of the parent's rectangle.
    /// </summary>
    public static List<TreemapRect> Compute(
        ScanTree tree,
        int root,
        double width,
        double height,
        double smallestSide = 1.0,
        CancellationToken cancellationToken = default)
    {
        var rects = new List<TreemapRect>();
        if (width <= 0 || height <= 0)
        {
            return rects;
        }

        Place(tree, root, 0, 0, width, height, 0, smallestSide * smallestSide, rects, cancellationToken);
        return rects;
    }

    private static void Place(
        ScanTree tree, int node, double x, double y, double width, double height, int depth, double smallestArea,
        List<TreemapRect> rects, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var index = rects.Count;
        rects.Add(new TreemapRect(node, x, y, width, height, depth, IsDivided: false));

        var children = tree.Children(node);
        long total = 0;
        foreach (var child in children)
        {
            total += tree.AllocatedBytes(child);
        }

        if (total <= 0 || width * height < 2 * smallestArea)
        {
            return;
        }

        // Children are ordered largest first, so once one is too small to draw, all that follow are too.
        var scale = width * height / total;
        var next = 0;
        var divided = false;

        while (next < children.Length && tree.AllocatedBytes(children[next]) * scale >= smallestArea)
        {
            // Fill a strip along the shorter side for as long as that keeps its rectangles closer to squares.
            var side = Math.Min(width, height);
            var rowStart = next;
            var rowArea = 0.0;
            var largest = tree.AllocatedBytes(children[next]) * scale;
            var worst = double.MaxValue;

            while (next < children.Length)
            {
                var area = tree.AllocatedBytes(children[next]) * scale;
                if (area < smallestArea)
                {
                    break;
                }

                var sum = rowArea + area;
                var candidate = Math.Max(side * side * largest / (sum * sum), sum * sum / (side * side * area));
                if (next > rowStart && candidate > worst)
                {
                    break;
                }

                worst = candidate;
                rowArea = sum;
                next++;
            }

            var thickness = rowArea / side;
            var offset = 0.0;
            for (var i = rowStart; i < next; i++)
            {
                var length = tree.AllocatedBytes(children[i]) * scale / thickness;
                if (width >= height)
                {
                    Place(tree, children[i], x, y + offset, thickness, length, depth + 1, smallestArea, rects, cancellationToken);
                }
                else
                {
                    Place(tree, children[i], x + offset, y, length, thickness, depth + 1, smallestArea, rects, cancellationToken);
                }

                offset += length;
            }

            if (width >= height)
            {
                x += thickness;
                width -= thickness;
            }
            else
            {
                y += thickness;
                height -= thickness;
            }

            divided = true;
        }

        if (divided)
        {
            rects[index] = rects[index] with { IsDivided = true };
        }
    }
}
