using EditGraf.Models;
using EditGraf.Services;

namespace EditGraf.Tests;

public sealed class GraphFileServiceTests
{
    private readonly GraphFileService _files = new();

    [Fact]
    public void JsonRoundTrip_PreservesGraphDataAndIsolatedNodes()
    {
        var graph = new GraphModel
        {
            IsDirected = false,
            Nodes =
            [
                new GraphNode { Label = "First, \"quoted\"", X = 12.5, Y = -4 },
                new GraphNode { Label = "Second" },
                new GraphNode { Label = "Isolated" }
            ],
            Edges =
            [
                new GraphEdge
                {
                    SourceId = Guid.Empty,
                    TargetId = Guid.Empty,
                    Weight = 0,
                    Capacity = 3,
                    Flow = 1
                }
            ]
        };
        graph.Edges[0].SourceId = graph.Nodes[0].Id;
        graph.Edges[0].TargetId = graph.Nodes[1].Id;

        var loaded = _files.DeserializeJson(_files.SerializeJson(graph));

        Assert.Equal(graph.IsDirected, loaded.IsDirected);
        Assert.Equal(graph.Nodes.Select(node => node.Id), loaded.Nodes.Select(node => node.Id));
        Assert.Equal(graph.Nodes.Select(node => node.Label), loaded.Nodes.Select(node => node.Label));
        Assert.Equal(graph.Edges[0].Weight, loaded.Edges[0].Weight);
        Assert.Equal(graph.Edges[0].Capacity, loaded.Edges[0].Capacity);
        Assert.Equal(graph.Edges[0].Flow, loaded.Edges[0].Flow);
    }

    [Fact]
    public void AdjacencyCsvRoundTrip_PreservesIsolatedNodesZeroWeightsAndQuotedLabels()
    {
        var graph = new GraphModel
        {
            Nodes =
            [
                new GraphNode { Label = "First, \"quoted\"\nnode" },
                new GraphNode { Label = "Second" },
                new GraphNode { Label = "Isolated" }
            ],
            Edges =
            [
                new GraphEdge
                {
                    SourceId = Guid.Empty,
                    TargetId = Guid.Empty,
                    Weight = 0
                }
            ]
        };
        graph.Edges[0].SourceId = graph.Nodes[0].Id;
        graph.Edges[0].TargetId = graph.Nodes[1].Id;

        var loaded = _files.ImportAdjacencyCsv(_files.ExportAdjacencyCsv(graph));

        Assert.True(loaded.IsDirected);
        Assert.Equal(graph.Nodes.Select(node => node.Id), loaded.Nodes.Select(node => node.Id));
        Assert.Equal(graph.Nodes.Select(node => node.Label), loaded.Nodes.Select(node => node.Label));
        Assert.Equal(0d, loaded.Edges.Single().Weight);
        Assert.DoesNotContain(
            loaded.Edges,
            edge => edge.SourceId == graph.Nodes[2].Id || edge.TargetId == graph.Nodes[2].Id);
    }

    [Fact]
    public void MatrixImport_RejectsNegativeWeightButAcceptsIncidenceDirectionSign()
    {
        const string adjacency = "Матрица смежности;Ориентированный\nВершина;A;B\nA;0;[-2/3]\nB;0;0";
        const string incidence = "Матрица инцидентности;Ориентированный\nВершина;A→B\nA;[-2/3]\nB;[2/3]";

        Assert.Throws<InvalidDataException>(() => _files.ImportAdjacencyCsv(adjacency));
        var graph = _files.ImportAdjacencyCsv(incidence);
        var edge = Assert.Single(graph.Edges);
        Assert.Equal(2d, edge.Weight);
        Assert.Equal(graph.Nodes[0].Id, edge.SourceId);
    }

    [Fact]
    public void CsvImport_RejectsNegativeFlowOnTheHiddenReturnArc()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var csv = $"EditGraf adjacency v3,undirected\nid,label,x,y,{a},{b}\n{a},A,0,0,,1/3/0\n{b},B,0,0,2/3/-1,";

        Assert.Throws<InvalidDataException>(() => _files.ImportAdjacencyCsv(csv));
    }

    [Fact]
    public void AdjacencyCsvImport_RejectsAsymmetricUndirectedMatrix()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var csv = string.Join(
            "\r\n",
            "EditGraf adjacency v1,undirected",
            $"id,label,{first:D},{second:D}",
            $"{first:D},A,,1",
            $"{second:D},B,,");

        Assert.Throws<InvalidDataException>(() => _files.ImportAdjacencyCsv(csv));
    }
}
