using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccessCity.API.Data;
using AccessCity.API.Models;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;

namespace AccessCity.API.Services;

public interface IRouteEdgeOverlayService
{
    Task<string> GetContentVersionAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RouteEdgeOverlay>> GetActiveAsync(CancellationToken cancellationToken = default);

    Task<int> ApplyAcceptedAsync(
        AccessibilityVerificationSubmission submission,
        InfrastructureAsset asset,
        AccessibilityVerificationRequest request,
        CancellationToken cancellationToken = default);

    void ApplyToGraph(RouteGraphData graphData, IReadOnlyList<RouteEdgeOverlay> overlays);
}

/// <summary>
/// Human-accepted vision/field candidates become route-edge overlays (the promotion record).
/// Unaccepted, pending, low-confidence, malformed, and second-review rows never change
/// <see cref="RouteSafetyCost"/>. Raw AI responses stay <c>forRouteDecision: false</c>.
/// Overlays are applied on the next graph load (including packed artifacts) using the same
/// 50 m snap policy as OSRM obstacle scoring.
/// </summary>
public sealed class RouteEdgeOverlayService : IRouteEdgeOverlayService
{
    public const double MissingCurbRampKerbHeightMetres = 0.08;

    private readonly AppDbContext _dbContext;
    private IReadOnlyList<RouteEdgeOverlay>? _activeCache;
    private string? _versionCache;

    public RouteEdgeOverlayService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<string> GetContentVersionAsync(CancellationToken cancellationToken = default)
    {
        if (_versionCache is not null)
        {
            return _versionCache;
        }

        var overlays = await GetActiveAsync(cancellationToken);
        if (overlays.Count == 0)
        {
            _versionCache = "none";
            return _versionCache;
        }

        var payload = string.Join('|', overlays.Select(overlay =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"{overlay.Id:N}:{overlay.RouteEdgeId}:{overlay.FromNodeId}:{overlay.ToNodeId}:{overlay.Kind}:{overlay.AppliedAtUtc.Ticks}")));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        _versionCache = Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        return _versionCache;
    }

    public async Task<IReadOnlyList<RouteEdgeOverlay>> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        if (_activeCache is not null)
        {
            return _activeCache;
        }

        _activeCache = await _dbContext.RouteEdgeOverlays
            .AsNoTracking()
            .OrderBy(overlay => overlay.AppliedAtUtc)
            .ThenBy(overlay => overlay.Id)
            .ToListAsync(cancellationToken);
        return _activeCache;
    }

    public async Task<int> ApplyAcceptedAsync(
        AccessibilityVerificationSubmission submission,
        InfrastructureAsset asset,
        AccessibilityVerificationRequest request,
        CancellationToken cancellationToken = default)
    {
        var patch = RouteEdgeOverlayMapper.FromVerification(request.Path);
        if (patch is null)
        {
            return 0;
        }

        var origin = ResolveOrigin(asset);
        var nearby = await FindNearbyEdgesAsync(origin, RouteSafetyCost.ObstacleSnapMetres, cancellationToken);
        if (nearby.Count == 0)
        {
            return 0;
        }

        var written = 0;
        foreach (var edge in nearby)
        {
            var overlay = new RouteEdgeOverlay
            {
                RouteEdgeId = edge.Id,
                FromNodeId = edge.FromNodeId,
                ToNodeId = edge.ToNodeId,
                SubmissionId = submission.Id,
                Latitude = origin.Y,
                Longitude = origin.X,
                Kind = patch.Kind,
                HasBarrier = patch.HasBarrier,
                HasStairs = patch.HasStairs,
                HasCurbRamp = patch.HasCurbRamp,
                KerbHeight = patch.KerbHeight,
                SurfaceType = patch.SurfaceType,
                Smoothness = patch.Smoothness,
                WidthMetres = patch.WidthMetres,
                HasTactilePaving = patch.HasTactilePaving,
                Access = patch.Access,
                AppliedAtUtc = DateTime.UtcNow,
                PromotionState = RouteEdgeOverlayPromotionStates.Accepted,
                Confidence = 1.0,
                RequiresSecondReview = false,
                Payload = JsonSerializer.SerializeToDocument(new
                {
                    source = submission.Source,
                    submissionId = submission.Id,
                    kind = patch.Kind,
                    confidence = submission.Confidence,
                    requiresSecondReview = false,
                    promotionState = RouteEdgeOverlayPromotionStates.Accepted
                })
            };

            RouteEdgeOverlayMapper.ApplyToRouteEdge(edge, overlay);
            _dbContext.RouteEdgeOverlays.Add(overlay);
            written++;
        }

        _activeCache = null;
        _versionCache = null;
        return written;
    }

    public void ApplyToGraph(RouteGraphData graphData, IReadOnlyList<RouteEdgeOverlay> overlays)
    {
        RouteEdgeOverlayMapper.ApplyToGraph(graphData, RouteEdgeOverlayGate.SelectForRouteCost(overlays));
    }

    private async Task<IReadOnlyList<RouteEdge>> FindNearbyEdgesAsync(
        Coordinate origin,
        double maxDistanceMetres,
        CancellationToken cancellationToken)
    {
        var isRelational = _dbContext.Database.ProviderName != "Microsoft.EntityFrameworkCore.InMemory";
        IQueryable<RouteEdge> query = _dbContext.RouteEdges;
        if (isRelational)
        {
            var envelope = CreateSearchEnvelope(origin.Y, origin.X, maxDistanceMetres);
            query = query.Where(edge => edge.Geometry.Intersects(envelope));
        }

        var candidates = await query.Take(400).ToListAsync(cancellationToken);
        return candidates
            .Where(edge => edge.Geometry is not null)
            .Select(edge => new
            {
                Edge = edge,
                Distance = RouteSafetyCost.DistancePointToLineMetres(origin, edge.Geometry)
            })
            .Where(candidate => candidate.Distance <= maxDistanceMetres)
            .OrderBy(candidate => candidate.Distance)
            .ThenBy(candidate => candidate.Edge.Id)
            .Take(6)
            .Select(candidate => candidate.Edge)
            .ToList();
    }

    private static Coordinate ResolveOrigin(InfrastructureAsset asset)
    {
        var centroid = asset.Geometry?.Centroid?.Coordinate;
        if (centroid is not null)
        {
            return centroid;
        }

        return new Coordinate(0, 0);
    }

    private static Polygon CreateSearchEnvelope(double latitude, double longitude, double radiusMetres)
    {
        var latDelta = radiusMetres / 111_320d;
        var cosLat = Math.Cos(latitude * Math.PI / 180);
        var lngDelta = Math.Abs(cosLat) < 0.01
            ? latDelta
            : radiusMetres / (111_320d * Math.Abs(cosLat));
        var factory = new GeometryFactory(new PrecisionModel(), 4326);
        return factory.CreatePolygon(
        [
            new Coordinate(longitude - lngDelta, latitude - latDelta),
            new Coordinate(longitude + lngDelta, latitude - latDelta),
            new Coordinate(longitude + lngDelta, latitude + latDelta),
            new Coordinate(longitude - lngDelta, latitude + latDelta),
            new Coordinate(longitude - lngDelta, latitude - latDelta)
        ]);
    }
}

public static class RouteEdgeOverlayMapper
{
    public sealed record OverlayPatch(
        string Kind,
        bool? HasBarrier,
        bool? HasStairs,
        bool? HasCurbRamp,
        double? KerbHeight,
        string? SurfaceType,
        string? Smoothness,
        double? WidthMetres,
        bool? HasTactilePaving,
        string? Access);

    public static OverlayPatch? FromVerification(AccessibilityPathAttributes? path)
    {
        if (path is null)
        {
            return null;
        }

        var wheelchairNo = string.Equals(path.WheelchairAccess, "no", StringComparison.OrdinalIgnoreCase);
        var accessBlocked = ContainsBlockedAccess(path.Access) || wheelchairNo;
        var hasRoutingSignal = path.HasBarrier == true
            || path.HasStairs == true
            || path.HasCurbRamp.HasValue
            || path.KerbHeightMetres.HasValue
            || !string.IsNullOrWhiteSpace(path.Surface)
            || !string.IsNullOrWhiteSpace(path.Smoothness)
            || path.WidthMetres.HasValue
            || path.HasTactilePaving.HasValue
            || accessBlocked;

        if (!hasRoutingSignal)
        {
            return null;
        }

        var kind = path.HasBarrier == true || path.HasStairs == true || accessBlocked
            ? RouteEdgeOverlayKinds.Obstacle
            : path.HasCurbRamp.HasValue || path.KerbHeightMetres.HasValue
                ? RouteEdgeOverlayKinds.CurbRamp
                : RouteEdgeOverlayKinds.Surface;

        double? kerbHeight = path.KerbHeightMetres;
        if (path.HasCurbRamp == false)
        {
            kerbHeight = Math.Max(kerbHeight ?? 0, RouteEdgeOverlayService.MissingCurbRampKerbHeightMetres);
        }

        if (path.HasCurbRamp == true)
        {
            kerbHeight = 0;
        }

        return new OverlayPatch(
            kind,
            path.HasBarrier == true || accessBlocked ? true : path.HasBarrier,
            path.HasStairs,
            path.HasCurbRamp,
            kerbHeight,
            NormalizeToken(path.Surface),
            NormalizeToken(path.Smoothness),
            path.WidthMetres,
            path.HasTactilePaving,
            accessBlocked ? "wheelchair=no" : NormalizeToken(path.Access));
    }

    public static void ApplyToRouteEdge(RouteEdge edge, RouteEdgeOverlay overlay)
    {
        ApplyFields(
            overlay,
            hasBarrier => edge.HasBarrier = hasBarrier,
            hasStairs => edge.HasStairs = hasStairs,
            kerbHeight => edge.KerbHeight = kerbHeight,
            surface => edge.SurfaceType = surface,
            smoothness => edge.Smoothness = smoothness,
            width => edge.WidthMetres = width,
            tactile => edge.HasTactilePaving = tactile,
            access => edge.Access = access);

        var cost = RouteEdgeCostModel.Compute(
            edge.DistanceMetres,
            edge.SurfaceType,
            edge.Smoothness,
            edge.HasStairs,
            edge.HasBarrier,
            edge.KerbHeight,
            edge.WidthMetres,
            edge.IsSteep,
            edge.Access);
        edge.AccessibilityCostVersion = cost.Version;
        edge.StandardAccessibilityPenaltySeconds = cost.StandardAccessibilityPenaltySeconds;
        edge.WheelchairAccessibilityPenaltySeconds = cost.WheelchairAccessibilityPenaltySeconds;
        edge.StrollerAccessibilityPenaltySeconds = cost.StrollerAccessibilityPenaltySeconds;
        edge.AccessibilityDataQuality = cost.AccessibilityDataQuality;
        edge.Tags = MergeOverlayTag(edge.Tags, overlay);
    }

    public static void ApplyToGraph(RouteGraphData graphData, IReadOnlyList<RouteEdgeOverlay> overlays)
    {
        var eligible = RouteEdgeOverlayGate.SelectForRouteCost(overlays);
        if (!graphData.HasCoverage || eligible.Count == 0)
        {
            return;
        }

        foreach (var overlay in eligible)
        {
            if (TryGetEdge(graphData, overlay.FromNodeId, overlay.ToNodeId, out var matched)
                || TryGetEdge(graphData, overlay.ToNodeId, overlay.FromNodeId, out matched))
            {
                ApplyToGraphEdge(matched.Edge, overlay);
                continue;
            }

            var snapPoint = new Coordinate(overlay.Longitude, overlay.Latitude);
            var node = RouteSafetyCost.FindNearestNode(graphData, snapPoint, RouteSafetyCost.ObstacleSnapMetres);
            if (node is null)
            {
                continue;
            }

            GraphEdge? nearestEdge = null;
            var nearestDistance = double.PositiveInfinity;
            foreach (var (targetId, edge) in node.Edges)
            {
                if (!graphData.Nodes.TryGetValue(targetId, out var toNode))
                {
                    continue;
                }

                var distance = RouteSafetyCost.DistancePointToSegmentMetres(
                    snapPoint, node.Location, toNode.Location);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearestEdge = edge;
                }
            }

            if (nearestEdge is not null && nearestDistance <= RouteSafetyCost.ObstacleSnapMetres)
            {
                ApplyToGraphEdge(nearestEdge, overlay);
            }
        }
    }

    public static void ApplyToGraphEdge(GraphEdge edge, RouteEdgeOverlay overlay)
    {
        ApplyFields(
            overlay,
            hasBarrier => edge.HasBarrier = hasBarrier,
            hasStairs => edge.HasStairs = hasStairs,
            kerbHeight => edge.KerbHeight = kerbHeight,
            surface => edge.SurfaceType = surface,
            smoothness => edge.Smoothness = smoothness,
            width => edge.WidthMetres = width,
            tactile => edge.HasTactilePaving = tactile,
            access => edge.Access = access);

        var cost = RouteEdgeCostModel.Compute(
            edge.DistanceMetres,
            edge.SurfaceType,
            edge.Smoothness,
            edge.HasStairs,
            edge.HasBarrier,
            edge.KerbHeight,
            edge.WidthMetres,
            edge.IsSteep,
            edge.Access);
        edge.AccessibilityCostVersion = cost.Version;
        edge.StandardAccessibilityPenaltySeconds = cost.StandardAccessibilityPenaltySeconds;
        edge.WheelchairAccessibilityPenaltySeconds = cost.WheelchairAccessibilityPenaltySeconds;
        edge.StrollerAccessibilityPenaltySeconds = cost.StrollerAccessibilityPenaltySeconds;
        edge.AccessibilityDataQuality = cost.AccessibilityDataQuality;
        RouteEdgeCostModel.PopulateTraversalWeights(edge);
    }

    private static void ApplyFields(
        RouteEdgeOverlay overlay,
        Action<bool> setBarrier,
        Action<bool> setStairs,
        Action<double> setKerb,
        Action<string> setSurface,
        Action<string?> setSmoothness,
        Action<double?> setWidth,
        Action<bool> setTactile,
        Action<string?> setAccess)
    {
        if (overlay.HasBarrier == true)
        {
            setBarrier(true);
        }

        if (overlay.HasStairs == true)
        {
            setStairs(true);
        }

        if (overlay.HasCurbRamp == true)
        {
            setKerb(0);
        }
        else if (overlay.KerbHeight.HasValue)
        {
            setKerb(overlay.KerbHeight.Value);
        }

        if (!string.IsNullOrWhiteSpace(overlay.SurfaceType))
        {
            setSurface(overlay.SurfaceType);
        }

        if (!string.IsNullOrWhiteSpace(overlay.Smoothness))
        {
            setSmoothness(overlay.Smoothness);
        }

        if (overlay.WidthMetres.HasValue)
        {
            setWidth(overlay.WidthMetres);
        }

        if (overlay.HasTactilePaving.HasValue)
        {
            setTactile(overlay.HasTactilePaving.Value);
        }

        if (!string.IsNullOrWhiteSpace(overlay.Access))
        {
            setAccess(overlay.Access);
        }
    }

    private static bool TryGetEdge(
        RouteGraphData graphData,
        long fromId,
        long toId,
        out (GraphNode From, GraphEdge Edge) matched)
    {
        if (graphData.Nodes.TryGetValue(fromId, out var from)
            && from.Edges.TryGetValue(toId, out var edge))
        {
            matched = (from, edge);
            return true;
        }

        matched = default;
        return false;
    }

    private static JsonDocument MergeOverlayTag(JsonDocument existing, RouteEdgeOverlay overlay)
    {
        Dictionary<string, JsonElement> tags;
        try
        {
            tags = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(existing.RootElement.GetRawText())
                   ?? new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            tags = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        }

        tags["vision_overlay"] = JsonSerializer.SerializeToElement(new
        {
            submissionId = overlay.SubmissionId,
            kind = overlay.Kind,
            appliedAtUtc = overlay.AppliedAtUtc
        });
        return JsonSerializer.SerializeToDocument(tags);
    }

    private static bool ContainsBlockedAccess(string? access)
    {
        if (string.IsNullOrWhiteSpace(access))
        {
            return false;
        }

        var normalized = access.ToLowerInvariant();
        return normalized.Contains("access=no", StringComparison.Ordinal)
               || normalized.Contains("wheelchair=no", StringComparison.Ordinal)
               || normalized.Contains("foot=no", StringComparison.Ordinal);
    }

    private static string? NormalizeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value, "verify_material", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant();
    }
}
