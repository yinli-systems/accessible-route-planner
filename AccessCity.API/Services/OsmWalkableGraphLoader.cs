using AccessCity.API.Models;

namespace AccessCity.API.Services;

/// <summary>
/// Loads a walkable routing graph from an OSM XML/PBF extract without PostGIS.
/// Delegates walkability, sidewalk expansion, and edge costing to
/// <see cref="OsmWalkableGraphBuilder"/>.
/// </summary>
public static class OsmWalkableGraphLoader
{
    public static OsmWalkableGraphLoadResult Load(
        string filePath,
        int edgeLimit = 100_000,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var extract = OsmWalkableGraphBuilder.ReadOsmFile(filePath, cancellationToken);
        var walkable = OsmWalkableGraphBuilder.Build(extract.Nodes, extract.Ways);
        var nodes = OsmWalkableGraphBuilder.ToGraphNodes(walkable, edgeLimit, out var isTruncated);
        stopwatch.Stop();
        return new OsmWalkableGraphLoadResult(
            nodes,
            nodes.Values.Sum(node => node.Edges.Count),
            isTruncated,
            extract.RecordsSeen,
            stopwatch.Elapsed.TotalMilliseconds);
    }

    public static RouteGraphData ToRouteGraphData(OsmWalkableGraphLoadResult loaded)
    {
        var graphData = new RouteGraphData
        {
            Nodes = loaded.Nodes,
            LoadedEdgeCount = loaded.LoadedEdgeCount,
            IsTruncated = loaded.IsTruncated,
            SpatialBucketSizeDegrees = 0.001
        };
        RouteGraphSpatialIndex.BuildSpatialBuckets(graphData);
        return graphData;
    }
}

public sealed record OsmWalkableGraphLoadResult(
    Dictionary<long, GraphNode> Nodes,
    int LoadedEdgeCount,
    bool IsTruncated,
    long RecordsSeen,
    double BuildMilliseconds);
