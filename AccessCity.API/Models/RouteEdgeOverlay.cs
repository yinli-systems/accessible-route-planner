using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace AccessCity.API.Models;

public sealed class RouteEdgeOverlay
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public long RouteEdgeId { get; set; }
    public long FromNodeId { get; set; }
    public long ToNodeId { get; set; }
    public Guid? SubmissionId { get; set; }
    public AccessibilityVerificationSubmission? Submission { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string Kind { get; set; } = RouteEdgeOverlayKinds.Obstacle;
    public bool? HasBarrier { get; set; }
    public bool? HasStairs { get; set; }
    public bool? HasCurbRamp { get; set; }
    public double? KerbHeight { get; set; }
    public string? SurfaceType { get; set; }
    public string? Smoothness { get; set; }
    public double? WidthMetres { get; set; }
    public bool? HasTactilePaving { get; set; }
    public string? Access { get; set; }
    public DateTime AppliedAtUtc { get; set; } = DateTime.UtcNow;
    public JsonDocument Payload { get; set; } = JsonDocument.Parse("{}");

    /// <summary>
    /// In-memory promotion state. Persisted overlays are accepted by construction
    /// (only written after human apply). Pending/rejected candidates never reach RouteSafetyCost.
    /// </summary>
    [NotMapped]
    public string PromotionState { get; set; } = "accepted";

    [NotMapped]
    public double Confidence { get; set; } = 1.0;

    [NotMapped]
    public bool RequiresSecondReview { get; set; }
}

public static class RouteEdgeOverlayKinds
{
    public const string Obstacle = "obstacle";
    public const string CurbRamp = "curb_ramp";
    public const string Surface = "surface";
}
