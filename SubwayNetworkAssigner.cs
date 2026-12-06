using System;
using System.Collections.Generic;
using Colossal.Logging;
using Game;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoSubwayLines
{
    public class TrackIslandInfo
    {
        public int IslandId;
        public List<SubwayEdgeRecord> Edges = new List<SubwayEdgeRecord>();
        public List<SubwayHubInfo> Depots = new List<SubwayHubInfo>();
        public List<SubwayHubInfo> Stations = new List<SubwayHubInfo>();
        public float TotalLengthMeters;
        public bool HasDepot => Depots.Count > 0;
    }

    public partial class SubwayNetworkAssigner : GameSystemBase
    {
        private static readonly ILog log = LogManager.GetLogger($"{nameof(AutoSubwayLines)}.{nameof(SubwayNetworkAssigner)}");

        private SubwayNetworkScanner _scanner;
        private SubwayDepotFinderSystem _depotFinder;

        public List<TrackIslandInfo> Islands { get; } = new List<TrackIslandInfo>();
        public bool[] StateForwardReachable { get; private set; } = Array.Empty<bool>();
        public bool[] StateBackwardReachable { get; private set; } = Array.Empty<bool>();
        public bool[] StateValidRoundTrip { get; private set; } = Array.Empty<bool>();
        public bool[] EdgeHasValidRoundTrip { get; private set; } = Array.Empty<bool>();
        public Dictionary<Entity, Entity> EdgeToNearestHub { get; } = new Dictionary<Entity, Entity>();
        public Dictionary<Entity, float> EdgeDistanceToHub { get; } = new Dictionary<Entity, float>();
        public HashSet<int> DeadEndStubEdgeIndices { get; } = new HashSet<int>();
        public NetworkHealthSummary HealthSummary { get; private set; } = new NetworkHealthSummary();

        protected override void OnUpdate()
        {
        }

        public NetworkHealthSummary AnalyzeNow()
        {
            _scanner ??= World.GetOrCreateSystemManaged<SubwayNetworkScanner>();
            _depotFinder ??= World.GetOrCreateSystemManaged<SubwayDepotFinderSystem>();

            _scanner.ScanNow();
            _depotFinder.ScanHubsNow();

            Islands.Clear();
            EdgeToNearestHub.Clear();
            EdgeDistanceToHub.Clear();
            DeadEndStubEdgeIndices.Clear();

            int edgeCount = _scanner.SubwayEdges.Count;
            int stateCount = _scanner.LaneStates.Count;

            StateForwardReachable = new bool[stateCount];
            StateBackwardReachable = new bool[stateCount];
            StateValidRoundTrip = new bool[stateCount];
            EdgeHasValidRoundTrip = new bool[edgeCount];

            // 1. Compute undirected Track Islands
            ComputeTrackIslands();

            // 2. Match depots and stations to IslandId
            foreach (var hub in _depotFinder.AllSubwayHubs)
            {
                hub.IslandId = -1;
                for (int s = 0; s < hub.SeedEdges.Count; s++)
                {
                    if (_scanner.EdgeLookup.TryGetValue(hub.SeedEdges[s], out var rec) && rec.IslandId >= 0)
                    {
                        hub.IslandId = rec.IslandId;
                        break;
                    }
                }

                if (hub.IslandId >= 0 && hub.IslandId < Islands.Count)
                {
                    if (hub.IsDepot)
                        Islands[hub.IslandId].Depots.Add(hub);
                    else if (hub.IsSubwayStation)
                        Islands[hub.IslandId].Stations.Add(hub);
                }
            }

            // 3. Forward & Backward BFS from all Subway Depot seed states
            var fwdQueue = new Queue<int>();
            var bwdQueue = new Queue<int>();

            for (int d = 0; d < _depotFinder.SubwayDepots.Count; d++)
            {
                var depot = _depotFinder.SubwayDepots[d];
                for (int s = 0; s < depot.SeedLaneStates.Count; s++)
                {
                    int stateId = depot.SeedLaneStates[s];
                    if (stateId >= 0 && stateId < stateCount)
                    {
                        if (!StateForwardReachable[stateId])
                        {
                            StateForwardReachable[stateId] = true;
                            fwdQueue.Enqueue(stateId);
                        }
                        if (!StateBackwardReachable[stateId])
                        {
                            StateBackwardReachable[stateId] = true;
                            bwdQueue.Enqueue(stateId);
                        }
                    }
                }
            }

            while (fwdQueue.Count > 0)
            {
                int cur = fwdQueue.Dequeue();
                var outgoing = _scanner.LaneStates[cur].Outgoing;
                for (int i = 0; i < outgoing.Count; i++)
                {
                    int nxt = outgoing[i].TargetStateId;
                    if (!StateForwardReachable[nxt])
                    {
                        StateForwardReachable[nxt] = true;
                        fwdQueue.Enqueue(nxt);
                    }
                }
            }

            while (bwdQueue.Count > 0)
            {
                int cur = bwdQueue.Dequeue();
                var incoming = _scanner.LaneStates[cur].IncomingStateIds;
                for (int i = 0; i < incoming.Count; i++)
                {
                    int prev = incoming[i];
                    if (!StateBackwardReachable[prev])
                    {
                        StateBackwardReachable[prev] = true;
                        bwdQueue.Enqueue(prev);
                    }
                }
            }

            for (int s = 0; s < stateCount; s++)
            {
                if (StateForwardReachable[s] && StateBackwardReachable[s])
                {
                    StateValidRoundTrip[s] = true;
                    EdgeHasValidRoundTrip[_scanner.LaneStates[s].EdgeIndex] = true;
                }
            }

            AssignNearestHubs(stateCount);

            var summary = BuildDiagnostics();
            HealthSummary = summary;
            return summary;
        }

        private void ComputeTrackIslands()
        {
            int edgeCount = _scanner.SubwayEdges.Count;
            bool[] visited = new bool[edgeCount];
            var queue = new Queue<int>();

            for (int startIdx = 0; startIdx < edgeCount; startIdx++)
            {
                if (visited[startIdx])
                    continue;

                int islandId = Islands.Count;
                var island = new TrackIslandInfo { IslandId = islandId };
                Islands.Add(island);

                visited[startIdx] = true;
                queue.Enqueue(startIdx);

                while (queue.Count > 0)
                {
                    int idx = queue.Dequeue();
                    var rec = _scanner.SubwayEdges[idx];
                    rec.IslandId = islandId;
                    island.Edges.Add(rec);
                    if (!rec.IsBuildingOwned)
                        island.TotalLengthMeters += rec.Length;

                    VisitIncidentNode(rec.StartNode, visited, queue);
                    VisitIncidentNode(rec.EndNode, visited, queue);

                    for (int l = 0; l < rec.TrackLanes.Count; l++)
                    {
                        var tl = rec.TrackLanes[l];
                        VisitStateNeighbors(tl.ForwardStateId, visited, queue);
                        VisitStateNeighbors(tl.ReverseTwowayStateId, visited, queue);
                    }
                }
            }
        }

        private void VisitIncidentNode(Entity nodeEnt, bool[] visited, Queue<int> queue)
        {
            if (nodeEnt == Entity.Null || !_scanner.NodeToEdges.TryGetValue(nodeEnt, out var list))
                return;

            for (int i = 0; i < list.Count; i++)
            {
                int nIdx = list[i].EdgeIndex;
                if (!visited[nIdx])
                {
                    visited[nIdx] = true;
                    queue.Enqueue(nIdx);
                }
            }
        }

        private void VisitStateNeighbors(int stateId, bool[] visited, Queue<int> queue)
        {
            if (stateId < 0)
                return;

            var st = _scanner.LaneStates[stateId];
            for (int i = 0; i < st.Outgoing.Count; i++)
            {
                int eIdx = _scanner.LaneStates[st.Outgoing[i].TargetStateId].EdgeIndex;
                if (!visited[eIdx])
                {
                    visited[eIdx] = true;
                    queue.Enqueue(eIdx);
                }
            }
            for (int i = 0; i < st.IncomingStateIds.Count; i++)
            {
                int eIdx = _scanner.LaneStates[st.IncomingStateIds[i]].EdgeIndex;
                if (!visited[eIdx])
                {
                    visited[eIdx] = true;
                    queue.Enqueue(eIdx);
                }
            }
        }

        private void AssignNearestHubs(int stateCount)
        {
            var hubs = new List<SubwayHubInfo>(_depotFinder.SubwayStations.Count + _depotFinder.SubwayDepots.Count);
            hubs.AddRange(_depotFinder.SubwayStations);
            hubs.AddRange(_depotFinder.SubwayDepots);

            if (hubs.Count == 0 || stateCount == 0)
                return;

            float[] bestStateCost = new float[stateCount];
            Entity[] bestStateHub = new Entity[stateCount];
            for (int i = 0; i < stateCount; i++)
                bestStateCost[i] = float.MaxValue;

            var open = new Queue<int>();
            for (int h = 0; h < hubs.Count; h++)
            {
                var hub = hubs[h];
                for (int s = 0; s < hub.SeedLaneStates.Count; s++)
                {
                    int stId = hub.SeedLaneStates[s];
                    if (stId < 0 || stId >= stateCount || !StateValidRoundTrip[stId])
                        continue;

                    float initialCost = hub.IsSubwayStation ? 0f : 50f;
                    if (initialCost < bestStateCost[stId])
                    {
                        bestStateCost[stId] = initialCost;
                        bestStateHub[stId] = hub.HubEntity;
                        open.Enqueue(stId);
                    }
                }
            }

            while (open.Count > 0)
            {
                int cur = open.Dequeue();
                var curState = _scanner.LaneStates[cur];
                float curCost = bestStateCost[cur] + curState.Length;
                Entity curHub = bestStateHub[cur];

                for (int i = 0; i < curState.Outgoing.Count; i++)
                {
                    var trans = curState.Outgoing[i];
                    int nxt = trans.TargetStateId;
                    if (!StateValidRoundTrip[nxt])
                        continue;

                    float nxtCost = curCost + trans.TransitionCost;
                    if (nxtCost < bestStateCost[nxt])
                    {
                        bestStateCost[nxt] = nxtCost;
                        bestStateHub[nxt] = curHub;
                        open.Enqueue(nxt);
                    }
                }
            }

            for (int s = 0; s < stateCount; s++)
            {
                if (bestStateHub[s] == Entity.Null)
                    continue;
                Entity edgeEnt = _scanner.LaneStates[s].EdgeEntity;
                if (!EdgeDistanceToHub.TryGetValue(edgeEnt, out float prevDist) || bestStateCost[s] < prevDist)
                {
                    EdgeDistanceToHub[edgeEnt] = bestStateCost[s];
                    EdgeToNearestHub[edgeEnt] = bestStateHub[s];
                }
            }
        }

        private NetworkHealthSummary BuildDiagnostics()
        {
            var summary = new NetworkHealthSummary
            {
                TrackEdgeCount = _scanner.SubwayEdges.Count,
                TunnelEdgeCount = _scanner.TunnelEdgeCount,
                SurfaceElevatedEdgeCount = _scanner.SurfaceElevatedEdgeCount,
                IslandCount = Islands.Count,
                SubwayDepotCount = _depotFinder.SubwayDepots.Count,
                SubwayStationCount = _depotFinder.SubwayStations.Count,
                PlatformCount = _depotFinder.AllSubwayStops.Count
            };

            // 1. Disconnected Track Islands (without any Subway Yard)
            int disconnectedIslandDisplayNum = 0;
            for (int i = 0; i < Islands.Count; i++)
            {
                var island = Islands[i];
                bool hasPublicOrStationTrack = island.Edges.Count > 0;
                if (!hasPublicOrStationTrack)
                    continue;

                SubwayEdgeRecord repEdge = island.Edges[0];
                for (int e = 0; e < island.Edges.Count; e++)
                {
                    if (!island.Edges[e].IsBuildingOwned)
                    {
                        repEdge = island.Edges[e];
                        break;
                    }
                }

                if (island.HasDepot)
                {
                    summary.ReachableIslandCount++;
                }
                else
                {
                    summary.DisconnectedIslandCount++;
                    disconnectedIslandDisplayNum++;
                    float km = math.max(0.01f, island.TotalLengthMeters / 1000f);
                    summary.Diagnostics.Add(new NetworkDiagnosticItem
                    {
                        Kind = "DisconnectedIsland",
                        EdgeEntityIndex = repEdge.EdgeEntity.Index,
                        X = repEdge.MidPos.x,
                        Y = repEdge.MidPos.y,
                        Z = repEdge.MidPos.z,
                        LengthMeters = island.TotalLengthMeters,
                        Title = ModLocalization.Format("AutoSubwayLines.Status.DiagIslandTitle", "Disconnected Metro Network #{0}", disconnectedIslandDisplayNum),
                        Detail = ModLocalization.Format("AutoSubwayLines.Status.DiagIslandDetail", "{0} track segments ({1} km, {2} stations) have no reachable Subway Yard.", island.Edges.Count, km.ToString("0.00"), island.Stations.Count)
                    });
                }
            }

            // 2. Unreachable Subway Stations (on depot island, yet none of their platform tracks support a valid round-trip)
            for (int s = 0; s < _depotFinder.SubwayStations.Count; s++)
            {
                var st = _depotFinder.SubwayStations[s];
                bool hasValidState = false;
                for (int k = 0; k < st.SeedLaneStates.Count; k++)
                {
                    int stId = st.SeedLaneStates[k];
                    if (stId >= 0 && stId < StateValidRoundTrip.Length && StateValidRoundTrip[stId])
                    {
                        hasValidState = true;
                        break;
                    }
                }

                if (!hasValidState && st.IslandId >= 0 && st.IslandId < Islands.Count && Islands[st.IslandId].HasDepot)
                {
                    summary.UnreachableStationCount++;
                    summary.Diagnostics.Add(new NetworkDiagnosticItem
                    {
                        Kind = "UnreachableStation",
                        EdgeEntityIndex = st.HubEntity.Index,
                        X = st.Position.x,
                        Y = st.Position.y,
                        Z = st.Position.z,
                        LengthMeters = 0f,
                        Title = ModLocalization.Translate("AutoSubwayLines.Status.DiagStationTitle", "Unreachable Subway Station"),
                        Detail = ModLocalization.Translate("AutoSubwayLines.Status.DiagStationDetail", "Station connects to a track network with a Subway Yard, but trains cannot reach & return from its platforms (check crossovers/loops/direction).")
                    });
                }
            }

            // 3. Double-track dead-end stubs on depot islands
            var stubVisited = new HashSet<int>();
            for (int i = 0; i < _scanner.SubwayEdges.Count; i++)
            {
                var rec = _scanner.SubwayEdges[i];
                if (rec.IsBuildingOwned || rec.IslandId < 0 || !Islands[rec.IslandId].HasDepot)
                    continue;

                if (EdgeHasValidRoundTrip[i])
                {
                    if (rec.HasTwowayLane && (IsPhysicalDeadEnd(rec.StartNode) || IsPhysicalDeadEnd(rec.EndNode)))
                        summary.TwowayTerminusCount++;

                    continue;
                }

                DeadEndStubEdgeIndices.Add(i);
                if (stubVisited.Contains(i))
                    continue;

                var branchEdges = new List<SubwayEdgeRecord>();
                var q = new Queue<SubwayEdgeRecord>();
                stubVisited.Add(i);
                q.Enqueue(rec);

                float branchLength = 0f;
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    branchEdges.Add(cur);
                    branchLength += cur.Length;

                    CollectStubNeighbors(cur.StartNode, stubVisited, q);
                    CollectStubNeighbors(cur.EndNode, stubVisited, q);
                }

                if (branchLength < 20f)
                    continue;

                SubwayEdgeRecord tipEdge = branchEdges[0];
                float3 tipPos = tipEdge.MidPos;
                for (int b = 0; b < branchEdges.Count; b++)
                {
                    var be = branchEdges[b];
                    if (IsPhysicalDeadEnd(be.EndNode))
                    {
                        tipEdge = be;
                        tipPos = be.EndPos;
                        break;
                    }
                    if (IsPhysicalDeadEnd(be.StartNode))
                    {
                        tipEdge = be;
                        tipPos = be.StartPos;
                        break;
                    }
                }

                summary.DeadEndStubCount++;
                summary.Diagnostics.Add(new NetworkDiagnosticItem
                {
                    Kind = "DeadEndStub",
                    EdgeEntityIndex = tipEdge.EdgeEntity.Index,
                    X = tipPos.x,
                    Y = tipPos.y,
                    Z = tipPos.z,
                    LengthMeters = branchLength,
                    Title = ModLocalization.Translate("AutoSubwayLines.Status.DiagStubTitle", "Dead-End Double-Track Stub"),
                    Detail = ModLocalization.Format("AutoSubwayLines.Status.DiagStubDetail", "{0}m double-track tunnel/track stub cannot reverse without a crossover, loop, or terminal station.", (int)math.round(branchLength))
                });
            }

            // 4. Count loop-capable edges
            for (int e = 0; e < _scanner.SubwayEdges.Count; e++)
            {
                if (!EdgeHasValidRoundTrip[e] || _scanner.SubwayEdges[e].IsBuildingOwned || _scanner.SubwayEdges[e].HasTwowayLane)
                    continue;
                if (!_scanner.SubwayEdges[e].HasForwardLane || !_scanner.SubwayEdges[e].HasBackwardLane)
                    summary.TurningLoopCount++;
            }
            summary.TurningLoopCount = math.max(0, summary.TurningLoopCount / 2);

            summary.CanPlan = summary.TrackEdgeCount > 0 && summary.SubwayDepotCount > 0 && summary.ReachableIslandCount > 0 && summary.SubwayStationCount >= 2;
            if (summary.TrackEdgeCount == 0)
            {
                summary.PrimaryWarning = ModLocalization.Translate("AutoSubwayLines.Status.NoTracks",
                    "No existing subway tracks found. Build Subway Stations, a Subway Yard, and connecting tracks first.");
            }
            else if (summary.SubwayDepotCount == 0)
            {
                summary.PrimaryWarning = ModLocalization.Translate("AutoSubwayLines.Status.NoDepot",
                    "No Subway Yard found! Build at least one Subway Yard connected to your subway track network.");
            }
            else if (summary.SubwayStationCount < 2)
            {
                summary.PrimaryWarning = ModLocalization.Translate("AutoSubwayLines.Status.FewStations",
                    "At least 2 Subway Stations are required to plan metro lines.");
            }
            else if (summary.ReachableIslandCount == 0)
            {
                summary.PrimaryWarning = ModLocalization.Format("AutoSubwayLines.Status.NoDepotConnection",
                    "Subway tracks exist ({0} separate area(s)), but none are connected to a Subway Yard.", summary.IslandCount);
            }

            return summary;
        }

        private void CollectStubNeighbors(Entity nodeEnt, HashSet<int> visited, Queue<SubwayEdgeRecord> queue)
        {
            if (nodeEnt == Entity.Null || !_scanner.NodeToEdges.TryGetValue(nodeEnt, out var list))
                return;

            for (int i = 0; i < list.Count; i++)
            {
                var nRec = list[i];
                if (nRec.IsBuildingOwned || EdgeHasValidRoundTrip[nRec.EdgeIndex])
                    continue;
                if (visited.Add(nRec.EdgeIndex))
                    queue.Enqueue(nRec);
            }
        }

        private bool IsPhysicalDeadEnd(Entity nodeEnt)
        {
            return nodeEnt != Entity.Null &&
                   _scanner.NodeToEdges.TryGetValue(nodeEnt, out var list) &&
                   list.Count <= 1;
        }
    }
}
