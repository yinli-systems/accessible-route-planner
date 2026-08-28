using System.Text.Json;
using AccessCity.API.Configuration;
using AccessCity.API.Models;
using AccessCity.API.Services;
using NetTopologySuite.Geometries;

namespace AccessCity.Tests;

/// <summary>
/// In-memory route-quality tests: load OSM fixtures, run AccessCity A* on the graph,
/// and fail on accessibility constraint violations (edge tags, not instruction copy).
/// </summary>
[Trait("Category", LabEval.Category)]
public sealed class RouteAccessibilityConstraintTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [Fact]
    public void StairsFixture_MarksStepsEdge_FromHighwayTagNotInstructionText()
    {
        var graph = FixtureRoutingHarness.LoadGraph(FixtureRoutingHarness.StairsFixtureOsmPath);
        var stairs = graph.Nodes.Values
            .SelectMany(node => node.Edges.Values)
            .Where(edge => edge.HasStairs)
            .ToArray();

        Assert.True(stairs.Length >= 2, "Expected bidirectional highway=steps edges on the fixture.");
        Assert.Contains(graph.Nodes.Values.SelectMany(node => node.Edges.Values), edge =>
            edge.KerbHeight >= 0.10 && !edge.HasStairs);
        Assert.Contains(graph.Nodes.Values.SelectMany(node => node.Edges.Values), edge =>
            string.Equals(edge.SurfaceType, "asphalt", StringComparison.OrdinalIgnoreCase)
            && !edge.HasStairs
            && edge.KerbHeight < 0.01);
    }

    [Fact]
    public async Task WheelchairAvoidStairs_DoesNotTraverseStepsEdge()
    {
        var graph = FixtureRoutingHarness.LoadGraph(FixtureRoutingHarness.StairsFixtureOsmPath);
        var service = FixtureRoutingHarness.Create(graph);

        var pedestrian = await FixtureRoutingHarness.RouteAsync(
            service, 52.48000, -1.90000, 52.48040, -1.90000, "standard");
        var wheelchair = await FixtureRoutingHarness.RouteAsync(
            service, 52.48000, -1.90000, 52.48040, -1.90000, "manual-wheelchair",
            new[] { "avoid-stairs" });

        var pedestrianEdges = FixtureRoutingHarness.EdgesFor(graph, pedestrian);
        var wheelchairEdges = FixtureRoutingHarness.EdgesFor(graph, wheelchair);

        Assert.Contains(pedestrianEdges, edge => edge.HasStairs);
        Assert.DoesNotContain(wheelchairEdges, edge => edge.HasStairs);
        Assert.DoesNotContain(wheelchair.Steps, step => step.HasStairs);
        Assert.True(
            wheelchair.Distance > pedestrian.Distance * 1.2,
            $"Wheelchair detour {wheelchair.Distance:F1}m should be longer than pedestrian {pedestrian.Distance:F1}m.");
        Assert.True(
            wheelchair.Distance <= pedestrian.Distance * 2.5,
            $"Wheelchair detour {wheelchair.Distance:F1}m exceeds 2.5× pedestrian shortest {pedestrian.Distance:F1}m.");
    }

    [Fact]
    public async Task PowerWheelchair_DoesNotUseRaisedKerbShortcut()
    {
        var graph = FixtureRoutingHarness.LoadGraph(FixtureRoutingHarness.StairsFixtureOsmPath);
        var service = FixtureRoutingHarness.Create(graph);
        var route = await FixtureRoutingHarness.RouteAsync(
            service, 52.48000, -1.90000, 52.48040, -1.90000, "power-wheelchair",
            new[] { "avoid-stairs" });

        var edges = FixtureRoutingHarness.EdgesFor(graph, route);
        Assert.NotEmpty(edges);
        Assert.DoesNotContain(edges, edge => edge.HasStairs);
        Assert.DoesNotContain(edges, edge => edge.KerbHeight > 0.025);
        Assert.DoesNotContain(route.Steps, step => step.KerbHeight > 0.025);
    }

    [Fact]
    public async Task FixtureGeometry_FailsWildlyWrongDistance()
    {
        var graph = FixtureRoutingHarness.LoadGraph(FixtureRoutingHarness.StairsFixtureOsmPath);
        var service = FixtureRoutingHarness.Create(graph);
        var route = await FixtureRoutingHarness.RouteAsync(
            service, 52.48000, -1.90000, 52.48040, -1.90000, "standard");

        var direct = RiskScoringService.HaversineDistance(52.48000, -1.90000, 52.48040, -1.90000);
        Assert.InRange(direct, 40, 50);
        Assert.True(route.Distance >= direct * 0.9, $"Route {route.Distance:F1}m shorter than direct {direct:F1}m.");
        Assert.True(route.Distance <= direct * 1.25, $"Standard stairs path {route.Distance:F1}m should stay near {direct:F1}m, not a 200–1500m band.");
        Assert.NotNull(route.Path);
        var startSnap = RiskScoringService.HaversineDistance(
            52.48000, -1.90000, route.Path!.Coordinates.First().Y, route.Path.Coordinates.First().X);
        var endSnap = RiskScoringService.HaversineDistance(
            52.48040, -1.90000, route.Path.Coordinates.Last().Y, route.Path.Coordinates.Last().X);
        Assert.True(startSnap < 15, $"Start snapped {startSnap:F1}m from requested origin.");
        Assert.True(endSnap < 15, $"End snapped {endSnap:F1}m from requested destination.");
    }

    [Fact]
    public async Task BenchmarkRoutesJson_ConstraintsAreExecuted_OnFixtureGraph()
    {
        var graph = FixtureRoutingHarness.LoadGraph(FixtureRoutingHarness.CombinedFixtureOsmPath);
        var service = FixtureRoutingHarness.Create(graph);
        var routes = LoadBenchmarkRoutes();
        var executed = 0;
        var pedestrianCache = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (var route in routes)
        {
            var start = new Coordinate(route.StartLng, route.StartLat);
            var end = new Coordinate(route.EndLng, route.EndLat);
            if (!RouteGraphPathInspector.CanSnap(graph.Nodes, start, end))
            {
                continue;
            }

            executed++;
            var constraints = route.Constraints ?? new RouteAccessibilityConstraints();
            var preferences = RouteAccessibilityConstraintEvaluator.PreferencesFrom(constraints);
            var response = await FixtureRoutingHarness.RouteAsync(
                service,
                route.StartLat,
                route.StartLng,
                route.EndLat,
                route.EndLng,
                route.Profile,
                preferences);

            Assert.NotNull(response);
            var edges = constraints.ExpectZeroLength
                ? Array.Empty<GraphEdge>()
                : FixtureRoutingHarness.EdgesFor(graph, response);

            var pairKey = OdKey(route.StartLat, route.StartLng, route.EndLat, route.EndLng);
            if (!pedestrianCache.TryGetValue(pairKey, out var pedestrianShortest))
            {
                pedestrianShortest = RouteGraphPathInspector.ShortestPedestrianDistanceMetres(
                    graph.Nodes,
                    start,
                    end) ?? 0;
                pedestrianCache[pairKey] = pedestrianShortest;
            }

            var violations = RouteAccessibilityConstraintEvaluator.Evaluate(
                edges,
                constraints,
                response.Distance,
                pedestrianShortest);

            Assert.True(
                violations.Count == 0,
                $"{route.Name}: {string.Join("; ", violations)}");

            if (constraints.MustAvoidStairs)
            {
                Assert.DoesNotContain(response.Steps, step => step.HasStairs);
            }
        }

        Assert.True(
            executed >= 7,
            $"Expected at least 7 benchmark routes to execute on the fixture graph, executed {executed}.");
    }

    [Fact]
    public void GraphQualityGate_FailsWhenWheelchairPathUsesStairs()
    {
        var graph = FixtureRoutingHarness.LoadGraph(FixtureRoutingHarness.StairsFixtureOsmPath);
        var stairsEdges = graph.Nodes.Values
            .SelectMany(node => node.Edges.Values)
            .Where(edge => edge.HasStairs)
            .Take(1)
            .ToArray();
        var constraints = new RouteAccessibilityConstraints
        {
            MustAvoidStairs = true,
            MaxDistanceDeltaPercent = 150
        };
        var violations = RouteAccessibilityConstraintEvaluator.Evaluate(
            stairsEdges,
            constraints,
            routedDistanceMetres: 45,
            pedestrianShortestMetres: 45);

        var response = new RouteGraphProfileResponse
        {
            Routes =
            {
                new RouteGraphProfileRouteResult
                {
                    Name = "fixture-stairs-vs-footway-wheelchair",
                    RedisPayloadBytes = 1024,
                    ArtifactBytes = 2048,
                    EdgeCount = graph.LoadedEdgeCount,
                    HasAltPreprocessing = true,
                    AccessibilityConstraintViolations = violations.ToList()
                }
            }
        };

        var finalized = RouteGraphProfileQualityEvaluator.Finalize(response, new RoutingOptions());
        Assert.False(finalized.QualityGatePassed);
        Assert.True(finalized.AccessibilityConstraintViolationCount > 0);
        Assert.Contains(finalized.QualityGateWarnings, warning =>
            warning.Contains("mustAvoidStairs", StringComparison.OrdinalIgnoreCase)
            || warning.Contains("accessibility constraint", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GraphQualityGate_PassesWhenFixtureWheelchairAvoidsStairs()
    {
        var graph = FixtureRoutingHarness.LoadGraph(FixtureRoutingHarness.StairsFixtureOsmPath);
        var service = FixtureRoutingHarness.Create(graph);
        var pedestrian = await FixtureRoutingHarness.RouteAsync(
            service, 52.48000, -1.90000, 52.48040, -1.90000, "standard");
        var wheelchair = await FixtureRoutingHarness.RouteAsync(
            service, 52.48000, -1.90000, 52.48040, -1.90000, "manual-wheelchair",
            new[] { "avoid-stairs" });
        var violations = RouteAccessibilityConstraintEvaluator.Evaluate(
            FixtureRoutingHarness.EdgesFor(graph, wheelchair),
            new RouteAccessibilityConstraints
            {
                MustAvoidStairs = true,
                MaxDistanceDeltaPercent = 150
            },
            wheelchair.Distance,
            pedestrian.Distance);

        var response = new RouteGraphProfileResponse
        {
            Routes =
            {
                new RouteGraphProfileRouteResult
                {
                    Name = "fixture-stairs-vs-footway-wheelchair",
                    RedisPayloadBytes = 1024,
                    ArtifactBytes = 2048,
                    EdgeCount = graph.LoadedEdgeCount,
                    HasAltPreprocessing = true,
                    AccessibilityConstraintViolations = violations.ToList()
                }
            }
        };

        var finalized = RouteGraphProfileQualityEvaluator.Finalize(response, new RoutingOptions());
        Assert.Empty(violations);
        Assert.True(finalized.QualityGatePassed);
        Assert.Equal(0, finalized.AccessibilityConstraintViolationCount);
    }

    private static BenchmarkRouteCase[] LoadBenchmarkRoutes()
    {
        var json = File.ReadAllText(FixtureRoutingHarness.BenchmarkRoutesPath);
        var routes = JsonSerializer.Deserialize<BenchmarkRouteCase[]>(json, JsonOptions);
        Assert.NotNull(routes);
        Assert.True(routes!.Length >= 5);
        return routes;
    }

    private static string OdKey(double startLat, double startLng, double endLat, double endLng) =>
        $"{startLat:F5},{startLng:F5}->{endLat:F5},{endLng:F5}";

    private sealed class BenchmarkRouteCase
    {
        public string Name { get; set; } = "";
        public string Profile { get; set; } = "standard";
        public double StartLat { get; set; }
        public double StartLng { get; set; }
        public double EndLat { get; set; }
        public double EndLng { get; set; }
        public RouteAccessibilityConstraints? Constraints { get; set; }
        public string? PairedWith { get; set; }
    }
}
