using System;
using System.Collections.Generic;
using Colossal.Logging;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Areas;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoSubwayLines
{
    /// <summary>
    /// Cleans up temporary CreationDefinition entities spawned by SubwayTrackConnectorSystem
    /// after GenerateNodesSystem (Modification1) and GenerateEdgesSystem (Modification2) finish.
    /// </summary>
    public partial class SubwayDefinitionCleanupSystem : GameSystemBase
    {
        private SubwayTrackConnectorSystem _connector;

        protected override void OnUpdate()
        {
            _connector ??= World.GetExistingSystemManaged<SubwayTrackConnectorSystem>();
            _connector?.DestroySpawnedDefinitionEntities();
        }
    }

    public partial class SubwayTrackConnectorSystem : GameSystemBase
    {
        private static readonly ILog log = LogManager.GetLogger($"{nameof(AutoSubwayLines)}.{nameof(SubwayTrackConnectorSystem)}");

        private class OpenPortalInfo
        {
            public Entity NodeEntity;
            public Entity BuildingEntity;
            public string Label;
            public float3 Position;
            public float Elevation;
            public float3 OutwardDir;
            public int IslandId;
            public bool IsDepot;
            public bool InSelectedDistrict;
            public string ElevationTier; // "Underground", "Elevated", "Ground"
            public bool HasConnectedEnd;
            public bool Used;
        }

        private class StationPortalGroup
        {
            public Entity BuildingEntity;
            public Entity DistrictEntity;
            public string DistrictName = "";
            public string Label;
            public float3 CenterPos;
            public bool IsDepot;
            public bool InSelectedDistrict;
            public bool HasConnectedEnd;
            public string ElevationTier;
            public List<OpenPortalInfo> Portals = new List<OpenPortalInfo>(4);
        }

        public TrackConnectorSummary LatestSummary { get; private set; } = new TrackConnectorSummary();
        public int PlanRevision { get; private set; }
        public string TrackStatus { get; private set; } = "idle"; // idle, ready, building, done
        public string StatusMessage { get; private set; } = "";

        private SubwayNetworkScanner _scanner;
        private SubwayDepotFinderSystem _depotFinder;
        private SubwayNetworkAssigner _assigner;
        private PrefabSystem _prefabSystem;
        private NameSystem _nameSystem;
        private TerrainSystem _terrainSystem;

        private EntityQuery _subwayTrackPrefabQuery;
        private EntityQuery _districtQuery;
        private EntityQuery _undergroundObstacleQuery;

        private bool _reqPreviewPlan;
        private bool _reqDiscardPlan;
        private bool _reqBuildTracks;
        private bool _reqBuildAndPlanLines;
        private Entity _reqDistrict = Entity.Null;

        private int _postBuildWaitFrames = 0;
        private bool _chainPlanLinesAfterBuild = false;
        private readonly List<Entity> _spawnedDefEntities = new List<Entity>();

        protected override void OnCreate()
        {
            base.OnCreate();

            _scanner = World.GetOrCreateSystemManaged<SubwayNetworkScanner>();
            _depotFinder = World.GetOrCreateSystemManaged<SubwayDepotFinderSystem>();
            _assigner = World.GetOrCreateSystemManaged<SubwayNetworkAssigner>();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _nameSystem = World.GetOrCreateSystemManaged<NameSystem>();
            _terrainSystem = World.GetOrCreateSystemManaged<TerrainSystem>();

            _subwayTrackPrefabQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabData>(),
                    ComponentType.ReadOnly<NetData>(),
                    ComponentType.ReadOnly<TrackData>(),
                    ComponentType.ReadOnly<PlaceableNetData>(),
                    ComponentType.ReadOnly<NetGeometryData>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<PlaceholderObjectData>()
                }
            });

            _districtQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<District>(),
                    ComponentType.ReadOnly<Game.Areas.Node>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _undergroundObstacleQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Net.Edge>(),
                    ComponentType.ReadOnly<Curve>()
                },
                Any = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Net.Road>(),
                    ComponentType.ReadOnly<TrainTrack>(),
                    ComponentType.ReadOnly<TramTrack>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>()
                }
            });
        }

        protected override void OnGameLoaded(Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);

            DestroySpawnedDefinitionEntities();
            LatestSummary = new TrackConnectorSummary();
            TrackStatus = "idle";
            StatusMessage = "";
            _reqPreviewPlan = false;
            _reqDiscardPlan = false;
            _reqBuildTracks = false;
            _reqBuildAndPlanLines = false;
            _postBuildWaitFrames = 0;
            _chainPlanLinesAfterBuild = false;
            PlanRevision++;
        }

        protected override void OnUpdate()
        {
            if (_postBuildWaitFrames > 0)
            {
                if (--_postBuildWaitFrames == 0)
                {
                    _scanner.MarkDirty();
                    _assigner.AnalyzeNow();
                    World.GetExistingSystemManaged<SubwayLineGenerator>()?.RequestRefreshDiagnostics();

                    if (_chainPlanLinesAfterBuild)
                    {
                        _chainPlanLinesAfterBuild = false;
                        World.GetExistingSystemManaged<SubwayLineGenerator>()?.RequestCalculatePlan(_reqDistrict, false);
                    }

                    TrackStatus = "done";
                    PlanRevision++;
                }
                return;
            }

            if (_reqDiscardPlan)
            {
                _reqDiscardPlan = false;
                LatestSummary.Segments.Clear();
                LatestSummary.TotalPlannedMeters = 0f;
                LatestSummary.EstimatedSpanCount = 0;
                TrackStatus = "idle";
                StatusMessage = ModLocalization.Translate("AutoSubwayLines.Status.TrackPlanDiscarded", "Track connection plan discarded.");
                PlanRevision++;
            }

            if (_reqPreviewPlan)
            {
                _reqPreviewPlan = false;
                ExecutePreviewTrackPlan(_reqDistrict);
            }

            if (_reqBuildTracks)
            {
                _reqBuildTracks = false;
                _chainPlanLinesAfterBuild = _reqBuildAndPlanLines;
                _reqBuildAndPlanLines = false;
                ExecuteBuildTrackPlan();
            }
        }

        public void RequestPreviewTrackPlan(Entity districtEntity)
        {
            _reqDistrict = districtEntity;
            _reqPreviewPlan = true;
        }

        public void RequestDiscardTrackPlan()
        {
            _reqDiscardPlan = true;
        }

        public void RequestBuildTracks(bool alsoPlanLines)
        {
            if (LatestSummary == null || LatestSummary.Segments.Count == 0 || _postBuildWaitFrames > 0)
                return;
            _reqBuildAndPlanLines = alsoPlanLines;
            _reqBuildTracks = true;
        }

        public void ToggleTrackSegment(int segmentId, bool enabled)
        {
            if (LatestSummary?.Segments == null)
                return;

            float totalMeters = 0f;
            int totalSpans = 0;
            for (int i = 0; i < LatestSummary.Segments.Count; i++)
            {
                var seg = LatestSummary.Segments[i];
                if (seg.SegmentId == segmentId)
                    seg.Enabled = enabled;
                if (seg.Enabled)
                {
                    totalMeters += seg.LengthMeters;
                    totalSpans += seg.SpanCount;
                }
            }
            LatestSummary.TotalPlannedMeters = totalMeters;
            LatestSummary.EstimatedSpanCount = totalSpans;
            PlanRevision++;
        }

        internal void DestroySpawnedDefinitionEntities()
        {
            if (_spawnedDefEntities.Count == 0)
                return;

            for (int i = 0; i < _spawnedDefEntities.Count; i++)
            {
                Entity defEnt = _spawnedDefEntities[i];
                if (defEnt != Entity.Null && EntityManager.Exists(defEnt))
                    EntityManager.DestroyEntity(defEnt);
            }
            _spawnedDefEntities.Clear();
        }

        private void ExecutePreviewTrackPlan(Entity districtEntity)
        {
            _assigner.AnalyzeNow();
            var summary = new TrackConnectorSummary();

            if (!FindDoubleSubwayTrackPrefab(out Entity trackPrefab, out string trackPrefabName))
            {
                summary.PrimaryWarning = ModLocalization.Translate("AutoSubwayLines.Status.NoTrackPrefab",
                    "Could not find a placeable double Subway Track prefab.");
                LatestSummary = summary;
                TrackStatus = "idle";
                StatusMessage = summary.PrimaryWarning;
                PlanRevision++;
                return;
            }
            summary.TrackPrefabName = trackPrefabName;

            var heightData = _terrainSystem != null ? _terrainSystem.GetHeightData() : default;
            var portals = CollectOpenPortals(districtEntity, ref heightData);
            var groups = GroupPortalsByBuilding(portals);

            int undergroundStations = 0;
            int elevatedStations = 0;
            int groundStations = 0;
            int stationPortalCount = 0;
            int depotPortalCount = 0;

            for (int g = 0; g < groups.Count; g++)
            {
                var grp = groups[g];
                if (grp.IsDepot)
                {
                    depotPortalCount += grp.Portals.Count;
                    continue;
                }

                if (grp.ElevationTier == "Underground")
                    stationPortalCount += grp.Portals.Count;

                if (grp.InSelectedDistrict)
                {
                    if (grp.ElevationTier == "Underground") undergroundStations++;
                    else if (grp.ElevationTier == "Elevated") elevatedStations++;
                    else groundStations++;
                }
            }

            summary.OpenPortalCount = stationPortalCount;
            summary.StationPortalCount = stationPortalCount;
            summary.DepotPortalCount = depotPortalCount;
            summary.UndergroundStationCount = undergroundStations;
            summary.ElevatedStationCount = elevatedStations;
            summary.GroundStationCount = groundStations;
            summary.DisconnectedStationCount = CountDisconnectedStations(groups);

            int skippedNonUnderground = elevatedStations + groundStations;
            if (skippedNonUnderground > 0)
            {
                summary.HasMixedElevationWarning = true;
                summary.PrimaryWarning = ModLocalization.Format("AutoSubwayLines.Status.NonUndergroundSkippedWarn",
                    "Skipped {0} surface/elevated station(s): only underground station tracks are auto-connected. Connect Subway Yards & non-underground stations manually.",
                    skippedNonUnderground);
            }

            if (undergroundStations > 0) summary.ElevationTier = "Underground";
            else if (skippedNonUnderground > 0) summary.ElevationTier = "Skipped";
            else summary.ElevationTier = "None";

            bool closeLoop = Mod.setting == null || Mod.setting.CloseTrackLoop;
            var topology = Mod.setting != null ? Mod.setting.TrackTopology : Setting.TrackTopologyMode.RingAndSpokes;
            bool groupByDistrict = (Mod.setting == null || Mod.setting.GroupTracksByDistrict) && districtEntity == Entity.Null;
            summary.TopologyUsed = topology.ToString();

            int nextSegId = 1;
            var proposed = new List<ProposedTrackSegment>();

            // Underground-only auto track routing between underground station portals (yards & surface/elevated stations remain manual)
            BuildUndergroundTopology(groups, "Underground", topology, groupByDistrict, closeLoop, proposed, ref nextSegId, ref heightData);

            // Splice any leftover isolated underground station portals cleanly onto the underground network
            ConnectStrandedPortalsToMainline(portals, proposed, ref nextSegId, ref heightData);

            // Grade-separate any remaining XZ crossings so tracks fly over or dive under (~12.5m) instead of X-intersecting
            ResolveTrackCrossings(proposed, ref heightData);

            float totalMeters = 0f;
            int totalSpans = 0;
            int totalGradeSep = 0;
            for (int i = 0; i < proposed.Count; i++)
            {
                totalMeters += proposed[i].LengthMeters;
                totalSpans += proposed[i].SpanCount;
                totalGradeSep += proposed[i].GradeSeparationCount;
            }

            summary.Segments = proposed;
            summary.TotalPlannedMeters = totalMeters;
            summary.EstimatedSpanCount = totalSpans;
            summary.GradeSeparatedCrossingCount = totalGradeSep;
            LatestSummary = summary;

            if (proposed.Count == 0)
            {
                TrackStatus = "idle";
                StatusMessage = string.IsNullOrEmpty(summary.PrimaryWarning)
                    ? ModLocalization.Translate("AutoSubwayLines.Status.NoTrackLinksNeeded",
                        "No unconnected station/yard portals found to link in this scope.")
                    : summary.PrimaryWarning;
            }
            else
            {
                TrackStatus = "ready";
                StatusMessage = ModLocalization.Format("AutoSubwayLines.Status.TrackPreviewReady",
                    "Track Preview Ready: {0} connection(s) ({1} km, {2} segments).",
                    proposed.Count, (totalMeters / 1000f).ToString("0.00"), totalSpans);
            }

            PlanRevision++;
            log.Info($"Subway track preview: {proposed.Count} connection(s), {totalMeters:F0}m across {portals.Count} open portal(s), {totalGradeSep} grade-separated crossing(s).");
        }

        private void ExecuteBuildTrackPlan()
        {
            if (LatestSummary == null || LatestSummary.Segments.Count == 0)
                return;

            if (!FindDoubleSubwayTrackPrefab(out Entity trackPrefab, out _))
            {
                TrackStatus = "idle";
                StatusMessage = ModLocalization.Translate("AutoSubwayLines.Status.NoTrackPrefab",
                    "Could not find a placeable double Subway Track prefab.");
                PlanRevision++;
                return;
            }

            var heightData = _terrainSystem != null ? _terrainSystem.GetHeightData() : default;
            int builtConnections = 0;
            int builtSpans = 0;

            for (int i = 0; i < LatestSummary.Segments.Count; i++)
            {
                var seg = LatestSummary.Segments[i];
                if (!seg.Enabled)
                    continue;
                if (seg.StartNodeEntity == Entity.Null || !EntityManager.Exists(seg.StartNodeEntity) ||
                    seg.EndNodeEntity == Entity.Null || !EntityManager.Exists(seg.EndNodeEntity))
                {
                    continue;
                }

                int spans = EmitSegmentNetCourses(seg, trackPrefab, ref heightData);
                if (spans > 0)
                {
                    builtConnections++;
                    builtSpans += spans;
                }
            }

            LatestSummary.Segments.Clear();
            LatestSummary.TotalPlannedMeters = 0f;
            LatestSummary.EstimatedSpanCount = 0;

            if (builtSpans > 0)
            {
                TrackStatus = "building";
                StatusMessage = ModLocalization.Format("AutoSubwayLines.Status.BuiltTracks",
                    "Built {0} track connection(s) ({1} segments)! Updating subway network...", builtConnections, builtSpans);
                _postBuildWaitFrames = 3;
            }
            else
            {
                TrackStatus = "idle";
                StatusMessage = ModLocalization.Translate("AutoSubwayLines.Status.NoTracksBuilt",
                    "No valid enabled track connections to build.");
            }

            PlanRevision++;
            log.Info($"SubwayTrackConnector: emitted {builtSpans} NetCourse spans across {builtConnections} connections.");
        }

        private struct GeneratedSpan
        {
            public Bezier4x3 Curve;
            public float ElevStart;
            public float ElevEnd;
            public float Length;
        }

        private int EmitSegmentNetCourses(ProposedTrackSegment seg, Entity trackPrefab, ref TerrainHeightData heightData)
        {
            var spans = BuildDubinsTrackSpans(seg, ref heightData);
            if (spans.Count == 0)
                return 0;

            for (int s = 0; s < spans.Count; s++)
            {
                var sp = spans[s];
                float3 startTan = math.normalizesafe(sp.Curve.b - sp.Curve.a, seg.StartOutDir);
                float3 endTan = math.normalizesafe(sp.Curve.d - sp.Curve.c, -seg.EndOutDir);

                Entity defEnt = EntityManager.CreateEntity();
                EntityManager.AddComponentData(defEnt, new CreationDefinition
                {
                    m_Prefab = trackPrefab,
                    m_Flags = CreationFlags.Permanent | CreationFlags.SubElevation
                });
                EntityManager.AddComponentData(defEnt, default(Updated));

                NetCourse course = new NetCourse
                {
                    m_Curve = sp.Curve,
                    m_Elevation = new float2(sp.ElevStart, sp.ElevEnd),
                    m_Length = math.max(1f, sp.Length),
                    m_FixedIndex = -1,
                    m_StartPosition = new CoursePos
                    {
                        m_Entity = s == 0 ? seg.StartNodeEntity : Entity.Null,
                        m_Position = sp.Curve.a,
                        m_Rotation = NetUtils.GetNodeRotation(startTan),
                        m_Elevation = new float2(sp.ElevStart, sp.ElevStart),
                        m_CourseDelta = 0f,
                        m_SplitPosition = 0f,
                        m_ParentMesh = -1,
                        m_Flags = s == 0 ? CoursePosFlags.IsFirst : 0
                    },
                    m_EndPosition = new CoursePos
                    {
                        m_Entity = s == spans.Count - 1 ? seg.EndNodeEntity : Entity.Null,
                        m_Position = sp.Curve.d,
                        m_Rotation = NetUtils.GetNodeRotation(endTan),
                        m_Elevation = new float2(sp.ElevEnd, sp.ElevEnd),
                        m_CourseDelta = 1f,
                        m_SplitPosition = 1f,
                        m_ParentMesh = -1,
                        m_Flags = s == spans.Count - 1 ? CoursePosFlags.IsLast : 0
                    }
                };

                EntityManager.AddComponentData(defEnt, course);
                _spawnedDefEntities.Add(defEnt);
            }

            return spans.Count;
        }

        private void BuildUndergroundTopology(
            List<StationPortalGroup> groups,
            string tier,
            Setting.TrackTopologyMode topology,
            bool groupByDistrict,
            bool closeLoop,
            List<ProposedTrackSegment> proposed,
            ref int nextSegId,
            ref TerrainHeightData heightData)
        {
            var unconnectedStations = new List<StationPortalGroup>();
            var connectedIslandBuckets = new Dictionary<int, List<StationPortalGroup>>();

            for (int i = 0; i < groups.Count; i++)
            {
                var grp = groups[i];
                if (grp.IsDepot || !grp.InSelectedDistrict || grp.ElevationTier != tier)
                    continue;

                bool hasFree = false;
                for (int p = 0; p < grp.Portals.Count; p++)
                {
                    if (!grp.Portals[p].Used) { hasFree = true; break; }
                }
                if (!hasFree)
                    continue;

                if (!grp.HasConnectedEnd)
                {
                    unconnectedStations.Add(grp);
                }
                else if (grp.Portals.Count > 0)
                {
                    int isl = grp.Portals[0].IslandId;
                    if (!connectedIslandBuckets.TryGetValue(isl, out var islList))
                    {
                        islList = new List<StationPortalGroup>();
                        connectedIslandBuckets[isl] = islList;
                    }
                    islList.Add(grp);
                }
            }

            // 1. Connect newly placed / unattached underground stations with chosen topology
            if (unconnectedStations.Count >= 2)
            {
                // Optional per-district grouping when running citywide across >= 2 painted districts
                if (groupByDistrict)
                {
                    var buckets = new Dictionary<Entity, List<StationPortalGroup>>();
                    var paintedDistricts = new HashSet<Entity>();
                    for (int i = 0; i < unconnectedStations.Count; i++)
                    {
                        var st = unconnectedStations[i];
                        if (st.DistrictEntity != Entity.Null)
                            paintedDistricts.Add(st.DistrictEntity);
                        if (!buckets.TryGetValue(st.DistrictEntity, out var list))
                        {
                            list = new List<StationPortalGroup>();
                            buckets[st.DistrictEntity] = list;
                        }
                        list.Add(st);
                    }

                    if (paintedDistricts.Count >= 2 || (paintedDistricts.Count >= 1 && buckets.ContainsKey(Entity.Null)))
                    {
                        var components = new List<List<StationPortalGroup>>();
                        foreach (var kvp in buckets)
                        {
                            var comp = kvp.Value;
                            components.Add(comp);
                            if (comp.Count >= 2)
                                BuildStationSetTopology(comp, topology, closeLoop, proposed, ref nextSegId, ref heightData);
                        }

                        ConnectStationComponentsMST(components, proposed, ref nextSegId, ref heightData);
                        unconnectedStations.Clear();
                    }
                }

                if (unconnectedStations.Count >= 2)
                    BuildStationSetTopology(unconnectedStations, topology, closeLoop, proposed, ref nextSegId, ref heightData);
            }

            // 2. If multiple separate already-connected station islands remain in scope, bridge those islands (never looping within the same island)
            if (connectedIslandBuckets.Count >= 2)
            {
                var islandComps = new List<List<StationPortalGroup>>(connectedIslandBuckets.Values);
                ConnectStationComponentsMST(islandComps, proposed, ref nextSegId, ref heightData);
            }
        }

        private void BuildStationSetTopology(
            List<StationPortalGroup> stations,
            Setting.TrackTopologyMode topology,
            bool closeLoop,
            List<ProposedTrackSegment> proposed,
            ref int nextSegId,
            ref TerrainHeightData heightData)
        {
            if (stations.Count < 2)
                return;

            if (topology == Setting.TrackTopologyMode.RingAndSpokes && stations.Count >= 6)
            {
                BuildRingAndSpokesTopology(stations, closeLoop, proposed, ref nextSegId, ref heightData);
                return;
            }

            if (topology == Setting.TrackTopologyMode.CrossTrunks && stations.Count >= 5)
            {
                BuildCrossTrunksTopology(stations, proposed, ref nextSegId, ref heightData);
                return;
            }

            // SingleLoop / small station set fallback: heading-aware tour
            var ordered = OrderStationsHeadingAware(stations, closeLoop);
            ConnectStationChain(ordered, closeLoop, proposed, ref nextSegId, ref heightData);
        }

        private void ConnectStationChain(
            List<StationPortalGroup> ordered,
            bool closeLoop,
            List<ProposedTrackSegment> proposed,
            ref int nextSegId,
            ref TerrainHeightData heightData)
        {
            for (int i = 0; i + 1 < ordered.Count; i++)
            {
                if (TryPickAlignedPortalPair(ordered[i], ordered[i + 1], proposed, out var pA, out var pB))
                {
                    pA.Used = true;
                    pB.Used = true;
                    proposed.Add(CreateProposedSegment(nextSegId++, pA, pB, isDepotSpur: false, ref heightData));
                }
            }

            if (closeLoop && ordered.Count >= 3)
            {
                if (TryPickAlignedPortalPair(ordered[ordered.Count - 1], ordered[0], proposed, out var pLast, out var pFirst))
                {
                    pLast.Used = true;
                    pFirst.Used = true;
                    proposed.Add(CreateProposedSegment(nextSegId++, pLast, pFirst, isDepotSpur: false, ref heightData));
                }
            }
        }

        private void BuildRingAndSpokesTopology(
            List<StationPortalGroup> stations,
            bool closeLoop,
            List<ProposedTrackSegment> proposed,
            ref int nextSegId,
            ref TerrainHeightData heightData)
        {
            float2 centroid = ComputeCentroidXZ(stations);
            var byRadius = new List<(StationPortalGroup grp, float distSq)>(stations.Count);
            for (int i = 0; i < stations.Count; i++)
                byRadius.Add((stations[i], math.distancesq(stations[i].CenterPos.xz, centroid)));
            byRadius.Sort((a, b) => a.distSq.CompareTo(b.distSq));

            int coreCount = math.clamp((int)math.round(stations.Count * 0.45f), 4, 8);
            if (stations.Count - coreCount < 2)
                coreCount = stations.Count;

            var coreStations = new List<StationPortalGroup>(coreCount);
            var outerStations = new List<StationPortalGroup>(stations.Count - coreCount);
            for (int i = 0; i < byRadius.Count; i++)
            {
                if (i < coreCount) coreStations.Add(byRadius[i].grp);
                else outerStations.Add(byRadius[i].grp);
            }

            // Build compact Inner Ring around downtown core
            var coreOrdered = OrderStationsHeadingAware(coreStations, closeLoop);
            ConnectStationChain(coreOrdered, closeLoop, proposed, ref nextSegId, ref heightData);

            if (outerStations.Count == 0)
                return;

            // Resolve inner ring crossings before checking Mid-Ring JointNodes
            ResolveTrackCrossings(proposed, ref heightData);

            // Partition outer stations into 2-4 angular radial sectors and build outward spokes
            var outerWithAngles = new List<(StationPortalGroup grp, float angle)>(outerStations.Count);
            for (int i = 0; i < outerStations.Count; i++)
            {
                float2 d = outerStations[i].CenterPos.xz - centroid;
                outerWithAngles.Add((outerStations[i], math.atan2(d.y, d.x)));
            }
            outerWithAngles.Sort((a, b) => a.angle.CompareTo(b.angle));

            int targetSpokes = math.clamp((int)math.ceil(outerStations.Count / 3f), 2, 4);
            var spokes = new List<List<StationPortalGroup>>(targetSpokes);
            int baseSize = outerWithAngles.Count / targetSpokes;
            int remainder = outerWithAngles.Count % targetSpokes;
            int cursor = 0;
            for (int s = 0; s < targetSpokes && cursor < outerWithAngles.Count; s++)
            {
                int sz = baseSize + (s < remainder ? 1 : 0);
                if (sz <= 0) continue;
                var spList = new List<StationPortalGroup>(sz);
                for (int k = 0; k < sz; k++)
                    spList.Add(outerWithAngles[cursor++].grp);

                // Sort inward -> outward by distance from centroid
                spList.Sort((a, b) => math.distancesq(a.CenterPos.xz, centroid).CompareTo(math.distancesq(b.CenterPos.xz, centroid)));
                spokes.Add(spList);
            }

            for (int s = 0; s < spokes.Count; s++)
            {
                var spoke = spokes[s];
                ConnectStationChain(spoke, closeLoop: false, proposed, ref nextSegId, ref heightData);
                ConnectStationToTargets(spoke[0], coreOrdered, proposed, ref nextSegId, ref heightData);
            }
        }

        private void BuildCrossTrunksTopology(
            List<StationPortalGroup> stations,
            List<ProposedTrackSegment> proposed,
            ref int nextSegId,
            ref TerrainHeightData heightData)
        {
            float2 centroid = ComputeCentroidXZ(stations);

            // Principal axis via 2D covariance
            float sxx = 0f, szz = 0f, sxz = 0f;
            for (int i = 0; i < stations.Count; i++)
            {
                float2 d = stations[i].CenterPos.xz - centroid;
                sxx += d.x * d.x;
                szz += d.y * d.y;
                sxz += d.x * d.y;
            }
            float theta = 0.5f * math.atan2(2f * sxz, sxx - szz);
            float2 axisU = new float2(math.cos(theta), math.sin(theta));
            float2 axisV = new float2(-axisU.y, axisU.x);

            var trunkU = new List<StationPortalGroup>();
            var trunkV = new List<StationPortalGroup>();
            for (int i = 0; i < stations.Count; i++)
            {
                float2 d = stations[i].CenterPos.xz - centroid;
                float uDistToAxis = math.abs(math.dot(d, axisV));
                float vDistToAxis = math.abs(math.dot(d, axisU));
                if (uDistToAxis <= vDistToAxis)
                    trunkU.Add(stations[i]);
                else
                    trunkV.Add(stations[i]);
            }

            // Rebalance if heavily skewed (< 2 stations in one axis)
            if (trunkU.Count < 2 || trunkV.Count < 2)
            {
                var orderedFallback = OrderStationsHeadingAware(stations, closeLoop: false);
                ConnectStationChain(orderedFallback, closeLoop: false, proposed, ref nextSegId, ref heightData);
                return;
            }

            trunkU.Sort((a, b) => math.dot(a.CenterPos.xz - centroid, axisU).CompareTo(math.dot(b.CenterPos.xz - centroid, axisU)));
            trunkV.Sort((a, b) => math.dot(a.CenterPos.xz - centroid, axisV).CompareTo(math.dot(b.CenterPos.xz - centroid, axisV)));

            ConnectStationChain(trunkU, closeLoop: false, proposed, ref nextSegId, ref heightData);
            ConnectStationChain(trunkV, closeLoop: false, proposed, ref nextSegId, ref heightData);

            // Connect the two perpendicular trunks via closest central station pair so trains/riders can transfer between trunks
            StationPortalGroup bestA = null, bestB = null;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < trunkU.Count; i++)
            {
                for (int j = 0; j < trunkV.Count; j++)
                {
                    float dSq = math.distancesq(trunkU[i].CenterPos.xz, trunkV[j].CenterPos.xz);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestA = trunkU[i];
                        bestB = trunkV[j];
                    }
                }
            }
            if (bestA != null && bestB != null)
                ConnectStationToTargets(bestA, new List<StationPortalGroup> { bestB }, proposed, ref nextSegId, ref heightData);
        }

        private void ConnectStationComponentsMST(
            List<List<StationPortalGroup>> components,
            List<ProposedTrackSegment> proposed,
            ref int nextSegId,
            ref TerrainHeightData heightData)
        {
            if (components.Count < 2)
                return;

            var linked = new HashSet<int> { 0 };
            while (linked.Count < components.Count)
            {
                int bestComp = -1;
                StationPortalGroup bestFrom = null;
                StationPortalGroup bestTo = null;
                float bestDistSq = float.MaxValue;

                foreach (int aIdx in linked)
                {
                    var compA = components[aIdx];
                    for (int bIdx = 0; bIdx < components.Count; bIdx++)
                    {
                        if (linked.Contains(bIdx))
                            continue;
                        var compB = components[bIdx];
                        for (int i = 0; i < compA.Count; i++)
                        {
                            for (int j = 0; j < compB.Count; j++)
                            {
                                float dSq = math.distancesq(compA[i].CenterPos.xz, compB[j].CenterPos.xz);
                                if (dSq < bestDistSq)
                                {
                                    bestDistSq = dSq;
                                    bestComp = bIdx;
                                    bestFrom = compA[i];
                                    bestTo = compB[j];
                                }
                            }
                        }
                    }
                }

                if (bestComp < 0 || bestFrom == null || bestTo == null)
                    break;

                ConnectStationToTargets(bestFrom, new List<StationPortalGroup> { bestTo }, proposed, ref nextSegId, ref heightData);
                linked.Add(bestComp);
            }
        }

        private void ConnectStationToTargets(
            StationPortalGroup sourceStation,
            List<StationPortalGroup> targets,
            List<ProposedTrackSegment> proposed,
            ref int nextSegId,
            ref TerrainHeightData heightData)
        {
            // 1. Prefer free -> free portal pair between sourceStation and nearest compatible target station
            OpenPortalInfo bestSrc = null;
            OpenPortalInfo bestDst = null;
            float bestScore = float.MinValue;

            for (int t = 0; t < targets.Count; t++)
            {
                var targetGrp = targets[t];
                if (targetGrp.BuildingEntity == sourceStation.BuildingEntity)
                    continue;

                float3 ab = math.normalizesafe(new float3(targetGrp.CenterPos.x - sourceStation.CenterPos.x, 0f, targetGrp.CenterPos.z - sourceStation.CenterPos.z), new float3(0, 0, 1));
                for (int i = 0; i < sourceStation.Portals.Count; i++)
                {
                    var pS = sourceStation.Portals[i];
                    for (int j = 0; j < targetGrp.Portals.Count; j++)
                    {
                        var pD = targetGrp.Portals[j];
                        float dist = math.distance(pS.Position.xz, pD.Position.xz);
                        float alignS = math.dot(pS.OutwardDir.xz, ab.xz);
                        float alignD = math.dot(pD.OutwardDir.xz, -ab.xz);
                        if (alignD < 0.25f && pD.Used)
                            continue; // Keep Y-switch junctions on already-used portals reasonably acute
                        int crossCount = CountProposedCrossings2D(pS.Position.xz, pD.Position.xz, proposed);
                        float freeBonus = (!pS.Used ? 400f : 0f) + (!pD.Used ? 400f : 0f);
                        float score = freeBonus + (alignS + alignD) * 240f - dist * 0.25f - crossCount * 1500f;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestSrc = pS;
                            bestDst = pD;
                        }
                    }
                }
            }

            if (bestSrc != null && bestDst != null)
            {
                bestSrc.Used = true;
                bestDst.Used = true;
                proposed.Add(CreateProposedSegment(nextSegId++, bestSrc, bestDst, isDepotSpur: false, ref heightData));
                return;
            }

            // 2. Fallback: splice cleanly onto a bitwise-exact planned JointNode along the ring/trunk with an acute tangent
            OpenPortalInfo freeSrc = null;
            for (int i = 0; i < sourceStation.Portals.Count; i++)
            {
                if (!sourceStation.Portals[i].Used) { freeSrc = sourceStation.Portals[i]; break; }
            }
            if (freeSrc == null && sourceStation.Portals.Count > 0)
                freeSrc = sourceStation.Portals[0];
            if (freeSrc == null)
                return;

            float bestJScore = float.MinValue;
            OpenPortalInfo bestJTarget = null;
            for (int p = 0; p < proposed.Count; p++)
            {
                var pSeg = proposed[p];
                for (int k = 1; k + 1 < pSeg.JointNodes.Count; k++)
                {
                    var jn = pSeg.JointNodes[k];
                    float dist = math.distance(freeSrc.Position.xz, jn.Pos.xz);
                    if (dist < 60f)
                        continue;

                    float2 toJoint = math.normalizesafe(jn.Pos.xz - freeSrc.Position.xz, new float2(0, 1));
                    float dotFwd = math.dot(toJoint, jn.Fwd.xz);
                    float dotRev = math.dot(toJoint, -jn.Fwd.xz);
                    float bestDot = math.max(dotFwd, dotRev);
                    if (bestDot < 0.65f)
                        continue;

                    float3 arrivalOut = dotFwd >= dotRev ? -jn.Fwd : jn.Fwd;
                    float srcAlign = math.dot(freeSrc.OutwardDir.xz, toJoint);
                    int crossCount = CountProposedCrossings2D(freeSrc.Position.xz, jn.Pos.xz, proposed);
                    float jScore = bestDot * 300f + srcAlign * 200f - dist * 0.25f - crossCount * 1500f;
                    if (jScore > bestJScore)
                    {
                        bestJScore = jScore;
                        bestJTarget = new OpenPortalInfo
                        {
                            NodeEntity = Entity.Null,
                            BuildingEntity = Entity.Null,
                            Label = ModLocalization.Translate("AutoSubwayLines.Status.MainlineJunction", "Mainline Junction"),
                            Position = jn.Pos,
                            Elevation = jn.Elev,
                            OutwardDir = arrivalOut,
                            IsDepot = false
                        };
                    }
                }
            }

            if (bestJTarget != null)
            {
                freeSrc.Used = true;
                proposed.Add(CreateProposedSegment(nextSegId++, freeSrc, bestJTarget, isDepotSpur: false, ref heightData));
            }
        }

        private static float2 ComputeCentroidXZ(List<StationPortalGroup> stations)
        {
            float2 sum = float2.zero;
            for (int i = 0; i < stations.Count; i++)
                sum += stations[i].CenterPos.xz;
            return sum / math.max(1, stations.Count);
        }

        private void ConnectStrandedPortalsToMainline(
            List<OpenPortalInfo> portals,
            List<ProposedTrackSegment> proposed,
            ref int nextSegId,
            ref TerrainHeightData heightData)
        {
            // Keep intentional terminal ends of spokes, cross-trunks, and open corridors intact;
            // only rescue stations that have zero portals attached to any existing track or proposed track yet.
            var connectedStations = new HashSet<Entity>();
            for (int i = 0; i < portals.Count; i++)
            {
                if ((portals[i].Used || portals[i].HasConnectedEnd) && portals[i].BuildingEntity != Entity.Null)
                    connectedStations.Add(portals[i].BuildingEntity);
            }

            // 1. Pair remaining isolated underground stations with another compatible portal on a different station/island
            for (int i = 0; i < portals.Count; i++)
            {
                var pA = portals[i];
                if (pA.Used || pA.IsDepot || !pA.InSelectedDistrict || pA.ElevationTier != "Underground")
                    continue;
                if (connectedStations.Contains(pA.BuildingEntity))
                    continue;

                OpenPortalInfo bestOther = null;
                float bestScore = float.MaxValue;
                for (int j = 0; j < portals.Count; j++)
                {
                    if (i == j) continue;
                    var pB = portals[j];
                    if (pB.Used || pB.IsDepot || pB.BuildingEntity == pA.BuildingEntity)
                        continue;
                    if (pB.ElevationTier != "Underground" || pB.IslandId == pA.IslandId)
                        continue;

                    float dist = math.distance(pA.Position.xz, pB.Position.xz);
                    if (dist < 25f || dist > 6000f)
                        continue;

                    float3 ab = math.normalizesafe(pB.Position - pA.Position, new float3(0, 0, 1));
                    float alignPenalty = (2f - (math.dot(pA.OutwardDir.xz, ab.xz) + math.dot(pB.OutwardDir.xz, -ab.xz))) * 220f;
                    int crossCount = CountProposedCrossings2D(pA.Position.xz, pB.Position.xz, proposed);
                    float score = dist + alignPenalty + crossCount * 1500f;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestOther = pB;
                    }
                }

                if (bestOther != null)
                {
                    pA.Used = true;
                    bestOther.Used = true;
                    connectedStations.Add(pA.BuildingEntity);
                    connectedStations.Add(bestOther.BuildingEntity);
                    proposed.Add(CreateProposedSegment(nextSegId++, pA, bestOther, isDepotSpur: false, ref heightData));
                }
            }

            // 2. Splice any still-isolated station cleanly onto nearest existing underground mainline node
            for (int i = 0; i < portals.Count; i++)
            {
                var pA = portals[i];
                if (pA.Used || pA.IsDepot || !pA.InSelectedDistrict || pA.ElevationTier != "Underground")
                    continue;
                if (connectedStations.Contains(pA.BuildingEntity))
                    continue;

                if (TryFindTangentialMainlineNode(pA, requireStationIsland: false, proposed, ref heightData, out var nodeTarget))
                {
                    pA.Used = true;
                    connectedStations.Add(pA.BuildingEntity);
                    proposed.Add(CreateProposedSegment(nextSegId++, pA, nodeTarget, isDepotSpur: false, ref heightData));
                }
            }
        }

        private bool TryFindTangentialMainlineNode(
            OpenPortalInfo fromPortal,
            bool requireStationIsland,
            List<ProposedTrackSegment> existingProposed,
            ref TerrainHeightData heightData,
            out OpenPortalInfo targetNodeInfo)
        {
            targetNodeInfo = null;
            Entity bestNode = Entity.Null;
            float3 bestNodePos = default;
            float bestNodeElev = -20f;
            float3 bestArrivalOutDir = new float3(0, 0, 1);
            float bestScore = float.MaxValue;
            string targetLabel = ModLocalization.Translate("AutoSubwayLines.Status.MainlineJunction", "Mainline Junction");

            foreach (var kvp in _scanner.NodeToEdges)
            {
                Entity nodeEnt = kvp.Key;
                var edges = kvp.Value;
                if (edges == null || edges.Count < 2)
                    continue;

                bool anyBuilding = false;
                bool sameIsland = false;
                bool onStationIsland = false;
                for (int e = 0; e < edges.Count; e++)
                {
                    if (edges[e].IsBuildingOwned) anyBuilding = true;
                    if (edges[e].IslandId == fromPortal.IslandId) sameIsland = true;
                    if (edges[e].IslandId >= 0 && edges[e].IslandId < _assigner.Islands.Count && _assigner.Islands[edges[e].IslandId].Stations.Count > 0)
                        onStationIsland = true;
                }
                // Never splice onto another station's doorway or back onto the portal's own already-connected island!
                if (anyBuilding || sameIsland || (requireStationIsland && !onStationIsland))
                    continue;
                if (!EntityManager.HasComponent<Game.Net.Node>(nodeEnt))
                    continue;

                float3 nPos = EntityManager.GetComponentData<Game.Net.Node>(nodeEnt).m_Position;
                float d = math.distance(fromPortal.Position.xz, nPos.xz);
                if (d < 85f)
                    continue;

                float elev = GetNodeElevation(nodeEnt, nPos, ref heightData);
                if (elev >= -2.5f || math.abs(elev - fromPortal.Elevation) > 6f)
                    continue;

                // Align arrival tangent along one of the existing edges at this node so CS2 creates a clean acute switch (never 90° T-bone)
                float3 toFrom = math.normalizesafe(new float3(fromPortal.Position.x - nPos.x, 0f, fromPortal.Position.z - nPos.z), new float3(0, 0, 1));
                float bestAlign = -1f;
                float3 bestEdgeDir = toFrom;
                for (int e = 0; e < edges.Count; e++)
                {
                    var ed = edges[e];
                    float3 dirAway = ed.StartNode == nodeEnt ? (ed.EndPos - ed.StartPos) : (ed.StartPos - ed.EndPos);
                    dirAway.y = 0f;
                    dirAway = math.normalizesafe(dirAway, new float3(0, 0, 1));
                    float dot = math.dot(dirAway.xz, toFrom.xz);
                    if (dot > bestAlign)
                    {
                        bestAlign = dot;
                        bestEdgeDir = dirAway;
                    }
                }

                // Prefer nodes whose track direction flows smoothly into the incoming branch (dot >= 0.72 => <= ~44 deg)
                if (bestAlign < 0.72f)
                    continue;

                int crossCount = CountProposedCrossings2D(fromPortal.Position.xz, nPos.xz, existingProposed);
                float score = d + (1f - bestAlign) * 400f + crossCount * 1500f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestNode = nodeEnt;
                    bestNodePos = nPos;
                    bestNodeElev = elev;
                    bestArrivalOutDir = bestEdgeDir;
                }
            }

            if (bestNode == Entity.Null)
                return false;

            targetNodeInfo = new OpenPortalInfo
            {
                NodeEntity = bestNode,
                BuildingEntity = Entity.Null,
                Label = targetLabel,
                Position = bestNodePos,
                Elevation = bestNodeElev,
                OutwardDir = bestArrivalOutDir,
                IsDepot = false
            };
            return true;
        }

        private List<OpenPortalInfo> CollectOpenPortals(Entity districtFilter, ref TerrainHeightData heightData)
        {
            var portals = new List<OpenPortalInfo>();
            var seenNodes = new HashSet<Entity>();

            for (int h = 0; h < _depotFinder.AllSubwayHubs.Count; h++)
            {
                var hub = _depotFinder.AllSubwayHubs[h];
                string label = GetBuildingLabel(hub.HubEntity, hub.IsDepot
                    ? ModLocalization.Translate("AutoSubwayLines.Status.SubwayYard", "Subway Yard")
                    : ModLocalization.Translate("AutoSubwayLines.Status.StationBay", "Subway Station"));

                bool inDistrict = districtFilter == Entity.Null || IsPointInDistrict(districtFilter, hub.Position);

                // Check whether any seed edge on this station/yard already connects out to external track (Count >= 2)
                bool hasConnectedEnd = false;
                for (int e = 0; e < hub.SeedEdges.Count; e++)
                {
                    if (!_scanner.EdgeLookup.TryGetValue(hub.SeedEdges[e], out var recCheck))
                        continue;
                    if ((recCheck.StartNode != Entity.Null && _scanner.NodeToEdges.TryGetValue(recCheck.StartNode, out var sInc) && sInc.Count >= 2) ||
                        (recCheck.EndNode != Entity.Null && _scanner.NodeToEdges.TryGetValue(recCheck.EndNode, out var eInc) && eInc.Count >= 2))
                    {
                        hasConnectedEnd = true;
                        break;
                    }
                }

                // Find open dead-end nodes (Count == 1) reachable along edges attached directly to this hub
                for (int e = 0; e < hub.SeedEdges.Count; e++)
                {
                    if (!_scanner.EdgeLookup.TryGetValue(hub.SeedEdges[e], out var rec))
                        continue;

                    TryAddOpenPortalNode(rec.StartNode, rec, hub, label, inDistrict, hasConnectedEnd, portals, seenNodes, ref heightData);
                    TryAddOpenPortalNode(rec.EndNode, rec, hub, label, inDistrict, hasConnectedEnd, portals, seenNodes, ref heightData);
                }
            }

            return portals;
        }

        private void TryAddOpenPortalNode(
            Entity nodeEnt,
            SubwayEdgeRecord attachedEdge,
            SubwayHubInfo hub,
            string label,
            bool inDistrict,
            bool hasConnectedEnd,
            List<OpenPortalInfo> portals,
            HashSet<Entity> seenNodes,
            ref TerrainHeightData heightData)
        {
            if (nodeEnt == Entity.Null || !seenNodes.Add(nodeEnt))
                return;

            if (!_scanner.NodeToEdges.TryGetValue(nodeEnt, out var incident) || incident.Count != 1)
                return;

            if (!EntityManager.HasComponent<Game.Net.Node>(nodeEnt))
                return;

            float3 nodePos = EntityManager.GetComponentData<Game.Net.Node>(nodeEnt).m_Position;
            float3 otherPos = attachedEdge.StartNode == nodeEnt ? attachedEdge.EndPos : attachedEdge.StartPos;
            float3 outDir = math.normalizesafe(new float3(nodePos.x - otherPos.x, 0f, nodePos.z - otherPos.z), new float3(0f, 0f, 1f));

            float elev = GetNodeElevation(nodeEnt, nodePos, ref heightData);
            string tier = elev < -2.5f ? "Underground" : (elev > 2.5f ? "Elevated" : "Ground");

            portals.Add(new OpenPortalInfo
            {
                NodeEntity = nodeEnt,
                BuildingEntity = hub.HubEntity,
                Label = label,
                Position = nodePos,
                Elevation = elev,
                OutwardDir = outDir,
                IslandId = attachedEdge.IslandId,
                IsDepot = hub.IsDepot,
                InSelectedDistrict = inDistrict,
                HasConnectedEnd = hasConnectedEnd,
                ElevationTier = tier
            });
        }

        private List<StationPortalGroup> GroupPortalsByBuilding(List<OpenPortalInfo> portals)
        {
            var dict = new Dictionary<Entity, StationPortalGroup>();
            var list = new List<StationPortalGroup>();

            for (int i = 0; i < portals.Count; i++)
            {
                var p = portals[i];
                if (!dict.TryGetValue(p.BuildingEntity, out var grp))
                {
                    grp = new StationPortalGroup
                    {
                        BuildingEntity = p.BuildingEntity,
                        Label = p.Label,
                        CenterPos = p.Position,
                        IsDepot = p.IsDepot,
                        InSelectedDistrict = p.InSelectedDistrict,
                        HasConnectedEnd = p.HasConnectedEnd,
                        ElevationTier = p.ElevationTier
                    };
                    dict[p.BuildingEntity] = grp;
                    list.Add(grp);
                }
                grp.Portals.Add(p);
            }

            for (int g = 0; g < list.Count; g++)
            {
                var grp = list[g];
                float3 sum = float3.zero;
                for (int p = 0; p < grp.Portals.Count; p++)
                    sum += grp.Portals[p].Position;
                grp.CenterPos = sum / math.max(1, grp.Portals.Count);
                grp.DistrictEntity = ResolveDistrictAtPosition(grp.CenterPos, grp.BuildingEntity, out grp.DistrictName);
            }

            return list;
        }

        private Entity ResolveDistrictAtPosition(float3 pos, Entity buildingEntity, out string districtName)
        {
            districtName = "";
            if (buildingEntity != Entity.Null && EntityManager.HasComponent<CurrentDistrict>(buildingEntity))
            {
                Entity dEnt = EntityManager.GetComponentData<CurrentDistrict>(buildingEntity).m_District;
                if (dEnt != Entity.Null)
                {
                    districtName = GetBuildingLabel(dEnt, "District");
                    return dEnt;
                }
            }

            if (_districtQuery.IsEmptyIgnoreFilter)
                return Entity.Null;

            using var districts = _districtQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < districts.Length; i++)
            {
                if (IsPointInDistrict(districts[i], pos))
                {
                    districtName = GetBuildingLabel(districts[i], "District");
                    return districts[i];
                }
            }

            return Entity.Null;
        }

        private int CountDisconnectedStations(List<StationPortalGroup> groups)
        {
            int count = 0;
            for (int i = 0; i < _depotFinder.SubwayStations.Count; i++)
            {
                int islandId = _depotFinder.SubwayStations[i].IslandId;
                if (islandId < 0 || islandId >= _assigner.Islands.Count || !_assigner.Islands[islandId].HasDepot)
                    count++;
            }
            return count;
        }

        private static float StationChordCost(StationPortalGroup a, StationPortalGroup b)
        {
            float dist = math.distance(a.CenterPos.xz, b.CenterPos.xz);
            float3 ab = math.normalizesafe(new float3(b.CenterPos.x - a.CenterPos.x, 0f, b.CenterPos.z - a.CenterPos.z), new float3(0, 0, 1));
            float bestAlignSum = -2f;
            for (int i = 0; i < a.Portals.Count; i++)
            {
                for (int j = 0; j < b.Portals.Count; j++)
                {
                    float align = math.dot(a.Portals[i].OutwardDir.xz, ab.xz) + math.dot(b.Portals[j].OutwardDir.xz, -ab.xz);
                    if (align > bestAlignSum)
                        bestAlignSum = align;
                }
            }
            // Penalize S-turns / opposite-facing headings lightly while keeping primary proximity ordering clean
            return dist + (2f - bestAlignSum) * 95f;
        }

        private static List<StationPortalGroup> OrderStationsHeadingAware(List<StationPortalGroup> input, bool closeLoop)
        {
            var remaining = new List<StationPortalGroup>(input);
            var ordered = new List<StationPortalGroup>(input.Count);

            // Start at westernmost station for deterministic ordering
            int startIdx = 0;
            for (int i = 1; i < remaining.Count; i++)
            {
                if (remaining[i].CenterPos.x < remaining[startIdx].CenterPos.x)
                    startIdx = i;
            }
            ordered.Add(remaining[startIdx]);
            remaining.RemoveAt(startIdx);

            while (remaining.Count > 0)
            {
                var last = ordered[ordered.Count - 1];
                int bestIdx = 0;
                float bestCost = float.MaxValue;
                for (int i = 0; i < remaining.Count; i++)
                {
                    float c = StationChordCost(last, remaining[i]);
                    if (c < bestCost)
                    {
                        bestCost = c;
                        bestIdx = i;
                    }
                }
                ordered.Add(remaining[bestIdx]);
                remaining.RemoveAt(bestIdx);
            }

            // 2-opt pass minimizing distance, crossings, and tight heading reversals
            if (ordered.Count >= 4)
            {
                bool improved = true;
                int passes = 0;
                int maxJLimit = closeLoop ? ordered.Count : ordered.Count - 1;
                while (improved && passes++ < 24)
                {
                    improved = false;
                    for (int i = 0; i < ordered.Count - 1; i++)
                    {
                        for (int j = i + 2; j < maxJLimit; j++)
                        {
                            int nextJ = (j + 1) % ordered.Count;
                            if (nextJ == i) continue;

                            float2 a0 = ordered[i].CenterPos.xz;
                            float2 a1 = ordered[i + 1].CenterPos.xz;
                            float2 b0 = ordered[j].CenterPos.xz;
                            float2 b1 = ordered[nextJ].CenterPos.xz;

                            float curCrossPen = TrySegmentIntersect2D(a0, a1, b0, b1, out _, out _, out _) ? 600f : 0f;
                            float altCrossPen = TrySegmentIntersect2D(a0, b0, a1, b1, out _, out _, out _) ? 600f : 0f;

                            float cur = StationChordCost(ordered[i], ordered[i + 1]) + StationChordCost(ordered[j], ordered[nextJ]) + curCrossPen;
                            float alt = StationChordCost(ordered[i], ordered[j]) + StationChordCost(ordered[i + 1], ordered[nextJ]) + altCrossPen;

                            if (alt + 1f < cur)
                            {
                                ordered.Reverse(i + 1, j - i);
                                improved = true;
                            }
                        }
                    }
                }
            }

            return ordered;
        }

        private static bool TryPickAlignedPortalPair(
            StationPortalGroup a,
            StationPortalGroup b,
            List<ProposedTrackSegment> existingProposed,
            out OpenPortalInfo bestA,
            out OpenPortalInfo bestB)
        {
            bestA = null;
            bestB = null;
            float bestScore = float.MinValue;

            float3 ab = math.normalizesafe(new float3(b.CenterPos.x - a.CenterPos.x, 0f, b.CenterPos.z - a.CenterPos.z), new float3(0, 0, 1));

            for (int i = 0; i < a.Portals.Count; i++)
            {
                var pA = a.Portals[i];
                if (pA.Used) continue;

                for (int j = 0; j < b.Portals.Count; j++)
                {
                    var pB = b.Portals[j];
                    if (pB.Used) continue;

                    float dist = math.distance(pA.Position.xz, pB.Position.xz);
                    float alignA = math.dot(pA.OutwardDir.xz, ab.xz);
                    float alignB = math.dot(pB.OutwardDir.xz, -ab.xz);
                    int crossCount = CountProposedCrossings2D(pA.Position.xz, pB.Position.xz, existingProposed);
                    float score = (alignA + alignB) * 250f - dist * 0.25f - crossCount * 1500f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestA = pA;
                        bestB = pB;
                    }
                }
            }

            return bestA != null && bestB != null;
        }

        private ProposedTrackSegment CreateProposedSegment(int id, OpenPortalInfo a, OpenPortalInfo b, bool isDepotSpur, ref TerrainHeightData heightData)
        {
            string mode = "Underground";
            if (math.abs(a.Elevation - b.Elevation) > 4f)
                mode = "Ramp";
            else if (a.Elevation > 2.5f && b.Elevation > 2.5f)
                mode = "Elevated";
            else if (math.abs(a.Elevation) <= 2.5f && math.abs(b.Elevation) <= 2.5f)
                mode = "Ground";

            var seg = new ProposedTrackSegment
            {
                SegmentId = id,
                FromLabel = a.Label,
                ToLabel = b.Label,
                StartElevation = a.Elevation,
                EndElevation = b.Elevation,
                ElevationMode = mode,
                IsDepotSpur = isDepotSpur,
                Enabled = true,
                StartNodeEntity = a.NodeEntity,
                EndNodeEntity = b.NodeEntity,
                StartPos = a.Position,
                EndPos = b.Position,
                StartOutDir = a.OutwardDir,
                EndOutDir = b.OutwardDir
            };

            PopulateSegmentGeometry(seg, ref heightData);
            return seg;
        }

        private static void PopulateSegmentGeometry(ProposedTrackSegment seg, ref TerrainHeightData heightData)
        {
            var spans = BuildDubinsTrackSpans(seg, ref heightData);
            float totalLen = 0f;
            var previewPts = new List<PlannedPathPoint>(spans.Count * 4 + 1);
            var joints = new List<(float3 Pos, float3 Fwd, float Elev)>(spans.Count + 1);
            for (int i = 0; i < spans.Count; i++)
            {
                var sp = spans[i];
                totalLen += sp.Length;
                if (i == 0)
                {
                    previewPts.Add(new PlannedPathPoint { x = sp.Curve.a.x, y = sp.Curve.a.y, z = sp.Curve.a.z });
                    float3 f0 = math.normalizesafe(sp.Curve.b - sp.Curve.a, seg.StartOutDir);
                    joints.Add((sp.Curve.a, f0, sp.ElevStart));
                }
                for (int k = 1; k <= 4; k++)
                {
                    float3 pt = MathUtils.Position(sp.Curve, k / 4f);
                    previewPts.Add(new PlannedPathPoint { x = pt.x, y = pt.y, z = pt.z });
                }
                float3 fEnd = math.normalizesafe(sp.Curve.d - sp.Curve.c, -seg.EndOutDir);
                joints.Add((sp.Curve.d, fEnd, sp.ElevEnd));
            }

            seg.LengthMeters = totalLen;
            seg.SpanCount = math.max(1, spans.Count);
            seg.PreviewPoints = previewPts;
            seg.JointNodes = joints;

            if (previewPts.Count > 0)
                seg.FocusPoint = previewPts[previewPts.Count / 2];
        }

        private const float MinCrossingVerticalClearance = 10.5f;
        private const float GradeSeparationDeltaMeters = 12.5f;
        private const float GradeSepHalfWidthMeters = 190f;
        private const float SharedNodeProximityIgnoreDistSq = 26f * 26f;
        private const float StationCavernClearanceSq = 18f * 18f;

        private struct UndergroundObstacleEdge
        {
            public float3 StartPos;
            public float3 MidPos;
            public float3 EndPos;
            public float ClearanceSq;
        }

        private List<UndergroundObstacleEdge> CollectUndergroundObstacles()
        {
            var list = new List<UndergroundObstacleEdge>(64);
            if (_undergroundObstacleQuery.IsEmptyIgnoreFilter)
                return list;

            using var entities = _undergroundObstacleQuery.ToEntityArray(Allocator.Temp);
            using var edges = _undergroundObstacleQuery.ToComponentDataArray<Game.Net.Edge>(Allocator.Temp);
            using var curves = _undergroundObstacleQuery.ToComponentDataArray<Curve>(Allocator.Temp);

            for (int i = 0; i < entities.Length; i++)
            {
                Entity ent = entities[i];
                var edge = edges[i];

                float minElev = 0f;
                bool hasElev = false;
                if (EntityManager.HasComponent<Game.Net.Elevation>(ent))
                {
                    minElev = math.cmin(EntityManager.GetComponentData<Game.Net.Elevation>(ent).m_Elevation);
                    hasElev = true;
                }
                if (edge.m_Start != Entity.Null && EntityManager.HasComponent<Game.Net.Elevation>(edge.m_Start))
                {
                    float e = math.cmin(EntityManager.GetComponentData<Game.Net.Elevation>(edge.m_Start).m_Elevation);
                    minElev = hasElev ? math.min(minElev, e) : e;
                    hasElev = true;
                }
                if (edge.m_End != Entity.Null && EntityManager.HasComponent<Game.Net.Elevation>(edge.m_End))
                {
                    float e = math.cmin(EntityManager.GetComponentData<Game.Net.Elevation>(edge.m_End).m_Elevation);
                    minElev = hasElev ? math.min(minElev, e) : e;
                    hasElev = true;
                }

                bool isTunnel = false;
                float netHalfWidth = 7f;
                if (EntityManager.HasComponent<Composition>(ent))
                {
                    Entity compEnt = EntityManager.GetComponentData<Composition>(ent).m_Edge;
                    if (compEnt != Entity.Null && EntityManager.HasComponent<NetCompositionData>(compEnt))
                    {
                        var compData = EntityManager.GetComponentData<NetCompositionData>(compEnt);
                        isTunnel = (compData.m_Flags.m_General & CompositionFlags.General.Tunnel) != 0;
                        netHalfWidth = math.max(5f, compData.m_Width * 0.5f);
                    }
                }

                if (!isTunnel && minElev > -3f)
                    continue;

                var bez = curves[i].m_Bezier;
                float clearance = netHalfWidth + 6f; // road/rail half-width + double-track subway half-width
                list.Add(new UndergroundObstacleEdge
                {
                    StartPos = bez.a,
                    MidPos = MathUtils.Position(bez, 0.5f),
                    EndPos = bez.d,
                    ClearanceSq = clearance * clearance
                });
            }

            return list;
        }

        private void ResolveTrackCrossings(List<ProposedTrackSegment> proposed, ref TerrainHeightData heightData)
        {
            if (proposed == null || proposed.Count == 0)
                return;

            var undergroundObstacles = CollectUndergroundObstacles();

            for (int pass = 0; pass < 5; pass++)
            {
                bool anyChanged = false;

                // 1. Resolve crossings between newly proposed segments
                for (int i = 0; i < proposed.Count; i++)
                {
                    for (int j = i + 1; j < proposed.Count; j++)
                    {
                        var segA = proposed[i];
                        var segB = proposed[j];
                        if (!TryFindUnresolvedPolylineCrossing2D(segA, segB, out float sA, out float yA, out float sB, out float yB))
                            continue;

                        // Pick the segment with better horizontal room away from station portals to deflect vertically.
                        // Never pick a segment within 24m of a station portal if the crossing segment has open mainline room.
                        float roomA = math.min(sA, segA.LengthMeters - sA);
                        float roomB = math.min(sB, segB.LengthMeters - sB);
                        float scoreA = roomA - segA.CrossingBumps.Count * 120f + segA.LengthMeters * 0.08f + (roomA < 24f ? -5000f : 0f);
                        float scoreB = roomB - segB.CrossingBumps.Count * 120f + segB.LengthMeters * 0.08f + (roomB < 24f ? -5000f : 0f);

                        bool bumpA = scoreA >= scoreB;
                        var victim = bumpA ? segA : segB;
                        float sVictim = bumpA ? sA : sB;
                        float yVictim = bumpA ? yA : yB;
                        float yOther = bumpA ? yB : yA;

                        if (ApplyCrossingBump(victim, sVictim, yVictim, yOther, "proposed", ref heightData))
                            anyChanged = true;
                    }
                }

                // 2. Resolve crossings against existing already-built subway edges & unrelated station caverns
                if (_scanner != null && _scanner.SubwayEdges != null && _scanner.SubwayEdges.Count > 0)
                {
                    for (int i = 0; i < proposed.Count; i++)
                    {
                        var seg = proposed[i];
                        if (TryFindUnresolvedExistingEdgeCrossing2D(seg, _scanner.SubwayEdges, out float sSeg, out float ySeg, out float yExisting))
                        {
                            if (ApplyCrossingBump(seg, sSeg, ySeg, yExisting, "existing-track/station", ref heightData))
                                anyChanged = true;
                        }
                    }
                }

                // 3. Resolve crossings against existing underground roads, train tunnels, and tram tunnels
                if (undergroundObstacles.Count > 0)
                {
                    for (int i = 0; i < proposed.Count; i++)
                    {
                        var seg = proposed[i];
                        if (TryFindUnresolvedUndergroundObstacleCrossing2D(seg, undergroundObstacles, out float sSeg, out float ySeg, out float yExisting))
                        {
                            if (ApplyCrossingBump(seg, sSeg, ySeg, yExisting, "underground-road/rail", ref heightData))
                                anyChanged = true;
                        }
                    }
                }

                if (!anyChanged)
                    break;
            }
        }

        private static bool ApplyCrossingBump(
            ProposedTrackSegment victim,
            float sCross,
            float yVictim,
            float yOther,
            string reason,
            ref TerrainHeightData heightData)
        {
            bool flyOver = victim.ElevationMode == "Elevated";
            float rawDelta = flyOver
                ? (yOther - yVictim) + GradeSeparationDeltaMeters
                : (yOther - yVictim) - GradeSeparationDeltaMeters;

            float delta = flyOver
                ? math.clamp(rawDelta, 2f, 22f)
                : math.clamp(rawDelta, -22f, -2f);

            float halfLeft = math.min(GradeSepHalfWidthMeters, math.max(20f, sCross - 16f));
            float halfRight = math.min(GradeSepHalfWidthMeters, math.max(20f, victim.LengthMeters - sCross - 16f));

            // Avoid infinitely appending near the exact same spot if clamping limited further delta
            for (int b = 0; b < victim.CrossingBumps.Count; b++)
            {
                if (math.abs(victim.CrossingBumps[b].CenterArcMeters - sCross) < 35f &&
                    math.sign(victim.CrossingBumps[b].DeltaElevation) == math.sign(delta))
                {
                    return false;
                }
            }

            victim.CrossingBumps.Add(new TrackCrossingBump
            {
                CenterArcMeters = sCross,
                HalfWidthLeft = halfLeft,
                HalfWidthRight = halfRight,
                DeltaElevation = delta
            });
            victim.GradeSeparationCount++;
            victim.MaxSeparationMeters = math.max(victim.MaxSeparationMeters, math.abs(delta));

            PopulateSegmentGeometry(victim, ref heightData);
            log.Info($"Grade-separated segment #{victim.SegmentId} ({victim.FromLabel} -> {victim.ToLabel}) vs {reason} at arc {sCross:F0}m/{victim.LengthMeters:F0}m: delta {delta:+0.0;-0.0}m.");
            return true;
        }

        private static List<float> BuildCumArcLengths(List<PlannedPathPoint> pts)
        {
            var arcs = new List<float>(pts.Count);
            float sum = 0f;
            for (int i = 0; i < pts.Count; i++)
            {
                if (i > 0)
                {
                    sum += math.distance(
                        new float2(pts[i - 1].x, pts[i - 1].z),
                        new float2(pts[i].x, pts[i].z));
                }
                arcs.Add(sum);
            }
            return arcs;
        }

        private static bool TryFindUnresolvedPolylineCrossing2D(
            ProposedTrackSegment segA,
            ProposedTrackSegment segB,
            out float sA,
            out float yA,
            out float sB,
            out float yB)
        {
            sA = yA = sB = yB = 0f;
            var ptsA = segA.PreviewPoints;
            var ptsB = segB.PreviewPoints;
            if (ptsA == null || ptsB == null || ptsA.Count < 2 || ptsB.Count < 2)
                return false;

            var arcsA = BuildCumArcLengths(ptsA);
            var arcsB = BuildCumArcLengths(ptsB);

            float2 aStart = segA.StartPos.xz;
            float2 aEnd = segA.EndPos.xz;

            // ONLY ignore endpoint intersections when both segments share the same node entity OR identical Y-junction joint coordinate.
            // Never ignore an unshared track crossing right across another station's portal!
            bool shareAStart = (segA.StartNodeEntity != Entity.Null &&
                                (segA.StartNodeEntity == segB.StartNodeEntity || segA.StartNodeEntity == segB.EndNodeEntity)) ||
                               IsJointEndpointShared(segA.StartPos, segB);
            bool shareAEnd = (segA.EndNodeEntity != Entity.Null &&
                              (segA.EndNodeEntity == segB.StartNodeEntity || segA.EndNodeEntity == segB.EndNodeEntity)) ||
                             IsJointEndpointShared(segA.EndPos, segB);

            for (int i = 0; i + 1 < ptsA.Count; i++)
            {
                float2 p0 = new float2(ptsA[i].x, ptsA[i].z);
                float2 p1 = new float2(ptsA[i + 1].x, ptsA[i + 1].z);

                for (int j = 0; j + 1 < ptsB.Count; j++)
                {
                    float2 q0 = new float2(ptsB[j].x, ptsB[j].z);
                    float2 q1 = new float2(ptsB[j + 1].x, ptsB[j + 1].z);

                    if (!TrySegmentIntersect2D(p0, p1, q0, q1, out float t, out float u, out float2 ix))
                        continue;

                    if ((shareAStart && math.distancesq(ix, aStart) < SharedNodeProximityIgnoreDistSq) ||
                        (shareAEnd && math.distancesq(ix, aEnd) < SharedNodeProximityIgnoreDistSq))
                    {
                        continue;
                    }

                    float candYA = math.lerp(ptsA[i].y, ptsA[i + 1].y, t);
                    float candYB = math.lerp(ptsB[j].y, ptsB[j + 1].y, u);
                    if (math.abs(candYA - candYB) >= MinCrossingVerticalClearance)
                        continue;

                    sA = math.lerp(arcsA[i], arcsA[i + 1], t);
                    yA = candYA;
                    sB = math.lerp(arcsB[j], arcsB[j + 1], u);
                    yB = candYB;
                    return true;
                }
            }

            return false;
        }

        private static bool IsJointEndpointShared(float3 endpointPos, ProposedTrackSegment other)
        {
            if (math.distancesq(endpointPos, other.StartPos) < 0.04f || math.distancesq(endpointPos, other.EndPos) < 0.04f)
                return true;
            if (other.JointNodes != null)
            {
                for (int i = 0; i < other.JointNodes.Count; i++)
                {
                    if (math.distancesq(endpointPos, other.JointNodes[i].Pos) < 0.04f)
                        return true;
                }
            }
            return false;
        }

        private static bool TryFindUnresolvedExistingEdgeCrossing2D(
            ProposedTrackSegment seg,
            List<SubwayEdgeRecord> existingEdges,
            out float sSeg,
            out float ySeg,
            out float yExisting)
        {
            sSeg = ySeg = yExisting = 0f;
            var pts = seg.PreviewPoints;
            if (pts == null || pts.Count < 2 || existingEdges == null)
                return false;

            var arcs = BuildCumArcLengths(pts);

            for (int e = 0; e < existingEdges.Count; e++)
            {
                var edge = existingEdges[e];
                if (edge.StartNode == seg.StartNodeEntity || edge.EndNode == seg.StartNodeEntity ||
                    edge.StartNode == seg.EndNodeEntity || edge.EndNode == seg.EndNodeEntity)
                {
                    continue;
                }

                if (TryFindUnresolved3PtEdgeCrossing2D(
                    pts, arcs, edge.StartPos, edge.MidPos, edge.EndPos,
                    edge.IsBuildingOwned, StationCavernClearanceSq,
                    out sSeg, out ySeg, out yExisting))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryFindUnresolvedUndergroundObstacleCrossing2D(
            ProposedTrackSegment seg,
            List<UndergroundObstacleEdge> obstacles,
            out float sSeg,
            out float ySeg,
            out float yExisting)
        {
            sSeg = ySeg = yExisting = 0f;
            var pts = seg.PreviewPoints;
            if (pts == null || pts.Count < 2 || obstacles == null)
                return false;

            var arcs = BuildCumArcLengths(pts);

            for (int e = 0; e < obstacles.Count; e++)
            {
                var obs = obstacles[e];
                if (TryFindUnresolved3PtEdgeCrossing2D(
                    pts, arcs, obs.StartPos, obs.MidPos, obs.EndPos,
                    true, obs.ClearanceSq,
                    out sSeg, out ySeg, out yExisting))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryFindUnresolved3PtEdgeCrossing2D(
            List<PlannedPathPoint> pts,
            List<float> arcs,
            float3 eStart,
            float3 eMid,
            float3 eEnd,
            bool checkLateralClearance,
            float clearanceSq,
            out float sSeg,
            out float ySeg,
            out float yExisting)
        {
            sSeg = ySeg = yExisting = 0f;

            for (int i = 0; i + 1 < pts.Count; i++)
            {
                float2 p0 = new float2(pts[i].x, pts[i].z);
                float2 p1 = new float2(pts[i + 1].x, pts[i + 1].z);

                if (TrySegmentIntersect2D(p0, p1, eStart.xz, eMid.xz, out float t1, out float u1, out _))
                {
                    float candYSeg = math.lerp(pts[i].y, pts[i + 1].y, t1);
                    float candYExist = math.lerp(eStart.y, eMid.y, u1);
                    if (math.abs(candYSeg - candYExist) < MinCrossingVerticalClearance)
                    {
                        sSeg = math.lerp(arcs[i], arcs[i + 1], t1);
                        ySeg = candYSeg;
                        yExisting = candYExist;
                        return true;
                    }
                }

                if (TrySegmentIntersect2D(p0, p1, eMid.xz, eEnd.xz, out float t2, out float u2, out _))
                {
                    float candYSeg = math.lerp(pts[i].y, pts[i + 1].y, t2);
                    float candYExist = math.lerp(eMid.y, eEnd.y, u2);
                    if (math.abs(candYSeg - candYExist) < MinCrossingVerticalClearance)
                    {
                        sSeg = math.lerp(arcs[i], arcs[i + 1], t2);
                        ySeg = candYSeg;
                        yExisting = candYExist;
                        return true;
                    }
                }

                if (checkLateralClearance)
                {
                    float2 midPt = (p0 + p1) * 0.5f;
                    float distSq1 = DistancePointToSegmentSq2D(midPt, eStart.xz, eMid.xz, out float proj1);
                    float distSq2 = DistancePointToSegmentSq2D(midPt, eMid.xz, eEnd.xz, out float proj2);
                    bool useFirst = distSq1 <= distSq2;
                    float minDistSq = useFirst ? distSq1 : distSq2;
                    if (minDistSq <= clearanceSq)
                    {
                        float candYSeg = (pts[i].y + pts[i + 1].y) * 0.5f;
                        float candYExist = useFirst
                            ? math.lerp(eStart.y, eMid.y, proj1)
                            : math.lerp(eMid.y, eEnd.y, proj2);
                        if (math.abs(candYSeg - candYExist) < MinCrossingVerticalClearance)
                        {
                            sSeg = (arcs[i] + arcs[i + 1]) * 0.5f;
                            ySeg = candYSeg;
                            yExisting = candYExist;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static float DistancePointToSegmentSq2D(float2 p, float2 a, float2 b, out float projT)
        {
            float2 ab = b - a;
            float lenSq = math.lengthsq(ab);
            if (lenSq < 1e-4f)
            {
                projT = 0f;
                return math.distancesq(p, a);
            }
            projT = math.clamp(math.dot(p - a, ab) / lenSq, 0f, 1f);
            return math.distancesq(p, a + ab * projT);
        }

        private static int CountProposedCrossings2D(float2 pA, float2 pB, List<ProposedTrackSegment> existingProposed)
        {
            if (existingProposed == null || existingProposed.Count == 0)
                return 0;

            int count = 0;
            for (int s = 0; s < existingProposed.Count; s++)
            {
                var seg = existingProposed[s];
                var pts = seg.PreviewPoints;
                if (pts == null || pts.Count < 2)
                    continue;

                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    float2 q0 = new float2(pts[i].x, pts[i].z);
                    float2 q1 = new float2(pts[i + 1].x, pts[i + 1].z);
                    if (TrySegmentIntersect2D(pA, pB, q0, q1, out _, out _, out float2 ix))
                    {
                        if (math.distancesq(ix, pA) >= SharedNodeProximityIgnoreDistSq &&
                            math.distancesq(ix, pB) >= SharedNodeProximityIgnoreDistSq &&
                            math.distancesq(ix, seg.StartPos.xz) >= SharedNodeProximityIgnoreDistSq &&
                            math.distancesq(ix, seg.EndPos.xz) >= SharedNodeProximityIgnoreDistSq)
                        {
                            count++;
                            break;
                        }
                    }
                }
            }
            return count;
        }

        private static bool TrySegmentIntersect2D(
            float2 p0, float2 p1,
            float2 q0, float2 q1,
            out float t, out float u, out float2 intersection)
        {
            t = u = 0f;
            intersection = default;

            float2 r = p1 - p0;
            float2 s = q1 - q0;
            float rxs = r.x * s.y - r.y * s.x;
            if (math.abs(rxs) < 1e-4f)
                return false;

            float2 qp = q0 - p0;
            t = (qp.x * s.y - qp.y * s.x) / rxs;
            u = (qp.x * r.y - qp.y * r.x) / rxs;
            if (t < 0.01f || t > 0.99f || u < 0.01f || u > 0.99f)
                return false;

            intersection = p0 + t * r;
            return true;
        }

        private const float MinSubwayTurnRadius = 110f;
        private const float StationPortalLeadLen = 20f;
        private const float MaxSpanLengthMeters = 90f;

        private enum DubinsPrimitiveKind
        {
            Straight,
            Arc
        }

        private struct DubinsPrimitive2D
        {
            public DubinsPrimitiveKind Kind;
            public float2 P0;
            public float2 P1;
            public float2 Center;
            public float Radius;
            public float Angle0;
            public float DeltaAngle;
            public float Length;
        }

        private static List<GeneratedSpan> BuildDubinsTrackSpans(ProposedTrackSegment seg, ref TerrainHeightData heightData)
        {
            float2 dA = math.normalizesafe(seg.StartOutDir.xz, new float2(0f, 1f));
            float2 dB = math.normalizesafe(-seg.EndOutDir.xz, new float2(0f, 1f)); // inward arrival dir into EndNode
            float2 pStartXZ = seg.StartPos.xz;
            float2 pEndXZ = seg.EndPos.xz;

            float directDist = math.distance(pStartXZ, pEndXZ);
            float lead = directDist > 60f ? StationPortalLeadLen : 0f;
            float2 p1 = pStartXZ + dA * lead;
            float2 p2 = pEndXZ - dB * lead;

            var primitives = new List<DubinsPrimitive2D>(8);
            if (lead > 1f)
            {
                primitives.Add(new DubinsPrimitive2D
                {
                    Kind = DubinsPrimitiveKind.Straight,
                    P0 = pStartXZ,
                    P1 = p1,
                    Length = lead
                });
            }

            // Pick minimum-length G1 Dubins path (Arc + Straight + Arc) with R >= 110m
            var dubinsPrims = ComputeShortestDubins2D(p1, dA, p2, dB, MinSubwayTurnRadius);
            if (dubinsPrims != null)
            {
                primitives.AddRange(dubinsPrims);
            }
            else
            {
                primitives.Add(new DubinsPrimitive2D
                {
                    Kind = DubinsPrimitiveKind.Straight,
                    P0 = p1,
                    P1 = p2,
                    Length = math.max(1f, math.distance(p1, p2))
                });
            }

            if (lead > 1f)
            {
                primitives.Add(new DubinsPrimitive2D
                {
                    Kind = DubinsPrimitiveKind.Straight,
                    P0 = p2,
                    P1 = pEndXZ,
                    Length = lead
                });
            }

            // Subdivide primitives into small curvature-safe sub-spans (~<= 90m, or ~<= 45m when grade-separated)
            var rawSubSpans = new List<(float2 a, float2 b, float2 c, float2 d, float len)>(32);
            float maxSpanLen = (seg.CrossingBumps != null && seg.CrossingBumps.Count > 0) ? 45f : MaxSpanLengthMeters;
            float totalLen = 0f;

            for (int p = 0; p < primitives.Count; p++)
            {
                var pr = primitives[p];
                if (pr.Length < 0.5f)
                    continue;

                if (pr.Kind == DubinsPrimitiveKind.Straight)
                {
                    int n = math.max(1, (int)math.ceil(pr.Length / maxSpanLen));
                    for (int i = 0; i < n; i++)
                    {
                        float t0 = i / (float)n;
                        float t1 = (i + 1) / (float)n;
                        float2 a = math.lerp(pr.P0, pr.P1, t0);
                        float2 d = math.lerp(pr.P0, pr.P1, t1);
                        float2 b = math.lerp(a, d, 1f / 3f);
                        float2 c = math.lerp(a, d, 2f / 3f);
                        float segLen = pr.Length / n;
                        rawSubSpans.Add((a, b, c, d, segLen));
                        totalLen += segLen;
                    }
                }
                else
                {
                    float absAng = math.abs(pr.DeltaAngle);
                    int nByAngle = (int)math.ceil(absAng / math.radians(36f));
                    int nByLen = (int)math.ceil(pr.Length / maxSpanLen);
                    int n = math.max(1, math.max(nByAngle, nByLen));
                    float stepAng = pr.DeltaAngle / n;
                    float h = (4f / 3f) * math.tan(math.abs(stepAng) * 0.25f) * pr.Radius;

                    for (int i = 0; i < n; i++)
                    {
                        float a0 = pr.Angle0 + stepAng * i;
                        float a1 = pr.Angle0 + stepAng * (i + 1);
                        float sign = stepAng >= 0f ? 1f : -1f;

                        float2 pA = pr.Center + new float2(math.cos(a0), math.sin(a0)) * pr.Radius;
                        float2 pD = pr.Center + new float2(math.cos(a1), math.sin(a1)) * pr.Radius;
                        float2 tanA = new float2(-math.sin(a0), math.cos(a0)) * sign;
                        float2 tanD = new float2(-math.sin(a1), math.cos(a1)) * sign;

                        float2 pB = pA + tanA * h;
                        float2 pC = pD - tanD * h;
                        float segLen = math.abs(stepAng) * pr.Radius;
                        rawSubSpans.Add((pA, pB, pC, pD, segLen));
                        totalLen += segLen;
                    }
                }
            }

            var spans = new List<GeneratedSpan>(rawSubSpans.Count);
            if (rawSubSpans.Count == 0 || totalLen < 0.5f)
                return spans;

            // Compute shared bitwise-exact 3D joint positions & elevations
            int count = rawSubSpans.Count;
            var jointPos = new float3[count + 1];
            var jointElev = new float[count + 1];

            jointPos[0] = seg.StartPos;
            jointElev[0] = seg.StartElevation;
            jointPos[count] = seg.EndPos;
            jointElev[count] = seg.EndElevation;

            float cum = 0f;
            for (int i = 0; i < count - 1; i++)
            {
                cum += rawSubSpans[i].len;
                float u = math.clamp(cum / totalLen, 0f, 1f);
                float smoothU = u * u * (3f - 2f * u);
                float bumpDelta = 0f;
                if (seg.CrossingBumps != null && seg.CrossingBumps.Count > 0)
                {
                    float negDelta = 0f;
                    float posDelta = 0f;
                    for (int b = 0; b < seg.CrossingBumps.Count; b++)
                    {
                        var bump = seg.CrossingBumps[b];
                        float diff = cum - bump.CenterArcMeters;
                        float hw = diff < 0f ? bump.HalfWidthLeft : bump.HalfWidthRight;
                        if (hw > 1f && math.abs(diff) < hw)
                        {
                            float w = 0.5f * (1f + math.cos(math.PI * (diff / hw)));
                            float dElev = bump.DeltaElevation * w;
                            if (dElev < negDelta) negDelta = dElev;
                            if (dElev > posDelta) posDelta = dElev;
                        }
                    }
                    bumpDelta = negDelta + posDelta;
                }

                float elev = math.lerp(seg.StartElevation, seg.EndElevation, smoothU) + bumpDelta;
                float2 ptXZ = rawSubSpans[i].d;
                float3 pos3 = new float3(ptXZ.x, math.lerp(seg.StartPos.y, seg.EndPos.y, smoothU) + bumpDelta, ptXZ.y);
                if (heightData.isCreated)
                    pos3.y = TerrainUtils.SampleHeight(ref heightData, pos3) + elev;

                jointPos[i + 1] = pos3;
                jointElev[i + 1] = elev;
            }

            for (int i = 0; i < count; i++)
            {
                var raw = rawSubSpans[i];
                float3 a = jointPos[i];
                float3 d = jointPos[i + 1];
                float3 b = new float3(raw.b.x, math.lerp(a.y, d.y, 1f / 3f), raw.b.y);
                float3 c = new float3(raw.c.x, math.lerp(a.y, d.y, 2f / 3f), raw.c.y);

                spans.Add(new GeneratedSpan
                {
                    Curve = new Bezier4x3(a, b, c, d),
                    ElevStart = jointElev[i],
                    ElevEnd = jointElev[i + 1],
                    Length = raw.len
                });
            }

            return spans;
        }

        private static List<DubinsPrimitive2D> ComputeShortestDubins2D(float2 p1, float2 dir1, float2 p2, float2 dir2, float r)
        {
            float th1 = math.atan2(dir1.y, dir1.x);
            float th2 = math.atan2(dir2.y, dir2.x);

            float2 left1 = new float2(-dir1.y, dir1.x);
            float2 right1 = new float2(dir1.y, -dir1.x);
            float2 left2 = new float2(-dir2.y, dir2.x);
            float2 right2 = new float2(dir2.y, -dir2.x);

            float2 cL1 = p1 + left1 * r;
            float2 cR1 = p1 + right1 * r;
            float2 cL2 = p2 + left2 * r;
            float2 cR2 = p2 + right2 * r;

            List<DubinsPrimitive2D> best = null;
            float bestLen = float.MaxValue;

            void TryCand(List<DubinsPrimitive2D> cand)
            {
                if (cand == null) return;
                float sum = 0f;
                for (int i = 0; i < cand.Count; i++) sum += cand[i].Length;
                if (sum < bestLen)
                {
                    bestLen = sum;
                    best = cand;
                }
            }

            // LSL
            TryCand(BuildCircleLineCircle(cL1, r, th1 - math.PI * 0.5f, +1, cL2, th2 - math.PI * 0.5f, +1, outer: true));
            // RSR
            TryCand(BuildCircleLineCircle(cR1, r, th1 + math.PI * 0.5f, -1, cR2, th2 + math.PI * 0.5f, -1, outer: true));
            // LSR
            TryCand(BuildCircleLineCircle(cL1, r, th1 - math.PI * 0.5f, +1, cR2, th2 + math.PI * 0.5f, -1, outer: false));
            // RSL
            TryCand(BuildCircleLineCircle(cR1, r, th1 + math.PI * 0.5f, -1, cL2, th2 - math.PI * 0.5f, +1, outer: false));

            return best;
        }

        private static List<DubinsPrimitive2D> BuildCircleLineCircle(
            float2 c1, float r, float startAngle, int sign1,
            float2 c2, float endAngle, int sign2, bool outer)
        {
            float2 diff = c2 - c1;
            float d = math.length(diff);
            float baseAng = math.atan2(diff.y, diff.x);

            float tanNormalAng;
            float straightLen;

            if (outer)
            {
                if (d < 1e-3f)
                {
                    // Co-centric circles
                    float delta = WrapAngleInDirection(endAngle - startAngle, sign1);
                    return new List<DubinsPrimitive2D>
                    {
                        new DubinsPrimitive2D
                        {
                            Kind = DubinsPrimitiveKind.Arc,
                            Center = c1,
                            Radius = r,
                            Angle0 = startAngle,
                            DeltaAngle = delta,
                            Length = math.abs(delta) * r
                        }
                    };
                }
                tanNormalAng = baseAng - sign1 * (math.PI * 0.5f);
                straightLen = d;
            }
            else
            {
                if (d < 2f * r + 1e-3f)
                    return null;

                float cosAlpha = (2f * r) / d;
                float alpha = math.acos(math.clamp(cosAlpha, -1f, 1f));
                tanNormalAng = baseAng - sign1 * alpha;
                straightLen = math.sqrt(math.max(0f, d * d - 4f * r * r));
            }

            float tanAngle2 = outer ? tanNormalAng : tanNormalAng + math.PI;

            float dAng1 = WrapAngleInDirection(tanNormalAng - startAngle, sign1);
            float dAng2 = WrapAngleInDirection(endAngle - tanAngle2, sign2);

            float2 t1 = c1 + new float2(math.cos(tanNormalAng), math.sin(tanNormalAng)) * r;
            float2 t2 = c2 + new float2(math.cos(tanAngle2), math.sin(tanAngle2)) * r;

            var list = new List<DubinsPrimitive2D>(3);
            if (math.abs(dAng1) > 1e-4f)
            {
                list.Add(new DubinsPrimitive2D
                {
                    Kind = DubinsPrimitiveKind.Arc,
                    Center = c1,
                    Radius = r,
                    Angle0 = startAngle,
                    DeltaAngle = dAng1,
                    Length = math.abs(dAng1) * r
                });
            }
            if (straightLen > 0.5f)
            {
                list.Add(new DubinsPrimitive2D
                {
                    Kind = DubinsPrimitiveKind.Straight,
                    P0 = t1,
                    P1 = t2,
                    Length = straightLen
                });
            }
            if (math.abs(dAng2) > 1e-4f)
            {
                list.Add(new DubinsPrimitive2D
                {
                    Kind = DubinsPrimitiveKind.Arc,
                    Center = c2,
                    Radius = r,
                    Angle0 = tanAngle2,
                    DeltaAngle = dAng2,
                    Length = math.abs(dAng2) * r
                });
            }
            return list;
        }

        private static float WrapAngleInDirection(float delta, int sign)
        {
            const float TwoPi = math.PI * 2f;
            delta = ((delta % TwoPi) + TwoPi) % TwoPi;
            if (sign < 0 && delta > 0f)
                delta -= TwoPi;
            return delta;
        }

        private static float EstimateCurveLength(in Bezier4x3 c)
        {
            float total = 0f;
            float3 prev = c.a;
            const int steps = 16;
            for (int i = 1; i <= steps; i++)
            {
                float3 cur = MathUtils.Position(c, i / (float)steps);
                total += math.distance(prev, cur);
                prev = cur;
            }
            return total;
        }

        private float GetNodeElevation(Entity nodeEnt, float3 worldPos, ref TerrainHeightData heightData)
        {
            if (EntityManager.HasComponent<Game.Net.Elevation>(nodeEnt))
            {
                var el = EntityManager.GetComponentData<Game.Net.Elevation>(nodeEnt).m_Elevation;
                return (el.x + el.y) * 0.5f;
            }

            if (heightData.isCreated)
            {
                float groundY = TerrainUtils.SampleHeight(ref heightData, worldPos);
                return worldPos.y - groundY;
            }

            return 0f;
        }

        private bool FindDoubleSubwayTrackPrefab(out Entity trackPrefab, out string prefabName)
        {
            trackPrefab = Entity.Null;
            prefabName = "";

            if (_subwayTrackPrefabQuery.IsEmptyIgnoreFilter)
                return false;

            using var entities = _subwayTrackPrefabQuery.ToEntityArray(Allocator.Temp);
            using var tracks = _subwayTrackPrefabQuery.ToComponentDataArray<TrackData>(Allocator.Temp);
            using var geomDatas = _subwayTrackPrefabQuery.ToComponentDataArray<NetGeometryData>(Allocator.Temp);

            float bestScore = float.MinValue;
            for (int i = 0; i < entities.Length; i++)
            {
                if ((tracks[i].m_TrackType & TrackTypes.Subway) == 0)
                    continue;

                string name = "";
                if (_prefabSystem != null && _prefabSystem.TryGetPrefab<PrefabBase>(entities[i], out var pb) && pb != null)
                    name = pb.name ?? "";

                if (name.IndexOf("Station", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Outside", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                float score = geomDatas[i].m_DefaultWidth * 10f;
                if (name.IndexOf("Oneway", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("One-Way", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score -= 500f;
                }
                if (name.Equals("Subway Track", StringComparison.OrdinalIgnoreCase) ||
                    name.IndexOf("Double", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 200f;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    trackPrefab = entities[i];
                    prefabName = name;
                }
            }

            return trackPrefab != Entity.Null;
        }

        private string GetBuildingLabel(Entity entity, string fallback)
        {
            if (entity == Entity.Null || !EntityManager.Exists(entity))
                return fallback;

            if (_nameSystem != null)
            {
                try
                {
                    string rendered = _nameSystem.GetRenderedLabelName(entity);
                    if (!string.IsNullOrWhiteSpace(rendered))
                        return rendered;
                }
                catch { }
            }

            return fallback;
        }

        private bool IsPointInDistrict(Entity districtFilter, float3 pos)
        {
            if (districtFilter == Entity.Null)
                return true;

            if (!EntityManager.HasBuffer<Game.Areas.Triangle>(districtFilter) || !EntityManager.HasBuffer<Game.Areas.Node>(districtFilter))
                return false;

            var triangles = EntityManager.GetBuffer<Game.Areas.Triangle>(districtFilter);
            var nodes = EntityManager.GetBuffer<Game.Areas.Node>(districtFilter);
            float2 pt = pos.xz;

            for (int t = 0; t < triangles.Length; t++)
            {
                var tri = triangles[t];
                float2 a = nodes[tri.m_Indices.x].m_Position.xz;
                float2 b = nodes[tri.m_Indices.y].m_Position.xz;
                float2 c = nodes[tri.m_Indices.z].m_Position.xz;
                if (IsPointInTriangle2D(pt, a, b, c))
                    return true;
            }
            return false;
        }

        private static bool IsPointInTriangle2D(float2 p, float2 a, float2 b, float2 c)
        {
            float s = (a.x - c.x) * (p.y - c.y) - (a.y - c.y) * (p.x - c.x);
            float t = (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
            if ((s < 0f) != (t < 0f) && s != 0f && t != 0f)
                return false;
            float d = (c.x - b.x) * (p.y - b.y) - (c.y - b.y) * (p.x - b.x);
            return d == 0f || (d < 0f) == (s + t <= 0f);
        }
    }
}
