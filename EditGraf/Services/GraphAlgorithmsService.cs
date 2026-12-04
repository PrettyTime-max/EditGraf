using System.Collections.Frozen;
using System.Globalization;
using EditGraf.Models;

namespace EditGraf.Services;

public sealed class GraphAlgorithmsService
{
    public IEnumerable<AlgorithmStep> Traverse(GraphModel graph, Guid startId, bool breadthFirst)
    {
        var adapter = GraphAdapter.Create(graph);
        EnsureNodeExists(adapter, startId, nameof(startId));

        return breadthFirst
            ? BreadthFirst(adapter, startId)
            : DepthFirst(adapter, startId);
    }

    public AlgorithmResult ShortestPath(GraphModel graph, Guid startId, Guid endId)
    {
        var adapter = GraphAdapter.Create(graph);
        EnsureNodeExists(adapter, startId, nameof(startId));
        EnsureNodeExists(adapter, endId, nameof(endId));

        foreach (var edge in graph.Edges)
        {
            if (!double.IsFinite(edge.Weight) || edge.Weight < 0)
            {
                throw new ArgumentException("Dijkstra requires finite, non-negative edge weights.", nameof(graph));
            }
        }

        var distances = graph.Nodes.ToDictionary(node => node.Id, _ => double.PositiveInfinity);
        var parents = new Dictionary<Guid, (Guid NodeId, GraphEdge Edge)>();
        var visited = new HashSet<Guid>();
        var selectedEdges = new HashSet<Guid>();
        var steps = new List<AlgorithmStep>();
        var relaxations = new List<string>();
        var frontier = new PriorityQueue<Guid, (double Distance, string Label, Guid Id)>();
        distances[startId] = 0;
        frontier.Enqueue(startId, (0, adapter.GetNode(startId).Label, startId));

        while (frontier.TryDequeue(out var currentId, out var priority))
        {
            if (priority.Distance != distances[currentId] || !visited.Add(currentId))
            {
                continue;
            }

            if (parents.TryGetValue(currentId, out var parent))
            {
                selectedEdges.Add(parent.Edge.Id);
            }

            foreach (var (targetId, edge) in adapter.GetNeighbors(currentId))
            {
                if (visited.Contains(targetId))
                {
                    continue;
                }

                var candidate = distances[currentId] + edge.Weight;
                if (!double.IsFinite(candidate) || candidate >= distances[targetId])
                {
                    continue;
                }

                distances[targetId] = candidate;
                parents[targetId] = (currentId, edge);
                frontier.Enqueue(targetId, (candidate, adapter.GetNode(targetId).Label, targetId));
                relaxations.Add($"{adapter.GetNode(targetId).Label}={candidate.ToString("R", CultureInfo.InvariantCulture)}");
            }

            var arrivalEdgeIds = parents.TryGetValue(currentId, out parent)
                ? new[] { parent.Edge.Id }
                : Array.Empty<Guid>();
            steps.Add(CreateStep(
                $"Обработана вершина {adapter.GetNode(currentId).Label}; " +
                (relaxations.Count == 0 ? "расстояния не изменились." : $"обновлены: {string.Join(", ", relaxations)}."),
                [currentId],
                visited,
                arrivalEdgeIds,
                selectedEdges,
                FormatFrontier(distances, visited, adapter)));
            relaxations.Clear();
        }

        if (double.IsPositiveInfinity(distances[endId]))
        {
            return new AlgorithmResult(
                steps.AsReadOnly(),
                $"Путь из {adapter.GetNode(startId).Label} в {adapter.GetNode(endId).Label} не существует.",
                Array.Empty<Guid>(),
                double.PositiveInfinity);
        }

        var path = BuildPath(startId, endId, parents);
        return new AlgorithmResult(
            steps.AsReadOnly(),
            $"Кратчайший путь: {string.Join(" → ", path.Select(id => adapter.GetNode(id).Label))}; " +
            $"длина: {distances[endId].ToString("R", CultureInfo.InvariantCulture)}.",
            path.AsReadOnly(),
            distances[endId]);
    }

    public AlgorithmResult MaximumFlow(GraphModel graph, Guid sourceId, Guid sinkId)
    {
        var adapter = GraphAdapter.Create(graph);
        EnsureNodeExists(adapter, sourceId, nameof(sourceId));
        EnsureNodeExists(adapter, sinkId, nameof(sinkId));

        if (!graph.IsDirected)
        {
            throw new ArgumentException("Maximum flow requires a directed graph.", nameof(graph));
        }

        if (sourceId == sinkId)
        {
            throw new ArgumentException("The source and sink must be different nodes.", nameof(sinkId));
        }

        foreach (var edge in graph.Edges)
        {
            if (!double.IsFinite(edge.Capacity) || edge.Capacity < 0)
            {
                throw new ArgumentException("Maximum flow requires finite, non-negative capacities.", nameof(graph));
            }
        }

        foreach (var edge in graph.Edges)
        {
            edge.Flow = 0;
        }

        var steps = new List<AlgorithmStep>();
        steps.Add(CreateStep(
            "Начальный поток равен 0.",
            [],
            [],
            [],
            [],
            edgeFlows: SnapshotFlows(graph)));
        var totalFlow = 0d;
        var finalReachable = new HashSet<Guid>();

        while (true)
        {
            var foundPath = TryFindAugmentingPath(
                graph,
                adapter,
                sourceId,
                sinkId,
                out var parents,
                out var reachable);
            finalReachable = reachable;
            if (!foundPath)
            {
                break;
            }

            var path = new List<ResidualArc>();
            var currentId = sinkId;
            var bottleneck = double.PositiveInfinity;

            while (currentId != sourceId)
            {
                var arc = parents[currentId];
                path.Add(arc);
                bottleneck = Math.Min(bottleneck, arc.ResidualCapacity);
                currentId = arc.FromId;
            }

            path.Reverse();
            foreach (var arc in path)
            {
                if (arc.IsForward)
                {
                    arc.Edge.Flow += bottleneck;
                }
                else
                {
                    arc.Edge.Flow -= bottleneck;
                }
            }

            totalFlow += bottleneck;
            if (!double.IsFinite(totalFlow))
            {
                throw new InvalidOperationException("The maximum flow exceeds the supported numeric range.");
            }

            var activeNodes = new HashSet<Guid> { sourceId };
            foreach (var arc in path)
            {
                activeNodes.Add(arc.ToId);
            }

            var activeEdges = path.Select(arc => arc.Edge.Id).ToHashSet();
            var selectedEdges = graph.Edges.Where(edge => edge.Flow > 0).Select(edge => edge.Id);
            var pathDescription = string.Join(
                " · ",
                path.Select(arc =>
                {
                    var arrow = arc.IsForward ? "→" : "⇢";
                    var reverseLabel = arc.IsForward ? "" : " (обратная остаточная дуга)";
                    return $"{adapter.GetNode(arc.FromId).Label} {arrow} {adapter.GetNode(arc.ToId).Label}{reverseLabel}";
                }));
            steps.Add(CreateStep(
                $"Путь: {pathDescription}. Увеличение потока Δ={bottleneck.ToString("R", CultureInfo.InvariantCulture)}.",
                activeNodes,
                reachable,
                activeEdges,
                selectedEdges,
                edgeFlows: SnapshotFlows(graph)));
        }

        steps.Add(CreateStep(
            "Увеличивающих путей больше нет.",
            [],
            finalReachable,
            [],
            graph.Edges.Where(edge => edge.Flow > 0).Select(edge => edge.Id),
            string.Join(", ", OrderByLabel(finalReachable, adapter).Select(id => adapter.GetNode(id).Label)),
            SnapshotFlows(graph)));

        return new AlgorithmResult(
            steps.AsReadOnly(),
            $"Максимальный поток: {totalFlow.ToString("R", CultureInfo.InvariantCulture)}.",
            Array.Empty<Guid>(),
            totalFlow);
    }

    public AlgorithmResult MinimumSpanningTree(GraphModel graph)
    {
        var adapter = GraphAdapter.Create(graph);
        if (graph.IsDirected)
        {
            throw new ArgumentException("A minimum spanning tree requires an undirected graph.", nameof(graph));
        }

        foreach (var edge in graph.Edges)
        {
            if (!double.IsFinite(edge.Weight))
            {
                throw new ArgumentException("Minimum spanning tree requires finite edge weights.", nameof(graph));
            }
        }

        var disjointSet = new DisjointSet(graph.Nodes.Select(node => node.Id));
        var selectedEdges = new HashSet<Guid>();
        var visitedNodes = new HashSet<Guid>();
        var steps = new List<AlgorithmStep>();
        var totalWeight = 0d;

        var orderedEdges = graph.Edges
            .OrderBy(edge => edge.Weight)
            .ThenBy(edge => adapter.GetNode(edge.SourceId).Label, StringComparer.Ordinal)
            .ThenBy(edge => adapter.GetNode(edge.TargetId).Label, StringComparer.Ordinal)
            .ThenBy(edge => edge.Id);

        foreach (var edge in orderedEdges)
        {
            var included = disjointSet.Union(edge.SourceId, edge.TargetId);
            if (included)
            {
                selectedEdges.Add(edge.Id);
                visitedNodes.Add(edge.SourceId);
                visitedNodes.Add(edge.TargetId);
                totalWeight += edge.Weight;
                if (!double.IsFinite(totalWeight))
                {
                    throw new InvalidOperationException("The spanning tree exceeds the supported numeric range.");
                }
            }

            steps.Add(CreateStep(
                included
                    ? $"Добавлено ребро {adapter.GetNode(edge.SourceId).Label} — {adapter.GetNode(edge.TargetId).Label}."
                    : $"Пропущено ребро {adapter.GetNode(edge.SourceId).Label} — {adapter.GetNode(edge.TargetId).Label}: оно образует цикл.",
                [edge.SourceId, edge.TargetId],
                visitedNodes,
                [edge.Id],
                selectedEdges));
        }

        var isForest = graph.Nodes.Count > 0 && disjointSet.ComponentCount > 1;
        var summary = isForest
            ? $"Минимальный остовный лес: {selectedEdges.Count} рёбер, компонент: {disjointSet.ComponentCount}; вес: {totalWeight.ToString("R", CultureInfo.InvariantCulture)}."
            : $"Минимальное остовное дерево: {selectedEdges.Count} рёбер; вес: {totalWeight.ToString("R", CultureInfo.InvariantCulture)}.";

        return new AlgorithmResult(steps.AsReadOnly(), summary, Array.Empty<Guid>(), totalWeight);
    }

    private static IReadOnlyList<AlgorithmStep> BreadthFirst(GraphAdapter adapter, Guid startId)
    {
        var steps = new List<AlgorithmStep>();
        var discovered = new HashSet<Guid> { startId };
        var visited = new HashSet<Guid>();
        var selectedEdges = new HashSet<Guid>();
        var arrivalEdges = new Dictionary<Guid, Guid>();
        var frontier = new Queue<Guid>();
        frontier.Enqueue(startId);

        while (frontier.TryDequeue(out var currentId))
        {
            visited.Add(currentId);
            foreach (var (targetId, edge) in adapter.GetNeighbors(currentId))
            {
                if (discovered.Add(targetId))
                {
                    selectedEdges.Add(edge.Id);
                    arrivalEdges[targetId] = edge.Id;
                    frontier.Enqueue(targetId);
                }
            }

            steps.Add(CreateStep(
                $"Обработана вершина {adapter.GetNode(currentId).Label}.",
                [currentId],
                visited,
                arrivalEdges.TryGetValue(currentId, out var edgeId) ? [edgeId] : [],
                selectedEdges,
                string.Join(", ", frontier.Select(id => adapter.GetNode(id).Label))));
        }

        return steps.AsReadOnly();
    }

    private static IReadOnlyList<AlgorithmStep> DepthFirst(GraphAdapter adapter, Guid startId)
    {
        var steps = new List<AlgorithmStep>();
        var discovered = new HashSet<Guid> { startId };
        var visited = new HashSet<Guid>();
        var selectedEdges = new HashSet<Guid>();
        var arrivalEdges = new Dictionary<Guid, Guid>();
        var frontier = new Stack<Guid>();
        frontier.Push(startId);

        while (frontier.TryPop(out var currentId))
        {
            visited.Add(currentId);
            foreach (var (targetId, edge) in adapter.GetNeighbors(currentId).Reverse())
            {
                if (!discovered.Add(targetId))
                {
                    continue;
                }

                selectedEdges.Add(edge.Id);
                arrivalEdges[targetId] = edge.Id;
                frontier.Push(targetId);
            }

            steps.Add(CreateStep(
                $"Обработана вершина {adapter.GetNode(currentId).Label}.",
                [currentId],
                visited,
                arrivalEdges.TryGetValue(currentId, out var edgeId) ? [edgeId] : [],
                selectedEdges,
                string.Join(", ", frontier.Reverse().Select(id => adapter.GetNode(id).Label))));
        }

        return steps.AsReadOnly();
    }

    private static bool TryFindAugmentingPath(
        GraphModel graph,
        GraphAdapter adapter,
        Guid sourceId,
        Guid sinkId,
        out Dictionary<Guid, ResidualArc> parents,
        out HashSet<Guid> reachable)
    {
        parents = [];
        reachable = [sourceId];
        var frontier = new Queue<Guid>();
        frontier.Enqueue(sourceId);

        while (frontier.TryDequeue(out var currentId))
        {
            var arcs = graph.Edges
                .SelectMany(edge => ResidualArcsFrom(edge, currentId))
                .Where(arc => arc.ResidualCapacity > 0)
                .OrderBy(arc => adapter.GetNode(arc.ToId).Label, StringComparer.Ordinal)
                .ThenBy(arc => arc.ToId)
                .ThenBy(arc => arc.Edge.Id);

            foreach (var arc in arcs)
            {
                if (!reachable.Add(arc.ToId))
                {
                    continue;
                }

                parents.Add(arc.ToId, arc);
                if (arc.ToId == sinkId)
                {
                    return true;
                }

                frontier.Enqueue(arc.ToId);
            }
        }

        return false;
    }

    private static IEnumerable<ResidualArc> ResidualArcsFrom(GraphEdge edge, Guid nodeId)
    {
        if (edge.SourceId == nodeId)
        {
            yield return new ResidualArc(edge.SourceId, edge.TargetId, edge, true, edge.Capacity - edge.Flow);
        }

        if (edge.TargetId == nodeId)
        {
            yield return new ResidualArc(edge.TargetId, edge.SourceId, edge, false, edge.Flow);
        }
    }

    private static List<Guid> BuildPath(
        Guid startId,
        Guid endId,
        IReadOnlyDictionary<Guid, (Guid NodeId, GraphEdge Edge)> parents)
    {
        var path = new List<Guid> { endId };
        var currentId = endId;
        while (currentId != startId)
        {
            currentId = parents[currentId].NodeId;
            path.Add(currentId);
        }

        path.Reverse();
        return path;
    }

    private static string FormatFrontier(
        IReadOnlyDictionary<Guid, double> distances,
        IReadOnlySet<Guid> visited,
        GraphAdapter adapter) =>
        string.Join(", ", distances
            .Where(entry => !visited.Contains(entry.Key) && double.IsFinite(entry.Value))
            .OrderBy(entry => entry.Value)
            .ThenBy(entry => adapter.GetNode(entry.Key).Label, StringComparer.Ordinal)
            .Select(entry => $"{adapter.GetNode(entry.Key).Label} ({entry.Value.ToString("R", CultureInfo.InvariantCulture)})"));

    private static IEnumerable<Guid> OrderByLabel(IEnumerable<Guid> ids, GraphAdapter adapter) =>
        ids.OrderBy(id => adapter.GetNode(id).Label, StringComparer.Ordinal).ThenBy(id => id);

    private static void EnsureNodeExists(GraphAdapter adapter, Guid id, string parameterName)
    {
        if (!adapter.Graph.ContainsVertex(id))
        {
            throw new ArgumentException("The requested node does not exist in the graph.", parameterName);
        }
    }

    private static AlgorithmStep CreateStep(
        string description,
        IEnumerable<Guid> activeNodes,
        IEnumerable<Guid> visitedNodes,
        IEnumerable<Guid> activeEdges,
        IEnumerable<Guid> selectedEdges,
        string frontier = "",
        IReadOnlyDictionary<Guid, double>? edgeFlows = null) =>
        new(
            description,
            activeNodes.ToFrozenSet(),
            visitedNodes.ToFrozenSet(),
            activeEdges.ToFrozenSet(),
            selectedEdges.ToFrozenSet(),
            frontier,
            edgeFlows);

    private static IReadOnlyDictionary<Guid, double> SnapshotFlows(GraphModel graph) =>
        graph.Edges.ToFrozenDictionary(edge => edge.Id, edge => edge.Flow);

    private sealed record ResidualArc(
        Guid FromId,
        Guid ToId,
        GraphEdge Edge,
        bool IsForward,
        double ResidualCapacity);

    private sealed class DisjointSet
    {
        private readonly Dictionary<Guid, Guid> _parents;
        private readonly Dictionary<Guid, int> _ranks;

        public DisjointSet(IEnumerable<Guid> ids)
        {
            _parents = ids.ToDictionary(id => id);
            _ranks = ids.ToDictionary(id => id, _ => 0);
            ComponentCount = _parents.Count;
        }

        public int ComponentCount { get; private set; }

        public bool Union(Guid firstId, Guid secondId)
        {
            var firstRoot = Find(firstId);
            var secondRoot = Find(secondId);
            if (firstRoot == secondRoot)
            {
                return false;
            }

            if (_ranks[firstRoot] < _ranks[secondRoot])
            {
                _parents[firstRoot] = secondRoot;
            }
            else
            {
                _parents[secondRoot] = firstRoot;
                if (_ranks[firstRoot] == _ranks[secondRoot])
                {
                    _ranks[firstRoot]++;
                }
            }

            ComponentCount--;
            return true;
        }

        private Guid Find(Guid id)
        {
            if (_parents[id] != id)
            {
                _parents[id] = Find(_parents[id]);
            }

            return _parents[id];
        }
    }
}
