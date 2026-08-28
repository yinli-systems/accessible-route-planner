using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AccessCity.API.Configuration;
using AccessCity.API.Models;
using Microsoft.Extensions.Options;

namespace AccessCity.API.Services;

/// <summary>
/// OpenAI-compatible VLM (or local llama.cpp / vLLM) that emits the same
/// accessibility task heads as ConvNeXt vision: curb_ramp, obstacle, surface,
/// smoothness, kerb, width. Output is review-only unless a human accepts an
/// overlay or <c>AiEnrichment__AllowRouteDecisionInfluence</c> is explicitly true.
/// </summary>
public sealed class OpenAiCompatibleVlmAccessibilityInferenceProvider
{
    public static readonly string[] TaskHeads =
    [
        "curb_ramp",
        "obstacle",
        "surface",
        "smoothness",
        "kerb_height_metres",
        "width_metres"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly AiEnrichmentOptions _options;

    public OpenAiCompatibleVlmAccessibilityInferenceProvider(
        HttpClient httpClient,
        IOptions<AiEnrichmentOptions> options)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _httpClient.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.VlmTimeoutSeconds, 1, 180));
    }

    public bool IsConfigured =>
        Uri.TryCreate(_options.VlmEndpoint, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    public async Task<AccessibilityAiInferenceResult> InferAsync(
        long assetId,
        InfrastructureAccessibilityProfile profile,
        AccessibilityAiInferenceRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("VLM endpoint is not configured.");
        }

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, ResolveEndpoint());
        var apiKey = ResolveApiKey();
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        httpRequest.Content = JsonContent.Create(BuildRequestPayload(profile, request), options: JsonOptions);

        using var response = await _httpClient.SendAsync(httpRequest, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var content = ExtractChatMessageContent(document.RootElement)
            ?? throw new InvalidOperationException("VLM response did not contain chat message content.");
        var parsed = ParseCandidateOutput(content)
            ?? throw new InvalidOperationException("VLM candidate JSON could not be parsed.");

        var candidates = parsed.Candidates
            .Select(candidate => AccessibilityCandidateNormalizer.ToCandidate(
                candidate.Attribute,
                candidate.Value,
                candidate.Confidence,
                candidate.Evidence,
                "accesscity_vlm",
                "VLM accessibility inference candidate."))
            .Where(candidate => candidate.Confidence >= _options.MinimumCandidateConfidence && candidate.Attribute != "unknown")
            .GroupBy(candidate => candidate.Attribute, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(candidate => candidate.Confidence).First())
            .OrderByDescending(candidate => candidate.Confidence)
            .ThenBy(candidate => candidate.Attribute, StringComparer.Ordinal)
            .Take(12)
            .ToList();

        return new AccessibilityAiInferenceResult
        {
            InfrastructureAssetId = assetId,
            ForRouteDecision = false,
            Provider = "vlm",
            Model = string.IsNullOrWhiteSpace(parsed.Model) ? ResolveModel() : parsed.Model,
            GeneratedAtUtc = DateTime.UtcNow,
            AdminSummary = string.IsNullOrWhiteSpace(parsed.Summary)
                ? $"VLM generated {candidates.Count} review-only accessibility candidate(s)."
                : parsed.Summary.Trim(),
            AttributeCandidates = candidates,
            DraftVerification = request.IncludeDraftVerification
                ? AccessibilityCandidateDraftBuilder.BuildDraftVerification(candidates, request)
                : null,
            Guardrails = LocalAccessibilityAiInferenceProvider.StandardGuardrails(),
            Limitations =
            [
                "VLM output uses the same accessibility task heads as the vision service and is not an authoritative measurement.",
                "Candidates require human accept through RouteEdgeOverlayService before they can change RouteSafetyCost.",
                VlmRouteCostSuggestion.UnsafeAutoWriteWarning,
                "This endpoint is outside routing hot paths and never sets forRouteDecision true."
            ]
        };
    }

    private object BuildRequestPayload(
        InfrastructureAccessibilityProfile profile,
        AccessibilityAiInferenceRequest request)
    {
        var content = new List<object>
        {
            new
            {
                type = "text",
                text = BuildPrompt(profile, request)
            }
        };

        foreach (var photo in request.Photos)
        {
            content.Add(new
            {
                type = "image_url",
                image_url = new
                {
                    url = photo.Url,
                    detail = "low"
                }
            });
        }

        return new
        {
            model = ResolveModel(),
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content = "You extract sidewalk accessibility candidates for AccessCity. Return strict JSON only. Do not recommend routes or change edge costs."
                },
                new
                {
                    role = "user",
                    content
                }
            },
            temperature = 0,
            max_tokens = Math.Clamp(_options.VlmMaxTokens, 128, 4_000),
            response_format = new { type = "json_object" }
        };
    }

    private static string BuildPrompt(
        InfrastructureAccessibilityProfile profile,
        AccessibilityAiInferenceRequest request)
    {
        var observation = string.IsNullOrWhiteSpace(request.ObservationText)
            ? "No text observation supplied."
            : request.ObservationText;
        const string outputShape =
            "{\"summary\":\"string\",\"model\":\"string\",\"candidates\":[{\"attribute\":\"string\",\"value\":\"string\",\"confidence\":0.0,\"evidence\":\"string\"}]}";
        var heads = string.Join(", ", TaskHeads);
        return $"""
        Return JSON only with this exact shape:
        {outputShape}

        Vision-compatible task heads: {heads}.
        Also allowed: tactile_paving, wheelchair, step_free_access.

        Existing profile status={profile.VerificationStatus} confidence={profile.Confidence:0.00}.
        Observation: {observation}
        Photo count: {request.Photos.Count}

        Rules:
        - Produce review candidates only.
        - Do not output markdown.
        - Do not include route geometry or edge-cost changes.
        - If uncertain, lower confidence instead of inventing.
        """;
    }

    private Uri ResolveEndpoint()
    {
        var endpoint = (_options.VlmEndpoint ?? string.Empty).Trim();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var configured)
            || (configured.Scheme != Uri.UriSchemeHttp && configured.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("VLM endpoint is not configured.");
        }

        if (configured.AbsolutePath.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return configured;
        }

        return new Uri($"{configured.ToString().TrimEnd('/')}/chat/completions", UriKind.Absolute);
    }

    private string ResolveModel() =>
        string.IsNullOrWhiteSpace(_options.VlmModel)
            ? LocalVlmAccessibilityInferenceProvider.DefaultModel
            : _options.VlmModel;

    private string? ResolveApiKey() =>
        !string.IsNullOrWhiteSpace(_options.VlmApiKey)
            ? _options.VlmApiKey
            : Environment.GetEnvironmentVariable("VLM_API_KEY")
              ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");

    private static string? ExtractChatMessageContent(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            return null;
        }

        var first = choices[0];
        if (!first.TryGetProperty("message", out var message)
            || !message.TryGetProperty("content", out var content))
        {
            return null;
        }

        return content.ValueKind switch
        {
            JsonValueKind.String => content.GetString(),
            JsonValueKind.Array => string.Join(
                string.Empty,
                content.EnumerateArray()
                    .Select(item => item.TryGetProperty("text", out var text) ? text.GetString() : null)
                    .Where(text => !string.IsNullOrWhiteSpace(text))),
            _ => null
        };
    }

    private static VlmCandidateOutput? ParseCandidateOutput(string content)
    {
        var trimmed = content.Trim();
        if (!trimmed.StartsWith('{'))
        {
            var start = trimmed.IndexOf('{', StringComparison.Ordinal);
            var end = trimmed.LastIndexOf('}');
            if (start >= 0 && end > start)
            {
                trimmed = trimmed[start..(end + 1)];
            }
        }

        return JsonSerializer.Deserialize<VlmCandidateOutput>(trimmed, JsonOptions);
    }

    private sealed class VlmCandidateOutput
    {
        public string Summary { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public List<VlmCandidate> Candidates { get; set; } = [];
    }

    private sealed class VlmCandidate
    {
        public string Attribute { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public double Confidence { get; set; }
        public string Evidence { get; set; } = string.Empty;
    }
}

/// <summary>
/// Maps VLM/vision candidates onto <see cref="RouteEdgeOverlay"/> records.
/// Pending suggestions never change <see cref="RouteSafetyCost"/>. Auto-write
/// requires the explicit <c>AllowRouteDecisionInfluence</c> flag and is unsafe.
/// </summary>
public static class VlmRouteCostSuggestion
{
    public const string UnsafeAutoWriteWarning =
        "Auto-writing VLM suggestions onto route costs is unsafe. Keep AiEnrichment__AllowRouteDecisionInfluence=false unless an operator explicitly accepts that risk.";

    public static bool AllowsAutoRouteCostWrite(AiEnrichmentOptions options) =>
        options.AllowRouteDecisionInfluence;

    public static AccessibilityPathAttributes? ToPathAttributes(
        IEnumerable<MissingOsmAttributeCandidate>? candidates)
    {
        bool? hasBarrier = null;
        bool? hasStairs = null;
        bool? hasCurbRamp = null;
        double? kerbHeightMetres = null;
        string? surface = null;
        string? smoothness = null;
        double? widthMetres = null;
        var hasSignal = false;
        foreach (var candidate in candidates ?? Array.Empty<MissingOsmAttributeCandidate>())
        {
            var attribute = candidate.Attribute.Trim().ToLowerInvariant();
            var value = candidate.Value;
            switch (attribute)
            {
                case "obstacle":
                    hasBarrier = IsAffirmative(value);
                    hasSignal = true;
                    break;
                case "step_free_access":
                    if (IsNegative(value))
                    {
                        hasStairs = true;
                        hasSignal = true;
                    }

                    break;
                case "curb_ramp":
                    hasCurbRamp = IsAffirmative(value);
                    hasSignal = true;
                    break;
                case "kerb_height_metres":
                    kerbHeightMetres = ParseMetres(value) ?? kerbHeightMetres;
                    hasSignal = kerbHeightMetres.HasValue || hasSignal;
                    break;
                case "surface":
                    surface = value;
                    hasSignal = true;
                    break;
                case "smoothness":
                    smoothness = value;
                    hasSignal = true;
                    break;
                case "width_metres":
                    widthMetres = ParseMetres(value) ?? widthMetres;
                    hasSignal = widthMetres.HasValue || hasSignal;
                    break;
            }
        }

        if (!hasSignal)
        {
            return null;
        }

        return new AccessibilityPathAttributes
        {
            HasBarrier = hasBarrier,
            HasStairs = hasStairs,
            HasCurbRamp = hasCurbRamp,
            KerbHeightMetres = kerbHeightMetres,
            Surface = surface,
            Smoothness = smoothness,
            WidthMetres = widthMetres
        };
    }

    public static RouteEdgeOverlay? ToOverlay(
        IEnumerable<MissingOsmAttributeCandidate>? candidates,
        long fromNodeId,
        long toNodeId,
        bool humanAccepted,
        AiEnrichmentOptions? options = null)
    {
        var path = ToPathAttributes(candidates);
        var patch = RouteEdgeOverlayMapper.FromVerification(path);
        if (patch is null)
        {
            return null;
        }

        var accepted = humanAccepted || (options is not null && AllowsAutoRouteCostWrite(options));
        return new RouteEdgeOverlay
        {
            FromNodeId = fromNodeId,
            ToNodeId = toNodeId,
            Kind = patch.Kind,
            HasBarrier = patch.HasBarrier,
            HasStairs = patch.HasStairs,
            HasCurbRamp = patch.HasCurbRamp,
            KerbHeight = patch.KerbHeight,
            SurfaceType = patch.SurfaceType,
            Smoothness = patch.Smoothness,
            WidthMetres = patch.WidthMetres,
            HasTactilePaving = patch.HasTactilePaving,
            Access = patch.Access,
            PromotionState = accepted
                ? RouteEdgeOverlayPromotionStates.Accepted
                : RouteEdgeOverlayPromotionStates.Pending,
            Confidence = 0.8,
            RequiresSecondReview = !accepted
        };
    }

    private static bool IsAffirmative(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        return normalized is "true" or "yes" or "present" or "blocked";
    }

    private static bool IsNegative(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        return normalized is "false" or "no" or "absent" or "missing";
    }

    private static double? ParseMetres(string value)
    {
        var filtered = new string(value.Where(character => char.IsDigit(character) || character is '.' or '-').ToArray());
        return double.TryParse(filtered, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var metres)
            ? metres
            : null;
    }
}
