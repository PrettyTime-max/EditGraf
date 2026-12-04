namespace EditGraf.Models;

public sealed class GraphNode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Label { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }

    public override string ToString() => Label;
}
