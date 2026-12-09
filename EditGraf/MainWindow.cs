using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using EditGraf.Controls;
using EditGraf.Models;
using EditGraf.Services;

namespace EditGraf;

public sealed class MainWindow : Window
{
    private static readonly FilePickerFileType CsvFileType = new("Файлы CSV (*.csv)")
    {
        Patterns = ["*.csv"]
    };

    private readonly GraphAlgorithmsService _algorithms = new();
    private readonly GraphFileService _files = new();
    private readonly GraphLayoutService _layout = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly ObservableCollection<string> _logItems = [];
    private readonly GraphSurface _surface = new();
    private readonly ComboBox _graphModeCombo = new();
    private readonly ComboBox _algorithmCombo = new();
    private readonly ComboBox _startCombo = new();
    private readonly ComboBox _endCombo = new();
    private readonly Slider _speedSlider = new()
    {
        Minimum = 0.5,
        Maximum = 2,
        Value = 1,
        TickFrequency = 0.25,
        SmallChange = 0.25,
        LargeChange = 0.5,
        IsSnapToTickEnabled = true
    };
    private readonly StackPanel _propertiesPanel = new();
    private readonly ListBox _logList = new();
    private readonly Dictionary<EditorMode, Button> _toolButtons = [];
    private readonly TextBlock _statusText = new();
    private readonly TextBlock _stepText = new();
    private readonly TextBlock _stepDetails = MakeText("");
    private readonly RowDefinition _stepDetailsRow = new(new GridLength(0));
    private readonly ScrollViewer _stepDetailsView = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        IsVisible = false
    };
    private readonly TextBlock _selectionText = new();
    private readonly Button _playButton = new() { Content = "▶  Запустить" };
    private readonly StackPanel _startPickerRow = new() { Spacing = 9 };
    private readonly StackPanel _endPickerRow = new() { Spacing = 7 };
    private readonly TextBlock _spanningTreeError = new()
    {
        Text = "Невозможно построить остовное дерево для ориентированного графа. Выберите неориентированный граф.",
        FontSize = 13,
        Foreground = Brush.Parse("#B91C1C"),
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false
    };

    private GraphModel _graph = new();
    private GraphTablesWindow? _tablesWindow;
    private GraphNode? _selectedNode;
    private GraphEdge? _selectedEdge;
    private AlgorithmResult? _result;
    private AlgorithmStep[] _steps = [];
    private IReadOnlySet<Guid> _pathEdgeIds = new HashSet<Guid>();
    private string _currentAlgorithm = "";
    private int _stepIndex;
    private int _nextNodeNumber = 1;
    private bool _playing;
    private bool _markerAnimating;
    private bool _markerStarted;
    private double _stepElapsed;
    private double _markerElapsed;
    private long _graphRevision;
    private long _savedRevision;
    private bool _fileActionPending;
    private bool _closeConfirmed;

    public MainWindow()
    {
        Title = "EditGraf — визуализатор графов";
        Width = 1200;
        Height = 800;
        MinWidth = 1120;
        MinHeight = 720;
        Background = Brush.Parse("#F3F6FB");
        _graph = CreateRandomStartupGraph();
        _nextNodeNumber = _graph.Nodes.Count + 1;
        _surface.Graph = _graph;
        _surface.NodeSelected += OnNodeSelected;
        _surface.EdgeSelected += OnEdgeSelected;
        _surface.EmptyClicked += OnEmptyClicked;
        _surface.EdgeRequested += OnEdgeRequested;
        _surface.NodeMoved += OnNodeMoved;
        _timer.Tick += (_, _) => PlaybackTick();
        AddHandler(KeyDownEvent, OnPlaybackShortcut, RoutingStrategies.Tunnel);
        Closing += OnWindowClosing;
        Closed += (_, _) => _timer.Stop();

        _graphModeCombo.ItemsSource = new[] { "Ориентированный", "Неориентированный" };
        _graphModeCombo.SelectedIndex = 0;
        _graphModeCombo.SelectionChanged += OnGraphModeChanged;

        _algorithmCombo.ItemsSource = new[]
        {
            "Обход в ширину (BFS)",
            "Обход в глубину (DFS)",
            "Кратчайший путь (Дейкстра)",
            "Кратчайший путь (Беллман — Форд)",
            "Максимальный поток (Форд — Фалкерсон)",
            "Минимальное остовное дерево (Краскал)",
            "Минимальное остовное дерево (Прим)"
        };
        _algorithmCombo.SelectedIndex = 0;
        _algorithmCombo.SelectionChanged += (_, _) =>
        {
            UpdateAlgorithmFields();
            InvalidateAlgorithmRun();
        };
        _startCombo.SelectionChanged += (_, _) => InvalidateAlgorithmRun();
        _endCombo.SelectionChanged += (_, _) => InvalidateAlgorithmRun();

        foreach (var combo in new[] { _graphModeCombo, _algorithmCombo, _startCombo, _endCombo })
        {
            combo.Background = Brush.Parse("#FFFFFF");
            combo.Foreground = Brush.Parse("#1E293B");
            combo.BorderBrush = Brush.Parse("#CBD5E1");
            combo.BorderThickness = new Thickness(1);
        }
        _playButton.Background = Brush.Parse("#EFF4FA");
        _playButton.Foreground = Brush.Parse("#1E293B");
        _playButton.BorderBrush = Brush.Parse("#CBD5E1");
        _playButton.BorderThickness = new Thickness(1);

        Content = BuildLayout();
        RefreshNodePickers();
        RefreshMatrices();
        RefreshProperties();
        UpdateSelectionText();
        SetStatus("Создан случайный граф.");
        UpdateAlgorithmFields();
    }

    private static GraphModel CreateRandomStartupGraph()
    {
        const int nodeCount = 6;
        var random = Random.Shared;
        var nodes = Enumerable.Range(0, nodeCount)
            .Select(index =>
            {
                var angle = 2 * Math.PI * index / nodeCount;
                return new GraphNode
                {
                    Label = $"V{index + 1}",
                    X = 500 + 340 * Math.Cos(angle),
                    Y = 350 + 260 * Math.Sin(angle)
                };
            })
            .ToList();
        var edges = new List<GraphEdge>();
        var existingPairs = new HashSet<(int Source, int Target)>();

        void AddEdge(int sourceIndex, int targetIndex)
        {
            existingPairs.Add((sourceIndex, targetIndex));
            edges.Add(new GraphEdge
            {
                SourceId = nodes[sourceIndex].Id,
                TargetId = nodes[targetIndex].Id,
                Weight = random.Next(1, 10),
                Capacity = random.Next(2, 16)
            });
        }

        for (var index = 0; index < nodeCount - 1; index++)
        {
            AddEdge(index, index + 1);
        }

        for (var source = 0; source < nodeCount; source++)
        {
            for (var target = source + 2; target < nodeCount; target++)
            {
                if (!existingPairs.Contains((source, target)) && random.NextDouble() < 0.28)
                {
                    AddEdge(source, target);
                }
            }
        }

        return new GraphModel { IsDirected = true, Nodes = nodes, Edges = edges };
    }

    private Control BuildLayout()
    {
        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
        };
        root.Children.Add(BuildToolbar());

        var workspace = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(246)),
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)),
                new ColumnDefinition(new GridLength(302))
            },
            Margin = new Thickness(10, 0, 10, 8),
            ColumnSpacing = 8
        };
        var left = BuildLeftPanel();
        var canvas = BuildCanvasPanel();
        var right = BuildRightPanel();
        Grid.SetColumn(left, 0);
        Grid.SetColumn(canvas, 1);
        Grid.SetColumn(right, 2);
        workspace.Children.Add(left);
        workspace.Children.Add(canvas);
        workspace.Children.Add(right);
        Grid.SetRow(workspace, 1);
        root.Children.Add(workspace);

        var footer = new Border
        {
            Background = Brush.Parse("#FFFFFF"),
            Padding = new Thickness(14, 7),
            Child = _statusText
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        return root;
    }

    private Control BuildToolbar()
    {
        var title = new TextBlock
        {
            Text = "EditGraf",
            FontSize = 21,
            FontWeight = FontWeight.Bold,
            Foreground = Brush.Parse("#1E293B"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 18, 0)
        };
        var actions = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        actions.Children.Add(CreateButton("Новый", NewGraph, primary: true));
        actions.Children.Add(CreateButton("Сохранить граф", SaveGraph));
        actions.Children.Add(CreateButton("Импорт CSV", ImportCsvAsync));

        var actionRow = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 0,
            Margin = new Thickness(14, 8, 14, 6)
        };
        actionRow.Children.Add(title);
        actionRow.Children.Add(actions);

        var optionsRow = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(14, 0, 14, 8)
        };
        optionsRow.Children.Add(CreateCaptionedControl("Тип графа", _graphModeCombo, 190));
        var tablesButton = CreateButton("Таблицы графа", ShowTablesWindow);
        tablesButton.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
        optionsRow.Children.Add(tablesButton);
        var content = new StackPanel { Spacing = 0 };
        content.Children.Add(actionRow);
        content.Children.Add(optionsRow);
        return new Border
        {
            Background = Brush.Parse("#FFFFFF"),
            BorderBrush = Brush.Parse("#D7E0EA"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = content
        };
    }

    private Control BuildLeftPanel()
    {
        _propertiesPanel.Spacing = 9;
        _selectionText.Foreground = Brush.Parse("#1E293B");
        _selectionText.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var content = new StackPanel { Spacing = 15 };
        var tools = new StackPanel { Spacing = 7 };
        tools.Children.Add(CreateToolButton("Выбрать и переместить", EditorMode.Select));
        tools.Children.Add(CreateToolButton("Добавить вершину", EditorMode.AddNode));
        tools.Children.Add(CreateToolButton("Создать ребро", EditorMode.AddEdge));
        tools.Children.Add(CreateToolButton("Удалить элемент", EditorMode.Delete));
        content.Children.Add(CreateSection(
            "ИНСТРУМЕНТЫ",
            tools));
        UpdateToolButtonStates();
        content.Children.Add(CreateSection(
            "СВОЙСТВА",
            new StackPanel
            {
                Spacing = 8,
                Children = { _selectionText, _propertiesPanel }
            }));

        return new Border
        {
            Background = Brush.Parse("#FFFFFF"),
            BorderBrush = Brush.Parse("#D7E0EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = content
            }
        };
    }

    private Control BuildCanvasPanel()
    {
        var caption = new TextBlock
        {
            Text = "ХОЛСТ ГРАФА  ·  1000 × 700",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush.Parse("#475569"),
            Margin = new Thickness(3, 0, 0, 8)
        };
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border
            {
                Width = 1000,
                Height = 700,
                Background = Brush.Parse("#F8FAFC"),
                Child = _surface
            }
        };
        var content = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            }
        };
        content.Children.Add(caption);
        Grid.SetRow(scroll, 1);
        content.Children.Add(scroll);
        return new Border
        {
            Background = Brush.Parse("#FFFFFF"),
            BorderBrush = Brush.Parse("#D7E0EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10),
            Child = content
        };
    }

    private Control BuildRightPanel()
    {
        var algorithmContent = new StackPanel { Spacing = 9 };
        algorithmContent.Children.Add(MakeText("АЛГОРИТМ", true));
        algorithmContent.Children.Add(_algorithmCombo);
        _startPickerRow.Children.Add(MakeText("Начальная вершина"));
        _startPickerRow.Children.Add(_startCombo);
        algorithmContent.Children.Add(_startPickerRow);
        _endPickerRow.Children.Add(MakeText("Конечная вершина"));
        _endPickerRow.Children.Add(_endCombo);
        algorithmContent.Children.Add(_endPickerRow);
        var playback = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 5
        };
        _playButton.Click += (_, _) => StartOrTogglePlayback();
        playback.Children.Add(_playButton);
        playback.Children.Add(CreateButton("◀", PreviousStep));
        playback.Children.Add(CreateButton("▶|", NextStep));
        playback.Children.Add(CreateButton("↺", ResetPlayback));
        algorithmContent.Children.Add(playback);
        algorithmContent.Children.Add(_spanningTreeError);
        algorithmContent.Children.Add(MakeText("Пробел — запуск/пауза · ← / → — шаги"));
        var speedLabel = MakeText("");
        void UpdateSpeedLabel() => speedLabel.Text = $"Скорость: {_speedSlider.Value:0.##}×";
        UpdateSpeedLabel();
        _speedSlider.ValueChanged += (_, _) => UpdateSpeedLabel();
        AutomationProperties.SetName(_speedSlider, "Скорость воспроизведения");
        algorithmContent.Children.Add(new StackPanel { Children = { speedLabel, _speedSlider } });
        _stepText.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _stepText.Foreground = Brush.Parse("#1E293B");
        algorithmContent.Children.Add(_stepText);

        var algorithmPanel = new Border
        {
            Background = Brush.Parse("#FFFFFF"),
            BorderBrush = Brush.Parse("#D7E0EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10),
            Child = algorithmContent
        };
        _logList.Background = Brush.Parse("#FFFFFF");
        _logList.ItemsSource = _logItems;
        _logList.ItemTemplate = new FuncDataTemplate<string>((entry, _) => MakeText(entry ?? ""));
        _logList.SelectionChanged += OnLogStepSelected;
        _stepDetailsView.Content = new Border
        {
            Background = Brush.Parse("#F3F6FB"),
            Padding = new Thickness(8),
            Child = _stepDetails
        };
        var stepsContent = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(new GridLength(2, GridUnitType.Star)),
                _stepDetailsRow
            },
            RowSpacing = 8
        };
        stepsContent.Children.Add(MakeText("ХОД АЛГОРИТМА", true));
        Grid.SetRow(_logList, 1);
        stepsContent.Children.Add(_logList);
        Grid.SetRow(_stepDetailsView, 2);
        stepsContent.Children.Add(_stepDetailsView);
        var stepsPanel = new Border
        {
            Background = Brush.Parse("#FFFFFF"),
            BorderBrush = Brush.Parse("#D7E0EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10),
            Child = stepsContent
        };

        var grid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 8
        };
        grid.Children.Add(algorithmPanel);
        Grid.SetRow(stepsPanel, 1);
        grid.Children.Add(stepsPanel);
        return new Border
        {
            Background = Brush.Parse("#F3F6FB"),
            Child = grid
        };
    }

    private void OnGraphModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_graphModeCombo.SelectedIndex < 0)
        {
            return;
        }

        var wantsDirected = _graphModeCombo.SelectedIndex == 0;
        if (wantsDirected == _graph.IsDirected)
        {
            return;
        }

        _graph.ChangeDirection(wantsDirected);
        ModelChanged("Тип графа изменён.", clearFlows: false);
    }

    private void OnNodeSelected(GraphNode node)
    {
        _selectedNode = node;
        _selectedEdge = null;
        if (_surface.Mode == EditorMode.Delete)
        {
            DeleteNode(node);
            return;
        }

        RefreshProperties();
        UpdateSelectionText();
        _surface.Refresh();
    }

    private void OnEdgeSelected(GraphEdge edge)
    {
        _selectedEdge = edge;
        _selectedNode = null;
        if (_surface.Mode == EditorMode.Delete)
        {
            DeleteEdge(edge);
            return;
        }

        RefreshProperties();
        UpdateSelectionText();
        _surface.Refresh();
    }

    private void OnEmptyClicked(Point point)
    {
        if (_surface.Mode == EditorMode.AddNode)
        {
            var node = new GraphNode
            {
                Label = NextNodeLabel(),
                X = Math.Clamp(point.X, 28, _surface.Width - 28),
                Y = Math.Clamp(point.Y, 28, _surface.Height - 28)
            };
            _graph.Nodes.Add(node);
            ModelChanged($"Добавлена вершина {node.Label}.");
        }
        else if (_surface.Mode == EditorMode.Select)
        {
            _selectedNode = null;
            _selectedEdge = null;
            RefreshProperties();
            UpdateSelectionText();
        }
    }

    private void OnEdgeRequested(GraphNode source, GraphNode target)
    {
        if (_graph.Edges.Any(edge =>
                edge.SourceId == source.Id && edge.TargetId == target.Id
                || !_graph.IsDirected && edge.SourceId == target.Id && edge.TargetId == source.Id))
        {
            SetStatus("Такое ребро уже существует. Параллельные рёбра не поддерживаются.", true);
            return;
        }

        var edge = new GraphEdge { SourceId = source.Id, TargetId = target.Id };
        _graph.Edges.Add(edge);
        ModelChanged($"Добавлено ребро {source.Label}{EdgeSeparator}{target.Label}.");
    }

    private void OnNodeMoved(GraphNode node)
    {
        ModelChanged($"Вершина {node.Label} перемещена.", clearFlows: false);
        _selectedNode = node;
        RefreshProperties();
        UpdateSelectionText();
    }

    private async void NewGraph() => await WithFileActionAsync(async () =>
    {
        if (await ConfirmGraphReplacementAsync())
        {
            ReplaceGraph(new GraphModel(), "Создан пустой ориентированный граф.");
        }
    });

    private void ReplaceGraph(GraphModel graph, string message, bool needsSave = false)
    {
        _graph = graph;
        _nextNodeNumber = graph.Nodes.Count + 1;
        _selectedNode = null;
        _selectedEdge = null;
        _surface.Graph = _graph;
        _graphModeCombo.SelectedIndex = graph.IsDirected ? 0 : 1;
        SetEditorMode(EditorMode.Select);
        ModelChanged(message, clearFlows: false);
        if (!needsSave)
        {
            _savedRevision = _graphRevision;
        }
    }

    private async void SaveGraph() => await WithFileActionAsync(async () => { await SaveGraphCsvAsync(); });

    private async Task<bool> SaveGraphCsvAsync()
    {
        try
        {
            var format = await ChooseMatrixAsync();
            if (format is null)
                return false;
            var file = await PickCsvSaveFileAsync("Сохранить матрицу графа", format.Value ? "incidence.csv" : "adjacency.csv");
            if (file is null)
            {
                return false;
            }

            var revision = _graphRevision;
            await File.WriteAllTextAsync(GetCsvPath(file), _files.ExportMatrixCsv(_graph, format.Value), new System.Text.UTF8Encoding(true));
            _savedRevision = revision;
            SetStatus($"Граф сохранён: {file.Name}");
            return _savedRevision == _graphRevision;
        }
        catch
        {
            SetStatus("Не удалось сохранить граф. Проверьте расширение .csv, путь и права доступа.", true);
            return false;
        }
    }

    private async void ImportCsvAsync() => await WithFileActionAsync(async () =>
    {
        try
        {
            var storage = GetStorageProvider();
            var sampleFolder = Path.Combine(AppContext.BaseDirectory, "Graphs");
            using var startFolder = Directory.Exists(sampleFolder)
                ? await storage.TryGetFolderFromPathAsync(sampleFolder)
                : null;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Импортировать граф CSV",
                AllowMultiple = false,
                FileTypeFilter = [CsvFileType],
                SuggestedStartLocation = startFolder
            });
            if (files.Count == 0)
            {
                return;
            }

            using var file = files[0];
            var text = await File.ReadAllTextAsync(GetCsvPath(file));
            var graph = _files.ImportAdjacencyCsv(text);
            if (graph.Nodes.Count > 0 && graph.Nodes.All(node => node.X == 0 && node.Y == 0))
            {
                _layout.Apply(graph);
            }

            if (await ConfirmGraphReplacementAsync())
            {
                ReplaceGraph(graph, $"Импорт CSV завершён: вершин {graph.Nodes.Count}, рёбер {graph.Edges.Count}.", needsSave: true);
            }
        }
        catch
        {
            SetStatus("Не удалось импортировать CSV. Проверьте формат матрицы. Вес, поток и пропускная способность должны быть неотрицательными.", true);
        }
    });

    private Task<bool?> ChooseMatrixAsync()
    {
        var dialog = new Window
        {
            Title = "Сохранить матрицу",
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8,
            Children =
            {
                CreateButton("Матрица смежности", () => dialog.Close(false)),
                CreateButton("Матрица инцидентности", () => dialog.Close(true)),
                CreateButton("Отмена", () => dialog.Close())
            }
        };
        return dialog.ShowDialog<bool?>(this);
    }

    private async Task WithFileActionAsync(Func<Task> action)
    {
        if (_fileActionPending)
        {
            return;
        }

        _fileActionPending = true;
        try
        {
            await action();
        }
        finally
        {
            _fileActionPending = false;
        }
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed)
        {
            return;
        }

        e.Cancel = _fileActionPending || _graphRevision != _savedRevision;
        if (!e.Cancel || _fileActionPending)
        {
            return;
        }

        await WithFileActionAsync(async () =>
        {
            if (await ConfirmGraphReplacementAsync())
            {
                _closeConfirmed = true;
                Close();
            }
        });
    }

    private async Task<bool> ConfirmGraphReplacementAsync()
    {
        if (_graphRevision == _savedRevision)
        {
            return true;
        }

        var dialog = new Window
        {
            Title = "Несохранённые изменения",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                CreateButton("Сохранить", () => dialog.Close(true), primary: true),
                CreateButton("Не сохранять", () => dialog.Close(false)),
                CreateButton("Отмена", () => dialog.Close())
            }
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 16,
            Children = { MakeText("Сохранить изменения текущего графа?"), buttons }
        };
        return await dialog.ShowDialog<bool?>(this) switch
        {
            true => await SaveGraphCsvAsync(),
            false => true,
            null => false
        };
    }

    private async void ExportCsvAsync(GraphTablesWindow window)
    {
        try
        {
            var incidence = window.IsIncidenceSelected;
            var matrixName = incidence ? "инцидентности" : "смежности";
            var graph = _graph;
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = $"Экспортировать матрицу {matrixName} CSV",
                SuggestedFileName = incidence ? "incidence.csv" : "adjacency.csv",
                DefaultExtension = "csv",
                FileTypeChoices = [CsvFileType]
            });
            if (file is null)
            {
                return;
            }

            var csv = _files.ExportMatrixCsv(graph, incidence);
            await File.WriteAllTextAsync(GetCsvPath(file), csv, new System.Text.UTF8Encoding(true));
            SetStatus($"Матрица {matrixName} экспортирована: {file.Name}");
        }
        catch
        {
            SetStatus("Не удалось экспортировать CSV. Проверьте путь и права доступа.", true);
        }
    }

    private void RunAlgorithm()
    {
        var kind = _algorithmCombo.SelectedItem?.ToString() ?? "";
        var isSpanningTree = IsMstAlgorithm(kind);
        var isPrim = IsPrim(kind);
        if (isSpanningTree && _graph.IsDirected)
        {
            _spanningTreeError.IsVisible = true;
            return;
        }

        var start = _startCombo.SelectedItem as GraphNode;
        var end = _endCombo.SelectedItem as GraphNode;

        if ((!isSpanningTree || isPrim) && start is null)
        {
            SetStatus("Добавьте вершину и выберите начальную вершину.", true);
            return;
        }

        var sameEndpoint = start is not null && start.Id == end?.Id;
        if (IsFlowAlgorithm(kind))
        {
            if (!_graph.IsDirected && !sameEndpoint)
            {
                SetStatus("Для алгоритма Форда — Фалкерсона нужен ориентированный граф.", true);
                return;
            }

            if (end is null)
            {
                SetStatus("Выберите конечную вершину.", true);
                return;
            }

            if (_graph.Edges.Any(edge => !double.IsFinite(edge.Capacity) || edge.Capacity < 0))
            {
                SetStatus("Пропускная способность должна быть конечным неотрицательным числом.", true);
                return;
            }
        }

        if (IsShortestPathAlgorithm(kind))
        {
            if (end is null)
            {
                SetStatus("Выберите конечную вершину.", true);
                return;
            }

            if (!sameEndpoint && !IsBellmanFord(kind)
                && _graph.Edges.Any(edge => !double.IsFinite(edge.Weight) || edge.Weight < 0))
            {
                SetStatus("Для Дейкстры веса должны быть конечными и неотрицательными.", true);
                return;
            }
        }

        try
        {
            StopPlayback(clearMarker: true);
            _currentAlgorithm = kind;
            _result = null;
            _steps = [];
            _stepIndex = 0;
            _logItems.Clear();
            _surface.Step = null;
            ShowStepDetails(null);
            _stepText.Text = "";
            _pathEdgeIds = new HashSet<Guid>();
            _surface.HighlightedPathEdges = _pathEdgeIds;
            _surface.PathHighlightActive = false;
            if (IsBreadthFirst(kind) || IsDepthFirst(kind))
            {
                _steps = _algorithms.Traverse(_graph, start!.Id, IsBreadthFirst(kind)).ToArray();
                _result = new AlgorithmResult(
                    _steps,
                    DescribeTraversalResult(_steps),
                    Array.Empty<Guid>(),
                    _steps.Length);
            }
            else if (IsShortestPathAlgorithm(kind))
            {
                _result = IsBellmanFord(kind)
                    ? _algorithms.BellmanFord(_graph, start!.Id, end!.Id)
                    : _algorithms.ShortestPath(_graph, start!.Id, end!.Id);
                _steps = _result.Steps.ToArray();
                _pathEdgeIds = GetPathEdges(_result.Path);
                _surface.HighlightedPathEdges = _pathEdgeIds;
            }
            else if (IsFlowAlgorithm(kind))
            {
                _graphRevision++;
                _result = _algorithms.MaximumFlow(_graph, start!.Id, end!.Id);
                _steps = _result.Steps.ToArray();
            }
            else
            {
                _result = isPrim ? _algorithms.Prim(_graph, start!.Id) : _algorithms.MinimumSpanningTree(_graph);
                _steps = _result.Steps.ToArray();
            }

            _stepIndex = 0;
            _stepElapsed = 0;
            _markerElapsed = 0;
            _markerStarted = false;
            _markerAnimating = false;
            _logItems.Clear();
            for (var index = 0; index < _steps.Length; index++)
            {
                _logItems.Add($"{index + 1}. {_steps[index].Description}");
            }

            if (_steps.Length > 0)
            {
                ApplyStep();
            }
            else
            {
                _surface.Step = null;
                _stepText.Text = "";
                _logItems.Add(_result.Summary);
            }

            _surface.Refresh();
            SetStatus("Шаги алгоритма подготовлены.");
        }
        catch (Exception exception)
        {
            SetStatus(TranslateAlgorithmError(exception), true);
        }
    }

    private void TogglePlayback()
    {
        if (_steps.Length == 0)
        {
            SetStatus("Сначала запустите алгоритм.", true);
            return;
        }

        if (_playing)
        {
            _playing = false;
            _markerAnimating = false;
        }
        else
        {
            if (_stepIndex >= _steps.Length - 1)
            {
                if (_markerStarted && _markerElapsed < MarkerDurationMilliseconds())
                {
                    _markerAnimating = true;
                }
                else
                {
                    _stepIndex = 0;
                    _stepElapsed = 0;
                    _markerStarted = false;
                    _markerAnimating = false;
                    _surface.MarkerPosition = null;
                    ApplyStep();
                }
            }

            _playing = true;
        }

        UpdatePlaybackControls();
        UpdateTimer();
    }

    private void StartOrTogglePlayback()
    {
        if (_result is null)
        {
            RunAlgorithm();
        }

        if (_result is null || _steps.Length == 0)
        {
            return;
        }

        TogglePlayback();
    }

    private void InvalidateAlgorithmRun()
    {
        if (_result is null && _steps.Length == 0)
        {
            return;
        }

        StopPlayback(clearMarker: true);
        _result = null;
        _steps = [];
        _stepIndex = 0;
        _currentAlgorithm = "";
        _pathEdgeIds = new HashSet<Guid>();
        _surface.Step = null;
        _surface.HighlightedPathEdges = _pathEdgeIds;
        _surface.PathHighlightActive = false;
        _stepText.Text = "";
        _logItems.Clear();
        ShowStepDetails(null);
        _surface.Refresh();
    }

    private void OnPlaybackShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Source is TextBox or ComboBox
            || (_speedSlider.IsKeyboardFocusWithin && e.Key is Key.Left or Key.Right))
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Space:
                StartOrTogglePlayback();
                e.Handled = true;
                break;
            case Key.Left:
                PreviousStep();
                e.Handled = true;
                break;
            case Key.Right:
                NextStep();
                e.Handled = true;
                break;
        }
    }

    private void PreviousStep()
    {
        if (_steps.Length == 0)
        {
            return;
        }

        _playing = false;
        _markerAnimating = false;
        _markerStarted = false;
        _surface.MarkerPosition = null;
        _stepIndex = Math.Max(0, _stepIndex - 1);
        ApplyStep();
        UpdatePlaybackControls();
        UpdateTimer();
    }

    private void NextStep()
    {
        if (_steps.Length == 0)
        {
            return;
        }

        _playing = false;
        _markerAnimating = false;
        if (_stepIndex < _steps.Length - 1)
        {
            _markerStarted = false;
            _surface.MarkerPosition = null;
            _stepIndex++;
        }

        ApplyStep();
        UpdatePlaybackControls();
        UpdateTimer();
    }

    private void ResetPlayback()
    {
        _playing = false;
        _markerAnimating = false;
        _markerStarted = false;
        _stepElapsed = 0;
        _markerElapsed = 0;
        _surface.MarkerPosition = null;
        if (_steps.Length > 0)
        {
            _stepIndex = 0;
            ApplyStep();
        }

        UpdatePlaybackControls();
        UpdateTimer();
    }

    private void PlaybackTick()
    {
        const double tickMilliseconds = 16;
        var speed = _speedSlider.Value;
        if (_playing)
        {
            _stepElapsed += tickMilliseconds * speed;
            const double interval = 750;
            if (_stepElapsed >= interval)
            {
                _stepElapsed -= interval;
                if (_stepIndex < _steps.Length - 1)
                {
                    _stepIndex++;
                    ApplyStep();
                }
                else
                {
                    _playing = false;
                    UpdatePlaybackControls();
                }
            }
        }

        if (_markerAnimating && _result is { Path.Count: > 1 })
        {
            _markerElapsed += tickMilliseconds * speed;
            UpdateMarkerPosition();
            if (_markerElapsed >= MarkerDurationMilliseconds())
            {
                _markerElapsed = MarkerDurationMilliseconds();
                _markerAnimating = false;
                UpdateMarkerPosition();
            }
        }

        UpdateTimer();
    }

    private void ApplyStep()
    {
        if (_steps.Length == 0 || _stepIndex >= _steps.Length)
        {
            return;
        }

        var step = _steps[_stepIndex];
        _surface.Step = step;
        _surface.PathHighlightActive = IsShortestPathAlgorithm(_currentAlgorithm)
            && _stepIndex == _steps.Length - 1;
        _stepText.Text = $"{_stepIndex + 1}/{_steps.Length}  ·  {step.Description}";
        ShowStepDetails(step);
        _surface.Refresh();
        var isLastStep = _stepIndex == _steps.Length - 1;
        if (isLastStep && _logItems.Count == _steps.Length && _result is not null)
        {
            _logItems.Add(_result.Summary);
        }
        else if (!isLastStep && _logItems.Count > _steps.Length)
        {
            _logItems.RemoveAt(_steps.Length);
        }

        _logList.SelectedIndex = _stepIndex;
        _logList.ScrollIntoView(isLastStep ? _logItems.Count - 1 : _stepIndex);

        if (_stepIndex == _steps.Length - 1 && _result is { Path.Count: > 1 } && !_markerStarted)
        {
            _markerStarted = true;
            _markerAnimating = true;
            _markerElapsed = 0;
            var start = _graph.Nodes.FirstOrDefault(node => node.Id == _result.Path[0]);
            if (start is not null)
            {
                _surface.MarkerPosition = new Point(start.X, start.Y);
            }

            UpdateTimer();
        }

        if (_selectedEdge is not null)
        {
            RefreshProperties();
        }
    }

    private void OnLogStepSelected(object? sender, SelectionChangedEventArgs e)
    {
        var index = _logList.SelectedIndex;
        if (index < 0 || index >= _steps.Length || index == _stepIndex)
        {
            return;
        }

        StopPlayback(clearMarker: true);
        _stepIndex = index;
        ApplyStep();
    }

    private void ShowStepDetails(AlgorithmStep? step)
    {
        var text = step is null ? "" : string.Join(Environment.NewLine,
            new[] { step.Details, step.Frontier }.Where(value => !string.IsNullOrWhiteSpace(value)));
        _stepDetails.Text = text;
        _stepDetailsView.IsVisible = text.Length > 0;
        _stepDetailsRow.Height = text.Length > 0 ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        _stepDetailsView.Offset = default;
    }

    private string DescribeTraversalResult(IReadOnlyList<AlgorithmStep> steps)
    {
        var order = steps.SelectMany(step => step.ActiveNodes).ToArray();
        var summary = $"Посещено вершин: {order.Length}. Порядок: {string.Join(" → ", order.Select(GetNodeLabel))}.";
        var unreachable = _graph.Nodes.Where(node => !steps[^1].VisitedNodes.Contains(node.Id))
            .Select(node => node.Label).ToArray();
        return unreachable.Length == 0 ? summary : $"{summary} Недостижимы из старта: {string.Join(", ", unreachable)}.";
    }

    private void UpdateMarkerPosition()
    {
        if (_result is not { Path.Count: >= 2 } result)
        {
            return;
        }

        var segmentDuration = MarkerSegmentDurationMilliseconds();
        var pathProgress = _markerElapsed / segmentDuration;
        var segmentIndex = Math.Min((int)pathProgress, result.Path.Count - 2);
        var segmentFraction = Math.Clamp(pathProgress - segmentIndex, 0, 1);
        var start = _graph.Nodes.FirstOrDefault(node => node.Id == result.Path[segmentIndex]);
        var end = _graph.Nodes.FirstOrDefault(node => node.Id == result.Path[segmentIndex + 1]);
        if (start is null || end is null)
        {
            return;
        }

        _surface.MarkerPosition = new Point(
            start.X + (end.X - start.X) * segmentFraction,
            start.Y + (end.Y - start.Y) * segmentFraction);
        _surface.Refresh();
    }

    private void StopPlayback(bool clearMarker)
    {
        _playing = false;
        _markerAnimating = false;
        _markerStarted = false;
        _stepElapsed = 0;
        _markerElapsed = 0;
        if (clearMarker)
        {
            _surface.MarkerPosition = null;
        }

        UpdatePlaybackControls();
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        if (_playing || _markerAnimating)
        {
            if (!_timer.IsEnabled)
            {
                _timer.Start();
            }
        }
        else if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }

    private void UpdatePlaybackControls() =>
        _playButton.Content = _playing ? "❚❚  Пауза" : "▶  Запустить";

    private void SetEditorMode(EditorMode mode)
    {
        _surface.Mode = mode;
        UpdateToolButtonStates();
        if (mode != EditorMode.Select)
        {
            _selectedNode = null;
            _selectedEdge = null;
            _surface.SelectedNodeId = null;
            _surface.SelectedEdgeId = null;
            RefreshProperties();
            UpdateSelectionText();
        }

        _surface.Refresh();
    }

    private Button CreateToolButton(string text, EditorMode mode)
    {
        var button = CreateButton(text, () => SetEditorMode(mode));
        button.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        button.Padding = new Thickness(12, 9);
        _toolButtons.Add(mode, button);
        return button;
    }

    private void UpdateToolButtonStates()
    {
        foreach (var (mode, button) in _toolButtons)
        {
            var isActive = _surface.Mode == mode;
            button.Background = Brush.Parse(isActive ? "#DBEAFE" : "#EFF4FA");
            button.Foreground = Brush.Parse(isActive ? "#1D4ED8" : "#1E293B");
            button.BorderBrush = Brush.Parse(isActive ? "#60A5FA" : "#CBD5E1");
            button.BorderThickness = new Thickness(isActive ? 2 : 1);
        }
    }

    private void ShowTablesWindow()
    {
        if (_tablesWindow is null)
        {
            var window = new GraphTablesWindow(_graph, ExportCsvAsync);
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_tablesWindow, window))
                {
                    _tablesWindow = null;
                }
            };
            _tablesWindow = window;
            window.Show(this);
            return;
        }

        _tablesWindow.UpdateGraph(_graph);
        _tablesWindow.Activate();
    }

    private void ModelChanged(string message, bool clearFlows = true)
    {
        _graphRevision++;
        if (!_graph.IsDirected)
        {
            _spanningTreeError.IsVisible = false;
        }

        StopPlayback(clearMarker: true);
        _result = null;
        _steps = [];
        _currentAlgorithm = "";
        _pathEdgeIds = new HashSet<Guid>();
        _surface.Graph = _graph;
        _surface.Step = null;
        _surface.HighlightedPathEdges = _pathEdgeIds;
        _surface.PathHighlightActive = false;
        if (clearFlows)
        {
            foreach (var edge in _graph.Edges)
            {
                edge.Flow = 0;
            }
        }

        _stepText.Text = "";
        _logItems.Clear();
        ShowStepDetails(null);
        _selectedNode = _graph.Nodes.FirstOrDefault(node => node.Id == _selectedNode?.Id);
        _selectedEdge = _graph.Edges.FirstOrDefault(edge => edge.Id == _selectedEdge?.Id);
        _surface.SelectedNodeId = _selectedNode?.Id;
        _surface.SelectedEdgeId = _selectedEdge?.Id;
        RefreshNodePickers();
        RefreshMatrices();
        RefreshProperties();
        UpdateSelectionText();
        _surface.Refresh();
        SetStatus(message);
    }

    private void RefreshNodePickers()
    {
        var startId = (_startCombo.SelectedItem as GraphNode)?.Id;
        var endId = (_endCombo.SelectedItem as GraphNode)?.Id;
        var nodes = _graph.Nodes.ToArray();
        _startCombo.ItemsSource = nodes;
        _endCombo.ItemsSource = nodes;
        _startCombo.SelectedItem = nodes.FirstOrDefault(node => node.Id == startId) ?? nodes.FirstOrDefault();
        _endCombo.SelectedItem = nodes.FirstOrDefault(node => node.Id == endId)
            ?? nodes.Skip(1).FirstOrDefault()
            ?? nodes.FirstOrDefault();
    }

    private void RefreshMatrices()
    {
        _tablesWindow?.UpdateGraph(_graph);
    }

    private void RefreshProperties()
    {
        _propertiesPanel.Children.Clear();
        if (_selectedNode is { } node)
        {
            _propertiesPanel.Children.Add(MakeText("Метка вершины"));
            var label = CreateTextBox(node.Label);
            _propertiesPanel.Children.Add(label);
            _propertiesPanel.Children.Add(MakeText($"Координаты: {node.X:0}, {node.Y:0}"));
            _propertiesPanel.Children.Add(CreateButton("Применить метку", () =>
            {
                var value = label.Text?.Trim() ?? "";
                if (_graph.Nodes.Any(item => item.Id != node.Id && item.Label == value))
                {
                    SetStatus("Метки вершин должны быть уникальными.", true);
                    return;
                }

                node.Label = value;
                ModelChanged("Метка вершины обновлена.", clearFlows: false);
            }));
        }
        else if (_selectedEdge is { } edge)
        {
            var weight = CreateTextBox(edge.Weight.ToString("R", CultureInfo.CurrentCulture));
            var capacity = CreateTextBox(edge.Capacity.ToString("R", CultureInfo.CurrentCulture));
            _propertiesPanel.Children.Add(MakeText("Вес ребра"));
            _propertiesPanel.Children.Add(weight);
            _propertiesPanel.Children.Add(MakeText("Пропускная способность"));
            _propertiesPanel.Children.Add(capacity);
            var displayedFlow = _surface.Step?.EdgeFlows is { } flows && flows.TryGetValue(edge.Id, out var flow)
                ? flow
                : edge.Flow;
            _propertiesPanel.Children.Add(MakeText($"Текущий поток: {displayedFlow:0.##}"));
            _propertiesPanel.Children.Add(CreateButton("Применить параметры", () =>
            {
                if (!TryParseFinite(weight.Text, out var parsedWeight)
                    || parsedWeight < 0
                    || !TryParseFinite(capacity.Text, out var parsedCapacity)
                    || parsedCapacity < 0)
                {
                    SetStatus("Вес и пропускная способность должны быть конечными числами, равными нулю или больше.", true);
                    return;
                }

                edge.Weight = parsedWeight;
                edge.Capacity = parsedCapacity;
                ModelChanged("Параметры ребра обновлены.");
            }));
        }
        else
        {
            _propertiesPanel.Children.Add(MakeText("Выберите вершину или ребро на холсте."));
        }
    }

    private void UpdateSelectionText() =>
        _selectionText.Text = _selectedNode is not null
            ? $"Вершина: {_selectedNode.Label}"
            : _selectedEdge is not null
                ? $"Ребро: {GetNodeLabel(_selectedEdge.SourceId)}{EdgeSeparator}{GetNodeLabel(_selectedEdge.TargetId)}"
                : "Ничего не выбрано";

    private string EdgeSeparator => _graph.IsDirected ? " → " : " — ";

    private void DeleteNode(GraphNode node)
    {
        _graph.Nodes.Remove(node);
        _graph.Edges.RemoveAll(edge => edge.SourceId == node.Id || edge.TargetId == node.Id);
        _selectedNode = null;
        _selectedEdge = null;
        ModelChanged($"Удалена вершина {node.Label} и связанные рёбра.");
    }

    private void DeleteEdge(GraphEdge edge)
    {
        _graph.Edges.Remove(edge);
        _selectedEdge = null;
        _selectedNode = null;
        ModelChanged("Ребро удалено.");
    }

    private void UpdateAlgorithmFields()
    {
        var kind = _algorithmCombo.SelectedItem?.ToString() ?? "";
        _spanningTreeError.IsVisible = false;
        _startPickerRow.IsVisible = !IsMstAlgorithm(kind) || IsPrim(kind);
        _endPickerRow.IsVisible = IsShortestPathAlgorithm(kind) || IsFlowAlgorithm(kind);
        _surface.ShowCapacities = IsFlowAlgorithm(kind);
        _surface.ShowEdgeLabels = !IsBreadthFirst(kind) && !IsDepthFirst(kind);
        _surface.Refresh();
    }

    private IReadOnlySet<Guid> GetPathEdges(IReadOnlyList<Guid> path)
    {
        var edges = new HashSet<Guid>();
        for (var index = 0; index + 1 < path.Count; index++)
        {
            var edge = _graph.Edges.Where(item =>
                item.SourceId == path[index] && item.TargetId == path[index + 1]
                || !_graph.IsDirected && item.SourceId == path[index + 1] && item.TargetId == path[index])
                .MinBy(item => item.Weight);
            if (edge is not null)
            {
                edges.Add(edge.Id);
            }
        }

        return edges;
    }

    private static bool IsBreadthFirst(string kind) => kind.StartsWith("Обход в ширину", StringComparison.Ordinal);
    private static bool IsDepthFirst(string kind) => kind.StartsWith("Обход в глубину", StringComparison.Ordinal);
    private static bool IsShortestPathAlgorithm(string kind) => kind.StartsWith("Кратчайший путь", StringComparison.Ordinal);
    private static bool IsFlowAlgorithm(string kind) => kind.StartsWith("Максимальный поток", StringComparison.Ordinal);
    private static bool IsMstAlgorithm(string kind) => kind.StartsWith("Минимальное остовное дерево", StringComparison.Ordinal);
    private static bool IsBellmanFord(string kind) => kind.EndsWith("(Беллман — Форд)", StringComparison.Ordinal);
    private static bool IsPrim(string kind) => kind.EndsWith("(Прим)", StringComparison.Ordinal);

    private static string TranslateAlgorithmError(Exception exception) =>
        exception switch
        {
            ArgumentException => "Алгоритм не выполнен: проверьте параметры графа.",
            InvalidOperationException => "Алгоритм остановлен: проверьте диапазон значений.",
            InvalidDataException => "Граф содержит некорректные данные.",
            _ => "Не удалось выполнить алгоритм для этого графа."
        };

    private string GetNodeLabel(Guid id) =>
        _graph.Nodes.FirstOrDefault(node => node.Id == id)?.Label ?? "?";

    private string NextNodeLabel()
    {
        string label;
        do
        {
            label = $"V{_nextNodeNumber++}";
        }
        while (_graph.Nodes.Any(node => node.Label == label));

        return label;
    }

    private double MarkerSegmentDurationMilliseconds() => 850;

    private double MarkerDurationMilliseconds() =>
        _result is { Path.Count: > 1 } result
            ? (result.Path.Count - 1) * MarkerSegmentDurationMilliseconds()
            : 1;

    private IStorageProvider GetStorageProvider() =>
        TopLevel.GetTopLevel(this)?.StorageProvider
        ?? throw new InvalidOperationException("Диалоги файлов недоступны в текущем приложении.");

    private Task<IStorageFile?> PickCsvSaveFileAsync(string title, string name) =>
        GetStorageProvider().SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = name,
            DefaultExtension = "csv",
            FileTypeChoices = [CsvFileType]
        });

    private static string GetCsvPath(IStorageFile file)
    {
        var path = file.Path.LocalPath;
        if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("A .csv file is required.");
        }

        return path;
    }

    private void SetStatus(string text, bool error = false)
    {
        _statusText.Text = text;
        _statusText.Foreground = error ? Brush.Parse("#B91C1C") : Brush.Parse("#334155");
    }

    private static bool TryParseFinite(string? value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out result)
        && double.IsFinite(result);

    private static TextBox CreateTextBox(string value) => new()
    {
        Text = value,
        Background = Brush.Parse("#FFFFFF"),
        Foreground = Brush.Parse("#1E293B"),
        BorderBrush = Brush.Parse("#CBD5E1"),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(8, 6),
        MinWidth = 100
    };

    private static TextBlock MakeText(string text, bool heading = false) => new()
    {
        Text = text,
        FontSize = heading ? 12 : 13,
        FontWeight = heading ? FontWeight.Bold : FontWeight.Normal,
        Foreground = heading ? Brush.Parse("#475569") : Brush.Parse("#1E293B"),
        TextWrapping = Avalonia.Media.TextWrapping.Wrap
    };

    private static Control CreateSection(string title, Control child)
    {
        var stack = new StackPanel { Spacing = 9 };
        stack.Children.Add(MakeText(title, true));
        stack.Children.Add(child);
        return stack;
    }

    private static Button CreateButton(string text, Action action, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Background = Brush.Parse(primary ? "#2563EB" : "#EFF4FA"),
            Foreground = Brush.Parse(primary ? "#FFFFFF" : "#1E293B"),
            BorderBrush = Brush.Parse(primary ? "#3B82F6" : "#CBD5E1"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 6),
            Margin = new Thickness(0)
        };
        button.Click += (_, _) => action();
        return button;
    }

    private static Control CreateCaptionedControl(string caption, Control control, double width)
    {
        control.Width = width;
        control.Height = 34;
        return new StackPanel
        {
            Spacing = 3,
            Children = { MakeText(caption), control }
        };
    }
}
