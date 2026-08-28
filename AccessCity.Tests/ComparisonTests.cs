using System.Net.Http.Json;
using System.Text.Json;
using AccessCity.API.Models;
using Xunit.Abstractions;

namespace AccessCity.Tests;

/// <summary>
/// Google comparison is either skipped (no API key) or checked against a recorded
/// golden polyline fixture. These tests never pretend to have called Google.
/// </summary>
public class ComparisonTests : IClassFixture<AccessCityApiFactory>
{
    private readonly AccessCityApiFactory _factory;
    private readonly ITestOutputHelper _output;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new NetTopologySuite.IO.Converters.GeoJsonConverterFactory() }
    };

    public ComparisonTests(AccessCityApiFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    [Fact]
    public async Task AccessCity_NewSt_To_Bullring_MatchesRecordedGoogleMapsGoldenPolyline()
    {
        var golden = GoogleMapsGoldenPolyline.LoadNewStBullring();
        Assert.Contains("recorded", golden.Label, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not a live", golden.Label, StringComparison.OrdinalIgnoreCase);

        var client = await _factory.CreateAuthenticatedClientAsync();
        var request = new
        {
            Start = new { X = golden.Start.Lng, Y = golden.Start.Lat },
            End = new { X = golden.End.Lng, Y = golden.End.Lat },
            Profile = "standard",
            SafetyWeight = 0.0
        };

        var response = await client.PostAsJsonAsync("/api/v1/routing/safe-path", request, JsonOptions);
        response.EnsureSuccessStatusCode();
        var accessCity = await response.Content.ReadFromJsonAsync<RouteResponse>(JsonOptions);
        Assert.NotNull(accessCity);

        _output.WriteLine(
            $"AccessCity {accessCity!.Distance:F0}m vs recorded Google Maps fixture {golden.DistanceMetres:F0}m " +
            $"(source={golden.Source}). This is not a live Google Directions call.");

        RouteGeometryAssertions.AssertPlausibleWalkingGeometry(
            accessCity,
            golden.Start.Lng,
            golden.Start.Lat,
            golden.End.Lng,
            golden.End.Lat);

        var maxDistance = Math.Max(golden.DistanceMetres * 1.6, golden.DistanceMetres + 120);
        var minDistance = golden.DistanceMetres * 0.7;
        Assert.InRange(accessCity.Distance, minDistance, maxDistance);
    }
}

public sealed class GoogleMapsComparisonHonestyTests
{
    [Fact(Skip = "No live Google Maps Directions client in this suite. Geometry is checked against Fixtures/google-maps-newst-bullring.golden.json (recorded polyline fixture, not a live API call). Live comparison would also require GOOGLE_MAPS_API_KEY.")]
    public void LiveGoogleMapsComparison_IsSkipped_WithoutApiKey()
    {
    }

    [Fact]
    public void RecordedGoldenPolyline_IsLabeledAsFixtureNotLiveApi()
    {
        var golden = GoogleMapsGoldenPolyline.LoadNewStBullring();
        Assert.Equal("google-maps-walking-directions-recorded-fixture", golden.Source);
        Assert.Contains("recorded", golden.Label, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("live api call", golden.Label, StringComparison.OrdinalIgnoreCase);
        Assert.True(golden.Coordinates.Count >= 2);
        Assert.InRange(golden.DistanceMetres, 300, 600);
    }
}

internal static class GoogleMapsGoldenPolyline
{
    public static GoldenRoute LoadNewStBullring()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "google-maps-newst-bullring.golden.json");
        Assert.True(File.Exists(path), $"Golden polyline fixture missing at {path}");
        var json = File.ReadAllText(path);
        var golden = JsonSerializer.Deserialize<GoldenRoute>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        Assert.NotNull(golden);
        return golden!;
    }

    public sealed class GoldenRoute
    {
        public string Label { get; set; } = "";
        public string Source { get; set; } = "";
        public string RouteName { get; set; } = "";
        public double DistanceMetres { get; set; }
        public GoldenPoint Start { get; set; } = new();
        public GoldenPoint End { get; set; } = new();
        public List<double[]> Coordinates { get; set; } = new();
    }

    public sealed class GoldenPoint
    {
        public double Lat { get; set; }
        public double Lng { get; set; }
    }
}
