namespace AccessCity.API.Models;

/// <summary>
/// Accessibility and geometry constraints for a curated route-quality case.
/// Distances are judged against the shortest pedestrian path on the same graph,
/// not against instruction copy or a live third-party API.
/// </summary>
public sealed class RouteAccessibilityConstraints
{
    public bool MustAvoidStairs { get; set; }
    public bool MustAvoidBarriers { get; set; }
    public bool MustAvoidSteep { get; set; }
    public bool MustAvoidConstruction { get; set; }
    public bool MustHaveCrossings { get; set; }
    public bool PreferSmoothSurface { get; set; }
    public bool ExpectZeroLength { get; set; }
    public double? MaxKerbHeightCm { get; set; }
    public double? MinWidthMetres { get; set; }

    /// <summary>
    /// Maximum extra length versus the shortest pedestrian path, as a percent.
    /// Wheelchair routes may be longer; a value of 150 allows 2.5× pedestrian shortest.
    /// </summary>
    public int MaxDistanceDeltaPercent { get; set; } = 50;
}
