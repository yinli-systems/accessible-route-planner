using AccessCity.API.Models;

namespace AccessCity.API.Services;

/// <summary>
/// Customizable Contraction Hierarchies (Dibbelt, Strasser, Wagner).
///
/// Metric-independent phase: nested-dissection elimination order + chordal fill-in.
/// Customization: assign profile / overlay weights to original arcs, then relax
/// lower triangles bottom-up. Query: bidirectional upward search on the overlay.
///
/// First working CCH for AccessCity shard graphs. Topology can be packed into
/// <c>.acrg</c> artifacts / <c>.cch.bin</c> sidecars and customized without
/// rebuilding the elimination order. This is not UK-national CRP.
/// </summary>
public static class CustomizableContractionHierarchy
{
    public const int AlgorithmVersion = 1;
    /// <summary>Default serving cap. Corridor shards stay small on purpose.</summary>
    public const int DefaultNodeCap = 25_000;
    /// <summary>
    /// Documented regional (city / metropolitan) cap for packed CCH topology.
    /// Greater London / West Midlands extracts may raise <see cref="AccessCity.API.Configuration.RoutingOptions.RouteGraphMaxCchNodes"/>
    /// to this value. Great Britain national CRP is still out of scope.
    /// </summary>
    public const int RegionalNodeCap = 250_000;

    public static CchTopology? TryBuildTopology(
        IReadOnlyDictionary<long, GraphNode> nodes,
        int maxNodes)
    {
        if (nodes.Count < 2 || nodes.Count > Math.Max(1, maxNodes))
        {
            return null;
        }

        return BuildTopology(nodes);
    }

    public static CchTopology BuildTopology(IReadOnlyDictionary<long, GraphNode> nodes)
    {
        var ordered = nodes.Values.OrderBy(node => node.Id).ToArray();
        var n = ordered.Length;
        var nodeIdToIndex = new Dictionary<long, int>(n);
        var indexToNodeId = new long[n];
        var locations = new (double X, double Y)[n];
        for (var i = 0; i < n; i++)
        {
            nodeIdToIndex[ordered[i].Id] = i;
            indexToNodeId[i] = ordered[i].Id;
            locations[i] = (ordered[i].Location.X, ordered[i].Location.Y);
        }

        var remaining = new HashSet<int>[n];
        for (var i = 0; i < n; i++)
        {
            remaining[i] = new HashSet<int>();
        }

        var originalArcs = new List<CchOriginalArc>();
        var overlayLookup = new Dictionary<(int A, int B), int>();
        var overlayEdges = new List<CchOverlayEdge>();

        void EnsureOverlayEdge(int u, int v)
        {
            if (u == v)
            {
                return;
            }

            var key = Canonical(u, v);
            if (!overlayLookup.ContainsKey(key))
            {
                overlayLookup[key] = overlayEdges.Count;
                overlayEdges.Add(new CchOverlayEdge(key.A, key.B));
            }
        }

        foreach (var node in ordered)
        {
            var from = nodeIdToIndex[node.Id];
            foreach (var edge in node.Edges.Values)
            {
                if (!nodeIdToIndex.TryGetValue(edge.TargetNodeId, out var to))
                {
                    continue;
                }

                EnsureOverlayEdge(from, to);
                remaining[from].Add(to);
                remaining[to].Add(from);
                originalArcs.Add(new CchOriginalArc(from, to, overlayLookup[Canonical(from, to)]));
            }
        }

        var order = ComputeEliminationOrder(n, remaining, locations);
        var rank = new int[n];
        for (var i = 0; i < n; i++)
        {
            rank[order[i]] = i;
        }

        var contracted = new bool[n];
        var triangles = new List<CchLowerTriangle>();
        foreach (var v in order)
        {
            contracted[v] = true;
            var neighbours = remaining[v].Where(neighbour => !contracted[neighbour]).ToArray();
            for (var i = 0; i < neighbours.Length; i++)
            {
                for (var j = i + 1; j < neighbours.Length; j++)
                {
                    var y = neighbours[i];
                    var z = neighbours[j];
                    EnsureOverlayEdge(y, z);
                    remaining[y].Add(z);
                    remaining[z].Add(y);
                    triangles.Add(new CchLowerTriangle(
                        v,
                        y,
                        z,
                        overlayLookup[Canonical(y, z)],
                        overlayLookup[Canonical(v, y)],
                        overlayLookup[Canonical(v, z)]));
                }
            }

            foreach (var neighbour in neighbours)
            {
                remaining[neighbour].Remove(v);
            }
        }

        var incident = new List<int>[n];
        for (var i = 0; i < n; i++)
        {
            incident[i] = new List<int>();
        }

        for (var edgeIndex = 0; edgeIndex < overlayEdges.Count; edgeIndex++)
        {
            var edge = overlayEdges[edgeIndex];
            incident[edge.A].Add(edgeIndex);
            incident[edge.B].Add(edgeIndex);
        }

        return new CchTopology
        {
            AlgorithmVersion = AlgorithmVersion,
            NodeCount = n,
            Rank = rank,
            NodeIdToIndex = nodeIdToIndex,
            IndexToNodeId = indexToNodeId,
            OverlayEdges = overlayEdges.ToArray(),
            IncidentOverlayEdges = incident.Select(list => list.ToArray()).ToArray(),
            LowerTriangles = triangles
                .OrderBy(triangle => rank[triangle.Bottom])
                .ToArray(),
            OriginalArcs = originalArcs.ToArray()
        };
    }

    public static CchCustomization Customize(
        CchTopology topology,
        IReadOnlyDictionary<long, GraphNode> nodes,
        Func<GraphEdge, double> weightFunction,
        IReadOnlySet<(long FromId, long ToId)>? closedArcs = null) =>
        Customize(
            topology,
            nodes,
            (fromId, toId, edge) =>
            {
                if (closedArcs is not null && closedArcs.Contains((fromId, toId)))
                {
                    return double.PositiveInfinity;
                }

                return weightFunction(edge);
            });

    public static CchCustomization Customize(
        CchTopology topology,
        IReadOnlyDictionary<long, GraphNode> nodes,
        Func<long, long, GraphEdge, double> weightFunction)
    {
        var forward = new double[topology.OverlayEdges.Length];
        var backward = new double[topology.OverlayEdges.Length];
        var forwardMiddle = new int[topology.OverlayEdges.Length];
        var backwardMiddle = new int[topology.OverlayEdges.Length];
        Array.Fill(forward, double.PositiveInfinity);
        Array.Fill(backward, double.PositiveInfinity);
        Array.Fill(forwardMiddle, -1);
        Array.Fill(backwardMiddle, -1);

        foreach (var original in topology.OriginalArcs)
        {
            var fromId = topology.IndexToNodeId[original.FromIndex];
            var toId = topology.IndexToNodeId[original.ToIndex];
            if (!nodes.TryGetValue(fromId, out var fromNode)
                || !fromNode.Edges.TryGetValue(toId, out var edge))
            {
                continue;
            }

            var weight = weightFunction(fromId, toId, edge);
            if (!double.IsFinite(weight))
            {
                continue;
            }

            if (weight <= 0)
            {
                weight = 0.001;
            }

            SetDirectedWeight(
                topology,
                original.OverlayEdgeIndex,
                original.FromIndex,
                original.ToIndex,
                weight,
                middle: -1,
                forward,
                backward,
                forwardMiddle,
                backwardMiddle,
                replaceIfEqual: true);
        }

        foreach (var triangle in topology.LowerTriangles)
        {
            RelaxViaBottom(
                topology,
                triangle,
                triangle.UpperY,
                triangle.UpperZ,
                forward,
                backward,
                forwardMiddle,
                backwardMiddle);
            RelaxViaBottom(
                topology,
                triangle,
                triangle.UpperZ,
                triangle.UpperY,
                forward,
                backward,
                forwardMiddle,
                backwardMiddle);
        }

        return new CchCustomization(topology, forward, backward, forwardMiddle, backwardMiddle);
    }

    public static CchQueryResult Query(CchCustomization customized, long sourceNodeId, long targetNodeId)
    {
        var topology = customized.Topology;
        if (!topology.NodeIdToIndex.TryGetValue(sourceNodeId, out var source)
            || !topology.NodeIdToIndex.TryGetValue(targetNodeId, out var target))
        {
            return new CchQueryResult(double.PositiveInfinity, null);
        }

        if (source == target)
        {
            return new CchQueryResult(0, new[] { sourceNodeId });
        }

        var n = topology.NodeCount;
        var distForward = new double[n];
        var distBackward = new double[n];
        var parentForward = new CchParent?[n];
        var parentBackward = new CchParent?[n];
        Array.Fill(distForward, double.PositiveInfinity);
        Array.Fill(distBackward, double.PositiveInfinity);
        distForward[source] = 0;
        distBackward[target] = 0;

        var fwdQueue = new PriorityQueue<int, double>();
        var bwdQueue = new PriorityQueue<int, double>();
        fwdQueue.Enqueue(source, 0);
        bwdQueue.Enqueue(target, 0);
        var settledForward = new bool[n];
        var settledBackward = new bool[n];
        var bestCost = double.PositiveInfinity;
        var meetNode = -1;

        while (fwdQueue.Count > 0 || bwdQueue.Count > 0)
        {
            if (fwdQueue.Count > 0)
            {
                fwdQueue.TryPeek(out _, out var fwdMin);
                if (fwdMin < bestCost)
                {
                    var u = fwdQueue.Dequeue();
                    if (settledForward[u])
                    {
                        goto BackwardStep;
                    }

                    settledForward[u] = true;
                    if (distForward[u] + distBackward[u] < bestCost)
                    {
                        bestCost = distForward[u] + distBackward[u];
                        meetNode = u;
                    }

                    RelaxUpward(
                        customized,
                        u,
                        distForward,
                        parentForward,
                        fwdQueue,
                        forwardSearch: true);
                }
            }

        BackwardStep:
            if (bwdQueue.Count > 0)
            {
                bwdQueue.TryPeek(out _, out var bwdMin);
                if (bwdMin < bestCost)
                {
                    var v = bwdQueue.Dequeue();
                    if (!settledBackward[v])
                    {
                        settledBackward[v] = true;
                        if (distForward[v] + distBackward[v] < bestCost)
                        {
                            bestCost = distForward[v] + distBackward[v];
                            meetNode = v;
                        }

                        RelaxUpward(
                            customized,
                            v,
                            distBackward,
                            parentBackward,
                            bwdQueue,
                            forwardSearch: false);
                    }
                }
            }

            var fMin = fwdQueue.Count > 0 && fwdQueue.TryPeek(out _, out var fq) ? fq : double.PositiveInfinity;
            var bMin = bwdQueue.Count > 0 && bwdQueue.TryPeek(out _, out var bq) ? bq : double.PositiveInfinity;
            if (Math.Min(fMin, bMin) >= bestCost)
            {
                break;
            }
        }

        if (!double.IsFinite(bestCost) || meetNode < 0)
        {
            return new CchQueryResult(double.PositiveInfinity, null);
        }

        var path = ReconstructPath(customized, parentForward, parentBackward, meetNode, source, target);
        return path is null
            ? new CchQueryResult(double.PositiveInfinity, null)
            : new CchQueryResult(bestCost, path);
    }

    private static void RelaxUpward(
        CchCustomization customized,
        int from,
        double[] distances,
        CchParent?[] parents,
        PriorityQueue<int, double> queue,
        bool forwardSearch)
    {
        var topology = customized.Topology;
        foreach (var edgeIndex in topology.IncidentOverlayEdges[from])
        {
            var edge = topology.OverlayEdges[edgeIndex];
            var to = edge.A == from ? edge.B : edge.A;
            if (topology.Rank[to] <= topology.Rank[from])
            {
                continue;
            }

            var weight = forwardSearch
                ? DirectedWeight(customized, from, to, edgeIndex)
                : DirectedWeight(customized, to, from, edgeIndex);
            if (!double.IsFinite(weight))
            {
                continue;
            }

            var tentative = distances[from] + weight;
            if (tentative >= distances[to])
            {
                continue;
            }

            distances[to] = tentative;
            parents[to] = forwardSearch
                ? new CchParent(from, to, edgeIndex)
                : new CchParent(to, from, edgeIndex);
            queue.Enqueue(to, tentative);
        }
    }

    private static long[]? ReconstructPath(
        CchCustomization customized,
        CchParent?[] parentForward,
        CchParent?[] parentBackward,
        int meetNode,
        int source,
        int target)
    {
        var hops = new List<CchParent>();
        var current = meetNode;
        while (current != source)
        {
            var parent = parentForward[current];
            if (parent is null)
            {
                return null;
            }

            hops.Add(parent.Value);
            current = parent.Value.FromIndex;
        }

        hops.Reverse();

        current = meetNode;
        while (current != target)
        {
            var parent = parentBackward[current];
            if (parent is null)
            {
                return null;
            }

            hops.Add(parent.Value);
            current = parent.Value.ToIndex;
        }

        var expanded = new List<int>();
        foreach (var hop in hops)
        {
            AppendUnpacked(
                customized,
                hop.FromIndex,
                hop.ToIndex,
                hop.OverlayEdgeIndex,
                expanded,
                new HashSet<(int From, int To)>());
        }

        if (expanded.Count == 0)
        {
            return new[] { customized.Topology.IndexToNodeId[source] };
        }

        return expanded.Select(index => customized.Topology.IndexToNodeId[index]).ToArray();
    }

    private static void AppendUnpacked(
        CchCustomization customized,
        int from,
        int to,
        int overlayEdgeIndex,
        List<int> path,
        HashSet<(int From, int To)> stack)
    {
        if (path.Count == 0 || path[^1] != from)
        {
            path.Add(from);
        }

        var middle = DirectedMiddle(customized, from, to, overlayEdgeIndex);
        if (middle >= 0 && middle != from && middle != to && stack.Add((from, to)))
        {
            var bottomToFrom = OverlayIndex(customized.Topology, middle, from);
            var bottomToTo = OverlayIndex(customized.Topology, middle, to);
            if (bottomToFrom >= 0 && bottomToTo >= 0)
            {
                AppendUnpacked(customized, from, middle, bottomToFrom, path, stack);
                AppendUnpacked(customized, middle, to, bottomToTo, path, stack);
                stack.Remove((from, to));
                return;
            }

            stack.Remove((from, to));
        }

        path.Add(to);
    }

    private static void RelaxViaBottom(
        CchTopology topology,
        CchLowerTriangle triangle,
        int from,
        int to,
        double[] forward,
        double[] backward,
        int[] forwardMiddle,
        int[] backwardMiddle)
    {
        var viaFrom = DirectedWeight(topology, from, triangle.Bottom, triangle, forward, backward);
        var viaTo = DirectedWeight(topology, triangle.Bottom, to, triangle, forward, backward);
        if (!double.IsFinite(viaFrom) || !double.IsFinite(viaTo))
        {
            return;
        }

        SetDirectedWeight(
            topology,
            triangle.UpperEdgeIndex,
            from,
            to,
            viaFrom + viaTo,
            triangle.Bottom,
            forward,
            backward,
            forwardMiddle,
            backwardMiddle,
            replaceIfEqual: false);
    }

    private static double DirectedWeight(
        CchTopology topology,
        int from,
        int to,
        CchLowerTriangle triangle,
        double[] forward,
        double[] backward)
    {
        var edgeIndex = from == triangle.Bottom
            ? (to == triangle.UpperY ? triangle.BottomToYEdgeIndex : triangle.BottomToZEdgeIndex)
            : (to == triangle.Bottom
                ? (from == triangle.UpperY ? triangle.BottomToYEdgeIndex : triangle.BottomToZEdgeIndex)
                : triangle.UpperEdgeIndex);
        return DirectedWeight(topology.OverlayEdges[edgeIndex], from, to, forward[edgeIndex], backward[edgeIndex]);
    }

    private static double DirectedWeight(CchCustomization customized, int from, int to, int edgeIndex) =>
        DirectedWeight(
            customized.Topology.OverlayEdges[edgeIndex],
            from,
            to,
            customized.ForwardWeight[edgeIndex],
            customized.BackwardWeight[edgeIndex]);

    private static double DirectedWeight(CchOverlayEdge edge, int from, int to, double forward, double backward) =>
        edge.A == from && edge.B == to ? forward : backward;

    private static int DirectedMiddle(CchCustomization customized, int from, int to, int edgeIndex)
    {
        var overlay = customized.Topology.OverlayEdges[edgeIndex];
        return overlay.A == from && overlay.B == to
            ? customized.ForwardMiddle[edgeIndex]
            : customized.BackwardMiddle[edgeIndex];
    }

    private static void SetDirectedWeight(
        CchTopology topology,
        int edgeIndex,
        int from,
        int to,
        double weight,
        int middle,
        double[] forward,
        double[] backward,
        int[] forwardMiddle,
        int[] backwardMiddle,
        bool replaceIfEqual)
    {
        var overlay = topology.OverlayEdges[edgeIndex];
        if (overlay.A == from && overlay.B == to)
        {
            if (weight < forward[edgeIndex] || (replaceIfEqual && weight <= forward[edgeIndex]))
            {
                forward[edgeIndex] = weight;
                forwardMiddle[edgeIndex] = middle;
            }

            return;
        }

        if (weight < backward[edgeIndex] || (replaceIfEqual && weight <= backward[edgeIndex]))
        {
            backward[edgeIndex] = weight;
            backwardMiddle[edgeIndex] = middle;
        }
    }

    private static int OverlayIndex(CchTopology topology, int u, int v)
    {
        foreach (var edgeIndex in topology.IncidentOverlayEdges[u])
        {
            var edge = topology.OverlayEdges[edgeIndex];
            if ((edge.A == u && edge.B == v) || (edge.A == v && edge.B == u))
            {
                return edgeIndex;
            }
        }

        return -1;
    }

    private static int[] ComputeEliminationOrder(
        int nodeCount,
        IReadOnlyList<HashSet<int>> remaining,
        IReadOnlyList<(double X, double Y)> locations)
    {
        var order = new List<int>(nodeCount);
        var remainingNodes = Enumerable.Range(0, nodeCount).ToList();
        NestedDissection(remainingNodes, remaining, locations, order, depth: 0);
        if (order.Count != nodeCount)
        {
            var seen = order.ToHashSet();
            for (var i = 0; i < nodeCount; i++)
            {
                if (seen.Add(i))
                {
                    order.Add(i);
                }
            }
        }

        return order.ToArray();
    }

    private static void NestedDissection(
        List<int> component,
        IReadOnlyList<HashSet<int>> remaining,
        IReadOnlyList<(double X, double Y)> locations,
        List<int> order,
        int depth)
    {
        if (component.Count <= 8)
        {
            MinDegreeOrder(component, remaining, order);
            return;
        }

        var useX = depth % 2 == 0;
        var sorted = component
            .OrderBy(index => useX ? locations[index].X : locations[index].Y)
            .ThenBy(index => index)
            .ToList();
        var separatorWidth = Math.Max(1, sorted.Count / 16);
        var mid = sorted.Count / 2;
        var separatorStart = Math.Clamp(mid - separatorWidth / 2, 0, sorted.Count - 1);
        var separatorCount = Math.Min(separatorWidth, sorted.Count - separatorStart);
        var separator = sorted.GetRange(separatorStart, separatorCount);
        var left = sorted.Take(separatorStart).ToList();
        var right = sorted.Skip(separatorStart + separatorCount).ToList();

        if (left.Count > 0)
        {
            NestedDissection(left, remaining, locations, order, depth + 1);
        }

        if (right.Count > 0)
        {
            NestedDissection(right, remaining, locations, order, depth + 1);
        }

        MinDegreeOrder(separator, remaining, order);
    }

    private static void MinDegreeOrder(
        List<int> component,
        IReadOnlyList<HashSet<int>> remaining,
        List<int> order)
    {
        var pending = new HashSet<int>(component);
        while (pending.Count > 0)
        {
            var next = pending.MinBy(index => remaining[index].Count(pending.Contains))!;
            pending.Remove(next);
            order.Add(next);
        }
    }

    private static (int A, int B) Canonical(int u, int v) => u < v ? (u, v) : (v, u);
}

public sealed class CchTopology
{
    public int AlgorithmVersion { get; init; } = CustomizableContractionHierarchy.AlgorithmVersion;
    public int NodeCount { get; init; }
    public int[] Rank { get; init; } = Array.Empty<int>();
    public Dictionary<long, int> NodeIdToIndex { get; init; } = new();
    public long[] IndexToNodeId { get; init; } = Array.Empty<long>();
    public CchOverlayEdge[] OverlayEdges { get; init; } = Array.Empty<CchOverlayEdge>();
    public int[][] IncidentOverlayEdges { get; init; } = Array.Empty<int[]>();
    public CchLowerTriangle[] LowerTriangles { get; init; } = Array.Empty<CchLowerTriangle>();
    public CchOriginalArc[] OriginalArcs { get; init; } = Array.Empty<CchOriginalArc>();
}

public readonly record struct CchOverlayEdge(int A, int B);

public readonly record struct CchLowerTriangle(
    int Bottom,
    int UpperY,
    int UpperZ,
    int UpperEdgeIndex,
    int BottomToYEdgeIndex,
    int BottomToZEdgeIndex);

public readonly record struct CchOriginalArc(int FromIndex, int ToIndex, int OverlayEdgeIndex);

public sealed class CchCustomization
{
    public CchCustomization(
        CchTopology topology,
        double[] forwardWeight,
        double[] backwardWeight,
        int[] forwardMiddle,
        int[] backwardMiddle)
    {
        Topology = topology;
        ForwardWeight = forwardWeight;
        BackwardWeight = backwardWeight;
        ForwardMiddle = forwardMiddle;
        BackwardMiddle = backwardMiddle;
    }

    public CchTopology Topology { get; }
    public double[] ForwardWeight { get; }
    public double[] BackwardWeight { get; }
    public int[] ForwardMiddle { get; }
    public int[] BackwardMiddle { get; }
}

public readonly record struct CchParent(int FromIndex, int ToIndex, int OverlayEdgeIndex);

public sealed record CchQueryResult(double CostSeconds, long[]? PathNodeIds);
