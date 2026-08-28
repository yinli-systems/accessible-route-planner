using AccessCity.API.Services;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class OsmSidewalkExpansionTests
{
    private static readonly string FixturePath = Path.Combine(
        AppContext.BaseDirectory,
        "Fixtures",
        "sidewalk-uk.osm");

    [Fact]
    public void Existing_test_network_fixture_keeps_footway_and_crossing_edges()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "test-network.osm");
        var extract = OsmWalkableGraphBuilder.ReadOsmFile(path);
        var graph = OsmWalkableGraphBuilder.Build(extract.Nodes, extract.Ways);

        Assert.Contains(graph.Arcs, arc => arc.SourceWayId == 2001 && arc.Kind == OsmWalkableArcKind.Pedestrian);
        Assert.Contains(graph.Arcs, arc => arc.SourceWayId == 2002 && arc.Kind == OsmWalkableArcKind.Pedestrian);
        Assert.Contains(graph.Arcs, arc => arc.FromNodeId == 1001 && arc.ToNodeId == 1002);
        var accessible = graph.Arcs.First(arc => arc.SourceWayId == 2001);
        Assert.Equal("asphalt", accessible.Tags["surface"]);
        Assert.Equal("good", accessible.Tags["smoothness"]);
        Assert.Equal("1.8", accessible.Tags["width"]);
    }

    [Fact]
    public void Uk_fixture_expands_left_right_both_and_no_without_dropping_footways()
    {
        var extract = OsmWalkableGraphBuilder.ReadOsmFile(FixturePath);
        var graph = OsmWalkableGraphBuilder.Build(extract.Nodes, extract.Ways);

        AssertLeftSidewalk(graph);
        AssertRightSidewalk(graph);
        AssertBothSidewalks(graph);
        AssertNoSidewalkKeepsCarriageway(graph);
        AssertExistingPedestrianWaysPreserved(graph);
        AssertSeparatePrefersMappedSidewalk(graph);
    }

    [Fact]
    public void Sidewalk_left_preserves_side_specific_surface_width_and_kerb()
    {
        var extract = OsmWalkableGraphBuilder.ReadOsmFile(FixturePath);
        var graph = OsmWalkableGraphBuilder.Build(extract.Nodes, extract.Ways);
        var leftArc = graph.Arcs.First(arc =>
            arc.SourceWayId == 2101 && arc.Kind == OsmWalkableArcKind.GeneratedSidewalk);

        Assert.Equal("paving_stones", leftArc.Tags["surface"]);
        Assert.Equal("1.8", leftArc.Tags["width"]);
        Assert.Equal("flush", leftArc.Tags["kerb"]);
        Assert.Equal("2%", leftArc.Tags["incline"]);
        Assert.Equal("footway", leftArc.Tags["highway"]);
        Assert.Equal("sidewalk", leftArc.Tags["footway"]);
    }

    [Fact]
    public void Separate_without_mapped_sidewalk_falls_back_to_generated_both()
    {
        var nodes = new Dictionary<long, OsmNodeInput>
        {
            [1] = new() { Id = 1, Lon = -1.90, Lat = 52.48 },
            [2] = new() { Id = 2, Lon = -1.89, Lat = 52.48 }
        };
        var ways = new[]
        {
            new OsmWayInput
            {
                Id = 9,
                NodeIds = new long[] { 1, 2 },
                Tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["highway"] = "residential",
                    ["sidewalk"] = "separate"
                }
            }
        };

        var graph = OsmWalkableGraphBuilder.Build(nodes, ways);
        Assert.DoesNotContain(graph.Arcs, arc => arc.Kind == OsmWalkableArcKind.Carriageway);
        Assert.Contains(graph.Arcs, arc =>
            arc.Kind == OsmWalkableArcKind.GeneratedSidewalk
            && OsmWalkableGraphBuilder.TryDecodeSidewalkNodeId(arc.FromNodeId, out _, out var side)
            && side == OsmSidewalkSide.Left);
        Assert.Contains(graph.Arcs, arc =>
            arc.Kind == OsmWalkableArcKind.GeneratedSidewalk
            && OsmWalkableGraphBuilder.TryDecodeSidewalkNodeId(arc.FromNodeId, out _, out var side)
            && side == OsmSidewalkSide.Right);
    }

    private static void AssertLeftSidewalk(OsmWalkableGraph graph)
    {
        Assert.DoesNotContain(graph.Arcs, arc => arc.Kind == OsmWalkableArcKind.Carriageway && arc.SourceWayId == 2101);
        var sidewalk = graph.Arcs.Where(arc => arc.SourceWayId == 2101 && arc.Kind == OsmWalkableArcKind.GeneratedSidewalk).ToList();
        Assert.NotEmpty(sidewalk);
        Assert.All(sidewalk, arc =>
        {
            Assert.True(OsmWalkableGraphBuilder.TryDecodeSidewalkNodeId(arc.FromNodeId, out _, out var side));
            Assert.Equal(OsmSidewalkSide.Left, side);
            Assert.True(arc.FromLat > 52.4810);
            Assert.True(arc.ToLat > 52.4810);
        });
    }

    private static void AssertRightSidewalk(OsmWalkableGraph graph)
    {
        Assert.DoesNotContain(graph.Arcs, arc => arc.Kind == OsmWalkableArcKind.Carriageway && arc.SourceWayId == 2201);
        var sidewalk = graph.Arcs.Where(arc => arc.SourceWayId == 2201 && arc.Kind == OsmWalkableArcKind.GeneratedSidewalk).ToList();
        Assert.NotEmpty(sidewalk);
        Assert.All(sidewalk, arc =>
        {
            Assert.True(OsmWalkableGraphBuilder.TryDecodeSidewalkNodeId(arc.FromNodeId, out _, out var side));
            Assert.Equal(OsmSidewalkSide.Right, side);
            Assert.True(arc.FromLat < 52.4820);
            Assert.True(arc.ToLat < 52.4820);
        });
    }

    private static void AssertBothSidewalks(OsmWalkableGraph graph)
    {
        Assert.DoesNotContain(graph.Arcs, arc => arc.Kind == OsmWalkableArcKind.Carriageway && arc.SourceWayId == 2301);
        Assert.Contains(graph.Arcs, arc =>
            arc.SourceWayId == 2301
            && arc.Kind == OsmWalkableArcKind.GeneratedSidewalk
            && OsmWalkableGraphBuilder.TryDecodeSidewalkNodeId(arc.FromNodeId, out _, out var side)
            && side == OsmSidewalkSide.Left);
        Assert.Contains(graph.Arcs, arc =>
            arc.SourceWayId == 2301
            && arc.Kind == OsmWalkableArcKind.GeneratedSidewalk
            && OsmWalkableGraphBuilder.TryDecodeSidewalkNodeId(arc.FromNodeId, out _, out var side)
            && side == OsmSidewalkSide.Right);
        Assert.Contains(graph.Arcs, arc => arc.Kind == OsmWalkableArcKind.KerbCrossing);
    }

    private static void AssertNoSidewalkKeepsCarriageway(OsmWalkableGraph graph)
    {
        Assert.Contains(graph.Arcs, arc =>
            arc.Kind == OsmWalkableArcKind.Carriageway
            && arc.SourceWayId == 2401
            && arc.FromNodeId == 1401
            && arc.ToNodeId == 1402);
        Assert.DoesNotContain(graph.Arcs, arc =>
            arc.SourceWayId == 2401 && arc.Kind == OsmWalkableArcKind.GeneratedSidewalk);
        Assert.DoesNotContain(graph.Nodes, node =>
            OsmWalkableGraphBuilder.TryDecodeSidewalkNodeId(node.Id, out var osmId, out _)
            && osmId is 1401 or 1402);
    }

    private static void AssertExistingPedestrianWaysPreserved(OsmWalkableGraph graph)
    {
        Assert.Contains(graph.Arcs, arc => arc.SourceWayId == 2501 && arc.Kind == OsmWalkableArcKind.Pedestrian);
        Assert.Contains(graph.Arcs, arc => arc.SourceWayId == 2502 && arc.Kind == OsmWalkableArcKind.Pedestrian);
        Assert.Contains(graph.Arcs, arc =>
            arc.SourceWayId == 2503
            && arc.Kind == OsmWalkableArcKind.Pedestrian
            && string.Equals(arc.Tags.GetValueOrDefault("highway"), "steps", StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertSeparatePrefersMappedSidewalk(OsmWalkableGraph graph)
    {
        Assert.DoesNotContain(graph.Arcs, arc => arc.SourceWayId == 2601);
        Assert.Contains(graph.Arcs, arc => arc.SourceWayId == 2611 && arc.Kind == OsmWalkableArcKind.Pedestrian);
    }
}
