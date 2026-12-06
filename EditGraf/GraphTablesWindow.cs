using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using EditGraf.Models;
using EditGraf.Services;

namespace EditGraf;

public sealed class GraphTablesWindow : Window
{
    private readonly ScrollViewer _adjacencyView = CreateMatrixView();
    private readonly ScrollViewer _incidenceView = CreateMatrixView();
    private readonly TabControl _tabs = new();
    private readonly ComboBox _displayMode = new()
    {
        ItemsSource = new[] { "Обычная матрица", "Вес / пропускная способность" },
        SelectedIndex = 0
    };
    private GraphModel _graph;

    public bool IsIncidenceSelected => _tabs.SelectedIndex == 1;

    public GraphTablesWindow(GraphModel graph, Action<GraphTablesWindow> export)
    {
        _graph = graph;
        Title = "Таблицы графа — EditGraf";
        Width = 780;
        Height = 560;
        MinWidth = 520;
        MinHeight = 360;
        Background = Brush.Parse("#F3F6FB");

        var exportButton = new Button { Content = "Экспорт CSV" };
        exportButton.Click += (_, _) => export(this);
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { _displayMode, exportButton }
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(10), RowSpacing = 8 };
        grid.Children.Add(toolbar);
        _tabs.Items.Add(new TabItem { Header = "Смежность", Content = _adjacencyView });
        _tabs.Items.Add(new TabItem { Header = "Инцидентность", Content = _incidenceView });
        _tabs.SelectedIndex = 0;
        Grid.SetRow(_tabs, 1);
        grid.Children.Add(_tabs);
        Content = grid;

        _tabs.SelectionChanged += (_, _) => RefreshMatrix();
        _displayMode.SelectionChanged += (_, _) => RefreshMatrix();
        RefreshMatrix();
    }

    public void UpdateGraph(GraphModel graph)
    {
        _graph = graph;
        RefreshMatrix();
    }

    private void RefreshMatrix()
    {
        var data = GraphMatrix.Create(_graph, IsIncidenceSelected, _displayMode.SelectedIndex == 1);
        var matrix = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        for (var column = 0; column <= data.Columns.Length; column++)
        {
            matrix.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { MinWidth = 70 });
        }
        for (var row = 0; row <= data.Rows.Length; row++)
        {
            matrix.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        AddCell(matrix, 0, 0, "Вершина", header: true);
        for (var column = 0; column < data.Columns.Length; column++)
        {
            AddCell(matrix, column + 1, 0, data.Columns[column], header: true);
        }
        for (var row = 0; row < data.Rows.Length; row++)
        {
            AddCell(matrix, 0, row + 1, data.Rows[row], header: true);
            for (var column = 0; column < data.Columns.Length; column++)
            {
                AddCell(matrix, column + 1, row + 1, data.Cells[row, column]);
            }
        }

        var view = IsIncidenceSelected ? _incidenceView : _adjacencyView;
        view.Content = matrix;
    }

    private static ScrollViewer CreateMatrixView() => new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static void AddCell(Grid grid, int column, int row, string text, bool header = false)
    {
        var cell = new Border
        {
            Background = Brush.Parse(header ? "#E2E8F0" : "#FFFFFF"),
            BorderBrush = Brush.Parse("#CBD5E1"),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(8, 5),
            Child = new TextBlock
            {
                Text = text,
                Foreground = Brush.Parse("#1E293B"),
                FontSize = 12,
                FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        Grid.SetColumn(cell, column);
        Grid.SetRow(cell, row);
        grid.Children.Add(cell);
    }
}
