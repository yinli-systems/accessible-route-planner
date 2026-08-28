namespace AccessCity.API.Services;

/// <summary>
/// Versioned CCH topology packing for <c>.acrg</c> artifacts and <c>.cch.bin</c>
/// sidecars. Customization stays metric-independent: load topology, then assign
/// profile weights without rebuilding nested dissection.
/// </summary>
public static class CchTopologyCodec
{
    public const string SidecarSchemaVersion = "cch-topology-v1";
    public const byte SidecarPayloadVersion = 1;
    public const string SidecarFileExtension = ".cch.bin";
    private static readonly byte[] SidecarMagic = "ACCH"u8.ToArray();

    public const int MaxNodes = 2_000_000;
    public const int MaxOverlayEdges = 8_000_000;
    public const int MaxTriangles = 16_000_000;
    public const int MaxOriginalArcs = 8_000_000;

    public static PackedCchTopology? Pack(CchTopology? topology)
    {
        if (topology is null
            || topology.NodeCount < 2
            || topology.AlgorithmVersion != CustomizableContractionHierarchy.AlgorithmVersion
            || topology.Rank.Length != topology.NodeCount
            || topology.IndexToNodeId.Length != topology.NodeCount)
        {
            return null;
        }

        return new PackedCchTopology(
            topology.AlgorithmVersion,
            topology.NodeCount,
            topology.Rank,
            topology.IndexToNodeId,
            topology.OverlayEdges,
            topology.LowerTriangles,
            topology.OriginalArcs);
    }

    public static CchTopology? Unpack(PackedCchTopology? packed)
    {
        if (packed is null
            || packed.AlgorithmVersion != CustomizableContractionHierarchy.AlgorithmVersion
            || packed.NodeCount < 2
            || packed.Rank.Length != packed.NodeCount
            || packed.IndexToNodeId.Length != packed.NodeCount)
        {
            return null;
        }

        var nodeIdToIndex = new Dictionary<long, int>(packed.NodeCount);
        for (var i = 0; i < packed.IndexToNodeId.Length; i++)
        {
            var nodeId = packed.IndexToNodeId[i];
            if (!nodeIdToIndex.TryAdd(nodeId, i))
            {
                return null;
            }
        }

        var incident = new List<int>[packed.NodeCount];
        for (var i = 0; i < incident.Length; i++)
        {
            incident[i] = new List<int>();
        }

        for (var edgeIndex = 0; edgeIndex < packed.OverlayEdges.Length; edgeIndex++)
        {
            var edge = packed.OverlayEdges[edgeIndex];
            if (edge.A < 0 || edge.A >= packed.NodeCount || edge.B < 0 || edge.B >= packed.NodeCount || edge.A == edge.B)
            {
                return null;
            }

            incident[edge.A].Add(edgeIndex);
            incident[edge.B].Add(edgeIndex);
        }

        return new CchTopology
        {
            AlgorithmVersion = packed.AlgorithmVersion,
            NodeCount = packed.NodeCount,
            Rank = packed.Rank,
            NodeIdToIndex = nodeIdToIndex,
            IndexToNodeId = packed.IndexToNodeId,
            OverlayEdges = packed.OverlayEdges,
            IncidentOverlayEdges = incident.Select(list => list.ToArray()).ToArray(),
            LowerTriangles = packed.LowerTriangles,
            OriginalArcs = packed.OriginalArcs
        };
    }

    public static void WriteOptional(BinaryWriter writer, PackedCchTopology? packed)
    {
        writer.Write(packed is not null);
        if (packed is not null)
        {
            WriteBody(writer, packed);
        }
    }

    public static PackedCchTopology? ReadOptional(BinaryReader reader) =>
        reader.ReadBoolean() ? ReadBody(reader) : null;

    public static byte[] SerializeSidecar(CchTopology topology)
    {
        var packed = Pack(topology)
            ?? throw new InvalidOperationException("CCH topology could not be packed into a sidecar.");
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(SidecarMagic);
        writer.Write(SidecarPayloadVersion);
        writer.Write(SidecarSchemaVersion);
        WriteBody(writer, packed);
        return output.ToArray();
    }

    public static bool TryDeserializeSidecar(byte[] payload, out CchTopology? topology)
    {
        topology = null;
        try
        {
            if (payload.Length < SidecarMagic.Length + 2)
            {
                return false;
            }

            using var input = new MemoryStream(payload);
            using var reader = new BinaryReader(input);
            var magic = reader.ReadBytes(SidecarMagic.Length);
            if (!magic.SequenceEqual(SidecarMagic))
            {
                return false;
            }

            var version = reader.ReadByte();
            if (version != SidecarPayloadVersion)
            {
                return false;
            }

            var schema = reader.ReadString();
            if (!string.Equals(schema, SidecarSchemaVersion, StringComparison.Ordinal))
            {
                return false;
            }

            topology = Unpack(ReadBody(reader));
            return topology is not null;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or InvalidDataException)
        {
            topology = null;
            return false;
        }
    }

    public static PackedRouteGraphArtifact AttachIfMissing(
        PackedRouteGraphArtifact artifact,
        CchTopology? topology)
    {
        if (artifact.CchTopology is not null || topology is null)
        {
            return artifact;
        }

        var packed = Pack(topology);
        return packed is null ? artifact : artifact with { CchTopology = packed };
    }

    private static void WriteBody(BinaryWriter writer, PackedCchTopology packed)
    {
        writer.Write(packed.AlgorithmVersion);
        writer.Write(packed.NodeCount);
        WriteIntArray(writer, packed.Rank);
        WriteLongArray(writer, packed.IndexToNodeId);

        writer.Write(packed.OverlayEdges.Length);
        foreach (var edge in packed.OverlayEdges)
        {
            writer.Write(edge.A);
            writer.Write(edge.B);
        }

        writer.Write(packed.LowerTriangles.Length);
        foreach (var triangle in packed.LowerTriangles)
        {
            writer.Write(triangle.Bottom);
            writer.Write(triangle.UpperY);
            writer.Write(triangle.UpperZ);
            writer.Write(triangle.UpperEdgeIndex);
            writer.Write(triangle.BottomToYEdgeIndex);
            writer.Write(triangle.BottomToZEdgeIndex);
        }

        writer.Write(packed.OriginalArcs.Length);
        foreach (var arc in packed.OriginalArcs)
        {
            writer.Write(arc.FromIndex);
            writer.Write(arc.ToIndex);
            writer.Write(arc.OverlayEdgeIndex);
        }
    }

    private static PackedCchTopology ReadBody(BinaryReader reader)
    {
        var algorithmVersion = reader.ReadInt32();
        var nodeCount = ReadCount(reader, "CCH node count", MaxNodes);
        var rank = ReadIntArray(reader, "CCH rank length", MaxNodes);
        var indexToNodeId = ReadLongArray(reader, "CCH index-to-node length", MaxNodes);
        if (rank.Length != nodeCount || indexToNodeId.Length != nodeCount)
        {
            throw new InvalidDataException("CCH topology node arrays do not match NodeCount.");
        }

        var overlayCount = ReadCount(reader, "CCH overlay edge count", MaxOverlayEdges);
        var overlayEdges = new CchOverlayEdge[overlayCount];
        for (var i = 0; i < overlayEdges.Length; i++)
        {
            overlayEdges[i] = new CchOverlayEdge(reader.ReadInt32(), reader.ReadInt32());
        }

        var triangleCount = ReadCount(reader, "CCH lower-triangle count", MaxTriangles);
        var triangles = new CchLowerTriangle[triangleCount];
        for (var i = 0; i < triangles.Length; i++)
        {
            triangles[i] = new CchLowerTriangle(
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32());
        }

        var arcCount = ReadCount(reader, "CCH original-arc count", MaxOriginalArcs);
        var arcs = new CchOriginalArc[arcCount];
        for (var i = 0; i < arcs.Length; i++)
        {
            arcs[i] = new CchOriginalArc(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
        }

        return new PackedCchTopology(
            algorithmVersion,
            nodeCount,
            rank,
            indexToNodeId,
            overlayEdges,
            triangles,
            arcs);
    }

    private static void WriteIntArray(BinaryWriter writer, int[] values)
    {
        writer.Write(values.Length);
        foreach (var value in values)
        {
            writer.Write(value);
        }
    }

    private static void WriteLongArray(BinaryWriter writer, long[] values)
    {
        writer.Write(values.Length);
        foreach (var value in values)
        {
            writer.Write(value);
        }
    }

    private static int[] ReadIntArray(BinaryReader reader, string fieldName, int maxCount)
    {
        var count = ReadCount(reader, fieldName, maxCount);
        var values = new int[count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadInt32();
        }

        return values;
    }

    private static long[] ReadLongArray(BinaryReader reader, string fieldName, int maxCount)
    {
        var count = ReadCount(reader, fieldName, maxCount);
        var values = new long[count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadInt64();
        }

        return values;
    }

    private static int ReadCount(BinaryReader reader, string fieldName, int maxCount)
    {
        var count = reader.ReadInt32();
        if (count < 0 || count > maxCount)
        {
            throw new InvalidDataException($"{fieldName} {count} is outside the supported range 0..{maxCount}.");
        }

        return count;
    }
}

public sealed record PackedCchTopology(
    int AlgorithmVersion,
    int NodeCount,
    int[] Rank,
    long[] IndexToNodeId,
    CchOverlayEdge[] OverlayEdges,
    CchLowerTriangle[] LowerTriangles,
    CchOriginalArc[] OriginalArcs);
