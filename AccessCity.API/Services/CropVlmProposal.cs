using AccessCity.API.Models;

namespace AccessCity.API.Services;

/// <summary>
/// Second-stage crop-VLM proposals around RampNet peaks. Review-queue only.
/// Never writes <see cref="RouteSafetyCost"/>. Abstain and malformed payloads
/// do not become overlays. Human accept still goes through
/// <see cref="RouteEdgeOverlayService"/>.
/// </summary>
public static class CropVlmProposal
{
    public const bool ForRouteDecision = false;

    public sealed record Proposal(
        string? Ramp,
        bool? Tactile,
        string? Surface,
        bool? Obstacle,
        double Confidence,
        bool Abstain,
        string? Explanation = null);

    public static Proposal? Parse(
        string? ramp,
        bool? tactile,
        string? surface,
        bool? obstacle,
        double confidence,
        bool abstain,
        string? explanation = null)
    {
        if (confidence is < 0 or > 1)
        {
            return null;
        }

        if (ramp is not null)
        {
            var normalized = ramp.Trim().ToLowerInvariant();
            if (normalized is not "ramp" and not "no_ramp")
            {
                return null;
            }

            ramp = normalized;
        }

        return new Proposal(ramp, tactile, surface, obstacle, confidence, abstain, explanation);
    }

    public static List<MissingOsmAttributeCandidate> ToCandidates(Proposal? proposal)
    {
        if (proposal is null || proposal.Abstain)
        {
            return [];
        }

        var evidence = string.IsNullOrWhiteSpace(proposal.Explanation)
            ? "Local VLM crop review."
            : proposal.Explanation.Trim();
        var candidates = new List<MissingOsmAttributeCandidate>();
        if (proposal.Ramp == "ramp")
        {
            candidates.Add(Candidate("curb_ramp", "true", proposal.Confidence, evidence));
        }
        else if (proposal.Ramp == "no_ramp")
        {
            candidates.Add(Candidate("curb_ramp", "false", proposal.Confidence, evidence));
        }

        if (proposal.Tactile == true)
        {
            candidates.Add(Candidate("tactile_paving", "true", proposal.Confidence, evidence));
        }
        else if (proposal.Tactile == false)
        {
            candidates.Add(Candidate("tactile_paving", "false", proposal.Confidence, evidence));
        }

        if (proposal.Obstacle == true)
        {
            candidates.Add(Candidate("obstacle", "true", proposal.Confidence, evidence));
        }
        else if (proposal.Obstacle == false)
        {
            candidates.Add(Candidate("obstacle", "false", proposal.Confidence, evidence));
        }

        if (!string.IsNullOrWhiteSpace(proposal.Surface))
        {
            candidates.Add(Candidate("surface", proposal.Surface.Trim(), proposal.Confidence, evidence));
        }

        return candidates;
    }

    private static MissingOsmAttributeCandidate Candidate(
        string attribute,
        string value,
        double confidence,
        string evidence) =>
        new()
        {
            Attribute = attribute,
            Value = value,
            Confidence = Math.Clamp(confidence, 0, 0.95),
            Evidence = evidence,
            Source = "accesscity_local_vlm",
            CanAutoApply = false
        };

    public static RouteEdgeOverlay? ToOverlay(
        Proposal? proposal,
        long fromNodeId,
        long toNodeId,
        bool humanAccepted)
    {
        if (proposal is null || proposal.Abstain)
        {
            return null;
        }

        if (proposal.Ramp is null && proposal.Obstacle is null && proposal.Tactile is null && string.IsNullOrWhiteSpace(proposal.Surface))
        {
            return null;
        }

        var kind = proposal.Obstacle == true
            ? RouteEdgeOverlayKinds.Obstacle
            : proposal.Ramp is not null
                ? RouteEdgeOverlayKinds.CurbRamp
                : RouteEdgeOverlayKinds.Surface;

        var accepted = humanAccepted;
        return new RouteEdgeOverlay
        {
            FromNodeId = fromNodeId,
            ToNodeId = toNodeId,
            Kind = kind,
            HasCurbRamp = proposal.Ramp == "ramp" ? true : proposal.Ramp == "no_ramp" ? false : null,
            HasBarrier = proposal.Obstacle,
            HasTactilePaving = proposal.Tactile,
            SurfaceType = string.IsNullOrWhiteSpace(proposal.Surface) ? null : proposal.Surface.Trim(),
            PromotionState = accepted
                ? RouteEdgeOverlayPromotionStates.Accepted
                : RouteEdgeOverlayPromotionStates.Pending,
            Confidence = proposal.Confidence,
            RequiresSecondReview = !accepted
        };
    }
}
