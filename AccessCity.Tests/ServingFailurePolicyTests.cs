using AccessCity.API.Services;
using AccessCity.API.Services.External;
using Microsoft.Extensions.Hosting;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class ServingFailurePolicyTests
{
    [Theory]
    [InlineData(ServingFailureKind.Timeout)]
    [InlineData(ServingFailureKind.QueueSaturated)]
    [InlineData(ServingFailureKind.CalibrationDrift)]
    [InlineData(ServingFailureKind.OsrmDown)]
    [InlineData(ServingFailureKind.CircuitOpen)]
    public void Listed_failures_are_fail_closed(ServingFailureKind kind)
    {
        Assert.True(ServingFailurePolicy.IsFailClosed(kind));
    }

    [Fact]
    public void Production_osrm_down_does_not_silently_fall_back_to_public_demo()
    {
        var fallback = ServingFailurePolicy.ResolveOsrmFallbackBaseUrl(
            "http://accesscity-osrm:5000/route/v1/foot/",
            ServingFailureKind.OsrmDown,
            Environments.Production);

        Assert.Null(fallback);
        Assert.False(ServingFailurePolicy.WouldUsePublicDemo(fallback));
        Assert.True(OsrmEndpoint.IsPublicDemo("http://router.project-osrm.org/route/v1/foot/"));
    }

    [Fact]
    public void Osrm_down_does_not_rewrite_even_if_configured_url_is_the_public_demo()
    {
        var fallback = ServingFailurePolicy.ResolveOsrmFallbackBaseUrl(
            "http://router.project-osrm.org/route/v1/foot/",
            ServingFailureKind.OsrmDown,
            Environments.Production);

        Assert.Null(fallback);
        Assert.False(ServingFailurePolicy.WouldUsePublicDemo(fallback));
    }

    [Fact]
    public void Osrm_client_fail_closed_fallback_is_null_not_public_demo()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "AccessCity.API", "Services", "External", "OsrmClient.cs"));

        Assert.Contains("() => null", source, StringComparison.Ordinal);
        Assert.DoesNotContain("router.project-osrm.org", source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("never rewrite BaseUrl to the public demo host", source, StringComparison.Ordinal);
    }

    [Fact]
    public void FromExternalDependency_maps_osrm_failure_to_osrm_down()
    {
        Assert.Equal(ServingFailureKind.OsrmDown, ServingFailurePolicy.FromExternalDependency("Osrm", "failure"));
        Assert.Equal(ServingFailureKind.Timeout, ServingFailurePolicy.FromExternalDependency("Osrm", "timeout"));
        Assert.Equal(ServingFailureKind.QueueSaturated, ServingFailurePolicy.FromExternalDependency("Osrm", "bulkhead_saturated"));
        Assert.Equal(ServingFailureKind.CircuitOpen, ServingFailurePolicy.FromExternalDependency("Nominatim", "circuit_open"));
        Assert.Equal(ServingFailureKind.CalibrationDrift, Enum.Parse<ServingFailureKind>("CalibrationDrift"));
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
