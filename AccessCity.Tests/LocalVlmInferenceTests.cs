using AccessCity.API.Configuration;
using AccessCity.API.Models;
using AccessCity.API.Services;
using Microsoft.Extensions.Options;
using System.Net;
using System.Text;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class LocalVlmInferenceTests
{
    [Fact]
    public async Task Local_vlm_review_json_is_review_only_and_maps_crop_schema()
    {
        var handler = new StubHandler("""
            {
              "ramp": "no_ramp",
              "tactile": false,
              "surface": "asphalt",
              "obstacle": true,
              "confidence": 0.84,
              "abstain": false,
              "explanation": "Raised kerb, no blister paving, bin on the footway.",
              "forRouteDecision": false,
              "model": "mlx-community/Qwen3-VL-8B-Instruct-4bit",
              "provider": "mlx-vlm"
            }
            """);
        var provider = new LocalVlmAccessibilityInferenceProvider(
            new HttpClient(handler),
            Options.Create(new AiEnrichmentOptions
            {
                Provider = "local-vlm",
                VlmEndpoint = LocalVlmAccessibilityInferenceProvider.DefaultDevelopmentEndpoint,
                VlmModel = LocalVlmAccessibilityInferenceProvider.DefaultModel,
                MinimumCandidateConfidence = 0.35,
                AllowRouteDecisionInfluence = false
            }));

        var jpeg = Convert.ToBase64String(TinyJpeg.Bytes);
        var result = await provider.InferAsync(
            9,
            new InfrastructureAccessibilityProfile { Confidence = 0.4, VerificationStatus = "partial" },
            new AccessibilityAiInferenceRequest
            {
                Photos = [new AccessibilityPhotoInput { ImageBase64 = jpeg, Caption = "kerb crop" }],
                OsmTags = new Dictionary<string, string> { ["kerb"] = "raised" },
                SlopePercent = null
            },
            CancellationToken.None);

        Assert.Equal("local-vlm", result.Provider);
        Assert.False(result.ForRouteDecision);
        Assert.Equal(LocalVlmAccessibilityInferenceProvider.DefaultModel, result.Model);
        Assert.Contains(result.AttributeCandidates, candidate => candidate.Attribute == "curb_ramp" && candidate.Value == "false");
        Assert.Contains(result.AttributeCandidates, candidate => candidate.Attribute == "obstacle" && candidate.Value == "true");
        Assert.Contains(result.AttributeCandidates, candidate => candidate.Attribute == "tactile_paving" && candidate.Value == "false");
        Assert.All(result.AttributeCandidates, candidate => Assert.False(candidate.CanAutoApply));
        Assert.Contains(VlmRouteCostSuggestion.UnsafeAutoWriteWarning, result.Limitations);
        Assert.Contains("Inclusive Mobility", result.Limitations[0], StringComparison.Ordinal);
        Assert.EndsWith("/v1/local-vlm/review", handler.RequestPath, StringComparison.Ordinal);
        Assert.Contains("imageBase64", handler.RequestJson, StringComparison.Ordinal);
        Assert.Contains("osmTags", handler.RequestJson, StringComparison.Ordinal);

        var overlay = VlmRouteCostSuggestion.ToOverlay(
            result.AttributeCandidates,
            fromNodeId: 1,
            toNodeId: 2,
            humanAccepted: false,
            options: new AiEnrichmentOptions { AllowRouteDecisionInfluence = false });
        Assert.NotNull(overlay);
        Assert.Equal(RouteEdgeOverlayPromotionStates.Pending, overlay!.PromotionState);
        Assert.False(RouteEdgeOverlayGate.CanAffectRouteCost(overlay));
    }

    [Fact]
    public async Task Parse_failure_or_abstain_does_not_emit_candidates()
    {
        var handler = new StubHandler("""
            {
              "ramp": null,
              "tactile": null,
              "surface": null,
              "obstacle": null,
              "confidence": 0.0,
              "abstain": true,
              "explanation": "Crop is night-time and occluded.",
              "forRouteDecision": false,
              "model": "stub-local-vlm"
            }
            """);
        var provider = new LocalVlmAccessibilityInferenceProvider(
            new HttpClient(handler),
            Options.Create(new AiEnrichmentOptions
            {
                Provider = "local-vlm",
                VlmEndpoint = "http://127.0.0.1:8096",
                AllowRouteDecisionInfluence = false
            }));

        var result = await provider.InferAsync(
            3,
            new InfrastructureAccessibilityProfile(),
            new AccessibilityAiInferenceRequest
            {
                Photos = [new AccessibilityPhotoInput { ImageBase64 = Convert.ToBase64String(TinyJpeg.Bytes) }]
            },
            CancellationToken.None);

        Assert.Empty(result.AttributeCandidates);
        Assert.False(result.ForRouteDecision);
        Assert.Contains("occluded", result.AdminSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Null(CropVlmProposal.ToOverlay(
            CropVlmProposal.Parse(null, null, null, null, 0, abstain: true, explanation: "occluded"),
            1,
            2,
            humanAccepted: true));
    }

    [Fact]
    public void Crop_schema_candidates_never_auto_apply()
    {
        var proposal = CropVlmProposal.Parse(
            "ramp",
            tactile: true,
            surface: "asphalt",
            obstacle: false,
            confidence: 0.9,
            abstain: false,
            explanation: "Dropped kerb with blister paving.");
        var candidates = CropVlmProposal.ToCandidates(proposal);
        Assert.Contains(candidates, candidate => candidate.Attribute == "curb_ramp" && candidate.Value == "true");
        Assert.Contains(candidates, candidate => candidate.Attribute == "tactile_paving" && candidate.Value == "true");
        Assert.All(candidates, candidate => Assert.False(candidate.CanAutoApply));
        Assert.All(candidates, candidate => Assert.Equal("accesscity_local_vlm", candidate.Source));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly string _responseJson;

        public StubHandler(string responseJson)
        {
            _responseJson = responseJson;
        }

        public string RequestJson { get; private set; } = string.Empty;
        public string RequestPath { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestPath = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (request.Content is not null)
            {
                RequestJson = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson, Encoding.UTF8, "application/json")
            };
        }
    }
}

internal static class TinyJpeg
{
    // 1x1 JPEG used so the C# client accepts a real crop payload while the HTTP model is stubbed.
    public static readonly byte[] Bytes =
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01,
        0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0xFF, 0xDB, 0x00, 0x43,
        0x00, 0x08, 0x06, 0x06, 0x07, 0x06, 0x05, 0x08, 0x07, 0x07, 0x07, 0x09,
        0x09, 0x08, 0x0A, 0x0C, 0x14, 0x0D, 0x0C, 0x0B, 0x0B, 0x0C, 0x19, 0x12,
        0x13, 0x0F, 0x14, 0x1D, 0x1A, 0x1F, 0x1E, 0x1D, 0x1A, 0x1C, 0x1C, 0x20,
        0x24, 0x2E, 0x27, 0x20, 0x22, 0x2C, 0x23, 0x1C, 0x1C, 0x28, 0x37, 0x29,
        0x2C, 0x30, 0x31, 0x34, 0x34, 0x34, 0x1F, 0x27, 0x39, 0x3D, 0x38, 0x32,
        0x3C, 0x2E, 0x33, 0x34, 0x32, 0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x01,
        0x00, 0x01, 0x01, 0x01, 0x11, 0x00, 0xFF, 0xC4, 0x00, 0x1F, 0x00, 0x00,
        0x01, 0x05, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
        0x09, 0x0A, 0x0B, 0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F,
        0x00, 0x7B, 0x9F, 0xFF, 0xD9
    ];
}
