using AccessCity.API.Configuration;
using AccessCity.API.Models;
using AccessCity.API.Services;
using NetTopologySuite.Geometries;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class CustomizableContractionHierarchyTests
{
    [Fact]
    public void Customize_two_metrics_on_same_topology_returns_different_queries()
    {
        var nodes = BuildBranchingGraph();
        var topology = CustomizableContractionHierarchy.BuildTopology(nodes);

        var distance = CustomizableContractionHierarchy.Customize(
            topology,
            nodes,
            edge => edge.DistanceMetres);
        var avoidUpper = CustomizableContractionHierarchy.Customize(
            topology,
            nodes,
            edge => edge.HasStairs ? 1_000 : edge.DistanceMetres);

        var distanceQuery = CustomizableContractionHierarchy.Query(distance, 1, 5);
        var avoidQuery = CustomizableContractionHierarchy.Query(avoidUpper, 1, 5);

        Assert.False(double.IsPositiveInfinity(distanceQuery.CostSeconds));
        Assert.False(double.IsPositiveInfinity(avoidQuery.CostSeconds));
        Assert.NotEqual(distanceQuery.CostSeconds, avoidQuery.CostSeconds);
        Assert.Equal(new long[] { 1, 2, 3, 5 }, distanceQuery.PathNodeIds);
        Assert.Equal(new long[] { 1, 4, 5 }, avoidQuery.PathNodeIds);
        AssertPathUsesRealEdges(nodes, distanceQuery.PathNodeIds!);
        AssertPathUsesRealEdges(nodes, avoidQuery.PathNodeIds!);
        Assert.Equal(Dijkstra(nodes, 1, 5, edge => edge.DistanceMetres), distanceQuery.CostSeconds, precision: 6);
        Assert.Equal(
            Dijkstra(nodes, 1, 5, edge => edge.HasStairs ? 1_000 : edge.DistanceMetres),
            avoidQuery.CostSeconds,
            precision: 6);
    }

    [Fact]
    public void Customize_closure_overlay_avoids_closed_arc_without_rebuild()
    {
        var nodes = BuildBranchingGraph();
        var topology = CustomizableContractionHierarchy.BuildTopology(nodes);
        var closed = new HashSet<(long FromId, long ToId)> { (2, 3), (3, 2) };

        var open = CustomizableContractionHierarchy.Customize(
            topology,
            nodes,
            edge => edge.DistanceMetres);
        var overlay = CustomizableContractionHierarchy.Customize(
            topology,
            nodes,
            edge => edge.DistanceMetres,
            closed);

        var openQuery = CustomizableContractionHierarchy.Query(open, 1, 5);
        var closedQuery = CustomizableContractionHierarchy.Query(overlay, 1, 5);

        Assert.Equal(new long[] { 1, 2, 3, 5 }, openQuery.PathNodeIds);
        Assert.Equal(new long[] { 1, 4, 5 }, closedQuery.PathNodeIds);
        Assert.Same(topology, open.Topology);
        Assert.Same(topology, overlay.Topology);
    }

    [Fact]
    public void Preprocessor_attaches_cch_topology_when_flag_enabled()
    {
        var graphData = new RouteGraphData { Nodes = BuildBranchingGraph() };
        RouteGraphPreprocessor.TryAttachPreprocessing(graphData, new RoutingOptions
        {
            RouteGraphAltPreprocessingEnabled = false,
            UseCch = true,
            RouteGraphMaxCchNodes = 100
        });

        Assert.NotNull(graphData.CchTopology);
        Assert.Equal(5, graphData.CchTopology!.NodeCount);
        Assert.True(graphData.CchTopology.OriginalArcs.Length > 0);
    }

    [Fact]
    public void Preprocessor_skips_cch_when_flag_disabled()
    {
        var graphData = new RouteGraphData { Nodes = BuildBranchingGraph() };
        RouteGraphPreprocessor.TryAttachPreprocessing(graphData, new RoutingOptions
        {
            RouteGraphAltPreprocessingEnabled = false,
            UseCch = false
        });

        Assert.Null(graphData.CchTopology);
    }

    [Fact]
    public void Preprocessor_attaches_cch_when_packed_artifacts_enabled()
    {
        var graphData = new RouteGraphData { Nodes = BuildBranchingGraph() };
        RouteGraphPreprocessor.TryAttachPreprocessing(graphData, new RoutingOptions
        {
            RouteGraphAltPreprocessingEnabled = false,
            UseCch = false,
            CchPackedArtifacts = true,
            RouteGraphMaxCchNodes = CustomizableContractionHierarchy.RegionalNodeCap
        });

        Assert.NotNull(graphData.CchTopology);
        Assert.Equal(5, graphData.CchTopology!.NodeCount);
    }

    [Fact]
    public void Pack_load_customize_two_metrics_queries_differ_without_rebuild()
    {
        var nodes = BuildBranchingGraph();
        var graphData = new RouteGraphData { Nodes = nodes, LoadedEdgeCount = 10 };
        RouteGraphPreprocessor.TryAttachPreprocessing(graphData, new RoutingOptions
        {
            RouteGraphAltPreprocessingEnabled = false,
            UseCch = false,
            CchPackedArtifacts = true,
            RouteGraphMaxCchNodes = 100
        });

        var artifact = RouteGraphArtifactCodec.Pack(graphData);
        Assert.NotNull(artifact.CchTopology);
        var payload = RouteGraphArtifactCodec.SerializeRedisPayload(artifact);
        Assert.True(RouteGraphArtifactCodec.TryDeserializeRedisPayload(payload, out var restored));
        var loaded = RouteGraphArtifactCodec.Unpack(restored!);

        Assert.NotNull(loaded.CchTopology);
        Assert.Equal(graphData.CchTopology!.NodeCount, loaded.CchTopology!.NodeCount);
        Assert.NotSame(graphData.CchTopology, loaded.CchTopology);

        var sidecar = CchTopologyCodec.SerializeSidecar(graphData.CchTopology);
        Assert.True(CchTopologyCodec.TryDeserializeSidecar(sidecar, out var sidecarTopology));
        Assert.NotNull(sidecarTopology);

        var distance = CustomizableContractionHierarchy.Customize(
            loaded.CchTopology,
            loaded.Nodes,
            edge => edge.DistanceMetres);
        var avoidUpper = CustomizableContractionHierarchy.Customize(
            loaded.CchTopology,
            loaded.Nodes,
            edge => edge.HasStairs ? 1_000 : edge.DistanceMetres);

        var distanceQuery = CustomizableContractionHierarchy.Query(distance, 1, 5);
        var avoidQuery = CustomizableContractionHierarchy.Query(avoidUpper, 1, 5);

        Assert.NotEqual(distanceQuery.CostSeconds, avoidQuery.CostSeconds);
        Assert.Equal(new long[] { 1, 2, 3, 5 }, distanceQuery.PathNodeIds);
        Assert.Equal(new long[] { 1, 4, 5 }, avoidQuery.PathNodeIds);
        Assert.Same(loaded.CchTopology, distance.Topology);
        Assert.Same(loaded.CchTopology, avoidUpper.Topology);
    }

    [Fact]
    public void Query_unknown_nodes_returns_infinity()
    {
        var nodes = BuildBranchingGraph();
        var customized = CustomizableContractionHierarchy.Customize(
            CustomizableContractionHierarchy.BuildTopology(nodes),
            nodes,
            edge => edge.DistanceMetres);

        var result = CustomizableContractionHierarchy.Query(customized, -1, -2);
        Assert.True(double.IsPositiveInfinity(result.CostSeconds));
        Assert.Null(result.PathNodeIds);
    }

    private static Dictionary<long, GraphNode> BuildBranchingGraph()
    {
        // 1 -2m- 2 -2m- 3 -2m- 5   (upper, stairs on 2-3)
        //  \-10m- 4 -10m-/
        var nodes = new Dictionary<long, GraphNode>
        {
            [1] = new() { Id = 1, Location = new Coordinate(-1.890, 52.480) },
            [2] = new() { Id = 2, Location = new Coordinate(-1.889, 52.480) },
            [3] = new() { Id = 3, Location = new Coordinate(-1.888, 52.480) },
            [4] = new() { Id = 4, Location = new Coordinate(-1.889, 52.479) },
            [5] = new() { Id = 5, Location = new Coordinate(-1.887, 52.480) }
        };

        AddEdge(nodes, 1, 2, 2, stairs: false);
        AddEdge(nodes, 2, 3, 2, stairs: true);
        AddEdge(nodes, 3, 5, 2, stairs: false);
        AddEdge(nodes, 1, 4, 10, stairs: false);
        AddEdge(nodes, 4, 5, 10, stairs: false);
        AddEdge(nodes, 2, 1, 2, stairs: false);
        AddEdge(nodes, 3, 2, 2, stairs: true);
        AddEdge(nodes, 5, 3, 2, stairs: false);
        AddEdge(nodes, 4, 1, 10, stairs: false);
        AddEdge(nodes, 5, 4, 10, stairs: false);
        return nodes;
    }

    private static void AddEdge(
        Dictionary<long, GraphNode> nodes,
        long from,
        long to,
        double distance,
        bool stairs)
    {
        nodes[from].Edges[to] = new GraphEdge
        {
            TargetNodeId = to,
            DistanceMetres = distance,
            HasStairs = stairs,
            SurfaceType = "asphalt",
            Geometry = new[] { nodes[from].Location, nodes[to].Location }
        };
        RouteEdgeCostModel.PopulateTraversalWeights(nodes[from].Edges[to]);
    }

    private static double Dijkstra(
        IReadOnlyDictionary<long, GraphNode> nodes,
        long source,
        long target,
        Func<GraphEdge, double> weight)
    {
        var dist = nodes.Keys.ToDictionary(id => id, _ => double.PositiveInfinity);
        dist[source] = 0;
        var queue = new PriorityQueue<long, double>();
        queue.Enqueue(source, 0);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current == target)
            {
                return dist[current];
            }

            foreach (var edge in nodes[current].Edges.Values)
            {
                var tentative = dist[current] + weight(edge);
                if (tentative < dist.GetValueOrDefault(edge.TargetNodeId, double.PositiveInfinity))
                {
                    dist[edge.TargetNodeId] = tentative;
                    queue.Enqueue(edge.TargetNodeId, tentative);
                }
            }
        }

        return dist[target];
    }

    private static void AssertPathUsesRealEdges(IReadOnlyDictionary<long, GraphNode> nodes, IReadOnlyList<long> path)
    {
        Assert.True(path.Count >= 2);
        for (var i = 0; i < path.Count - 1; i++)
        {
            Assert.True(
                nodes.TryGetValue(path[i], out var fromNode)
                && fromNode.Edges.ContainsKey(path[i + 1]),
                $"CCH unpacked a non-graph edge {path[i]} -> {path[i + 1]}.");
        }
    }
}
