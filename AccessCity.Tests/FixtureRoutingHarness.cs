using AccessCity.API.Configuration;
using AccessCity.API.Models;
using AccessCity.API.Services;
using AccessCity.API.Services.External;
using Microsoft.Extensions.Options;
using Moq;
using NetTopologySuite.Geometries;

namespace AccessCity.Tests;

internal static class FixtureRoutingHarness
{
    public static string CombinedFixtureOsmPath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "test-network.osm");

    public static string StairsFixtureOsmPath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "stairs-vs-footway.osm");

    public static string BenchmarkRoutesPath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "benchmark-routes.json");

    public static RouteGraphData LoadGraph(string osmPath)
    {
        var loaded = OsmWalkableGraphLoader.Load(osmPath);
        return OsmWalkableGraphLoader.ToRouteGraphData(loaded);
    }

    public static RoutingService Create(RouteGraphData graph)
    {
        var risk = new Mock<IRiskScoringService>();
        risk.Setup(x => x.QuickRisk(
                It.IsAny<double>(),
                It.IsAny<double>(),
                It.IsAny<IEnumerable<HazardReport>>(),
                It.IsAny<double>()))
            .Returns(0);

        var osrm = new Mock<IOsrmClient>();
        osrm.Setup(x => x.GetAlternativeRoutesAsync(
                It.IsAny<Coordinate>(),
                It.IsAny<Coordinate>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<OsrmRouteResult>());
        osrm.Setup(x => x.GetRouteAsync(
                It.IsAny<Coordinate>(),
                It.IsAny<Coordinate>(),
                It.IsAny<List<Coordinate>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((OsrmRouteResult?)null);

        var routeGraph = new Mock<IRouteGraphRepository>();
        routeGraph.Setup(x => x.LoadGraphAsync(
                It.IsAny<Coordinate>(),
                It.IsAny<Coordinate>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(graph);
        routeGraph.Setup(x => x.LoadGraphAsync(
                It.IsAny<Coordinate>(),
                It.IsAny<Coordinate>(),
                It.IsAny<RouteGraphLoadOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(graph);

        var routeGraphStatus = new Mock<IRouteGraphStatusService>();
        routeGraphStatus.Setup(x => x.GetVersionAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync("fixture-graph");
        routeGraphStatus.Setup(x => x.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RouteGraphCoverageStatus(
                graph.Nodes.Count,
                graph.LoadedEdgeCount,
                true,
                "fixture-graph",
                null,
                null,
                null,
                null,
                null));

        var routeCache = new Mock<IRouteCacheService>();
        routeCache.Setup(x => x.TryGetAsync(It.IsAny<string>()))
            .ReturnsAsync((RouteResponse?)null);
        routeCache.Setup(x => x.SetAsync(It.IsAny<string>(), It.IsAny<RouteResponse>()))
            .Returns(Task.CompletedTask);
        routeCache.Setup(x => x.BuildKey(
                It.IsAny<double>(),
                It.IsAny<double>(),
                It.IsAny<double>(),
                It.IsAny<double>(),
                It.IsAny<string>(),
                It.IsAny<double>(),
                It.IsAny<IEnumerable<string>?>(),
                It.IsAny<string?>()))
            .Returns((double a, double b, double c, double d, string profile, double w, IEnumerable<string>? prefs, string? ctx)
                => $"route:{profile}:{a:F5}:{b:F5}:{c:F5}:{d:F5}:{w:F2}:{string.Join(',', prefs ?? [])}:{ctx}");

        return new RoutingService(
            risk.Object,
            Mock.Of<IPredictiveRiskModel>(),
            osrm.Object,
            routeGraph.Object,
            routeGraphStatus.Object,
            Mock.Of<IRiskTileCacheService>(),
            routeCache.Object,
            Mock.Of<IHazardRiskGrid>(),
            Mock.Of<IHazardSpatialIndex>(),
            Options.Create(new RoutingOptions
            {
                RouteGraphMaxSnapDistanceMetres = 40,
                RouteGraphCorridorSlicingEnabled = false,
                RouteGraphAdaptiveCorridorWideningEnabled = false
            }));
    }

    public static async Task<RouteResponse> RouteAsync(
        RoutingService service,
        double startLat,
        double startLng,
        double endLat,
        double endLng,
        string profile,
        IEnumerable<string>? preferences = null,
        double safetyWeight = 0.0)
    {
        var request = new RouteRequest
        {
            Start = new Coordinate(startLng, startLat),
            End = new Coordinate(endLng, endLat),
            Profile = profile,
            Preferences = preferences?.ToList() ?? new List<string>(),
            SafetyWeight = safetyWeight
        };
        return await service.FindSafePathAsync(request, Enumerable.Empty<HazardReport>());
    }

    public static IReadOnlyList<GraphEdge> EdgesFor(RouteGraphData graph, RouteResponse route)
    {
        if (route.Path is null)
        {
            return Array.Empty<GraphEdge>();
        }

        return RouteGraphPathInspector.EdgesAlongCoordinates(graph.Nodes, route.Path.Coordinates);
    }
}
