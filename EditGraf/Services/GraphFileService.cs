using System.Globalization;
using System.Text;
using System.Text.Json;
using EditGraf.Models;

namespace EditGraf.Services;

public sealed class GraphFileService
{
    private const string CsvFormatName = "EditGraf adjacency v1";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string SerializeJson(GraphModel graph)
    {
        ValidateGraph(graph);
        return JsonSerializer.Serialize(graph, JsonOptions);
    }

    public GraphModel DeserializeJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var graph = JsonSerializer.Deserialize<GraphModel>(json, JsonOptions)
            ?? throw new InvalidDataException("The JSON document does not contain a graph.");
        ValidateGraph(graph);
        return graph;
    }

    public async Task SaveJsonAsync(
        string path,
        GraphModel graph,
        CancellationToken cancellationToken = default)
    {
        var json = SerializeJson(graph);
        await File.WriteAllTextAsync(path, json, cancellationToken);
    }

    public async Task<GraphModel> LoadJsonAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken);
        return DeserializeJson(json);
    }

    public string ExportAdjacencyCsv(GraphModel graph)
    {
        ValidateGraph(graph);
        var rows = new List<IReadOnlyList<string>>
        {
            new[] { CsvFormatName, graph.IsDirected ? "directed" : "undirected" }
        };
        var header = new List<string> { "id", "label" };
        header.AddRange(graph.Nodes.Select(node => node.Id.ToString("D")));
        rows.Add(header);

        var weights = new Dictionary<(Guid Source, Guid Target), double>();
        foreach (var edge in graph.Edges)
        {
            weights.Add((edge.SourceId, edge.TargetId), edge.Weight);
            if (!graph.IsDirected && edge.SourceId != edge.TargetId)
            {
                weights.Add((edge.TargetId, edge.SourceId), edge.Weight);
            }
        }

        foreach (var node in graph.Nodes)
        {
            var row = new List<string> { node.Id.ToString("D"), node.Label };
            row.AddRange(graph.Nodes.Select(target =>
                weights.TryGetValue((node.Id, target.Id), out var weight)
                    ? weight.ToString("R", CultureInfo.InvariantCulture)
                    : ""));
            rows.Add(row);
        }

        return string.Join("\r\n", rows.Select(EncodeCsvRecord)) + "\r\n";
    }

    public GraphModel ImportAdjacencyCsv(string csv)
    {
        ArgumentNullException.ThrowIfNull(csv);
        var rows = ParseCsv(csv);
        if (rows.Count < 2 || rows[0].Count != 2 || rows[0][0] != CsvFormatName)
        {
            throw new InvalidDataException("The CSV header is not a supported EditGraf adjacency format.");
        }

        var isDirected = rows[0][1] switch
        {
            "directed" => true,
            "undirected" => false,
            _ => throw new InvalidDataException("The CSV graph direction is invalid.")
        };

        var header = rows[1];
        if (header.Count < 2 || header[0] != "id" || header[1] != "label")
        {
            throw new InvalidDataException("The CSV adjacency header is invalid.");
        }

        var nodeIds = header.Skip(2).Select(ParseId).ToList();
        if (rows.Count != nodeIds.Count + 2 || rows.Skip(2).Any(row => row.Count != nodeIds.Count + 2))
        {
            throw new InvalidDataException("The CSV adjacency matrix dimensions are invalid.");
        }

        var nodes = new List<GraphNode>(nodeIds.Count);
        var matrix = new double?[nodeIds.Count, nodeIds.Count];
        for (var rowIndex = 0; rowIndex < nodeIds.Count; rowIndex++)
        {
            var row = rows[rowIndex + 2];
            var rowId = ParseId(row[0]);
            if (rowId != nodeIds[rowIndex])
            {
                throw new InvalidDataException("The CSV row IDs must match the column IDs in order.");
            }

            nodes.Add(new GraphNode { Id = rowId, Label = row[1] });
            for (var columnIndex = 0; columnIndex < nodeIds.Count; columnIndex++)
            {
                var value = row[columnIndex + 2];
                if (value.Length == 0)
                {
                    continue;
                }

                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight)
                    || !double.IsFinite(weight))
                {
                    throw new InvalidDataException("The CSV contains an invalid edge weight.");
                }

                matrix[rowIndex, columnIndex] = weight;
            }
        }

        if (!isDirected)
        {
            for (var row = 0; row < nodeIds.Count; row++)
            {
                for (var column = row + 1; column < nodeIds.Count; column++)
                {
                    if (matrix[row, column] != matrix[column, row])
                    {
                        throw new InvalidDataException("An undirected CSV adjacency matrix must be symmetric.");
                    }
                }
            }
        }

        var edges = new List<GraphEdge>();
        for (var row = 0; row < nodeIds.Count; row++)
        {
            var firstColumn = isDirected ? 0 : row;
            for (var column = firstColumn; column < nodeIds.Count; column++)
            {
                if (matrix[row, column] is { } weight)
                {
                    edges.Add(new GraphEdge
                    {
                        SourceId = nodeIds[row],
                        TargetId = nodeIds[column],
                        Weight = weight
                    });
                }
            }
        }

        var graph = new GraphModel { IsDirected = isDirected, Nodes = nodes, Edges = edges };
        ValidateGraph(graph);
        return graph;
    }

    private static void ValidateGraph(GraphModel graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        try
        {
            GraphAdapter.Create(graph);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("The graph structure is invalid.", exception);
        }

        foreach (var node in graph.Nodes)
        {
            if (node.Label is null || !double.IsFinite(node.X) || !double.IsFinite(node.Y))
            {
                throw new InvalidDataException("The graph contains an invalid node label or position.");
            }
        }

        foreach (var edge in graph.Edges)
        {
            if (!double.IsFinite(edge.Weight)
                || !double.IsFinite(edge.Capacity)
                || edge.Capacity < 0
                || !double.IsFinite(edge.Flow)
                || edge.Flow < 0
                || edge.Flow > edge.Capacity)
            {
                throw new InvalidDataException("The graph contains an invalid edge weight, capacity, or flow.");
            }
        }
    }

    private static string EncodeCsvRecord(IEnumerable<string> fields) =>
        string.Join(",", fields.Select(EncodeCsvField));

    private static string EncodeCsvField(string field)
    {
        if (field.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            return field;
        }

        return $"\"{field.Replace("\"", "\"\"")}\"";
    }

    private static List<List<string>> ParseCsv(string csv)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var afterQuote = false;

        for (var index = 0; index < csv.Length; index++)
        {
            var character = csv[index];
            if (inQuotes)
            {
                if (character == '"' && index + 1 < csv.Length && csv[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else if (character == '"')
                {
                    inQuotes = false;
                    afterQuote = true;
                }
                else
                {
                    field.Append(character);
                }

                continue;
            }

            if (afterQuote && character != ',' && character != '\r' && character != '\n')
            {
                throw new InvalidDataException("The CSV contains characters after a quoted field.");
            }

            if (character == '"' && field.Length == 0 && !afterQuote)
            {
                inQuotes = true;
            }
            else if (character == ',')
            {
                row.Add(field.ToString());
                field.Clear();
                afterQuote = false;
            }
            else if (character is '\r' or '\n')
            {
                if (character == '\r' && index + 1 < csv.Length && csv[index + 1] == '\n')
                {
                    index++;
                }

                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = [];
                afterQuote = false;
            }
            else
            {
                if (afterQuote)
                {
                    throw new InvalidDataException("The CSV contains characters after a quoted field.");
                }

                field.Append(character);
            }
        }

        if (inQuotes)
        {
            throw new InvalidDataException("The CSV contains an unterminated quoted field.");
        }

        if (field.Length > 0 || row.Count > 0 || afterQuote)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }

    private static Guid ParseId(string value)
    {
        if (!Guid.TryParse(value, out var id))
        {
            throw new InvalidDataException("The CSV contains an invalid node ID.");
        }

        return id;
    }
}
