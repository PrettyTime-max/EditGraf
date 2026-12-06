using System.Globalization;
using EditGraf.Models;

namespace EditGraf.Services;

internal sealed record GraphMatrix(string[] Rows, string[] Columns, string[,] Cells)
{
    public static GraphMatrix Create(GraphModel graph, bool incidence, bool showMetrics)
    {
        var nodes = graph.Nodes;
        var labels = nodes.Select(node => node.Label).ToArray();
        var indices = nodes.Select((node, index) => (node.Id, index))
            .ToDictionary(item => item.Id, item => item.index);
        var columns = incidence ? new string[graph.Edges.Count] : labels;
        var cells = new string[nodes.Count, columns.Length];
        for (var row = 0; row < nodes.Count; row++)
        {
            for (var column = 0; column < columns.Length; column++)
            {
                cells[row, column] = "0";
            }
        }

        for (var index = 0; index < graph.Edges.Count; index++)
        {
            var edge = graph.Edges[index];
            var source = indices[edge.SourceId];
            var target = indices[edge.TargetId];
            var weight = edge.Weight.ToString("R", CultureInfo.InvariantCulture);
            var capacity = edge.Capacity.ToString("R", CultureInfo.InvariantCulture);
            var value = showMetrics ? $"{weight}/{capacity}" : "1";
            // Parentheses distinguish arc direction from the sign of a negative weight.
            var outgoing = value.StartsWith('-') ? $"-({value})" : $"-{value}";
            if (incidence)
            {
                var separator = graph.IsDirected ? "→" : "—";
                columns[index] = $"{labels[source]}{separator}{labels[target]}";
                if (source == target && graph.IsDirected)
                {
                    cells[source, index] = $"{outgoing} | {value}";
                }
                else
                {
                    cells[source, index] = graph.IsDirected ? outgoing : value;
                    cells[target, index] = value;
                }
            }
            else if (graph.IsDirected)
            {
                cells[source, target] = value;
            }
            else
            {
                cells[source, target] = value;
                cells[target, source] = value;
            }
        }

        return new GraphMatrix(labels, columns, cells);
    }

    public IEnumerable<IEnumerable<string>> Records()
    {
        yield return Columns.Prepend("Вершина");
        for (var row = 0; row < Rows.Length; row++)
        {
            var rowIndex = row;
            yield return Enumerable.Range(0, Columns.Length)
                .Select(column => Cells[rowIndex, column]).Prepend(Rows[rowIndex]);
        }
    }
}
