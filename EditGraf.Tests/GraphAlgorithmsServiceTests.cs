using EditGraf.Models;
using EditGraf.Services;

namespace EditGraf.Tests;

public sealed class GraphAlgorithmsServiceTests
{
    private readonly GraphAlgorithmsService _algorithms = new();

    [Fact]
    public void Traverse_UsesDeterministicBreadthFirstAndDepthFirstOrder()
    {
        var graph = CreateGraph(
            ("A", "B"), ("A", "C"), ("B", "D"), ("C", "E"));

        var breadthFirst = _algorithms.Traverse(graph, Id(graph, "A"), breadthFirst: true)
            .Select(step => step.ActiveNodes.Single())
            .Select(id => Label(graph, id));
        var depthFirst = _algorithms.Traverse(graph, Id(graph, "A"), breadthFirst: false)
            .Select(step => step.ActiveNodes.Single())
            .Select(id => Label(graph, id));

        Assert.Equal(new[] { "A", "B", "C", "D", "E" }, breadthFirst);
        Assert.Equal(new[] { "A", "B", "D", "C", "E" }, depthFirst);
    }

    [Fact]
    public void Traverse_StepsHoldImmutableVisitedSnapshots()
    {
        var graph = CreateGraph(("A", "B"));
        var steps = _algorithms.Traverse(graph, Id(graph, "A"), breadthFirst: true).ToArray();

        Assert.DoesNotContain(Id(graph, "B"), steps[0].VisitedNodes);
        Assert.Contains(Id(graph, "B"), steps[1].VisitedNodes);
        Assert.Throws<NotSupportedException>(() =>
            ((ISet<Guid>)steps[0].VisitedNodes).Add(Id(graph, "B")));
    }

    [Fact]
    public void ShortestPath_SupportsZeroWeightsAndRespectsDirectedDisconnectedEdges()
    {
        var graph = CreateGraph(("A", "B", 0d), ("B", "C", 2d), ("X", "A", 1d));

        var reachable = _algorithms.ShortestPath(graph, Id(graph, "A"), Id(graph, "C"));
        var unreachable = _algorithms.ShortestPath(graph, Id(graph, "A"), Id(graph, "X"));

        Assert.Equal(2d, reachable.Value);
        Assert.Equal(new[] { "A", "B", "C" }, reachable.Path.Select(id => Label(graph, id)));
        Assert.True(double.IsPositiveInfinity(reachable.Steps[0].Distances![Id(graph, "B")]));
        Assert.Equal(Edge(graph, "A", "B").Id, Assert.Single(reachable.Steps[1].ActiveEdges));
        Assert.Equal(0d, reachable.Steps[1].Distances![Id(graph, "B")]);
        Assert.Empty(unreachable.Path);
        Assert.True(double.IsPositiveInfinity(unreachable.Value));
    }

    [Fact]
    public void ShortestPath_ShowsEachExaminedEdgeIncludingRejectedAlternatives()
    {
        var graph = CreateGraph(("A", "B", 1d), ("A", "C", 4d), ("A", "D", 8d),
            ("B", "A", 1d), ("B", "C", 3d), ("B", "D", 2d), ("D", "C", 5d));
        var result = _algorithms.ShortestPath(graph, Id(graph, "A"), Id(graph, "D"));
        var checks = result.Steps.Where(step => step.ActiveEdges.Count > 0).ToArray();

        Assert.Equal(graph.Edges.Select(edge => edge.Id), checks.Select(step => Assert.Single(step.ActiveEdges)));
        Assert.Contains("уже обработана", checks[3].Description);
        Assert.Contains("той же длины", checks[4].Description);
        Assert.Equal(8d, checks[2].Distances![Id(graph, "D")]);
        Assert.Equal(3d, checks[5].Distances![Id(graph, "D")]);
        Assert.Contains("более длинный", checks[6].Description);
        Assert.Equal(4d, checks[6].Distances![Id(graph, "C")]);
        Assert.Equal(new[] { "A", "B", "D" }, result.Path.Select(id => Label(graph, id)));
        Assert.Empty(result.Steps[^1].ActiveEdges);
    }

    [Fact]
    public void ShortestPath_RejectsNegativeWeights()
    {
        var graph = CreateGraph(("A", "B", -1d));

        Assert.Throws<ArgumentException>(() =>
            _algorithms.ShortestPath(graph, Id(graph, "A"), Id(graph, "B")));
    }

    [Fact]
    public void MaximumFlow_UsesResidualReverseEdgesToRerouteFlow()
    {
        var graph = CreateGraph(
            ("s", "a", 1d),
            ("s", "b", 1d),
            ("a", "c", 1d),
            ("a", "d", 1d),
            ("b", "c", 1d),
            ("c", "t", 1d),
            ("d", "t", 1d));

        var result = _algorithms.MaximumFlow(graph, Id(graph, "s"), Id(graph, "t"));

        Assert.Equal(2d, result.Value);
        Assert.Equal(0d, Edge(graph, "a", "c").Flow);
        Assert.Equal(1d, Edge(graph, "b", "c").Flow);
        Assert.Equal(1d, Edge(graph, "a", "d").Flow);
        Assert.All(result.Steps[0].EdgeFlows!.Values, flow => Assert.Equal(0d, flow));
        var firstAugmentation = result.Steps[1].EdgeFlows!;
        var rerouting = Assert.Single(
            result.Steps,
            step => step.Description.Contains("обратная остаточная дуга", StringComparison.Ordinal));
        Assert.Equal(1d, firstAugmentation[Edge(graph, "a", "c").Id]);
        Assert.Equal(0d, rerouting.EdgeFlows![Edge(graph, "a", "c").Id]);
    }

    [Fact]
    public void MaximumFlow_ReturnsZeroWhenSourceAndSinkCoincideEvenWithSelfLoop()
    {
        var graph = CreateGraph(("A", "A", 5d));
        graph.Edges.Single().Flow = 3;

        var result = _algorithms.MaximumFlow(graph, Id(graph, "A"), Id(graph, "A"));

        Assert.Equal(0d, result.Value);
        Assert.Equal(0d, graph.Edges.Single().Flow);
        Assert.Equal("Максимальный поток: 0.", result.Summary);
    }

    [Fact]
    public void MinimumSpanningTree_StopsOnLastConnectingEdge()
    {
        var graph = CreateGraph(false, ("A", "B", 3d), ("B", "C", 1d), ("A", "C", 4d));

        var result = _algorithms.MinimumSpanningTree(graph);

        Assert.Equal(new[] { Edge(graph, "B", "C").Id, Edge(graph, "A", "B").Id },
            result.Steps.Select(step => Assert.Single(step.ActiveEdges)));
        Assert.Equal(4d, result.Value);
    }

    [Fact]
    public void MinimumSpanningTree_SingleVertexSkipsItsLoop()
    {
        var graph = CreateGraph(false, ("A", "A", 2d));

        var result = _algorithms.MinimumSpanningTree(graph);

        Assert.Empty(Assert.Single(result.Steps).ActiveEdges);
        Assert.Equal(0d, result.Value);
    }

    [Fact]
    public void MinimumSpanningTree_ReturnsForestForDisconnectedUndirectedGraph()
    {
        var graph = CreateGraph(
            isDirected: false,
            ("A", "B", 3d),
            ("B", "C", 1d),
            ("A", "C", 4d));
        graph.Nodes.Add(new GraphNode { Label = "D" });

        var result = _algorithms.MinimumSpanningTree(graph);

        Assert.Equal(4d, result.Value);
        Assert.Equal(2, result.Steps.Last().SelectedEdges.Count);
        Assert.Contains("остовный лес", result.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Prim_StartsAtChosenVertexAndShowsThePriorityQueue()
    {
        var graph = CreateGraph(false, ("A", "B", 3d), ("A", "C", 2d), ("B", "C", 1d));
        var startId = Id(graph, "C");

        var result = _algorithms.Prim(graph, startId);

        Assert.Equal(startId, Assert.Single(result.Steps[0].ActiveNodes));
        Assert.EndsWith("C — B (вес 1), C — A (вес 2).", result.Steps[0].Frontier);
        Assert.Equal(Edge(graph, "B", "C").Id, Assert.Single(result.Steps[1].ActiveEdges));
        Assert.EndsWith("C — A (вес 2), B — A (вес 3).", result.Steps[1].Frontier);
        Assert.Contains("минимальный вес", result.Steps[1].Details);
        Assert.Contains("замкнуло бы цикл", result.Steps[^1].Details);
        Assert.EndsWith("пусто.", result.Steps[^1].Frontier);
        Assert.Equal(3d, result.Value);
    }

    private static GraphModel CreateGraph(params (string Source, string Target)[] edges) =>
        CreateGraph(isDirected: true, edges.Select(edge => (edge.Source, edge.Target, 1d)).ToArray());

    private static GraphModel CreateGraph(params (string Source, string Target, double Weight)[] edges) =>
        CreateGraph(isDirected: true, edges);

    private static GraphModel CreateGraph(
        bool isDirected,
        params (string Source, string Target, double Weight)[] edges)
    {
        var labels = edges.SelectMany(edge => new[] { edge.Source, edge.Target }).Distinct().ToList();
        if (labels.Count == 0)
        {
            labels.Add("A");
        }

        var nodes = labels.Select(label => new GraphNode { Label = label }).ToList();
        var ids = nodes.ToDictionary(node => node.Label, node => node.Id);
        return new GraphModel
        {
            IsDirected = isDirected,
            Nodes = nodes,
            Edges = edges.Select(edge => new GraphEdge
            {
                SourceId = ids[edge.Source],
                TargetId = ids[edge.Target],
                Weight = edge.Weight,
                Capacity = edge.Weight
            }).ToList()
        };
    }

    private static Guid Id(GraphModel graph, string label) =>
        graph.Nodes.Single(node => node.Label == label).Id;

    private static string Label(GraphModel graph, Guid id) =>
        graph.Nodes.Single(node => node.Id == id).Label;

    private static GraphEdge Edge(GraphModel graph, string source, string target) =>
        graph.Edges.Single(edge => edge.SourceId == Id(graph, source) && edge.TargetId == Id(graph, target));
}
