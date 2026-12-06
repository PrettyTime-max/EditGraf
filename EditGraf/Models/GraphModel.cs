namespace EditGraf.Models;

public sealed class GraphModel
{
    public bool IsDirected { get; set; } = true;
    public List<GraphNode> Nodes { get; set; } = [];
    public List<GraphEdge> Edges { get; set; } = [];

    // Keep the opposite arc while its connection is displayed as a single undirected edge.
    private readonly Dictionary<Guid, GraphEdge> _oppositeArcs = [];

    public void ChangeDirection(bool directed)
    {
        if (directed == IsDirected)
            return;

        if (directed)
        {
            var restored = Edges.Where(edge => _oppositeArcs.ContainsKey(edge.Id))
                .Select(edge => _oppositeArcs[edge.Id]).ToList();
            Edges.AddRange(restored);
            _oppositeArcs.Clear();
        }
        else
        {
            var connections = new Dictionary<(Guid, Guid), GraphEdge>();
            foreach (var edge in Edges.OrderBy(edge => edge.Weight))
            {
                var pair = edge.SourceId.CompareTo(edge.TargetId) <= 0
                    ? (edge.SourceId, edge.TargetId) : (edge.TargetId, edge.SourceId);
                if (!connections.TryAdd(pair, edge))
                    _oppositeArcs.Add(connections[pair].Id, edge);
            }
            Edges = connections.Values.ToList();
        }
        IsDirected = directed;
    }
}
