using AccessCity.API.Models;

namespace AccessCity.API.Services;

public static class RouteEdgeOverlayPromotionStates
{
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";
}

/// <summary>
/// Fail-closed promotion gate: only human-accepted, well-formed overlays may
/// change <see cref="RouteSafetyCost"/>. Pending, low-confidence, malformed,
/// rejected, and second-review rows are dropped. Raw vision stays
/// <c>forRouteDecision: false</c> and never writes here.
/// </summary>
public static class RouteEdgeOverlayGate
{
    public const double MinimumAcceptedConfidence = 0.55;

    public static bool CanAffectRouteCost(RouteEdgeOverlay? overlay)
    {
        if (overlay is null || !IsWellFormed(overlay) || overlay.RequiresSecondReview)
        {
            return false;
        }

        if (overlay.Confidence < MinimumAcceptedConfidence)
        {
            return false;
        }

        var state = string.IsNullOrWhiteSpace(overlay.PromotionState)
            ? RouteEdgeOverlayPromotionStates.Accepted
            : overlay.PromotionState.Trim();

        return string.Equals(state, RouteEdgeOverlayPromotionStates.Accepted, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<RouteEdgeOverlay> SelectForRouteCost(IEnumerable<RouteEdgeOverlay>? overlays) =>
        (overlays ?? Array.Empty<RouteEdgeOverlay>()).Where(CanAffectRouteCost).ToList();

    public static bool IsWellFormed(RouteEdgeOverlay overlay)
    {
        if (string.IsNullOrWhiteSpace(overlay.Kind))
        {
            return false;
        }

        var kind = overlay.Kind.Trim().ToLowerInvariant();
        if (kind != RouteEdgeOverlayKinds.Obstacle
            && kind != RouteEdgeOverlayKinds.CurbRamp
            && kind != RouteEdgeOverlayKinds.Surface)
        {
            return false;
        }

        var hasNodes = overlay.FromNodeId != 0 && overlay.ToNodeId != 0 && overlay.FromNodeId != overlay.ToNodeId;
        var hasCoords = Math.Abs(overlay.Latitude) <= 90
                        && Math.Abs(overlay.Longitude) <= 180
                        && (Math.Abs(overlay.Latitude) > 0.0001 || Math.Abs(overlay.Longitude) > 0.0001);
        return hasNodes || hasCoords;
    }

    public static OverlayPromotionCounts Count(IEnumerable<RouteEdgeOverlay>? overlays)
    {
        var accepted = 0;
        var rejected = 0;
        var pending = 0;
        var lowConfidence = 0;
        var malformed = 0;
        var secondReview = 0;

        foreach (var overlay in overlays ?? Array.Empty<RouteEdgeOverlay>())
        {
            if (!IsWellFormed(overlay))
            {
                malformed++;
                continue;
            }

            if (overlay.RequiresSecondReview)
            {
                secondReview++;
            }

            if (overlay.Confidence < MinimumAcceptedConfidence)
            {
                lowConfidence++;
            }

            var state = string.IsNullOrWhiteSpace(overlay.PromotionState)
                ? RouteEdgeOverlayPromotionStates.Accepted
                : overlay.PromotionState.Trim();
            if (string.Equals(state, RouteEdgeOverlayPromotionStates.Rejected, StringComparison.OrdinalIgnoreCase))
            {
                rejected++;
            }
            else if (string.Equals(state, RouteEdgeOverlayPromotionStates.Pending, StringComparison.OrdinalIgnoreCase))
            {
                pending++;
            }
            else if (CanAffectRouteCost(overlay))
            {
                accepted++;
            }
        }

        return new OverlayPromotionCounts(accepted, rejected, pending, lowConfidence, malformed, secondReview);
    }
}

public readonly record struct OverlayPromotionCounts(
    int Accepted,
    int Rejected,
    int Pending,
    int LowConfidence,
    int Malformed,
    int RequiresSecondReview);
