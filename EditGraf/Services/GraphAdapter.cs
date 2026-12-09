using EditGraf.Models;
using QuikGraph;

namespace EditGraf.Services;

internal sealed class GraphAdapter
{
    private readonly Dictionary<Edge<Guid>, GraphEdge> _modelEdges;
    private readonly Dictionary<Guid, GraphNode> _nodes;

    private GraphAdapter(
        BidirectionalGraph<Guid, Edge<Guid>> graph,
        Dictionary<Edge<Guid>, GraphEdge> modelEdges,
        Dictionary<Guid, GraphNode> nodes)
    {
        Graph = graph;
        _modelEdges = modelEdges;
        _nodes = nodes;
    }

    public BidirectionalGraph<Guid, Edge<Guid>> Graph { get; }

    public static GraphAdapter Create(GraphModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(model.Nodes);
        ArgumentNullException.ThrowIfNull(model.Edges);

        var graph = new BidirectionalGraph<Guid, Edge<Guid>>(allowParallelEdges: false);
        var nodes = new Dictionary<Guid, GraphNode>();

        foreach (var node in model.Nodes)
        {
            if (node is null || !nodes.TryAdd(node.Id, node))
            {
                throw new ArgumentException("The graph contains a null node or duplicate node ID.", nameof(model));
            }

            graph.AddVertex(node.Id);
        }

        var modelEdges = new Dictionary<Edge<Guid>, GraphEdge>();
        var edgeIds = new HashSet<Guid>();
        var endpointPairs = new HashSet<(Guid Source, Guid Target)>();

        foreach (var modelEdge in model.Edges)
        {
            if (modelEdge is null || !edgeIds.Add(modelEdge.Id))
            {
                throw new ArgumentException("The graph contains a null edge or duplicate edge ID.", nameof(model));
            }

            if (modelEdge.Weight < 0 || modelEdge.Flow < 0)
            {
                throw new ArgumentException("Вес ребра и поток должны быть неотрицательными.", nameof(model));
            }

            if (!nodes.ContainsKey(modelEdge.SourceId) || !nodes.ContainsKey(modelEdge.TargetId))
            {
                throw new ArgumentException("An edge references a node that does not exist.", nameof(model));
            }

            var pair = model.IsDirected || modelEdge.SourceId.CompareTo(modelEdge.TargetId) <= 0
                ? (modelEdge.SourceId, modelEdge.TargetId) : (modelEdge.TargetId, modelEdge.SourceId);
            if (!endpointPairs.Add(pair))
            {
                throw new ArgumentException("The graph contains duplicate parallel edges.", nameof(model));
            }

            var forward = new Edge<Guid>(modelEdge.SourceId, modelEdge.TargetId);
            if (!graph.AddEdge(forward))
            {
                throw new ArgumentException("The graph contains duplicate edges.", nameof(model));
            }

            modelEdges.Add(forward, modelEdge);

            if (!model.IsDirected && modelEdge.SourceId != modelEdge.TargetId)
            {
                var reverse = new Edge<Guid>(modelEdge.TargetId, modelEdge.SourceId);
                graph.AddEdge(reverse);
                modelEdges.Add(reverse, modelEdge);
            }
        }

        return new GraphAdapter(graph, modelEdges, nodes);
    }

    public GraphNode GetNode(Guid id) => _nodes[id];

    public IEnumerable<(Guid TargetId, GraphEdge ModelEdge)> GetNeighbors(Guid sourceId) =>
        Graph.OutEdges(sourceId)
            .Select(edge => (edge.Target, _modelEdges[edge]))
            .OrderBy(neighbor => _nodes[neighbor.Target].Label, StringComparer.Ordinal)
            .ThenBy(neighbor => neighbor.Target);
}
