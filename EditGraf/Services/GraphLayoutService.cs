using EditGraf.Models;
using Microsoft.Msagl.Core;
using Microsoft.Msagl.Core.Geometry.Curves;
using Microsoft.Msagl.Layout.Layered;
using Microsoft.Msagl.Miscellaneous;
using QuikGraph.MSAGL;
using MsaglPoint = Microsoft.Msagl.Core.Geometry.Point;

namespace EditGraf.Services;

public sealed class GraphLayoutService
{
    public void Apply(GraphModel graph, double width = 980, double height = 680)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var quikGraph = GraphAdapter.Create(graph).Graph;
        if (graph.Nodes.Count == 0)
        {
            return;
        }

        if (graph.Nodes.Count == 1 && graph.Edges.Count == 0)
        {
            graph.Nodes[0].X = width / 2;
            graph.Nodes[0].Y = height / 2;
            return;
        }

        var drawingGraph = quikGraph.ToMsaglGraph(id => id.ToString("D"), null, null);
        var drawingNodes = graph.Nodes.ToDictionary(
            node => node.Id,
            node => drawingGraph.FindNode(node.Id.ToString("D"))
                ?? throw new InvalidOperationException("MSAGL did not create a node for the graph model."));
        foreach (var node in graph.Nodes)
        {
            drawingNodes[node.Id].LabelText = node.Label;
        }

        drawingGraph.CreateGeometryGraph();
        foreach (var drawingNode in drawingNodes.Values)
        {
            drawingNode.GeometryNode.BoundaryCurve =
                CurveFactory.CreateRectangle(80, 40, new MsaglPoint(0, 0));
        }

        var settings = new SugiyamaLayoutSettings();
        drawingGraph.LayoutAlgorithmSettings = settings;
        LayoutHelpers.CalculateLayout(
            drawingGraph.GeometryGraph,
            settings,
            new CancelToken(),
            null);

        var bounds = drawingGraph.GeometryGraph.BoundingBox;
        var margin = 52d;
        var usableWidth = Math.Max(1, width - margin * 2);
        var usableHeight = Math.Max(1, height - margin * 2);
        var scaleX = usableWidth / Math.Max(1, bounds.Width);
        var scaleY = usableHeight / Math.Max(1, bounds.Height);
        var scale = Math.Min(scaleX, scaleY);
        var offsetX = (width - bounds.Width * scale) / 2;
        var offsetY = (height - bounds.Height * scale) / 2;

        foreach (var node in graph.Nodes)
        {
            var center = drawingNodes[node.Id].GeometryNode.Center;
            node.X = offsetX + (center.X - bounds.Left) * scale;
            node.Y = offsetY + (bounds.Top - center.Y) * scale;
        }
    }
}
