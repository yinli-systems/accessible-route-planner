using System.Diagnostics;
using System.Globalization;
using AccessCity.API.Configuration;
using AccessCity.API.Models;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;

namespace AccessCity.API.Services;

public interface IOsmRouteGraphExtractProfileService
{
    Task<RouteGraphProfileResponse> ProfileAsync(
        string filePathConfig,
        RouteGraphProfileRequest request,
        CancellationToken cancellationToken = default);
}

public sealed class OsmRouteGraphExtractProfileService : IOsmRouteGraphExtractProfileService
{
    private readonly RoutingOptions _options;
    private readonly IRouteGraphArtifactStore _artifactStore;
    private readonly ILogger<OsmRouteGraphExtractProfileService> _logger;

    public OsmRouteGraphExtractProfileService(
        IOptions<RoutingOptions> options,
        IRouteGraphArtifactStore artifactStore,
        ILogger<OsmRouteGraphExtractProfileService> logger)
    {
        _options = options.Value;
        _artifactStore = artifactStore;
        _logger = logger;
    }

    public async Task<RouteGraphProfileResponse> ProfileAsync(
        string filePathConfig,
        RouteGraphProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        var filePath = ResolveSingleExistingFile(filePathConfig);
        var build = await BuildGraphFromExtractAsync(filePath, cancellationToken);
        var routes = ResolveRoutes(request);
        var hotReads = Math.Clamp(request.HotReadsPerRoute, 0, 5);
        var results = new List<RouteGraphProfileRouteResult>(routes.Count);
        var shardReferences = new List<string>();
        var persistedShardArtifacts = await PersistOfflineShardArtifactsAsync(filePath, build.ShardIndex, cancellationToken);

        foreach (var route in routes)
        {
            var start = new Coordinate(route.StartLng, route.StartLat);
            var end = new Coordinate(route.EndLng, route.EndLat);
            var regions = ComputeProfileShardRegions(start, end);

            var cold = Stopwatch.StartNew();
            var graphData = SliceGraph(build.ShardIndex, regions, filePath, _options.MaxRouteGraphEdges);
            var preprocessing = Stopwatch.StartNew();
            RouteGraphPreprocessor.TryAttachPreprocessing(graphData, _options);
            preprocessing.Stop();
            cold.Stop();

            var pack = Stopwatch.StartNew();
            var artifact = RouteGraphArtifactCodec.Pack(graphData);
            var redisPayload = RouteGraphArtifactCodec.SerializeRedisPayload(artifact);
            pack.Stop();
            var routeBundleCacheable = WouldCacheDistributedPayload(redisPayload.LongLength);
            var artifactPayload = RouteGraphArtifactCodec.SerializeJsonBytes(artifact);
            var artifactStoreWriteMilliseconds = 0.0;
            var artifactStoreReadMilliseconds = 0.0;
            RouteGraphArtifactStoreWriteResult? artifactStoreWrite = null;
            if (_artifactStore.IsEnabled && graphData.ShardKey is not null && routeBundleCacheable)
            {
                var artifactStoreWriteStopwatch = Stopwatch.StartNew();
                artifactStoreWrite = await _artifactStore.WriteAsync(
                    graphData.ShardKey,
                    artifact,
                    redisPayload,
                    "osm-extract-profile-bundle",
                    cancellationToken);
                artifactStoreWriteStopwatch.Stop();
                artifactStoreWriteMilliseconds = artifactStoreWriteStopwatch.Elapsed.TotalMilliseconds;

                if (artifactStoreWrite is not null)
                {
                    var artifactStoreReadStopwatch = Stopwatch.StartNew();
                    var fileArtifact = await _artifactStore.TryReadAsync(graphData.ShardKey, cancellationToken);
                    if (fileArtifact is null)
                    {
                        throw new InvalidOperationException("Packed route graph artifact could not be restored from the file artifact store.");
                    }

                    RouteGraphArtifactCodec.Unpack(fileArtifact.Artifact);
                    artifactStoreReadStopwatch.Stop();
                    artifactStoreReadMilliseconds = artifactStoreReadStopwatch.Elapsed.TotalMilliseconds;
                }
            }

            var unpack = Stopwatch.StartNew();
            if (!RouteGraphArtifactCodec.TryDeserializeRedisPayload(redisPayload, out var restoredArtifact)
                || restoredArtifact is null)
            {
                throw new InvalidOperationException("Packed route graph artifact could not be restored from the Redis payload.");
            }

            RouteGraphArtifactCodec.Unpack(restoredArtifact);
            unpack.Stop();

            var hotLoadMilliseconds = 0.0;
            for (var i = 0; i < hotReads; i++)
            {
                var hot = Stopwatch.StartNew();
                if (!RouteGraphArtifactCodec.TryDeserializeRedisPayload(redisPayload, out var hotArtifact)
                    || hotArtifact is null)
                {
                    throw new InvalidOperationException("Packed route graph artifact could not be restored from the Redis payload.");
                }

                RouteGraphArtifactCodec.Unpack(hotArtifact);
                hot.Stop();
                hotLoadMilliseconds = Math.Max(hotLoadMilliseconds, hot.Elapsed.TotalMilliseconds);
            }

            var routeSourceShards = graphData.SourceShardKeys.Count > 0
                ? graphData.SourceShardKeys
                : graphData.ShardKey is null
                    ? Array.Empty<string>()
                    : new[] { graphData.ShardKey };
            shardReferences.AddRange(routeSourceShards);

            results.Add(new RouteGraphProfileRouteResult
            {
                Name = route.Name,
                ShardKey = graphData.ShardKey,
                SourceShardCount = routeSourceShards.Count,
                NodeCount = graphData.Nodes.Count,
                EdgeCount = graphData.LoadedEdgeCount,
                IsTruncated = graphData.IsTruncated,
                WouldCacheDistributedPayload = routeBundleCacheable,
                HasAltPreprocessing = graphData.Preprocessing?.HasLandmarks == true,
                LandmarkCount = graphData.Preprocessing?.LandmarkNodeIds.Length ?? 0,
                AltPreprocessedNodeCount = graphData.Preprocessing?.NodeDistances.Count ?? 0,
                ArtifactBytes = artifactPayload.LongLength,
                RedisPayloadBytes = redisPayload.LongLength,
                PersistedArtifact = artifactStoreWrite is not null,
                PersistedArtifactPath = artifactStoreWrite?.ArtifactPath,
                ColdLoadMilliseconds = cold.Elapsed.TotalMilliseconds,
                HotLoadMilliseconds = hotLoadMilliseconds,
                PreprocessingMilliseconds = preprocessing.Elapsed.TotalMilliseconds,
                ArtifactPackMilliseconds = pack.Elapsed.TotalMilliseconds,
                ArtifactStoreWriteMilliseconds = artifactStoreWriteMilliseconds,
                ArtifactStoreReadMilliseconds = artifactStoreReadMilliseconds,
                ArtifactUnpackMilliseconds = unpack.Elapsed.TotalMilliseconds
            });
        }

        var uniqueShardReferences = shardReferences.Distinct(StringComparer.Ordinal).Count();
        var response = new RouteGraphProfileResponse
        {
            ProfiledAtUtc = DateTime.UtcNow,
            SourceType = "osm-extract-offline",
            SourceName = filePath,
            SourceBuildMilliseconds = build.BuildMilliseconds,
            SourceRecordsSeen = build.RecordsSeen,
            SourceNodeCount = build.GraphData.Nodes.Count,
            SourceEdgeCount = build.GraphData.LoadedEdgeCount,
            SourceIsTruncated = build.GraphData.IsTruncated,
            SourceShardCount = build.ShardIndex.Shards.Count,
            ArtifactSchemaVersion = RouteGraphArtifactCodec.SchemaVersion,
            EdgeCostVersion = RouteEdgeCostModel.Version,
            EdgeWeightVersion = RouteEdgeCostModel.EdgeWeightVersion,
            PreprocessingAlgorithm = $"ALT-v{RouteGraphPreprocessor.AltAlgorithmVersion}",
            RouteCount = results.Count,
            TotalShardReferences = shardReferences.Count,
            UniqueShardReferences = uniqueShardReferences,
            ShardReuseRatio = shardReferences.Count == 0
                ? 0
                : Math.Round(1.0 - (uniqueShardReferences / (double)shardReferences.Count), 4),
            TotalArtifactBytes = results.Sum(result => result.ArtifactBytes),
            MaxArtifactBytes = results.Count == 0 ? 0 : results.Max(result => result.ArtifactBytes),
            TotalRedisPayloadBytes = results.Sum(result => result.RedisPayloadBytes),
            PersistedShardArtifactCount = persistedShardArtifacts.Count,
            PersistedShardArtifactBytes = persistedShardArtifacts.Bytes,
            PersistedShardArtifactBuildMilliseconds = persistedShardArtifacts.ElapsedMilliseconds,
            MaxColdLoadMilliseconds = results.Count == 0 ? 0 : results.Max(result => result.ColdLoadMilliseconds),
            MaxHotLoadMilliseconds = results.Count == 0 ? 0 : results.Max(result => result.HotLoadMilliseconds),
            MaxArtifactStoreReadMilliseconds = results.Count == 0 ? 0 : results.Max(result => result.ArtifactStoreReadMilliseconds),
            MaxArtifactUnpackMilliseconds = results.Count == 0 ? 0 : results.Max(result => result.ArtifactUnpackMilliseconds),
            Routes = results
        };

        return RouteGraphProfileQualityEvaluator.Finalize(response, _options);
    }

    private bool WouldCacheDistributedPayload(long payloadBytes) =>
        _options.RouteGraphMaxDistributedSnapshotBytes <= 0
        || payloadBytes <= _options.RouteGraphMaxDistributedSnapshotBytes;

    private async Task<OfflineShardArtifactBuildResult> PersistOfflineShardArtifactsAsync(
        string filePath,
        OfflineShardIndex shardIndex,
        CancellationToken cancellationToken)
    {
        if (!_artifactStore.IsEnabled || !_options.RouteGraphOfflineShardArtifactBuildEnabled)
        {
            return new OfflineShardArtifactBuildResult(0, 0, 0);
        }

        var limit = _options.RouteGraphOfflineShardArtifactBuildLimit <= 0
            ? int.MaxValue
            : _options.RouteGraphOfflineShardArtifactBuildLimit;
        var stopwatch = Stopwatch.StartNew();
        var count = 0;
        var bytes = 0L;
        var manifestShards = new List<RouteGraphArtifactManifestShard>();

        foreach (var shardKey in shardIndex.Shards.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (count >= limit)
            {
                break;
            }

            var graphData = BuildShardGraphData(shardKey, shardIndex.Shards[shardKey]);
            if (!graphData.HasCoverage)
            {
                continue;
            }

            RouteGraphPreprocessor.TryAttachPreprocessing(graphData, _options);
            var artifact = RouteGraphArtifactCodec.Pack(graphData);
            var redisPayload = RouteGraphArtifactCodec.SerializeRedisPayload(artifact);
            var write = await _artifactStore.WriteAsync(
                shardKey,
                artifact,
                redisPayload,
                "osm-extract-source-shard",
                cancellationToken);
            if (write is null)
            {
                continue;
            }

            count++;
            bytes += write.PayloadBytes;
            if (shardIndex.ShardRegions.TryGetValue(shardKey, out var region))
            {
                manifestShards.Add(new RouteGraphArtifactManifestShard(
                    shardKey,
                    region.MinLon,
                    region.MinLat,
                    region.MaxLon,
                    region.MaxLat,
                    graphData.Nodes.Count,
                    graphData.LoadedEdgeCount,
                    write.PayloadBytes,
                    write.CreatedAtUtc,
                    "osm-extract-source-shard",
                    Path.GetFileName(write.ArtifactPath),
                    write.PayloadSha256));
            }
        }

        if (manifestShards.Count > 0)
        {
            await _artifactStore.WriteManifestAsync(
                new RouteGraphArtifactManifest(
                    RouteGraphArtifactCodec.SchemaVersion,
                    RouteEdgeCostModel.Version,
                    RouteEdgeCostModel.EdgeWeightVersion,
                    RouteGraphPreprocessor.AltAlgorithmVersion,
                    Math.Clamp(_options.RouteGraphShardSizeDegrees, 0.002, 0.05),
                    Path.GetFileName(filePath),
                    DateTime.UtcNow,
                    manifestShards
                        .OrderBy(shard => shard.CacheKey, StringComparer.Ordinal)
                        .ToArray()),
                cancellationToken);
        }

        stopwatch.Stop();
        _logger.LogInformation(
            "Persisted {ArtifactCount} offline route graph shard artifacts ({ArtifactBytes} bytes) in {ElapsedMilliseconds}ms",
            count,
            bytes,
            stopwatch.Elapsed.TotalMilliseconds);
        return new OfflineShardArtifactBuildResult(count, bytes, stopwatch.Elapsed.TotalMilliseconds);
    }

    private async Task<OsmRouteGraphBuildResult> BuildGraphFromExtractAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            var edgeLimit = Math.Max(100, _options.MaxRouteGraphEdges);
            _logger.LogInformation("Profiling OSM route graph extract: {FilePath}", filePath);
            var loaded = OsmWalkableGraphLoader.Load(filePath, edgeLimit, cancellationToken);
            var graphData = new RouteGraphData
            {
                Nodes = loaded.Nodes,
                LoadedEdgeCount = loaded.LoadedEdgeCount,
                IsTruncated = loaded.IsTruncated,
                ShardKey = BuildOfflineSourceKey(filePath),
                SourceShardKeys = new[] { BuildOfflineSourceKey(filePath) },
                SpatialBucketSizeDegrees = 0.001
            };
            RouteGraphSpatialIndex.BuildSpatialBuckets(graphData);
            var shardIndex = BuildShardIndex(graphData, filePath);

            _logger.LogInformation(
                "Built offline OSM route graph from {FilePath}: {NodeCount} nodes, {EdgeCount} edges, {ShardCount} shards, truncated={IsTruncated}, durationMs={DurationMs}",
                filePath,
                graphData.Nodes.Count,
                graphData.LoadedEdgeCount,
                shardIndex.Shards.Count,
                graphData.IsTruncated,
                loaded.BuildMilliseconds);

            return new OsmRouteGraphBuildResult(graphData, shardIndex, loaded.RecordsSeen, loaded.BuildMilliseconds);
        }, cancellationToken);
    }

    private List<RouteGraphProfileRouteRequest> ResolveRoutes(RouteGraphProfileRequest request)
    {
        var routes = request.Routes.Count > 0
            ? request.Routes
            : _options.RouteGraphWarmupRoutes.Select(route => new RouteGraphProfileRouteRequest
            {
                Name = route.Name,
                StartLat = route.StartLat,
                StartLng = route.StartLng,
                EndLat = route.EndLat,
                EndLng = route.EndLng
            }).ToList();

        if (routes.Count == 0)
        {
            throw new InvalidOperationException("At least one profile route or Routing:RouteGraphWarmupRoutes entry is required.");
        }

        return routes;
    }

    private RouteGraphData SliceGraph(
        OfflineShardIndex shardIndex,
        IReadOnlyList<GraphShardRegion> regions,
        string filePath,
        int edgeLimit)
    {
        var nodes = new Dictionary<long, GraphNode>();
        var loadedEdges = 0;
        var maxEdges = Math.Max(100, edgeLimit);
        var isTruncated = false;
        var sourceShardKeys = regions
            .SelectMany(region => ResolveShardKeysForRegion(shardIndex, region))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();

        foreach (var shardKey in sourceShardKeys)
        {
            foreach (var edgeRef in shardIndex.Shards[shardKey])
            {
                var sliceFrom = GetOrAddNode(nodes, edgeRef.FromNode);
                GetOrAddNode(nodes, edgeRef.ToNode);
                sliceFrom.Edges[edgeRef.Edge.TargetNodeId] = CloneEdge(edgeRef.Edge);
                loadedEdges++;

                if (loadedEdges >= maxEdges)
                {
                    isTruncated = true;
                    break;
                }
            }

            if (isTruncated && loadedEdges >= maxEdges)
            {
                break;
            }
        }

        var graphData = new RouteGraphData
        {
            Nodes = nodes,
            LoadedEdgeCount = nodes.Values.Sum(node => node.Edges.Count),
            IsTruncated = isTruncated,
            ShardKey = BuildOfflineBundleKey(filePath, regions, edgeLimit),
            SourceShardKeys = sourceShardKeys,
            SpatialBucketSizeDegrees = 0.001
        };
        RouteGraphSpatialIndex.BuildSpatialBuckets(graphData);
        return graphData;
    }

    private static RouteGraphData BuildShardGraphData(
        string shardKey,
        IReadOnlyList<OfflineEdgeRef> edgeRefs)
    {
        var nodes = new Dictionary<long, GraphNode>();
        foreach (var edgeRef in edgeRefs)
        {
            var sliceFrom = GetOrAddNode(nodes, edgeRef.FromNode);
            GetOrAddNode(nodes, edgeRef.ToNode);
            sliceFrom.Edges[edgeRef.Edge.TargetNodeId] = CloneEdge(edgeRef.Edge);
        }

        var graphData = new RouteGraphData
        {
            Nodes = nodes,
            LoadedEdgeCount = nodes.Values.Sum(node => node.Edges.Count),
            IsTruncated = false,
            ShardKey = shardKey,
            SourceShardKeys = new[] { shardKey },
            SpatialBucketSizeDegrees = 0.001
        };
        RouteGraphSpatialIndex.BuildSpatialBuckets(graphData);
        return graphData;
    }

    private OfflineShardIndex BuildShardIndex(RouteGraphData graphData, string filePath)
    {
        var shards = new Dictionary<string, List<OfflineEdgeRef>>(StringComparer.Ordinal);
        var shardRegions = new Dictionary<string, GraphShardRegion>(StringComparer.Ordinal);
        foreach (var fromNode in graphData.Nodes.Values)
        {
            foreach (var edge in fromNode.Edges.Values)
            {
                if (!graphData.Nodes.TryGetValue(edge.TargetNodeId, out var toNode))
                {
                    continue;
                }

                var midpoint = new Coordinate(
                    (fromNode.Location.X + toNode.Location.X) / 2.0,
                    (fromNode.Location.Y + toNode.Location.Y) / 2.0);
                var region = ComputeShardRegionForCoordinate(midpoint);
                var shardKey = BuildOfflineShardKey(filePath, region);
                shardRegions.TryAdd(shardKey, region);
                if (!shards.TryGetValue(shardKey, out var edges))
                {
                    edges = new List<OfflineEdgeRef>();
                    shards[shardKey] = edges;
                }

                edges.Add(new OfflineEdgeRef(fromNode, toNode, edge));
            }
        }

        return new OfflineShardIndex(shards, shardRegions);
    }

    private static IEnumerable<string> ResolveShardKeysForRegion(
        OfflineShardIndex shardIndex,
        GraphShardRegion region)
    {
        foreach (var (shardKey, shardRegion) in shardIndex.ShardRegions)
        {
            if (Overlaps(region, shardRegion))
            {
                yield return shardKey;
            }
        }
    }

    private static bool Overlaps(GraphShardRegion a, GraphShardRegion b) =>
        a.MinLon < b.MaxLon
        && a.MaxLon > b.MinLon
        && a.MinLat < b.MaxLat
        && a.MaxLat > b.MinLat;

    private GraphShardRegion ComputeShardRegionForCoordinate(Coordinate coordinate)
    {
        var shardSize = RouteGraphShardPlanner.ClampShardSize(_options.RouteGraphShardSizeDegrees);
        var x = Math.Floor(coordinate.X / shardSize);
        var y = Math.Floor(coordinate.Y / shardSize);
        return new GraphShardRegion(
            x * shardSize,
            y * shardSize,
            (x + 1) * shardSize,
            (y + 1) * shardSize);
    }

    private IReadOnlyList<GraphShardRegion> ComputeProfileShardRegions(Coordinate start, Coordinate end)
    {
        var region = ComputeShardRegion(start, end);
        return RouteGraphShardPlanner.ComputeLoadRegions(region, start, end, _options);
    }

    private GraphShardRegion ComputeShardRegion(Coordinate start, Coordinate end) =>
        RouteGraphShardPlanner.ComputePaddedRegion(start, end, _options);

    private static GraphNode GetOrAddNode(Dictionary<long, GraphNode> nodes, GraphNode source)
    {
        if (nodes.TryGetValue(source.Id, out var existing))
        {
            return existing;
        }

        var node = new GraphNode
        {
            Id = source.Id,
            Location = source.Location
        };
        nodes[source.Id] = node;
        return node;
    }

    private static GraphEdge CloneEdge(GraphEdge edge) => new()
    {
        TargetNodeId = edge.TargetNodeId,
        DistanceMetres = edge.DistanceMetres,
        BaseSafetyCost = edge.BaseSafetyCost,
        SurfaceType = edge.SurfaceType,
        HasStairs = edge.HasStairs,
        HasCrossing = edge.HasCrossing,
        IsUnderConstruction = edge.IsUnderConstruction,
        LightingQuality = edge.LightingQuality,
        IsSteep = edge.IsSteep,
        KerbHeight = edge.KerbHeight,
        Smoothness = edge.Smoothness,
        WidthMetres = edge.WidthMetres,
        HasTactilePaving = edge.HasTactilePaving,
        HasBarrier = edge.HasBarrier,
        Access = edge.Access,
        AccessibilityCostVersion = edge.AccessibilityCostVersion,
        StandardAccessibilityPenaltySeconds = edge.StandardAccessibilityPenaltySeconds,
        WheelchairAccessibilityPenaltySeconds = edge.WheelchairAccessibilityPenaltySeconds,
        StrollerAccessibilityPenaltySeconds = edge.StrollerAccessibilityPenaltySeconds,
        AccessibilityDataQuality = edge.AccessibilityDataQuality,
        EdgeWeightVersion = edge.EdgeWeightVersion,
        StandardTraversalSeconds = edge.StandardTraversalSeconds,
        WheelchairTraversalSeconds = edge.WheelchairTraversalSeconds,
        StrollerTraversalSeconds = edge.StrollerTraversalSeconds,
        Geometry = edge.Geometry?.ToArray()
    };

    private static string ResolveSingleExistingFile(string filePathConfig)
    {
        var configured = filePathConfig.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var candidate in configured)
        {
            var fullPath = Path.GetFullPath(candidate);
            if (File.Exists(fullPath))
            {
                return fullPath;
            }
        }

        throw new FileNotFoundException($"No OSM import files were found. Configured paths: {filePathConfig}");
    }

    private static string BuildOfflineSourceKey(string filePath) =>
        $"osm-extract:{Path.GetFileName(filePath)}:{RouteGraphArtifactCodec.SchemaVersion}:ew{RouteEdgeCostModel.EdgeWeightVersion}:alt{RouteGraphPreprocessor.AltAlgorithmVersion}";

    private static string BuildOfflineShardKey(string filePath, GraphShardRegion region) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{BuildOfflineSourceKey(filePath)}:cell:{region.MinLon:F4}:{region.MinLat:F4}:{region.MaxLon:F4}:{region.MaxLat:F4}");

    private static string BuildOfflineBundleKey(
        string filePath,
        IReadOnlyList<GraphShardRegion> regions,
        int edgeLimit)
    {
        var minLon = regions.Min(region => region.MinLon);
        var minLat = regions.Min(region => region.MinLat);
        var maxLon = regions.Max(region => region.MaxLon);
        var maxLat = regions.Max(region => region.MaxLat);
        return string.Create(CultureInfo.InvariantCulture,
            $"{BuildOfflineSourceKey(filePath)}:bundle{regions.Count}:{RouteGraphShardPlanner.BuildRegionSetFingerprint(regions)}:{edgeLimit}:{minLon:F4}:{minLat:F4}:{maxLon:F4}:{maxLat:F4}");
    }

    private readonly record struct OfflineEdgeRef(GraphNode FromNode, GraphNode ToNode, GraphEdge Edge);
    private sealed record OfflineShardIndex(
        IReadOnlyDictionary<string, List<OfflineEdgeRef>> Shards,
        IReadOnlyDictionary<string, GraphShardRegion> ShardRegions);
    private readonly record struct OfflineShardArtifactBuildResult(
        int Count,
        long Bytes,
        double ElapsedMilliseconds);
    private sealed record OsmRouteGraphBuildResult(
        RouteGraphData GraphData,
        OfflineShardIndex ShardIndex,
        long RecordsSeen,
        double BuildMilliseconds);
}
