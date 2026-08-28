using System.Text.Json;
using AccessCity.API.Models;
using AccessCity.API.Services;
using NetTopologySuite.Geometries;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class RouteEvalReporterTests
{
    [Fact]
    public async Task Fixture_smoke_emits_schema_with_holdout_and_uk_shift_gap()
    {
        var cases = await RouteEvalHarness.RunAsync();
        var report = RouteEvalReporter.Build(cases, new DateTimeOffset(2026, 8, 28, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(RouteEvalReport.CurrentSchemaVersion, report.SchemaVersion);
        Assert.True(report.Smoke.N >= 7, $"Expected at least 7 smoke cases, got {report.Smoke.N}.");
        Assert.Equal("run", report.Smoke.Status);
        Assert.True(report.HoldoutLabeled.N >= 1);
        Assert.Equal("not_run_on_fixture", report.HoldoutLabeled.Status);
        Assert.Equal(0, report.Smoke.Violating);
        Assert.Equal(0, report.Smoke.EdgeTagViolationRate);
        Assert.NotEmpty(report.ByFixtureProfile);
        Assert.Equal("UK", report.Vision.UkShift.Region);
        Assert.Equal("missing", report.Vision.UkShift.Status);
        Assert.Null(report.Vision.UkShift.F1);

        var root = FindRepositoryRoot();
        var output = Path.Combine(root, "docs", "route-eval", "latest");
        if (ShouldWriteSnapshot())
        {
            RouteEvalReporter.Write(output, report);
        }

        var snapshotPath = Path.Combine(output, "metrics.json");
        Assert.True(File.Exists(snapshotPath), "Checked-in docs/route-eval/latest/metrics.json is required.");
        using var snapshot = JsonDocument.Parse(File.ReadAllText(snapshotPath));
        Assert.Equal(
            RouteEvalReport.CurrentSchemaVersion,
            snapshot.RootElement.GetProperty("schemaVersion").GetString());
        Assert.Equal("missing", snapshot.RootElement.GetProperty("vision").GetProperty("ukShift").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, snapshot.RootElement.GetProperty("vision").GetProperty("ukShift").GetProperty("f1").ValueKind);
        Assert.True(File.Exists(Path.Combine(output, "SUMMARY.md")));
    }

    private static bool ShouldWriteSnapshot()
    {
        var value = Environment.GetEnvironmentVariable("ACCESSCITY_WRITE_ROUTE_EVAL");
        return string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
               || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            if (File.Exists(Path.Combine(current.FullName, "CodeConquerors.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing CodeConquerors.sln.");
    }
}

internal static class RouteEvalHarness
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<IReadOnlyList<RouteEvalCaseResult>> RunAsync()
    {
        var stairs = FixtureRoutingHarness.LoadGraph(FixtureRoutingHarness.StairsFixtureOsmPath);
        var combined = FixtureRoutingHarness.LoadGraph(FixtureRoutingHarness.CombinedFixtureOsmPath);
        var stairsService = FixtureRoutingHarness.Create(stairs);
        var combinedService = FixtureRoutingHarness.Create(combined);
        var routes = LoadBenchmarkRoutes();
        var results = new List<RouteEvalCaseResult>();

        foreach (var route in routes)
        {
            var start = new Coordinate(route.StartLng, route.StartLat);
            var end = new Coordinate(route.EndLng, route.EndLat);
            var stairsSnap = RouteGraphPathInspector.CanSnap(stairs.Nodes, start, end);
            var combinedSnap = RouteGraphPathInspector.CanSnap(combined.Nodes, start, end);
            if (!stairsSnap && !combinedSnap)
            {
                results.Add(new RouteEvalCaseResult
                {
                    Name = route.Name,
                    Fixture = "city-holdout",
                    Profile = route.Profile,
                    Executed = false,
                    IsSmoke = false,
                    EdgeTagViolations = Array.Empty<string>()
                });
                continue;
            }

            var useStairs = stairsSnap;
            var graph = useStairs ? stairs : combined;
            var service = useStairs ? stairsService : combinedService;
            var fixtureName = useStairs ? "stairs-vs-footway.osm" : "test-network.osm";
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
            var edges = constraints.ExpectZeroLength
                ? Array.Empty<GraphEdge>()
                : FixtureRoutingHarness.EdgesFor(graph, response);
            var pedestrianShortest = constraints.ExpectZeroLength
                ? 0
                : RouteGraphPathInspector.ShortestPedestrianDistanceMetres(graph.Nodes, start, end) ?? 0;
            var violations = RouteAccessibilityConstraintEvaluator.Evaluate(
                edges,
                constraints,
                response.Distance,
                pedestrianShortest);

            results.Add(new RouteEvalCaseResult
            {
                Name = route.Name,
                Fixture = fixtureName,
                Profile = route.Profile,
                Executed = true,
                IsSmoke = true,
                EdgeTagViolations = violations
            });
        }

        return results;
    }

    private static BenchmarkRouteCase[] LoadBenchmarkRoutes()
    {
        var json = File.ReadAllText(FixtureRoutingHarness.BenchmarkRoutesPath);
        var routes = JsonSerializer.Deserialize<BenchmarkRouteCase[]>(json, JsonOptions);
        if (routes is null || routes.Length == 0)
        {
            throw new InvalidOperationException("benchmark-routes.json is empty.");
        }

        return routes;
    }

    private sealed class BenchmarkRouteCase
    {
        public string Name { get; set; } = "";
        public string Profile { get; set; } = "standard";
        public double StartLat { get; set; }
        public double StartLng { get; set; }
        public double EndLat { get; set; }
        public double EndLng { get; set; }
        public RouteAccessibilityConstraints? Constraints { get; set; }
    }
}
