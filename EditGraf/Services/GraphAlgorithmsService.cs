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
        if (startId == endId)
        {
            return ZeroLengthPath(adapter, startId);
        }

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
        var frontier = new PriorityQueue<Guid, (double Distance, string Label, Guid Id)>();
        distances[startId] = 0;
        frontier.Enqueue(startId, (0, adapter.GetNode(startId).Label, startId));

        string QueueState() => $"Очередь по расстоянию: {OrEmpty(FormatFrontier(distances, visited, adapter))}";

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

            var name = adapter.GetNode(currentId).Label;
            var details = new List<string>
            {
                $"Из очереди выбрана {name} с наименьшим расстоянием {Number(priority.Distance)}. Это расстояние зафиксировано."
            };
            if (currentId == endId)
            {
                details.Add("Веса рёбер неотрицательны, поэтому дальнейшие переходы не могут сократить путь до этой вершины.");
                steps.Add(CreateStep($"Достигнута конечная вершина {name}. Поиск завершён.",
                    [endId], visited, [], [], details: details, distances: distances));

                var path = BuildPath(startId, endId, parents);
                return new AlgorithmResult(steps.AsReadOnly(),
                    $"Кратчайший путь: {string.Join(" → ", path.Select(id => adapter.GetNode(id).Label))}; " +
                    $"длина: {distances[endId].ToString("R", CultureInfo.InvariantCulture)}.",
                    path.AsReadOnly(), distances[endId]);
            }

            if (currentId == startId)
                details.Add("Расстояние до начальной вершины равно 0, до остальных изначально равно ∞.");
            var neighbors = adapter.GetNeighbors(currentId).ToArray();
            if (neighbors.Length == 0)
                details.Add("Доступных переходов из вершины нет.");
            steps.Add(CreateStep($"Выбрана вершина {name}, расстояние {Number(priority.Distance)}.",
                [currentId], visited, [], selectedEdges, QueueState(), details: details, distances: distances));

            foreach (var (targetId, edge) in neighbors)
            {
                var target = adapter.GetNode(targetId).Label;
                var previous = distances[targetId];
                var candidate = distances[currentId] + edge.Weight;
                string decision;
                string explanation;
                if (visited.Contains(targetId))
                {
                    decision = "вершина уже обработана";
                    explanation = $"Расстояние до {target} уже зафиксировано и равно {Number(previous)}. Пропускаем переход.";
                }
                else if (!double.IsFinite(candidate))
                {
                    decision = "сумма вне диапазона";
                    explanation = $"Сумма {Number(distances[currentId])} + {Number(edge.Weight)} выходит за числовой диапазон.";
                }
                else
                {
                    var calculation = DescribeRelaxation(name, target, distances[currentId], edge.Weight, candidate, previous);
                    if (candidate < previous)
                    {
                        distances[targetId] = candidate;
                        parents[targetId] = (currentId, edge);
                        frontier.Enqueue(targetId, (candidate, target, targetId));
                        decision = $"расстояние до {target} обновлено до {Number(candidate)}";
                        explanation = $"{calculation}. Предшественником {target} становится {name}.";
                    }
                    else
                    {
                        decision = candidate == previous ? "найден путь той же длины" : "найден более длинный путь";
                        explanation = $"{calculation}. Сохраняем прежнее расстояние и предшественника.";
                    }
                }
                steps.Add(CreateStep($"Проверяем {name} → {target} (вес {Number(edge.Weight)}): {decision}.",
                    [currentId, targetId], visited, [edge.Id], selectedEdges, QueueState(),
                    details: [explanation], distances: distances));
            }
        }

        var unreachable = NodeLabels(OrderByLabel(distances.Keys.Where(id => !visited.Contains(id)), adapter), adapter);
        steps.Add(CreateStep("Поиск завершён.", [], visited, [], [], QueueState(),
            details: [$"Недостижимы из старта: {unreachable}."],
            distances: distances));

        return new AlgorithmResult(steps.AsReadOnly(), "Нет маршрута", [], double.PositiveInfinity);
    }

    public AlgorithmResult BellmanFord(GraphModel graph, Guid startId, Guid endId)
    {
        var adapter = GraphAdapter.Create(graph);
        EnsureNodeExists(adapter, startId, nameof(startId));
        EnsureNodeExists(adapter, endId, nameof(endId));
        if (startId == endId)
        {
            return ZeroLengthPath(adapter, startId);
        }

        if (graph.Edges.Any(edge => !double.IsFinite(edge.Weight)))
        {
            throw new ArgumentException("Bellman–Ford requires finite edge weights.", nameof(graph));
        }

        var nodes = OrderByLabel(graph.Nodes.Select(node => node.Id), adapter).ToArray();
        var arcs = nodes.SelectMany(source => adapter.GetNeighbors(source)
            .Select(neighbor => (Source: source, Target: neighbor.TargetId, Edge: neighbor.ModelEdge))).ToArray();
        var distances = nodes.ToDictionary(id => id, _ => double.PositiveInfinity);
        var parents = new Dictionary<Guid, (Guid NodeId, GraphEdge Edge)>();
        var steps = new List<AlgorithmStep>();
        distances[startId] = 0;
        steps.Add(CreateStep($"Начальная вершина: {adapter.GetNode(startId).Label}.", [startId], [startId], [], [],
            details: ["Начальное расстояние равно 0. Расстояния до остальных вершин равны ∞."],
            distances: distances));

        double Candidate(Guid source, GraphEdge edge)
        {
            var candidate = distances[source] + edge.Weight;
            if (!double.IsFinite(candidate))
            {
                throw new InvalidOperationException("The path length exceeds the supported numeric range.");
            }

            return candidate;
        }

        for (var pass = 1; pass < nodes.Length; pass++)
        {
            var changed = 0;
            var details = new List<string>();
            foreach (var (source, target, edge) in arcs)
            {
                var from = adapter.GetNode(source).Label;
                var to = adapter.GetNode(target).Label;
                if (!double.IsFinite(distances[source]))
                {
                    details.Add($"Пропускаем переход {from} → {to} весом {Number(edge.Weight)}. Путь до {from} пока не найден.");
                    continue;
                }

                var candidate = Candidate(source, edge);
                var calculation = DescribeRelaxation(from, to, distances[source], edge.Weight, candidate, distances[target]);
                if (candidate >= distances[target])
                {
                    details.Add($"{calculation}. Сохраняем прежнее расстояние до {to}.");
                    continue;
                }

                distances[target] = candidate;
                parents[target] = (source, edge);
                changed++;
                details.Add($"{calculation}. Обновляем расстояние до {to}. Предшественником вершины {to} становится {from}.");
                steps.Add(CreateStep(
                    $"Проход {pass}: обновлено расстояние до {to}.",
                    [source, target],
                    nodes.Where(id => double.IsFinite(distances[id])),
                    [edge.Id],
                    parents.Values.Select(parent => parent.Edge.Id),
                    details: details,
                    distances: distances));
                details.Clear();
            }

            if (changed == 0)
                details.Add("За весь проход ни одно расстояние не уменьшилось. Завершаем перебор рёбер.");
            steps.Add(CreateStep(
                $"Проход {pass} завершён. Число обновлений — {changed}.",
                [],
                nodes.Where(id => double.IsFinite(distances[id])),
                [],
                parents.Values.Select(parent => parent.Edge.Id),
                $"Расстояния: {string.Join(", ", nodes.Select(id => $"{adapter.GetNode(id).Label} = {Number(distances[id])}"))}",
                details: details,
                distances: distances));

            if (changed == 0)
            {
                break;
            }
        }

        var improvingArcs = arcs.Where(arc => double.IsFinite(distances[arc.Source])
            && Candidate(arc.Source, arc.Edge) < distances[arc.Target])
            .ToArray();
        var affected = improvingArcs.Select(arc => arc.Target).ToHashSet();
        var pending = new Queue<Guid>(affected);
        while (pending.TryDequeue(out var current))
        {
            foreach (var (target, _) in adapter.GetNeighbors(current))
            {
                if (affected.Add(target))
                {
                    pending.Enqueue(target);
                }
            }
        }

        var cycleDetails = improvingArcs.Select(arc => DescribeRelaxation(
            adapter.GetNode(arc.Source).Label, adapter.GetNode(arc.Target).Label,
            distances[arc.Source], arc.Edge.Weight, Candidate(arc.Source, arc.Edge), distances[arc.Target])).ToList();
        cycleDetails.Add(affected.Count == 0
            ? "После основных проходов ни одно ребро не уменьшает расстояние. Достижимых отрицательных циклов нет."
            : $"Вершины под влиянием отрицательного цикла: {NodeLabels(OrderByLabel(affected, adapter), adapter)}. " +
              (affected.Contains(endId) ? "Конечная вершина среди них." : "Конечная вершина вне этого множества."));
        steps.Add(CreateStep("Проверка на наличие циклов отрицательного веса.",
            affected, nodes.Where(id => double.IsFinite(distances[id])),
            improvingArcs.Select(arc => arc.Edge.Id), parents.Values.Select(parent => parent.Edge.Id),
            details: cycleDetails,
            distances: affected.Count == 0 ? distances : distances.ToDictionary(
                entry => entry.Key, entry => affected.Contains(entry.Key) ? double.NegativeInfinity : entry.Value)));

        if (affected.Contains(endId))
        {
            return new AlgorithmResult(steps.AsReadOnly(),
                "Кратчайший путь не определён. На пути к конечной вершине можно повторять цикл отрицательного веса и каждый раз уменьшать длину пути.",
                Array.Empty<Guid>(), double.NegativeInfinity);
        }

        if (double.IsPositiveInfinity(distances[endId]))
        {
            return new AlgorithmResult(steps.AsReadOnly(),
                "Нет маршрута",
                Array.Empty<Guid>(), double.PositiveInfinity);
        }

        var path = BuildPath(startId, endId, parents);
        return new AlgorithmResult(steps.AsReadOnly(),
            $"Кратчайший путь: {string.Join(" → ", path.Select(id => adapter.GetNode(id).Label))}. " +
            $"Длина пути — {Number(distances[endId])}.",
            path.AsReadOnly(), distances[endId]);
    }

    private static AlgorithmResult ZeroLengthPath(GraphAdapter adapter, Guid id)
    {
        var label = adapter.GetNode(id).Label;
        var distances = adapter.Graph.Vertices.ToDictionary(vertex => vertex,
            vertex => vertex == id ? 0d : double.PositiveInfinity);
        var step = CreateStep($"{label} — одновременно начало и конец пути.", [id], [id], [], [],
            distances: distances);
        return new AlgorithmResult([step], $"Кратчайший путь: {label}. Длина: 0.", [id], 0);
    }

    public AlgorithmResult MaximumFlow(GraphModel graph, Guid sourceId, Guid sinkId)
    {
        var adapter = GraphAdapter.Create(graph);
        EnsureNodeExists(adapter, sourceId, nameof(sourceId));
        EnsureNodeExists(adapter, sinkId, nameof(sinkId));

        if (!graph.IsDirected && sourceId != sinkId)
        {
            throw new ArgumentException("Maximum flow requires a directed graph.", nameof(graph));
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

        if (sourceId == sinkId)
        {
            var label = adapter.GetNode(sourceId).Label;
            var step = CreateStep($"Исток и сток совпадают: {label}.",
                [sourceId], [sourceId], [], [], edgeFlows: SnapshotFlows(graph),
                details: ["Исток и сток совпадают, поэтому максимальный поток равен 0."]);
            return new AlgorithmResult([step], "Максимальный поток: 0.", [], 0);
        }

        var steps = new List<AlgorithmStep>();
        var flows = SnapshotFlows(graph);
        var selectedEdges = FrozenSet<Guid>.Empty;
        steps.Add(CreateStep(
            "Начальный поток равен 0.",
            [sourceId, sinkId],
            [sourceId],
            [],
            [],
            edgeFlows: flows,
            details: [$"Исток — {adapter.GetNode(sourceId).Label}, сток — {adapter.GetNode(sinkId).Label}.",
                "Алгоритм Форда — Фалкерсона ищет увеличивающий путь обходом в глубину по переходам с положительной остаточной пропускной способностью."]));
        var totalFlow = 0d;

        while (true)
        {
            var foundPath = TryFindAugmentingPath(
                graph,
                adapter,
                sourceId,
                sinkId,
                steps,
                flows,
                selectedEdges,
                out var parents,
                out var reachable);
            if (!foundPath)
            {
                var details = new List<string>
                {
                    "Все доступные ветви проверены. Сток в остаточной сети недостижим.",
                    $"Максимальный поток из {adapter.GetNode(sourceId).Label} в {adapter.GetNode(sinkId).Label} равен {Number(totalFlow)}."
                };
                if (totalFlow > 0)
                {
                    details.Add("Распределение итогового потока по путям");
                    details.AddRange(DescribeFlowPaths(adapter, sourceId, sinkId, flows));
                }

                steps.Add(CreateStep(
                    totalFlow == 0 ? "Сток недостижим по дугам с положительной пропускной способностью."
                        : "Увеличивающих путей больше нет.",
                    [], reachable, [], selectedEdges,
                    $"Вершины, достижимые из истока в остаточной сети: {NodeLabels(OrderByLabel(reachable, adapter), adapter)}",
                    edgeFlows: flows,
                    details: details));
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
            var nextTotal = totalFlow + bottleneck;
            if (!double.IsFinite(nextTotal))
            {
                throw new InvalidOperationException("Значение максимального потока выходит за допустимый числовой диапазон.");
            }

            var activeNodes = path.Select(arc => arc.ToId).Prepend(sourceId).ToHashSet();
            var activeEdges = path.Select(arc => arc.Edge.Id).ToHashSet();
            var pathDescription = string.Join(
                " · ",
                path.Select(arc =>
                {
                    var arrow = arc.IsForward ? "→" : "⇢";
                    var reverseLabel = arc.IsForward ? "" : " (обратная остаточная дуга)";
                    return $"{adapter.GetNode(arc.FromId).Label} {arrow} {adapter.GetNode(arc.ToId).Label}{reverseLabel}";
                }));
            steps.Add(CreateStep(
                $"Увеличивающий путь: {pathDescription}.",
                activeNodes, reachable, activeEdges, selectedEdges, edgeFlows: flows,
                details: ["От стока до истока прошли по сохранённым предшественникам и восстановили путь."]));
            steps.Add(CreateStep(
                $"Наибольшее увеличение потока по этому пути — {Number(bottleneck)}.",
                activeNodes, reachable, activeEdges, selectedEdges, edgeFlows: flows,
                details: [$"Выбираем наименьшую остаточную пропускную способность на пути. " +
                    $"min({string.Join("; ", path.Select(arc => Number(arc.ResidualCapacity)))}) = {Number(bottleneck)}."]));

            var updates = new List<(GraphEdge Edge, double Flow)>();
            foreach (var arc in path)
            {
                var previous = arc.Edge.Flow;
                var next = arc.IsForward ? previous + bottleneck : previous - bottleneck;
                if (arc.IsForward && bottleneck == arc.ResidualCapacity)
                {
                    next = arc.Edge.Capacity;
                }

                var from = adapter.GetNode(arc.Edge.SourceId).Label;
                var to = adapter.GetNode(arc.Edge.TargetId).Label;
                var operation = arc.IsForward ? "+" : "−";
                var reason = arc.IsForward
                    ? "Переход прямой. Прибавляем величину увеличения к потоку на дуге."
                    : "Переход обратный. Вычитаем величину увеличения из потока на исходной дуге.";
                steps.Add(CreateStep(
                    $"Рассчитываем новый поток на дуге {from} → {to}.",
                    [arc.FromId, arc.ToId], reachable, [arc.Edge.Id], selectedEdges, edgeFlows: flows,
                    details: [reason, $"{Number(previous)} {operation} {Number(bottleneck)} = {Number(next)}."]));
                updates.Add((arc.Edge, next));
            }

            foreach (var (edge, flow) in updates)
            {
                edge.Flow = flow;
            }
            flows = SnapshotFlows(graph);
            selectedEdges = flows.Where(entry => entry.Value > 0).Select(entry => entry.Key).ToFrozenSet();
            steps.Add(CreateStep(
                $"Поток увеличен на {Number(bottleneck)}.",
                activeNodes, reachable, activeEdges, selectedEdges, edgeFlows: flows,
                details: ["Применяем рассчитанные изменения ко всем дугам пути.",
                    $"Суммарный поток равен {Number(totalFlow)} + {Number(bottleneck)} = {Number(nextTotal)}."]));
            totalFlow = nextTotal;
        }

        return new AlgorithmResult(
            steps.AsReadOnly(),
            totalFlow == 0 ? "Нет маршрута" : $"Максимальный поток: {Number(totalFlow)}.",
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

        if (graph.Nodes.Count == 1)
        {
            var node = graph.Nodes[0];
            var step = CreateStep("Все вершины уже в одной группе.", [node.Id], [node.Id], [], [],
                details: [$"В графе только {node.Label}. Остов построен без рёбер, его вес равен 0."]);
            return new AlgorithmResult([step], "Минимальное остовное дерево: 0 рёбер; вес: 0.", [], 0);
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
            var source = adapter.GetNode(edge.SourceId).Label;
            var target = adapter.GetNode(edge.TargetId).Label;
            var groupsBefore = disjointSet.ComponentCount;
            var weightBefore = totalWeight;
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

            var treeComplete = disjointSet.ComponentCount == 1;
            steps.Add(CreateStep(
                included
                    ? $"Добавлено ребро {source} — {target}."
                    : $"Пропущено ребро {source} — {target}: оно образует цикл.",
                [edge.SourceId, edge.TargetId],
                visitedNodes,
                [edge.Id],
                selectedEdges,
                details:
                [
                    $"Среди оставшихся рёбер выбираем ребро с минимальным весом. Проверяем {source} — {target}, вес {Number(edge.Weight)}.",
                    included
                        ? $"Между {source} и {target} пока нет пути по выбранным рёбрам. Добавляем ребро и соединяем две группы вершин."
                        : edge.SourceId == edge.TargetId
                            ? $"Ребро ведёт из {source} в ту же вершину. Пропускаем петлю, так как она образует цикл."
                            : $"Между {source} и {target} уже есть путь по выбранным рёбрам. Пропускаем ребро, чтобы не замкнуть цикл.",
                    included
                        ? $"Число групп вершин уменьшилось с {groupsBefore} до {disjointSet.ComponentCount}. Общий вес до шага — {Number(weightBefore)}, после — {Number(totalWeight)}."
                            + (treeComplete ? " Все вершины в одной группе. Минимальное остовное дерево построено." : "")
                        : $"Число групп вершин по-прежнему равно {groupsBefore}. Общий вес выбранных рёбер — {Number(totalWeight)}."
                ]));
            if (treeComplete)
            {
                break;
            }
        }

        var isolated = OrderByLabel(graph.Nodes.Select(node => node.Id).Where(id => !visitedNodes.Contains(id)), adapter)
            .ToArray();
        if (isolated.Length > 0)
        {
            steps.Add(CreateStep("Вершины без рёбер остова.", isolated, visitedNodes, [], selectedEdges,
                details: [$"Каждая из перечисленных вершин образует отдельную группу: {NodeLabels(isolated, adapter)}."]));
        }

        var isForest = graph.Nodes.Count > 0 && disjointSet.ComponentCount > 1;
        var summary = isForest
            ? $"Минимальный остовный лес: {selectedEdges.Count} рёбер, групп вершин: {disjointSet.ComponentCount}; вес: {totalWeight.ToString("R", CultureInfo.InvariantCulture)}."
            : $"Минимальное остовное дерево: {selectedEdges.Count} рёбер; вес: {totalWeight.ToString("R", CultureInfo.InvariantCulture)}.";

        return new AlgorithmResult(steps.AsReadOnly(), summary, Array.Empty<Guid>(), totalWeight);
    }

    public AlgorithmResult Prim(GraphModel graph, Guid? startId = null)
    {
        var adapter = GraphAdapter.Create(graph);
        if (graph.IsDirected || graph.Edges.Any(edge => !double.IsFinite(edge.Weight)))
        {
            throw new ArgumentException("Prim requires an undirected graph with finite weights.", nameof(graph));
        }

        var roots = OrderByLabel(graph.Nodes.Select(node => node.Id), adapter);
        if (startId is { } start)
        {
            EnsureNodeExists(adapter, start, nameof(startId));
            roots = roots.Where(id => id != start).Prepend(start);
        }

        var visited = new HashSet<Guid>();
        var selected = new HashSet<Guid>();
        var steps = new List<AlgorithmStep>();
        var frontier = new PriorityQueue<(Guid Source, Guid Target, GraphEdge Edge), (double Weight, Guid Id)>();
        var components = 0;
        var total = 0d;

        string DescribeEdge(Guid source, Guid target, double weight) =>
            $"{adapter.GetNode(source).Label} — {adapter.GetNode(target).Label} (вес {Number(weight)})";

        string QueueState()
        {
            var pending = frontier.UnorderedItems
                .OrderBy(item => item.Priority)
                .Select(item => DescribeEdge(item.Element.Source, item.Element.Target, item.Priority.Weight));
            return $"Очередь рёбер после шага (первое — следующее): {OrEmpty(string.Join(", ", pending))}.";
        }

        void EnqueueNeighbors(Guid source, List<string> details)
        {
            var name = adapter.GetNode(source).Label;
            var hasNeighbors = false;
            foreach (var (target, edge) in adapter.GetNeighbors(source))
            {
                hasNeighbors = true;
                var connection = DescribeEdge(source, target, edge.Weight);
                if (visited.Contains(target))
                {
                    details.Add($"{connection}: сосед уже включён в остов.");
                }
                else
                {
                    frontier.Enqueue((source, target, edge), (edge.Weight, edge.Id));
                    details.Add($"{connection}: добавлено в очередь рёбер по весу.");
                }
            }
            if (!hasNeighbors)
                details.Add($"У {name} нет соседей.");
        }

        foreach (var root in roots)
        {
            if (!visited.Add(root))
            {
                continue;
            }

            components++;
            var rootName = adapter.GetNode(root).Label;
            var initialDetails = new List<string>
            {
                components == 1
                    ? $"Начинаем с вершины {rootName}. Ставим в очередь рёбра к соседям вне остова."
                    : $"Очередь опустела. Начинаем построение остова для следующей группы вершин с {rootName}."
            };
            EnqueueNeighbors(root, initialDetails);
            steps.Add(CreateStep($"Новое множество вершин начинается с {rootName}.", [root], visited, [], selected,
                QueueState(), details: initialDetails));
            while (frontier.TryDequeue(out var candidate, out _))
            {
                var (source, target, edge) = candidate;
                var from = adapter.GetNode(source).Label;
                var to = adapter.GetNode(target).Label;
                var details = new List<string>
                {
                    $"Берём {DescribeEdge(source, target, edge.Weight)}. У этого ребра минимальный вес среди рёбер в очереди."
                };
                if (!visited.Add(target))
                {
                    details.Add($"{to} уже в остове. Добавление ребра замкнуло бы цикл.");
                    steps.Add(CreateStep($"Ребро {from} — {to} пропущено.",
                        [source, target], visited, [edge.Id], selected, QueueState(), details: details));
                    continue;
                }

                selected.Add(edge.Id);
                total += edge.Weight;
                if (!double.IsFinite(total))
                {
                    throw new InvalidOperationException("The spanning tree exceeds the supported numeric range.");
                }

                details.Add($"{from} уже в остове, а {to} ещё нет. Добавляем ребро и присоединяем {to} без образования цикла. Общий вес — {Number(total)}.");
                EnqueueNeighbors(target, details);
                steps.Add(CreateStep(
                    $"Добавлено ребро {from} — {to}.",
                    [source, target], visited, [edge.Id], selected, QueueState(), details: details));
            }
        }

        var kind = components > 1 ? $"Минимальный остовный лес (множеств вершин: {components})" : "Минимальное остовное дерево";
        var summary = $"{kind}: {selected.Count} рёбер; вес: {total.ToString("R", CultureInfo.InvariantCulture)}.";
        return new AlgorithmResult(steps.AsReadOnly(), summary, Array.Empty<Guid>(), total);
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
            var details = new List<string>();
            var name = adapter.GetNode(currentId).Label;
            foreach (var (targetId, edge) in adapter.GetNeighbors(currentId))
            {
                var target = adapter.GetNode(targetId).Label;
                if (discovered.Add(targetId))
                {
                    selectedEdges.Add(edge.Id);
                    arrivalEdges[targetId] = edge.Id;
                    frontier.Enqueue(targetId);
                    details.Add($"{name} → {target}: вершина обнаружена и добавлена в конец очереди.");
                }
                else
                    details.Add($"{name} → {target}: " + (visited.Contains(targetId)
                        ? "вершина уже обработана." : "вершина уже стоит в очереди."));
            }

            if (details.Count == 0)
                details.Add("Доступных соседей нет.");
            details.Insert(0, $"{name} взята из начала очереди.");
            steps.Add(CreateStep(
                $"Обработана вершина {name}.",
                [currentId],
                visited,
                arrivalEdges.TryGetValue(currentId, out var edgeId) ? [edgeId] : [],
                selectedEdges,
                $"Очередь (первый — следующий): {OrEmpty(NodeLabels(frontier, adapter))}",
                details: details));
        }

        return steps.AsReadOnly();
    }

    private static IReadOnlyList<AlgorithmStep> DepthFirst(GraphAdapter adapter, Guid startId)
    {
        var steps = new List<AlgorithmStep>();
        var visited = new HashSet<Guid>();
        var selectedEdges = new HashSet<Guid>();
        var frontier = new Stack<(Guid NodeId, Guid? ArrivalEdge)>();
        frontier.Push((startId, null));

        while (frontier.TryPop(out var entry))
        {
            var (currentId, arrivalEdge) = entry;
            if (!visited.Add(currentId))
            {
                continue;
            }

            if (arrivalEdge is { } edgeId)
            {
                selectedEdges.Add(edgeId);
            }

            var name = adapter.GetNode(currentId).Label;
            var details = new List<string>();
            foreach (var (targetId, edge) in adapter.GetNeighbors(currentId).Reverse())
            {
                var target = adapter.GetNode(targetId).Label;
                if (!visited.Contains(targetId))
                {
                    frontier.Push((targetId, edge.Id));
                    details.Add($"{name} → {target}: переход помещён в стек.");
                }
                else
                    details.Add($"{name} → {target}: вершина уже обработана.");
            }

            if (details.Count == 0)
                details.Add("Доступных соседей нет.");
            details.Insert(0, $"{name} взята с вершины стека. Соседи добавляются в обратном порядке обхода.");
            var pending = frontier.Select(item => item.NodeId).Where(id => !visited.Contains(id)).Distinct();
            steps.Add(CreateStep(
                $"Обработана вершина {name}.",
                [currentId],
                visited,
                arrivalEdge is { } incoming ? [incoming] : [],
                selectedEdges,
                $"Стек (с вершины, без повторов): {OrEmpty(NodeLabels(pending, adapter))}",
                details: details));
        }

        return steps.AsReadOnly();
    }

    private static bool TryFindAugmentingPath(
        GraphModel graph,
        GraphAdapter adapter,
        Guid sourceId,
        Guid sinkId,
        List<AlgorithmStep> steps,
        IReadOnlyDictionary<Guid, double> flows,
        IReadOnlySet<Guid> selectedEdges,
        out Dictionary<Guid, ResidualArc> parents,
        out HashSet<Guid> reachable)
    {
        parents = [];
        reachable = [sourceId];
        var marked = reachable;
        var frontier = new Stack<(Guid VertexId, ResidualArc[] Arcs, int NextArc)>();

        void AddSearchStep(string description, Guid[] nodes, Guid[] edges, params string[] details)
        {
            steps.Add(CreateStep(description, nodes, marked, edges, selectedEdges,
                $"Стек обхода (сверху вниз): {OrEmpty(NodeLabels(frontier.Select(item => item.VertexId), adapter))}.",
                edgeFlows: flows, details: details));
        }

        void EnterVertex(Guid vertexId)
        {
            var arcs = graph.Edges
                .SelectMany(edge => ResidualArcsFrom(edge, vertexId))
                .OrderBy(arc => adapter.GetNode(arc.ToId).Label, StringComparer.Ordinal)
                .ThenBy(arc => arc.ToId)
                .ThenBy(arc => arc.Edge.Id)
                .ToArray();

            frontier.Push((vertexId, arcs, 0));
        }

        EnterVertex(sourceId);
        AddSearchStep("Начинаем поиск увеличивающего пути.", [sourceId], [],
            "Начинаем новый обход в глубину. Отмечаем исток и помещаем его в стек.");
        while (frontier.TryPop(out var frame))
        {
            var current = adapter.GetNode(frame.VertexId).Label;
            if (frame.NextArc < frame.Arcs.Length)
            {
                var arc = frame.Arcs[frame.NextArc];
                frontier.Push((frame.VertexId, frame.Arcs, frame.NextArc + 1));
                var target = adapter.GetNode(arc.ToId).Label;
                var connection = arc.IsForward
                    ? $"Проверяем прямую дугу {current} → {target}."
                    : $"Проверяем обратный переход из {current} в {target} по дуге {target} → {current}.";
                Guid[] nodes = [arc.FromId, arc.ToId];
                Guid[] edges = [arc.Edge.Id];
                if (marked.Contains(arc.ToId))
                {
                    AddSearchStep($"Пропускаем переход {current} → {target}.", nodes, edges,
                        connection, $"Вершина {target} уже посещена в этом поиске.");
                    continue;
                }

                var flow = Number(arc.Edge.Flow);
                var capacity = Number(arc.Edge.Capacity);
                if (arc.ResidualCapacity <= 0)
                {
                    var reason = arc.IsForward
                        ? $"Пропускная способность исчерпана ({capacity} = {flow})."
                        : $"Поток по исходной дуге равен {flow}. Уменьшить его нельзя.";
                    AddSearchStep($"Пропускаем переход {current} → {target}.", nodes, edges,
                        connection, $"Вершина {target} ещё не посещена. {reason}");
                    continue;
                }

                var reasonToProceed = arc.IsForward
                    ? $"Пропускная способность больше потока ({capacity} > {flow}). Свободная пропускная способность равна {Number(arc.ResidualCapacity)}."
                    : $"По исходной дуге идёт положительный поток ({flow} > 0). Его можно уменьшить на {Number(arc.ResidualCapacity)}.";
                var explanation = $"Вершина {target} ещё не посещена. {reasonToProceed} Можно перейти из {current} в {target}.";
                marked.Add(arc.ToId);
                parents.Add(arc.ToId, arc);
                if (arc.ToId == sinkId)
                {
                    AddSearchStep($"Достигли стока {target}.", nodes, edges,
                        connection, explanation, "Запоминаем предшественника стока и завершаем поиск пути.");
                    return true;
                }

                EnterVertex(arc.ToId);
                AddSearchStep($"Переходим из {current} в {target}.", nodes, edges,
                    connection, explanation, $"Добавляем вершину {target} в стек обхода в глубину.");
            }
            else if (frontier.TryPeek(out var previous))
            {
                var previousLabel = adapter.GetNode(previous.VertexId).Label;
                AddSearchStep($"Возвращаемся к {previousLabel}.", [frame.VertexId, previous.VertexId],
                    [parents[frame.VertexId].Edge.Id],
                    $"Все переходы из {current} проверены. Убираем {current} из стека и продолжаем поиск из {previousLabel}.");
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

    private static IEnumerable<string> DescribeFlowPaths(
        GraphAdapter adapter, Guid sourceId, Guid sinkId, IReadOnlyDictionary<Guid, double> flows)
    {
        // Decompose a copy of the final flow so playback and the graph keep their values.
        var remaining = flows.ToDictionary();
        while (true)
        {
            var parents = new Dictionary<Guid, (Guid NodeId, GraphEdge Edge)>();
            var pending = new Queue<Guid>();
            pending.Enqueue(sourceId);
            while (!parents.ContainsKey(sinkId) && pending.TryDequeue(out var currentId))
            {
                foreach (var (targetId, edge) in adapter.GetNeighbors(currentId))
                {
                    if (targetId != sourceId && remaining[edge.Id] > 0 && parents.TryAdd(targetId, (currentId, edge)))
                    {
                        pending.Enqueue(targetId);
                    }
                }
            }

            if (!parents.ContainsKey(sinkId))
            {
                yield break;
            }

            var path = BuildPath(sourceId, sinkId, parents);
            var edges = path.Skip(1).Select(id => parents[id].Edge.Id).ToArray();
            var amount = edges.Min(id => remaining[id]);
            foreach (var edgeId in edges)
            {
                remaining[edgeId] -= amount;
            }

            var labels = string.Join(" → ", path.Select(id => adapter.GetNode(id).Label));
            yield return $"{labels} — поток {Number(amount)}.";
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
            .Select(entry => $"{adapter.GetNode(entry.Key).Label} ({Number(entry.Value)})"));

    private static string Number(double value) => double.IsPositiveInfinity(value)
        ? "∞" : value.ToString("R", CultureInfo.CurrentCulture);

    private static string OrEmpty(string value) => value.Length == 0 ? "пусто" : value;

    private static string DescribeRelaxation(string source, string target,
        double distance, double weight, double candidate, double previous) =>
        $"{source} → {target}: {Number(distance)} + ({Number(weight)}) = {Number(candidate)}. " +
        $"Прежнее расстояние до {target} — {Number(previous)}";

    private static string NodeLabels(IEnumerable<Guid> ids, GraphAdapter adapter) =>
        string.Join(", ", ids.Select(id => adapter.GetNode(id).Label));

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
        IReadOnlyDictionary<Guid, double>? edgeFlows = null,
        IEnumerable<string>? details = null,
        IReadOnlyDictionary<Guid, double>? distances = null) =>
        new(
            description,
            activeNodes.ToFrozenSet(),
            visitedNodes.ToFrozenSet(),
            activeEdges.ToFrozenSet(),
            selectedEdges.ToFrozenSet(),
            frontier,
            edgeFlows,
            details is null ? "" : string.Join(Environment.NewLine, details),
            distances?.ToFrozenDictionary());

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

        public Guid Find(Guid id)
        {
            if (_parents[id] != id)
            {
                _parents[id] = Find(_parents[id]);
            }

            return _parents[id];
        }
    }
}
