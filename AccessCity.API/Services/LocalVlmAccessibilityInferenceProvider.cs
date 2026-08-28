using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AccessCity.API.Configuration;
using AccessCity.API.Models;
using Microsoft.Extensions.Options;

namespace AccessCity.API.Services;

/// <summary>
/// Local VLM crop-review HTTP provider.
/// Hits POST /v1/local-vlm/review on the Apple Silicon mlx-vlm / ollama
/// service. Suggestions stay forRouteDecision false. Overlays write only
/// after human accept through <see cref="RouteEdgeOverlayService"/>.
/// </summary>
public sealed class LocalVlmAccessibilityInferenceProvider
{
    public const string DefaultDevelopmentEndpoint = "http://127.0.0.1:8096";
    public const string DefaultModel = "mlx-community/Qwen3-VL-8B-Instruct-4bit";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly AiEnrichmentOptions _options;

    public LocalVlmAccessibilityInferenceProvider(
        HttpClient httpClient,
        IOptions<AiEnrichmentOptions> options)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _httpClient.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.VlmTimeoutSeconds, 1, 180));
    }

    public bool IsConfigured =>
        Uri.TryCreate(ResolveBase(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    public async Task<AccessibilityAiInferenceResult> InferAsync(
        long assetId,
        InfrastructureAccessibilityProfile profile,
        AccessibilityAiInferenceRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("Local VLM endpoint is not configured.");
        }

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, ResolveReviewEndpoint());
        httpRequest.Content = JsonContent.Create(BuildRequestPayload(request), options: JsonOptions);

        using var response = await _httpClient.SendAsync(httpRequest, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var parsed = await JsonSerializer.DeserializeAsync<LocalVlmReviewResponse>(stream, JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("Local VLM review JSON could not be parsed.");

        var proposal = CropVlmProposal.Parse(
            parsed.Ramp,
            parsed.Tactile,
            parsed.Surface,
            parsed.Obstacle,
            parsed.Confidence,
            parsed.Abstain,
            parsed.Explanation);

        var candidates = CropVlmProposal.ToCandidates(proposal);
        var filtered = candidates
            .Where(candidate => candidate.Confidence >= _options.MinimumCandidateConfidence && candidate.Attribute != "unknown")
            .Take(12)
            .ToList();

        var summary = parsed.Abstain || proposal is null
            ? string.IsNullOrWhiteSpace(parsed.Explanation)
                ? "Local VLM abstained; no overlay will be written."
                : parsed.Explanation.Trim()
            : $"Local VLM generated {filtered.Count} review-only accessibility candidate(s).";

        return new AccessibilityAiInferenceResult
        {
            InfrastructureAssetId = assetId,
            ForRouteDecision = false,
            Provider = "local-vlm",
            Model = string.IsNullOrWhiteSpace(parsed.Model)
                ? (string.IsNullOrWhiteSpace(_options.VlmModel) ? DefaultModel : _options.VlmModel)
                : parsed.Model,
            GeneratedAtUtc = DateTime.UtcNow,
            AdminSummary = summary,
            AttributeCandidates = filtered,
            DraftVerification = request.IncludeDraftVerification
                ? AccessibilityCandidateDraftBuilder.BuildDraftVerification(filtered, request)
                : null,
            Guardrails = LocalAccessibilityAiInferenceProvider.StandardGuardrails(),
            Limitations =
            [
                "Local VLM reviews RampNet/field crops against a short DfT Inclusive Mobility (2021) rubric. It is not a detector.",
                "RampNet remains the localisation model. This path is not UK F1 and not multimodal SOTA.",
                "Candidates require human accept through RouteEdgeOverlayService before they can change RouteSafetyCost.",
                VlmRouteCostSuggestion.UnsafeAutoWriteWarning,
                "This endpoint is outside routing hot paths and never sets forRouteDecision true."
            ]
        };
    }

    private object BuildRequestPayload(AccessibilityAiInferenceRequest request)
    {
        var photos = request.Photos.Select(photo => new Dictionary<string, string?>
        {
            ["url"] = string.IsNullOrWhiteSpace(photo.Url) ? null : photo.Url,
            ["imageBase64"] = string.IsNullOrWhiteSpace(photo.ImageBase64) ? null : photo.ImageBase64,
            ["caption"] = photo.Caption
        });

        return new
        {
            images = photos,
            osmTags = request.OsmTags,
            slopePercent = request.SlopePercent,
            observation = request.ObservationText
        };
    }

    private Uri ResolveReviewEndpoint()
    {
        var configured = ResolveBase().TrimEnd('/');
        if (configured.EndsWith("/v1/local-vlm/review", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri(configured, UriKind.Absolute);
        }

        return new Uri($"{configured}/v1/local-vlm/review", UriKind.Absolute);
    }

    private string ResolveBase() =>
        (_options.VlmEndpoint ?? string.Empty).Trim();

    private sealed class LocalVlmReviewResponse
    {
        public string? Ramp { get; set; }
        public bool? Tactile { get; set; }
        public string? Surface { get; set; }
        public bool? Obstacle { get; set; }
        public double Confidence { get; set; }
        public bool Abstain { get; set; }
        public string Explanation { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string Provider { get; set; } = "local-vlm";
        public bool ForRouteDecision { get; set; }
    }
}
