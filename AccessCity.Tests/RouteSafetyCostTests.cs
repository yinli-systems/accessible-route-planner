using AccessCity.API.Models;
using AccessCity.API.Services;
using NetTopologySuite.Geometries;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class RouteSafetyCostTests
{
    [Fact]
    public void Graph_path_cost_matches_ScoreRoute_on_the_same_geometry()
    {
        var graph = BuildDiamondGraph(out var start, out var clearMid, out var blockedMid, out var end);
        var request = new RouteRequest
        {
            Start = start.Location,
            End = end.Location,
            Profile = "standard",
            SafetyWeight = 0.8
        };
        var hazards = Array.Empty<HazardReport>();
        var clearPath = new[] { start.Id, clearMid.Id, end.Id };
        var blockedPath = new[] { start.Id, blockedMid.Id, end.Id };

        var clearSearchCost = RouteSafetyCost.SumPathCost(clearPath, graph.Nodes, request, null, null, hazards);
        var blockedSearchCost = RouteSafetyCost.SumPathCost(blockedPath, graph.Nodes, request, null, null, hazards);

        var clearGeometryCost = RouteSafetyCost.EvaluateGeometry(
            PathCoordinates(graph, clearPath),
            PathDistance(graph, clearPath),
            request,
            graph,
            null,
            null,
            hazards);
        var blockedGeometryCost = RouteSafetyCost.EvaluateGeometry(
            PathCoordinates(graph, blockedPath),
            PathDistance(graph, blockedPath),
            request,
            graph,
            null,
            null,
            hazards);

        Assert.Equal(clearSearchCost, clearGeometryCost, precision: 6);
        Assert.Equal(blockedSearchCost, blockedGeometryCost, precision: 6);
        Assert.True(blockedSearchCost > clearSearchCost, "Barrier path should rank worse than the clear path.");
        Assert.True(blockedGeometryCost > clearGeometryCost);
        Assert.Equal(Math.Sign(blockedSearchCost - clearSearchCost), Math.Sign(blockedGeometryCost - clearGeometryCost));
    }

    [Fact]
    public void Hazard_grid_risk_is_shared_by_edge_cost_and_geometry_score()
    {
        var graph = BuildDiamondGraph(out var start, out var clearMid, out _, out var end);
        var hazard = new HazardReport
        {
            Id = Guid.NewGuid(),
            Location = new Point(clearMid.Location.X, clearMid.Location.Y) { SRID = 4326 },
            Type = "construction",
            Status = HazardStatus.Reported,
            ReportedAt = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var index = new HazardSpatialIndex();
        index.Rebuild(new[] { hazard });
        var grid = new H3HazardRiskGrid();
        grid.Rebuild(index);

        var request = new RouteRequest
        {
            Start = start.Location,
            End = end.Location,
            Profile = "standard",
            SafetyWeight = 1.0
        };
        var path = new[] { start.Id, clearMid.Id, end.Id };
        var hazards = new[] { hazard };

        var searchCost = RouteSafetyCost.SumPathCost(path, graph.Nodes, request, grid, null, hazards);
        var geometryCost = RouteSafetyCost.EvaluateGeometry(
            PathCoordinates(graph, path),
            PathDistance(graph, path),
            request,
            graph,
            grid,
            null,
            hazards);
        var emptyIndex = new HazardSpatialIndex();
        emptyIndex.Rebuild(Array.Empty<HazardReport>());
        var emptyGrid = new H3HazardRiskGrid();
        emptyGrid.Rebuild(emptyIndex);
        var withoutHazards = RouteSafetyCost.SumPathCost(
            path, graph.Nodes, request, emptyGrid, null, Array.Empty<HazardReport>());

        Assert.Equal(searchCost, geometryCost, precision: 6);
        Assert.True(searchCost > withoutHazards);
    }

    private static RouteGraphData BuildDiamondGraph(
        out GraphNode start,
        out GraphNode clearMid,
        out GraphNode blockedMid,
        out GraphNode end)
    {
        start = new GraphNode { Id = 1, Location = new Coordinate(-1.89040, 52.48620) };
        clearMid = new GraphNode { Id = 2, Location = new Coordinate(-1.88950, 52.48620) };
        blockedMid = new GraphNode { Id = 3, Location = new Coordinate(-1.89040, 52.48670) };
        end = new GraphNode { Id = 4, Location = new Coordinate(-1.88860, 52.48620) };

        start.Edges[clearMid.Id] = BuildEdge(start, clearMid, hasBarrier: false);
        clearMid.Edges[end.Id] = BuildEdge(clearMid, end, hasBarrier: false);
        start.Edges[blockedMid.Id] = BuildEdge(start, blockedMid, hasBarrier: true);
        blockedMid.Edges[end.Id] = BuildEdge(blockedMid, end, hasBarrier: false);

        return new RouteGraphData
        {
            Nodes = new Dictionary<long, GraphNode>
            {
                [start.Id] = start,
                [clearMid.Id] = clearMid,
                [blockedMid.Id] = blockedMid,
                [end.Id] = end
            }
        };
    }

    private static GraphEdge BuildEdge(GraphNode from, GraphNode to, bool hasBarrier)
    {
        var distance = RiskScoringService.HaversineDistance(
            from.Location.Y, from.Location.X, to.Location.Y, to.Location.X);
        var cost = RouteEdgeCostModel.Compute(
            distance,
            "asphalt",
            "good",
            hasStairs: false,
            hasBarrier,
            kerbHeight: 0,
            widthMetres: 1.8,
            isSteep: false,
            access: null);
        var edge = new GraphEdge
        {
            TargetNodeId = to.Id,
            DistanceMetres = distance,
            SurfaceType = "asphalt",
            Smoothness = "good",
            WidthMetres = 1.8,
            HasBarrier = hasBarrier,
            AccessibilityCostVersion = cost.Version,
            StandardAccessibilityPenaltySeconds = cost.StandardAccessibilityPenaltySeconds,
            WheelchairAccessibilityPenaltySeconds = cost.WheelchairAccessibilityPenaltySeconds,
            StrollerAccessibilityPenaltySeconds = cost.StrollerAccessibilityPenaltySeconds,
            AccessibilityDataQuality = cost.AccessibilityDataQuality
        };
        RouteEdgeCostModel.PopulateTraversalWeights(edge);
        return edge;
    }

    private static Coordinate[] PathCoordinates(RouteGraphData graph, IReadOnlyList<long> path) =>
        path.Select(id => graph.Nodes[id].Location).ToArray();

    private static double PathDistance(RouteGraphData graph, IReadOnlyList<long> path)
    {
        double total = 0;
        for (var i = 0; i < path.Count - 1; i++)
        {
            total += graph.Nodes[path[i]].Edges[path[i + 1]].DistanceMetres;
        }

        return total;
    }
}
