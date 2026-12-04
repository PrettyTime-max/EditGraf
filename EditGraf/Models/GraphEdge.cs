namespace EditGraf.Models;

public sealed class GraphEdge
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public Guid TargetId { get; set; }
    public double Weight { get; set; } = 1;
    public double Capacity { get; set; } = 1;
    public double Flow { get; set; }
}
