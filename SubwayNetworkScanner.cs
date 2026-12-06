using System.Collections.Generic;
using Colossal.Logging;
using Colossal.Mathematics;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoSubwayLines
{
    public struct DirectedLaneTransition
    {
        public int TargetStateId;
        public float TransitionCost;
        public bool IsReversalAtTerminus;
    }

    public class DirectedLaneState
    {
        public int StateId;
        public Entity LaneEntity;
        public Entity EdgeEntity;
        public int EdgeIndex;
        public PathNode EntryNodeKey;
        public PathNode ExitNodeKey;
        public float3 EntryPos;
        public float3 MidPos;
        public float3 ExitPos;
        public float Length;
        public bool IsForwardAlongEdge;
        public bool IsReverseOnTwoway;
        public bool IsTwoway;
        public bool IsStationLane;
        public bool IsBuildingOwned;
        public bool IsRestrictedTrack;
        public int OppositeTwowayStateId = -1;
        public List<DirectedLaneTransition> Outgoing = new List<DirectedLaneTransition>();
        public List<int> IncomingStateIds = new List<int>();
    }

    public class SubwayEdgeLaneInfo
    {
        public Entity LaneEntity;
        public PathNode StartKey;
        public PathNode EndKey;
        public float3 StartPos;
        public float3 MidPos;
        public float3 EndPos;
        public float Length;
        public float2 EdgeDelta;
        public bool IsTwoway;
        public bool IsStationLane;
        public bool IsRestrictedTrack;
        public bool TraversesEdgeForward;
        public int ForwardStateId = -1;
        public int ReverseTwowayStateId = -1;
    }

    public class SubwayEdgeRecord
    {
        public int EdgeIndex;
        public Entity EdgeEntity;
        public Entity StartNode;
        public Entity EndNode;
        public float3 StartPos;
        public float3 MidPos;
        public float3 EndPos;
        public float3 TangentMid;
        public float Length;
        public bool IsDedicatedSubwayTrack;
        public bool IsBuildingOwned;
        public bool IsTunnel;
        public bool HasTwowayLane;
        public bool HasForwardLane;
        public bool HasBackwardLane;
        public int IslandId = -1;
        public List<SubwayEdgeLaneInfo> TrackLanes = new List<SubwayEdgeLaneInfo>();
    }

    public partial class SubwayNetworkScanner : GameSystemBase
    {
        private static readonly ILog log = LogManager.GetLogger($"{nameof(AutoSubwayLines)}.{nameof(SubwayNetworkScanner)}");

        private EntityQuery _edgeQuery;
        private EntityQuery _nodeQuery;
        private int _frameThrottleCounter = 0;
        private bool _hasScannedOnce = false;

        public List<SubwayEdgeRecord> SubwayEdges { get; } = new List<SubwayEdgeRecord>();
        public Dictionary<Entity, SubwayEdgeRecord> EdgeLookup { get; } = new Dictionary<Entity, SubwayEdgeRecord>();
        public List<DirectedLaneState> LaneStates { get; } = new List<DirectedLaneState>();
        public Dictionary<Entity, List<int>> LaneEntityToStates { get; } = new Dictionary<Entity, List<int>>();
        public Dictionary<PathNode, List<int>> EntryKeyToStates { get; } = new Dictionary<PathNode, List<int>>();
        public Dictionary<PathNode, List<int>> ExitKeyToStates { get; } = new Dictionary<PathNode, List<int>>();
        public Dictionary<Entity, List<SubwayEdgeRecord>> NodeToEdges { get; } = new Dictionary<Entity, List<SubwayEdgeRecord>>();

        public int TunnelEdgeCount { get; private set; }
        public int SurfaceElevatedEdgeCount { get; private set; }
        public int ScanRevision { get; private set; }

        protected override void OnCreate()
        {
            base.OnCreate();

            _edgeQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Net.Edge>(),
                    ComponentType.ReadOnly<Curve>(),
                    ComponentType.ReadOnly<Game.Net.SubLane>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Net.OutsideConnection>()
                }
            });

            _nodeQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Net.Node>(),
                    ComponentType.ReadOnly<Game.Net.SubLane>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Net.OutsideConnection>()
                }
            });
        }

        protected override void OnUpdate()
        {
            if (!_hasScannedOnce)
            {
                if (++_frameThrottleCounter >= 45)
                {
                    _frameThrottleCounter = 0;
                    ScanNow();
                }
            }
        }

        public void MarkDirty()
        {
            _hasScannedOnce = false;
            _frameThrottleCounter = 45;
        }

        public void ScanNow()
        {
            SubwayEdges.Clear();
            EdgeLookup.Clear();
            LaneStates.Clear();
            LaneEntityToStates.Clear();
            EntryKeyToStates.Clear();
            ExitKeyToStates.Clear();
            NodeToEdges.Clear();
            TunnelEdgeCount = 0;
            SurfaceElevatedEdgeCount = 0;

            using var edgeEntities = _edgeQuery.ToEntityArray(Allocator.Temp);
            using var nodeEntities = _nodeQuery.ToEntityArray(Allocator.Temp);

            for (int i = 0; i < edgeEntities.Length; i++)
            {
                Entity edgeEntity = edgeEntities[i];
                if (!EntityManager.HasBuffer<Game.Net.SubLane>(edgeEntity))
                    continue;

                var subLanes = EntityManager.GetBuffer<Game.Net.SubLane>(edgeEntity);
                List<SubwayEdgeLaneInfo> subwayLanes = null;

                for (int l = 0; l < subLanes.Length; l++)
                {
                    Entity laneEnt = subLanes[l].m_SubLane;
                    if (laneEnt == Entity.Null || !EntityManager.Exists(laneEnt))
                        continue;

                    if (!IsValidSubwayTrackLane(laneEnt, out var trackLane, out var laneComp, out var laneCurve))
                        continue;

                    if (EntityManager.HasComponent<MasterLane>(laneEnt))
                        continue;

                    float2 edgeDelta = new float2(0f, 1f);
                    if (EntityManager.HasComponent<EdgeLane>(laneEnt))
                        edgeDelta = EntityManager.GetComponentData<EdgeLane>(laneEnt).m_EdgeDelta;

                    subwayLanes ??= new List<SubwayEdgeLaneInfo>(4);
                    subwayLanes.Add(new SubwayEdgeLaneInfo
                    {
                        LaneEntity = laneEnt,
                        StartKey = laneComp.m_StartNode.StripCurvePos(),
                        EndKey = laneComp.m_EndNode.StripCurvePos(),
                        StartPos = laneCurve.m_Bezier.a,
                        MidPos = MathUtils.Position(laneCurve.m_Bezier, 0.5f),
                        EndPos = laneCurve.m_Bezier.d,
                        Length = math.max(0.5f, laneCurve.m_Length),
                        EdgeDelta = edgeDelta,
                        IsTwoway = (trackLane.m_Flags & TrackLaneFlags.Twoway) != 0,
                        IsStationLane = (trackLane.m_Flags & TrackLaneFlags.Station) != 0,
                        IsRestrictedTrack = trackLane.m_AccessRestriction != Entity.Null,
                        TraversesEdgeForward = edgeDelta.x <= edgeDelta.y
                    });
                }

                if (subwayLanes == null || subwayLanes.Count == 0)
                    continue;

                var edgeComp = EntityManager.GetComponentData<Game.Net.Edge>(edgeEntity);
                var curveComp = EntityManager.GetComponentData<Curve>(edgeEntity);

                bool isDedicated = EntityManager.HasComponent<SubwayTrack>(edgeEntity);
                bool isBuildingOwned = IsOwnedByBuilding(edgeEntity);
                bool isTunnel = IsTunnelEdge(edgeEntity);

                bool hasTwoway = false;
                bool hasFwd = false;
                bool hasBwd = false;

                int edgeIndex = SubwayEdges.Count;
                for (int t = 0; t < subwayLanes.Count; t++)
                {
                    var tl = subwayLanes[t];
                    if (tl.IsTwoway)
                    {
                        hasTwoway = true;
                        hasFwd = true;
                        hasBwd = true;
                    }
                    else if (tl.TraversesEdgeForward)
                    {
                        hasFwd = true;
                    }
                    else
                    {
                        hasBwd = true;
                    }

                    int fwdId = AddLaneState(
                        tl.LaneEntity,
                        edgeEntity,
                        edgeIndex,
                        tl.StartKey,
                        tl.EndKey,
                        tl.StartPos,
                        tl.MidPos,
                        tl.EndPos,
                        tl.Length,
                        tl.TraversesEdgeForward,
                        isReverseOnTwoway: false,
                        tl.IsTwoway,
                        tl.IsStationLane,
                        isBuildingOwned,
                        tl.IsRestrictedTrack);
                    tl.ForwardStateId = fwdId;

                    if (tl.IsTwoway)
                    {
                        int revId = AddLaneState(
                            tl.LaneEntity,
                            edgeEntity,
                            edgeIndex,
                            tl.EndKey,
                            tl.StartKey,
                            tl.EndPos,
                            tl.MidPos,
                            tl.StartPos,
                            tl.Length,
                            !tl.TraversesEdgeForward,
                            isReverseOnTwoway: true,
                            isTwoway: true,
                            tl.IsStationLane,
                            isBuildingOwned,
                            tl.IsRestrictedTrack);
                        tl.ReverseTwowayStateId = revId;

                        LaneStates[fwdId].OppositeTwowayStateId = revId;
                        LaneStates[revId].OppositeTwowayStateId = fwdId;
                    }
                }

                float3 midPos = MathUtils.Position(curveComp.m_Bezier, 0.5f);
                float3 tanMid = math.normalizesafe(MathUtils.Tangent(curveComp.m_Bezier, 0.5f), new float3(0f, 0f, 1f));

                var record = new SubwayEdgeRecord
                {
                    EdgeIndex = edgeIndex,
                    EdgeEntity = edgeEntity,
                    StartNode = edgeComp.m_Start,
                    EndNode = edgeComp.m_End,
                    StartPos = curveComp.m_Bezier.a,
                    MidPos = midPos,
                    EndPos = curveComp.m_Bezier.d,
                    TangentMid = tanMid,
                    Length = math.max(0.5f, curveComp.m_Length),
                    IsDedicatedSubwayTrack = isDedicated,
                    IsBuildingOwned = isBuildingOwned,
                    IsTunnel = isTunnel,
                    HasTwowayLane = hasTwoway,
                    HasForwardLane = hasFwd,
                    HasBackwardLane = hasBwd,
                    TrackLanes = subwayLanes
                };

                SubwayEdges.Add(record);
                EdgeLookup[edgeEntity] = record;

                AddNodeEdgeLink(edgeComp.m_Start, record);
                AddNodeEdgeLink(edgeComp.m_End, record);

                if (!isBuildingOwned)
                {
                    if (isTunnel) TunnelEdgeCount++;
                    else SurfaceElevatedEdgeCount++;
                }
            }

            // Link internal multi-segment lanes on the same edge
            for (int i = 0; i < LaneStates.Count; i++)
            {
                var src = LaneStates[i];
                if (EntryKeyToStates.TryGetValue(src.ExitNodeKey, out var sameKeyTargets))
                {
                    for (int k = 0; k < sameKeyTargets.Count; k++)
                    {
                        int dstId = sameKeyTargets[k];
                        if (dstId == i || dstId == src.OppositeTwowayStateId)
                            continue;
                        var dst = LaneStates[dstId];
                        if (dst.EdgeEntity == src.EdgeEntity)
                        {
                            AddTransition(src, dstId, 0.1f, isReversal: false);
                        }
                    }
                }
            }

            // Link directed lane states across junction nodes
            BuildJunctionLaneTransitions(nodeEntities);

            // Allow reversing along Twoway station tracks or public Twoway termini
            for (int i = 0; i < LaneStates.Count; i++)
            {
                var state = LaneStates[i];
                if (state.IsTwoway && state.OppositeTwowayStateId >= 0 && (state.IsStationLane || !state.IsBuildingOwned))
                {
                    AddTransition(state, state.OppositeTwowayStateId, 2.0f, isReversal: true);
                }
            }

            _hasScannedOnce = true;
            ScanRevision++;
            log.Info($"Subway scan complete: {SubwayEdges.Count} track edges ({TunnelEdgeCount} underground, {SurfaceElevatedEdgeCount} surface/elevated), {LaneStates.Count} directed lane states.");
        }

        private void BuildJunctionLaneTransitions(NativeArray<Entity> nodeEntities)
        {
            var nodeArcs = new Dictionary<PathNode, List<(PathNode targetKey, float cost)>>();

            void AddNodeArc(PathNode fromKey, PathNode toKey, float cost)
            {
                if (!nodeArcs.TryGetValue(fromKey, out var list))
                {
                    list = new List<(PathNode, float)>(2);
                    nodeArcs[fromKey] = list;
                }
                list.Add((toKey, cost));
            }

            for (int n = 0; n < nodeEntities.Length; n++)
            {
                Entity nodeEnt = nodeEntities[n];
                if (!EntityManager.HasBuffer<Game.Net.SubLane>(nodeEnt))
                    continue;

                nodeArcs.Clear();
                var subLanes = EntityManager.GetBuffer<Game.Net.SubLane>(nodeEnt);

                for (int l = 0; l < subLanes.Length; l++)
                {
                    Entity laneEnt = subLanes[l].m_SubLane;
                    if (laneEnt == Entity.Null || !EntityManager.Exists(laneEnt))
                        continue;
                    if (!EntityManager.HasComponent<Game.Net.Lane>(laneEnt) || EntityManager.HasComponent<MasterLane>(laneEnt))
                        continue;

                    var laneComp = EntityManager.GetComponentData<Game.Net.Lane>(laneEnt);
                    float length = EntityManager.HasComponent<Curve>(laneEnt)
                        ? math.max(0.25f, EntityManager.GetComponentData<Curve>(laneEnt).m_Length)
                        : 1.0f;

                    bool isSubwayNodeLane = false;
                    bool isTwoway = false;

                    if (EntityManager.HasComponent<Game.Net.TrackLane>(laneEnt) && EntityManager.HasComponent<PrefabRef>(laneEnt))
                    {
                        var prefab = EntityManager.GetComponentData<PrefabRef>(laneEnt).m_Prefab;
                        if (EntityManager.HasComponent<TrackLaneData>(prefab) &&
                            (EntityManager.GetComponentData<TrackLaneData>(prefab).m_TrackTypes & TrackTypes.Subway) != 0)
                        {
                            isSubwayNodeLane = true;
                            isTwoway = (EntityManager.GetComponentData<Game.Net.TrackLane>(laneEnt).m_Flags & TrackLaneFlags.Twoway) != 0;
                        }
                    }
                    else if (EntityManager.HasComponent<Game.Net.ConnectionLane>(laneEnt))
                    {
                        var conn = EntityManager.GetComponentData<Game.Net.ConnectionLane>(laneEnt);
                        if ((conn.m_Flags & ConnectionLaneFlags.Track) != 0 && (conn.m_TrackTypes & TrackTypes.Subway) != 0)
                        {
                            isSubwayNodeLane = true;
                            isTwoway = true;
                        }
                    }

                    if (!isSubwayNodeLane)
                        continue;

                    var sKey = laneComp.m_StartNode.StripCurvePos();
                    var eKey = laneComp.m_EndNode.StripCurvePos();
                    AddNodeArc(sKey, eKey, length);
                    if (isTwoway)
                        AddNodeArc(eKey, sKey, length);
                }

                if (nodeArcs.Count == 0 && !NodeToEdges.ContainsKey(nodeEnt))
                    continue;

                if (!NodeToEdges.TryGetValue(nodeEnt, out var incidentEdges))
                    continue;

                var exitingAtNode = new List<int>(8);
                var enteringAtNode = new Dictionary<PathNode, List<int>>();

                for (int e = 0; e < incidentEdges.Count; e++)
                {
                    var rec = incidentEdges[e];
                    for (int t = 0; t < rec.TrackLanes.Count; t++)
                    {
                        var tl = rec.TrackLanes[t];
                        TryCollectNodeBoundaryState(tl.ForwardStateId, nodeEnt, rec, exitingAtNode, enteringAtNode);
                        if (tl.ReverseTwowayStateId >= 0)
                            TryCollectNodeBoundaryState(tl.ReverseTwowayStateId, nodeEnt, rec, exitingAtNode, enteringAtNode);
                    }
                }

                if (exitingAtNode.Count == 0 || enteringAtNode.Count == 0)
                    continue;

                var distMap = new Dictionary<PathNode, float>();
                var queue = new Queue<PathNode>();

                for (int s = 0; s < exitingAtNode.Count; s++)
                {
                    int srcId = exitingAtNode[s];
                    var srcState = LaneStates[srcId];

                    if (enteringAtNode.TryGetValue(srcState.ExitNodeKey, out var directTargets))
                    {
                        for (int d = 0; d < directTargets.Count; d++)
                        {
                            int dstId = directTargets[d];
                            if (dstId != srcId && dstId != srcState.OppositeTwowayStateId && LaneStates[dstId].EdgeEntity != srcState.EdgeEntity)
                                AddTransition(srcState, dstId, 0.25f, isReversal: false);
                        }
                    }

                    if (!nodeArcs.ContainsKey(srcState.ExitNodeKey))
                        continue;

                    distMap.Clear();
                    queue.Clear();
                    distMap[srcState.ExitNodeKey] = 0f;
                    queue.Enqueue(srcState.ExitNodeKey);

                    int safety = 0;
                    while (queue.Count > 0 && safety++ < 64)
                    {
                        var cur = queue.Dequeue();
                        float curCost = distMap[cur];

                        if (!nodeArcs.TryGetValue(cur, out var outs))
                            continue;

                        for (int o = 0; o < outs.Count; o++)
                        {
                            var next = outs[o];
                            float nextCost = curCost + next.cost;

                            if (enteringAtNode.TryGetValue(next.targetKey, out var matchedEntryStates))
                            {
                                for (int m = 0; m < matchedEntryStates.Count; m++)
                                {
                                    int dstId = matchedEntryStates[m];
                                    if (dstId == srcId || dstId == srcState.OppositeTwowayStateId)
                                        continue;

                                    var dstState = LaneStates[dstId];
                                    if (dstState.EdgeEntity == srcState.EdgeEntity)
                                        continue;

                                    AddTransition(srcState, dstId, nextCost, isReversal: false);
                                }
                            }

                            if (!distMap.TryGetValue(next.targetKey, out float prevBest) || nextCost < prevBest)
                            {
                                distMap[next.targetKey] = nextCost;
                                queue.Enqueue(next.targetKey);
                            }
                        }
                    }
                }
            }
        }

        private void TryCollectNodeBoundaryState(
            int stateId,
            Entity nodeEnt,
            SubwayEdgeRecord edgeRec,
            List<int> exitingAtNode,
            Dictionary<PathNode, List<int>> enteringAtNode)
        {
            if (stateId < 0)
                return;

            var state = LaneStates[stateId];
            float3 nodePos = EntityManager.HasComponent<Game.Net.Node>(nodeEnt)
                ? EntityManager.GetComponentData<Game.Net.Node>(nodeEnt).m_Position
                : (edgeRec.StartNode == nodeEnt ? edgeRec.StartPos : edgeRec.EndPos);

            float dEntry = math.distancesq(state.EntryPos, nodePos);
            float dExit = math.distancesq(state.ExitPos, nodePos);
            bool atStart = edgeRec.StartNode == nodeEnt;
            bool atEnd = edgeRec.EndNode == nodeEnt;

            bool isExitingHere = (state.IsForwardAlongEdge && atEnd) || (!state.IsForwardAlongEdge && atStart) || (atStart && atEnd && dExit <= dEntry);
            bool isEnteringHere = (state.IsForwardAlongEdge && atStart) || (!state.IsForwardAlongEdge && atEnd) || (atStart && atEnd && dEntry < dExit);

            if (isExitingHere)
                exitingAtNode.Add(stateId);

            if (isEnteringHere)
            {
                if (!enteringAtNode.TryGetValue(state.EntryNodeKey, out var list))
                {
                    list = new List<int>(2);
                    enteringAtNode[state.EntryNodeKey] = list;
                }
                list.Add(stateId);
            }
        }

        private int AddLaneState(
            Entity laneEntity,
            Entity edgeEntity,
            int edgeIndex,
            PathNode entryKey,
            PathNode exitKey,
            float3 entryPos,
            float3 midPos,
            float3 exitPos,
            float length,
            bool isForwardAlongEdge,
            bool isReverseOnTwoway,
            bool isTwoway,
            bool isStationLane,
            bool isBuildingOwned,
            bool isRestrictedTrack)
        {
            int id = LaneStates.Count;
            var state = new DirectedLaneState
            {
                StateId = id,
                LaneEntity = laneEntity,
                EdgeEntity = edgeEntity,
                EdgeIndex = edgeIndex,
                EntryNodeKey = entryKey,
                ExitNodeKey = exitKey,
                EntryPos = entryPos,
                MidPos = midPos,
                ExitPos = exitPos,
                Length = length,
                IsForwardAlongEdge = isForwardAlongEdge,
                IsReverseOnTwoway = isReverseOnTwoway,
                IsTwoway = isTwoway,
                IsStationLane = isStationLane,
                IsBuildingOwned = isBuildingOwned,
                IsRestrictedTrack = isRestrictedTrack
            };
            LaneStates.Add(state);

            if (!LaneEntityToStates.TryGetValue(laneEntity, out var laneList))
            {
                laneList = new List<int>(2);
                LaneEntityToStates[laneEntity] = laneList;
            }
            laneList.Add(id);

            if (!EntryKeyToStates.TryGetValue(entryKey, out var entryList))
            {
                entryList = new List<int>(2);
                EntryKeyToStates[entryKey] = entryList;
            }
            entryList.Add(id);

            if (!ExitKeyToStates.TryGetValue(exitKey, out var exitList))
            {
                exitList = new List<int>(2);
                ExitKeyToStates[exitKey] = exitList;
            }
            exitList.Add(id);

            return id;
        }

        private void AddTransition(DirectedLaneState src, int dstId, float cost, bool isReversal)
        {
            for (int i = 0; i < src.Outgoing.Count; i++)
            {
                if (src.Outgoing[i].TargetStateId == dstId && src.Outgoing[i].IsReversalAtTerminus == isReversal)
                {
                    if (cost < src.Outgoing[i].TransitionCost)
                    {
                        var existing = src.Outgoing[i];
                        existing.TransitionCost = cost;
                        src.Outgoing[i] = existing;
                    }
                    return;
                }
            }

            src.Outgoing.Add(new DirectedLaneTransition
            {
                TargetStateId = dstId,
                TransitionCost = cost,
                IsReversalAtTerminus = isReversal
            });
            LaneStates[dstId].IncomingStateIds.Add(src.StateId);
        }

        private void AddNodeEdgeLink(Entity nodeEnt, SubwayEdgeRecord rec)
        {
            if (nodeEnt == Entity.Null)
                return;

            if (!NodeToEdges.TryGetValue(nodeEnt, out var list))
            {
                list = new List<SubwayEdgeRecord>(4);
                NodeToEdges[nodeEnt] = list;
            }
            if (!list.Contains(rec))
                list.Add(rec);
        }

        private bool IsValidSubwayTrackLane(Entity laneEnt, out Game.Net.TrackLane trackLane, out Game.Net.Lane laneComp, out Curve curveComp)
        {
            trackLane = default;
            laneComp = default;
            curveComp = default;

            if (!EntityManager.HasComponent<Game.Net.TrackLane>(laneEnt) ||
                !EntityManager.HasComponent<Game.Net.Lane>(laneEnt) ||
                !EntityManager.HasComponent<Curve>(laneEnt) ||
                !EntityManager.HasComponent<PrefabRef>(laneEnt))
            {
                return false;
            }

            Entity prefab = EntityManager.GetComponentData<PrefabRef>(laneEnt).m_Prefab;
            if (prefab == Entity.Null || !EntityManager.HasComponent<TrackLaneData>(prefab))
                return false;

            var trackData = EntityManager.GetComponentData<TrackLaneData>(prefab);
            if ((trackData.m_TrackTypes & TrackTypes.Subway) == 0)
                return false;

            trackLane = EntityManager.GetComponentData<Game.Net.TrackLane>(laneEnt);
            laneComp = EntityManager.GetComponentData<Game.Net.Lane>(laneEnt);
            curveComp = EntityManager.GetComponentData<Curve>(laneEnt);
            return true;
        }

        private bool IsOwnedByBuilding(Entity entity)
        {
            Entity cur = entity;
            int safety = 0;
            while (safety++ < 8 && EntityManager.HasComponent<Owner>(cur))
            {
                Entity parent = EntityManager.GetComponentData<Owner>(cur).m_Owner;
                if (parent == Entity.Null || !EntityManager.Exists(parent))
                    break;
                if (EntityManager.HasComponent<Building>(parent))
                    return true;
                cur = parent;
            }
            return false;
        }

        private bool IsTunnelEdge(Entity edgeEntity)
        {
            if (EntityManager.HasComponent<Game.Net.Elevation>(edgeEntity))
            {
                var elev = EntityManager.GetComponentData<Game.Net.Elevation>(edgeEntity).m_Elevation;
                if (elev.x < -0.5f || elev.y < -0.5f)
                    return true;
            }

            if (EntityManager.HasComponent<Composition>(edgeEntity))
            {
                Entity compEnt = EntityManager.GetComponentData<Composition>(edgeEntity).m_Edge;
                if (compEnt != Entity.Null && EntityManager.Exists(compEnt) && EntityManager.HasComponent<NetCompositionData>(compEnt))
                {
                    var compData = EntityManager.GetComponentData<NetCompositionData>(compEnt);
                    if ((compData.m_Flags.m_General & CompositionFlags.General.Tunnel) != 0)
                        return true;
                }
            }

            return false;
        }
    }
}
