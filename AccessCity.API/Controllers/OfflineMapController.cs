using AccessCity.API.Security;
using AccessCity.API.Common;
using AccessCity.API.Services;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AccessCity.API.Controllers
{
    /// <summary>
    /// Controller for managing offline map packs and tile pre-fetching.
    /// Handles the "bundling" logic for a specified geographic area.
    /// </summary>
    [Authorize]
    [ApiController]
    [ApiVersion("1.0")]
    [Route("api/v{version:apiVersion}/[controller]")]
    [EnableRateLimiting(AccessCityRateLimitPolicies.HotRead)]
    [RequestTimeout(AccessCityRequestTimeoutPolicies.ShortRead)]
    public class OfflineMapController : ControllerBase
    {
        private const double MaxOfflineMapSpanDegrees = 0.25;

        private readonly IOfflineMapBundleService _offlineMapBundles;

        public OfflineMapController(IOfflineMapBundleService offlineMapBundles)
        {
            _offlineMapBundles = offlineMapBundles;
        }

        /// <summary>
        /// Pre-fetches all hazard and infrastructure data for a specified bounding box.
        /// Primarily used to "warm up" the local cache on the device.
        /// </summary>
        [HttpGet("bundle")]
        public async Task<IActionResult> GetMapBundle(
            [FromQuery] double? minLat,
            [FromQuery] double? minLng,
            [FromQuery] double? maxLat,
            [FromQuery] double? maxLng,
            CancellationToken cancellationToken)
        {
            if (!minLat.HasValue || !minLng.HasValue || !maxLat.HasValue || !maxLng.HasValue
                || !double.IsFinite(minLat.Value) || !double.IsFinite(minLng.Value)
                || !double.IsFinite(maxLat.Value) || !double.IsFinite(maxLng.Value))
                return BadRequest(new ApiError("minLat, minLng, maxLat and maxLng are required finite numbers."));

            if (minLat < -90 || minLat > 90 || maxLat < -90 || maxLat > 90)
                return BadRequest(new ApiError("Latitude values must be between -90 and 90."));
            if (minLng < -180 || minLng > 180 || maxLng < -180 || maxLng > 180)
                return BadRequest(new ApiError("Longitude values must be between -180 and 180."));
            if (minLat > maxLat || minLng > maxLng)
                return BadRequest(new ApiError("minLat must be <= maxLat and minLng must be <= maxLng."));

            if (maxLat.Value - minLat.Value > MaxOfflineMapSpanDegrees
                || maxLng.Value - minLng.Value > MaxOfflineMapSpanDegrees)
            {
                return BadRequest(new ApiError(
                    $"Offline map spans are limited to {MaxOfflineMapSpanDegrees:0.##} degrees per axis. Split larger areas into packs."));
            }

            var bundle = await _offlineMapBundles.GetBundleAsync(
                minLat.Value,
                minLng.Value,
                maxLat.Value,
                maxLng.Value,
                cancellationToken);
            return Ok(bundle);
        }
    }
}
