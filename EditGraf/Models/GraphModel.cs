namespace EditGraf.Models;

public sealed class GraphModel
{
    public bool IsDirected { get; set; } = true;
    public List<GraphNode> Nodes { get; set; } = [];
    public List<GraphEdge> Edges { get; set; } = [];
}
