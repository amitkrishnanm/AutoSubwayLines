using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Areas;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Routes;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoSubwayLines
{
    public partial class SubwayLineGenerator
    {
        private class PlatformSlot
        {
            public string SlotId;
            public Entity StopEntity;
            public Entity StationHubEntity;
            public string StationKey;
            public int IslandId;
            public int PrimaryStateId;
            public List<int> MatchingStateIds = new List<int>(2);
            public Entity EdgeEntity;
            public float3 Position;
            public float3 Forward;
            public string Name;
            public string PlacementKind; // "Station" or "Platform"
            public bool IsTwoway;
            public bool InSelectedDistrict;
            public Entity DistrictEntity;
            public string DistrictName = "";
            public bool Covered;
        }

        private struct ExistingSubwayAnchor
        {
            public Entity StopEntity;
            public Entity AttachedEdge;
            public Entity RouteStartLane;
            public Entity RouteEndLane;
            public float3 Position;
            public float3 Forward;
            public bool IsStationBay;
            public Entity OwnerHub;
            public string Name;
        }

        private void ExecuteCalculatePlan(Entity districtEntity, bool incrementVariant)
        {
            ScopedDistrictEntity = districtEntity;
            if (incrementVariant)
                PlanVariantCounter++;
            else
                PlanVariantCounter = 1;

            PlannedRoutes.Clear();

            var health = _assigner.AnalyzeNow();
            health.ExistingLineCount = CountExistingSubwayLines();
            var activeServedStops = GetStopsAlreadyOnActiveSubwayLines();

            var anchors = CollectExistingSubwayAnchors();
            var allSlots = new List<PlatformSlot>();
            var slotsByStateId = new Dictionary<int, List<PlatformSlot>>();
            BuildPlatformSlots(districtEntity, anchors, allSlots, slotsByStateId);

            int unservedCount = 0;
            for (int i = 0; i < anchors.Count; i++)
            {
                if (!activeServedStops.Contains(anchors[i].StopEntity))
                    unservedCount++;
            }
            health.UnservedPlatformCount = unservedCount;
            LatestDiagnostics = health;

            if (!health.CanPlan)
            {
                PlanStatus = "idle";
                ProgressText = health.PrimaryWarning;
                ProgressPercent = 0f;
                PlanRevision++;
                return;
            }

            if (!TryFindSubwayLinePrefab(out _, out _))
            {
                PlanStatus = "idle";
                ProgressText = ModLocalization.Translate("AutoSubwayLines.Status.ErrNoLinePrefab", "Error: Subway line prefab not found.");
                PlanRevision++;
                return;
            }

            int minStations = math.max(2, Mod.setting != null ? Mod.setting.MinStationsPerLine : 2);
            int maxStations = math.max(minStations, Mod.setting != null ? Mod.setting.MaxStationsPerLine : 14);
            float maxLength = math.max(1000f, Mod.setting != null ? Mod.setting.MaxRouteLength : 25000f);
            bool preferLoops = Mod.setting == null || Mod.setting.PreferLoopRoutes;
            bool allowReversals = Mod.setting == null || Mod.setting.AllowTerminusReversals;
            bool connectHubs = Mod.setting != null && Mod.setting.ConnectInterchangeHubs;
            bool skipServed = Mod.setting == null || Mod.setting.SkipServedStations;

            int districtSlotCount = 0;
            var distinctStationKeys = new HashSet<string>();
            for (int i = 0; i < allSlots.Count; i++)
            {
                var sl = allSlots[i];
                if (!sl.InSelectedDistrict)
                    continue;
                districtSlotCount++;
                distinctStationKeys.Add(sl.StationKey);
            }

            if (districtSlotCount < 2 || distinctStationKeys.Count < 2)
            {
                PlanStatus = "idle";
                string scopeName = GetDistrictDisplayName(districtEntity);
                ProgressText = districtEntity != Entity.Null
                    ? ModLocalization.Format("AutoSubwayLines.Status.DistrictTooFewStations", "District '{0}' has fewer than 2 reachable subway stations connected to a Subway Yard.", scopeName)
                    : ModLocalization.Translate("AutoSubwayLines.Status.CityTooFewStations", "Fewer than 2 reachable subway stations connected to a Subway Yard could be resolved.");
                PlanRevision++;
                return;
            }

            int uncoveredInScope = 0;
            if (skipServed)
            {
                for (int i = 0; i < allSlots.Count; i++)
                {
                    if (activeServedStops.Contains(allSlots[i].StopEntity))
                        allSlots[i].Covered = true;
                    else if (allSlots[i].InSelectedDistrict)
                        uncoveredInScope++;
                }
            }

            if (uncoveredInScope == 0)
            {
                // All platforms already have lines — unlock all in scope so user can plan fresh metro layouts
                for (int i = 0; i < allSlots.Count; i++)
                    allSlots[i].Covered = false;
            }

            int nextRouteNum = GetNextAvailableLineNumber();
            int variantSeed = PlanVariantCounter - 1;
            var routes = new List<PlannedRoute>();
            var slotsById = new Dictionary<string, PlatformSlot>(allSlots.Count);
            for (int i = 0; i < allSlots.Count; i++)
                slotsById[allSlots[i].SlotId] = allSlots[i];

            if (connectHubs)
            {
                BuildHubExpressRoutes(allSlots, slotsByStateId, slotsById, routes, ref nextRouteNum, minStations, maxStations, maxLength, allowReversals);
            }

            BuildMetroNetworkRoutes(allSlots, slotsByStateId, slotsById, routes, ref nextRouteNum, minStations, maxStations, maxLength, preferLoops, allowReversals, variantSeed);

            if (routes.Count == 0)
            {
                PlanStatus = "idle";
                ProgressText = ModLocalization.Translate("AutoSubwayLines.Status.NoValidRoutes",
                    "No valid metro routes could be formed between stations: ensure stations are connected in both directions or enable crossovers / two-way terminal reversals.");
                ProgressPercent = 0f;
                PlanRevision++;
                return;
            }

            PlannedRoutes.AddRange(routes);
            UpdatePlanColors(Mod.setting != null ? Mod.setting.LineColoring : Setting.LineColorMode.PerStation);

            int totalStopsPlanned = 0;
            for (int i = 0; i < PlannedRoutes.Count; i++)
                totalStopsPlanned += PlannedRoutes[i].Stops.Count;

            PlanStatus = "ready";
            ProgressPercent = 1f;
            int totalIssues = health.DisconnectedIslandCount + health.UnreachableStationCount + health.DeadEndStubCount;
            if (totalIssues > 0)
            {
                ProgressText = ModLocalization.Format("AutoSubwayLines.Status.PreviewReadyWarn",
                    "Preview Ready: {0} metro line(s) ({1} platform stops) · {2} track/station issue(s).",
                    PlannedRoutes.Count, totalStopsPlanned, totalIssues);
            }
            else
            {
                ProgressText = ModLocalization.Format("AutoSubwayLines.Status.PreviewReady",
                    "Preview Ready: {0} metro line(s) proposed ({1} platform stops).", PlannedRoutes.Count, totalStopsPlanned);
            }

            PlanRevision++;
            log.Info($"Subway plan ready: {PlannedRoutes.Count} route(s), {totalStopsPlanned} stop(s), {totalIssues} diagnostic(s).");
        }

        private HashSet<Entity> GetStopsAlreadyOnActiveSubwayLines()
        {
            var served = new HashSet<Entity>();
            using var routes = _existingSubwayRouteQuery.ToEntityArray(Allocator.Temp);
            for (int r = 0; r < routes.Length; r++)
            {
                Entity routeEnt = routes[r];
                if (!IsSubwayRouteEntity(routeEnt) || !EntityManager.HasBuffer<RouteWaypoint>(routeEnt))
                    continue;

                var wps = EntityManager.GetBuffer<RouteWaypoint>(routeEnt);
                for (int w = 0; w < wps.Length; w++)
                {
                    Entity wp = wps[w].m_Waypoint;
                    if (wp != Entity.Null && EntityManager.HasComponent<Connected>(wp))
                    {
                        Entity st = EntityManager.GetComponentData<Connected>(wp).m_Connected;
                        if (st != Entity.Null)
                            served.Add(st);
                    }
                }
            }
            return served;
        }

        private List<ExistingSubwayAnchor> CollectExistingSubwayAnchors()
        {
            var anchors = new List<ExistingSubwayAnchor>();
            using var stops = _existingSubwayStopQuery.ToEntityArray(Allocator.Temp);

            for (int i = 0; i < stops.Length; i++)
            {
                Entity stopEnt = stops[i];
                if (!EntityManager.HasComponent<Game.Objects.Transform>(stopEnt))
                    continue;

                var tform = EntityManager.GetComponentData<Game.Objects.Transform>(stopEnt);
                Entity attachedEdge = Entity.Null;
                if (EntityManager.HasComponent<Attached>(stopEnt))
                    attachedEdge = EntityManager.GetComponentData<Attached>(stopEnt).m_Parent;

                Entity startLane = Entity.Null;
                Entity endLane = Entity.Null;
                if (EntityManager.HasComponent<RouteLane>(stopEnt))
                {
                    var rl = EntityManager.GetComponentData<RouteLane>(stopEnt);
                    startLane = rl.m_StartLane;
                    endLane = rl.m_EndLane;
                }

                Entity ownerHub = FindOwnerStationBuilding(stopEnt);
                bool isStation = ownerHub != Entity.Null;
                string fallbackLabel = isStation
                    ? ModLocalization.Translate("AutoSubwayLines.Status.StationBay", "Subway Station")
                    : ModLocalization.Translate("AutoSubwayLines.Status.PlatformStop", "Subway Platform");

                string displayName = isStation
                    ? GetEntityLabel(ownerHub, fallbackLabel)
                    : GetEntityLabel(stopEnt, fallbackLabel);

                anchors.Add(new ExistingSubwayAnchor
                {
                    StopEntity = stopEnt,
                    AttachedEdge = attachedEdge,
                    RouteStartLane = startLane,
                    RouteEndLane = endLane,
                    Position = tform.m_Position,
                    Forward = math.mul(tform.m_Rotation, new float3(0f, 0f, 1f)),
                    IsStationBay = isStation,
                    OwnerHub = ownerHub,
                    Name = displayName
                });
            }

            return anchors;
        }

        private Entity FindOwnerStationBuilding(Entity entity)
        {
            Entity cur = entity;
            int safety = 0;
            while (safety++ < 8 && EntityManager.HasComponent<Owner>(cur))
            {
                Entity owner = EntityManager.GetComponentData<Owner>(cur).m_Owner;
                if (owner == Entity.Null || !EntityManager.Exists(owner))
                    break;
                if (EntityManager.HasComponent<Game.Buildings.Building>(owner) &&
                    !EntityManager.HasComponent<Game.Objects.OutsideConnection>(owner))
                {
                    return owner;
                }
                cur = owner;
            }
            return Entity.Null;
        }

        private void BuildPlatformSlots(
            Entity districtFilter,
            List<ExistingSubwayAnchor> anchors,
            List<PlatformSlot> allSlots,
            Dictionary<int, List<PlatformSlot>> slotsByStateId)
        {
            for (int a = 0; a < anchors.Count; a++)
            {
                var anc = anchors[a];
                var matchedStates = MatchAnchorToValidLaneStates(anc);
                if (matchedStates.Count == 0)
                    continue;

                int primaryState = matchedStates[0];
                var st = _scanner.LaneStates[primaryState];
                int islandId = _scanner.SubwayEdges[st.EdgeIndex].IslandId;

                bool inDistrict = districtFilter == Entity.Null ||
                                  IsStopOrStationInDistrict(districtFilter, anc.StopEntity, anc.OwnerHub, anc.Position, anc.AttachedEdge);

                string stationKey = anc.OwnerHub != Entity.Null
                    ? $"hub_{anc.OwnerHub.Index}"
                    : $"stop_{anc.StopEntity.Index}";

                Entity slotDistrict = ResolveStopDistrictEntity(anc.StopEntity, anc.OwnerHub, anc.Position, out string slotDistrictName);

                var slot = new PlatformSlot
                {
                    SlotId = $"sub_{anc.StopEntity.Index}",
                    StopEntity = anc.StopEntity,
                    StationHubEntity = anc.OwnerHub,
                    StationKey = stationKey,
                    IslandId = islandId,
                    PrimaryStateId = primaryState,
                    MatchingStateIds = matchedStates,
                    EdgeEntity = st.EdgeEntity,
                    Position = anc.Position,
                    Forward = math.normalizesafe(st.ExitPos - st.EntryPos, new float3(0f, 0f, 1f)),
                    Name = anc.Name,
                    PlacementKind = anc.IsStationBay ? "Station" : "Platform",
                    IsTwoway = st.IsTwoway,
                    InSelectedDistrict = inDistrict,
                    DistrictEntity = slotDistrict,
                    DistrictName = slotDistrictName
                };

                allSlots.Add(slot);
                for (int m = 0; m < matchedStates.Count; m++)
                {
                    int stateId = matchedStates[m];
                    if (!slotsByStateId.TryGetValue(stateId, out var list))
                    {
                        list = new List<PlatformSlot>(2);
                        slotsByStateId[stateId] = list;
                    }
                    list.Add(slot);
                }
            }
        }

        private bool IsStopOrStationInDistrict(Entity districtFilter, Entity stopEntity, Entity ownerHub, float3 pos, Entity attachedEdge)
        {
            if (EntityManager.HasComponent<CurrentDistrict>(stopEntity) &&
                EntityManager.GetComponentData<CurrentDistrict>(stopEntity).m_District == districtFilter)
                return true;

            if (ownerHub != Entity.Null && EntityManager.HasComponent<CurrentDistrict>(ownerHub) &&
                EntityManager.GetComponentData<CurrentDistrict>(ownerHub).m_District == districtFilter)
                return true;

            if (IsPointInDistrict(districtFilter, pos))
                return true;

            if (ownerHub != Entity.Null && EntityManager.HasComponent<Game.Objects.Transform>(ownerHub) &&
                IsPointInDistrict(districtFilter, EntityManager.GetComponentData<Game.Objects.Transform>(ownerHub).m_Position))
                return true;

            if (attachedEdge != Entity.Null && IsEdgeInDistrict(attachedEdge, districtFilter))
                return true;

            return false;
        }

        private Entity ResolveStopDistrictEntity(Entity stopEntity, Entity ownerHub, float3 pos, out string districtName)
        {
            districtName = "";
            if (stopEntity != Entity.Null && EntityManager.HasComponent<CurrentDistrict>(stopEntity))
            {
                Entity d = EntityManager.GetComponentData<CurrentDistrict>(stopEntity).m_District;
                if (d != Entity.Null)
                {
                    districtName = GetDistrictDisplayName(d);
                    return d;
                }
            }
            if (ownerHub != Entity.Null && EntityManager.HasComponent<CurrentDistrict>(ownerHub))
            {
                Entity d = EntityManager.GetComponentData<CurrentDistrict>(ownerHub).m_District;
                if (d != Entity.Null)
                {
                    districtName = GetDistrictDisplayName(d);
                    return d;
                }
            }
            if (!_districtQuery.IsEmptyIgnoreFilter)
            {
                using var districts = _districtQuery.ToEntityArray(Allocator.Temp);
                for (int i = 0; i < districts.Length; i++)
                {
                    if (IsPointInDistrict(districts[i], pos))
                    {
                        districtName = GetDistrictDisplayName(districts[i]);
                        return districts[i];
                    }
                }
            }
            return Entity.Null;
        }

        private List<int> MatchAnchorToValidLaneStates(ExistingSubwayAnchor anc)
        {
            var matched = new List<int>(2);

            // 1. Exact RouteLane match (supports Twoway platforms matching both travel directions)
            void TryMatchLaneEntity(Entity laneEnt)
            {
                if (laneEnt == Entity.Null || !_scanner.LaneEntityToStates.TryGetValue(laneEnt, out var stateIds))
                    return;
                for (int i = 0; i < stateIds.Count; i++)
                {
                    int stId = stateIds[i];
                    if (_assigner.StateValidRoundTrip[stId] && !matched.Contains(stId))
                        matched.Add(stId);
                }
            }

            TryMatchLaneEntity(anc.RouteStartLane);
            if (anc.RouteEndLane != anc.RouteStartLane)
                TryMatchLaneEntity(anc.RouteEndLane);

            if (matched.Count > 0)
                return matched;

            // 2. Match Attached.m_Parent track edge, picking closest directional lane(s) in 3D
            int bestState = -1;
            float bestDistSq = float.MaxValue;

            for (int i = 0; i < _scanner.LaneStates.Count; i++)
            {
                if (!_assigner.StateValidRoundTrip[i])
                    continue;

                var st = _scanner.LaneStates[i];
                if (anc.AttachedEdge != Entity.Null && st.EdgeEntity == anc.AttachedEdge)
                {
                    float d3 = math.distancesq(st.MidPos, anc.Position);
                    if (d3 < bestDistSq)
                    {
                        bestDistSq = d3;
                        bestState = i;
                    }
                }
            }

            if (bestState >= 0)
            {
                matched.Add(bestState);
                var chosen = _scanner.LaneStates[bestState];
                if (chosen.OppositeTwowayStateId >= 0 && _assigner.StateValidRoundTrip[chosen.OppositeTwowayStateId])
                    matched.Add(chosen.OppositeTwowayStateId);
                return matched;
            }

            // 3. Fallback 3D proximity search (respects vertical elevation separation between underground levels)
            float limitSq = 65f * 65f;
            for (int i = 0; i < _scanner.LaneStates.Count; i++)
            {
                if (!_assigner.StateValidRoundTrip[i])
                    continue;

                var st = _scanner.LaneStates[i];
                float d3 = math.distancesq(st.MidPos, anc.Position);
                if (d3 < limitSq && d3 < bestDistSq)
                {
                    bestDistSq = d3;
                    bestState = i;
                }
            }

            if (bestState >= 0)
            {
                matched.Add(bestState);
                var chosen = _scanner.LaneStates[bestState];
                if (chosen.OppositeTwowayStateId >= 0 && _assigner.StateValidRoundTrip[chosen.OppositeTwowayStateId])
                    matched.Add(chosen.OppositeTwowayStateId);
            }

            return matched;
        }

        private void BuildHubExpressRoutes(
            List<PlatformSlot> allSlots,
            Dictionary<int, List<PlatformSlot>> slotsByStateId,
            Dictionary<string, PlatformSlot> slotsById,
            List<PlannedRoute> routes,
            ref int nextRouteNum,
            int minStations,
            int maxStations,
            float maxLength,
            bool allowReversals)
        {
            var hubStations = new List<SubwayHubInfo>();
            for (int i = 0; i < _depotFinder.SubwayStations.Count; i++)
            {
                var st = _depotFinder.SubwayStations[i];
                if (st.IsInterchangeHub)
                    hubStations.Add(st);
            }

            if (hubStations.Count < 2)
                return;

            var hubToSlots = new Dictionary<Entity, List<PlatformSlot>>();
            for (int i = 0; i < allSlots.Count; i++)
            {
                var sl = allSlots[i];
                if (sl.StationHubEntity == Entity.Null || !sl.InSelectedDistrict)
                    continue;
                if (!hubToSlots.TryGetValue(sl.StationHubEntity, out var list))
                {
                    list = new List<PlatformSlot>();
                    hubToSlots[sl.StationHubEntity] = list;
                }
                list.Add(sl);
            }

            var paired = new HashSet<string>();
            for (int i = 0; i < hubStations.Count; i++)
            {
                var hubA = hubStations[i];
                if (!hubToSlots.TryGetValue(hubA.HubEntity, out var slotsA) || slotsA.Count == 0)
                    continue;

                SubwayHubInfo bestB = null;
                float bestDistSq = float.MaxValue;
                for (int j = i + 1; j < hubStations.Count; j++)
                {
                    var hubB = hubStations[j];
                    if (hubA.IslandId != hubB.IslandId || !hubToSlots.ContainsKey(hubB.HubEntity))
                        continue;

                    string pairKey = $"{hubA.HubEntity.Index}_{hubB.HubEntity.Index}";
                    if (paired.Contains(pairKey))
                        continue;

                    float dSq = math.distancesq(hubA.Position.xz, hubB.Position.xz);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestB = hubB;
                    }
                }

                if (bestB == null || !hubToSlots.TryGetValue(bestB.HubEntity, out var slotsB) || slotsB.Count == 0)
                    continue;

                if (TryBuildDirectRoundTripBetweenSlots(slotsA[0], slotsB[0], maxLength, allowReversals, out var cycle, out float totalLen))
                {
                    var planned = BuildPlannedRouteFromStateCycle(
                        cycle, totalLen, slotsByStateId, hubA.HubEntity, "HubExpress", nextRouteNum, minStations, maxStations);
                    if (planned != null)
                    {
                        routes.Add(planned);
                        nextRouteNum++;
                        MarkPlannedRouteSlotsCovered(planned, slotsById);
                        paired.Add($"{hubA.HubEntity.Index}_{bestB.HubEntity.Index}");
                    }
                }
            }
        }

        private void BuildMetroNetworkRoutes(
            List<PlatformSlot> allSlots,
            Dictionary<int, List<PlatformSlot>> slotsByStateId,
            Dictionary<string, PlatformSlot> slotsById,
            List<PlannedRoute> routes,
            ref int nextRouteNum,
            int minStations,
            int maxStations,
            float maxLength,
            bool preferLoops,
            bool allowReversals,
            int variantSeed)
        {
            const int MaxLinesPerPlan = 36;
            var routeStationOrders = new Dictionary<int, List<PlatformSlot>>();
            bool perDistrict = (Mod.setting == null || Mod.setting.PerDistrictLines) && ScopedDistrictEntity == Entity.Null;
            bool bidirLoops = Mod.setting != null && Mod.setting.BidirectionalRingLoops;

            if (perDistrict)
            {
                var districtBuckets = new Dictionary<Entity, (string name, HashSet<string> stationKeys)>();
                for (int i = 0; i < allSlots.Count; i++)
                {
                    var sl = allSlots[i];
                    if (sl.Covered || !sl.InSelectedDistrict || sl.DistrictEntity == Entity.Null)
                        continue;
                    if (!districtBuckets.TryGetValue(sl.DistrictEntity, out var entry))
                    {
                        entry = (sl.DistrictName, new HashSet<string>());
                        districtBuckets[sl.DistrictEntity] = entry;
                    }
                    entry.stationKeys.Add(sl.StationKey);
                }

                if (districtBuckets.Count >= 1)
                {
                    foreach (var kvp in districtBuckets)
                    {
                        if (routes.Count >= MaxLinesPerPlan)
                            break;
                        if (kvp.Value.stationKeys.Count < 2)
                            continue;

                        RunRoutePlanningPass(
                            allSlots, slotsByStateId, slotsById, routes, routeStationOrders,
                            ref nextRouteNum, minStations, maxStations, maxLength, preferLoops, allowReversals, bidirLoops, variantSeed,
                            kvp.Key, kvp.Value.name, MaxLinesPerPlan);
                    }
                }
            }

            // Fill remaining uncovered / outer-city stations across the network
            RunRoutePlanningPass(
                allSlots, slotsByStateId, slotsById, routes, routeStationOrders,
                ref nextRouteNum, minStations, maxStations, maxLength, preferLoops, allowReversals, bidirLoops, variantSeed,
                Entity.Null, "", MaxLinesPerPlan);

            // Guarantee every line on a shared track island connects to adjacent lines via at least one shared transfer station
            EnsureIslandTransferConnectivity(allSlots, slotsByStateId, slotsById, routes, routeStationOrders, ref nextRouteNum, minStations, maxStations, maxLength, allowReversals);
        }

        private void RunRoutePlanningPass(
            List<PlatformSlot> allSlots,
            Dictionary<int, List<PlatformSlot>> slotsByStateId,
            Dictionary<string, PlatformSlot> slotsById,
            List<PlannedRoute> routes,
            Dictionary<int, List<PlatformSlot>> routeStationOrders,
            ref int nextRouteNum,
            int minStations,
            int maxStations,
            float maxLength,
            bool preferLoops,
            bool allowReversals,
            bool bidirLoops,
            int variantSeed,
            Entity districtFilter,
            string districtName,
            int maxLinesPerPlan)
        {
            while (routes.Count < maxLinesPerPlan)
            {
                PlatformSlot seed = PickNextSeedSlot(allSlots, routes, variantSeed, districtFilter);
                if (seed == null)
                    break;

                bool built = false;

                if (preferLoops && TryBuildLoopRouteFromSeed(
                        seed, allSlots, slotsByStateId, routes, slotsById, minStations, maxStations, maxLength, allowReversals, variantSeed, districtFilter,
                        out var loopCycle, out float loopLen, out var loopOrder))
                {
                    Entity hubEnt = ResolveHubForCycle(loopCycle, seed.StationHubEntity);
                    var planned = BuildPlannedRouteFromStateCycle(
                        loopCycle, loopLen, slotsByStateId, hubEnt, "Loop", nextRouteNum, minStations, maxStations);
                    if (planned != null)
                    {
                        if (!string.IsNullOrEmpty(districtName))
                            planned.Name = $"{districtName} · {planned.Name}";
                        routes.Add(planned);
                        routeStationOrders[planned.RouteId] = loopOrder;
                        nextRouteNum++;
                        MarkStationCoverage(planned, allSlots, slotsById);
                        built = true;

                        if (bidirLoops && routes.Count < maxLinesPerPlan && loopOrder.Count >= 4 &&
                            TryBuildReverseLoopCycle(loopOrder, allSlots, maxLength, allowReversals, out var revCycle, out float revLen))
                        {
                            var revPlanned = BuildPlannedRouteFromStateCycle(
                                revCycle, revLen, slotsByStateId, hubEnt, "Loop", nextRouteNum, minStations, maxStations);
                            if (revPlanned != null)
                            {
                                revPlanned.Name = !string.IsNullOrEmpty(districtName)
                                    ? $"{districtName} · {revPlanned.Name} (CCW)"
                                    : $"{revPlanned.Name} (CCW)";
                                routes.Add(revPlanned);
                                var revOrder = new List<PlatformSlot>(loopOrder);
                                revOrder.Reverse();
                                routeStationOrders[revPlanned.RouteId] = revOrder;
                                nextRouteNum++;
                            }
                        }
                    }
                }

                if (!built && TryBuildCorridorRouteFromSeed(
                        seed, allSlots, slotsByStateId, routes, slotsById, minStations, maxStations, maxLength, allowReversals, variantSeed, districtFilter,
                        out var corrCycle, out float corrLen, out var corrOrder))
                {
                    Entity hubEnt = ResolveHubForCycle(corrCycle, seed.StationHubEntity);
                    var planned = BuildPlannedRouteFromStateCycle(
                        corrCycle, corrLen, slotsByStateId, hubEnt, "Corridor", nextRouteNum, minStations, maxStations);
                    if (planned != null)
                    {
                        if (!string.IsNullOrEmpty(districtName))
                            planned.Name = $"{districtName} · {planned.Name}";
                        routes.Add(planned);
                        routeStationOrders[planned.RouteId] = corrOrder;
                        nextRouteNum++;
                        MarkStationCoverage(planned, allSlots, slotsById);
                        built = true;
                    }
                }

                // Mark entire station covered so failed seeds do not stall the loop
                MarkSingleStationCovered(seed.StationKey, allSlots);
                if (!built)
                    seed.Covered = true;
            }
        }

        private bool TryBuildReverseLoopCycle(
            List<PlatformSlot> loopOrder,
            List<PlatformSlot> allSlots,
            float maxLength,
            bool allowReversals,
            out List<int> revCycle,
            out float revLen)
        {
            revCycle = null;
            revLen = 0f;
            if (loopOrder == null || loopOrder.Count < 4)
                return false;

            var revStations = new List<PlatformSlot>(loopOrder.Count + 1) { loopOrder[0] };
            for (int i = loopOrder.Count - 1; i >= 1; i--)
                revStations.Add(loopOrder[i]);

            int originState = loopOrder[0].MatchingStateIds.Count > 1
                ? loopOrder[0].MatchingStateIds[1]
                : loopOrder[0].PrimaryStateId;

            var states = new List<int> { originState };
            var usedForward = new HashSet<int>();
            float total = 0f;
            int curState = originState;

            for (int i = 1; i < revStations.Count; i++)
            {
                var dst = revStations[i];
                List<int> bestHop = null;
                float bestHopLen = float.MaxValue;
                for (int m = 0; m < dst.MatchingStateIds.Count; m++)
                {
                    if (TryFindShortestDirectedPath(curState, dst.MatchingStateIds[m], usedForward, maxLength * 0.45f, allowReversals, out var p, out float l))
                    {
                        if (l < bestHopLen) { bestHopLen = l; bestHop = p; }
                    }
                }
                if (bestHop == null) return false;
                AppendPathToChain(states, bestHop);
                for (int k = 1; k + 1 < bestHop.Count; k++)
                {
                    if (!_scanner.LaneStates[bestHop[k]].IsTwoway)
                        usedForward.Add(bestHop[k]);
                }
                total += bestHopLen;
                curState = bestHop[bestHop.Count - 1];
            }

            if (!TryFindShortestDirectedPath(curState, originState, usedForward, maxLength - total, allowReversals, out var closeLeg, out float closeLen))
                return false;

            AppendPathToChain(states, closeLeg);
            total += closeLen;
            if (total > maxLength || CycleContainsReversal(states))
                return false;

            revCycle = states;
            revLen = total;
            return true;
        }

        private PlatformSlot PickNextSeedSlot(List<PlatformSlot> allSlots, List<PlannedRoute> existingRoutes, int variantSeed, Entity districtFilter)
        {
            PlatformSlot best = null;
            float bestScore = float.MinValue;

            for (int i = 0; i < allSlots.Count; i++)
            {
                var sl = allSlots[i];
                if (sl.Covered || !sl.InSelectedDistrict)
                    continue;
                if (districtFilter != Entity.Null && sl.DistrictEntity != districtFilter)
                    continue;

                float distToHub = _assigner.EdgeDistanceToHub.TryGetValue(sl.EdgeEntity, out float d) ? d : 400f;
                float score = distToHub * 0.8f + (sl.IsTwoway ? 250f : 0f);

                // When routes already exist on this island, prefer growing adjacent to an already-covered boundary station
                float nearestCoveredDist = float.MaxValue;
                for (int k = 0; k < allSlots.Count; k++)
                {
                    var other = allSlots[k];
                    if (other.IslandId == sl.IslandId && other.Covered && other.StationKey != sl.StationKey)
                    {
                        float dCov = math.distance(sl.Position.xz, other.Position.xz);
                        if (dCov < nearestCoveredDist)
                            nearestCoveredDist = dCov;
                    }
                }
                if (nearestCoveredDist < float.MaxValue)
                    score += 850f / (1f + nearestCoveredDist / 1200f);

                if (variantSeed > 0)
                {
                    uint hash = (uint)(sl.StopEntity.Index * 2654435761u ^ (uint)(variantSeed * 2246822519u));
                    score += hash % 450;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = sl;
                }
            }

            return best;
        }

        private bool TryBuildLoopRouteFromSeed(
            PlatformSlot seed,
            List<PlatformSlot> allSlots,
            Dictionary<int, List<PlatformSlot>> slotsByStateId,
            List<PlannedRoute> existingRoutes,
            Dictionary<string, PlatformSlot> slotsById,
            int minStations,
            int maxStations,
            float maxLength,
            bool allowReversals,
            int variantSeed,
            Entity districtFilter,
            out List<int> fullCycle,
            out float totalLength,
            out List<PlatformSlot> stationOrder)
        {
            fullCycle = null;
            totalLength = 0f;
            stationOrder = new List<PlatformSlot> { seed };

            if (minStations < 3 && !allowReversals)
                minStations = 3;

            bool hasCoveredOnIsland = HasCoveredStationOnIsland(seed.IslandId, seed.StationKey, allSlots);
            bool touchesCoveredLine = seed.Covered;

            // Chain stations roughly in a ring around same island back to seed
            int originState = seed.PrimaryStateId;
            var chainStates = new List<int> { originState };
            var visitedStationKeys = new HashSet<string> { seed.StationKey };
            var usedForwardStates = new HashSet<int>();
            float curLen = 0f;
            int curState = originState;
            float3 curPos = seed.Position;
            float3 curDir = seed.Forward;

            for (int hop = 0; hop < maxStations; hop++)
            {
                if (curLen >= maxLength * 0.72f)
                    break;

                PlatformSlot bestNext = null;
                List<int> bestHopPath = null;
                float bestHopLen = 0f;
                float bestScore = float.MinValue;

                var candidates = CollectCandidateNextPlatforms(curState, seed.IslandId, visitedStationKeys, allSlots, curPos, variantSeed, districtFilter);
                for (int c = 0; c < candidates.Count && c < 8; c++)
                {
                    var cand = candidates[c];
                    for (int m = 0; m < cand.MatchingStateIds.Count; m++)
                    {
                        int targetState = cand.MatchingStateIds[m];
                        if (!TryFindShortestDirectedPath(curState, targetState, usedForwardStates, maxLength * 0.45f, allowReversals, out var path, out float segLen))
                            continue;

                        float3 nextDir = math.normalizesafe(cand.Position - curPos, curDir);
                        float align = math.dot(math.normalizesafe(curDir.xz, new float2(0, 1)), math.normalizesafe(nextDir.xz, new float2(0, 1)));
                        float dist = math.distance(curPos.xz, cand.Position.xz);
                        float score = (cand.Covered ? 0f : 320f) + align * 140f - dist * 0.08f;
                        if (variantSeed > 0)
                        {
                            uint hash = (uint)((cand.StopEntity.Index + variantSeed * 17) * 2654435761u);
                            score += hash % 110;
                        }

                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestNext = cand;
                            bestHopPath = path;
                            bestHopLen = segLen;
                        }
                    }
                }

                if (bestNext == null || bestHopPath == null || curLen + bestHopLen > maxLength * 0.85f)
                    break;

                AppendPathToChain(chainStates, bestHopPath);
                for (int k = 1; k + 1 < bestHopPath.Count; k++)
                {
                    if (!_scanner.LaneStates[bestHopPath[k]].IsTwoway)
                        usedForwardStates.Add(bestHopPath[k]);
                }
                visitedStationKeys.Add(bestNext.StationKey);
                stationOrder.Add(bestNext);
                if (bestNext.Covered)
                    touchesCoveredLine = true;
                curLen += bestHopLen;
                curDir = math.normalizesafe(bestNext.Position - curPos, curDir);
                curPos = bestNext.Position;
                curState = bestHopPath[bestHopPath.Count - 1];

                // Only close loop early when maxStations reached OR we finished substantial loop / touched an existing transfer line
                int uncoveredAhead = CountUncoveredOnIsland(seed.IslandId, visitedStationKeys, allSlots);
                bool canCloseEarly = visitedStationKeys.Count >= maxStations ||
                                     (uncoveredAhead == 0 && (!hasCoveredOnIsland || touchesCoveredLine) && visitedStationKeys.Count >= math.max(3, minStations)) ||
                                     (curLen >= maxLength * 0.60f && (!hasCoveredOnIsland || touchesCoveredLine) && visitedStationKeys.Count >= math.max(4, minStations));
                if (canCloseEarly)
                {
                    if (TryFindShortestDirectedPath(curState, originState, usedForwardStates, maxLength - curLen, allowReversals, out var returnPath, out float retLen))
                    {
                        AppendPathToChain(chainStates, returnPath);
                        fullCycle = chainStates;
                        totalLength = curLen + retLen;
                        return !CycleContainsReversal(fullCycle);
                    }
                }
            }

            // If we have other lines on the island and still haven't touched one, avoid closing an isolated mini-loop;
            // let Corridor builder / transfer bridging connect both ends cleanly.
            if (hasCoveredOnIsland && !touchesCoveredLine)
                return false;

            if (visitedStationKeys.Count >= math.max(3, minStations))
            {
                if (TryFindShortestDirectedPath(curState, originState, usedForwardStates, maxLength - curLen, allowReversals, out var closePath, out float closeLen))
                {
                    AppendPathToChain(chainStates, closePath);
                    fullCycle = chainStates;
                    totalLength = curLen + closeLen;
                    return !CycleContainsReversal(fullCycle);
                }
            }

            return false;
        }

        private bool TryBuildCorridorRouteFromSeed(
            PlatformSlot seed,
            List<PlatformSlot> allSlots,
            Dictionary<int, List<PlatformSlot>> slotsByStateId,
            List<PlannedRoute> existingRoutes,
            Dictionary<string, PlatformSlot> slotsById,
            int minStations,
            int maxStations,
            float maxLength,
            bool allowReversals,
            int variantSeed,
            Entity districtFilter,
            out List<int> fullCycle,
            out float totalLength,
            out List<PlatformSlot> stationVisitOrder)
        {
            fullCycle = null;
            totalLength = 0f;
            stationVisitOrder = new List<PlatformSlot>();

            bool hasExistingCoverage = HasCoveredStationOnIsland(seed.IslandId, seed.StationKey, allSlots);
            int maxOutboundStations = math.max(2, (maxStations + 1) / 2);

            var outboundStates = new List<int>();
            var visitedStationKeys = new HashSet<string>();
            float outboundLen = 0f;
            PlatformSlot startAnchor = null;

            // 1. Start-end transfer stitching: if other lines already exist, anchor corridor at the closest covered station before seed
            if (hasExistingCoverage && !seed.Covered && maxOutboundStations >= 3)
            {
                PlatformSlot candAnchor = FindClosestCoveredTransferSlot(
                    seed.Position, seed.IslandId, visitedStationKeys, seed.PrimaryStateId, reverseDir: true,
                    allSlots, math.min(maxLength * 0.24f, 5000f), allowReversals,
                    out var anchorToSeedPath, out float anchorToSeedLen, preferRoutesNotContaining: null, existingRoutes: existingRoutes, slotsById: slotsById, districtFilter: districtFilter);
                if (candAnchor != null && anchorToSeedPath != null)
                {
                    startAnchor = candAnchor;
                    outboundStates.AddRange(anchorToSeedPath);
                    visitedStationKeys.Add(candAnchor.StationKey);
                    stationVisitOrder.Add(candAnchor);
                    outboundLen = anchorToSeedLen;
                }
            }

            if (outboundStates.Count == 0)
                outboundStates.Add(seed.PrimaryStateId);
            visitedStationKeys.Add(seed.StationKey);
            stationVisitOrder.Add(seed);

            int curState = seed.PrimaryStateId;
            float3 curPos = seed.Position;
            float3 curDir = startAnchor != null ? math.normalizesafe(seed.Position - startAnchor.Position, seed.Forward) : seed.Forward;

            // 2. Extend forward through uncovered stations first
            while (stationVisitOrder.Count < maxOutboundStations)
            {
                if (outboundLen >= maxLength * 0.48f)
                    break;

                PlatformSlot bestNext = null;
                List<int> bestHopPath = null;
                float bestHopLen = 0f;
                float bestScore = float.MinValue;

                var candidates = CollectCandidateNextPlatforms(curState, seed.IslandId, visitedStationKeys, allSlots, curPos, variantSeed, districtFilter);
                for (int c = 0; c < candidates.Count && c < 8; c++)
                {
                    var cand = candidates[c];
                    if (cand.Covered)
                        continue; // Add covered end-transfer intentionally right after uncovered chain completes

                    for (int m = 0; m < cand.MatchingStateIds.Count; m++)
                    {
                        int targetState = cand.MatchingStateIds[m];
                        if (!TryFindShortestDirectedPath(curState, targetState, null, maxLength * 0.45f, allowReversals, out var path, out float segLen))
                            continue;

                        float3 toNext = math.normalizesafe(cand.Position - curPos, curDir);
                        float align = stationVisitOrder.Count <= 1 && startAnchor == null
                            ? 1f
                            : math.dot(math.normalizesafe(curDir.xz, new float2(0, 1)), math.normalizesafe(toNext.xz, new float2(0, 1)));
                        float dist = math.distance(curPos.xz, cand.Position.xz);
                        float score = 350f + align * 120f - dist * 0.08f;

                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestNext = cand;
                            bestHopPath = path;
                            bestHopLen = segLen;
                        }
                    }
                }

                if (bestNext == null || bestHopPath == null || outboundLen + bestHopLen > maxLength * 0.48f)
                    break;

                AppendPathToChain(outboundStates, bestHopPath);
                visitedStationKeys.Add(bestNext.StationKey);
                stationVisitOrder.Add(bestNext);
                outboundLen += bestHopLen;
                curDir = math.normalizesafe(bestNext.Position - curPos, curDir);
                curPos = bestNext.Position;
                curState = bestHopPath[bestHopPath.Count - 1];
            }

            // 3. Far-end transfer stitching: if existing lines exist elsewhere on the island, extend 1 stop onto an adjacent covered station
            //    (preferring a different covered line than startAnchor so this corridor links both sides!)
            if (hasExistingCoverage && stationVisitOrder.Count < maxOutboundStations + 1 && !stationVisitOrder[stationVisitOrder.Count - 1].Covered)
            {
                float remainBudget = math.min(maxLength * 0.50f - outboundLen, 5000f);
                if (remainBudget > 50f)
                {
                    var endAnchor = FindClosestCoveredTransferSlot(
                        curPos, seed.IslandId, visitedStationKeys, curState, reverseDir: false,
                        allSlots, remainBudget, allowReversals,
                        out var tailPath, out float tailLen, preferRoutesNotContaining: startAnchor?.StationKey, existingRoutes: existingRoutes, slotsById: slotsById, districtFilter: districtFilter);
                    if (endAnchor != null && tailPath != null)
                    {
                        AppendPathToChain(outboundStates, tailPath);
                        visitedStationKeys.Add(endAnchor.StationKey);
                        stationVisitOrder.Add(endAnchor);
                        outboundLen += tailLen;
                        curState = tailPath[tailPath.Count - 1];
                    }
                }
            }

            if (stationVisitOrder.Count < 2)
                return false;

            return BuildCorridorReturnCycle(
                stationVisitOrder, outboundStates, outboundLen, allSlots, maxLength, allowReversals,
                out fullCycle, out totalLength);
        }

        private bool BuildCorridorReturnCycle(
            List<PlatformSlot> stationVisitOrder,
            List<int> outboundStates,
            float outboundLen,
            List<PlatformSlot> allSlots,
            float maxLength,
            bool allowReversals,
            out List<int> fullCycle,
            out float totalLength)
        {
            fullCycle = null;
            totalLength = 0f;

            var seed = stationVisitOrder[0];
            int curState = outboundStates[outboundStates.Count - 1];

            // Build return leg back through reversed station platforms where reachable, else direct return to seed
            var returnAvoid = new HashSet<int>();
            for (int i = 1; i + 1 < outboundStates.Count; i++)
            {
                if (!_scanner.LaneStates[outboundStates[i]].IsTwoway)
                    returnAvoid.Add(outboundStates[i]);
            }

            var returnStates = new List<int>();
            float returnLen = 0f;
            int retCurState = curState;

            for (int s = stationVisitOrder.Count - 2; s >= 0; s--)
            {
                var targetStationSlot = stationVisitOrder[s];
                List<int> bestLeg = null;
                float bestLegLen = float.MaxValue;

                // Try matching any platform belonging to the same station complex so double-track stations hit return platform!
                for (int k = 0; k < allSlots.Count; k++)
                {
                    var altSlot = allSlots[k];
                    if (altSlot.StationKey != targetStationSlot.StationKey)
                        continue;

                    for (int m = 0; m < altSlot.MatchingStateIds.Count; m++)
                    {
                        int dstId = altSlot.MatchingStateIds[m];
                        if (TryFindShortestDirectedPath(retCurState, dstId, returnAvoid, maxLength - outboundLen - returnLen, allowReversals, out var leg, out float len))
                        {
                            if (len < bestLegLen)
                            {
                                bestLegLen = len;
                                bestLeg = leg;
                            }
                        }
                    }
                }

                if (bestLeg != null)
                {
                    if (returnStates.Count == 0)
                        returnStates.AddRange(bestLeg);
                    else
                        AppendPathToChain(returnStates, bestLeg);

                    returnLen += bestLegLen;
                    retCurState = bestLeg[bestLeg.Count - 1];
                }
            }

            // Ensure closure back to origin station's PrimaryStateId (or an equivalent platform on origin)
            if (returnStates.Count == 0)
            {
                if (!TryFindShortestDirectedPath(curState, seed.PrimaryStateId, returnAvoid, maxLength - outboundLen, allowReversals, out var directBack, out float directLen))
                {
                    if (!TryFindShortestDirectedPath(curState, seed.PrimaryStateId, null, maxLength - outboundLen, allowReversals, out directBack, out directLen))
                        return false;
                }
                returnStates.AddRange(directBack);
                returnLen = directLen;
            }
            else if (retCurState != seed.PrimaryStateId)
            {
                if (TryFindShortestDirectedPath(retCurState, seed.PrimaryStateId, null, maxLength - outboundLen - returnLen, allowReversals, out var finishLeg, out float finishLen))
                {
                    AppendPathToChain(returnStates, finishLeg);
                    returnLen += finishLen;
                }
            }

            var combined = CombineCycleStates(outboundStates, returnStates);
            totalLength = outboundLen + returnLen;
            if (totalLength > maxLength || combined.Count < 2)
                return false;

            fullCycle = combined;
            return true;
        }

        private static bool HasCoveredStationOnIsland(int islandId, string excludeStationKey, List<PlatformSlot> allSlots)
        {
            for (int i = 0; i < allSlots.Count; i++)
            {
                var sl = allSlots[i];
                if (sl.IslandId == islandId && sl.Covered && sl.StationKey != excludeStationKey)
                    return true;
            }
            return false;
        }

        private static int CountUncoveredOnIsland(int islandId, HashSet<string> visitedKeys, List<PlatformSlot> allSlots)
        {
            var seen = new HashSet<string>();
            for (int i = 0; i < allSlots.Count; i++)
            {
                var sl = allSlots[i];
                if (sl.IslandId == islandId && !sl.Covered && !visitedKeys.Contains(sl.StationKey))
                    seen.Add(sl.StationKey);
            }
            return seen.Count;
        }

        private PlatformSlot FindClosestCoveredTransferSlot(
            float3 fromPos,
            int islandId,
            HashSet<string> visitedKeys,
            int pivotStateId,
            bool reverseDir,
            List<PlatformSlot> allSlots,
            float maxPathCost,
            bool allowReversals,
            out List<int> bestPath,
            out float bestPathLen,
            string preferRoutesNotContaining,
            List<PlannedRoute> existingRoutes,
            Dictionary<string, PlatformSlot> slotsById,
            Entity districtFilter)
        {
            bestPath = null;
            bestPathLen = 0f;

            var excludedRouteIds = new HashSet<int>();
            if (!string.IsNullOrEmpty(preferRoutesNotContaining) && existingRoutes != null)
            {
                for (int r = 0; r < existingRoutes.Count; r++)
                {
                    var stSet = GetRouteStationKeys(existingRoutes[r], slotsById);
                    if (stSet.Contains(preferRoutesNotContaining))
                        excludedRouteIds.Add(existingRoutes[r].RouteId);
                }
            }

            var coveredCandidates = new List<(PlatformSlot slot, float scoreDist)>();
            var seenStations = new HashSet<string>();
            for (int i = 0; i < allSlots.Count; i++)
            {
                var sl = allSlots[i];
                if (sl.IslandId != islandId || !sl.Covered || visitedKeys.Contains(sl.StationKey))
                    continue;
                if (districtFilter != Entity.Null && sl.DistrictEntity != districtFilter)
                    continue;
                if (!seenStations.Add(sl.StationKey))
                    continue;

                float dist = math.distance(fromPos.xz, sl.Position.xz);
                if (dist > maxPathCost)
                    continue;

                bool sharesExcludedRoute = false;
                if (excludedRouteIds.Count > 0 && existingRoutes != null)
                {
                    for (int r = 0; r < existingRoutes.Count; r++)
                    {
                        if (!excludedRouteIds.Contains(existingRoutes[r].RouteId))
                            continue;
                        if (GetRouteStationKeys(existingRoutes[r], slotsById).Contains(sl.StationKey))
                        {
                            sharesExcludedRoute = true;
                            break;
                        }
                    }
                }

                // Strongly prefer bridging to a different covered line than the opposite end
                float effDist = dist + (sharesExcludedRoute ? 4000f : 0f);
                coveredCandidates.Add((sl, effDist));
            }

            coveredCandidates.Sort((a, b) => a.scoreDist.CompareTo(b.scoreDist));

            for (int c = 0; c < coveredCandidates.Count && c < 8; c++)
            {
                var cand = coveredCandidates[c].slot;
                for (int m = 0; m < cand.MatchingStateIds.Count; m++)
                {
                    int st = cand.MatchingStateIds[m];
                    bool ok = reverseDir
                        ? TryFindShortestDirectedPath(st, pivotStateId, null, maxPathCost, allowReversals, out var path, out float len)
                        : TryFindShortestDirectedPath(pivotStateId, st, null, maxPathCost, allowReversals, out path, out len);
                    if (ok)
                    {
                        bestPath = path;
                        bestPathLen = len;
                        return cand;
                    }
                }
            }

            return null;
        }

        private static HashSet<string> GetRouteStationKeys(PlannedRoute route, Dictionary<string, PlatformSlot> slotsById)
        {
            var set = new HashSet<string>();
            if (route?.Stops == null || slotsById == null)
                return set;
            for (int i = 0; i < route.Stops.Count; i++)
            {
                string key = $"sub_{route.Stops[i].ExistingStopEntityIndex}";
                if (slotsById.TryGetValue(key, out var sl))
                    set.Add(sl.StationKey);
            }
            return set;
        }

        private void EnsureIslandTransferConnectivity(
            List<PlatformSlot> allSlots,
            Dictionary<int, List<PlatformSlot>> slotsByStateId,
            Dictionary<string, PlatformSlot> slotsById,
            List<PlannedRoute> routes,
            Dictionary<int, List<PlatformSlot>> routeStationOrders,
            ref int nextRouteNum,
            int minStations,
            int maxStations,
            float maxLength,
            bool allowReversals)
        {
            if (routes.Count < 2)
                return;

            // Group routes by IslandId and bridge any disconnected line groups via a shared transfer station
            var routeIslands = new Dictionary<int, int>();
            for (int r = 0; r < routes.Count; r++)
            {
                var stKeys = GetRouteStationKeys(routes[r], slotsById);
                int isl = -1;
                foreach (var sk in stKeys)
                {
                    for (int i = 0; i < allSlots.Count; i++)
                    {
                        if (allSlots[i].StationKey == sk)
                        {
                            isl = allSlots[i].IslandId;
                            break;
                        }
                    }
                    if (isl >= 0) break;
                }
                routeIslands[routes[r].RouteId] = isl;
            }

            for (int attempt = 0; attempt < routes.Count * 2; attempt++)
            {
                bool bridged = false;

                foreach (var kvp in new HashSet<int>(routeIslands.Values))
                {
                    int islandId = kvp;
                    if (islandId < 0)
                        continue;

                    var islRoutes = new List<int>();
                    for (int r = 0; r < routes.Count; r++)
                    {
                        if (routeIslands.TryGetValue(routes[r].RouteId, out int ri) && ri == islandId)
                            islRoutes.Add(r);
                    }
                    if (islRoutes.Count < 2)
                        continue;

                    // BFS connected components among routes on this island via shared StationKeys
                    var comp0 = new HashSet<int> { islRoutes[0] };
                    var compStations = new List<HashSet<string>>(routes.Count);
                    for (int r = 0; r < routes.Count; r++)
                        compStations.Add(GetRouteStationKeys(routes[r], slotsById));

                    bool expanded = true;
                    while (expanded)
                    {
                        expanded = false;
                        for (int idx = 0; idx < islRoutes.Count; idx++)
                        {
                            int rIdx = islRoutes[idx];
                            if (comp0.Contains(rIdx))
                                continue;
                            foreach (int cIdx in comp0)
                            {
                                if (compStations[cIdx].Overlaps(compStations[rIdx]))
                                {
                                    comp0.Add(rIdx);
                                    expanded = true;
                                    break;
                                }
                            }
                        }
                    }

                    if (comp0.Count >= islRoutes.Count)
                        continue;

                    // Find closest station pair (slotA in comp0, slotB in other component)
                    int bestR0 = -1;
                    int bestR1 = -1;
                    PlatformSlot bestSlot0 = null;
                    PlatformSlot bestSlot1 = null;
                    float bestPairDist = float.MaxValue;

                    for (int idx = 0; idx < islRoutes.Count; idx++)
                    {
                        int rOtherIdx = islRoutes[idx];
                        if (comp0.Contains(rOtherIdx))
                            continue;

                        foreach (int r0Idx in comp0)
                        {
                            var order0 = GetSlotsForRoute(routes[r0Idx], routeStationOrders, slotsById);
                            var order1 = GetSlotsForRoute(routes[rOtherIdx], routeStationOrders, slotsById);

                            for (int a = 0; a < order0.Count; a++)
                            {
                                for (int b = 0; b < order1.Count; b++)
                                {
                                    float d = math.distance(order0[a].Position.xz, order1[b].Position.xz);
                                    if (d < bestPairDist)
                                    {
                                        bestPairDist = d;
                                        bestR0 = r0Idx;
                                        bestR1 = rOtherIdx;
                                        bestSlot0 = order0[a];
                                        bestSlot1 = order1[b];
                                    }
                                }
                            }
                        }
                    }

                    if (bestSlot0 == null || bestSlot1 == null)
                        continue;

                    // Prefer extending the smaller Corridor route to include the adjacent transfer stop;
                    // fallback to a short 2-station transfer shuttle Corridor linking the two stations cleanly.
                    if (TryExtendCorridorRouteWithTransfer(routes[bestR1], bestSlot0, allSlots, slotsByStateId, slotsById, routeStationOrders, minStations, maxStations + 2, maxLength * 1.15f, allowReversals, out var updated1))
                    {
                        routes[bestR1] = updated1;
                        bridged = true;
                        break;
                    }

                    if (TryExtendCorridorRouteWithTransfer(routes[bestR0], bestSlot1, allSlots, slotsByStateId, slotsById, routeStationOrders, minStations, maxStations + 2, maxLength * 1.15f, allowReversals, out var updated0))
                    {
                        routes[bestR0] = updated0;
                        bridged = true;
                        break;
                    }

                    if (TryBuildDirectRoundTripBetweenSlots(bestSlot0, bestSlot1, maxLength, allowReversals, out var bridgeCycle, out float bridgeLen))
                    {
                        Entity hubEnt = ResolveHubForCycle(bridgeCycle, bestSlot0.StationHubEntity);
                        var bridgeRoute = BuildPlannedRouteFromStateCycle(
                            bridgeCycle, bridgeLen, slotsByStateId, hubEnt, "Corridor", nextRouteNum, 2, maxStations);
                        if (bridgeRoute != null)
                        {
                            routes.Add(bridgeRoute);
                            routeStationOrders[bridgeRoute.RouteId] = new List<PlatformSlot> { bestSlot0, bestSlot1 };
                            routeIslands[bridgeRoute.RouteId] = islandId;
                            nextRouteNum++;
                            bridged = true;
                            break;
                        }
                    }
                }

                if (!bridged)
                    break;
            }
        }

        private static List<PlatformSlot> GetSlotsForRoute(
            PlannedRoute route,
            Dictionary<int, List<PlatformSlot>> routeStationOrders,
            Dictionary<string, PlatformSlot> slotsById)
        {
            if (routeStationOrders.TryGetValue(route.RouteId, out var list) && list != null && list.Count > 0)
                return list;

            var fallback = new List<PlatformSlot>();
            var seen = new HashSet<string>();
            for (int i = 0; i < route.Stops.Count; i++)
            {
                string key = $"sub_{route.Stops[i].ExistingStopEntityIndex}";
                if (slotsById.TryGetValue(key, out var sl) && seen.Add(sl.StationKey))
                    fallback.Add(sl);
            }
            return fallback;
        }

        private bool TryExtendCorridorRouteWithTransfer(
            PlannedRoute route,
            PlatformSlot transferSlot,
            List<PlatformSlot> allSlots,
            Dictionary<int, List<PlatformSlot>> slotsByStateId,
            Dictionary<string, PlatformSlot> slotsById,
            Dictionary<int, List<PlatformSlot>> routeStationOrders,
            int minStations,
            int maxStations,
            float maxLength,
            bool allowReversals,
            out PlannedRoute updatedRoute)
        {
            updatedRoute = null;
            if (route == null || route.LineType != "Corridor" || transferSlot == null)
                return false;

            var baseOrder = new List<PlatformSlot>(GetSlotsForRoute(route, routeStationOrders, slotsById));
            if (baseOrder.Count < 2)
                return false;

            float dFront = math.distancesq(transferSlot.Position.xz, baseOrder[0].Position.xz);
            float dBack = math.distancesq(transferSlot.Position.xz, baseOrder[baseOrder.Count - 1].Position.xz);
            if (dFront <= dBack)
                baseOrder.Insert(0, transferSlot);
            else
                baseOrder.Add(transferSlot);

            List<int> firstHop = null;
            float firstHopLen = float.MaxValue;
            int firstEndState = baseOrder[0].PrimaryStateId;
            for (int m0 = 0; m0 < baseOrder[0].MatchingStateIds.Count; m0++)
            {
                int s0 = baseOrder[0].MatchingStateIds[m0];
                for (int m1 = 0; m1 < baseOrder[1].MatchingStateIds.Count; m1++)
                {
                    if (TryFindShortestDirectedPath(s0, baseOrder[1].MatchingStateIds[m1], null, maxLength * 0.55f, allowReversals, out var path0, out float len0))
                    {
                        if (len0 < firstHopLen)
                        {
                            firstHopLen = len0;
                            firstHop = path0;
                            firstEndState = path0[path0.Count - 1];
                        }
                    }
                }
            }
            if (firstHop == null)
                return false;

            var outboundStates = new List<int>(firstHop);
            float outboundLen = firstHopLen;
            int curState = firstEndState;

            for (int s = 2; s < baseOrder.Count; s++)
            {
                var nextSlot = baseOrder[s];
                List<int> bestHop = null;
                float bestHopLen = float.MaxValue;
                for (int m = 0; m < nextSlot.MatchingStateIds.Count; m++)
                {
                    if (TryFindShortestDirectedPath(curState, nextSlot.MatchingStateIds[m], null, maxLength * 0.55f - outboundLen, allowReversals, out var path, out float len))
                    {
                        if (len < bestHopLen)
                        {
                            bestHopLen = len;
                            bestHop = path;
                        }
                    }
                }
                if (bestHop == null)
                    return false;

                AppendPathToChain(outboundStates, bestHop);
                outboundLen += bestHopLen;
                curState = bestHop[bestHop.Count - 1];
            }

            if (!BuildCorridorReturnCycle(
                    baseOrder, outboundStates, outboundLen, allSlots, maxLength, allowReversals,
                    out var cycle, out float totalLen))
            {
                return false;
            }

            Entity hubEnt = ResolveHubForCycle(cycle, baseOrder[0].StationHubEntity);
            updatedRoute = BuildPlannedRouteFromStateCycle(
                cycle, totalLen, slotsByStateId, hubEnt, "Corridor", route.RouteNumber, minStations, maxStations);
            if (updatedRoute == null)
                return false;

            updatedRoute.RouteId = route.RouteId;
            routeStationOrders[route.RouteId] = baseOrder;
            return true;
        }

        private bool TryBuildDirectRoundTripBetweenSlots(
            PlatformSlot slotA,
            PlatformSlot slotB,
            float maxLength,
            bool allowReversals,
            out List<int> combinedCycle,
            out float totalLength)
        {
            combinedCycle = null;
            totalLength = 0f;

            if (!TryFindShortestDirectedPath(slotA.PrimaryStateId, slotB.PrimaryStateId, null, maxLength * 0.52f, allowReversals, out var leg1, out float len1))
                return false;

            var avoid = new HashSet<int>();
            for (int i = 1; i + 1 < leg1.Count; i++)
            {
                if (!_scanner.LaneStates[leg1[i]].IsTwoway)
                    avoid.Add(leg1[i]);
            }

            if (!TryFindShortestDirectedPath(leg1[leg1.Count - 1], slotA.PrimaryStateId, avoid, maxLength * 0.52f, allowReversals, out var leg2, out float len2))
            {
                if (!TryFindShortestDirectedPath(leg1[leg1.Count - 1], slotA.PrimaryStateId, null, maxLength * 0.52f, allowReversals, out leg2, out len2))
                    return false;
            }

            combinedCycle = CombineCycleStates(leg1, leg2);
            totalLength = len1 + len2;
            return totalLength <= maxLength;
        }

        private List<PlatformSlot> CollectCandidateNextPlatforms(
            int fromState,
            int islandId,
            HashSet<string> visitedStationKeys,
            List<PlatformSlot> allSlots,
            float3 fromPos,
            int variantSeed,
            Entity districtFilter)
        {
            var candidates = new List<PlatformSlot>();
            var seenStations = new HashSet<string>();

            for (int i = 0; i < allSlots.Count; i++)
            {
                var sl = allSlots[i];
                if (sl.IslandId != islandId || visitedStationKeys.Contains(sl.StationKey))
                    continue;
                if (districtFilter != Entity.Null && !sl.Covered && sl.DistrictEntity != districtFilter)
                    continue;
                if (!seenStations.Add(sl.StationKey))
                    continue;

                candidates.Add(sl);
            }

            candidates.Sort((a, b) =>
            {
                if (a.Covered != b.Covered)
                    return a.Covered.CompareTo(b.Covered);
                float da = math.distancesq(fromPos.xz, a.Position.xz);
                float db = math.distancesq(fromPos.xz, b.Position.xz);
                return da.CompareTo(db);
            });

            return candidates;
        }

        private static void AppendPathToChain(List<int> chain, List<int> path)
        {
            for (int i = 0; i < path.Count; i++)
            {
                if (chain.Count == 0 || chain[chain.Count - 1] != path[i])
                    chain.Add(path[i]);
            }
        }

        private static List<int> CombineCycleStates(List<int> leg1, List<int> leg2)
        {
            var combined = new List<int>(leg1.Count + leg2.Count);
            combined.AddRange(leg1);
            for (int i = 1; i < leg2.Count; i++)
            {
                if (combined[combined.Count - 1] != leg2[i])
                    combined.Add(leg2[i]);
            }
            return combined;
        }

        private bool CycleContainsReversal(List<int> cycle)
        {
            for (int i = 0; i + 1 < cycle.Count; i++)
            {
                var cur = _scanner.LaneStates[cycle[i]];
                if (cur.OppositeTwowayStateId == cycle[i + 1])
                    return true;
            }
            return false;
        }

        private bool TryFindShortestDirectedPath(
            int startState,
            int goalState,
            HashSet<int> avoidStates,
            float maxCost,
            bool allowReversal,
            out List<int> path,
            out float totalLength)
        {
            path = null;
            totalLength = 0f;

            if (startState < 0 || goalState < 0 || startState >= _scanner.LaneStates.Count || goalState >= _scanner.LaneStates.Count)
                return false;

            if (startState == goalState)
            {
                path = new List<int> { startState };
                totalLength = _scanner.LaneStates[startState].Length;
                return true;
            }

            var dist = new Dictionary<int, float>(64);
            var parent = new Dictionary<int, int>(64);
            var pq = new MinFloatHeap();

            dist[startState] = 0f;
            parent[startState] = -1;
            pq.Push(startState, 0f);

            int expansions = 0;
            while (pq.Count > 0 && expansions++ < 4000)
            {
                int cur = pq.PopMin();
                float curCost = dist[cur];
                if (curCost > maxCost)
                    break;

                if (cur == goalState)
                {
                    var result = new List<int>();
                    for (int node = goalState; node >= 0; node = parent[node])
                        result.Add(node);
                    result.Reverse();
                    path = result;
                    totalLength = curCost + _scanner.LaneStates[goalState].Length;
                    return true;
                }

                var curObj = _scanner.LaneStates[cur];
                float baseStep = curCost + curObj.Length;
                for (int o = 0; o < curObj.Outgoing.Count; o++)
                {
                    var trans = curObj.Outgoing[o];
                    int nxt = trans.TargetStateId;
                    if (nxt < 0 || !_assigner.StateValidRoundTrip[nxt])
                        continue;
                    if (trans.IsReversalAtTerminus && !allowReversal)
                        continue;
                    if (avoidStates != null && nxt != goalState && avoidStates.Contains(nxt))
                        continue;

                    var nxtObj = _scanner.LaneStates[nxt];
                    if (nxtObj.IsRestrictedTrack && nxt != goalState)
                        continue;

                    float nxtCost = baseStep + trans.TransitionCost;
                    if (nxtCost > maxCost)
                        continue;

                    if (!dist.TryGetValue(nxt, out float prevBest) || nxtCost < prevBest)
                    {
                        dist[nxt] = nxtCost;
                        parent[nxt] = cur;
                        pq.Push(nxt, nxtCost);
                    }
                }
            }

            return false;
        }

        private PlannedRoute BuildPlannedRouteFromStateCycle(
            List<int> cycleStates,
            float totalLength,
            Dictionary<int, List<PlatformSlot>> slotsByStateId,
            Entity hubEnt,
            string lineType,
            int routeNum,
            int minStops,
            int maxStops)
        {
            if (cycleStates == null || cycleStates.Count < 2)
                return null;

            var collectedSlots = new List<PlatformSlot>();
            var distinctStationCount = new HashSet<string>();

            for (int i = 0; i < cycleStates.Count; i++)
            {
                int stId = cycleStates[i];
                if (!slotsByStateId.TryGetValue(stId, out var slotList))
                    continue;

                for (int sIdx = 0; sIdx < slotList.Count; sIdx++)
                {
                    var slot = slotList[sIdx];
                    if (collectedSlots.Count > 0)
                    {
                        var last = collectedSlots[collectedSlots.Count - 1];
                        if (last.SlotId == slot.SlotId || last.StationKey == slot.StationKey)
                            continue;
                    }

                    if (i == cycleStates.Count - 1 && collectedSlots.Count > 0 &&
                        (collectedSlots[0].SlotId == slot.SlotId || collectedSlots[0].StationKey == slot.StationKey))
                    {
                        continue;
                    }

                    collectedSlots.Add(slot);
                    distinctStationCount.Add(slot.StationKey);
                }
            }

            if (distinctStationCount.Count < minStops || collectedSlots.Count < 2)
                return null;

            if (collectedSlots.Count > maxStops)
            {
                var thinned = new List<PlatformSlot>(maxStops);
                int midIdx = collectedSlots.Count / 2;
                float stride = (collectedSlots.Count - 1f) / math.max(1, maxStops - 1);
                var chosenIndices = new SortedSet<int> { 0, midIdx };
                for (int k = 1; chosenIndices.Count < maxStops && k < maxStops; k++)
                {
                    chosenIndices.Add(math.clamp((int)math.round(k * stride), 0, collectedSlots.Count - 1));
                }
                foreach (int idx in chosenIndices)
                    thinned.Add(collectedSlots[idx]);
                collectedSlots = thinned;
            }

            float3 hubPos = (hubEnt != Entity.Null && EntityManager.HasComponent<Game.Objects.Transform>(hubEnt))
                ? EntityManager.GetComponentData<Game.Objects.Transform>(hubEnt).m_Position
                : collectedSlots[0].Position;

            var plannedStops = new List<PlannedStopData>(collectedSlots.Count);
            for (int i = 0; i < collectedSlots.Count; i++)
            {
                var sl = collectedSlots[i];
                float3 rel = sl.Position - hubPos;
                float angle = math.degrees(math.atan2(rel.z, rel.x));
                float dist = math.length(rel.xz);

                plannedStops.Add(new PlannedStopData
                {
                    StopId = $"{routeNum}_{i}_{sl.StopEntity.Index}",
                    Name = sl.Name,
                    Position = sl.Position,
                    Forward = sl.Forward,
                    TrackEdgeEntityIndex = sl.EdgeEntity.Index,
                    HubEntityIndex = sl.StationHubEntity != Entity.Null ? sl.StationHubEntity.Index : hubEnt.Index,
                    AngleFromHub = angle,
                    DistFromHub = dist,
                    IsOutbound = i <= collectedSlots.Count / 2,
                    Enabled = true,
                    IsExisting = true,
                    ExistingStopEntityIndex = sl.StopEntity.Index,
                    PlacementKind = sl.PlacementKind,
                    HasTargetDirection = false
                });
            }

            var pathPoints = new List<PlannedPathPoint>(cycleStates.Count * 2 + 1);
            for (int i = 0; i < cycleStates.Count; i++)
            {
                var st = _scanner.LaneStates[cycleStates[i]];
                if (i == 0)
                    AddPathPointIfFar(pathPoints, st.EntryPos);
                AddPathPointIfFar(pathPoints, st.MidPos);
                AddPathPointIfFar(pathPoints, st.ExitPos);
            }

            string originStationName = collectedSlots[0].Name;
            string midStationName = collectedSlots[collectedSlots.Count / 2].Name;
            string linePrefix = ModLocalization.Format("AutoSubwayLines.Status.LineName", "Metro {0}", routeNum);
            string lineName = lineType == "Loop"
                ? $"{linePrefix} · {originStationName}"
                : (originStationName != midStationName ? $"{linePrefix} · {originStationName} — {midStationName}" : $"{linePrefix} · {originStationName}");

            return new PlannedRoute
            {
                RouteId = routeNum,
                Name = lineName,
                RouteNumber = routeNum,
                ColorHex = "#2563EB",
                ColorR = 37,
                ColorG = 99,
                ColorB = 235,
                HubEntityIndex = hubEnt.Index,
                HubName = originStationName,
                LineType = lineType,
                TotalLengthMeters = totalLength,
                Enabled = true,
                Stops = plannedStops,
                PathPoints = pathPoints
            };
        }

        private static void AddPathPointIfFar(List<PlannedPathPoint> points, float3 pt)
        {
            if (points.Count > 0)
            {
                var last = points[points.Count - 1];
                float3 prev = new float3(last.x, last.y, last.z);
                if (math.distancesq(prev, pt) < 4.0f)
                    return;
            }
            points.Add(new PlannedPathPoint { x = pt.x, y = pt.y + 0.5f, z = pt.z });
        }

        private Entity ResolveHubForCycle(List<int> cycleStates, Entity fallbackHub)
        {
            if (fallbackHub != Entity.Null)
                return fallbackHub;

            for (int i = 0; i < cycleStates.Count; i++)
            {
                Entity edgeEnt = _scanner.LaneStates[cycleStates[i]].EdgeEntity;
                if (_assigner.EdgeToNearestHub.TryGetValue(edgeEnt, out Entity hub) && hub != Entity.Null)
                    return hub;
            }
            return Entity.Null;
        }

        private static void MarkPlannedRouteSlotsCovered(PlannedRoute planned, Dictionary<string, PlatformSlot> slotsById)
        {
            if (planned?.Stops == null || slotsById == null)
                return;

            for (int i = 0; i < planned.Stops.Count; i++)
            {
                string key = $"sub_{planned.Stops[i].ExistingStopEntityIndex}";
                if (slotsById.TryGetValue(key, out var sl))
                    sl.Covered = true;
            }
        }

        private static void MarkStationCoverage(PlannedRoute planned, List<PlatformSlot> allSlots, Dictionary<string, PlatformSlot> slotsById)
        {
            if (planned?.Stops == null)
                return;

            var coveredStationKeys = new HashSet<string>();
            for (int i = 0; i < planned.Stops.Count; i++)
            {
                string key = $"sub_{planned.Stops[i].ExistingStopEntityIndex}";
                if (slotsById.TryGetValue(key, out var sl))
                {
                    sl.Covered = true;
                    coveredStationKeys.Add(sl.StationKey);
                }
            }

            // Also mark paired platforms at those visited stations covered once an outbound+return corridor serves them
            if (planned.LineType == "Corridor")
            {
                for (int i = 0; i < allSlots.Count; i++)
                {
                    if (coveredStationKeys.Contains(allSlots[i].StationKey))
                        allSlots[i].Covered = true;
                }
            }
        }

        private static void MarkSingleStationCovered(string stationKey, List<PlatformSlot> allSlots)
        {
            for (int i = 0; i < allSlots.Count; i++)
            {
                if (allSlots[i].StationKey == stationKey)
                    allSlots[i].Covered = true;
            }
        }

        private sealed class MinFloatHeap
        {
            private readonly List<(int node, float priority)> _items = new List<(int, float)>(64);
            public int Count => _items.Count;

            public void Push(int node, float priority)
            {
                _items.Add((node, priority));
                int idx = _items.Count - 1;
                while (idx > 0)
                {
                    int parent = (idx - 1) >> 1;
                    if (_items[parent].priority <= _items[idx].priority)
                        break;
                    (_items[parent], _items[idx]) = (_items[idx], _items[parent]);
                    idx = parent;
                }
            }

            public int PopMin()
            {
                int root = _items[0].node;
                int last = _items.Count - 1;
                _items[0] = _items[last];
                _items.RemoveAt(last);
                int idx = 0;
                int count = _items.Count;
                while (true)
                {
                    int left = (idx << 1) + 1;
                    int right = left + 1;
                    int smallest = idx;
                    if (left < count && _items[left].priority < _items[smallest].priority)
                        smallest = left;
                    if (right < count && _items[right].priority < _items[smallest].priority)
                        smallest = right;
                    if (smallest == idx)
                        break;
                    (_items[idx], _items[smallest]) = (_items[smallest], _items[idx]);
                    idx = smallest;
                }
                return root;
            }
        }
    }
}
