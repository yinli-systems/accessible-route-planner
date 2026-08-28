using AccessCity.API.Models;
using AccessCity.API.Services;
using NetTopologySuite.Geometries;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class CropVlmProposalTests
{
    [Fact]
    public void Crop_vlm_without_accept_does_not_change_route_safety_cost()
    {
        var proposal = CropVlmProposal.Parse("no_ramp", tactile: null, surface: null, obstacle: true, confidence: 0.91, abstain: false);
        Assert.NotNull(proposal);
        Assert.False(CropVlmProposal.ForRouteDecision);

        var graph = BuildTwoNodeGraph(out _, out _, out var edge);
        var before = Cost(graph, 1, 2);
        var overlay = CropVlmProposal.ToOverlay(proposal, fromNodeId: 1, toNodeId: 2, humanAccepted: false);
        Assert.NotNull(overlay);
        Assert.Equal(RouteEdgeOverlayPromotionStates.Pending, overlay!.PromotionState);
        Assert.False(RouteEdgeOverlayGate.CanAffectRouteCost(overlay));

        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[] { overlay });
        Assert.Equal(before, Cost(graph, 1, 2));
        Assert.False(edge.HasBarrier);
    }

    [Fact]
    public void Abstain_does_not_overlay()
    {
        var proposal = CropVlmProposal.Parse("ramp", tactile: true, surface: "asphalt", obstacle: false, confidence: 0.99, abstain: true);
        Assert.Null(CropVlmProposal.ToOverlay(proposal, 1, 2, humanAccepted: true));
        Assert.Null(CropVlmProposal.ToOverlay(proposal, 1, 2, humanAccepted: false));
    }

    [Fact]
    public void Malformed_dropped()
    {
        Assert.Null(CropVlmProposal.Parse("maybe", null, null, true, 0.9, abstain: false));
        Assert.Null(CropVlmProposal.Parse("ramp", null, null, false, 1.5, abstain: false));
        Assert.Null(CropVlmProposal.ToOverlay(null, 1, 2, humanAccepted: true));

        var empty = CropVlmProposal.Parse(null, null, null, null, 0.8, abstain: false);
        Assert.Null(CropVlmProposal.ToOverlay(empty, 1, 2, humanAccepted: true));
    }

    [Fact]
    public void Human_accept_can_change_cost_through_overlay_gate()
    {
        var proposal = CropVlmProposal.Parse("no_ramp", tactile: null, surface: null, obstacle: true, confidence: 0.91, abstain: false);
        var graph = BuildTwoNodeGraph(out _, out _, out var edge);
        var before = Cost(graph, 1, 2);
        var overlay = CropVlmProposal.ToOverlay(proposal, 1, 2, humanAccepted: true);
        Assert.NotNull(overlay);
        Assert.True(RouteEdgeOverlayGate.CanAffectRouteCost(overlay));
        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[] { overlay! });
        Assert.True(Cost(graph, 1, 2) > before);
        Assert.True(edge.HasBarrier);
    }

    private static RouteGraphData BuildTwoNodeGraph(out GraphNode from, out GraphNode to, out GraphEdge edge)
    {
        from = new GraphNode { Id = 1, Location = new Coordinate(-0.1419, 51.5014) };
        to = new GraphNode { Id = 2, Location = new Coordinate(-0.1278, 51.5074) };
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
        edge = new GraphEdge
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
}
