using AccessCity.API.Security;
using AccessCity.API.Common;
using AccessCity.API.Models.DTOs;
using AccessCity.API.Models.External;
using AccessCity.API.Services.External;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AccessCity.API.Controllers;

/// <summary>Feature F-3: nearby safe havens (police, hospital, convenience, fuel) via Google Places when <c>GooglePlaces:ApiKey</c> is set.</summary>
[AllowAnonymous]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/safe-haven")]
[EnableRateLimiting(AccessCityRateLimitPolicies.HotRead)]
[RequestTimeout(AccessCityRequestTimeoutPolicies.ShortRead)]
public class SafeHavenController : ControllerBase
{
    private readonly ISafeHavenPlacesClient _places;
    private readonly IConfiguration _configuration;

    public SafeHavenController(ISafeHavenPlacesClient places, IConfiguration configuration)
    {
        _places = places;
        _configuration = configuration;
    }

    /// <summary>Search for nearby safe-haven places around a coordinate.</summary>
    [HttpGet("nearby")]
    [ProducesResponseType(typeof(SafeHavenNearbyResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SafeHavenNearbyResponse>> GetNearby(
        [FromQuery] double? lat,
        [FromQuery] double? lng,
        [FromQuery] double radius = 500,
        CancellationToken cancellationToken = default)
    {
        if (!lat.HasValue || !lng.HasValue
            || !double.IsFinite(lat.Value) || !double.IsFinite(lng.Value)
            || lat is < -90 or > 90 || lng is < -180 or > 180)
            return BadRequest(new ApiError("Invalid coordinates."));

        radius = Math.Clamp(radius, 50, 50_000);

        var configured = !string.IsNullOrWhiteSpace(_configuration["GooglePlaces:ApiKey"]);
        var raw = await _places.GetNearbySafeHavensAsync(lat.Value, lng.Value, radius, cancellationToken);

        var places = (raw ?? new List<Place>())
            .Select(p => new SafeHavenPlaceDto
            {
                Id = p.Id ?? string.Empty,
                Name = p.DisplayName?.Text ?? string.Empty,
                Types = p.Types ?? new List<string>(),
                Latitude = p.Location?.Latitude ?? 0,
                Longitude = p.Location?.Longitude ?? 0,
                OpenNow = p.RegularOpeningHours?.OpenNow
            })
            .Where(p => !string.IsNullOrEmpty(p.Id))
            .ToList();

        return Ok(new SafeHavenNearbyResponse
        {
            Places = places,
            GooglePlacesConfigured = configured,
            RadiusMetres = radius
        });
    }
}

public sealed class SafeHavenNearbyResponse
{
    public IReadOnlyList<SafeHavenPlaceDto> Places { get; init; } = Array.Empty<SafeHavenPlaceDto>();
    public bool GooglePlacesConfigured { get; init; }
    public double RadiusMetres { get; init; }
}
