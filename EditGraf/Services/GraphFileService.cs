using System.Globalization;
using System.Text;
using System.Text.Json;
using EditGraf.Models;

namespace EditGraf.Services;

public sealed class GraphFileService
{
    private const char MatrixDelimiter = ';';
    private const string LegacyCsvFormatName = "EditGraf adjacency v1";
    private const string SymmetricCsvFormatName = "EditGraf adjacency v2";
    private const string CsvFormatName = "EditGraf adjacency v3";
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
        var header = new List<string> { "id", "label", "x", "y" };
        header.AddRange(graph.Nodes.Select(node => node.Id.ToString("D")));
        rows.Add(header);

        var values = new Dictionary<(Guid Source, Guid Target), string>();
        foreach (var edge in graph.Edges)
        {
            var value = $"{FormatNumber(edge.Weight)}/{FormatNumber(edge.Capacity)}/{FormatNumber(edge.Flow)}";
            values.Add((edge.SourceId, edge.TargetId), value);
        }

        foreach (var node in graph.Nodes)
        {
            var row = new List<string> { node.Id.ToString("D"), node.Label, FormatNumber(node.X), FormatNumber(node.Y) };
            row.AddRange(graph.Nodes.Select(target =>
                values.GetValueOrDefault((node.Id, target.Id), "")));
            rows.Add(row);
        }

        return string.Join("\r\n", rows.Select(row => EncodeCsvRecord(row, ','))) + "\r\n";
    }

    public string ExportMatrixCsv(GraphModel graph, bool incidence)
    {
        ValidateGraph(graph);
        var matrix = GraphMatrix.Create(graph, incidence, showMetrics: true);
        var title = EncodeCsvRecord([incidence ? "Матрица инцидентности" : "Матрица смежности",
            graph.IsDirected ? "Ориентированный" : "Неориентированный"], MatrixDelimiter);
        // Brackets keep values like 1/2 as text when Excel opens the CSV.
        var records = matrix.Records().Select((row, index) => EncodeCsvRecord(
            index == 0 ? row : row.Select((cell, column) => column > 0 && cell != "0" ? $"[{cell}]" : cell),
            MatrixDelimiter));
        return title + "\r\n" + string.Join("\r\n", records) + "\r\n";
    }

    public GraphModel ImportAdjacencyCsv(string csv)
    {
        ArgumentNullException.ThrowIfNull(csv);
        csv = csv.TrimStart('\uFEFF', '\r', '\n');
        var format = new[] { CsvFormatName, SymmetricCsvFormatName, LegacyCsvFormatName }
            .FirstOrDefault(name => HasCsvHeader(csv, name));
        if (format is null)
        {
            return ImportReadableMatrix(csv);
        }

        var rows = ParseCsv(csv);
        if (rows.Count < 2 || rows[0].Count != 2 || rows[0][0] != format)
        {
            throw new InvalidDataException("The CSV header is invalid.");
        }

        var isDirected = rows[0][1] switch
        {
            "directed" => true,
            "undirected" => false,
            _ => throw new InvalidDataException("The CSV graph direction is invalid.")
        };

        var header = rows[1];
        var hasCoordinates = format != LegacyCsvFormatName;
        var firstCell = hasCoordinates ? 4 : 2;
        if (header.Count < firstCell || header[0] != "id" || header[1] != "label"
            || hasCoordinates && (header[2] != "x" || header[3] != "y"))
        {
            throw new InvalidDataException("The CSV adjacency header is invalid.");
        }

        var nodeIds = header.Skip(firstCell).Select(ParseId).ToList();
        if (rows.Count != nodeIds.Count + 2 || rows.Skip(2).Any(row => row.Count != header.Count))
        {
            throw new InvalidDataException("The CSV adjacency matrix dimensions are invalid.");
        }

        var nodes = new List<GraphNode>(nodeIds.Count);
        var matrix = new EdgeValues?[nodeIds.Count, nodeIds.Count];
        for (var rowIndex = 0; rowIndex < nodeIds.Count; rowIndex++)
        {
            var row = rows[rowIndex + 2];
            var rowId = ParseId(row[0]);
            if (rowId != nodeIds[rowIndex])
            {
                throw new InvalidDataException("The CSV row IDs must match the column IDs in order.");
            }

            nodes.Add(new GraphNode
            {
                Id = rowId,
                Label = row[1],
                X = hasCoordinates ? ParseNumber(row[2]) : 0,
                Y = hasCoordinates ? ParseNumber(row[3]) : 0
            });
            for (var columnIndex = 0; columnIndex < nodeIds.Count; columnIndex++)
            {
                var cell = row[columnIndex + firstCell];
                if (cell.Length != 0)
                {
                    matrix[rowIndex, columnIndex] = hasCoordinates
                        ? ParseEdgeValues(cell)
                        : new EdgeValues(ParseNumber(cell));
                }
            }
        }

        return BuildGraph(nodes, matrix, isDirected, preserveEndpoints: format == CsvFormatName);
    }

    private static bool HasCsvHeader(string csv, string format) =>
        csv.StartsWith(format + ",", StringComparison.Ordinal)
        || csv.StartsWith($"\"{format}\",", StringComparison.Ordinal);

    private static string FormatNumber(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static double ParseNumber(string text)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value))
        {
            return value;
        }

        throw new InvalidDataException("The CSV contains an invalid number.");
    }

    private static EdgeValues ParseEdgeValues(string cell)
    {
        var fields = cell.Split('/');
        if (fields.Length != 3)
        {
            throw new InvalidDataException("The CSV edge must contain weight, capacity, and flow.");
        }

        return new EdgeValues(ParseNumber(fields[0]), ParseNumber(fields[1]), ParseNumber(fields[2]));
    }

    private readonly record struct EdgeValues(double Weight, double Capacity = 1, double Flow = 0);

    private static GraphModel ImportReadableMatrix(string csv)
    {
        var delimiter = DetectMatrixDelimiter(csv);
        var rows = ParseCsv(csv, delimiter)
            .Where(row => row.Count != 1 || row[0].Length != 0)
            .ToList();
        if (rows.Count == 0)
            throw new InvalidDataException("Пустая матрица.");

        bool? directed = null;
        var incidence = false;
        var titled = rows[0][0] is "Матрица инцидентности" or "Матрица смежности";
        if (titled)
        {
            incidence = rows[0][0] == "Матрица инцидентности";
            directed = rows[0].ElementAtOrDefault(1) switch
            {
                "Ориентированный" => true,
                "Неориентированный" => false,
                _ => throw new InvalidDataException("Не указан тип графа.")
            };
            rows.RemoveAt(0);
        }

        var labelled = rows.Count > 0 && (rows[0][0] is "Вершина" or "" || titled);
        var columns = labelled ? rows[0].Skip(1).ToArray() : [];
        if (labelled)
            rows.RemoveAt(0);
        if (rows.Any(row => row.Count != (labelled ? columns.Length + 1 : rows.Count)))
            throw new InvalidDataException("Размеры матрицы не совпадают.");
        var nodes = rows.Select((row, i) => new GraphNode { Label = labelled ? row[0] : $"V{i + 1}" }).ToList();
        if (!titled && labelled)
            incidence = !columns.SequenceEqual(nodes.Select(node => node.Label))
                && columns.Any(label => label.Contains('→') || label.Contains('—'));
        if (incidence)
            return ImportIncidence(rows, columns, nodes, directed ?? columns.Any(label => label.Contains('→')), delimiter);
        if (labelled && !columns.SequenceEqual(nodes.Select(node => node.Label)))
            throw new InvalidDataException("Метки строк и столбцов матрицы смежности должны совпадать.");

        var matrix = new EdgeValues?[rows.Count, rows.Count];
        for (var row = 0; row < rows.Count; row++)
        {
            for (var column = 0; column < rows.Count; column++)
            {
                var cell = ReadMatrixCell(rows[row][column + (labelled ? 1 : 0)]);
                if (cell is not ("" or "—" or "0"))
                    matrix[row, column] = ParseMetric(cell, delimiter);
            }
        }

        return BuildGraph(nodes, matrix, directed ?? !IsSymmetric(matrix));
    }

    private static char DetectMatrixDelimiter(string csv)
    {
        var quoted = false;
        foreach (var character in csv)
        {
            if (character == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted)
            {
                if (character == MatrixDelimiter)
                    return MatrixDelimiter;
                if (character is '\r' or '\n')
                    break;
            }
        }

        return ',';
    }

    private static EdgeValues ParseMetric(string cell, char delimiter)
    {
        if (delimiter == ';')
            cell = cell.Replace(',', '.');
        var parts = cell.Split('/');
        return parts.Length switch
        {
            1 => new EdgeValues(ParseNumber(parts[0])),
            2 => new EdgeValues(ParseNumber(parts[0]), ParseNumber(parts[1])),
            _ => throw new InvalidDataException("Ожидается вес или вес/пропускная способность.")
        };
    }

    private static GraphModel ImportIncidence(List<List<string>> rows, string[] columns,
        List<GraphNode> nodes, bool directed, char delimiter)
    {
        var graph = new GraphModel { Nodes = nodes, IsDirected = directed };
        for (var col = 0; col < columns.Length; col++)
        {
            var entries = rows.Select((row, i) => (Node: nodes[i], Cell: ReadMatrixCell(row[col + 1])))
                .Where(entry => entry.Cell is not ("" or "0" or "—")).ToArray();
            if (entries.Length is < 1 or > 2)
                throw new InvalidDataException("У ребра должно быть один или два конца.");

            var (source, first) = entries[0];
            var (target, last) = entries[^1];
            if (directed)
            {
                if (entries.Length == 1)
                {
                    var ends = first.Split('|', StringSplitOptions.TrimEntries);
                    if (ends.Length != 2)
                        throw new InvalidDataException("У петли должны быть указаны оба знака.");
                    (first, last) = (ends[0], ends[1]);
                }
                else if (last == OutgoingCell(first))
                {
                    (source, target) = (target, source);
                    (first, last) = (last, first);
                }
                if (first != OutgoingCell(last))
                    throw new InvalidDataException("Знаки или параметры концов дуги не совпадают.");
            }
            else if (ParseMetric(first, delimiter) != ParseMetric(last, delimiter))
                throw new InvalidDataException("Параметры на концах ребра не совпадают.");

            var metric = ParseMetric(last, delimiter);
            graph.Edges.Add(new GraphEdge { SourceId = source.Id, TargetId = target.Id,
                Weight = metric.Weight, Capacity = metric.Capacity });
        }
        ValidateGraph(graph);
        return graph;
    }

    private static string OutgoingCell(string value) =>
        value.StartsWith('-') ? $"-({value})" : $"-{value}";

    private static string ReadMatrixCell(string field)
    {
        var value = field.Trim();
        return value.StartsWith('[') && value.EndsWith(']') ? value[1..^1].Trim() : value;
    }

    private static bool IsSymmetric(EdgeValues?[,] matrix)
    {
        for (var row = 0; row < matrix.GetLength(0); row++)
        {
            for (var column = row + 1; column < matrix.GetLength(1); column++)
            {
                if (matrix[row, column] != matrix[column, row])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static GraphModel BuildGraph(
        List<GraphNode> nodes, EdgeValues?[,] matrix, bool isDirected, bool preserveEndpoints = false)
    {
        var symmetricStorage = !isDirected && !preserveEndpoints;
        if (symmetricStorage && !IsSymmetric(matrix))
        {
            throw new InvalidDataException("An undirected CSV adjacency matrix must be symmetric.");
        }

        var edges = new List<GraphEdge>();
        for (var row = 0; row < nodes.Count; row++)
        {
            var firstColumn = symmetricStorage ? row : 0;
            for (var column = firstColumn; column < nodes.Count; column++)
            {
                if (matrix[row, column] is { } edge)
                {
                    edges.Add(new GraphEdge
                    {
                        SourceId = nodes[row].Id,
                        TargetId = nodes[column].Id,
                        Weight = edge.Weight,
                        Capacity = edge.Capacity,
                        Flow = edge.Flow
                    });
                }
            }
        }

        var graph = new GraphModel { IsDirected = isDirected || preserveEndpoints, Nodes = nodes, Edges = edges };
        ValidateGraph(graph);
        graph.ChangeDirection(isDirected);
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

    private static string EncodeCsvRecord(IEnumerable<string> fields, char delimiter) =>
        string.Join(delimiter, fields.Select(field => EncodeCsvField(field, delimiter)));

    private static string EncodeCsvField(string field, char delimiter)
    {
        if (field.IndexOfAny([delimiter, '"', '\r', '\n']) < 0)
        {
            return field;
        }

        return $"\"{field.Replace("\"", "\"\"")}\"";
    }

    private static List<List<string>> ParseCsv(string csv, char delimiter = ',')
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

            if (afterQuote && character != delimiter && character != '\r' && character != '\n')
            {
                throw new InvalidDataException("The CSV contains characters after a quoted field.");
            }

            if (character == '"' && field.Length == 0 && !afterQuote)
            {
                inQuotes = true;
            }
            else if (character == delimiter)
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
