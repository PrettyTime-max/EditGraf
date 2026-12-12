using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using EditGraf.Models;

namespace EditGraf.Controls;

public sealed class GraphSurface : Control
{
    private const double NodeRadius = 25;
    private const double OppositeArcOffset = 10;
    private Guid? _pendingSourceId;
    private GraphNode? _draggedNode;
    private double _dragOffsetX;
    private double _dragOffsetY;
    private bool _nodeWasMoved;

    public GraphSurface()
    {
        Width = 1000;
        Height = 700;
        Focusable = true;
        ClipToBounds = true;
    }

    public GraphModel Graph { get; set; } = new();
    public AlgorithmStep? Step { get; set; }
    public Guid? SelectedNodeId { get; set; }
    public Guid? SelectedEdgeId { get; set; }
    public Point? MarkerPosition { get; set; }
    public IReadOnlySet<Guid> HighlightedPathEdges { get; set; } = new HashSet<Guid>();
    public bool PathHighlightActive { get; set; }
    public bool ShowCapacities { get; set; }
    public bool ShowEdgeLabels { get; set; } = true;

    private EditorMode _mode;

    public EditorMode Mode
    {
        get => _mode;
        set
        {
            _mode = value;
            if (value != EditorMode.AddEdge)
            {
                _pendingSourceId = null;
            }

            InvalidateVisual();
        }
    }

    public event Action<GraphNode>? NodeSelected;
    public event Action<GraphEdge>? EdgeSelected;
    public event Action<Point>? EmptyClicked;
    public event Action<GraphNode, GraphNode>? EdgeRequested;
    public event Action<GraphNode>? NodeMoved;

    public void Refresh() => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.DrawRectangle(Brush.Parse("#F8FAFC"), null, new Rect(Bounds.Size));

        var gridPen = new Pen(Brush.Parse("#E6EDF5"), 1);
        for (var x = 0d; x <= Bounds.Width; x += 32)
        {
            context.DrawLine(gridPen, new Point(x, 0), new Point(x, Bounds.Height));
        }

        for (var y = 0d; y <= Bounds.Height; y += 32)
        {
            context.DrawLine(gridPen, new Point(0, y), new Point(Bounds.Width, y));
        }

        foreach (var edge in Graph.Edges)
        {
            DrawEdge(context, edge);
        }

        foreach (var node in Graph.Nodes)
        {
            DrawNode(context, node);
        }

        if (Step?.Distances is { } distances)
        {
            foreach (var node in Graph.Nodes)
            {
                if (distances.TryGetValue(node.Id, out var distance))
                {
                    DrawDistanceLabel(context, node, distance);
                }
            }
        }

        if (MarkerPosition is { } marker)
        {
            context.DrawEllipse(Brush.Parse("#FB923C"), new Pen(Brushes.White, 3), marker, 10, 10);
            context.DrawEllipse(null, new Pen(Brush.Parse("#C2410C"), 1.5), marker, 13, 13);
        }

    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var properties = e.GetCurrentPoint(this).Properties;
        if (!properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        var point = e.GetPosition(this);
        var node = HitTestNode(point);
        var edge = node is null ? HitTestEdge(point) : null;

        if (Mode == EditorMode.AddNode)
        {
            if (node is null)
            {
                EmptyClicked?.Invoke(point);
            }

            e.Handled = true;
            return;
        }

        if (Mode == EditorMode.AddEdge)
        {
            if (node is not null)
            {
                if (_pendingSourceId is { } sourceId)
                {
                    var source = Graph.Nodes.FirstOrDefault(item => item.Id == sourceId);
                    _pendingSourceId = null;
                    if (source is not null)
                    {
                        EdgeRequested?.Invoke(source, node);
                    }
                }
                else
                {
                    _pendingSourceId = node.Id;
                    SelectedNodeId = null;
                    SelectedEdgeId = null;
                }
            }
            else
            {
                EmptyClicked?.Invoke(point);
            }

            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (node is not null)
        {
            SelectedNodeId = node.Id;
            SelectedEdgeId = null;
            NodeSelected?.Invoke(node);
            if (Mode == EditorMode.Select)
            {
                _draggedNode = node;
                _dragOffsetX = point.X - node.X;
                _dragOffsetY = point.Y - node.Y;
                _nodeWasMoved = false;
                e.Pointer.Capture(this);
            }
        }
        else if (edge is not null)
        {
            SelectedNodeId = null;
            SelectedEdgeId = edge.Id;
            EdgeSelected?.Invoke(edge);
        }
        else
        {
            SelectedNodeId = null;
            SelectedEdgeId = null;
            EmptyClicked?.Invoke(point);
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_draggedNode is null || e.Pointer.Captured != this)
        {
            return;
        }

        var point = e.GetPosition(this);
        _draggedNode.X = Math.Clamp(point.X - _dragOffsetX, NodeRadius, Width - NodeRadius);
        _draggedNode.Y = Math.Clamp(point.Y - _dragOffsetY, NodeRadius, Height - NodeRadius);
        _nodeWasMoved = true;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var movedNode = _draggedNode;
        _draggedNode = null;
        if (movedNode is not null)
        {
            e.Pointer.Capture(null);
        }
        if (_nodeWasMoved && movedNode is not null)
        {
            NodeMoved?.Invoke(movedNode);
        }

        _nodeWasMoved = false;
        e.Handled = true;
    }

    private void DrawEdge(DrawingContext context, GraphEdge edge)
    {
        var source = Graph.Nodes.FirstOrDefault(node => node.Id == edge.SourceId);
        var target = Graph.Nodes.FirstOrDefault(node => node.Id == edge.TargetId);
        if (source is null || target is null)
        {
            return;
        }

        if (source.Id == target.Id)
        {
            var loop = new Rect(source.X - 20, source.Y - NodeRadius - 31, 40, 36);
            var loopColor = EdgeColor(edge);
            context.DrawEllipse(null, new Pen(loopColor, EdgeWidth(edge)), loop.Center, loop.Width / 2, loop.Height / 2);
            if (Graph.IsDirected)
            {
                DrawArrow(context, loopColor, new Point(source.X + 11, source.Y - NodeRadius - 4), 0.65);
            }

            DrawEdgeLabel(context, edge, new Point(source.X, source.Y - NodeRadius - 49));
            return;
        }

        if (GetEdgeSegment(edge, source, target) is not { } segment)
        {
            return;
        }

        var (start, end, unit) = segment;
        var perpendicular = new Vector(-unit.Y, unit.X);
        var color = EdgeColor(edge);
        var pen = new Pen(color, EdgeWidth(edge));
        context.DrawLine(pen, start, end);

        if (Graph.IsDirected)
        {
            DrawArrow(context, color, end, Math.Atan2(unit.Y, unit.X));
        }

        DrawEdgeLabel(context, edge, new Point(
            (start.X + end.X) / 2 + perpendicular.X * 12,
            (start.Y + end.Y) / 2 + perpendicular.Y * 12));
    }

    private void DrawNode(DrawingContext context, GraphNode node)
    {
        var isActive = Step?.ActiveNodes.Contains(node.Id) == true;
        var isVisited = Step?.VisitedNodes.Contains(node.Id) == true;
        var isSelected = SelectedNodeId == node.Id;
        var isPending = _pendingSourceId == node.Id;
        var fill = isActive
            ? Brush.Parse("#FDE68A")
            : isVisited
                ? Brush.Parse("#DCFCE7")
                : Brush.Parse("#FFFFFF");
        var outline = isSelected
            ? Brush.Parse("#2563EB")
            : isPending
                ? Brush.Parse("#F97316")
                : Brush.Parse("#334155");
        var pen = new Pen(outline, isSelected || isPending ? 3 : 1.8)
        {
            DashStyle = isPending ? DashStyle.Dash : null
        };
        var center = new Point(node.X, node.Y);
        context.DrawEllipse(fill, pen, center, NodeRadius, NodeRadius);
        DrawText(context, node.Label, new Point(node.X, node.Y - 9), 14, Brush.Parse("#0F172A"), centered: true);
    }

    private void DrawEdgeLabel(DrawingContext context, GraphEdge edge, Point center)
    {
        if (!ShowEdgeLabels)
        {
            return;
        }

        var text = ShowCapacities
            ? Step?.EdgeFlows is { } edgeFlows && edgeFlows.TryGetValue(edge.Id, out var flow)
                ? $"поток {Format(flow)}/{Format(edge.Capacity)}"
                : $"пропускная {Format(edge.Capacity)}"
            : $"вес {Format(edge.Weight)}";
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            11,
            Brush.Parse("#334155"));
        var rect = new Rect(
            center.X - formatted.Width / 2 - 6,
            center.Y - formatted.Height / 2 - 3,
            formatted.Width + 12,
            formatted.Height + 6);
        context.DrawRectangle(Brush.Parse("#F8FAFC"), new Pen(Brush.Parse("#CBD5E1"), 0.8), rect, 5);
        context.DrawText(formatted, new Point(rect.X + 6, rect.Y + 3));
    }

    private void DrawDistanceLabel(DrawingContext context, GraphNode node, double distance)
    {
        var value = distance switch
        {
            double.PositiveInfinity => "∞",
            double.NegativeInfinity => "−∞",
            _ => distance.ToString("R", CultureInfo.CurrentCulture)
        };
        var text = new FormattedText(
            $"d = {value}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 12, Brush.Parse("#1E3A8A"));
        var width = text.Width + 12;
        var height = text.Height + 4;
        var left = node.X - width / 2;
        var top = node.Y - NodeRadius - height - 4;
        if (top < 2 || Graph.Edges.Any(edge => edge.SourceId == node.Id && edge.TargetId == node.Id))
        {
            left = node.X + NodeRadius + 4;
            if (left + width > Bounds.Width - 2)
            {
                left = node.X - NodeRadius - width - 4;
            }
            top = node.Y - NodeRadius;
        }

        left = Math.Clamp(left, 2, Math.Max(2, Bounds.Width - width - 2));
        top = Math.Clamp(top, 2, Math.Max(2, Bounds.Height - height - 2));
        var badge = new Rect(left, top, width, height);
        context.DrawRectangle(Brush.Parse("#EFF6FF"), new Pen(Brush.Parse("#93C5FD"), 1), badge, 4);
        context.DrawText(text, new Point(left + 6, top + 2));
    }

    private IBrush EdgeColor(GraphEdge edge)
    {
        if (Step?.ActiveEdges.Contains(edge.Id) == true)
        {
            return Brush.Parse("#F97316");
        }

        if (PathHighlightActive && HighlightedPathEdges.Contains(edge.Id))
        {
            return Brush.Parse("#7C3AED");
        }

        if (Step?.SelectedEdges.Contains(edge.Id) == true)
        {
            return Brush.Parse("#16A34A");
        }

        if (SelectedEdgeId == edge.Id)
        {
            return Brush.Parse("#2563EB");
        }

        return Brush.Parse("#64748B");
    }

    private double EdgeWidth(GraphEdge edge) =>
        Step?.ActiveEdges.Contains(edge.Id) == true || Step?.SelectedEdges.Contains(edge.Id) == true
            || PathHighlightActive && HighlightedPathEdges.Contains(edge.Id) || SelectedEdgeId == edge.Id
                ? 3
                : 1.8;

    private void DrawArrow(DrawingContext context, IBrush brush, Point tip, double angle)
    {
        const double length = 11;
        const double spread = 5;
        var first = new Point(
            tip.X - length * Math.Cos(angle) + spread * Math.Sin(angle),
            tip.Y - length * Math.Sin(angle) - spread * Math.Cos(angle));
        var second = new Point(
            tip.X - length * Math.Cos(angle) - spread * Math.Sin(angle),
            tip.Y - length * Math.Sin(angle) + spread * Math.Cos(angle));
        context.DrawLine(new Pen(brush, 2), tip, first);
        context.DrawLine(new Pen(brush, 2), tip, second);
    }

    private void DrawText(
        DrawingContext context,
        string text,
        Point origin,
        double size,
        IBrush brush,
        bool centered = false)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            size,
            brush);
        var point = centered
            ? new Point(origin.X - formatted.Width / 2, origin.Y)
            : origin;
        context.DrawText(formatted, point);
    }

    private GraphNode? HitTestNode(Point point) =>
        Graph.Nodes
            .OrderByDescending(node => node.Id == SelectedNodeId)
            .FirstOrDefault(node =>
            {
                var dx = point.X - node.X;
                var dy = point.Y - node.Y;
                return dx * dx + dy * dy <= NodeRadius * NodeRadius;
            });

    private GraphEdge? HitTestEdge(Point point)
    {
        GraphEdge? closest = null;
        var bestDistance = 8d;
        foreach (var edge in Graph.Edges.AsEnumerable().Reverse())
        {
            var source = Graph.Nodes.FirstOrDefault(node => node.Id == edge.SourceId);
            var target = Graph.Nodes.FirstOrDefault(node => node.Id == edge.TargetId);
            if (source is null || target is null)
            {
                continue;
            }

            if (source.Id == target.Id)
            {
                var loopX = (point.X - source.X) / 20;
                var loopY = (point.Y - (source.Y - NodeRadius - 13)) / 18;
                if (Math.Abs(Math.Sqrt(loopX * loopX + loopY * loopY) - 1) <= 0.35)
                {
                    return edge;
                }

                continue;
            }

            if (GetEdgeSegment(edge, source, target) is not { } segment)
            {
                continue;
            }

            var distance = DistanceToSegment(point, segment.Start, segment.End);
            if (distance < bestDistance)
            {
                closest = edge;
                bestDistance = distance;
            }
        }

        return closest;
    }

    private (Point Start, Point End, Vector Unit)? GetEdgeSegment(
        GraphEdge edge, GraphNode source, GraphNode target)
    {
        var sourcePoint = new Point(source.X, source.Y);
        var targetPoint = new Point(target.X, target.Y);
        var direction = new Vector(target.X - source.X, target.Y - source.Y);
        var length = direction.Length;
        if (length <= 2 * NodeRadius)
        {
            return null;
        }

        var unit = direction / length;
        var offset = GetOppositeArcOffset(edge.SourceId, edge.TargetId, unit);
        var inset = EdgeInset(offset);
        return (sourcePoint + unit * inset + offset, targetPoint - unit * inset + offset, unit);
    }

    internal Point GetPathMarkerPosition(GraphNode source, GraphNode target, double fraction)
    {
        var start = new Point(source.X, source.Y);
        var direction = new Vector(target.X - source.X, target.Y - source.Y);
        var position = start + direction * fraction;
        var length = direction.Length;
        if (length <= 2 * NodeRadius)
        {
            return position;
        }

        var offset = GetOppositeArcOffset(source.Id, target.Id, direction / length);
        var distanceFromNearestCenter = Math.Min(fraction, 1 - fraction) * length;
        return position + offset * Math.Min(1, distanceFromNearestCenter / EdgeInset(offset));
    }

    private Vector GetOppositeArcOffset(Guid sourceId, Guid targetId, Vector unit)
    {
        var hasReturnArc = Graph.IsDirected && Graph.Edges.Any(other =>
            other.SourceId == targetId && other.TargetId == sourceId);
        return hasReturnArc ? new Vector(-unit.Y, unit.X) * OppositeArcOffset : default;
    }

    private static double EdgeInset(Vector offset) => Math.Sqrt(NodeRadius * NodeRadius - offset.SquaredLength);

    private static double DistanceToSegment(Point point, Point start, Point end)
    {
        var segment = end - start;
        var lengthSquared = segment.X * segment.X + segment.Y * segment.Y;
        if (lengthSquared <= double.Epsilon)
        {
            var dx = point.X - start.X;
            var dy = point.Y - start.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        var relative = point - start;
        var fraction = Math.Clamp((relative.X * segment.X + relative.Y * segment.Y) / lengthSquared, 0, 1);
        var closest = start + segment * fraction;
        var offset = point - closest;
        return Math.Sqrt(offset.X * offset.X + offset.Y * offset.Y);
    }

    private static string Format(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);

}
