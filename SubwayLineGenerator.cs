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
using Game.Routes;
using Game.Tools;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Color = UnityEngine.Color;

namespace AutoSubwayLines
{
    public partial class SubwayLineGenerator : GameSystemBase
    {
        private static readonly ILog log = LogManager.GetLogger($"{nameof(AutoSubwayLines)}.{nameof(SubwayLineGenerator)}");

        private enum GenerationStage
        {
            Idle,
            InstantiatingRoutes,
            SettlingRoutes
        }

        public List<PlannedRoute> PlannedRoutes { get; } = new List<PlannedRoute>();
        public NetworkHealthSummary LatestDiagnostics { get; private set; } = new NetworkHealthSummary();
        public int PlanRevision { get; private set; }
        public int PlanVariantCounter { get; private set; }
        public string PlanStatus { get; private set; } = "idle"; // idle, planning, ready, building, done
        public string ProgressText { get; private set; } = "";
        public string CustomizationStatus { get; private set; } = "";
        public float ProgressPercent { get; private set; }
        public bool HasPlan => PlannedRoutes.Count > 0;
        public Entity ScopedDistrictEntity { get; private set; } = Entity.Null;

        private SubwayNetworkScanner _scanner;
        private SubwayDepotFinderSystem _depotFinder;
        private SubwayNetworkAssigner _assigner;
        private PrefabSystem _prefabSystem;
        private NameSystem _nameSystem;

        private EntityQuery _subwayLinePrefabQuery;
        private EntityQuery _subwayVehiclePrefabQuery;
        private EntityQuery _existingSubwayRouteQuery;
        private EntityQuery _existingSubwayStopQuery;
        private EntityQuery _districtQuery;

        private GenerationStage _stage = GenerationStage.Idle;
        private int _stageWaitFrames = 0;
        private int _pendingRouteCursor = 0;
        private int _verifyPass = 0;
        private int _verifyPendingWaitPasses = 0;
        private bool _assetsDiscoveredOnce = false;
        private int _warmupFrames = 0;
        private bool _autoPlanTriggeredOnLoad = false;

        // Deferred action requests queued from UIUpdate and executed safely in Modification1
        private bool _reqRefreshDiagnostics;
        private bool _reqCalculatePlan;
        private bool _reqIncrementVariant;
        private Entity _reqDistrict = Entity.Null;
        private bool _reqBuildPlan;
        private bool _reqDiscardPlan;
        private bool _reqDeleteAll;
        private bool _reqRepairLines;
        private bool _reqApplySubwayType;
        private Entity _reqApplySubwayDistrict = Entity.Null;
        private bool _reqApplyTicketPrice;
        private Entity _reqApplyPriceDistrict = Entity.Null;

        private readonly List<Entity> _createdRouteEntities = new List<Entity>();
        private readonly Dictionary<Entity, List<Entity>> _deferredRouteVehicles = new Dictionary<Entity, List<Entity>>();
        private readonly Dictionary<Entity, int> _deferredRoutePrices = new Dictionary<Entity, int>();

        private static readonly Color[] VibrantRainbowPalette =
        {
            new Color(0.92f, 0.26f, 0.21f, 1f), // Crimson Red
            new Color(0.13f, 0.59f, 0.95f, 1f), // Metro Blue
            new Color(0.18f, 0.75f, 0.45f, 1f), // Emerald Green
            new Color(0.98f, 0.55f, 0.12f, 1f), // Signal Amber
            new Color(0.61f, 0.35f, 0.86f, 1f), // Violet
            new Color(0.06f, 0.73f, 0.78f, 1f), // Cyan
            new Color(0.93f, 0.28f, 0.60f, 1f), // Magenta
            new Color(0.55f, 0.78f, 0.16f, 1f), // Lime
            new Color(0.32f, 0.43f, 0.96f, 1f), // Indigo
            new Color(0.95f, 0.44f, 0.24f, 1f), // Tangerine
            new Color(0.10f, 0.64f, 0.60f, 1f), // Teal
            new Color(0.84f, 0.24f, 0.72f, 1f), // Orchid
        };

        private static readonly Color[] StationFamilyBases =
        {
            new Color(0.14f, 0.56f, 0.92f, 1f), // Metro Blue
            new Color(0.90f, 0.28f, 0.24f, 1f), // Red Line
            new Color(0.16f, 0.72f, 0.44f, 1f), // Green Line
            new Color(0.96f, 0.58f, 0.10f, 1f), // Gold Line
            new Color(0.58f, 0.34f, 0.85f, 1f), // Purple Line
            new Color(0.07f, 0.72f, 0.77f, 1f), // Aqua Line
        };

        protected override void OnCreate()
        {
            base.OnCreate();

            _scanner = World.GetOrCreateSystemManaged<SubwayNetworkScanner>();
            _depotFinder = World.GetOrCreateSystemManaged<SubwayDepotFinderSystem>();
            _assigner = World.GetOrCreateSystemManaged<SubwayNetworkAssigner>();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _nameSystem = World.GetOrCreateSystemManaged<NameSystem>();

            _subwayLinePrefabQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabData>(),
                    ComponentType.ReadOnly<RouteData>(),
                    ComponentType.ReadOnly<TransportLineData>()
                }
            });

            _subwayVehiclePrefabQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabData>(),
                    ComponentType.ReadOnly<VehicleData>(),
                    ComponentType.ReadOnly<ObjectData>(),
                    ComponentType.ReadOnly<TrainData>(),
                    ComponentType.ReadOnly<PublicTransportVehicleData>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Locked>(),
                    ComponentType.ReadOnly<PlaceholderObjectData>()
                }
            });

            _existingSubwayRouteQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Route>(),
                    ComponentType.ReadOnly<TransportLine>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _existingSubwayStopQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Routes.TransportStop>(),
                    ComponentType.ReadOnly<Game.Routes.SubwayStop>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>()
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
        }

        protected override void OnGameLoaded(Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);

            PlannedRoutes.Clear();
            LatestDiagnostics = new NetworkHealthSummary();
            PlanStatus = "idle";
            ProgressText = "";
            CustomizationStatus = "";
            ProgressPercent = 0f;
            PlanVariantCounter = 0;
            ScopedDistrictEntity = Entity.Null;

            _stage = GenerationStage.Idle;
            _stageWaitFrames = 0;
            _pendingRouteCursor = 0;
            _verifyPass = 0;
            _verifyPendingWaitPasses = 0;
            _assetsDiscoveredOnce = false;
            _warmupFrames = 0;
            _autoPlanTriggeredOnLoad = false;

            _reqRefreshDiagnostics = false;
            _reqCalculatePlan = false;
            _reqBuildPlan = false;
            _reqDiscardPlan = false;
            _reqDeleteAll = false;
            _reqRepairLines = false;
            _reqApplySubwayType = false;
            _reqApplyTicketPrice = false;
            _createdRouteEntities.Clear();
            _deferredRouteVehicles.Clear();
            _deferredRoutePrices.Clear();
            ClearDeferredEndFrameActions();

            _scanner?.MarkDirty();
            PlanRevision++;
        }

        protected override void OnUpdate()
        {
            if (!_assetsDiscoveredOnce && ++_warmupFrames >= 30)
            {
                _assetsDiscoveredOnce = true;
                UpdateDiscoveredPrefabs();
                RefreshDiagnosticsInternal();

                if (!_autoPlanTriggeredOnLoad &&
                    Mod.setting != null &&
                    Mod.setting.AutoGenerateOnLoad &&
                    LatestDiagnostics != null &&
                    LatestDiagnostics.CanPlan)
                {
                    _autoPlanTriggeredOnLoad = true;
                    _reqCalculatePlan = true;
                    _reqIncrementVariant = false;
                    _reqDistrict = Entity.Null;
                }
            }

            if (_stage != GenerationStage.Idle)
            {
                AdvanceBuildPipeline();
                return;
            }

            if (_reqDiscardPlan)
            {
                _reqDiscardPlan = false;
                PlannedRoutes.Clear();
                PlanStatus = "idle";
                ProgressPercent = 0f;
                ProgressText = ModLocalization.Translate("AutoSubwayLines.Status.PlanDiscarded", "Subway plan discarded.");
                PlanRevision++;
            }

            if (_reqRefreshDiagnostics)
            {
                _reqRefreshDiagnostics = false;
                UpdateDiscoveredPrefabs();
                RefreshDiagnosticsInternal();
                PlanRevision++;
            }

            if (_reqDeleteAll)
            {
                _reqDeleteAll = false;
                ExecuteDeleteAllLines();
            }

            if (_reqRepairLines)
            {
                _reqRepairLines = false;
                ExecuteRepairBrokenLines();
            }

            if (_reqApplySubwayType)
            {
                _reqApplySubwayType = false;
                ExecuteApplySubwayTypeToExistingLines(_reqApplySubwayDistrict);
            }

            if (_reqApplyTicketPrice)
            {
                _reqApplyTicketPrice = false;
                ExecuteApplyTicketPriceToExistingLines(_reqApplyPriceDistrict);
            }

            if (_reqCalculatePlan)
            {
                _reqCalculatePlan = false;
                ExecuteCalculatePlan(_reqDistrict, _reqIncrementVariant);
            }

            if (_reqBuildPlan)
            {
                _reqBuildPlan = false;
                StartBuildPlan();
            }

            ProcessDeferredLineCustomization();
        }

        public void RequestRefreshDiagnostics()
        {
            _reqRefreshDiagnostics = true;
        }

        public void RequestCalculatePlan(Entity districtEntity, bool incrementVariant)
        {
            _reqDistrict = districtEntity;
            _reqIncrementVariant = incrementVariant;
            _reqCalculatePlan = true;
            PlanStatus = "planning";
            ProgressPercent = 0.05f;
            ProgressText = incrementVariant
                ? ModLocalization.Format("AutoSubwayLines.Status.PlanningVariant", "Calculating alternative metro network (Variant #{0})...", PlanVariantCounter + 1)
                : ModLocalization.Translate("AutoSubwayLines.Status.PlanningCorridors", "Scanning subway tracks and planning station routes...");
            PlanRevision++;
        }

        public void RequestBuildPlan()
        {
            if (PlannedRoutes.Count == 0 || _stage != GenerationStage.Idle)
                return;
            _reqBuildPlan = true;
        }

        public void RequestDiscardPlan()
        {
            _reqDiscardPlan = true;
        }

        public void RequestDeleteAllLines()
        {
            _reqDeleteAll = true;
        }

        public void RequestRepairBrokenLines()
        {
            _reqRepairLines = true;
        }

        public void RequestApplySubwayTypeToExisting(Entity districtEntity)
        {
            _reqApplySubwayDistrict = districtEntity;
            _reqApplySubwayType = true;
        }

        public void RequestApplyTicketPriceToExisting(Entity districtEntity)
        {
            _reqApplyPriceDistrict = districtEntity;
            _reqApplyTicketPrice = true;
        }

        public void ToggleRoute(int routeId, bool enabled)
        {
            for (int i = 0; i < PlannedRoutes.Count; i++)
            {
                if (PlannedRoutes[i].RouteId == routeId)
                {
                    PlannedRoutes[i].Enabled = enabled;
                    PlanRevision++;
                    return;
                }
            }
        }

        public void ToggleStop(int routeId, string stopId, bool enabled)
        {
            for (int r = 0; r < PlannedRoutes.Count; r++)
            {
                if (PlannedRoutes[r].RouteId != routeId)
                    continue;

                var stops = PlannedRoutes[r].Stops;
                for (int s = 0; s < stops.Count; s++)
                {
                    if (stops[s].StopId == stopId)
                    {
                        stops[s].Enabled = enabled;
                        PlanRevision++;
                        return;
                    }
                }
            }
        }

        public void UpdatePlanColors(Setting.LineColorMode mode)
        {
            if (PlannedRoutes.Count == 0)
                return;

            if (mode == Setting.LineColorMode.RandomRainbow)
            {
                for (int i = 0; i < PlannedRoutes.Count; i++)
                {
                    Color c = VibrantRainbowPalette[i % VibrantRainbowPalette.Length];
                    SetRouteColor(PlannedRoutes[i], c);
                }
            }
            else
            {
                var hubGroups = new Dictionary<int, List<PlannedRoute>>();
                for (int i = 0; i < PlannedRoutes.Count; i++)
                {
                    int hubKey = PlannedRoutes[i].HubEntityIndex;
                    if (!hubGroups.TryGetValue(hubKey, out var list))
                    {
                        list = new List<PlannedRoute>();
                        hubGroups[hubKey] = list;
                    }
                    list.Add(PlannedRoutes[i]);
                }

                int hubIdx = 0;
                foreach (var kvp in hubGroups)
                {
                    Color baseCol = StationFamilyBases[hubIdx % StationFamilyBases.Length];
                    Color.RGBToHSV(baseCol, out float h, out float s, out float v);

                    var list = kvp.Value;
                    for (int k = 0; k < list.Count; k++)
                    {
                        float hueShift = (h + k * 0.045f) % 1f;
                        float sat = math.clamp(s - (k % 2) * 0.08f, 0.55f, 0.96f);
                        float val = math.clamp(v - (k % 3) * 0.09f, 0.60f, 0.98f);
                        Color varied = Color.HSVToRGB(hueShift, sat, val);
                        SetRouteColor(list[k], varied);
                    }
                    hubIdx++;
                }
            }

            PlanRevision++;
        }

        private static void SetRouteColor(PlannedRoute route, Color color)
        {
            byte r = (byte)math.clamp((int)math.round(color.r * 255f), 0, 255);
            byte g = (byte)math.clamp((int)math.round(color.g * 255f), 0, 255);
            byte b = (byte)math.clamp((int)math.round(color.b * 255f), 0, 255);
            route.ColorR = r;
            route.ColorG = g;
            route.ColorB = b;
            route.ColorHex = $"#{r:X2}{g:X2}{b:X2}";
        }

        private void RefreshDiagnosticsInternal()
        {
            var summary = _assigner.AnalyzeNow();
            summary.ExistingLineCount = CountExistingSubwayLines();

            var servedStops = GetStopsAlreadyOnActiveSubwayLines();
            int unserved = 0;
            using (var stops = _existingSubwayStopQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < stops.Length; i++)
                {
                    if (!servedStops.Contains(stops[i]))
                        unserved++;
                }
            }
            summary.UnservedPlatformCount = unserved;
            LatestDiagnostics = summary;
        }

        private int CountExistingSubwayLines()
        {
            int count = 0;
            using var routes = _existingSubwayRouteQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < routes.Length; i++)
            {
                if (IsSubwayRouteEntity(routes[i]))
                    count++;
            }
            return count;
        }

        private bool IsSubwayRouteEntity(Entity routeEntity)
        {
            if (routeEntity == Entity.Null || !EntityManager.Exists(routeEntity))
                return false;

            if (!EntityManager.HasComponent<PrefabRef>(routeEntity))
                return false;

            Entity prefab = EntityManager.GetComponentData<PrefabRef>(routeEntity).m_Prefab;
            if (prefab == Entity.Null || !EntityManager.HasComponent<TransportLineData>(prefab))
                return false;

            var tld = EntityManager.GetComponentData<TransportLineData>(prefab);
            return tld.m_TransportType == TransportType.Subway && tld.m_PassengerTransport;
        }

        private string GetPrefabName(Entity prefabEntity)
        {
            if (prefabEntity == Entity.Null || _prefabSystem == null)
                return null;

            if (_prefabSystem.TryGetPrefab<PrefabBase>(prefabEntity, out var prefab) && prefab != null)
                return prefab.name;

            return null;
        }

        private string GetEntityLabel(Entity entity, string fallback)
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
                catch
                {
                }
            }

            if (EntityManager.HasComponent<PrefabRef>(entity))
            {
                string pName = GetPrefabName(EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab);
                if (!string.IsNullOrEmpty(pName))
                    return pName;
            }

            return fallback;
        }

        private string GetDistrictDisplayName(Entity districtEntity)
        {
            if (districtEntity == Entity.Null)
                return ModLocalization.Translate("AutoSubwayLines.Status.AllCity", "All City");

            return GetEntityLabel(districtEntity, ModLocalization.Format("AutoSubwayLines.Status.DistrictFallback", "District {0}", districtEntity.Index));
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

        private bool IsEdgeInDistrict(Entity edgeEntity, Entity districtFilter)
        {
            if (districtFilter == Entity.Null)
                return true;

            if (EntityManager.HasComponent<BorderDistrict>(edgeEntity))
            {
                var bd = EntityManager.GetComponentData<BorderDistrict>(edgeEntity);
                if (bd.m_Left == districtFilter || bd.m_Right == districtFilter)
                    return true;
            }

            if (EntityManager.HasComponent<Curve>(edgeEntity))
            {
                var curve = EntityManager.GetComponentData<Curve>(edgeEntity);
                if (IsPointInDistrict(districtFilter, MathUtils.Position(curve.m_Bezier, 0.5f)))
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

        private Entity ResolveStopEntityByIndex(int entityIndex)
        {
            if (entityIndex <= 0)
                return Entity.Null;

            using var stops = _existingSubwayStopQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < stops.Length; i++)
            {
                if (stops[i].Index == entityIndex)
                    return stops[i];
            }
            return Entity.Null;
        }
    }
}
