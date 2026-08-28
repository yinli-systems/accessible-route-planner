using AccessCity.API.Services.External;
using Microsoft.Extensions.Hosting;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class OsrmEndpointTests
{
    [Theory]
    [InlineData(null, "http://127.0.0.1:5000/route/v1/foot/")]
    [InlineData("", "http://127.0.0.1:5000/route/v1/foot/")]
    [InlineData("http://osrm:5000", "http://osrm:5000/route/v1/foot/")]
    [InlineData("http://osrm:5000/", "http://osrm:5000/route/v1/foot/")]
    [InlineData("http://osrm:5000/route/v1/foot", "http://osrm:5000/route/v1/foot/")]
    [InlineData("http://osrm:5000/route/v1/foot/", "http://osrm:5000/route/v1/foot/")]
    [InlineData("http://osrm:5000/route/v1/walking/", "http://osrm:5000/route/v1/foot/")]
    public void NormalizeBaseUrl_appends_foot_route_path(string? configured, string expected)
    {
        var normalized = OsrmEndpoint.NormalizeBaseUrl(configured);
        Assert.Equal(expected, normalized);
        Assert.DoesNotContain("/walking", normalized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IsPublicDemo_detects_project_osrm_host()
    {
        Assert.True(OsrmEndpoint.IsPublicDemo("http://router.project-osrm.org/route/v1/foot/"));
        Assert.False(OsrmEndpoint.IsPublicDemo("http://osrm:5000/route/v1/foot/"));
        Assert.False(OsrmEndpoint.IsPublicDemo(OsrmEndpoint.DefaultSelfHostedBaseUrl));
    }

    [Fact]
    public void ValidateConfiguredBaseUrl_rejects_public_demo_outside_development()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            OsrmEndpoint.ValidateConfiguredBaseUrl(
                "http://router.project-osrm.org/route/v1/foot/",
                Environments.Production,
                allowPublicDemo: false));

        Assert.Contains("self-hosted OSRM", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateConfiguredBaseUrl_rejects_loopback_in_production()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            OsrmEndpoint.ValidateConfiguredBaseUrl(
                "http://127.0.0.1:5000/route/v1/foot/",
                Environments.Production,
                allowPublicDemo: false));

        Assert.Contains("non-loopback", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateConfiguredBaseUrl_allows_explicit_public_demo_override()
    {
        OsrmEndpoint.ValidateConfiguredBaseUrl(
            "http://router.project-osrm.org/route/v1/foot/",
            Environments.Production,
            allowPublicDemo: true);
    }

    [Fact]
    public void ValidateConfiguredBaseUrl_allows_compose_hostname_in_production()
    {
        OsrmEndpoint.ValidateConfiguredBaseUrl(
            OsrmEndpoint.ComposeServiceBaseUrl,
            Environments.Production,
            allowPublicDemo: false);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    [InlineData(null)]
    [InlineData("")]
    public void ValidateConfiguredBaseUrl_allows_loopback_outside_production(string? environmentName)
    {
        OsrmEndpoint.ValidateConfiguredBaseUrl(
            "http://127.0.0.1:9/route/v1/foot/",
            environmentName,
            allowPublicDemo: false);
    }

    [Fact]
    public void ValidateConfiguredBaseUrl_still_rejects_public_demo_when_environment_unspecified()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            OsrmEndpoint.ValidateConfiguredBaseUrl(
                "http://router.project-osrm.org/route/v1/foot/",
                environmentName: null,
                allowPublicDemo: false));

        Assert.Contains("self-hosted OSRM", exception.Message, StringComparison.Ordinal);
    }
}
