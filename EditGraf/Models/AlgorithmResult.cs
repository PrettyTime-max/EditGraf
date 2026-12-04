namespace EditGraf.Models;

public sealed record AlgorithmResult(
    IReadOnlyList<AlgorithmStep> Steps,
    string Summary,
    IReadOnlyList<Guid> Path,
    double Value);
