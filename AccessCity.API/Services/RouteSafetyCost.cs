using AccessCity.API.Models;
using AccessCity.API.Services.External;
using NetTopologySuite.Geometries;

namespace AccessCity.API.Services;

/// <summary>
/// Single deterministic cost function for graph A* and OSRM/alternative rescoring.
/// Hazard risk always comes from <see cref="IHazardRiskGrid"/> (H3 in production) with
/// <see cref="IRiskScoringService.QuickRisk"/> only as a cold-start fallback.
/// Obstacle penalties use the same 50 m snap policy and <see cref="RouteEdgeCostModel"/>.
/// Live vision and time-varying predictive signals are not used here.
/// </summary>
public static class RouteSafetyCost
{
    public const double ObstacleSnapMetres = 50.0;
    public const double HazardQueryRadiusMetres = 200.0;
    public const double MaxHeuristicSpeedMetresPerSecond = 2.0;
    private const double MinimumCostMultiplier = 0.8;
    private const double WalkingSpeedMetresPerSecond = 1.3;

    private static readonly Dictionary<string, Func<GraphEdge, double>> CostModifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["low-light-penalty"] = e => 1.0 + (1.0 - e.LightingQuality) * 0.5,
        ["prefer-crossings"] = e => e.HasCrossing ? 0.85 : 1.15,
        ["avoid-reported-hazards"] = e => 1.0 + Math.Clamp(e.BaseSafetyCost, 0.0, 1.0) * 2.0,
        ["avoid-construction"] = e => e.IsUnderConstruction ? 4.0 : 1.0,
        ["avoid-cobblestone"] = e => e.SurfaceType is "cobblestone" or "sett" ? 2.5 : 1.0,
        ["avoid-steep-hills"] = e => e.IsSteep ? 2.0 : 1.0,
    };

    public static double SampleHazardRisk(
        IHazardRiskGrid? hazardGrid,
        IRiskScoringService? riskService,
        double latitude,
        double longitude,
        IEnumerable<HazardReport> hazards)
    {
        if (hazardGrid is { IsReady: true })
        {
            return hazardGrid.GetRisk(latitude, longitude);
        }

        return riskService?.QuickRisk(latitude, longitude, hazards, HazardQueryRadiusMetres) ?? 0.0;
    }

    public static double EvaluateEdge(
        GraphEdge edge,
        GraphNode fromNode,
        GraphNode toNode,
        RouteRequest request,
        IHazardRiskGrid? hazardGrid,
        IRiskScoringService? riskService,
        IReadOnlyList<HazardReport> hazards,
        Dictionary<(long From, long To), double>? riskMemo = null)
    {
        double w = Math.Clamp(request.SafetyWeight, 0.0, 1.0);
        double baseSeconds = edge.DistanceMetres / ResolveProfileSpeed(request.Profile);

        var riskKey = fromNode.Id <= toNode.Id
            ? (fromNode.Id, toNode.Id)
            : (toNode.Id, fromNode.Id);
        riskMemo ??= new Dictionary<(long From, long To), double>();
        if (!riskMemo.TryGetValue(riskKey, out var liveRisk))
        {
            double midLat = (fromNode.Location.Y + toNode.Location.Y) / 2.0;
            double midLon = (fromNode.Location.X + toNode.Location.X) / 2.0;
            liveRisk = SampleHazardRisk(hazardGrid, riskService, midLat, midLon, hazards);
            riskMemo[riskKey] = liveRisk;
        }

        double edgeRisk = Math.Clamp((edge.BaseSafetyCost + liveRisk) / 2.0, 0.0, 1.0);
        double riskPenaltySeconds = baseSeconds * edgeRisk * 4.0 * w;
        double accessibilityPenaltySeconds = Math.Max(
            0,
            RouteEdgeCostModel.ResolveTraversalSeconds(edge, request.Profile) - baseSeconds) * w;

        double modifier = 1.0;
        foreach (var pref in request.Preferences)
        {
            if (CostModifiers.TryGetValue(pref, out var fn))
            {
                modifier *= fn(edge);
            }
        }

        modifier = Math.Max(MinimumCostMultiplier, modifier);
        var cost = (baseSeconds + riskPenaltySeconds + accessibilityPenaltySeconds) * modifier;
        return Math.Max(cost, edge.DistanceMetres / MaxHeuristicSpeedMetresPerSecond);
    }

    /// <summary>
    /// Score a polyline with the same per-edge function A* uses.
    /// When a route graph is present, coordinates are snapped to nodes within
    /// <see cref="ObstacleSnapMetres"/> and unique recovered edges are summed.
    /// A graph path converted to node coordinates therefore ranks identically to
    /// the A* g-score of that path (documented equivalence).
    /// </summary>
    public static double EvaluateGeometry(
        IReadOnlyList<Coordinate> coordinates,
        double distanceMetres,
        RouteRequest request,
        RouteGraphData? graphData,
        IHazardRiskGrid? hazardGrid,
        IRiskScoringService? riskService,
        IReadOnlyList<HazardReport> hazards)
    {
        if (coordinates.Count < 2)
        {
            return 0;
        }

        var reconstructed = TryReconstructEdges(coordinates, graphData);
        if (reconstructed.Count > 0)
        {
            var memo = new Dictionary<(long From, long To), double>();
            double total = 0;
            foreach (var step in reconstructed)
            {
                total += EvaluateEdge(
                    step.Edge,
                    step.From,
                    step.To,
                    request,
                    hazardGrid,
                    riskService,
                    hazards,
                    memo);
            }

            return total;
        }

        return EvaluateUnmatchedPolyline(
            coordinates,
            distanceMetres,
            request,
            hazardGrid,
            riskService,
            hazards);
    }

    public static double ScoreRoute(
        OsrmRouteResult route,
        RouteRequest request,
        RouteGraphData? graphData,
        IHazardRiskGrid? hazardGrid,
        IRiskScoringService? riskService,
        IReadOnlyList<HazardReport> hazards) =>
        EvaluateGeometry(
            route.Coordinates,
            route.DistanceMetres,
            request,
            graphData,
            hazardGrid,
            riskService,
            hazards);

    public static double SumPathCost(
        IReadOnlyList<long> path,
        IReadOnlyDictionary<long, GraphNode> graph,
        RouteRequest request,
        IHazardRiskGrid? hazardGrid,
        IRiskScoringService? riskService,
        IReadOnlyList<HazardReport> hazards)
    {
        if (path.Count < 2)
        {
            return 0;
        }

        var memo = new Dictionary<(long From, long To), double>();
        double total = 0;
        for (var i = 0; i < path.Count - 1; i++)
        {
            if (!graph.TryGetValue(path[i], out var fromNode)
                || !graph.TryGetValue(path[i + 1], out var toNode)
                || !fromNode.Edges.TryGetValue(path[i + 1], out var edge))
            {
                continue;
            }

            total += EvaluateEdge(edge, fromNode, toNode, request, hazardGrid, riskService, hazards, memo);
        }

        return total;
    }

    public static GraphNode? FindNearestNode(
        RouteGraphData graphData,
        Coordinate point,
        double maxDistanceMetres)
    {
        if (graphData.Nodes.Count == 0)
        {
            return null;
        }

        var candidates = double.IsFinite(maxDistanceMetres)
            ? FindNodesNear(graphData, point, maxDistanceMetres)
            : graphData.Nodes.Values;

        GraphNode? best = null;
        var bestDist = maxDistanceMetres;
        foreach (var node in candidates)
        {
            var dist = RiskScoringService.HaversineDistance(
                point.Y, point.X, node.Location.Y, node.Location.X);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = node;
            }
        }

        return best;
    }

    public static IEnumerable<GraphNode> FindNodesNear(
        RouteGraphData graphData,
        Coordinate point,
        double radiusMetres)
    {
        if (graphData.SpatialBuckets.Count == 0 || graphData.SpatialBucketSizeDegrees <= 0)
        {
            return graphData.Nodes.Values.Where(node =>
                RiskScoringService.HaversineDistance(
                    point.Y, point.X, node.Location.Y, node.Location.X) <= radiusMetres);
        }

        var bucketSize = graphData.SpatialBucketSizeDegrees;
        var origin = (
            X: (int)Math.Floor(point.X / bucketSize),
            Y: (int)Math.Floor(point.Y / bucketSize));
        var bucketRadius = Math.Max(1, (int)Math.Ceiling((radiusMetres / 111_320.0) / bucketSize) + 1);
        var nodes = new List<GraphNode>();

        for (var dx = -bucketRadius; dx <= bucketRadius; dx++)
        {
            for (var dy = -bucketRadius; dy <= bucketRadius; dy++)
            {
                if (!graphData.SpatialBuckets.TryGetValue((origin.X + dx, origin.Y + dy), out var nodeIds))
                {
                    continue;
                }

                foreach (var nodeId in nodeIds)
                {
                    if (!graphData.Nodes.TryGetValue(nodeId, out var node))
                    {
                        continue;
                    }

                    var dist = RiskScoringService.HaversineDistance(
                        point.Y, point.X, node.Location.Y, node.Location.X);
                    if (dist <= radiusMetres)
                    {
                        nodes.Add(node);
                    }
                }
            }
        }

        return nodes;
    }

    public static double DistancePointToSegmentMetres(Coordinate point, Coordinate a, Coordinate b)
    {
        var lat0 = point.Y * Math.PI / 180.0;
        var metresPerDegreeLon = 111_320.0 * Math.Max(0.1, Math.Cos(lat0));
        const double metresPerDegreeLat = 111_320.0;

        var ax = (a.X - point.X) * metresPerDegreeLon;
        var ay = (a.Y - point.Y) * metresPerDegreeLat;
        var bx = (b.X - point.X) * metresPerDegreeLon;
        var by = (b.Y - point.Y) * metresPerDegreeLat;

        var dx = bx - ax;
        var dy = by - ay;
        var lenSq = dx * dx + dy * dy;
        if (lenSq <= 1e-9)
        {
            return Math.Sqrt(ax * ax + ay * ay);
        }

        var t = Math.Clamp(-(ax * dx + ay * dy) / lenSq, 0.0, 1.0);
        var closestX = ax + t * dx;
        var closestY = ay + t * dy;
        return Math.Sqrt(closestX * closestX + closestY * closestY);
    }

    public static double DistancePointToLineMetres(Coordinate point, LineString line)
    {
        if (line.Coordinates.Length == 0)
        {
            return double.PositiveInfinity;
        }

        if (line.Coordinates.Length == 1)
        {
            return RiskScoringService.HaversineDistance(
                point.Y, point.X, line.Coordinates[0].Y, line.Coordinates[0].X);
        }

        var best = double.PositiveInfinity;
        for (var i = 0; i < line.Coordinates.Length - 1; i++)
        {
            best = Math.Min(best, DistancePointToSegmentMetres(point, line.Coordinates[i], line.Coordinates[i + 1]));
        }

        return best;
    }

    public static double ResolveProfileSpeed(string? profile) => profile switch
    {
        "manual-wheelchair" => 0.9,
        "power-wheelchair" => 1.1,
        "stroller" => 1.1,
        _ => WalkingSpeedMetresPerSecond
    };

    private static List<ReconstructedEdge> TryReconstructEdges(
        IReadOnlyList<Coordinate> coordinates,
        RouteGraphData? graphData)
    {
        var recovered = new List<ReconstructedEdge>();
        if (graphData is null || !graphData.HasCoverage || coordinates.Count < 2)
        {
            return recovered;
        }

        var seen = new HashSet<(long From, long To)>();
        GraphNode? previous = null;
        foreach (var coordinate in coordinates)
        {
            var node = FindNearestNode(graphData, coordinate, ObstacleSnapMetres);
            if (node is null)
            {
                continue;
            }

            if (previous is not null && previous.Id != node.Id)
            {
                if (TryGetDirectedEdge(previous, node, out var from, out var to, out var edge)
                    && seen.Add((from.Id, to.Id)))
                {
                    recovered.Add(new ReconstructedEdge(from, to, edge));
                }
            }

            previous = node;
        }

        return recovered;
    }

    private static bool TryGetDirectedEdge(
        GraphNode left,
        GraphNode right,
        out GraphNode from,
        out GraphNode to,
        out GraphEdge edge)
    {
        if (left.Edges.TryGetValue(right.Id, out edge!))
        {
            from = left;
            to = right;
            return true;
        }

        if (right.Edges.TryGetValue(left.Id, out edge!))
        {
            from = right;
            to = left;
            return true;
        }

        from = left;
        to = right;
        edge = null!;
        return false;
    }

    private static double EvaluateUnmatchedPolyline(
        IReadOnlyList<Coordinate> coordinates,
        double distanceMetres,
        RouteRequest request,
        IHazardRiskGrid? hazardGrid,
        IRiskScoringService? riskService,
        IReadOnlyList<HazardReport> hazards)
    {
        var memo = new Dictionary<(long From, long To), double>();
        double total = 0;
        double accounted = 0;
        long nextId = -1;

        for (var i = 0; i < coordinates.Count - 1; i++)
        {
            var fromCoord = coordinates[i];
            var toCoord = coordinates[i + 1];
            var segDist = RiskScoringService.EquirectangularDistance(
                fromCoord.Y, fromCoord.X, toCoord.Y, toCoord.X);
            if (segDist < 0.1)
            {
                continue;
            }

            accounted += segDist;
            var fromNode = new GraphNode { Id = nextId--, Location = fromCoord };
            var toNode = new GraphNode { Id = nextId--, Location = toCoord };
            var edge = new GraphEdge
            {
                TargetNodeId = toNode.Id,
                DistanceMetres = segDist
            };
            RouteEdgeCostModel.PopulateTraversalWeights(edge);
            total += EvaluateEdge(edge, fromNode, toNode, request, hazardGrid, riskService, hazards, memo);
        }

        if (accounted < 0.1 && distanceMetres > 0)
        {
            var fromNode = new GraphNode { Id = -1, Location = coordinates[0] };
            var toNode = new GraphNode { Id = -2, Location = coordinates[^1] };
            var edge = new GraphEdge
            {
                TargetNodeId = toNode.Id,
                DistanceMetres = distanceMetres
            };
            RouteEdgeCostModel.PopulateTraversalWeights(edge);
            return EvaluateEdge(edge, fromNode, toNode, request, hazardGrid, riskService, hazards, memo);
        }

        return total;
    }

    private readonly record struct ReconstructedEdge(GraphNode From, GraphNode To, GraphEdge Edge);
}
