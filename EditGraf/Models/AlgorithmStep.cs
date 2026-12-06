namespace EditGraf.Models;

public sealed record AlgorithmStep(
    string Description,
    IReadOnlySet<Guid> ActiveNodes,
    IReadOnlySet<Guid> VisitedNodes,
    IReadOnlySet<Guid> ActiveEdges,
    IReadOnlySet<Guid> SelectedEdges,
    string Frontier = "",
    IReadOnlyDictionary<Guid, double>? EdgeFlows = null,
    string Details = "",
    IReadOnlyDictionary<Guid, double>? Distances = null);
