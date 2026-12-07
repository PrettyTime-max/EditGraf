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
            details: [unreachable.Length == 0 ? "Все вершины обработаны." : $"Недостижимы из старта: {unreachable}."],
            distances: distances));

        if (double.IsPositiveInfinity(distances[endId]))
        {
            return new AlgorithmResult(
                steps.AsReadOnly(),
                "Нет маршрута",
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
                    details.Add($"{from} → {to} (вес {Number(edge.Weight)}): до {from} пока нет пути.");
                    continue;
                }

                var candidate = Candidate(source, edge);
                var calculation = DescribeRelaxation(from, to, distances[source], edge.Weight, candidate, distances[target]);
                if (candidate >= distances[target])
                {
                    details.Add($"{calculation}. Расстояние оставлено без изменения.");
                    continue;
                }

                distances[target] = candidate;
                parents[target] = (source, edge);
                changed++;
                details.Add($"{calculation}. Новое расстояние принято, предшественник — {from}.");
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
                details.Add("Расстояния больше не меняются. Основные проходы завершены.");
            steps.Add(CreateStep(
                $"Проход {pass}: обновлений расстояния — {changed}.",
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
        steps.Add(CreateStep("Проверка отрицательных циклов.",
            affected, nodes.Where(id => double.IsFinite(distances[id])),
            improvingArcs.Select(arc => arc.Edge.Id), parents.Values.Select(parent => parent.Edge.Id),
            details: cycleDetails,
            distances: affected.Count == 0 ? distances : distances.ToDictionary(
                entry => entry.Key, entry => affected.Contains(entry.Key) ? double.NegativeInfinity : entry.Value)));

        if (affected.Contains(endId))
        {
            return new AlgorithmResult(steps.AsReadOnly(),
                "Кратчайший путь не определён: на маршруте доступен цикл отрицательного веса.",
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
            $"Кратчайший путь: {string.Join(" → ", path.Select(id => adapter.GetNode(id).Label))}; " +
            $"длина: {distances[endId].ToString("R", CultureInfo.InvariantCulture)}.",
            path.AsReadOnly(), distances[endId]);
    }

    private static AlgorithmResult ZeroLengthPath(GraphAdapter adapter, Guid id)
    {
        var label = adapter.GetNode(id).Label;
        var distances = adapter.Graph.Vertices.ToDictionary(vertex => vertex,
            vertex => vertex == id ? 0d : double.PositiveInfinity);
        var step = CreateStep($"Начальная и конечная вершина: {label}.", [id], [id], [], [],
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
            var step = CreateStep($"Источник и сток совпадают: {label}.",
                [sourceId], [sourceId], [], [], edgeFlows: SnapshotFlows(graph));
            return new AlgorithmResult([step], "Максимальный поток: 0.", [], 0);
        }

        var steps = new List<AlgorithmStep>();
        steps.Add(CreateStep(
            "Начальный поток равен 0.",
            [sourceId, sinkId],
            [sourceId],
            [],
            [],
            edgeFlows: SnapshotFlows(graph),
            details: [$"Источник — {adapter.GetNode(sourceId).Label}, сток — {adapter.GetNode(sinkId).Label}.",
                "Поиск в ширину проверяет переходы с положительной остаточной пропускной способностью."]));
        var totalFlow = 0d;

        while (true)
        {
            var searchDetails = new List<string>();
            var foundPath = TryFindAugmentingPath(
                graph,
                adapter,
                sourceId,
                sinkId,
                searchDetails,
                out var parents,
                out var reachable);
            if (!foundPath)
            {
                searchDetails.Add("Очередь пуста. Сток в остаточной сети недостижим.");
                steps.Add(CreateStep(
                    totalFlow == 0 ? "Сток недостижим по дугам с положительной пропускной способностью."
                        : "Увеличивающих путей больше нет.",
                    [], reachable, [], graph.Edges.Where(edge => edge.Flow > 0).Select(edge => edge.Id),
                    $"Достижимы из источника: {NodeLabels(OrderByLabel(reachable, adapter), adapter)}",
                    SnapshotFlows(graph), searchDetails));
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
            searchDetails.Add($"Минимальный остаток на пути: min({string.Join(", ", path.Select(arc => Number(arc.ResidualCapacity)))}) = {Number(bottleneck)}.");
            foreach (var arc in path)
            {
                var previous = arc.Edge.Flow;
                if (arc.IsForward)
                {
                    arc.Edge.Flow += bottleneck;
                }
                else
                {
                    arc.Edge.Flow -= bottleneck;
                }
                var from = adapter.GetNode(arc.Edge.SourceId).Label;
                var to = adapter.GetNode(arc.Edge.TargetId).Label;
                var operation = arc.IsForward ? "+" : "−";
                searchDetails.Add($"Поток на {from} → {to}: {Number(previous)} {operation} {Number(bottleneck)} = {Number(arc.Edge.Flow)}.");
            }

            totalFlow += bottleneck;
            if (!double.IsFinite(totalFlow))
            {
                throw new InvalidOperationException("The maximum flow exceeds the supported numeric range.");
            }
            searchDetails.Add($"Суммарный поток после увеличения: {Number(totalFlow)}.");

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
                edgeFlows: SnapshotFlows(graph),
                details: searchDetails));
        }

        return new AlgorithmResult(
            steps.AsReadOnly(),
            totalFlow == 0 ? "Нет маршрута" : $"Максимальный поток: {totalFlow.ToString("R", CultureInfo.InvariantCulture)}.",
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
        List<string> details,
        out Dictionary<Guid, ResidualArc> parents,
        out HashSet<Guid> reachable)
    {
        parents = [];
        reachable = [sourceId];
        var frontier = new Queue<Guid>();
        frontier.Enqueue(sourceId);

        while (frontier.TryDequeue(out var currentId))
        {
            var current = adapter.GetNode(currentId).Label;
            details.Add($"Из очереди взята вершина {current}.");
            var arcs = graph.Edges
                .SelectMany(edge => ResidualArcsFrom(edge, currentId))
                .OrderBy(arc => adapter.GetNode(arc.ToId).Label, StringComparer.Ordinal)
                .ThenBy(arc => arc.ToId)
                .ThenBy(arc => arc.Edge.Id)
                .ToArray();

            if (arcs.Length == 0)
                details.Add($"У {current} нет остаточных переходов.");

            foreach (var arc in arcs)
            {
                var target = adapter.GetNode(arc.ToId).Label;
                var calculation = arc.IsForward
                    ? $"прямая, остаток {Number(arc.Edge.Capacity)} − {Number(arc.Edge.Flow)} = {Number(arc.ResidualCapacity)}"
                    : $"обратная, остаток равен текущему потоку {Number(arc.ResidualCapacity)}";
                var transition = $"{current} → {target} ({calculation})";
                if (arc.ResidualCapacity <= 0)
                {
                    details.Add($"{transition}: остаток равен нулю, переход пропущен.");
                    continue;
                }

                if (!reachable.Add(arc.ToId))
                {
                    details.Add($"{transition}: вершина уже обнаружена.");
                    continue;
                }

                parents.Add(arc.ToId, arc);
                if (arc.ToId == sinkId)
                {
                    details.Add($"{transition}: сток найден.");
                    return true;
                }

                frontier.Enqueue(arc.ToId);
                details.Add($"{transition}: вершина добавлена в очередь.");
            }

            details.Add($"Очередь: {OrEmpty(NodeLabels(frontier, adapter))}.");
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
            .Select(entry => $"{adapter.GetNode(entry.Key).Label} ({Number(entry.Value)})"));

    private static string Number(double value) => double.IsPositiveInfinity(value)
        ? "∞" : value.ToString("R", CultureInfo.CurrentCulture);

    private static string OrEmpty(string value) => value.Length == 0 ? "пусто" : value;

    private static string DescribeRelaxation(string source, string target,
        double distance, double weight, double candidate, double previous) =>
        $"{source} → {target}: {Number(distance)} + ({Number(weight)}) = {Number(candidate)}, прежде {Number(previous)}";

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
