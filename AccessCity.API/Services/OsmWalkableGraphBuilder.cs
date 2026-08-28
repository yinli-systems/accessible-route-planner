using System.Globalization;
using System.Text.Json;
using AccessCity.API.Models;
using NetTopologySuite.Geometries;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;

namespace AccessCity.API.Services;

public enum OsmSidewalkPresence
{
    Untagged,
    None,
    Left,
    Right,
    Both,
    Separate
}

public enum OsmWalkableArcKind
{
    Pedestrian,
    Carriageway,
    GeneratedSidewalk,
    KerbCrossing,
    SidewalkConnector
}

public enum OsmSidewalkSide
{
    Left = 1,
    Right = 2
}

public sealed class OsmNodeInput
{
    public long Id { get; init; }
    public double Lon { get; init; }
    public double Lat { get; init; }
    public IReadOnlyDictionary<string, string> Tags { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class OsmWayInput
{
    public long Id { get; init; }
    public IReadOnlyList<long> NodeIds { get; init; } = Array.Empty<long>();
    public IReadOnlyDictionary<string, string> Tags { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class OsmWalkableArc
{
    public long FromNodeId { get; init; }
    public long ToNodeId { get; init; }
    public double FromLon { get; init; }
    public double FromLat { get; init; }
    public double ToLon { get; init; }
    public double ToLat { get; init; }
    public long? SourceWayId { get; init; }
    public OsmWalkableArcKind Kind { get; init; }
    public IReadOnlyDictionary<string, string> Tags { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class OsmWalkableNode
{
    public long Id { get; init; }
    public double Lon { get; init; }
    public double Lat { get; init; }
}

public sealed class OsmWalkableGraph
{
    public IReadOnlyList<OsmWalkableNode> Nodes { get; init; } = Array.Empty<OsmWalkableNode>();
    public IReadOnlyList<OsmWalkableArc> Arcs { get; init; } = Array.Empty<OsmWalkableArc>();
}

public sealed record OsmFileExtract(
    Dictionary<long, OsmNodeInput> Nodes,
    List<OsmWayInput> Ways,
    long RecordsSeen);

/// <summary>
/// Shared OSM walkable-graph construction used by PostGIS import and the offline
/// extract profiler. Expands UK <c>sidewalk=*</c> tags into offset pavement edges
/// instead of routing pedestrians along the carriageway centreline.
/// </summary>
public static class OsmWalkableGraphBuilder
{
    public const double DefaultSidewalkWidthMetres = 1.5;
    public const double MappedSidewalkMatchMetres = 15.0;
    public const double MappedSidewalkAlignmentThreshold = 0.75;

    private static readonly HashSet<string> WalkableHighways = new(StringComparer.OrdinalIgnoreCase)
    {
        "footway", "path", "pedestrian", "living_street", "service", "residential",
        "unclassified", "tertiary", "secondary", "primary", "track", "steps", "crossing"
    };

    private static readonly HashSet<string> ExcludedHighways = new(StringComparer.OrdinalIgnoreCase)
    {
        "motorway", "motorway_link", "trunk", "trunk_link", "proposed", "construction"
    };

    private static readonly HashSet<string> PedestrianHighways = new(StringComparer.OrdinalIgnoreCase)
    {
        "footway", "path", "pedestrian", "living_street", "steps", "crossing"
    };

    public static OsmWalkableGraph Build(
        IReadOnlyDictionary<long, OsmNodeInput> nodes,
        IReadOnlyList<OsmWayInput> ways)
    {
        var coords = new Dictionary<long, (double Lon, double Lat)>(nodes.Count);
        var nodeTags = new Dictionary<long, IReadOnlyDictionary<string, string>>(nodes.Count);
        foreach (var (id, node) in nodes)
        {
            coords[id] = (node.Lon, node.Lat);
            if (node.Tags.Count > 0)
            {
                nodeTags[id] = node.Tags;
            }
        }

        return Build(coords, ways, nodeTags);
    }

    public static OsmWalkableGraph Build(
        IReadOnlyDictionary<long, (double Lon, double Lat)> coords,
        IReadOnlyList<OsmWayInput> ways,
        IReadOnlyDictionary<long, IReadOnlyDictionary<string, string>>? nodeTags = null)
    {
        var pedestrianWays = new List<OsmWayInput>();
        var carriagewayWays = new List<OsmWayInput>();
        foreach (var way in ways)
        {
            if (!IsWalkable(way.Tags))
            {
                continue;
            }

            if (IsPedestrianWay(way.Tags))
            {
                pedestrianWays.Add(way);
            }
            else
            {
                carriagewayWays.Add(way);
            }
        }

        var mappedSidewalks = pedestrianWays
            .Where(way => IsMappedSidewalk(way.Tags))
            .ToArray();

        var nodesOut = new Dictionary<long, OsmWalkableNode>();
        var arcs = new List<OsmWalkableArc>();
        var sidewalkSidesByOsmNode = new Dictionary<long, HashSet<OsmSidewalkSide>>();
        var osmNodesUsedByPedestrian = new HashSet<long>();
        var osmNodesUsedByCarriageway = new HashSet<long>();
        var junctionCounts = new Dictionary<long, int>();

        foreach (var way in pedestrianWays.Concat(carriagewayWays))
        {
            foreach (var nodeId in UniqueResolvedNodes(way, coords))
            {
                junctionCounts[nodeId] = junctionCounts.GetValueOrDefault(nodeId) + 1;
            }
        }

        foreach (var way in pedestrianWays)
        {
            AddWayAsIs(
                way,
                coords,
                nodesOut,
                arcs,
                OsmWalkableArcKind.Pedestrian,
                osmNodesUsedByPedestrian);
        }

        foreach (var way in carriagewayWays)
        {
            var presence = ParseSidewalkPresence(way.Tags);
            switch (presence)
            {
                case OsmSidewalkPresence.Left:
                    ExpandSidewalks(
                        way,
                        coords,
                        nodesOut,
                        arcs,
                        sidewalkSidesByOsmNode,
                        left: true,
                        right: false);
                    break;
                case OsmSidewalkPresence.Right:
                    ExpandSidewalks(
                        way,
                        coords,
                        nodesOut,
                        arcs,
                        sidewalkSidesByOsmNode,
                        left: false,
                        right: true);
                    break;
                case OsmSidewalkPresence.Both:
                    ExpandSidewalks(
                        way,
                        coords,
                        nodesOut,
                        arcs,
                        sidewalkSidesByOsmNode,
                        left: true,
                        right: true);
                    break;
                case OsmSidewalkPresence.Separate:
                    if (!HasParallelMappedSidewalk(way, mappedSidewalks, coords))
                    {
                        ExpandSidewalks(
                            way,
                            coords,
                            nodesOut,
                            arcs,
                            sidewalkSidesByOsmNode,
                            left: true,
                            right: true);
                    }

                    break;
                default:
                    AddWayAsIs(
                        way,
                        coords,
                        nodesOut,
                        arcs,
                        OsmWalkableArcKind.Carriageway,
                        osmNodesUsedByCarriageway);
                    break;
            }
        }

        AddKerbCrossings(
            coords,
            nodeTags,
            nodesOut,
            arcs,
            sidewalkSidesByOsmNode,
            junctionCounts,
            carriagewayWays);
        AddSidewalkConnectors(coords, nodesOut, arcs, sidewalkSidesByOsmNode, osmNodesUsedByPedestrian);

        return new OsmWalkableGraph
        {
            Nodes = nodesOut.Values.OrderBy(node => node.Id).ToArray(),
            Arcs = arcs
        };
    }

    public static Dictionary<long, GraphNode> ToGraphNodes(
        OsmWalkableGraph graph,
        int edgeLimit,
        out bool isTruncated)
    {
        var nodes = new Dictionary<long, GraphNode>(graph.Nodes.Count);
        foreach (var node in graph.Nodes)
        {
            nodes[node.Id] = new GraphNode
            {
                Id = node.Id,
                Location = new Coordinate(node.Lon, node.Lat)
            };
        }

        var edgeCount = 0;
        isTruncated = false;
        var maxEdges = Math.Max(1, edgeLimit);
        foreach (var arc in graph.Arcs)
        {
            if (!nodes.TryGetValue(arc.FromNodeId, out var fromNode))
            {
                fromNode = new GraphNode
                {
                    Id = arc.FromNodeId,
                    Location = new Coordinate(arc.FromLon, arc.FromLat)
                };
                nodes[arc.FromNodeId] = fromNode;
            }

            if (!nodes.ContainsKey(arc.ToNodeId))
            {
                nodes[arc.ToNodeId] = new GraphNode
                {
                    Id = arc.ToNodeId,
                    Location = new Coordinate(arc.ToLon, arc.ToLat)
                };
            }

            var inserted = !fromNode.Edges.ContainsKey(arc.ToNodeId);
            fromNode.Edges[arc.ToNodeId] = CreateGraphEdge(arc);
            if (inserted)
            {
                edgeCount++;
            }

            if (edgeCount >= maxEdges)
            {
                isTruncated = true;
                break;
            }
        }

        return nodes;
    }

    public static OsmFileExtract ReadOsmFile(string filePath, CancellationToken cancellationToken = default)
    {
        var nodes = new Dictionary<long, OsmNodeInput>();
        var ways = new List<OsmWayInput>();
        var recordsSeen = 0L;

        using (var stream = File.OpenRead(filePath))
        {
            foreach (var osmGeo in CreateSource(stream, filePath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                recordsSeen++;
                if (osmGeo is Node node && node.Id.HasValue && node.Longitude.HasValue && node.Latitude.HasValue)
                {
                    nodes[node.Id.Value] = new OsmNodeInput
                    {
                        Id = node.Id.Value,
                        Lon = node.Longitude.Value,
                        Lat = node.Latitude.Value,
                        Tags = ToTagDictionary(node.Tags)
                    };
                }
            }
        }

        using (var stream = File.OpenRead(filePath))
        {
            foreach (var osmGeo in CreateSource(stream, filePath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                recordsSeen++;
                if (osmGeo is Way way && way.Id.HasValue && way.Nodes is { Length: > 0 })
                {
                    ways.Add(new OsmWayInput
                    {
                        Id = way.Id.Value,
                        NodeIds = way.Nodes.ToArray(),
                        Tags = ToTagDictionary(way.Tags)
                    });
                }
            }
        }

        return new OsmFileExtract(nodes, ways, recordsSeen);
    }

    public static RouteEdge CreateRouteEdge(OsmWalkableArc arc, GeometryFactory geometryFactory)
    {
        var fromPoint = geometryFactory.CreatePoint(new Coordinate(arc.FromLon, arc.FromLat));
        var toPoint = geometryFactory.CreatePoint(new Coordinate(arc.ToLon, arc.ToLat));
        var attributes = ComputeEdgeAttributes(arc);
        var line = geometryFactory.CreateLineString(new[] { fromPoint.Coordinate, toPoint.Coordinate });
        return new RouteEdge
        {
            FromNodeId = arc.FromNodeId,
            ToNodeId = arc.ToNodeId,
            SourceWayId = arc.SourceWayId,
            Geometry = line,
            DistanceMetres = attributes.DistanceMetres,
            BaseSafetyCost = attributes.BaseSafetyCost,
            SurfaceType = attributes.Surface,
            HasStairs = attributes.HasStairs,
            HasCrossing = attributes.HasCrossing,
            LightingQuality = attributes.LightingQuality,
            IsSteep = attributes.IsSteep,
            IsUnderConstruction = attributes.IsUnderConstruction,
            KerbHeight = attributes.KerbHeight,
            Smoothness = attributes.Smoothness,
            WidthMetres = attributes.WidthMetres,
            HasTactilePaving = attributes.HasTactilePaving,
            HasBarrier = attributes.HasBarrier,
            Access = attributes.Access,
            AccessibilityCostVersion = attributes.CostProfile.Version,
            StandardAccessibilityPenaltySeconds = attributes.CostProfile.StandardAccessibilityPenaltySeconds,
            WheelchairAccessibilityPenaltySeconds = attributes.CostProfile.WheelchairAccessibilityPenaltySeconds,
            StrollerAccessibilityPenaltySeconds = attributes.CostProfile.StrollerAccessibilityPenaltySeconds,
            AccessibilityDataQuality = attributes.CostProfile.AccessibilityDataQuality,
            Tags = JsonSerializer.SerializeToDocument(arc.Tags)
        };
    }

    public static GraphEdge CreateGraphEdge(OsmWalkableArc arc)
    {
        var attributes = ComputeEdgeAttributes(arc);
        var edge = new GraphEdge
        {
            TargetNodeId = arc.ToNodeId,
            DistanceMetres = attributes.DistanceMetres,
            BaseSafetyCost = attributes.BaseSafetyCost,
            SurfaceType = attributes.Surface,
            HasStairs = attributes.HasStairs,
            HasCrossing = attributes.HasCrossing,
            LightingQuality = attributes.LightingQuality,
            IsSteep = attributes.IsSteep,
            IsUnderConstruction = attributes.IsUnderConstruction,
            KerbHeight = attributes.KerbHeight,
            Smoothness = attributes.Smoothness,
            WidthMetres = attributes.WidthMetres,
            HasTactilePaving = attributes.HasTactilePaving,
            HasBarrier = attributes.HasBarrier,
            Access = attributes.Access,
            AccessibilityCostVersion = attributes.CostProfile.Version,
            StandardAccessibilityPenaltySeconds = attributes.CostProfile.StandardAccessibilityPenaltySeconds,
            WheelchairAccessibilityPenaltySeconds = attributes.CostProfile.WheelchairAccessibilityPenaltySeconds,
            StrollerAccessibilityPenaltySeconds = attributes.CostProfile.StrollerAccessibilityPenaltySeconds,
            AccessibilityDataQuality = attributes.CostProfile.AccessibilityDataQuality,
            Geometry = new[]
            {
                new Coordinate(arc.FromLon, arc.FromLat),
                new Coordinate(arc.ToLon, arc.ToLat)
            }
        };
        RouteEdgeCostModel.PopulateTraversalWeights(edge);
        return edge;
    }

    public static bool IsWalkable(IReadOnlyDictionary<string, string> tags)
    {
        var highway = tags.GetValueOrDefault("highway");
        if (string.IsNullOrWhiteSpace(highway) || ExcludedHighways.Contains(highway))
        {
            return false;
        }

        if (tags.TryGetValue("foot", out var foot) &&
            string.Equals(foot, "no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (tags.TryGetValue("access", out var access) &&
            (string.Equals(access, "no", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(access, "private", StringComparison.OrdinalIgnoreCase)) &&
            !string.Equals(tags.GetValueOrDefault("foot"), "yes", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var barrier = tags.GetValueOrDefault("barrier");
        if (!string.IsNullOrWhiteSpace(barrier) &&
            (string.Equals(barrier, "wall", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(barrier, "fence", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return WalkableHighways.Contains(highway)
            || string.Equals(tags.GetValueOrDefault("foot"), "yes", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tags.GetValueOrDefault("foot"), "designated", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsBidirectionalForWalking(IReadOnlyDictionary<string, string> tags)
    {
        if (string.Equals(tags.GetValueOrDefault("oneway:foot"), "yes", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(tags.GetValueOrDefault("foot:backward"), "no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static OsmSidewalkPresence ParseSidewalkPresence(IReadOnlyDictionary<string, string> tags)
    {
        if (tags.TryGetValue("sidewalk", out var sidewalk) && !string.IsNullOrWhiteSpace(sidewalk))
        {
            return sidewalk.Trim().ToLowerInvariant() switch
            {
                "no" or "none" => OsmSidewalkPresence.None,
                "left" => OsmSidewalkPresence.Left,
                "right" => OsmSidewalkPresence.Right,
                "both" or "yes" => OsmSidewalkPresence.Both,
                "separate" => OsmSidewalkPresence.Separate,
                _ => OsmSidewalkPresence.Untagged
            };
        }

        var left = IsYes(tags.GetValueOrDefault("sidewalk:left"));
        var right = IsYes(tags.GetValueOrDefault("sidewalk:right"));
        if (left && right)
        {
            return OsmSidewalkPresence.Both;
        }

        if (left)
        {
            return OsmSidewalkPresence.Left;
        }

        if (right)
        {
            return OsmSidewalkPresence.Right;
        }

        return OsmSidewalkPresence.Untagged;
    }

    public static long EncodeSidewalkNodeId(long osmNodeId, OsmSidewalkSide side)
    {
        if (osmNodeId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(osmNodeId), "OSM node ids must be positive.");
        }

        return checked(-(osmNodeId * 4 + (int)side));
    }

    public static bool TryDecodeSidewalkNodeId(long nodeId, out long osmNodeId, out OsmSidewalkSide side)
    {
        osmNodeId = 0;
        side = OsmSidewalkSide.Left;
        if (nodeId >= 0)
        {
            return false;
        }

        var packed = -nodeId;
        var sideValue = (int)(packed % 4);
        if (sideValue is not ((int)OsmSidewalkSide.Left or (int)OsmSidewalkSide.Right))
        {
            return false;
        }

        osmNodeId = packed / 4;
        side = (OsmSidewalkSide)sideValue;
        return osmNodeId > 0;
    }

    public static Dictionary<string, string> ToTagDictionary(TagsCollectionBase? tags) =>
        tags is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : tags.ToDictionary(tag => tag.Key, tag => tag.Value, StringComparer.OrdinalIgnoreCase);

    public static bool IsMappedSidewalk(IReadOnlyDictionary<string, string> tags) =>
        string.Equals(tags.GetValueOrDefault("footway"), "sidewalk", StringComparison.OrdinalIgnoreCase)
        || string.Equals(tags.GetValueOrDefault("footway"), "sidepath", StringComparison.OrdinalIgnoreCase);

    private static bool IsPedestrianWay(IReadOnlyDictionary<string, string> tags)
    {
        var highway = tags.GetValueOrDefault("highway");
        return (!string.IsNullOrWhiteSpace(highway) && PedestrianHighways.Contains(highway))
               || IsMappedSidewalk(tags);
    }

    private static IEnumerable<long> UniqueResolvedNodes(
        OsmWayInput way,
        IReadOnlyDictionary<long, (double Lon, double Lat)> coords)
    {
        var seen = new HashSet<long>();
        foreach (var nodeId in way.NodeIds)
        {
            if (coords.ContainsKey(nodeId) && seen.Add(nodeId))
            {
                yield return nodeId;
            }
        }
    }

    private static void AddWayAsIs(
        OsmWayInput way,
        IReadOnlyDictionary<long, (double Lon, double Lat)> coords,
        Dictionary<long, OsmWalkableNode> nodesOut,
        List<OsmWalkableArc> arcs,
        OsmWalkableArcKind kind,
        HashSet<long>? markOsmNodes)
    {
        var resolved = ResolveWayNodes(way, coords);
        if (resolved.Count < 2)
        {
            return;
        }

        var bidirectional = IsBidirectionalForWalking(way.Tags);
        for (var i = 0; i < resolved.Count - 1; i++)
        {
            var from = resolved[i];
            var to = resolved[i + 1];
            UpsertNode(nodesOut, from.Id, from.Lon, from.Lat);
            UpsertNode(nodesOut, to.Id, to.Lon, to.Lat);
            markOsmNodes?.Add(from.Id);
            markOsmNodes?.Add(to.Id);
            AddDirectedPair(arcs, from, to, way.Id, way.Tags, kind, bidirectional);
        }
    }

    private static void ExpandSidewalks(
        OsmWayInput way,
        IReadOnlyDictionary<long, (double Lon, double Lat)> coords,
        Dictionary<long, OsmWalkableNode> nodesOut,
        List<OsmWalkableArc> arcs,
        Dictionary<long, HashSet<OsmSidewalkSide>> sidewalkSidesByOsmNode,
        bool left,
        bool right)
    {
        var resolved = ResolveWayNodes(way, coords);
        if (resolved.Count < 2)
        {
            return;
        }

        var offsetMetres = ResolveSidewalkOffsetMetres(way.Tags);
        var bidirectional = IsBidirectionalForWalking(way.Tags);
        if (left)
        {
            AddOffsetSidewalk(
                way,
                resolved,
                nodesOut,
                arcs,
                sidewalkSidesByOsmNode,
                OsmSidewalkSide.Left,
                offsetMetres,
                bidirectional);
        }

        if (right)
        {
            AddOffsetSidewalk(
                way,
                resolved,
                nodesOut,
                arcs,
                sidewalkSidesByOsmNode,
                OsmSidewalkSide.Right,
                offsetMetres,
                bidirectional);
        }
    }

    private static void AddOffsetSidewalk(
        OsmWayInput way,
        IReadOnlyList<(long Id, double Lon, double Lat)> resolved,
        Dictionary<long, OsmWalkableNode> nodesOut,
        List<OsmWalkableArc> arcs,
        Dictionary<long, HashSet<OsmSidewalkSide>> sidewalkSidesByOsmNode,
        OsmSidewalkSide side,
        double offsetMetres,
        bool bidirectional)
    {
        var offset = OffsetPolyline(resolved, offsetMetres, left: side == OsmSidewalkSide.Left);
        var tags = CreateGeneratedSidewalkTags(way.Tags, side);
        for (var i = 0; i < resolved.Count; i++)
        {
            var sidewalkId = EncodeSidewalkNodeId(resolved[i].Id, side);
            UpsertNode(nodesOut, sidewalkId, offset[i].Lon, offset[i].Lat);
            if (!sidewalkSidesByOsmNode.TryGetValue(resolved[i].Id, out var sides))
            {
                sides = new HashSet<OsmSidewalkSide>();
                sidewalkSidesByOsmNode[resolved[i].Id] = sides;
            }

            sides.Add(side);
        }

        for (var i = 0; i < resolved.Count - 1; i++)
        {
            var from = (EncodeSidewalkNodeId(resolved[i].Id, side), offset[i].Lon, offset[i].Lat);
            var to = (EncodeSidewalkNodeId(resolved[i + 1].Id, side), offset[i + 1].Lon, offset[i + 1].Lat);
            AddDirectedPair(arcs, from, to, way.Id, tags, OsmWalkableArcKind.GeneratedSidewalk, bidirectional);
        }
    }

    private static void AddKerbCrossings(
        IReadOnlyDictionary<long, (double Lon, double Lat)> coords,
        IReadOnlyDictionary<long, IReadOnlyDictionary<string, string>>? nodeTags,
        Dictionary<long, OsmWalkableNode> nodesOut,
        List<OsmWalkableArc> arcs,
        Dictionary<long, HashSet<OsmSidewalkSide>> sidewalkSidesByOsmNode,
        IReadOnlyDictionary<long, int> junctionCounts,
        IReadOnlyList<OsmWayInput> carriagewayWays)
    {
        var endpoints = new HashSet<long>();
        foreach (var way in carriagewayWays)
        {
            var resolved = ResolveWayNodes(way, coords);
            if (resolved.Count < 2)
            {
                continue;
            }

            endpoints.Add(resolved[0].Id);
            endpoints.Add(resolved[^1].Id);
        }

        foreach (var (osmNodeId, sides) in sidewalkSidesByOsmNode)
        {
            if (!sides.Contains(OsmSidewalkSide.Left) || !sides.Contains(OsmSidewalkSide.Right))
            {
                continue;
            }

            var isJunction = junctionCounts.GetValueOrDefault(osmNodeId) >= 2;
            var isEndpoint = endpoints.Contains(osmNodeId);
            var isMarkedCrossing = nodeTags is not null
                && nodeTags.TryGetValue(osmNodeId, out var tags)
                && (string.Equals(tags.GetValueOrDefault("highway"), "crossing", StringComparison.OrdinalIgnoreCase)
                    || tags.ContainsKey("crossing"));
            if (!isJunction && !isEndpoint && !isMarkedCrossing)
            {
                continue;
            }

            var leftId = EncodeSidewalkNodeId(osmNodeId, OsmSidewalkSide.Left);
            var rightId = EncodeSidewalkNodeId(osmNodeId, OsmSidewalkSide.Right);
            if (!nodesOut.TryGetValue(leftId, out var left) || !nodesOut.TryGetValue(rightId, out var right))
            {
                continue;
            }

            var crossingTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["highway"] = "footway",
                ["footway"] = "crossing",
                ["accesscity:generated"] = "kerb_crossing"
            };
            if (nodeTags is not null && nodeTags.TryGetValue(osmNodeId, out var nodeTagSet))
            {
                CopyTag(nodeTagSet, crossingTags, "kerb");
                CopyTag(nodeTagSet, crossingTags, "kerb:height");
                CopyTag(nodeTagSet, crossingTags, "tactile_paving");
                CopyTag(nodeTagSet, crossingTags, "crossing");
            }

            AddDirectedPair(
                arcs,
                (left.Id, left.Lon, left.Lat),
                (right.Id, right.Lon, right.Lat),
                sourceWayId: null,
                crossingTags,
                OsmWalkableArcKind.KerbCrossing,
                bidirectional: true);
        }
    }

    private static void AddSidewalkConnectors(
        IReadOnlyDictionary<long, (double Lon, double Lat)> coords,
        Dictionary<long, OsmWalkableNode> nodesOut,
        List<OsmWalkableArc> arcs,
        Dictionary<long, HashSet<OsmSidewalkSide>> sidewalkSidesByOsmNode,
        HashSet<long> osmNodesUsedByPedestrian)
    {
        foreach (var (osmNodeId, sides) in sidewalkSidesByOsmNode)
        {
            if (!osmNodesUsedByPedestrian.Contains(osmNodeId) || !nodesOut.ContainsKey(osmNodeId))
            {
                continue;
            }

            if (!coords.TryGetValue(osmNodeId, out var origin))
            {
                continue;
            }

            var connectorTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["highway"] = "footway",
                ["footway"] = "crossing",
                ["accesscity:generated"] = "sidewalk_connector"
            };

            foreach (var side in sides)
            {
                var sidewalkId = EncodeSidewalkNodeId(osmNodeId, side);
                if (!nodesOut.TryGetValue(sidewalkId, out var sidewalk))
                {
                    continue;
                }

                AddDirectedPair(
                    arcs,
                    (osmNodeId, origin.Lon, origin.Lat),
                    (sidewalk.Id, sidewalk.Lon, sidewalk.Lat),
                    sourceWayId: null,
                    connectorTags,
                    OsmWalkableArcKind.SidewalkConnector,
                    bidirectional: true);
            }
        }
    }

    private static void AddDirectedPair(
        List<OsmWalkableArc> arcs,
        (long Id, double Lon, double Lat) from,
        (long Id, double Lon, double Lat) to,
        long? sourceWayId,
        IReadOnlyDictionary<string, string> tags,
        OsmWalkableArcKind kind,
        bool bidirectional)
    {
        arcs.Add(CreateArc(from, to, sourceWayId, tags, kind));
        if (bidirectional)
        {
            arcs.Add(CreateArc(to, from, sourceWayId, tags, kind));
        }
    }

    private static OsmWalkableArc CreateArc(
        (long Id, double Lon, double Lat) from,
        (long Id, double Lon, double Lat) to,
        long? sourceWayId,
        IReadOnlyDictionary<string, string> tags,
        OsmWalkableArcKind kind) =>
        new()
        {
            FromNodeId = from.Id,
            ToNodeId = to.Id,
            FromLon = from.Lon,
            FromLat = from.Lat,
            ToLon = to.Lon,
            ToLat = to.Lat,
            SourceWayId = sourceWayId,
            Kind = kind,
            Tags = tags
        };

    private static void UpsertNode(Dictionary<long, OsmWalkableNode> nodes, long id, double lon, double lat)
    {
        if (!nodes.ContainsKey(id))
        {
            nodes[id] = new OsmWalkableNode { Id = id, Lon = lon, Lat = lat };
        }
    }

    private static List<(long Id, double Lon, double Lat)> ResolveWayNodes(
        OsmWayInput way,
        IReadOnlyDictionary<long, (double Lon, double Lat)> coords)
    {
        var resolved = new List<(long Id, double Lon, double Lat)>(way.NodeIds.Count);
        foreach (var nodeId in way.NodeIds)
        {
            if (coords.TryGetValue(nodeId, out var coord))
            {
                resolved.Add((nodeId, coord.Lon, coord.Lat));
            }
        }

        return resolved;
    }

    private static bool HasParallelMappedSidewalk(
        OsmWayInput way,
        IReadOnlyList<OsmWayInput> mappedSidewalks,
        IReadOnlyDictionary<long, (double Lon, double Lat)> coords)
    {
        var road = ResolveWayNodes(way, coords);
        if (road.Count < 2)
        {
            return false;
        }

        var roadMid = road[road.Count / 2];
        var roadDir = SegmentDirectionMetres(road[0], road[^1], roadMid.Lat);
        var roadLen = Hypot(roadDir.East, roadDir.North);
        if (roadLen < 1e-3)
        {
            return false;
        }

        roadDir = (roadDir.East / roadLen, roadDir.North / roadLen);

        foreach (var sidewalk in mappedSidewalks)
        {
            var pavement = ResolveWayNodes(sidewalk, coords);
            if (pavement.Count < 2)
            {
                continue;
            }

            var minDistance = pavement.Min(point =>
                RiskScoringService.HaversineDistance(roadMid.Lat, roadMid.Lon, point.Lat, point.Lon));
            if (minDistance > MappedSidewalkMatchMetres)
            {
                continue;
            }

            var sidewalkDir = SegmentDirectionMetres(pavement[0], pavement[^1], roadMid.Lat);
            var sidewalkLen = Hypot(sidewalkDir.East, sidewalkDir.North);
            if (sidewalkLen < 1e-3)
            {
                continue;
            }

            sidewalkDir = (sidewalkDir.East / sidewalkLen, sidewalkDir.North / sidewalkLen);
            var alignment = Math.Abs(roadDir.East * sidewalkDir.East + roadDir.North * sidewalkDir.North);
            if (alignment >= MappedSidewalkAlignmentThreshold)
            {
                return true;
            }
        }

        return false;
    }

    private static double ResolveSidewalkOffsetMetres(IReadOnlyDictionary<string, string> tags)
    {
        var roadWidth = ParseMetres(GetFirstTag(tags, "width", "est_width"))
                        ?? DefaultRoadWidthMetres(tags.GetValueOrDefault("highway"));
        var sidewalkWidth = ParseMetres(GetFirstTag(
                                tags,
                                "sidewalk:width",
                                "sidewalk:left:width",
                                "sidewalk:right:width"))
                            ?? DefaultSidewalkWidthMetres;
        return Math.Clamp(roadWidth / 2.0 + sidewalkWidth / 2.0, 2.0, 12.0);
    }

    private static double DefaultRoadWidthMetres(string? highway) =>
        highway?.ToLowerInvariant() switch
        {
            "primary" => 10.0,
            "secondary" => 8.0,
            "tertiary" => 7.0,
            "service" => 5.0,
            "track" => 4.0,
            _ => 6.0
        };

    private static (double Lon, double Lat)[] OffsetPolyline(
        IReadOnlyList<(long Id, double Lon, double Lat)> points,
        double offsetMetres,
        bool left)
    {
        var originLat = points.Average(point => point.Lat);
        var originLon = points[0].Lon;
        var latRad = originLat * Math.PI / 180.0;
        var metresPerDegreeLat = 111_320.0;
        var metresPerDegreeLon = 111_320.0 * Math.Max(0.2, Math.Cos(latRad));
        var xy = new (double X, double Y)[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            xy[i] = (
                (points[i].Lon - originLon) * metresPerDegreeLon,
                (points[i].Lat - originLat) * metresPerDegreeLat);
        }

        var offset = new (double Lon, double Lat)[points.Count];
        var sign = left ? 1.0 : -1.0;
        for (var i = 0; i < points.Count; i++)
        {
            var (nx, ny) = VertexNormal(xy, i, sign);
            var x = xy[i].X + nx * offsetMetres;
            var y = xy[i].Y + ny * offsetMetres;
            offset[i] = (
                originLon + x / metresPerDegreeLon,
                originLat + y / metresPerDegreeLat);
        }

        return offset;
    }

    private static (double X, double Y) VertexNormal((double X, double Y)[] xy, int index, double sign)
    {
        (double X, double Y) perp;
        if (index == 0)
        {
            perp = LeftPerp(xy[1].X - xy[0].X, xy[1].Y - xy[0].Y);
        }
        else if (index == xy.Length - 1)
        {
            perp = LeftPerp(xy[index].X - xy[index - 1].X, xy[index].Y - xy[index - 1].Y);
        }
        else
        {
            var n1 = LeftPerp(xy[index].X - xy[index - 1].X, xy[index].Y - xy[index - 1].Y);
            var n2 = LeftPerp(xy[index + 1].X - xy[index].X, xy[index + 1].Y - xy[index].Y);
            var combined = (n1.X + n2.X, n1.Y + n2.Y);
            var length = Hypot(combined.Item1, combined.Item2);
            perp = length < 1e-9 ? n1 : (combined.Item1 / length, combined.Item2 / length);
            var miter = perp.X * n1.X + perp.Y * n1.Y;
            if (miter > 0.2)
            {
                perp = (perp.X / miter, perp.Y / miter);
            }
        }

        return (perp.X * sign, perp.Y * sign);
    }

    private static (double X, double Y) LeftPerp(double dx, double dy)
    {
        var length = Hypot(dx, dy);
        if (length < 1e-9)
        {
            return (0, 0);
        }

        return (-dy / length, dx / length);
    }

    private static (double East, double North) SegmentDirectionMetres(
        (long Id, double Lon, double Lat) from,
        (long Id, double Lon, double Lat) to,
        double lat)
    {
        var latRad = lat * Math.PI / 180.0;
        var metresPerDegreeLat = 111_320.0;
        var metresPerDegreeLon = 111_320.0 * Math.Max(0.2, Math.Cos(latRad));
        return ((to.Lon - from.Lon) * metresPerDegreeLon, (to.Lat - from.Lat) * metresPerDegreeLat);
    }

    private static Dictionary<string, string> CreateGeneratedSidewalkTags(
        IReadOnlyDictionary<string, string> roadTags,
        OsmSidewalkSide side)
    {
        var sideName = side == OsmSidewalkSide.Left ? "left" : "right";
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["highway"] = "footway",
            ["footway"] = "sidewalk",
            ["accesscity:generated"] = "sidewalk",
            ["accesscity:sidewalk_side"] = sideName
        };

        CopyTag(roadTags, tags, "name");
        CopyTag(roadTags, tags, "lit");
        CopyTag(roadTags, tags, "wheelchair");
        CopyTag(roadTags, tags, "access");
        CopyTag(roadTags, tags, "foot");
        PromoteTag(roadTags, tags, $"sidewalk:{sideName}:surface", "sidewalk:surface", "surface");
        PromoteTag(roadTags, tags, $"sidewalk:{sideName}:smoothness", "sidewalk:smoothness", "smoothness");
        PromoteTag(roadTags, tags, $"sidewalk:{sideName}:width", "sidewalk:width", "width");
        PromoteTag(roadTags, tags, $"sidewalk:{sideName}:kerb", "sidewalk:kerb", "kerb");
        PromoteTag(roadTags, tags, $"sidewalk:{sideName}:kerb:height", "sidewalk:kerb:height", "kerb:height");
        PromoteTag(roadTags, tags, $"sidewalk:{sideName}:incline", "incline");
        PromoteTag(roadTags, tags, $"sidewalk:{sideName}:tactile_paving", "sidewalk:tactile_paving", "tactile_paving");
        if (!tags.ContainsKey("width"))
        {
            tags["width"] = DefaultSidewalkWidthMetres.ToString("0.0", CultureInfo.InvariantCulture);
        }

        return tags;
    }

    private static void PromoteTag(
        IReadOnlyDictionary<string, string> source,
        IDictionary<string, string> dest,
        params string[] keys)
    {
        foreach (var key in keys)
        {
            if (source.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                dest[keys[^1]] = value.Trim();
                return;
            }
        }
    }

    private static void CopyTag(
        IReadOnlyDictionary<string, string> source,
        IDictionary<string, string> dest,
        string key)
    {
        if (source.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
        {
            dest[key] = value.Trim();
        }
    }

    private static OsmStreamSource CreateSource(Stream stream, string filePath) =>
        filePath.EndsWith(".pbf", StringComparison.OrdinalIgnoreCase)
            ? new PBFOsmStreamSource(stream)
            : new XmlOsmStreamSource(stream);

    private readonly record struct EdgeAttributes(
        string Surface,
        string? Smoothness,
        double DistanceMetres,
        double BaseSafetyCost,
        bool HasStairs,
        bool HasCrossing,
        double LightingQuality,
        bool IsSteep,
        bool IsUnderConstruction,
        double KerbHeight,
        double? WidthMetres,
        bool HasTactilePaving,
        bool HasBarrier,
        string? Access,
        RouteEdgeCostProfile CostProfile);

    private static EdgeAttributes ComputeEdgeAttributes(OsmWalkableArc arc)
    {
        var tags = arc.Tags;
        var surface = GetFirstTag(
                          tags,
                          "surface",
                          "sidewalk:surface",
                          "sidewalk:left:surface",
                          "sidewalk:right:surface",
                          "left:surface",
                          "right:surface")
                      ?? "unknown";
        var smoothness = GetFirstTag(
            tags,
            "smoothness",
            "sidewalk:smoothness",
            "sidewalk:left:smoothness",
            "sidewalk:right:smoothness",
            "left:smoothness",
            "right:smoothness");
        var lit = tags.GetValueOrDefault("lit");
        var highway = tags.GetValueOrDefault("highway");
        var incline = tags.GetValueOrDefault("incline");
        var barrier = tags.GetValueOrDefault("barrier");
        var width = ParseMetres(GetFirstTag(
            tags,
            "width",
            "sidewalk:width",
            "sidewalk:left:width",
            "sidewalk:right:width",
            "left:width",
            "right:width"));
        var kerbHeight = ParseKerbHeight(tags);
        var wheelchair = tags.GetValueOrDefault("wheelchair");
        var access = BuildAccessDescriptor(tags);
        var distanceMetres = RiskScoringService.HaversineDistance(arc.FromLat, arc.FromLon, arc.ToLat, arc.ToLon);
        var hasStairs = string.Equals(highway, "steps", StringComparison.OrdinalIgnoreCase);
        var hasBarrier = IsBlockingBarrier(tags, kerbHeight);
        var isSteep = IsSteep(incline);
        var hasCrossing = arc.Kind is OsmWalkableArcKind.KerbCrossing or OsmWalkableArcKind.SidewalkConnector
                          || HasCrossing(tags);
        var costProfile = RouteEdgeCostModel.Compute(
            distanceMetres,
            surface,
            smoothness,
            hasStairs,
            hasBarrier,
            kerbHeight,
            width,
            isSteep,
            access);

        return new EdgeAttributes(
            surface,
            smoothness,
            distanceMetres,
            ComputeBaseSafetyCost(surface, smoothness, lit, highway, incline, barrier, kerbHeight, width, wheelchair),
            hasStairs,
            hasCrossing,
            lit?.ToLowerInvariant() switch
            {
                "yes" => 0.95,
                "limited" => 0.55,
                "no" => 0.1,
                _ => 0.45
            },
            isSteep,
            IsUnderConstruction(tags),
            kerbHeight,
            width,
            IsYes(GetFirstTag(tags, "tactile_paving", "sidewalk:tactile_paving")),
            hasBarrier,
            access,
            costProfile);
    }

    private static string? GetFirstTag(IReadOnlyDictionary<string, string> tags, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (tags.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static string? BuildAccessDescriptor(IReadOnlyDictionary<string, string> tags)
    {
        var parts = new List<string>();
        AddAccessPart(parts, tags, "access");
        AddAccessPart(parts, tags, "foot");
        AddAccessPart(parts, tags, "wheelchair");
        return parts.Count == 0 ? null : string.Join(";", parts);
    }

    private static void AddAccessPart(List<string> parts, IReadOnlyDictionary<string, string> tags, string key)
    {
        if (tags.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
        {
            parts.Add($"{key}={value.Trim().ToLowerInvariant()}");
        }
    }

    private static double? ParseMetres(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var normalized = raw.Trim().ToLowerInvariant()
            .Replace("meters", "", StringComparison.Ordinal)
            .Replace("metres", "", StringComparison.Ordinal)
            .Replace("meter", "", StringComparison.Ordinal)
            .Replace("metre", "", StringComparison.Ordinal)
            .Replace("m", "", StringComparison.Ordinal)
            .Trim();

        if (normalized.Contains(';', StringComparison.Ordinal))
        {
            normalized = normalized.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        }

        if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var metres) && metres >= 0)
        {
            return metres;
        }

        return null;
    }

    private static double ParseKerbHeight(IReadOnlyDictionary<string, string> tags)
    {
        var explicitHeight = ParseMetres(GetFirstTag(
            tags,
            "kerb:height",
            "sidewalk:kerb:height",
            "sidewalk:left:kerb:height",
            "sidewalk:right:kerb:height",
            "sloped_curb:height"));
        if (explicitHeight.HasValue)
        {
            return explicitHeight.Value;
        }

        var kerb = GetFirstTag(tags, "kerb", "sidewalk:kerb", "sidewalk:left:kerb", "sidewalk:right:kerb");
        if (!string.IsNullOrWhiteSpace(kerb))
        {
            return kerb.ToLowerInvariant() switch
            {
                "flush" or "lowered" or "no" => 0.0,
                "rolled" => 0.03,
                "raised" => 0.10,
                _ => 0.05
            };
        }

        var slopedCurb = GetFirstTag(tags, "sloped_curb", "sidewalk:sloped_curb");
        if (!string.IsNullOrWhiteSpace(slopedCurb))
        {
            return IsYes(slopedCurb) ? 0.02 : 0.10;
        }

        return string.Equals(tags.GetValueOrDefault("barrier"), "kerb", StringComparison.OrdinalIgnoreCase)
            ? 0.10
            : 0.0;
    }

    private static bool IsBlockingBarrier(IReadOnlyDictionary<string, string> tags, double kerbHeight)
    {
        var barrier = tags.GetValueOrDefault("barrier");
        if (string.IsNullOrWhiteSpace(barrier))
        {
            return false;
        }

        if (string.Equals(barrier, "kerb", StringComparison.OrdinalIgnoreCase))
        {
            return kerbHeight > 0.05;
        }

        return barrier.ToLowerInvariant() switch
        {
            "wall" or "fence" or "gate" or "stile" or "turnstile" or "cycle_barrier" or "block" or "chain" => true,
            _ => false
        };
    }

    private static bool HasCrossing(IReadOnlyDictionary<string, string> tags) =>
        string.Equals(tags.GetValueOrDefault("highway"), "crossing", StringComparison.OrdinalIgnoreCase)
        || string.Equals(tags.GetValueOrDefault("footway"), "crossing", StringComparison.OrdinalIgnoreCase)
        || tags.ContainsKey("crossing");

    private static bool IsUnderConstruction(IReadOnlyDictionary<string, string> tags) =>
        string.Equals(tags.GetValueOrDefault("highway"), "construction", StringComparison.OrdinalIgnoreCase)
        || tags.ContainsKey("construction")
        || string.Equals(tags.GetValueOrDefault("access"), "no", StringComparison.OrdinalIgnoreCase);

    private static bool IsYes(string? value) =>
        string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "1", StringComparison.OrdinalIgnoreCase);

    private static double ComputeBaseSafetyCost(
        string surface,
        string? smoothness,
        string? lit,
        string? highway,
        string? incline,
        string? barrier,
        double kerbHeight,
        double? widthMetres,
        string? wheelchair)
    {
        var score = surface.ToLowerInvariant() switch
        {
            "asphalt" => 0.08,
            "paved" => 0.1,
            "paving_stones" => 0.14,
            "concrete" => 0.1,
            "unknown" => 0.22,
            "cobblestone" => 0.35,
            "sett" => 0.35,
            "gravel" => 0.4,
            "unpaved" => 0.45,
            "sand" or "dirt" or "earth" or "grass" => 0.5,
            _ => 0.2
        };

        if (string.IsNullOrWhiteSpace(smoothness))
        {
            score += 0.03;
        }

        score += smoothness?.ToLowerInvariant() switch
        {
            "excellent" or "good" => -0.02,
            "intermediate" => 0.02,
            "bad" => 0.15,
            "very_bad" => 0.25,
            "horrible" or "very_horrible" or "impassable" => 0.35,
            _ => 0
        };

        if (string.Equals(lit, "no", StringComparison.OrdinalIgnoreCase))
        {
            score += 0.12;
        }

        if (string.Equals(highway, "steps", StringComparison.OrdinalIgnoreCase))
        {
            score += 0.25;
        }

        if (IsSteep(incline))
        {
            score += 0.15;
        }

        if (!string.IsNullOrWhiteSpace(barrier))
        {
            score += 0.2;
        }

        if (kerbHeight > 0.03)
        {
            score += Math.Min(kerbHeight * 4.0, 0.25);
        }

        if (widthMetres.HasValue && widthMetres < 0.9)
        {
            score += 0.25;
        }
        else if (!widthMetres.HasValue && !string.IsNullOrWhiteSpace(highway) && WalkableHighways.Contains(highway))
        {
            score += 0.06;
        }

        if (string.Equals(wheelchair, "no", StringComparison.OrdinalIgnoreCase))
        {
            score += 0.6;
        }
        else if (string.Equals(wheelchair, "limited", StringComparison.OrdinalIgnoreCase))
        {
            score += 0.2;
        }

        return Math.Clamp(score, 0.01, 0.95);
    }

    private static bool IsSteep(string? incline)
    {
        if (string.IsNullOrWhiteSpace(incline))
        {
            return false;
        }

        var trimmed = incline.Trim().TrimEnd('%');
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var percentage))
        {
            return Math.Abs(percentage) >= 8.0;
        }

        return string.Equals(trimmed, "up", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "down", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "steep", StringComparison.OrdinalIgnoreCase);
    }

    private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
}
