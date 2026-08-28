using System.Text.Json;
using AccessCity.API.Configuration;
using AccessCity.API.Data;
using AccessCity.API.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using Npgsql;
using NpgsqlTypes;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;

namespace AccessCity.API.Services;

public interface IOsmImportService
{
    Task<OsmImportResult> ImportConfiguredAsync(CancellationToken cancellationToken = default);
    Task<OsmImportResult> ImportAsync(string filePathConfig, CancellationToken cancellationToken = default);
}

public sealed class OsmImportService : IOsmImportService
{
    private readonly AppDbContext _dbContext;
    private readonly IOptions<OsmImportOptions> _options;
    private readonly IRouteGraphStatusService _routeGraphStatus;
    private readonly ILogger<OsmImportService> _logger;
    private readonly GeometryFactory _geometryFactory = new(new PrecisionModel(), 4326);

    public OsmImportService(
        AppDbContext dbContext,
        IOptions<OsmImportOptions> options,
        IRouteGraphStatusService routeGraphStatus,
        ILogger<OsmImportService> logger)
    {
        _dbContext = dbContext;
        _options = options;
        _routeGraphStatus = routeGraphStatus;
        _logger = logger;
    }

    public async Task<OsmImportResult> ImportConfiguredAsync(CancellationToken cancellationToken = default)
    {
        var filePathConfig = _options.Value.FilePath;
        if (string.IsNullOrWhiteSpace(filePathConfig))
        {
            throw new InvalidOperationException("OsmImport:FilePath is not configured.");
        }

        return await ImportAsync(filePathConfig, cancellationToken);
    }

    public async Task<OsmImportResult> ImportAsync(string filePathConfig, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePathConfig))
        {
            throw new InvalidOperationException("OsmImport:FilePath is not configured.");
        }

        var configuredFilePaths = filePathConfig.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var filePaths = ResolveExistingFiles(configuredFilePaths);
        if (filePaths.Count == 0)
        {
            throw new FileNotFoundException(
                $"No OSM import files were found. Configured paths: {string.Join(';', configuredFilePaths)}");
        }

        var combinedCounters = new ImportCounters();
        var startedAt = DateTime.UtcNow;

        var executionStrategy = _dbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            if (_options.Value.ReplaceExisting)
            {
                await _dbContext.RouteEdges.ExecuteDeleteAsync(cancellationToken);
                await _dbContext.RouteNodes.ExecuteDeleteAsync(cancellationToken);
                await _dbContext.InfrastructureAssets
                    .Where(asset => asset.SourceSystem == "osm")
                    .ExecuteDeleteAsync(cancellationToken);
            }

            var globalSeenNodes = new HashSet<long>();
            foreach (var filePath in filePaths)
            {
                await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
                var fileCounters = await ImportFileAsync(_dbContext, filePath, globalSeenNodes, cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                // Help GC recover memory between large files
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                combinedCounters.RecordsSeen += fileCounters.RecordsSeen;
                combinedCounters.RouteNodesInserted += fileCounters.RouteNodesInserted;
                combinedCounters.RouteEdgesInserted += fileCounters.RouteEdgesInserted;
                combinedCounters.InfrastructureAssetsInserted += fileCounters.InfrastructureAssetsInserted;
            }

            var finishedAt = DateTime.UtcNow;
            var importedRouteGraph = combinedCounters.RouteNodesInserted > 0 && combinedCounters.RouteEdgesInserted > 0;
            var run = new FeedIngestionRun
            {
                SourceType = "osm",
                SourceName = string.Join(';', filePaths),
                Status = importedRouteGraph ? "completed" : "failed",
                StartedAt = startedAt,
                FinishedAt = finishedAt,
                RecordsSeen = combinedCounters.RecordsSeen,
                RecordsInserted = combinedCounters.RouteNodesInserted + combinedCounters.RouteEdgesInserted + combinedCounters.InfrastructureAssetsInserted,
                ErrorSummary = importedRouteGraph
                    ? null
                    : "OSM import completed without route graph coverage. At least one route node and route edge is required.",
                Metadata = JsonSerializer.SerializeToDocument(new
                {
                    filePaths = filePaths,
                    routeNodesInserted = combinedCounters.RouteNodesInserted,
                    routeEdgesInserted = combinedCounters.RouteEdgesInserted,
                    infrastructureAssetsInserted = combinedCounters.InfrastructureAssetsInserted
                })
            };

            _dbContext.FeedIngestionRuns.Add(run);
            await _dbContext.SaveChangesAsync(cancellationToken);
            _routeGraphStatus.InvalidateLocalCache();

            if (!importedRouteGraph)
            {
                throw new InvalidOperationException(run.ErrorSummary);
            }

            return new OsmImportResult
            {
                RunId = run.Id,
                SourceName = run.SourceName,
                Status = run.Status,
                RecordsSeen = combinedCounters.RecordsSeen,
                RouteNodesInserted = combinedCounters.RouteNodesInserted,
                RouteEdgesInserted = combinedCounters.RouteEdgesInserted,
                InfrastructureAssetsInserted = combinedCounters.InfrastructureAssetsInserted,
                Duration = finishedAt - startedAt
            };
        });
    }

    private List<string> ResolveExistingFiles(IEnumerable<string> configuredFilePaths)
    {
        var existing = new List<string>();
        foreach (var filePath in configuredFilePaths)
        {
            var fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath))
            {
                _logger.LogWarning("OSM import file not found: {FullPath}", fullPath);
                continue;
            }

            existing.Add(fullPath);
        }

        return existing;
    }

    private async Task<ImportCounters> ImportFileAsync(
        AppDbContext dbContext,
        string filePath,
        HashSet<long> seenRouteNodeIds,
        CancellationToken cancellationToken)
    {
        var nodeInputs = new Dictionary<long, OsmNodeInput>();
        var walkableWays = new List<OsmWayInput>();
        var seenAssetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchSize = GetFlushBatchSize(dbContext);
        var pendingRouteNodes = new List<RouteNode>(Math.Min(batchSize, 4096));
        var pendingRouteEdges = new List<RouteEdge>(Math.Min(batchSize, 4096));
        var pendingAssets = new List<InfrastructureAsset>(Math.Min(batchSize, 4096));
        var counters = new ImportCounters();
        var previousAutoDetectChanges = dbContext.ChangeTracker.AutoDetectChangesEnabled;
        dbContext.ChangeTracker.AutoDetectChangesEnabled = false;

        try
        {
            _logger.LogInformation("Importing file (Pass 1 - Nodes): {FilePath}", filePath);

            // Pass 1: Nodes
            using (var stream = File.OpenRead(filePath))
            {
                var source = CreateSource(stream, filePath);
                foreach (var osmGeo in source)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    counters.RecordsSeen++;

                    if (osmGeo is Node node && node.Id.HasValue && node.Longitude.HasValue && node.Latitude.HasValue)
                    {
                        nodeInputs[node.Id.Value] = new OsmNodeInput
                        {
                            Id = node.Id.Value,
                            Lon = node.Longitude.Value,
                            Lat = node.Latitude.Value,
                            Tags = OsmWalkableGraphBuilder.ToTagDictionary(node.Tags)
                        };

                        if (TryCreatePointInfrastructureAsset(node, out var pointAsset) &&
                            pointAsset is not null &&
                            seenAssetKeys.Add(pointAsset.SourceRecordId!))
                        {
                            pendingAssets.Add(pointAsset);
                            counters.InfrastructureAssetsInserted++;
                        }
                    }

                    if (pendingAssets.Count >= batchSize)
                    {
                        await FlushAsync(dbContext, pendingRouteNodes, pendingRouteEdges, pendingAssets, cancellationToken);
                    }
                }
                await FlushAsync(dbContext, pendingRouteNodes, pendingRouteEdges, pendingAssets, cancellationToken);
            }

            _logger.LogInformation("Importing file (Pass 2 - Ways): {FilePath}", filePath);

            // Pass 2: Ways — collect walkable inputs, persist infrastructure assets.
            using (var stream = File.OpenRead(filePath))
            {
                var source = CreateSource(stream, filePath);
                foreach (var osmGeo in source)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (osmGeo is Way way)
                    {
                        var tags = OsmWalkableGraphBuilder.ToTagDictionary(way.Tags);
                        if (way.Id.HasValue && way.Nodes is { Length: > 0 } && OsmWalkableGraphBuilder.IsWalkable(tags))
                        {
                            walkableWays.Add(new OsmWayInput
                            {
                                Id = way.Id.Value,
                                NodeIds = way.Nodes.ToArray(),
                                Tags = tags
                            });
                        }

                        if (TryCreateWayInfrastructureAssetManual(way, nodeInputs, out var wayAsset) &&
                            wayAsset is not null &&
                            seenAssetKeys.Add(wayAsset.SourceRecordId!))
                        {
                            pendingAssets.Add(wayAsset);
                            counters.InfrastructureAssetsInserted++;
                        }
                    }

                    if (pendingAssets.Count >= batchSize)
                    {
                        await FlushAsync(dbContext, pendingRouteNodes, pendingRouteEdges, pendingAssets, cancellationToken);
                    }
                }
                await FlushAsync(dbContext, pendingRouteNodes, pendingRouteEdges, pendingAssets, cancellationToken);
            }

            var walkableGraph = OsmWalkableGraphBuilder.Build(nodeInputs, walkableWays);
            foreach (var node in walkableGraph.Nodes)
            {
                if (seenRouteNodeIds.Add(node.Id))
                {
                    pendingRouteNodes.Add(new RouteNode
                    {
                        Id = node.Id,
                        Location = CreatePoint(node.Lon, node.Lat)
                    });
                    counters.RouteNodesInserted++;
                }

                if (pendingRouteNodes.Count >= batchSize)
                {
                    await FlushAsync(dbContext, pendingRouteNodes, pendingRouteEdges, pendingAssets, cancellationToken);
                }
            }

            foreach (var arc in walkableGraph.Arcs)
            {
                pendingRouteEdges.Add(OsmWalkableGraphBuilder.CreateRouteEdge(arc, _geometryFactory));
                counters.RouteEdgesInserted++;
                if (pendingRouteEdges.Count >= batchSize)
                {
                    await FlushAsync(dbContext, pendingRouteNodes, pendingRouteEdges, pendingAssets, cancellationToken);
                }
            }

            await FlushAsync(dbContext, pendingRouteNodes, pendingRouteEdges, pendingAssets, cancellationToken);
        }
        finally
        {
            dbContext.ChangeTracker.AutoDetectChangesEnabled = previousAutoDetectChanges;
        }

        nodeInputs.Clear();
        return counters;
    }

    private bool TryCreateWayInfrastructureAssetManual(Way way, IReadOnlyDictionary<long, OsmNodeInput> nodeCache, out InfrastructureAsset? asset)
    {
        asset = null;
        var tags = ToDictionary(way.Tags);
        var assetType = GetInfrastructureAssetType(tags);
        if (assetType is null || way.Nodes == null) return false;

        var points = new List<Coordinate>();
        foreach (var nodeId in way.Nodes)
        {
            if (nodeCache.TryGetValue(nodeId, out var coords))
            {
                points.Add(new Coordinate(coords.Lon, coords.Lat));
            }
        }

        if (points.Count == 0) return false;

        Geometry geometry = points.Count == 1
            ? _geometryFactory.CreatePoint(points[0])
            : _geometryFactory.CreateLineString(points.ToArray());

        var sourceRecordId = $"way:{way.Id}";
        var lastObservedAt = NormalizeOsmTimestamp(way.TimeStamp);
        asset = new InfrastructureAsset
        {
            AssetType = assetType,
            Name = tags.GetValueOrDefault("name"),
            Geometry = geometry,
            SourceSystem = "osm",
            SourceRecordId = sourceRecordId,
            LastObservedAt = lastObservedAt,
            AccessibilityInfo = ToJsonDocument(tags),
            AccessibilityProfile = BuildAccessibilityProfileDocument(tags, assetType, sourceRecordId, lastObservedAt)
        };

        return true;
    }

    private static OsmStreamSource CreateSource(Stream stream, string filePath)
    {
        if (filePath.EndsWith(".pbf", StringComparison.OrdinalIgnoreCase))
        {
            return new PBFOsmStreamSource(stream);
        }

        return new XmlOsmStreamSource(stream);
    }



    private bool TryCreatePointInfrastructureAsset(Node node, out InfrastructureAsset? asset)
    {
        asset = null;
        if (node.Id is null || node.Latitude is null || node.Longitude is null)
        {
            return false;
        }

        var tags = ToDictionary(node.Tags);
        var assetType = GetInfrastructureAssetType(tags);
        if (assetType is null)
        {
            return false;
        }

        var sourceRecordId = $"node:{node.Id.Value}";
        var lastObservedAt = NormalizeOsmTimestamp(node.TimeStamp);
        asset = new InfrastructureAsset
        {
            AssetType = assetType,
            Name = tags.GetValueOrDefault("name"),
            Geometry = CreatePoint(node.Longitude.Value, node.Latitude.Value),
            SourceSystem = "osm",
            SourceRecordId = sourceRecordId,
            LastObservedAt = lastObservedAt,
            AccessibilityInfo = ToJsonDocument(tags),
            AccessibilityProfile = BuildAccessibilityProfileDocument(tags, assetType, sourceRecordId, lastObservedAt)
        };

        return true;
    }

    private static DateTime? NormalizeOsmTimestamp(DateTime? timestamp)
    {
        if (timestamp is null)
        {
            return null;
        }

        return timestamp.Value.Kind switch
        {
            DateTimeKind.Utc => timestamp.Value,
            DateTimeKind.Local => timestamp.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(timestamp.Value, DateTimeKind.Utc)
        };
    }

    private static string? GetInfrastructureAssetType(IReadOnlyDictionary<string, string> tags)
    {
        if (tags.TryGetValue("amenity", out var amenity))
        {
            return $"amenity:{amenity}";
        }

        if (tags.TryGetValue("public_transport", out var publicTransport))
        {
            return $"public_transport:{publicTransport}";
        }

        if (tags.TryGetValue("railway", out var railway))
        {
            return $"railway:{railway}";
        }

        if (tags.TryGetValue("highway", out var highway) &&
            (string.Equals(highway, "elevator", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(highway, "crossing", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(highway, "bus_stop", StringComparison.OrdinalIgnoreCase)))
        {
            return $"highway:{highway}";
        }

        if (tags.TryGetValue("barrier", out var barrier))
        {
            return $"barrier:{barrier}";
        }

        return null;
    }

    private async Task FlushAsync(
        AppDbContext dbContext,
        List<RouteNode> pendingRouteNodes,
        List<RouteEdge> pendingRouteEdges,
        List<InfrastructureAsset> pendingAssets,
        CancellationToken cancellationToken)
    {
        if (pendingRouteNodes.Count == 0 && pendingRouteEdges.Count == 0 && pendingAssets.Count == 0)
        {
            return;
        }

        if (TryGetPostgresConnection(dbContext, out var connection))
        {
            await FlushWithPostgresCopyAsync(
                connection,
                pendingRouteNodes,
                pendingRouteEdges,
                pendingAssets,
                cancellationToken);
            dbContext.ChangeTracker.Clear();
            pendingRouteNodes.Clear();
            pendingRouteEdges.Clear();
            pendingAssets.Clear();
            return;
        }

        if (pendingRouteNodes.Count > 0)
        {
            dbContext.RouteNodes.AddRange(pendingRouteNodes);
        }

        if (pendingRouteEdges.Count > 0)
        {
            dbContext.RouteEdges.AddRange(pendingRouteEdges);
        }

        if (pendingAssets.Count > 0)
        {
            dbContext.InfrastructureAssets.AddRange(pendingAssets);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        dbContext.ChangeTracker.Clear();
        pendingRouteNodes.Clear();
        pendingRouteEdges.Clear();
        pendingAssets.Clear();
    }

    private int GetFlushBatchSize(AppDbContext dbContext)
    {
        if (!CanUsePostgresCopy(dbContext))
        {
            return 500;
        }

        return Math.Clamp(_options.Value.BulkCopyBatchSize, 1_000, 100_000);
    }

    private bool TryGetPostgresConnection(AppDbContext dbContext, out NpgsqlConnection connection)
    {
        if (CanUsePostgresCopy(dbContext) &&
            dbContext.Database.GetDbConnection() is NpgsqlConnection npgsqlConnection)
        {
            connection = npgsqlConnection;
            return true;
        }

        connection = null!;
        return false;
    }

    private bool CanUsePostgresCopy(AppDbContext dbContext) =>
        _options.Value.UsePostgresCopy &&
        string.Equals(dbContext.Database.ProviderName, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal);

    private static async Task FlushWithPostgresCopyAsync(
        NpgsqlConnection connection,
        IReadOnlyCollection<RouteNode> pendingRouteNodes,
        IReadOnlyCollection<RouteEdge> pendingRouteEdges,
        IReadOnlyCollection<InfrastructureAsset> pendingAssets,
        CancellationToken cancellationToken)
    {
        var openedConnection = connection.State != System.Data.ConnectionState.Open;
        if (openedConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            if (pendingRouteNodes.Count > 0)
            {
                await CopyRouteNodesAsync(connection, pendingRouteNodes, cancellationToken);
            }

            if (pendingRouteEdges.Count > 0)
            {
                await CopyRouteEdgesAsync(connection, pendingRouteEdges, cancellationToken);
            }

            if (pendingAssets.Count > 0)
            {
                await CopyInfrastructureAssetsAsync(connection, pendingAssets, cancellationToken);
            }
        }
        finally
        {
            if (openedConnection)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static async Task CopyRouteNodesAsync(
        NpgsqlConnection connection,
        IEnumerable<RouteNode> nodes,
        CancellationToken cancellationToken)
    {
        await using var writer = await connection.BeginBinaryImportAsync(
            """
            COPY public.route_nodes ("Id", "Location", "Tags")
            FROM STDIN (FORMAT BINARY)
            """,
            cancellationToken);

        foreach (var node in nodes)
        {
            await writer.StartRowAsync(cancellationToken);
            await writer.WriteAsync(node.Id, NpgsqlDbType.Bigint, cancellationToken);
            await writer.WriteAsync(node.Location, NpgsqlDbType.Geometry, cancellationToken);
            await writer.WriteAsync(ToJson(node.Tags), NpgsqlDbType.Jsonb, cancellationToken);
        }

        await writer.CompleteAsync(cancellationToken);
    }

    private static async Task CopyRouteEdgesAsync(
        NpgsqlConnection connection,
        IEnumerable<RouteEdge> edges,
        CancellationToken cancellationToken)
    {
        await using var writer = await connection.BeginBinaryImportAsync(
            """
            COPY public.route_edges (
                "FromNodeId",
                "ToNodeId",
                "SourceWayId",
                "Geometry",
                "DistanceMetres",
                "BaseSafetyCost",
                "SurfaceType",
                "HasStairs",
                "HasCrossing",
                "IsUnderConstruction",
                "LightingQuality",
                "IsSteep",
                kerb_height,
                smoothness,
                width_metres,
                has_tactile_paving,
                "HasBarrier",
                "Access",
                accessibility_cost_version,
                standard_accessibility_penalty_seconds,
                wheelchair_accessibility_penalty_seconds,
                stroller_accessibility_penalty_seconds,
                accessibility_data_quality,
                "Tags")
            FROM STDIN (FORMAT BINARY)
            """,
            cancellationToken);

        foreach (var edge in edges)
        {
            await writer.StartRowAsync(cancellationToken);
            await writer.WriteAsync(edge.FromNodeId, NpgsqlDbType.Bigint, cancellationToken);
            await writer.WriteAsync(edge.ToNodeId, NpgsqlDbType.Bigint, cancellationToken);
            if (edge.SourceWayId.HasValue)
            {
                await writer.WriteAsync(edge.SourceWayId.Value, NpgsqlDbType.Bigint, cancellationToken);
            }
            else
            {
                await writer.WriteNullAsync(cancellationToken);
            }

            await writer.WriteAsync(edge.Geometry, NpgsqlDbType.Geometry, cancellationToken);
            await writer.WriteAsync(edge.DistanceMetres, NpgsqlDbType.Double, cancellationToken);
            await writer.WriteAsync(edge.BaseSafetyCost, NpgsqlDbType.Double, cancellationToken);
            await writer.WriteAsync(edge.SurfaceType, NpgsqlDbType.Varchar, cancellationToken);
            await writer.WriteAsync(edge.HasStairs, NpgsqlDbType.Boolean, cancellationToken);
            await writer.WriteAsync(edge.HasCrossing, NpgsqlDbType.Boolean, cancellationToken);
            await writer.WriteAsync(edge.IsUnderConstruction, NpgsqlDbType.Boolean, cancellationToken);
            await writer.WriteAsync(edge.LightingQuality, NpgsqlDbType.Double, cancellationToken);
            await writer.WriteAsync(edge.IsSteep, NpgsqlDbType.Boolean, cancellationToken);
            await writer.WriteAsync(edge.KerbHeight, NpgsqlDbType.Double, cancellationToken);
            await WriteNullableStringAsync(writer, edge.Smoothness, NpgsqlDbType.Varchar, cancellationToken);
            await WriteNullableDoubleAsync(writer, edge.WidthMetres, cancellationToken);
            await writer.WriteAsync(edge.HasTactilePaving, NpgsqlDbType.Boolean, cancellationToken);
            await writer.WriteAsync(edge.HasBarrier, NpgsqlDbType.Boolean, cancellationToken);
            await WriteNullableStringAsync(writer, edge.Access, NpgsqlDbType.Text, cancellationToken);
            await writer.WriteAsync(edge.AccessibilityCostVersion, NpgsqlDbType.Integer, cancellationToken);
            await writer.WriteAsync(edge.StandardAccessibilityPenaltySeconds, NpgsqlDbType.Double, cancellationToken);
            await writer.WriteAsync(edge.WheelchairAccessibilityPenaltySeconds, NpgsqlDbType.Double, cancellationToken);
            await writer.WriteAsync(edge.StrollerAccessibilityPenaltySeconds, NpgsqlDbType.Double, cancellationToken);
            await writer.WriteAsync(edge.AccessibilityDataQuality, NpgsqlDbType.Double, cancellationToken);
            await writer.WriteAsync(ToJson(edge.Tags), NpgsqlDbType.Jsonb, cancellationToken);
        }

        await writer.CompleteAsync(cancellationToken);
    }

    private static async Task CopyInfrastructureAssetsAsync(
        NpgsqlConnection connection,
        IEnumerable<InfrastructureAsset> assets,
        CancellationToken cancellationToken)
    {
        await using var writer = await connection.BeginBinaryImportAsync(
            """
            COPY public.infrastructure_assets (
                "AssetType",
                "Name",
                "Geometry",
                "Status",
                "AccessibilityInfo",
                "AccessibilityProfile",
                "SourceSystem",
                "SourceRecordId",
                "LastObservedAt",
                "CreatedAt",
                "UpdatedAt")
            FROM STDIN (FORMAT BINARY)
            """,
            cancellationToken);

        foreach (var asset in assets)
        {
            await writer.StartRowAsync(cancellationToken);
            await writer.WriteAsync(asset.AssetType, NpgsqlDbType.Varchar, cancellationToken);
            await WriteNullableStringAsync(writer, asset.Name, NpgsqlDbType.Text, cancellationToken);
            await writer.WriteAsync(asset.Geometry, NpgsqlDbType.Geometry, cancellationToken);
            await writer.WriteAsync(asset.Status, NpgsqlDbType.Varchar, cancellationToken);
            await writer.WriteAsync(ToJson(asset.AccessibilityInfo), NpgsqlDbType.Jsonb, cancellationToken);
            await writer.WriteAsync(ToJson(asset.AccessibilityProfile), NpgsqlDbType.Jsonb, cancellationToken);
            await writer.WriteAsync(asset.SourceSystem, NpgsqlDbType.Varchar, cancellationToken);
            await WriteNullableStringAsync(writer, asset.SourceRecordId, NpgsqlDbType.Varchar, cancellationToken);
            await WriteNullableDateTimeAsync(writer, asset.LastObservedAt, cancellationToken);
            await writer.WriteAsync(asset.CreatedAt, NpgsqlDbType.TimestampTz, cancellationToken);
            await writer.WriteAsync(asset.UpdatedAt, NpgsqlDbType.TimestampTz, cancellationToken);
        }

        await writer.CompleteAsync(cancellationToken);
    }

    private static async Task WriteNullableStringAsync(
        NpgsqlBinaryImporter writer,
        string? value,
        NpgsqlDbType dbType,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            await writer.WriteNullAsync(cancellationToken);
            return;
        }

        await writer.WriteAsync(value, dbType, cancellationToken);
    }

    private static async Task WriteNullableDoubleAsync(
        NpgsqlBinaryImporter writer,
        double? value,
        CancellationToken cancellationToken)
    {
        if (value.HasValue)
        {
            await writer.WriteAsync(value.Value, NpgsqlDbType.Double, cancellationToken);
            return;
        }

        await writer.WriteNullAsync(cancellationToken);
    }

    private static async Task WriteNullableDateTimeAsync(
        NpgsqlBinaryImporter writer,
        DateTime? value,
        CancellationToken cancellationToken)
    {
        if (value.HasValue)
        {
            await writer.WriteAsync(value.Value, NpgsqlDbType.TimestampTz, cancellationToken);
            return;
        }

        await writer.WriteNullAsync(cancellationToken);
    }

    private Point CreatePoint(double longitude, double latitude)
    {
        return _geometryFactory.CreatePoint(new Coordinate(longitude, latitude));
    }

    private static Dictionary<string, string> ToDictionary(TagsCollectionBase? tags)
    {
        if (tags is null)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        return tags.ToDictionary(tag => tag.Key, tag => tag.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static JsonDocument ToJsonDocument(IReadOnlyDictionary<string, string> data)
    {
        return JsonSerializer.SerializeToDocument(data);
    }

    private static JsonDocument BuildAccessibilityProfileDocument(
        IReadOnlyDictionary<string, string> tags,
        string assetType,
        string? sourceRecordId,
        DateTime? lastObservedAt)
    {
        var profile = AccessibilityProfileMapper.BuildFromOsmTags(
            tags,
            assetType,
            "osm",
            sourceRecordId,
            lastObservedAt);

        return AccessibilityProfileMapper.ToJsonDocument(profile);
    }

    private static string ToJson(JsonDocument document)
    {
        return document.RootElement.GetRawText();
    }

    private sealed class ImportCounters
    {
        public int RecordsSeen { get; set; }
        public int RouteNodesInserted { get; set; }
        public int RouteEdgesInserted { get; set; }
        public int InfrastructureAssetsInserted { get; set; }
        public int RecordsFailed { get; set; }
    }
}
