using EditGraf.Models;
using EditGraf.Services;

namespace EditGraf.Tests;

public sealed class GraphLayoutServiceTests
{
    [Fact]
    public void Apply_UsesMsaglToSetDistinctCanvasPositions()
    {
        var nodes = new[]
        {
            new GraphNode { Label = "A" },
            new GraphNode { Label = "B" },
            new GraphNode { Label = "C" },
            new GraphNode { Label = "D" }
        };
        var graph = new GraphModel
        {
            Nodes = nodes.ToList(),
            Edges =
            [
                new GraphEdge { SourceId = nodes[0].Id, TargetId = nodes[1].Id },
                new GraphEdge { SourceId = nodes[1].Id, TargetId = nodes[2].Id },
                new GraphEdge { SourceId = nodes[2].Id, TargetId = nodes[3].Id }
            ]
        };
        var layout = new GraphLayoutService();

        layout.Apply(graph, 520, 400);

        Assert.All(graph.Nodes, node =>
        {
            Assert.InRange(node.X, 0, 520);
            Assert.InRange(node.Y, 0, 400);
        });
        Assert.True(graph.Nodes.Select(node => (node.X, node.Y)).Distinct().Count() > 1);
    }
}
