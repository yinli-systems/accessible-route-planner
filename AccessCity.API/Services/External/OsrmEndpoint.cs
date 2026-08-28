using AccessCity.API.Services;
using Microsoft.Extensions.Hosting;

namespace AccessCity.API.Services.External;

/// <summary>
/// Normalizes OSRM route-service URLs and rejects the public demo host outside Development.
/// </summary>
public static class OsrmEndpoint
{
    public const string DefaultSelfHostedBaseUrl = "http://127.0.0.1:5000/route/v1/foot/";
    public const string ComposeServiceBaseUrl = "http://osrm:5000/route/v1/foot/";
    public const string PublicDemoHost = "router.project-osrm.org";

    public static string NormalizeBaseUrl(string? configured)
    {
        var value = string.IsNullOrWhiteSpace(configured)
            ? DefaultSelfHostedBaseUrl
            : configured.Trim();
        value = ExternalRoutingProfileMapper.EnsurePedestrianOsrmBaseUrl(value);
        value = value.TrimEnd('/');
        if (value.IndexOf("/route/v1/", StringComparison.OrdinalIgnoreCase) < 0)
        {
            value += $"/route/v1/{ExternalRoutingProfileMapper.OsrmPedestrianSlug}";
        }

        return value + "/";
    }

    public static bool IsPublicDemo(string? baseUrl)
    {
        var normalized = NormalizeBaseUrl(baseUrl);
        if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
        {
            return uri.Host.Equals(PublicDemoHost, StringComparison.OrdinalIgnoreCase);
        }

        return normalized.Contains(PublicDemoHost, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsLoopback(string? baseUrl)
    {
        var normalized = NormalizeBaseUrl(baseUrl);
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && uri.IsLoopback;
    }

    public static void ValidateConfiguredBaseUrl(
        string? baseUrl,
        string? environmentName,
        bool allowPublicDemo)
    {
        if (allowPublicDemo || IsRelaxedEnvironment(environmentName))
        {
            return;
        }

        if (IsPublicDemo(baseUrl))
        {
            throw new InvalidOperationException(
                "ExternalApis:Osrm:BaseUrl must point at a self-hosted OSRM instance outside Development. "
                + "The public router.project-osrm.org demo is not a production router. "
                + "Set ExternalApis__Osrm__BaseUrl (for example http://osrm:5000/route/v1/foot/) "
                + "or set ExternalApis__Osrm__AllowPublicDemo=true to override.");
        }

        // Only Production/Staging reject loopback. Unspecified hosts (xUnit,
        // WebApplicationFactory without ASPNETCORE_ENVIRONMENT=Production) must
        // still be able to use 127.0.0.1 OSRM stubs.
        if (IsStrictHostEnvironment(environmentName) && IsLoopback(baseUrl))
        {
            throw new InvalidOperationException(
                "Production OSRM requires an explicit non-loopback ExternalApis:Osrm:BaseUrl "
                + "(for example http://osrm:5000/route/v1/foot/ or http://accesscity-osrm:5000/route/v1/foot/).");
        }
    }

    private static bool IsRelaxedEnvironment(string? environmentName) =>
        string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase)
        || string.Equals(environmentName, "Testing", StringComparison.OrdinalIgnoreCase);

    private static bool IsStrictHostEnvironment(string? environmentName) =>
        string.Equals(environmentName, Environments.Production, StringComparison.OrdinalIgnoreCase)
        || string.Equals(environmentName, Environments.Staging, StringComparison.OrdinalIgnoreCase);
}
