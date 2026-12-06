using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Brim.Sessions;

namespace Brim.Usage;

/// <summary>
/// Shows a directory as a treemap. Layout and drawing happen on another thread into a bitmap; the control
/// only puts the finished picture on screen, so a large tree or a resize never blocks the window.
/// </summary>
internal sealed class TreemapControl : Control
{
    private static readonly Pen SelectionPen = new(Brushes.White, 2);
    private static readonly Pen SelectionEdge = new(Palette.Orange, 5);
    private static readonly Pen FocusPen = new(Palette.Mint, 2);
    private static readonly IBrush LabelPlate = new SolidColorBrush(Palette.InkColor, 0.82).ToImmutable();
    private static readonly Typeface LabelFace = new(Palette.Figures, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface LabelFigureFace = new(Palette.Figures);

    private ScanTree? _tree;
    private int _root = -1;
    private int _selected = -1;
    private TreemapImage? _image;
    private WriteableBitmap? _bitmap;
    private CancellationTokenSource? _rendering;
    private (int Root, long[] Bytes)? _kinds;

    public TreemapControl()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) => InvalidateVisual();
        DoubleTapped += (_, tapped) =>
        {
            if (NodeAt(tapped.GetPosition(this)) is var node and >= 0)
            {
                NodeActivated?.Invoke(node);
            }
        };
    }

    /// <summary>The user clicked a node.</summary>
    public event Action<int>? NodeClicked;

    /// <summary>The user double-clicked a node.</summary>
    public event Action<int>? NodeActivated;

    /// <summary>The space each kind of file occupies in the directory shown is known. Indexed by <see cref="FileKind"/>.</summary>
    public event Action<long[]>? KindsSummed;

    /// <summary>Shows a directory of a tree, or nothing when <paramref name="tree"/> is null.</summary>
    public void Show(ScanTree? tree, int root)
    {
        if (!ReferenceEquals(tree, _tree))
        {
            _kinds = null;
        }

        _tree = tree;
        _root = root;
        _selected = -1;
        Redraw();
    }

    /// <summary>Draws the directory again after its content changed.</summary>
    public void Refresh()
    {
        _kinds = null;
        Redraw();
    }

    public void Select(int node)
    {
        _selected = node;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (_bitmap is null || _image is null || _tree is null)
        {
            context.FillRectangle(Palette.Sheet, bounds);
            return;
        }

        // While a new picture is on its way, the old one is stretched to the new size.
        context.DrawImage(_bitmap, bounds);
        var scaleX = bounds.Width / _image.Width;
        var scaleY = bounds.Height / _image.Height;

        foreach (var parcel in _image.Parcels)
        {
            DrawLabel(context, _tree, parcel, scaleX, scaleY);
        }

        if (_selected >= 0 && _image.RectOf(_tree, _selected) is { } rect)
        {
            var outline = new Rect(rect.X * scaleX, rect.Y * scaleY, rect.Width * scaleX, rect.Height * scaleY).Deflate(2);
            context.DrawRectangle(null, SelectionEdge, outline);
            context.DrawRectangle(null, SelectionPen, outline);
        }

        // Shows that the arrow keys now move across the map.
        if (IsFocused)
        {
            context.DrawRectangle(null, FocusPen, bounds.Deflate(1));
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_image is null || _tree is null || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                MoveSelection(-1, 0);
                break;
            case Key.Right:
                MoveSelection(1, 0);
                break;
            case Key.Up:
                MoveSelection(0, -1);
                break;
            case Key.Down:
                MoveSelection(0, 1);
                break;
            case Key.Enter when _selected >= 0:
                NodeActivated?.Invoke(_selected);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>Selects the tile next to the selected one in a direction; with nothing selected, the largest entry.</summary>
    private void MoveSelection(int directionX, int directionY)
    {
        var image = _image!;
        if (_selected < 0 || image.RectOf(_tree!, _selected) is not { } current)
        {
            if (image.Parcels.Count > 0)
            {
                var first = image.Parcels[0];
                NodeClicked?.Invoke(image.NodeAt((int)(first.X + first.Width / 2), (int)(first.Y + first.Height / 2)));
            }

            return;
        }

        // Leave the selected rectangle through the middle of its side and take the first other tile met.
        var x = current.X + current.Width / 2 + directionX * (current.Width / 2 + 1);
        var y = current.Y + current.Height / 2 + directionY * (current.Height / 2 + 1);
        while (x >= 0 && y >= 0 && x < image.Width && y < image.Height)
        {
            var node = image.NodeAt((int)x, (int)y);
            if (node >= 0 && node != image.Root && node != _selected)
            {
                NodeClicked?.Invoke(node);
                return;
            }

            x += directionX * 3;
            y += directionY * 3;
        }
    }

    /// <summary>Writes name and size on an entry directly inside the directory shown, where there is room.</summary>
    private static void DrawLabel(DrawingContext context, ScanTree tree, TreemapRect parcel, double scaleX, double scaleY)
    {
        var area = new Rect(parcel.X * scaleX, parcel.Y * scaleY, parcel.Width * scaleX, parcel.Height * scaleY);
        if (area.Width < 70 || area.Height < 26)
        {
            return;
        }

        var name = new FormattedText(
            new string(tree.Name(parcel.Node)), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFace, 13, Palette.OnInk)
        {
            MaxTextWidth = Math.Max(1, area.Width - 22),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        var size = new FormattedText(
            ByteSize.Format(tree.AllocatedBytes(parcel.Node)), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFigureFace, 12, Palette.OnInkQuiet);

        var showSize = area.Height >= 44 && size.Width + 22 <= area.Width;
        var plate = new Rect(
            area.X + 5,
            area.Y + 4,
            Math.Max(name.Width, showSize ? size.Width : 0) + 12,
            name.Height + (showSize ? size.Height : 0) + 6);
        context.DrawRectangle(LabelPlate, null, plate, 2, 2);
        context.DrawText(name, new Point(plate.X + 6, plate.Y + 3));
        if (showSize)
        {
            context.DrawText(size, new Point(plate.X + 6, plate.Y + 3 + name.Height));
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Redraw();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (NodeAt(e.GetPosition(this)) is var node and >= 0)
        {
            NodeClicked?.Invoke(node);
        }
    }

    private int NodeAt(Point position)
    {
        if (_image is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return -1;
        }

        return _image.NodeAt(
            (int)(position.X * _image.Width / Bounds.Width),
            (int)(position.Y * _image.Height / Bounds.Height));
    }

    private void Redraw()
    {
        _rendering?.Cancel();
        _rendering = null;

        var tree = _tree;
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var width = (int)(Bounds.Width * scaling);
        var height = (int)(Bounds.Height * scaling);
        if (tree is null || width < 1 || height < 1)
        {
            if (tree is null)
            {
                _image = null;
                _bitmap = null;
                InvalidateVisual();
            }

            return;
        }

        var root = _root;
        var needsKinds = _kinds?.Root != root;
        var rendering = new CancellationTokenSource();
        _rendering = rendering;

        Task.Run(() =>
        {
            try
            {
                var image = TreemapImage.Render(tree, root, width, height, rendering.Token);
                Dispatcher.UIThread.Post(() =>
                {
                    // Only the latest request counts; an older picture arriving late is dropped.
                    if (_rendering == rendering)
                    {
                        Present(image, scaling);
                    }
                });

                // The picture is on screen first; adding up millions of files for the legend follows.
                if (needsKinds)
                {
                    var bytes = FileKinds.Sum(tree, root, rendering.Token);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(_tree, tree) && _root == root)
                        {
                            _kinds = (root, bytes);
                            KindsSummed?.Invoke(bytes);
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void Present(TreemapImage image, double scaling)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(image.Width, image.Height),
            new Vector(96 * scaling, 96 * scaling),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

        using (var frame = bitmap.Lock())
        {
            for (var y = 0; y < image.Height; y++)
            {
                Marshal.Copy(image.Pixels, y * image.Width, frame.Address + y * frame.RowBytes, image.Width);
            }
        }

        _image = image;
        _bitmap = bitmap;
        InvalidateVisual();
    }
}
