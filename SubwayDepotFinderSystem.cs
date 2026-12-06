using System.Collections.Generic;
using Colossal.Logging;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Routes;
using Game.Tools;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoSubwayLines
{
    public class SubwayHubInfo
    {
        public Entity HubEntity;
        public float3 Position;
        public bool IsDepot;
        public bool IsSubwayStation;
        public bool IsInterchangeHub;
        public EnergyTypes SupportedEnergy;
        public int IslandId = -1;
        public List<Entity> SeedEdges = new List<Entity>();
        public List<int> SeedLaneStates = new List<int>();
        public List<Entity> PlatformStopEntities = new List<Entity>();
    }

    public partial class SubwayDepotFinderSystem : GameSystemBase
    {
        private static readonly ILog log = LogManager.GetLogger($"{nameof(AutoSubwayLines)}.{nameof(SubwayDepotFinderSystem)}");

        private EntityQuery _depotQuery;
        private EntityQuery _stationQuery;
        private EntityQuery _publicStationQuery;
        private EntityQuery _subwayStopQuery;
        private SubwayNetworkScanner _scanner;

        public List<SubwayHubInfo> SubwayDepots { get; } = new List<SubwayHubInfo>();
        public List<SubwayHubInfo> SubwayStations { get; } = new List<SubwayHubInfo>();
        public List<SubwayHubInfo> AllSubwayHubs { get; } = new List<SubwayHubInfo>();
        public Dictionary<Entity, SubwayHubInfo> HubLookup { get; } = new Dictionary<Entity, SubwayHubInfo>();
        public Dictionary<Entity, List<Entity>> StationToPlatforms { get; } = new Dictionary<Entity, List<Entity>>();
        public List<Entity> AllSubwayStops { get; } = new List<Entity>();
        public List<Entity> ExistingStationStops { get; } = new List<Entity>();
        public List<Entity> ExistingStandaloneStops { get; } = new List<Entity>();

        protected override void OnCreate()
        {
            base.OnCreate();

            _depotQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Game.Buildings.TransportDepot>(),
                    ComponentType.ReadOnly<Transform>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                    ComponentType.ReadOnly<Game.Net.OutsideConnection>()
                }
            });

            _stationQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Game.Buildings.TransportStation>(),
                    ComponentType.ReadOnly<Transform>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                    ComponentType.ReadOnly<Game.Net.OutsideConnection>()
                }
            });

            _publicStationQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<PublicTransportStation>(),
                    ComponentType.ReadOnly<Transform>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                    ComponentType.ReadOnly<Game.Net.OutsideConnection>()
                }
            });

            _subwayStopQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Routes.TransportStop>(),
                    ComponentType.ReadOnly<Game.Routes.SubwayStop>(),
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Transform>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>()
                }
            });
        }

        protected override void OnUpdate()
        {
        }

        public void ScanHubsNow()
        {
            _scanner ??= World.GetOrCreateSystemManaged<SubwayNetworkScanner>();

            SubwayDepots.Clear();
            SubwayStations.Clear();
            AllSubwayHubs.Clear();
            HubLookup.Clear();
            StationToPlatforms.Clear();
            AllSubwayStops.Clear();
            ExistingStationStops.Clear();
            ExistingStandaloneStops.Clear();

            // 1. Index existing subway stops & map station platform bays to owning station building
            using (var stopEntities = _subwayStopQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < stopEntities.Length; i++)
                {
                    Entity stopEnt = stopEntities[i];
                    AllSubwayStops.Add(stopEnt);

                    Entity ownerBuilding = FindOwnerBuilding(stopEnt);
                    if (ownerBuilding != Entity.Null)
                    {
                        ExistingStationStops.Add(stopEnt);
                        if (!StationToPlatforms.TryGetValue(ownerBuilding, out var list))
                        {
                            list = new List<Entity>(4);
                            StationToPlatforms[ownerBuilding] = list;
                        }
                        list.Add(stopEnt);
                    }
                    else
                    {
                        ExistingStandaloneStops.Add(stopEnt);
                    }
                }
            }

            // 2. Discover Subway Depots (TransportType.Subway)
            using (var depotEntities = _depotQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < depotEntities.Length; i++)
                {
                    Entity depotEnt = depotEntities[i];
                    var prefabRef = EntityManager.GetComponentData<PrefabRef>(depotEnt);
                    if (prefabRef.m_Prefab == Entity.Null || !EntityManager.HasComponent<TransportDepotData>(prefabRef.m_Prefab))
                        continue;

                    var depotData = EntityManager.GetComponentData<TransportDepotData>(prefabRef.m_Prefab);
                    if (EntityManager.HasBuffer<InstalledUpgrade>(depotEnt))
                    {
                        UpgradeUtils.CombineStats(EntityManager, ref depotData, EntityManager.GetBuffer<InstalledUpgrade>(depotEnt));
                    }

                    if (depotData.m_TransportType != TransportType.Subway)
                        continue;

                    var tform = EntityManager.GetComponentData<Transform>(depotEnt);
                    var hub = new SubwayHubInfo
                    {
                        HubEntity = depotEnt,
                        Position = tform.m_Position,
                        IsDepot = true,
                        IsSubwayStation = StationToPlatforms.ContainsKey(depotEnt),
                        SupportedEnergy = depotData.m_EnergyTypes
                    };

                    if (StationToPlatforms.TryGetValue(depotEnt, out var bays))
                        hub.PlatformStopEntities.AddRange(bays);

                    CollectBuildingSeedEdges(depotEnt, tform.m_Position, hub);

                    SubwayDepots.Add(hub);
                    AllSubwayHubs.Add(hub);
                    HubLookup[depotEnt] = hub;
                }
            }

            // 3. Discover Subway Stations & Multi-Platform Interchange Hubs
            var seenStations = new HashSet<Entity>();
            ScanStationQuery(_stationQuery, seenStations);
            ScanStationQuery(_publicStationQuery, seenStations);

            log.Info($"Subway hub scan: {SubwayDepots.Count} depot(s), {SubwayStations.Count} station(s), {AllSubwayStops.Count} total subway stop/platform(s).");
        }

        private void ScanStationQuery(EntityQuery query, HashSet<Entity> seen)
        {
            using var entities = query.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                Entity ent = entities[i];
                if (!seen.Add(ent) || HubLookup.ContainsKey(ent))
                    continue;

                var tform = EntityManager.GetComponentData<Transform>(ent);
                bool hasSubwayBays = StationToPlatforms.TryGetValue(ent, out var bays) && bays.Count > 0;
                bool hasSubNetTracks = HasSubNetSubwayEdges(ent);

                if (!hasSubwayBays && !hasSubNetTracks)
                    continue;

                var hub = new SubwayHubInfo
                {
                    HubEntity = ent,
                    Position = tform.m_Position,
                    IsDepot = false,
                    IsSubwayStation = true,
                    IsInterchangeHub = (bays?.Count ?? 0) >= 3 || HasMultipleTransitModes(ent)
                };

                if (hasSubwayBays)
                    hub.PlatformStopEntities.AddRange(bays);

                CollectBuildingSeedEdges(ent, tform.m_Position, hub);

                SubwayStations.Add(hub);
                AllSubwayHubs.Add(hub);
                HubLookup[ent] = hub;
            }
        }

        private bool HasMultipleTransitModes(Entity buildingEnt)
        {
            if (!EntityManager.HasBuffer<Game.Objects.SubObject>(buildingEnt))
                return false;

            int subStops = 0;
            int otherStops = 0;
            var subs = EntityManager.GetBuffer<Game.Objects.SubObject>(buildingEnt);
            for (int i = 0; i < subs.Length; i++)
            {
                Entity sub = subs[i].m_SubObject;
                if (sub == Entity.Null || !EntityManager.Exists(sub))
                    continue;

                if (EntityManager.HasComponent<Game.Routes.SubwayStop>(sub))
                    subStops++;
                else if (EntityManager.HasComponent<Game.Routes.TransportStop>(sub))
                    otherStops++;
            }

            return subStops > 0 && (otherStops > 0 || subStops >= 3);
        }

        private bool HasSubNetSubwayEdges(Entity buildingEntity)
        {
            if (!EntityManager.HasBuffer<Game.Net.SubNet>(buildingEntity))
                return false;

            var subNets = EntityManager.GetBuffer<Game.Net.SubNet>(buildingEntity);
            for (int s = 0; s < subNets.Length; s++)
            {
                Entity sub = subNets[s].m_SubNet;
                if (_scanner.EdgeLookup.ContainsKey(sub) || _scanner.NodeToEdges.ContainsKey(sub))
                    return true;
            }
            return false;
        }

        private void CollectBuildingSeedEdges(Entity buildingEntity, float3 buildingPos, SubwayHubInfo hub)
        {
            var seenEdges = new HashSet<Entity>();
            var seenStates = new HashSet<int>();

            void AddStateId(int stId)
            {
                if (stId >= 0 && seenStates.Add(stId))
                    hub.SeedLaneStates.Add(stId);
            }

            void AddEdgeAndStates(Entity edgeEnt)
            {
                if (edgeEnt == Entity.Null || !seenEdges.Add(edgeEnt))
                    return;
                if (!_scanner.EdgeLookup.TryGetValue(edgeEnt, out var rec))
                    return;

                hub.SeedEdges.Add(edgeEnt);
                for (int l = 0; l < rec.TrackLanes.Count; l++)
                {
                    var tl = rec.TrackLanes[l];
                    AddStateId(tl.ForwardStateId);
                    AddStateId(tl.ReverseTwowayStateId);
                }
            }

            // 1. SubNet edges and nodes owned by this depot/station
            if (EntityManager.HasBuffer<Game.Net.SubNet>(buildingEntity))
            {
                var subNets = EntityManager.GetBuffer<Game.Net.SubNet>(buildingEntity);
                for (int i = 0; i < subNets.Length; i++)
                {
                    Entity sub = subNets[i].m_SubNet;
                    if (_scanner.EdgeLookup.ContainsKey(sub))
                    {
                        AddEdgeAndStates(sub);
                    }
                    else if (_scanner.NodeToEdges.TryGetValue(sub, out var nodeEdges))
                    {
                        for (int n = 0; n < nodeEdges.Count; n++)
                            AddEdgeAndStates(nodeEdges[n].EdgeEntity);
                    }
                }
            }

            // 2. Direct platform stop RouteLane / Attached edges
            for (int p = 0; p < hub.PlatformStopEntities.Count; p++)
            {
                Entity stopEnt = hub.PlatformStopEntities[p];
                if (EntityManager.HasComponent<Attached>(stopEnt))
                {
                    AddEdgeAndStates(EntityManager.GetComponentData<Attached>(stopEnt).m_Parent);
                }
                if (EntityManager.HasComponent<RouteLane>(stopEnt))
                {
                    var rl = EntityManager.GetComponentData<RouteLane>(stopEnt);
                    if (rl.m_StartLane != Entity.Null && _scanner.LaneEntityToStates.TryGetValue(rl.m_StartLane, out var sList))
                    {
                        for (int k = 0; k < sList.Count; k++)
                        {
                            AddStateId(sList[k]);
                            AddEdgeAndStates(_scanner.LaneStates[sList[k]].EdgeEntity);
                        }
                    }
                    if (rl.m_EndLane != Entity.Null && _scanner.LaneEntityToStates.TryGetValue(rl.m_EndLane, out var eList))
                    {
                        for (int k = 0; k < eList.Count; k++)
                        {
                            AddStateId(eList[k]);
                            AddEdgeAndStates(_scanner.LaneStates[eList[k]].EdgeEntity);
                        }
                    }
                }
            }

            // 3. Fallback proximity search (3D so deep underground depots/stations match tracks at their depth)
            if (hub.SeedEdges.Count == 0)
            {
                var anchorPoints = new List<float3>(4) { buildingPos };
                if (EntityManager.HasBuffer<SpawnLocationElement>(buildingEntity))
                {
                    var spawns = EntityManager.GetBuffer<SpawnLocationElement>(buildingEntity);
                    for (int s = 0; s < spawns.Length; s++)
                    {
                        Entity loc = spawns[s].m_SpawnLocation;
                        if (loc != Entity.Null && EntityManager.Exists(loc) && EntityManager.HasComponent<Transform>(loc))
                            anchorPoints.Add(EntityManager.GetComponentData<Transform>(loc).m_Position);
                    }
                }

                float bestDistSq = 85f * 85f;
                Entity bestEdge = Entity.Null;

                for (int e = 0; e < _scanner.SubwayEdges.Count; e++)
                {
                    var rec = _scanner.SubwayEdges[e];
                    for (int p = 0; p < anchorPoints.Count; p++)
                    {
                        float dSq = math.distancesq(rec.MidPos.xz, anchorPoints[p].xz);
                        float dStartSq = math.distancesq(rec.StartPos.xz, anchorPoints[p].xz);
                        float dEndSq = math.distancesq(rec.EndPos.xz, anchorPoints[p].xz);
                        float minEdgeDistSq = math.min(dSq, math.min(dStartSq, dEndSq));
                        if (minEdgeDistSq < bestDistSq)
                        {
                            bestDistSq = minEdgeDistSq;
                            bestEdge = rec.EdgeEntity;
                        }
                    }
                }

                if (bestEdge != Entity.Null)
                    AddEdgeAndStates(bestEdge);
            }
        }

        private Entity FindOwnerBuilding(Entity entity)
        {
            Entity cur = entity;
            int safety = 0;
            while (safety++ < 8 && EntityManager.HasComponent<Owner>(cur))
            {
                Entity owner = EntityManager.GetComponentData<Owner>(cur).m_Owner;
                if (owner == Entity.Null || !EntityManager.Exists(owner))
                    break;
                if (EntityManager.HasComponent<Building>(owner) &&
                    !EntityManager.HasComponent<Game.Objects.OutsideConnection>(owner))
                {
                    return owner;
                }
                cur = owner;
            }
            return Entity.Null;
        }
    }
}
