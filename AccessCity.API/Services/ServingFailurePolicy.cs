using AccessCity.API.Services.External;

namespace AccessCity.API.Services;

/// <summary>
/// Serving-failure taxonomy. Every listed kind is fail-closed for route decisions:
/// do not fall back to <c>router.project-osrm.org</c>, do not apply uncalibrated
/// vision, and do not invent a route when the dependency is down.
/// </summary>
public enum ServingFailureKind
{
    Timeout = 0,
    QueueSaturated = 1,
    CalibrationDrift = 2,
    OsrmDown = 3,
    CircuitOpen = 4
}

public static class ServingFailurePolicy
{
    public const string SchemaVersion = "accesscity-serving-failure.v1";

    public static bool IsFailClosed(ServingFailureKind kind) =>
        kind is ServingFailureKind.Timeout
            or ServingFailureKind.QueueSaturated
            or ServingFailureKind.CalibrationDrift
            or ServingFailureKind.OsrmDown
            or ServingFailureKind.CircuitOpen;

    public static ServingFailureKind FromExternalDependency(string dependencyName, string reason)
    {
        if (string.Equals(reason, "timeout", StringComparison.OrdinalIgnoreCase))
        {
            return ServingFailureKind.Timeout;
        }

        if (string.Equals(reason, "bulkhead_saturated", StringComparison.OrdinalIgnoreCase))
        {
            return ServingFailureKind.QueueSaturated;
        }

        if (string.Equals(reason, "circuit_open", StringComparison.OrdinalIgnoreCase))
        {
            return ServingFailureKind.CircuitOpen;
        }

        if (string.Equals(dependencyName, "Osrm", StringComparison.OrdinalIgnoreCase))
        {
            return ServingFailureKind.OsrmDown;
        }

        return ServingFailureKind.Timeout;
    }

    /// <summary>
    /// OSRM-down never rewrites the configured base URL to the public demo.
    /// Production returns null so the caller keeps graph-only / error behavior.
    /// </summary>
    public static string? ResolveOsrmFallbackBaseUrl(
        string? configuredBaseUrl,
        ServingFailureKind kind,
        string? environmentName)
    {
        _ = configuredBaseUrl;
        _ = environmentName;
        if (!IsFailClosed(kind))
        {
            return configuredBaseUrl;
        }

        return null;
    }

    public static bool WouldUsePublicDemo(string? fallbackBaseUrl) =>
        !string.IsNullOrWhiteSpace(fallbackBaseUrl) && OsrmEndpoint.IsPublicDemo(fallbackBaseUrl);
}
