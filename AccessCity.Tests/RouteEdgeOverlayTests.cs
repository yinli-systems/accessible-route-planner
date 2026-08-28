using AccessCity.API.Models;
using AccessCity.API.Services;
using NetTopologySuite.Geometries;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class RouteEdgeOverlayTests
{
    [Fact]
    public void Unaccepted_candidate_does_not_change_edge_cost()
    {
        var edge = BuildClearEdge();
        var before = RouteEdgeCostModel.ResolvePenaltySeconds(edge, "manual-wheelchair");
        var candidate = RouteEdgeOverlayMapper.FromVerification(new AccessibilityPathAttributes
        {
            HasBarrier = true
        });

        Assert.NotNull(candidate);
        Assert.Equal(before, RouteEdgeCostModel.ResolvePenaltySeconds(edge, "manual-wheelchair"));
    }

    [Fact]
    public void Accepted_obstacle_overlay_increases_cost_using_existing_penalty_model()
    {
        var edge = BuildClearEdge();
        var before = RouteEdgeCostModel.ResolvePenaltySeconds(edge, "standard");
        var wheelchairBefore = RouteEdgeCostModel.ResolvePenaltySeconds(edge, "manual-wheelchair");
        var overlay = new RouteEdgeOverlay
        {
            Kind = RouteEdgeOverlayKinds.Obstacle,
            HasBarrier = true,
            FromNodeId = 1,
            ToNodeId = 2
        };

        RouteEdgeOverlayMapper.ApplyToGraphEdge(edge, overlay);

        var after = RouteEdgeCostModel.ResolvePenaltySeconds(edge, "standard");
        var wheelchairAfter = RouteEdgeCostModel.ResolvePenaltySeconds(edge, "manual-wheelchair");
        Assert.True(edge.HasBarrier);
        Assert.True(after > before);
        Assert.True(wheelchairAfter > wheelchairBefore);
        Assert.Equal(60, after - before, precision: 6);
        Assert.Equal(600, wheelchairAfter - wheelchairBefore, precision: 6);
    }

    [Fact]
    public void Accepted_missing_curb_ramp_raises_kerb_and_can_block_wheelchair()
    {
        var edge = BuildClearEdge();
        var patch = RouteEdgeOverlayMapper.FromVerification(new AccessibilityPathAttributes
        {
            HasCurbRamp = false
        });
        Assert.NotNull(patch);
        Assert.Equal(RouteEdgeOverlayService.MissingCurbRampKerbHeightMetres, patch!.KerbHeight);

        var overlay = new RouteEdgeOverlay
        {
            Kind = patch.Kind,
            HasCurbRamp = false,
            KerbHeight = patch.KerbHeight
        };
        RouteEdgeOverlayMapper.ApplyToGraphEdge(edge, overlay);

        Assert.Equal(RouteEdgeOverlayService.MissingCurbRampKerbHeightMetres, edge.KerbHeight);
        Assert.True(RouteEdgeCostModel.ResolvePenaltySeconds(edge, "manual-wheelchair") > 0);
        Assert.False(IsWheelFriendly(edge, maxKerbHeightMetres: 0.03));
    }

    [Fact]
    public void ApplyToGraph_updates_matching_edge()
    {
        var from = new GraphNode { Id = 1, Location = new Coordinate(-1.8904, 52.4862) };
        var to = new GraphNode { Id = 2, Location = new Coordinate(-1.8894, 52.4862) };
        var edge = BuildClearEdge();
        edge.TargetNodeId = 2;
        from.Edges[2] = edge;
        var graph = new RouteGraphData
        {
            Nodes = new Dictionary<long, GraphNode>
            {
                [1] = from,
                [2] = to
            }
        };

        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[]
        {
            new RouteEdgeOverlay
            {
                FromNodeId = 1,
                ToNodeId = 2,
                HasBarrier = true,
                Kind = RouteEdgeOverlayKinds.Obstacle
            }
        });

        Assert.True(from.Edges[2].HasBarrier);
        Assert.True(from.Edges[2].WheelchairAccessibilityPenaltySeconds > 0);
    }

    [Fact]
    public void Unaccepted_vision_never_changes_route_safety_cost()
    {
        var graph = BuildTwoNodeGraph(out var from, out _, out var edge);
        var before = Cost(graph, from.Id, 2);
        var candidate = RouteEdgeOverlayMapper.FromVerification(new AccessibilityPathAttributes
        {
            HasBarrier = true
        });
        Assert.NotNull(candidate);

        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[]
        {
            new RouteEdgeOverlay
            {
                FromNodeId = from.Id,
                ToNodeId = 2,
                HasBarrier = true,
                Kind = RouteEdgeOverlayKinds.Obstacle,
                PromotionState = RouteEdgeOverlayPromotionStates.Pending,
                Confidence = 0.91,
                Latitude = from.Location.Y,
                Longitude = from.Location.X
            }
        });

        Assert.False(edge.HasBarrier);
        Assert.Equal(before, Cost(graph, from.Id, 2), precision: 6);
    }

    [Fact]
    public void Low_confidence_and_pending_overlays_are_dropped()
    {
        var graph = BuildTwoNodeGraph(out var from, out var to, out var edge);
        var before = RouteEdgeCostModel.ResolvePenaltySeconds(edge, "manual-wheelchair");

        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[]
        {
            new RouteEdgeOverlay
            {
                FromNodeId = from.Id,
                ToNodeId = to.Id,
                HasBarrier = true,
                Kind = RouteEdgeOverlayKinds.Obstacle,
                PromotionState = RouteEdgeOverlayPromotionStates.Accepted,
                Confidence = 0.2,
                Latitude = from.Location.Y,
                Longitude = from.Location.X
            },
            new RouteEdgeOverlay
            {
                FromNodeId = from.Id,
                ToNodeId = to.Id,
                HasBarrier = true,
                Kind = RouteEdgeOverlayKinds.Obstacle,
                PromotionState = RouteEdgeOverlayPromotionStates.Pending,
                Confidence = 0.99,
                Latitude = from.Location.Y,
                Longitude = from.Location.X
            }
        });

        Assert.False(edge.HasBarrier);
        Assert.Equal(before, RouteEdgeCostModel.ResolvePenaltySeconds(edge, "manual-wheelchair"), precision: 6);
    }

    [Fact]
    public void Malformed_overlay_is_dropped()
    {
        var graph = BuildTwoNodeGraph(out _, out _, out var edge);
        var before = edge.HasBarrier;

        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[]
        {
            new RouteEdgeOverlay
            {
                Kind = "",
                HasBarrier = true,
                PromotionState = RouteEdgeOverlayPromotionStates.Accepted,
                Confidence = 1.0
            },
            new RouteEdgeOverlay
            {
                Kind = "not-a-kind",
                HasBarrier = true,
                PromotionState = RouteEdgeOverlayPromotionStates.Accepted,
                Confidence = 1.0,
                FromNodeId = 1,
                ToNodeId = 2
            }
        });

        Assert.Equal(before, edge.HasBarrier);
        Assert.False(RouteEdgeOverlayGate.CanAffectRouteCost(new RouteEdgeOverlay { Kind = "" }));
    }

    [Fact]
    public void RequiresSecondReview_blocks_route_cost_until_accepted()
    {
        var graph = BuildTwoNodeGraph(out var from, out var to, out var edge);
        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[]
        {
            new RouteEdgeOverlay
            {
                FromNodeId = from.Id,
                ToNodeId = to.Id,
                HasBarrier = true,
                Kind = RouteEdgeOverlayKinds.Obstacle,
                PromotionState = RouteEdgeOverlayPromotionStates.Accepted,
                Confidence = 1.0,
                RequiresSecondReview = true,
                Latitude = from.Location.Y,
                Longitude = from.Location.X
            }
        });

        Assert.False(edge.HasBarrier);
    }

    [Fact]
    public void Promotion_counts_track_accepted_and_rejected()
    {
        var counts = RouteEdgeOverlayGate.Count(
        [
            new RouteEdgeOverlay
            {
                FromNodeId = 1,
                ToNodeId = 2,
                Kind = RouteEdgeOverlayKinds.Obstacle,
                PromotionState = RouteEdgeOverlayPromotionStates.Accepted,
                Confidence = 1.0,
                Latitude = 52.48,
                Longitude = -1.9
            },
            new RouteEdgeOverlay
            {
                FromNodeId = 1,
                ToNodeId = 2,
                Kind = RouteEdgeOverlayKinds.Obstacle,
                PromotionState = RouteEdgeOverlayPromotionStates.Rejected,
                Confidence = 1.0,
                Latitude = 52.48,
                Longitude = -1.9
            },
            new RouteEdgeOverlay
            {
                FromNodeId = 1,
                ToNodeId = 2,
                Kind = RouteEdgeOverlayKinds.Obstacle,
                PromotionState = RouteEdgeOverlayPromotionStates.Pending,
                Confidence = 0.99,
                Latitude = 52.48,
                Longitude = -1.9
            },
            new RouteEdgeOverlay
            {
                FromNodeId = 1,
                ToNodeId = 2,
                Kind = RouteEdgeOverlayKinds.Obstacle,
                PromotionState = RouteEdgeOverlayPromotionStates.Accepted,
                Confidence = 0.1,
                Latitude = 52.48,
                Longitude = -1.9
            },
            new RouteEdgeOverlay
            {
                Kind = "",
                PromotionState = RouteEdgeOverlayPromotionStates.Accepted,
                Confidence = 1.0
            }
        ]);

        Assert.Equal(1, counts.Accepted);
        Assert.Equal(1, counts.Rejected);
        Assert.Equal(1, counts.Pending);
        Assert.Equal(1, counts.LowConfidence);
        Assert.Equal(1, counts.Malformed);
    }

    [Fact]
    public void Raw_inference_is_not_for_route_decision()
    {
        var patch = RouteEdgeOverlayMapper.FromVerification(new AccessibilityPathAttributes { HasBarrier = true });
        Assert.NotNull(patch);

        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../AccessCity.API/Services"));
        var inference = File.ReadAllText(Path.Combine(root, "AccessibilityAiInferenceService.cs"));
        var overlayService = File.ReadAllText(Path.Combine(root, "RouteEdgeOverlayService.cs"));
        var cropVlm = File.ReadAllText(Path.Combine(root, "CropVlmProposal.cs"));
        Assert.Contains("ForRouteDecision = false", inference, StringComparison.Ordinal);
        Assert.DoesNotContain("ForRouteDecision = true", inference, StringComparison.Ordinal);
        Assert.Contains("forRouteDecision: false", overlayService, StringComparison.Ordinal);
        Assert.Contains("ForRouteDecision = false", cropVlm, StringComparison.Ordinal);
        Assert.DoesNotContain("ForRouteDecision = true", cropVlm, StringComparison.Ordinal);
    }

    private static RouteGraphData BuildTwoNodeGraph(out GraphNode from, out GraphNode to, out GraphEdge edge)
    {
        from = new GraphNode { Id = 1, Location = new Coordinate(-1.8904, 52.4862) };
        to = new GraphNode { Id = 2, Location = new Coordinate(-1.8894, 52.4862) };
        edge = BuildClearEdge();
        edge.TargetNodeId = 2;
        from.Edges[2] = edge;
        return new RouteGraphData
        {
            Nodes = new Dictionary<long, GraphNode>
            {
                [from.Id] = from,
                [to.Id] = to
            }
        };
    }

    private static double Cost(RouteGraphData graph, long fromId, long toId)
    {
        var request = new RouteRequest
        {
            Profile = "manual-wheelchair",
            SafetyWeight = 1.0,
            Start = graph.Nodes[fromId].Location,
            End = graph.Nodes[toId].Location
        };
        return RouteSafetyCost.SumPathCost(
            [fromId, toId],
            graph.Nodes,
            request,
            null,
            null,
            Array.Empty<HazardReport>());
    }

    private static GraphEdge BuildClearEdge()
    {
        const double distance = 80;
        var cost = RouteEdgeCostModel.Compute(
            distance,
            "asphalt",
            "good",
            hasStairs: false,
            hasBarrier: false,
            kerbHeight: 0,
            widthMetres: 1.8,
            isSteep: false,
            access: null);
        var edge = new GraphEdge
        {
            TargetNodeId = 2,
            DistanceMetres = distance,
            SurfaceType = "asphalt",
            Smoothness = "good",
            WidthMetres = 1.8,
            AccessibilityCostVersion = cost.Version,
            StandardAccessibilityPenaltySeconds = cost.StandardAccessibilityPenaltySeconds,
            WheelchairAccessibilityPenaltySeconds = cost.WheelchairAccessibilityPenaltySeconds,
            StrollerAccessibilityPenaltySeconds = cost.StrollerAccessibilityPenaltySeconds,
            AccessibilityDataQuality = cost.AccessibilityDataQuality
        };
        RouteEdgeCostModel.PopulateTraversalWeights(edge);
        return edge;
    }

    private static bool IsWheelFriendly(GraphEdge edge, double maxKerbHeightMetres)
    {
        if (edge.HasStairs || edge.HasBarrier)
        {
            return false;
        }

        return edge.KerbHeight <= maxKerbHeightMetres;
    }
}
