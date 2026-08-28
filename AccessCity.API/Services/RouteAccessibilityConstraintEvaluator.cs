using AccessCity.API.Models;
using NetTopologySuite.Geometries;

namespace AccessCity.API.Services;

/// <summary>
/// Evaluates a routed path against accessibility constraints using graph edge
/// attributes (stairs, kerb, width, surface), not turn-by-turn instruction text.
/// </summary>
public static class RouteAccessibilityConstraintEvaluator
{
    public const double ZeroLengthMaxMetres = 8.0;

    public static IReadOnlyList<string> Evaluate(
        IReadOnlyList<GraphEdge> pathEdges,
        RouteAccessibilityConstraints constraints,
        double routedDistanceMetres,
        double pedestrianShortestMetres)
    {
        var violations = new List<string>();
        var edges = pathEdges ?? Array.Empty<GraphEdge>();

        if (constraints.ExpectZeroLength)
        {
            if (routedDistanceMetres > ZeroLengthMaxMetres)
            {
                violations.Add(
                    $"expected near-zero length route but distance was {routedDistanceMetres:F1}m");
            }

            return violations;
        }

        if (edges.Count == 0 && routedDistanceMetres > ZeroLengthMaxMetres)
        {
            violations.Add("routed path has no inspectable graph edges");
        }

        if (constraints.MustAvoidStairs)
        {
            var stairs = edges.Count(edge => edge.HasStairs);
            if (stairs > 0)
            {
                violations.Add($"mustAvoidStairs: path uses {stairs} stair edge(s) (HasStairs=true)");
            }
        }

        if (constraints.MustAvoidBarriers)
        {
            var barriers = edges.Count(edge => edge.HasBarrier);
            if (barriers > 0)
            {
                violations.Add($"mustAvoidBarriers: path uses {barriers} barrier edge(s)");
            }
        }

        if (constraints.MustAvoidSteep)
        {
            var steep = edges.Count(edge => edge.IsSteep);
            if (steep > 0)
            {
                violations.Add($"mustAvoidSteep: path uses {steep} steep edge(s)");
            }
        }

        if (constraints.MustAvoidConstruction)
        {
            var construction = edges.Count(edge => edge.IsUnderConstruction);
            if (construction > 0)
            {
                violations.Add($"mustAvoidConstruction: path uses {construction} construction edge(s)");
            }
        }

        if (constraints.MustHaveCrossings && edges.Count > 0 && edges.All(edge => !edge.HasCrossing))
        {
            violations.Add("mustHaveCrossings: no traversed edge has a marked crossing");
        }

        if (constraints.PreferSmoothSurface)
        {
            var rough = edges.Count(IsRoughSurface);
            if (rough > 0)
            {
                violations.Add($"preferSmoothSurface: path uses {rough} cobblestone/gravel/unpaved edge(s)");
            }
        }

        if (constraints.MaxKerbHeightCm is { } maxKerbCm)
        {
            var maxKerbMetres = maxKerbCm / 100.0;
            var over = edges.Where(edge => edge.KerbHeight > maxKerbMetres + 1e-6).ToArray();
            if (over.Length > 0)
            {
                var worst = over.Max(edge => edge.KerbHeight);
                violations.Add(
                    $"maxKerbHeightCm {maxKerbCm}: path includes kerb {worst * 100:F1}cm");
            }
        }

        if (constraints.MinWidthMetres is { } minWidth)
        {
            var narrow = edges.Where(edge => edge.WidthMetres.HasValue && edge.WidthMetres.Value + 1e-6 < minWidth)
                .ToArray();
            if (narrow.Length > 0)
            {
                var worst = narrow.Min(edge => edge.WidthMetres!.Value);
                violations.Add($"minWidthMetres {minWidth}: path includes width {worst:F2}m");
            }
        }

        if (pedestrianShortestMetres > 0.5 && constraints.MaxDistanceDeltaPercent >= 0)
        {
            var allowed = pedestrianShortestMetres * (1.0 + constraints.MaxDistanceDeltaPercent / 100.0);
            if (routedDistanceMetres > allowed + 1.0)
            {
                var factor = routedDistanceMetres / pedestrianShortestMetres;
                violations.Add(
                    $"maxDistanceDeltaPercent {constraints.MaxDistanceDeltaPercent}: " +
                    $"routed {routedDistanceMetres:F1}m is {factor:F2}× pedestrian shortest {pedestrianShortestMetres:F1}m " +
                    $"(allowed {allowed:F1}m)");
            }
        }

        return violations;
    }

    public static List<string> PreferencesFrom(RouteAccessibilityConstraints constraints)
    {
        var preferences = new List<string>();
        if (constraints.MustAvoidStairs)
        {
            preferences.Add("avoid-stairs");
        }

        if (constraints.MustAvoidSteep)
        {
            preferences.Add("avoid-steep-hills");
        }

        if (constraints.MustAvoidConstruction)
        {
            preferences.Add("avoid-construction");
        }

        if (constraints.PreferSmoothSurface)
        {
            preferences.Add("avoid-cobblestone");
        }

        return preferences;
    }

    private static bool IsRoughSurface(GraphEdge edge)
    {
        var surface = edge.SurfaceType?.Trim().ToLowerInvariant() ?? "";
        return surface is "cobblestone" or "sett" or "gravel" or "unpaved" or "sand" or "dirt" or "earth";
    }
}

/// <summary>
/// Maps a coordinate polyline back onto graph edges so tests can inspect OSM tags,
/// not instruction strings.
/// </summary>
public static class RouteGraphPathInspector
{
    public const double DefaultSnapMetres = 35.0;

    public static bool CanSnap(
        IReadOnlyDictionary<long, GraphNode> nodes,
        Coordinate start,
        Coordinate end,
        double maxSnapMetres = DefaultSnapMetres) =>
        FindNearestId(nodes, start, maxSnapMetres) is not null
        && FindNearestId(nodes, end, maxSnapMetres) is not null;

    public static IReadOnlyList<GraphEdge> EdgesAlongCoordinates(
        IReadOnlyDictionary<long, GraphNode> nodes,
        IReadOnlyList<Coordinate> path,
        double maxSnapMetres = DefaultSnapMetres)
    {
        if (path.Count < 2)
        {
            return Array.Empty<GraphEdge>();
        }

        var nodeIds = new List<long>();
        foreach (var coordinate in path)
        {
            var id = FindNearestId(nodes, coordinate, maxSnapMetres);
            if (id is null)
            {
                continue;
            }

            if (nodeIds.Count == 0 || nodeIds[^1] != id.Value)
            {
                nodeIds.Add(id.Value);
            }
        }

        return EdgesAlongNodeIds(nodes, nodeIds);
    }

    public static IReadOnlyList<GraphEdge> EdgesAlongNodeIds(
        IReadOnlyDictionary<long, GraphNode> nodes,
        IReadOnlyList<long> nodeIds)
    {
        var edges = new List<GraphEdge>();
        for (var i = 0; i < nodeIds.Count - 1; i++)
        {
            if (nodes.TryGetValue(nodeIds[i], out var from)
                && from.Edges.TryGetValue(nodeIds[i + 1], out var edge))
            {
                edges.Add(edge);
            }
        }

        return edges;
    }

    public static long? FindNearestId(
        IReadOnlyDictionary<long, GraphNode> nodes,
        Coordinate point,
        double maxSnapMetres)
    {
        long? bestId = null;
        var best = double.PositiveInfinity;
        foreach (var node in nodes.Values)
        {
            var distance = RiskScoringService.HaversineDistance(
                point.Y, point.X, node.Location.Y, node.Location.X);
            if (distance < best)
            {
                best = distance;
                bestId = node.Id;
            }
        }

        return best <= maxSnapMetres ? bestId : null;
    }

    public static double PathDistance(IReadOnlyList<GraphEdge> edges) =>
        edges.Sum(edge => edge.DistanceMetres);

    /// <summary>
    /// Distance-shortest walk on the graph (no accessibility time penalties).
    /// Wheelchair detours are compared against this, not against instruction copy.
    /// </summary>
    public static double? ShortestPedestrianDistanceMetres(
        IReadOnlyDictionary<long, GraphNode> nodes,
        Coordinate start,
        Coordinate end,
        double maxSnapMetres = DefaultSnapMetres)
    {
        var startId = FindNearestId(nodes, start, maxSnapMetres);
        var endId = FindNearestId(nodes, end, maxSnapMetres);
        if (startId is null || endId is null)
        {
            return null;
        }

        if (startId == endId)
        {
            return 0;
        }

        var dist = new Dictionary<long, double> { [startId.Value] = 0 };
        var queue = new PriorityQueue<long, double>();
        queue.Enqueue(startId.Value, 0);
        var seen = new HashSet<long>();

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current))
            {
                continue;
            }

            if (current == endId.Value)
            {
                return dist[current];
            }

            if (!nodes.TryGetValue(current, out var node))
            {
                continue;
            }

            foreach (var (neighbourId, edge) in node.Edges)
            {
                if (seen.Contains(neighbourId) || !nodes.ContainsKey(neighbourId))
                {
                    continue;
                }

                var tentative = dist[current] + edge.DistanceMetres;
                if (tentative < dist.GetValueOrDefault(neighbourId, double.MaxValue))
                {
                    dist[neighbourId] = tentative;
                    queue.Enqueue(neighbourId, tentative);
                }
            }
        }

        return null;
    }
}
