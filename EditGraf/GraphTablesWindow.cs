using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using EditGraf.Models;

namespace EditGraf;

public sealed class GraphTablesWindow : Window
{
    private readonly TabControl _tabs = new();
    private readonly ScrollViewer _adjacencyViewer = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly ScrollViewer _incidenceViewer = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private GraphModel _graph;

    public GraphTablesWindow(GraphModel graph)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        Title = "Таблицы графа — EditGraf";
        Width = 780;
        Height = 560;
        MinWidth = 520;
        MinHeight = 360;
        Background = Brush.Parse("#F3F6FB");

        _tabs.Margin = new Thickness(10);
        _tabs.Items.Add(new TabItem { Header = "Смежность", Content = _adjacencyViewer });
        _tabs.Items.Add(new TabItem { Header = "Инцидентность", Content = _incidenceViewer });
        Content = _tabs;
        UpdateGraph(graph);
    }

    public void UpdateGraph(GraphModel graph)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        var selectedTab = Math.Clamp(_tabs.SelectedIndex, 0, 1);
        _adjacencyViewer.Content = BuildAdjacencyMatrix();
        _incidenceViewer.Content = BuildIncidenceMatrix();
        _tabs.SelectedIndex = selectedTab;
    }

    private Control BuildAdjacencyMatrix()
    {
        var nodes = _graph.Nodes;
        var matrix = new Grid { ShowGridLines = true };
        matrix.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        matrix.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var column = 0; column < nodes.Count; column++)
        {
            matrix.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(78)));
        }

        for (var row = 0; row < nodes.Count; row++)
        {
            matrix.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        AddMatrixCell(matrix, 0, 0, "Вершина", header: true);
        for (var column = 0; column < nodes.Count; column++)
        {
            AddMatrixCell(matrix, column + 1, 0, nodes[column].Label, header: true);
        }

        for (var row = 0; row < nodes.Count; row++)
        {
            AddMatrixCell(matrix, 0, row + 1, nodes[row].Label, header: true);
            for (var column = 0; column < nodes.Count; column++)
            {
                var edge = _graph.Edges.FirstOrDefault(item =>
                    item.SourceId == nodes[row].Id && item.TargetId == nodes[column].Id
                    || !_graph.IsDirected && item.SourceId == nodes[column].Id && item.TargetId == nodes[row].Id);
                AddMatrixCell(
                    matrix,
                    column + 1,
                    row + 1,
                    edge is null ? "—" : edge.Weight.ToString("0.##", CultureInfo.CurrentCulture));
            }
        }

        return matrix;
    }

    private Control BuildIncidenceMatrix()
    {
        var nodes = _graph.Nodes;
        var edges = _graph.Edges;
        var matrix = new Grid { ShowGridLines = true };
        matrix.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        matrix.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var column = 0; column < edges.Count; column++)
        {
            matrix.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(88)));
        }

        for (var row = 0; row < nodes.Count; row++)
        {
            matrix.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        AddMatrixCell(matrix, 0, 0, "Вершина", header: true);
        for (var column = 0; column < edges.Count; column++)
        {
            var edge = edges[column];
            var source = nodes.FirstOrDefault(node => node.Id == edge.SourceId)?.Label ?? "?";
            var target = nodes.FirstOrDefault(node => node.Id == edge.TargetId)?.Label ?? "?";
            var arrow = _graph.IsDirected ? "→" : "—";
            AddMatrixCell(matrix, column + 1, 0, $"{source}{arrow}{target}", header: true);
        }

        for (var row = 0; row < nodes.Count; row++)
        {
            AddMatrixCell(matrix, 0, row + 1, nodes[row].Label, header: true);
            for (var column = 0; column < edges.Count; column++)
            {
                var edge = edges[column];
                var value = edge.SourceId == nodes[row].Id && edge.TargetId == nodes[row].Id
                    ? _graph.IsDirected ? 0 : 2
                    : edge.SourceId == nodes[row].Id
                        ? _graph.IsDirected ? -1 : 1
                        : edge.TargetId == nodes[row].Id ? 1 : 0;
                AddMatrixCell(matrix, column + 1, row + 1, value.ToString(CultureInfo.CurrentCulture));
            }
        }

        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(MakeText("Ориентированные: −1 у начала, +1 у конца. Петля: 0. Неориентированная петля: 2."));
        content.Children.Add(matrix);
        return content;
    }

    private static void AddMatrixCell(Grid grid, int column, int row, string text, bool header = false)
    {
        var cell = new Border
        {
            Background = header ? Brush.Parse("#E2E8F0") : Brush.Parse("#FFFFFF"),
            Padding = new Thickness(6, 5),
            Child = new TextBlock
            {
                Text = text,
                Foreground = Brush.Parse("#1E293B"),
                FontSize = 12,
                FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
            }
        };
        Grid.SetColumn(cell, column);
        Grid.SetRow(cell, row);
        grid.Children.Add(cell);
    }

    private static TextBlock MakeText(string text) => new()
    {
        Text = text,
        FontSize = 13,
        Foreground = Brush.Parse("#1E293B"),
        TextWrapping = TextWrapping.Wrap
    };
}
