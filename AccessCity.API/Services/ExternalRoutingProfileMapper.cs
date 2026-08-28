namespace AccessCity.API.Services;

/// <summary>
/// Maps AccessCity mobility profiles onto external router slugs.
/// OSRM pedestrian routing uses <c>foot</c>; the legacy <c>walking</c> slug must never be sent.
/// </summary>
public static class ExternalRoutingProfileMapper
{
    public const string OsrmPedestrianSlug = "foot";
    public const string ForbiddenOsrmWalkingSlug = "walking";

    public static readonly string[] AccessCityProfiles =
    [
        "standard",
        "manual-wheelchair",
        "power-wheelchair",
        "stroller"
    ];

    public static string ToOsrmProfileSlug(string? accessCityProfile)
    {
        if (string.Equals(accessCityProfile, ForbiddenOsrmWalkingSlug, StringComparison.OrdinalIgnoreCase))
        {
            return OsrmPedestrianSlug;
        }

        return OsrmPedestrianSlug;
    }

    public static bool IsForbiddenOsrmSlug(string? slug) =>
        string.Equals(slug, ForbiddenOsrmWalkingSlug, StringComparison.OrdinalIgnoreCase);

    public static string EnsurePedestrianOsrmBaseUrl(string? baseUrl)
    {
        var resolved = string.IsNullOrWhiteSpace(baseUrl)
            ? $"http://127.0.0.1:5000/route/v1/{OsrmPedestrianSlug}/"
            : baseUrl.Trim();
        var walkingSegment = $"/route/v1/{ForbiddenOsrmWalkingSlug}";
        var footSegment = $"/route/v1/{OsrmPedestrianSlug}";
        resolved = resolved.Replace(walkingSegment, footSegment, StringComparison.OrdinalIgnoreCase);
        if (!resolved.EndsWith('/'))
        {
            resolved += "/";
        }

        return resolved;
    }
}
