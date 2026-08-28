using AccessCity.API.Services;
using AccessCity.API.Models;

namespace AccessCity.Tests;

internal static class RouteGeometryAssertions
{
    public static void AssertPlausibleWalkingGeometry(
        RouteResponse result,
        double startLng,
        double startLat,
        double endLng,
        double endLat,
        double minDetourFactor = 0.9,
        double maxDetourFactor = 1.85,
        double maxEndpointSnapMetres = 180)
    {
        Assert.NotNull(result);
        Assert.NotNull(result.Path);
        Assert.True(result.Path!.Coordinates.Length >= 2, "Route path must have geometry.");

        var direct = RiskScoringService.HaversineDistance(startLat, startLng, endLat, endLng);
        var min = direct * minDetourFactor;
        var max = Math.Max(direct * maxDetourFactor, direct + 80);
        Assert.True(
            result.Distance >= min,
            $"Distance {result.Distance:F0}m is impossibly shorter than {min:F0}m (direct {direct:F0}m).");
        Assert.True(
            result.Distance <= max,
            $"Distance {result.Distance:F0}m exceeds {max:F0}m for a {direct:F0}m OD pair (wildly wrong geometry).");

        var first = result.Path.Coordinates.First();
        var last = result.Path.Coordinates.Last();
        var startSnap = RiskScoringService.HaversineDistance(startLat, startLng, first.Y, first.X);
        var endSnap = RiskScoringService.HaversineDistance(endLat, endLng, last.Y, last.X);
        Assert.True(
            startSnap < maxEndpointSnapMetres,
            $"Route start snapped {startSnap:F0}m from the requested origin.");
        Assert.True(
            endSnap < maxEndpointSnapMetres,
            $"Route end snapped {endSnap:F0}m from the requested destination.");
    }
}
