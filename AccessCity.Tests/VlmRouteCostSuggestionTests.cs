using AccessCity.API.Configuration;
using AccessCity.API.Models;
using AccessCity.API.Services;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using System.Net;
using System.Text;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class VlmRouteCostSuggestionTests
{
    [Fact]
    public async Task Vlm_suggestion_without_accept_does_not_change_route_safety_cost()
    {
        var result = await InferStubAsync();
        Assert.False(result.ForRouteDecision);
        Assert.Equal("vlm", result.Provider);
        Assert.Contains(result.AttributeCandidates, candidate => candidate.Attribute == "obstacle");
        Assert.All(result.AttributeCandidates, candidate => Assert.False(candidate.CanAutoApply));

        var graph = BuildTwoNodeGraph(out _, out _, out var edge);
        var before = Cost(graph, 1, 2);
        var pending = VlmRouteCostSuggestion.ToOverlay(
            result.AttributeCandidates,
            fromNodeId: 1,
            toNodeId: 2,
            humanAccepted: false,
            options: new AiEnrichmentOptions { AllowRouteDecisionInfluence = false });

        Assert.NotNull(pending);
        Assert.Equal(RouteEdgeOverlayPromotionStates.Pending, pending!.PromotionState);
        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[] { pending });
        Assert.Equal(before, Cost(graph, 1, 2));
        Assert.False(edge.HasBarrier);
    }

    [Fact]
    public async Task Flag_false_does_not_auto_write_overlay()
    {
        var result = await InferStubAsync();
        var options = new AiEnrichmentOptions { AllowRouteDecisionInfluence = false };
        Assert.False(VlmRouteCostSuggestion.AllowsAutoRouteCostWrite(options));

        var overlay = VlmRouteCostSuggestion.ToOverlay(
            result.AttributeCandidates,
            fromNodeId: 1,
            toNodeId: 2,
            humanAccepted: false,
            options);
        Assert.NotNull(overlay);
        Assert.False(RouteEdgeOverlayGate.CanAffectRouteCost(overlay));
        Assert.Contains(VlmRouteCostSuggestion.UnsafeAutoWriteWarning, result.Limitations);
    }

    [Fact]
    public async Task Explicit_flag_can_promote_overlay_and_is_documented_unsafe()
    {
        var result = await InferStubAsync();
        var graph = BuildTwoNodeGraph(out _, out _, out var edge);
        var before = Cost(graph, 1, 2);
        var options = new AiEnrichmentOptions { AllowRouteDecisionInfluence = true };
        Assert.True(VlmRouteCostSuggestion.AllowsAutoRouteCostWrite(options));

        var overlay = VlmRouteCostSuggestion.ToOverlay(
            result.AttributeCandidates,
            fromNodeId: 1,
            toNodeId: 2,
            humanAccepted: false,
            options);
        Assert.NotNull(overlay);
        Assert.Equal(RouteEdgeOverlayPromotionStates.Accepted, overlay!.PromotionState);
        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[] { overlay });
        Assert.True(Cost(graph, 1, 2) > before);
        Assert.True(edge.HasBarrier);
        Assert.Contains(VlmRouteCostSuggestion.UnsafeAutoWriteWarning, result.Limitations);
    }

    [Fact]
    public async Task Human_accept_writes_through_overlay_mapper_with_flag_false()
    {
        var result = await InferStubAsync();
        var graph = BuildTwoNodeGraph(out _, out _, out var edge);
        var before = Cost(graph, 1, 2);
        var overlay = VlmRouteCostSuggestion.ToOverlay(
            result.AttributeCandidates,
            fromNodeId: 1,
            toNodeId: 2,
            humanAccepted: true,
            options: new AiEnrichmentOptions { AllowRouteDecisionInfluence = false });

        RouteEdgeOverlayMapper.ApplyToGraph(graph, new[] { overlay! });
        Assert.True(Cost(graph, 1, 2) > before);
        Assert.True(edge.HasBarrier);
    }

    private static async Task<AccessibilityAiInferenceResult> InferStubAsync()
    {
        var handler = new StubVlmHandler("""
            {
              "choices": [
                {
                  "message": {
                    "content": "{\"summary\":\"raised kerb and blocked pavement\",\"model\":\"stub-vlm\",\"candidates\":[{\"attribute\":\"curb_ramp\",\"value\":\"false\",\"confidence\":0.91,\"evidence\":\"VLM saw no dropped kerb.\"},{\"attribute\":\"obstacle\",\"value\":\"true\",\"confidence\":0.88,\"evidence\":\"VLM saw a barrier.\"},{\"attribute\":\"smoothness\",\"value\":\"bad\",\"confidence\":0.8,\"evidence\":\"Broken surface.\"}]}"
                  }
                }
              ]
            }
            """);
        var provider = new OpenAiCompatibleVlmAccessibilityInferenceProvider(
            new HttpClient(handler),
            Options.Create(new AiEnrichmentOptions
            {
                Provider = "vlm",
                VlmEndpoint = "http://vlm.local/v1",
                VlmModel = "stub-vlm",
                MinimumCandidateConfidence = 0.35,
                AllowRouteDecisionInfluence = false
            }));

        return await provider.InferAsync(
            7,
            new InfrastructureAccessibilityProfile { Confidence = 0.4, VerificationStatus = "partial" },
            new AccessibilityAiInferenceRequest
            {
                Photos = [new AccessibilityPhotoInput { Url = "https://example.com/kerb.jpg", Caption = "raised kerb" }]
            },
            CancellationToken.None);
    }

    private static RouteGraphData BuildTwoNodeGraph(out GraphNode from, out GraphNode to, out GraphEdge edge)
    {
        from = new GraphNode { Id = 1, Location = new Coordinate(-1.8904, 52.4862) };
        to = new GraphNode { Id = 2, Location = new Coordinate(-1.8894, 52.4862) };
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

    private sealed class StubVlmHandler : HttpMessageHandler
    {
        private readonly string _responseJson;

        public StubVlmHandler(string responseJson)
        {
            _responseJson = responseJson;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Assert.EndsWith("/chat/completions", request.RequestUri?.AbsolutePath, StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson, Encoding.UTF8, "application/json")
            });
        }
    }
}
