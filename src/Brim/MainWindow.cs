using Akka.Actor;
using Akka.DependencyInjection;
using Akka.Hosting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Brim.Core;
using Brim.Scanners;
using Brim.Sessions;
using Brim.Usage;
using Microsoft.Extensions.Logging;

namespace Brim;

/// <summary>The one window of the app: pick a volume, watch the scan, explore the result.</summary>
internal sealed class MainWindow : Window
{
    private readonly Task _hostStarted;
    private readonly ScannerExecutable _scanner;
    private readonly ActorSystem _system;
    private readonly IRequiredActor<ScanSessionsActor> _sessions;
    private readonly ScanCache _cache;
    private readonly StartupOptions _options;
    private readonly ILogger _logger;

    private readonly TextBlock _problem = new()
    {
        IsVisible = false,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Palette.OnInk,
        Background = Palette.Failure,
        Padding = new Thickness(16, 10),
    };

    private readonly ComboBox _volumes = new()
    {
        MinWidth = 440,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        FontFamily = Palette.Figures,
        CornerRadius = new CornerRadius(3),
    };

    private readonly Button _scan = ActionButton("Scan", Palette.Orange, Palette.Ink, "#FB923C");
    private readonly Button _cancel = ActionButton("Cancel scan", Brushes.Transparent, Palette.OnInk, "#454A50");
    private readonly ProgressBar _progress = new()
    {
        Minimum = 0,
        Maximum = 1,
        Height = 3,
        MinHeight = 3,
        CornerRadius = new CornerRadius(0),
        Foreground = Palette.Mint,
        Background = Palette.Ink,
    };

    private readonly TextBlock _status = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Palette.OnInkQuiet,
        FontFamily = Palette.Figures,
        FontSize = 13,
    };

    private readonly StackPanel _path = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _selection = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Palette.Ink,
        FontSize = 12.5,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private readonly ListBox _list = new()
    {
        SelectionMode = SelectionMode.Single,
        Background = Palette.Sheet,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(0),
    };

    private readonly TreemapControl _treemap = new();
    private readonly WrapPanel _legend = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel _summary = new() { Orientation = Orientation.Horizontal, Spacing = 22 };
    private readonly Button _skipped = ActionButton("", Brushes.Transparent, Palette.MintDeep, "#C5F2EA");

    /// <summary>Stands where the map will be: says what to do, and counts along during a scan.</summary>
    private readonly TextBlock _stageFigure = new()
    {
        FontFamily = Palette.Figures,
        FontSize = 56,
        FontWeight = FontWeight.SemiBold,
        Foreground = Palette.Ink,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    private readonly TextBlock _stageCaption = new()
    {
        FontSize = 15,
        Foreground = Palette.Graphite,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 420,
    };

    private readonly StackPanel _stage = new() { VerticalAlignment = VerticalAlignment.Center, Spacing = 6 };

    private UsageViewModel? _usage;

    /// <summary>Whether choosing a volume in the list shows its saved scan. Off until the app has started.</summary>
    private bool _followVolumeChoice;

    /// <summary>Counts requests to show a saved scan, so that only the latest one is shown.</summary>
    private int _savedScanRequest;
    private IActorRef? _session;
    private IActorRef? _forwarder;
    private bool _syncingSelection;

    /// <summary>Saving the last result; deleting waits for it, because it changes the tree being written.</summary>
    private Task _saving = Task.CompletedTask;

    public MainWindow(
        Task hostStarted,
        ScannerExecutable scanner,
        ActorSystem system,
        IRequiredActor<ScanSessionsActor> sessions,
        ScanCache cache,
        StartupOptions options,
        ILogger<MainWindow> logger)
    {
        _hostStarted = hostStarted;
        _scanner = scanner;
        _system = system;
        _sessions = sessions;
        _cache = cache;
        _options = options;
        _logger = logger;

        Title = "Brim";
        Icon = AppIcon.Load();
        Width = 1280;
        Height = 800;
        MinWidth = 820;
        MinHeight = 480;
        Background = Palette.Film;
        FontFamily = Palette.Text;
        Content = BuildLayout();
        ShowStage("", "");
        ToolTip.SetTip(_list, KeyHelp);

        _treemap.KindsSummed += ShowLegend;
        _scan.HotKey = new KeyGesture(Key.F5);
        ToolTip.SetTip(_scan, "Scan the chosen volume (F5)");
        ToolTip.SetTip(_cancel, "Stop the scan (Esc)");
        _list.AddHandler(KeyDownEvent, OnListKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        KeyDown += OnWindowKeyDown;
        _list.ContextMenu = BuildEntryMenu();
        _treemap.ContextMenu = BuildEntryMenu();

        _scan.Click += async (_, _) =>
        {
            if (_volumes.SelectedItem is VolumeItem volume)
            {
                await StartScanAsync(volume.Name);
            }
        };
        _cancel.Click += (_, _) => _session?.Tell(ScanSessionActor.Cancel.Instance);
        _skipped.Click += (_, _) => ShowWarnings();

        // Every line of the volume list has the same columns, so the lines must be as wide as the list.
        _volumes.ItemTemplate = new FuncDataTemplate<VolumeItem>((volume, _) => volume is null ? null : BuildVolume(volume));
        _volumes.Styles.Add(new Style(item => item.OfType<ComboBoxItem>())
        {
            Setters = { new Setter(ComboBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) },
        });
        _volumes.SelectionChanged += async (_, _) =>
        {
            // Choosing another volume shows what is known of it. A running scan is left alone.
            if (_followVolumeChoice && _session is null && _volumes.SelectedItem is VolumeItem volume)
            {
                await ShowSavedScanAsync(volume.Name);
            }
        };

        _list.ItemTemplate = new FuncDataTemplate<UsageRow>((row, _) => row is null ? null : BuildRow(row));
        _list.SelectionChanged += (_, _) =>
        {
            if (!_syncingSelection && _list.SelectedItem is UsageRow row)
            {
                _usage?.Select(row.Node);
            }
        };
        _list.DoubleTapped += (_, _) =>
        {
            if (_list.SelectedItem is UsageRow row)
            {
                _usage?.ZoomInto(row.Node);
            }
        };

        _treemap.NodeClicked += node =>
        {
            if (_usage is { } usage)
            {
                usage.Select(node);
                RevealInList(node);
                _treemap.Focus();
            }
        };
        _treemap.NodeActivated += node => _usage?.ZoomInto(node);

        Opened += async (_, _) => await StartAsync();
    }

    private Control BuildLayout()
    {
        // Header band: what to scan on the left, what is happening on the right.
        var wordmark = new TextBlock
        {
            Text = "Brim",
            FontFamily = Palette.Figures,
            FontSize = 22,
            FontWeight = FontWeight.Bold,
            Foreground = Palette.OnInk,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
        };
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { BuildMark(26), wordmark, _volumes, _scan, _cancel },
        };
        var header = new DockPanel { Background = Palette.Ink, LastChildFill = true };
        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(16, 10) };
        _status.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(_status, 1);
        headerRow.Children.Add(controls);
        headerRow.Children.Add(_status);
        DockPanel.SetDock(_progress, Dock.Bottom);
        header.Children.Add(_progress);
        header.Children.Add(headerRow);
        _progress.Opacity = 0;
        _cancel.IsVisible = false;
        _skipped.IsVisible = false;

        // Left: the path to the directory on the map, then the list.
        var pathBar = new ScrollViewer
        {
            Content = _path,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(10, 8),
        };
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,84,78"), Margin = new Thickness(14, 0, 18, 6) };
        columns.Children.Add(ColumnTitle("Name", 0, TextAlignment.Left));
        columns.Children.Add(ColumnTitle("On disk", 1, TextAlignment.Right));
        columns.Children.Add(ColumnTitle("Share", 2, TextAlignment.Right));
        var listPanel = new DockPanel { Background = Palette.Sheet };
        DockPanel.SetDock(pathBar, Dock.Top);
        DockPanel.SetDock(columns, Dock.Top);
        var underColumns = new Border { Height = 1, Background = Palette.Rule };
        DockPanel.SetDock(underColumns, Dock.Top);
        listPanel.Children.Add(pathBar);
        listPanel.Children.Add(columns);
        listPanel.Children.Add(underColumns);
        listPanel.Children.Add(_list);

        // Right: the map, with its legend underneath.
        _stage.Children.Add(_stageFigure);
        _stage.Children.Add(_stageCaption);
        var mapPanel = new DockPanel { Margin = new Thickness(14, 14, 14, 10) };
        DockPanel.SetDock(_legend, Dock.Bottom);
        mapPanel.Children.Add(_legend);
        mapPanel.Children.Add(new Panel { Children = { _treemap, _stage } });

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("5*,1,8*") };
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Palette.Rule, Width = 1 };
        Grid.SetColumn(listPanel, 0);
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(mapPanel, 2);
        body.Children.Add(listPanel);
        body.Children.Add(splitter);
        body.Children.Add(mapPanel);

        // Bottom line: what is selected on the left, the totals of the scan on the right.
        var totals = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { _summary, _skipped } };
        var footerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(16, 7) };
        Grid.SetColumn(totals, 1);
        footerRow.Children.Add(_selection);
        footerRow.Children.Add(totals);
        var footer = new Border
        {
            Background = Palette.Sheet,
            BorderBrush = Palette.Rule,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = footerRow,
        };

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_problem, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(_problem);
        root.Children.Add(footer);
        root.Children.Add(body);

        // Tighter lines than the theme's touch-sized defaults.
        Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ListBoxItem.PaddingProperty, new Thickness(14, 3, 18, 3)),
                new Setter(ListBoxItem.MinHeightProperty, 26.0),
            },
        });
        return root;
    }

    private const string KeyHelp =
        "Arrow keys move through the list or the map. Enter shows a directory on the map, Backspace goes up. F6 switches between list and map, F5 scans. Right-click or the menu key offers File Explorer and deleting.";

    /// <summary>Keys that work wherever the focus is.</summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape when _session is not null:
                _session.Tell(ScanSessionActor.Cancel.Instance);
                break;
            case Key.Back when _usage is not null:
            case Key.Up when _usage is not null && e.KeyModifiers == KeyModifiers.Alt:
                _usage.ZoomOut();
                break;
            case Key.F6 when _usage is not null:
                if (_treemap.IsFocused)
                {
                    FocusList();
                }
                else
                {
                    _treemap.Focus();
                }

                break;
            case Key.E when e.KeyModifiers == KeyModifiers.Control:
                ShowSelectedInFileManager();
                break;
            case Key.Delete when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
                _ = DeleteSelectedAsync(permanently: e.KeyModifiers == KeyModifiers.Shift);
                break;
            case Key.L when e.KeyModifiers == KeyModifiers.Control:
                _volumes.Focus();
                _volumes.IsDropDownOpen = true;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>Left and right open, close and step through directories, as in a file tree. Up and down are the list's own.</summary>
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_usage is not { } usage || e.KeyModifiers != KeyModifiers.None || _list.SelectedIndex < 0)
        {
            return;
        }

        var index = _list.SelectedIndex;
        var row = usage.Rows[index];
        var canOpen = usage.Tree.IsDirectory(row.Node) && !usage.Tree.Children(row.Node).IsEmpty;

        switch (e.Key)
        {
            case Key.Right when canOpen && !row.IsExpanded:
                usage.Toggle(index);
                SelectRow(index);
                break;
            case Key.Right when canOpen:
                SelectRow(index + 1);
                break;
            case Key.Left when row.IsExpanded:
                usage.Toggle(index);
                SelectRow(index);
                break;
            case Key.Left:
                // On a closed directory or a file: up to the directory holding it.
                var parent = index - 1;
                while (parent >= 0 && usage.Rows[parent].Depth >= row.Depth)
                {
                    parent--;
                }

                if (parent >= 0)
                {
                    SelectRow(parent);
                }

                break;
            case Key.Enter:
                usage.ZoomInto(row.Node);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void SelectRow(int index)
    {
        _list.SelectedIndex = index;
        _list.ScrollIntoView(index);
        FocusList();
    }

    /// <summary>Puts the keyboard on the selected line of the list, so that the arrow keys go on from there.</summary>
    private void FocusList()
    {
        if (_list.SelectedIndex < 0 && _list.ItemCount > 0)
        {
            _list.SelectedIndex = 0;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (_list.SelectedIndex >= 0 && _list.ContainerFromIndex(_list.SelectedIndex) is { } line)
                {
                    line.Focus(NavigationMethod.Directional);
                }
                else
                {
                    _list.Focus();
                }
            },
            DispatcherPriority.Loaded);
    }

    private static TextBlock ColumnTitle(string text, int column, TextAlignment alignment)
    {
        var title = new TextBlock { Text = text, FontSize = 11.5, Foreground = Palette.Graphite, TextAlignment = alignment };
        Grid.SetColumn(title, column);
        return title;
    }

    /// <summary>A button in the app's own colours, in every state.</summary>
    /// <summary>
    /// The logo's mark, drawn as shapes so it stays sharp at any size: a vessel filled with the tiles of a
    /// treemap, one of them over the brim. The same drawing as docs/logo/brim-mark.svg, in its colours for a
    /// dark ground.
    /// </summary>
    private static Control BuildMark(double size)
    {
        var mark = new Canvas { Width = 128, Height = 128 };
        Tile(30, 22, 36, 40, "#0D9488");
        Tile(70, 8, 28, 38, "#F97316");
        Tile(70, 50, 28, 12, "#5EEAD4");
        Tile(30, 66, 20, 20, "#14B8A6");
        Tile(54, 66, 26, 20, "#2DD4BF");
        Tile(84, 66, 14, 20, "#0F766E");
        mark.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 20,24 V 80 A 16,16 0 0 0 36,96 H 92 A 16,16 0 0 0 108,80 V 24"),
            Stroke = Palette.OnInk,
            StrokeThickness = 10,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        });

        return new Viewbox
        {
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            Child = mark,
        };

        void Tile(double left, double top, double width, double height, string colour)
        {
            var tile = new Avalonia.Controls.Shapes.Rectangle
            {
                Width = width,
                Height = height,
                RadiusX = 3,
                RadiusY = 3,
                Fill = new SolidColorBrush(Color.Parse(colour)).ToImmutable(),
            };
            Canvas.SetLeft(tile, left);
            Canvas.SetTop(tile, top);
            mark.Children.Add(tile);
        }
    }

    private static Button ActionButton(string text, IBrush background, IBrush foreground, string hover)
    {
        var over = new SolidColorBrush(Color.Parse(hover)).ToImmutable();
        var button = new Button
        {
            Content = text,
            Background = background,
            Foreground = foreground,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(14, 6),
            FontFamily = Palette.Figures,
            FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        button.Resources["ButtonBackgroundPointerOver"] = over;
        button.Resources["ButtonBackgroundPressed"] = over;
        button.Resources["ButtonForegroundPointerOver"] = foreground;
        button.Resources["ButtonForegroundPressed"] = foreground;
        button.Resources["ButtonBackgroundDisabled"] = new SolidColorBrush(Color.Parse("#4A4F55")).ToImmutable();
        button.Resources["ButtonForegroundDisabled"] = Palette.OnInkQuiet;
        return button;
    }

    private void ShowStage(string figure, string caption)
    {
        _stageFigure.Text = figure;
        _stageFigure.IsVisible = figure.Length > 0;
        _stageCaption.Text = caption;
        _stage.IsVisible = true;
    }

    /// <summary>Waits for the actor system and checks the scanner program before the user can start anything.</summary>
    private async Task StartAsync()
    {
        try
        {
            ListVolumes();
            await _hostStarted;
            var check = await _scanner.CheckAsync();
            if (check.Problem is { } problem)
            {
                _logger.LogError("{Problem}", problem);
                ShowProblem(problem);
            }
            else
            {
                _logger.LogInformation("Scanner ready: {Check}", check);
                _scan.IsEnabled = _volumes.SelectedItem is not null;
                if (_options.ScanVolume is { } volume)
                {
                    await StartScanAsync(volume);
                    return;
                }

                await ShowSavedScanAsync(null);
                _followVolumeChoice = true;
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "The app could not start completely.");
            ShowProblem("The app could not start completely: " + exception.Message);
        }

        if (_options.ExitWhenReady)
        {
            Close();
        }
    }

    /// <summary>What a volume without a label of its own is called, as the system's file manager does.</summary>
    private static string NameWithoutLabel(DriveType type) => type switch
    {
        DriveType.Fixed => "Local Disk",
        DriveType.Removable => "Removable Disk",
        DriveType.Network => "Network Drive",
        DriveType.CDRom => "CD Drive",
        DriveType.Ram => "RAM Disk",
        _ => "",
    };

    private void ListVolumes()
    {
        var items = new List<VolumeItem>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                {
                    continue;
                }

                items.Add(new VolumeItem(
                    drive.Name.TrimEnd('\\', '/'),
                    string.IsNullOrWhiteSpace(drive.VolumeLabel) ? NameWithoutLabel(drive.DriveType) : drive.VolumeLabel,
                    drive.TotalSize,
                    drive.TotalFreeSpace,
                    drive.DriveFormat));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A drive that cannot be asked for its size is not offered.
            }
        }

        _volumes.ItemsSource = items;
        _volumes.SelectedIndex = items.Count > 0 ? 0 : -1;
    }

    private async Task StartScanAsync(string volume)
    {
        ShowUsage(null);
        _problem.IsVisible = false;
        _scan.IsEnabled = false;
        _cancel.IsVisible = true;
        _progress.Opacity = 1;
        _progress.IsIndeterminate = true;
        _status.Text = "";
        ShowStage("", $"Starting the scanner for {volume}. Windows may ask for administrator rights; without them the scan is slower.");

        // Events arrive on actor threads; the window is only ever touched on the UI thread.
        IActorRef? forwarder = null;
        forwarder = _system.ActorOf(DependencyResolver.For(_system).Props<ScanEventForwarder>(
            (Action<ScanEvent>)(scanEvent => Dispatcher.UIThread.Post(() =>
            {
                // A scan that was replaced by a newer one has nothing to say any more.
                if (ReferenceEquals(_forwarder, forwarder))
                {
                    OnScanEvent(volume, scanEvent);
                }
            }))));
        _forwarder = forwarder;

        try
        {
            var started = await _sessions.ActorRef.Ask<ScanSessionsActor.ScanStarted>(
                new ScanSessionsActor.StartScan(volume, forwarder), TimeSpan.FromSeconds(10));
            _session = started.Session;
        }
        catch (Exception exception)
        {
            OnScanEvent(volume, new ScanEvent.Failed(exception.Message));
        }
    }

    private void OnScanEvent(string volume, ScanEvent scanEvent)
    {
        switch (scanEvent)
        {
            case ScanEvent.Progressed progressed:
                _progress.IsIndeterminate = progressed.Fraction is null;
                _progress.Value = progressed.Fraction ?? 0;
                var share = progressed.Fraction is { } fraction ? $"    {fraction:P0}" : "";
                _status.Text = $"Scanning {volume}    {progressed.Elapsed.TotalSeconds:F1} s{share}";
                ShowStage(progressed.Entries.ToString("N0"), "files and directories found so far");
                return;

            case ScanEvent.Completed completed:
                _status.Text = "";
                ShowUsage(new UsageViewModel(completed.Result));
                if (!_options.ExitWhenReady)
                {
                    var result = completed.Result;
                    _saving = Task.Run(() => SaveScan(result));
                }

                break;

            case ScanEvent.Cancelled:
                _status.Text = "";
                ShowStage("", $"The scan of {volume} was cancelled. Nothing of it is kept.");
                break;

            case ScanEvent.Failed failed:
                _status.Text = "";
                ShowStage("", "Pick a volume and scan it again.");
                ShowProblem($"The scan of {volume} failed: {failed.Reason}");
                break;
        }

        // The scan is over, whichever way.
        if (_forwarder is not null)
        {
            _system.Stop(_forwarder);
        }

        if (_session is not null)
        {
            _system.Stop(_session);
        }

        _forwarder = null;
        _session = null;
        _cancel.IsVisible = false;
        _progress.Opacity = 0;
        _progress.IsIndeterminate = false;
        _scan.IsEnabled = true;

        if (_options.ExitWhenReady)
        {
            Close();
        }
    }

    private const string StartHelp = "Pick a volume and scan it. The map of where its space went appears here.";

    /// <summary>
    /// Shows the saved scan of a volume, if there is one. Without a volume, shows the scan made last,
    /// whichever volume it was of, so the app does not start empty.
    /// </summary>
    private async Task ShowSavedScanAsync(string? volume)
    {
        var request = ++_savedScanRequest;
        ShowUsage(null);
        ShowStage("", "Reading the result of the last scan\u2026");
        var saved = await Task.Run(() => volume is null ? _cache.LoadLatest() : _cache.Load(volume));

        // A scan the user started meanwhile wins, and so does a volume chosen after this one.
        if (_session is not null || _usage is not null || request != _savedScanRequest)
        {
            return;
        }

        if (saved is null)
        {
            var help = volume is null ? StartHelp : $"No scan of {volume} is saved yet. Press Scan or F5 to scan it.";
            ShowStage("", help + Environment.NewLine + Environment.NewLine + KeyHelp);
            _status.Text = "";
            return;
        }

        if (volume is null)
        {
            ChooseVolume(saved.Description.Volume);
        }

        ShowUsage(new UsageViewModel(saved));
        _status.Text = "";
    }

    /// <summary>Makes the volume list show a volume, without that counting as the user's choice.</summary>
    private void ChooseVolume(string volume)
    {
        if (_volumes.ItemsSource is not IEnumerable<VolumeItem> items)
        {
            return;
        }

        var name = volume.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        if (items.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)) is { } match)
        {
            var follow = _followVolumeChoice;
            _followVolumeChoice = false;
            _volumes.SelectedItem = match;
            _followVolumeChoice = follow;
        }
    }

    private void SaveScan(ScanResult result)
    {
        try
        {
            _cache.Save(result);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "The scan could not be saved for the next start.");
        }
    }

    /// <summary>The menu for the selected entry, the same on the list and on the map.</summary>
    private ContextMenu BuildEntryMenu()
    {
        var show = new MenuItem { Header = "Show in File Explorer", InputGesture = new KeyGesture(Key.E, KeyModifiers.Control) };
        var recycle = new MenuItem { Header = "Move to Recycle Bin\u2026", InputGesture = new KeyGesture(Key.Delete) };
        var delete = new MenuItem { Header = "Delete permanently\u2026", InputGesture = new KeyGesture(Key.Delete, KeyModifiers.Shift) };
        show.Click += (_, _) => ShowSelectedInFileManager();
        recycle.Click += async (_, _) => await DeleteSelectedAsync(permanently: false);
        delete.Click += async (_, _) => await DeleteSelectedAsync(permanently: true);

        var menu = new ContextMenu();
        menu.Items.Add(show);
        menu.Items.Add(new Separator());
        menu.Items.Add(recycle);
        menu.Items.Add(delete);
        menu.Opening += (_, opening) =>
        {
            if (_usage is not { Selected: >= 0 } usage)
            {
                opening.Cancel = true;
                return;
            }

            var canDelete = usage.CanDelete(usage.Selected);
            show.IsEnabled = CanShowInFileManager(usage, usage.Selected);
            recycle.IsEnabled = canDelete && FileActions.CanMoveToRecycleBin;
            delete.IsEnabled = canDelete;
        };
        return menu;
    }

    /// <summary>Whether the entry is something on the volume, not a node the app made up to hold or sum up others.</summary>
    private static bool CanShowInFileManager(UsageViewModel usage, int node) =>
        node != usage.Tree.Orphanage && !usage.Tree.IsSummary(node);

    private void ShowSelectedInFileManager()
    {
        if (_usage is { Selected: >= 0 } usage && CanShowInFileManager(usage, usage.Selected)
            && FileActions.ShowInFileManager(usage.PathOf(usage.Selected)) is { } problem)
        {
            ShowProblem($"File Explorer could not be opened for {usage.PathOf(usage.Selected)}: {problem}");
        }
    }

    /// <summary>Deletes the selected entry from the volume after asking, then takes it out of the result.</summary>
    private async Task DeleteSelectedAsync(bool permanently)
    {
        if (_usage is not { Selected: >= 0 } usage || !usage.CanDelete(usage.Selected))
        {
            return;
        }

        if (!permanently && !FileActions.CanMoveToRecycleBin)
        {
            return;
        }

        var node = usage.Selected;
        var path = usage.PathOf(node);
        var tree = usage.Tree;
        var isDirectory = tree.IsDirectory(node);
        var what = isDirectory ? "directory and everything in it" : "file";
        var size = ByteSize.Format(tree.AllocatedBytes(node));
        var age = usage.Result.IsSaved
            ? $" This picture is from {usage.Result.ScannedAt:g}; the {(isDirectory ? "directory" : "file")} may have changed since."
            : "";

        var confirmed = permanently
            ? await ConfirmDialog.AskAsync(
                this,
                "Delete permanently",
                $"Delete this {what} for good?",
                path,
                $"{size} on disk. This cannot be undone: it does not go to the Recycle Bin.{age}",
                "Delete permanently",
                isDangerous: true)
            : await ConfirmDialog.AskAsync(
                this,
                "Move to Recycle Bin",
                $"Move this {what} to the Recycle Bin?",
                path,
                $"{size} on disk. The space is only freed when the Recycle Bin is emptied.{age}",
                "Move to Recycle Bin",
                isDangerous: false);
        if (!confirmed || !ReferenceEquals(_usage, usage))
        {
            return;
        }

        await _saving;
        var problem = await Task.Run(() =>
            permanently || !OperatingSystem.IsWindows() ? FileActions.DeletePermanently(path) : FileActions.MoveToRecycleBin(path));
        if (!ReferenceEquals(_usage, usage))
        {
            return;
        }

        if (problem is not null)
        {
            ShowProblem($"{path} was not deleted completely: {problem} Scan again to see what is left.");
            return;
        }

        _problem.IsVisible = false;
        usage.Remove(node);
    }

    private void ShowUsage(UsageViewModel? usage)
    {
        _usage = usage;
        _list.ItemsSource = usage?.Rows;
        _treemap.Show(usage?.Tree, usage?.ZoomRoot ?? -1);
        _selection.Text = "";
        _summary.Children.Clear();
        _legend.Children.Clear();
        _path.Children.Clear();
        _skipped.IsVisible = usage is { Result.Warnings.Count: > 0 };

        if (usage is null)
        {
            return;
        }

        _stage.IsVisible = false;
        ShowSummary(usage);
        _skipped.Content = $"Show {usage.Result.Warnings.Count:N0} skipped";
        ShowPath(usage);

        usage.ZoomChanged += () =>
        {
            _legend.Children.Clear();
            _treemap.Show(usage.Tree, usage.ZoomRoot);
            _treemap.Select(usage.Selected);
            ShowPath(usage);
        };
        usage.TreeChanged += () =>
        {
            _treemap.Refresh();
            ShowSummary(usage);
            ShowPath(usage);
            RevealInList(usage.Selected);
        };
        usage.SelectionChanged += () =>
        {
            _treemap.Select(usage.Selected);
            _selection.Text = usage.DescribeSelection();
        };

        // The keyboard starts on the first line, ready for the arrow keys.
        _list.SelectedIndex = 0;
        FocusList();
    }

    /// <summary>The totals of the scan as figures with a caption each.</summary>
    private void ShowSummary(UsageViewModel usage)
    {
        _summary.Children.Clear();
        var tree = usage.Tree;
        var description = usage.Result.Description;
        var onDisk = ByteSize.Format(tree.AllocatedBytes(tree.Root));
        Figure(description.IsApproximate ? "about " + onDisk : onDisk, $"on disk of {ByteSize.Format(description.UsedBytes)} in use");
        Figure(tree.FileCount.ToString("N0"), "files");
        Figure(tree.DirectoryCount.ToString("N0"), "directories");
        Figure(
            usage.Result.IsSaved ? usage.Result.ScannedAt.ToString("g") : usage.Result.TotalDuration.TotalSeconds.ToString("F1") + " s",
            description.Strategy == ScanStrategy.FileTable ? "read from the file table" : "by walking the directories, sizes approximate");
        if (usage.Result.IsSaved)
        {
            // A mark that is hard to miss: this is not a scan just made; what that means is a pointer's rest away.
            var cached = new Border
            {
                Background = Palette.Orange,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "cached", FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink },
            };
            ToolTip.SetTip(cached, tree.IsThinned
                ? $"Saved scan from {usage.Result.ScannedAt:g}. Files under {ByteSize.Format(_cache.SmallestKeptBytes)} are summed up per directory. Press F5 to scan again."
                : $"Saved scan from {usage.Result.ScannedAt:g}. Press F5 to scan again.");
            _summary.Children.Add(cached);
        }

        ToolTip.SetTip(_summary, usage.Summarize());

        void Figure(string value, string caption)
        {
            _summary.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new TextBlock { Text = value, FontFamily = Palette.Figures, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = caption, FontSize = 12, Foreground = Palette.Graphite, VerticalAlignment = VerticalAlignment.Center },
                },
            });
        }
    }

    /// <summary>Says what the colours of the map mean, and how much each kind occupies in the directory shown.</summary>
    private void ShowLegend(long[] kindBytes)
    {
        _legend.Children.Clear();
        foreach (var kind in Enum.GetValues<FileKind>().OrderByDescending(kind => kindBytes[(int)kind]))
        {
            if (kindBytes[(int)kind] == 0)
            {
                continue;
            }

            _legend.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(0, 0, 18, 4),
                Children =
                {
                    new Border
                    {
                        Width = 11,
                        Height = 11,
                        CornerRadius = new CornerRadius(2),
                        Background = new SolidColorBrush(Color.FromUInt32(FileKinds.ColourOf(kind))),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock { Text = FileKinds.NameOf(kind), FontSize = 12.5, Foreground = Palette.Ink, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = ByteSize.Format(kindBytes[(int)kind]), FontFamily = Palette.Figures, FontSize = 12.5, Foreground = Palette.Graphite, VerticalAlignment = VerticalAlignment.Center },
                },
            });
        }
    }

    /// <summary>Shows the directories down to the one on the map; each but the last leads back up.</summary>
    private void ShowPath(UsageViewModel usage)
    {
        _path.Children.Clear();
        var path = usage.ZoomPath;
        for (var index = 0; index < path.Count; index++)
        {
            var target = index;
            var isCurrent = index == path.Count - 1;
            var step = new TextBlock
            {
                Text = usage.NameOf(path[index]),
                FontFamily = Palette.Figures,
                FontSize = 14,
                FontWeight = isCurrent ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = isCurrent ? Palette.Ink : Palette.MintDeep,
                Padding = new Thickness(4, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (!isCurrent)
            {
                step.Cursor = new Cursor(StandardCursorType.Hand);
                step.PointerPressed += (_, _) => usage.ZoomOutTo(target);
                ToolTip.SetTip(step, "Show this directory on the map");
            }

            _path.Children.Add(step);
            if (!isCurrent)
            {
                _path.Children.Add(new TextBlock { Text = "/", Foreground = Palette.Graphite, VerticalAlignment = VerticalAlignment.Center });
            }
        }
    }

    /// <summary>Opens the list down to a node chosen in the treemap and selects its line.</summary>
    private void RevealInList(int node)
    {
        if (_usage is not { } usage)
        {
            return;
        }

        var rowIndex = usage.Reveal(node);
        if (rowIndex < 0)
        {
            return;
        }

        _syncingSelection = true;
        _list.SelectedIndex = rowIndex;
        _list.ScrollIntoView(rowIndex);
        _syncingSelection = false;
    }

    private Control BuildRow(UsageRow row)
    {
        var usage = _usage!;
        var tree = usage.Tree;
        var flags = tree.Flags(row.Node);
        var isDirectory = tree.IsDirectory(row.Node);
        var canOpen = isDirectory && !tree.Children(row.Node).IsEmpty;

        // The whole square is the target, not just the small triangle drawn in it.
        var toggle = new Border
        {
            Width = 26,
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = canOpen ? new Cursor(StandardCursorType.Hand) : null,
            Child = new TextBlock
            {
                Text = canOpen ? (row.IsExpanded ? "▾" : "▸") : "",
                FontSize = 17,
                Foreground = Palette.Ink,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        if (canOpen)
        {
            toggle.PointerPressed += (_, pressed) =>
            {
                var index = usage.Rows.IndexOf(row);
                if (index >= 0)
                {
                    usage.Toggle(index);
                }

                pressed.Handled = true;
            };
        }

        var marker = (flags & EntryFlags.Link) != 0 ? "  link"
            : (flags & EntryFlags.ReparsePoint) != 0 ? "  link elsewhere"
            : "";
        var name = new TextBlock
        {
            Text = usage.NameOf(row.Node),
            FontSize = 13,
            FontWeight = isDirectory ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = Palette.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(row.Depth * 14, 0, 8, 0),
            Children = { toggle, name },
        };
        if (marker.Length > 0)
        {
            label.Children.Add(new TextBlock { Text = marker, FontSize = 11.5, Foreground = Palette.Graphite, VerticalAlignment = VerticalAlignment.Center });
        }

        var size = new TextBlock
        {
            Text = ByteSize.Format(tree.AllocatedBytes(row.Node)),
            FontFamily = Palette.Figures,
            FontSize = 13,
            Foreground = Palette.Ink,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // The share of the directory above, as a bar: lengths compare at a glance where percentages have to be read.
        var share = usage.ShareOfParent(row.Node);
        const double barWidth = 64;
        var bar = new Border
        {
            Width = barWidth,
            Height = 7,
            CornerRadius = new CornerRadius(1),
            Background = Palette.Rule,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Border
            {
                Width = Math.Max(share > 0 ? 1 : 0, barWidth * share),
                CornerRadius = new CornerRadius(1),
                Background = Palette.Mint,
                HorizontalAlignment = HorizontalAlignment.Left,
            },
        };
        ToolTip.SetTip(bar, $"{share:P1} of the directory above");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,84,78") };
        Grid.SetColumn(size, 1);
        Grid.SetColumn(bar, 2);
        grid.Children.Add(label);
        grid.Children.Add(size);
        grid.Children.Add(bar);
        return grid;
    }

    private void ShowWarnings()
    {
        if (_usage is not { } usage)
        {
            return;
        }

        var window = new Window
        {
            Title = $"Skipped during the scan of {usage.Result.Description.Volume}",
            Icon = AppIcon.Load(),
            Width = 900,
            Height = 500,
            Content = new ListBox
            {
                ItemsSource = usage.Result.Warnings.Select(warning => $"{warning.Subject}:  {warning.Reason}").ToList(),
            },
        };
        window.Show(this);
    }

    private void ShowProblem(string problem)
    {
        _problem.Text = problem;
        _problem.IsVisible = true;
    }

    /// <summary>
    /// One line of the volume list: name and label on the left, then how full the volume is as a bar and
    /// in figures, and the filesystem at the right edge. The columns have fixed widths, so they line up
    /// from line to line.
    /// </summary>
    private static Control BuildVolume(VolumeItem volume)
    {
        const double barWidth = 56;
        var used = volume.TotalBytes > 0 ? Math.Clamp(1 - (double)volume.FreeBytes / volume.TotalBytes, 0, 1) : 0;

        var name = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = volume.Name, FontFamily = Palette.Figures, FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = volume.Label, FontSize = 12.5, Foreground = Palette.Ink, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
            },
        };

        // Nearly full is what this app is for: such a volume stands out.
        var bar = new Border
        {
            Width = barWidth,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = Palette.Rule,
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new Border
            {
                Width = Math.Max(used > 0 ? 2 : 0, Math.Round(barWidth * used)),
                CornerRadius = new CornerRadius(3),
                Background = used >= 0.9 ? Palette.Orange : Palette.Mint,
                HorizontalAlignment = HorizontalAlignment.Left,
            },
        };
        var free = new TextBlock
        {
            Text = $"{ByteSize.Format(volume.FreeBytes)} free of {ByteSize.Format(volume.TotalBytes)}",
            FontFamily = Palette.Figures,
            FontSize = 12,
            Foreground = Palette.Ink,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var format = new TextBlock
        {
            Text = volume.Format,
            FontFamily = Palette.Figures,
            FontSize = 11.5,
            Foreground = Palette.Ink,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,64,150,54") };
        Grid.SetColumn(bar, 1);
        Grid.SetColumn(free, 2);
        Grid.SetColumn(format, 3);
        line.Children.Add(name);
        line.Children.Add(bar);
        line.Children.Add(free);
        line.Children.Add(format);
        ToolTip.SetTip(line, $"{volume}: {used:P0} in use");
        return line;
    }

    private sealed record VolumeItem(string Name, string Label, long TotalBytes, long FreeBytes, string Format)
    {
        /// <summary>What screen readers and typing a letter in the list go by.</summary>
        public override string ToString() => Label.Length > 0 ? $"{Name} {Label}" : Name;
    }
}
