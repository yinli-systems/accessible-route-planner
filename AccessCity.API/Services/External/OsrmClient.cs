using System.Net.Http.Json;
using AccessCity.API.Models.External;
using AccessCity.API.Services;
using NetTopologySuite.Geometries;

namespace AccessCity.API.Services.External
{
    /// <summary>
    /// Client for a self-hosted OSRM instance using the foot profile.
    /// Provides road-following pedestrian geometry for non-wheelchair safe-path.
    /// </summary>
    public interface IOsrmClient
    {
        /// <summary>
        /// Get a walking route between two points, optionally via waypoints.
        /// </summary>
        Task<OsrmRouteResult?> GetRouteAsync(
            Coordinate start,
            Coordinate end,
            List<Coordinate>? waypoints = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Get up to 3 alternative routes between two points.
        /// </summary>
        Task<List<OsrmRouteResult>?> GetAlternativeRoutesAsync(
            Coordinate start,
            Coordinate end,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Parsed route result with NTS coordinates.
    /// </summary>
    public class OsrmRouteResult
    {
        public List<Coordinate> Coordinates { get; set; } = new();
        public double DistanceMetres { get; set; }
        public double DurationSeconds { get; set; }
        public List<OsrmStepResult> Steps { get; set; } = new();
    }

    public class OsrmStepResult
    {
        public List<Coordinate> Geometry { get; set; } = new();
        public double Distance { get; set; }
        public double Duration { get; set; }
        public string StreetName { get; set; } = string.Empty;
        public string ManeuverType { get; set; } = string.Empty;
        public string? ManeuverModifier { get; set; }
    }

    public class OsrmClient : IOsrmClient
    {
        private readonly HttpClient _httpClient;
        private readonly IExternalDependencyGuard _guard;
        private readonly string _baseUrl;

        public OsrmClient(
            HttpClient httpClient,
            IExternalDependencyGuard guard,
            IConfiguration configuration)
        {
            _httpClient = httpClient;
            _guard = guard;
            _baseUrl = OsrmEndpoint.NormalizeBaseUrl(configuration["ExternalApis:Osrm:BaseUrl"]);
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("AccessCity-UniversityProject/1.0");
        }

        public async Task<OsrmRouteResult?> GetRouteAsync(
            Coordinate start,
            Coordinate end,
            List<Coordinate>? waypoints = null,
            CancellationToken cancellationToken = default)
        {
            var coords = new List<Coordinate> { start };
            if (waypoints != null)
                coords.AddRange(waypoints);
            coords.Add(end);

            string coordString = string.Join(";",
                coords.Select(c => $"{c.X:F6},{c.Y:F6}"));

            string url = $"{_baseUrl}{coordString}?overview=full&geometries=geojson&steps=true";

            // Fail-closed: never rewrite BaseUrl to the public demo host.
            return await _guard.ExecuteAsync<OsrmRouteResult?>(
                "Osrm",
                async guardedToken =>
                {
                    var response = await _httpClient.GetFromJsonAsync<OsrmRouteResponse>(url, guardedToken);

                    if (response == null || response.Code != "Ok" || response.Routes.Count == 0)
                        return null;

                    return ParseRoute(response.Routes[0]);
                },
                () => null,
                cancellationToken);
        }

        public async Task<List<OsrmRouteResult>?> GetAlternativeRoutesAsync(
            Coordinate start,
            Coordinate end,
            CancellationToken cancellationToken = default)
        {
            string coordString = $"{start.X:F6},{start.Y:F6};{end.X:F6},{end.Y:F6}";
            string url = $"{_baseUrl}{coordString}?overview=full&geometries=geojson&steps=true&alternatives=3";

            // Fail-closed: never rewrite BaseUrl to the public demo host.
            return await _guard.ExecuteAsync<List<OsrmRouteResult>?>(
                "Osrm",
                async guardedToken =>
                {
                    var response = await _httpClient.GetFromJsonAsync<OsrmRouteResponse>(url, guardedToken);

                    if (response == null || response.Code != "Ok" || response.Routes.Count == 0)
                        return null;

                    return response.Routes.Select(ParseRoute).ToList();
                },
                () => null,
                cancellationToken);
        }

        private static OsrmRouteResult ParseRoute(OsrmRoute route)
        {
            var result = new OsrmRouteResult
            {
                DistanceMetres = route.Distance,
                DurationSeconds = route.Duration,
                Coordinates = route.Geometry.Coordinates
                    .Select(c => new Coordinate(c[0], c[1]))
                    .ToList()
            };

            foreach (var leg in route.Legs)
            {
                foreach (var step in leg.Steps)
                {
                    result.Steps.Add(new OsrmStepResult
                    {
                        Geometry = step.Geometry.Coordinates
                            .Select(c => new Coordinate(c[0], c[1]))
                            .ToList(),
                        Distance = step.Distance,
                        Duration = step.Duration,
                        StreetName = step.Name,
                        ManeuverType = step.Maneuver.Type,
                        ManeuverModifier = step.Maneuver.Modifier
                    });
                }
            }

            return result;
        }
    }
}
