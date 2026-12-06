using System;
using System.Collections.Generic;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Rendering;
using Game.Routes;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Color32 = UnityEngine.Color32;

namespace AutoSubwayLines
{
    public partial class SubwayLineGenerator
    {
        private bool TryFindSubwayLinePrefab(out Entity subwayLinePrefabEntity, out RouteData routeData)
        {
            subwayLinePrefabEntity = Entity.Null;
            routeData = default;

            if (_subwayLinePrefabQuery.IsEmptyIgnoreFilter)
                return false;

            using var entities = _subwayLinePrefabQuery.ToEntityArray(Allocator.Temp);
            using var routeDatas = _subwayLinePrefabQuery.ToComponentDataArray<RouteData>(Allocator.Temp);
            using var lineDatas = _subwayLinePrefabQuery.ToComponentDataArray<TransportLineData>(Allocator.Temp);

            for (int i = 0; i < entities.Length; i++)
            {
                if (lineDatas[i].m_TransportType == TransportType.Subway && lineDatas[i].m_PassengerTransport)
                {
                    subwayLinePrefabEntity = entities[i];
                    routeData = routeDatas[i];
                    return true;
                }
            }

            return false;
        }

        private int GetNextAvailableLineNumber()
        {
            int highest = 0;
            using var lines = _existingSubwayRouteQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < lines.Length; i++)
            {
                Entity lineEnt = lines[i];
                if (!IsSubwayRouteEntity(lineEnt))
                    continue;

                if (EntityManager.HasComponent<RouteNumber>(lineEnt))
                {
                    int num = EntityManager.GetComponentData<RouteNumber>(lineEnt).m_Number;
                    if (num > highest)
                        highest = num;
                }
            }

            for (int r = 0; r < PlannedRoutes.Count; r++)
            {
                if (PlannedRoutes[r].RouteNumber > highest)
                    highest = PlannedRoutes[r].RouteNumber;
            }

            return highest + 1;
        }

        private void StartBuildPlan()
        {
            if (PlannedRoutes.Count == 0)
            {
                PlanStatus = "idle";
                ProgressText = ModLocalization.Translate("AutoSubwayLines.Status.NoPlanToBuild", "No active subway plan to build.");
                return;
            }

            if (!TryFindSubwayLinePrefab(out _, out _))
            {
                PlanStatus = "ready";
                ProgressText = ModLocalization.Translate("AutoSubwayLines.Status.ErrNoLinePrefab", "Error: Subway line prefab not found.");
                return;
            }

            _createdRouteEntities.Clear();
            _pendingRouteCursor = 0;
            _stageWaitFrames = 0;
            _verifyPass = 0;
            _verifyPendingWaitPasses = 0;

            PlanStatus = "building";
            ProgressText = ModLocalization.Translate("AutoSubwayLines.Status.BuildingSelected", "Building selected metro lines...");
            ProgressPercent = 0.15f;
            _stage = GenerationStage.InstantiatingRoutes;
            PlanRevision++;
        }

        private void AdvanceBuildPipeline()
        {
            switch (_stage)
            {
                case GenerationStage.InstantiatingRoutes:
                    StepInstantiateRoutes();
                    break;
                case GenerationStage.SettlingRoutes:
                    StepVerifyAndSettleRoutes();
                    break;
            }
        }

        private void StepInstantiateRoutes()
        {
            var enabledRoutes = new List<PlannedRoute>(PlannedRoutes.Count);
            for (int i = 0; i < PlannedRoutes.Count; i++)
            {
                if (PlannedRoutes[i].Enabled)
                    enabledRoutes.Add(PlannedRoutes[i]);
            }

            if (enabledRoutes.Count == 0)
            {
                PlannedRoutes.Clear();
                _stage = GenerationStage.Idle;
                PlanStatus = "done";
                ProgressPercent = 1f;
                ProgressText = ModLocalization.Translate("AutoSubwayLines.Status.NoPlanToBuild", "No active subway plan to build.");
                return;
            }

            if (!TryFindSubwayLinePrefab(out Entity subwayLinePrefab, out RouteData routeData))
            {
                _stage = GenerationStage.Idle;
                PlanStatus = "ready";
                ProgressText = ModLocalization.Translate("AutoSubwayLines.Status.ErrNoLinePrefab", "Error: Subway line prefab not found.");
                return;
            }

            const int routesPerFrame = 3;
            int total = enabledRoutes.Count;
            int processedThisFrame = 0;

            while (_pendingRouteCursor < total && processedThisFrame < routesPerFrame)
            {
                var planned = enabledRoutes[_pendingRouteCursor];
                if (CreateSubwayRouteEntity(planned, subwayLinePrefab, routeData, out Entity routeEntity))
                {
                    _createdRouteEntities.Add(routeEntity);
                }
                _pendingRouteCursor++;
                processedThisFrame++;
            }

            int pct = (int)math.round((_pendingRouteCursor / (float)total) * 100f);
            ProgressPercent = 0.25f + 0.55f * (_pendingRouteCursor / (float)total);
            ProgressText = ModLocalization.Format("AutoSubwayLines.Status.BuildingLine",
                "Building metro line {0} / {1} ({2}%)...", _pendingRouteCursor, total, pct);

            if (_pendingRouteCursor >= enabledRoutes.Count)
            {
                _stage = GenerationStage.SettlingRoutes;
                _stageWaitFrames = 0;
                _verifyPass = 0;
                _verifyPendingWaitPasses = 0;
            }
        }

        private bool CreateSubwayRouteEntity(PlannedRoute planned, Entity subwayLinePrefabEntity, RouteData routeData, out Entity routeEntity)
        {
            routeEntity = Entity.Null;

            var stopEntities = new List<Entity>(planned.Stops.Count);
            var stopPositions = new List<float3>(planned.Stops.Count);

            for (int i = 0; i < planned.Stops.Count; i++)
            {
                var st = planned.Stops[i];
                if (!st.Enabled)
                    continue;

                Entity stopEnt = st.ExistingStopEntityIndex > 0
                    ? ResolveStopEntityByIndex(st.ExistingStopEntityIndex)
                    : Entity.Null;

                if (stopEnt == Entity.Null || !EntityManager.Exists(stopEnt) || EntityManager.HasComponent<Deleted>(stopEnt))
                    continue;

                if (stopEntities.Count > 0 && stopEntities[stopEntities.Count - 1] == stopEnt)
                    continue;

                stopEntities.Add(stopEnt);
                float3 pos = EntityManager.HasComponent<Game.Objects.Transform>(stopEnt)
                    ? EntityManager.GetComponentData<Game.Objects.Transform>(stopEnt).m_Position
                    : st.Position;
                stopPositions.Add(pos);
            }

            if (stopEntities.Count > 1 && stopEntities[0] == stopEntities[stopEntities.Count - 1])
            {
                stopEntities.RemoveAt(stopEntities.Count - 1);
                stopPositions.RemoveAt(stopPositions.Count - 1);
            }

            if (stopEntities.Count < 2)
            {
                log.Warn($"CreateSubwayRoute '{planned.Name}' skipped: fewer than 2 resolved stops ({stopEntities.Count}).");
                return false;
            }

            routeEntity = EntityManager.CreateEntity(routeData.m_RouteArchetype);

            EntityManager.SetComponentData(routeEntity, new PrefabRef(subwayLinePrefabEntity));
            EntityManager.SetComponentData(routeEntity, new Route { m_Flags = RouteFlags.Complete });

            if (EntityManager.HasComponent<TransportLineData>(subwayLinePrefabEntity))
            {
                var transportLineData = EntityManager.GetComponentData<TransportLineData>(subwayLinePrefabEntity);
                EntityManager.SetComponentData(routeEntity, new Game.Routes.TransportLine(transportLineData));
            }
            else
            {
                EntityManager.SetComponentData(routeEntity, new Game.Routes.TransportLine());
            }

            EntityManager.SetComponentData(routeEntity, new RouteNumber { m_Number = planned.RouteNumber });
            EntityManager.SetComponentData(routeEntity, new Game.Routes.Color(new Color32(planned.ColorR, planned.ColorG, planned.ColorB, 255)));
            EntityManager.SetComponentData(routeEntity, new RouteBufferIndex { m_Index = -1 });

            if (!string.IsNullOrWhiteSpace(planned.Name))
                QueueCustomName(routeEntity, planned.Name);

            var waypointEntities = new List<Entity>(stopEntities.Count);
            for (int i = 0; i < stopEntities.Count; i++)
            {
                Entity stopEnt = stopEntities[i];
                Entity wpEntity = EntityManager.CreateEntity(routeData.m_ConnectedArchetype);
                EntityManager.SetComponentData(wpEntity, new Connected(stopEnt));

                if (!EntityManager.HasBuffer<ConnectedRoute>(stopEnt))
                    EntityManager.AddBuffer<ConnectedRoute>(stopEnt);

                EntityManager.SetComponentData(wpEntity, new Position(stopPositions[i]));
                EntityManager.SetComponentData(wpEntity, new PrefabRef(subwayLinePrefabEntity));
                EntityManager.SetComponentData(wpEntity, new Waypoint(waypointEntities.Count));
                EntityManager.SetComponentData(wpEntity, new Game.Common.Owner(routeEntity));

                if (!EntityManager.HasComponent<Created>(wpEntity))
                    EntityManager.AddComponentData(wpEntity, default(Created));
                if (!EntityManager.HasComponent<Updated>(wpEntity))
                    EntityManager.AddComponentData(wpEntity, default(Updated));

                waypointEntities.Add(wpEntity);
            }

            var segmentEntities = new List<Entity>(waypointEntities.Count);
            for (int i = 0; i < waypointEntities.Count; i++)
            {
                Entity segEntity = EntityManager.CreateEntity(routeData.m_SegmentArchetype);
                EntityManager.SetComponentData(segEntity, new PrefabRef(subwayLinePrefabEntity));
                EntityManager.SetComponentData(segEntity, new Game.Routes.Segment(i));
                EntityManager.SetComponentData(segEntity, new Game.Common.Owner(routeEntity));

                if (EntityManager.HasComponent<PathTargets>(segEntity))
                    EntityManager.SetComponentData(segEntity, new PathTargets());

                if (!EntityManager.HasBuffer<CurveElement>(segEntity))
                    EntityManager.AddBuffer<CurveElement>(segEntity);
                if (!EntityManager.HasBuffer<PathElement>(segEntity))
                    EntityManager.AddBuffer<PathElement>(segEntity);

                if (!EntityManager.HasComponent<Created>(segEntity))
                    EntityManager.AddComponentData(segEntity, default(Created));
                if (!EntityManager.HasComponent<Updated>(segEntity))
                    EntityManager.AddComponentData(segEntity, default(Updated));

                segmentEntities.Add(segEntity);
            }

            var waypointsBuffer = EntityManager.GetBuffer<RouteWaypoint>(routeEntity);
            for (int i = 0; i < waypointEntities.Count; i++)
                waypointsBuffer.Add(new RouteWaypoint(waypointEntities[i]));

            var segmentsBuffer = EntityManager.GetBuffer<RouteSegment>(routeEntity);
            for (int i = 0; i < segmentEntities.Count; i++)
                segmentsBuffer.Add(new RouteSegment(segmentEntities[i]));

            if (!EntityManager.HasComponent<Created>(routeEntity))
                EntityManager.AddComponentData(routeEntity, default(Created));
            if (!EntityManager.HasComponent<Updated>(routeEntity))
                EntityManager.AddComponentData(routeEntity, default(Updated));
            if (!EntityManager.HasComponent<BatchesUpdated>(routeEntity))
                EntityManager.AddComponentData(routeEntity, default(BatchesUpdated));

            ApplyConfiguredDefaultsToNewRoute(routeEntity);
            return true;
        }

        private static bool IsSegmentPathFailed(in PathInformation info)
        {
            return (info.m_State & PathFlags.Pending) == 0
                && (info.m_Distance < 0f || (info.m_State & (PathFlags.Failed | PathFlags.Obsolete | PathFlags.Stuck)) != 0);
        }

        private void StepVerifyAndSettleRoutes()
        {
            if (++_stageWaitFrames < 8)
            {
                ProgressPercent = math.min(0.95f, ProgressPercent + 0.01f);
                return;
            }
            _stageWaitFrames = 0;

            int pendingSegments = 0;
            int failedSegments = 0;
            int failedRoutes = 0;
            var failureSummaries = new List<string>();

            for (int r = 0; r < _createdRouteEntities.Count; r++)
            {
                Entity routeEnt = _createdRouteEntities[r];
                if (routeEnt == Entity.Null || !EntityManager.Exists(routeEnt) || EntityManager.HasComponent<Deleted>(routeEnt))
                    continue;
                if (!EntityManager.HasBuffer<RouteSegment>(routeEnt))
                    continue;

                bool routeHasFailure = false;
                var segs = EntityManager.GetBuffer<RouteSegment>(routeEnt);
                for (int s = 0; s < segs.Length; s++)
                {
                    Entity segEnt = segs[s].m_Segment;
                    if (segEnt == Entity.Null || !EntityManager.Exists(segEnt))
                        continue;

                    if (EntityManager.HasComponent<PathInformation>(segEnt))
                    {
                        var info = EntityManager.GetComponentData<PathInformation>(segEnt);
                        if ((info.m_State & PathFlags.Pending) != 0)
                        {
                            pendingSegments++;
                        }
                        else if (IsSegmentPathFailed(in info))
                        {
                            routeHasFailure = true;
                            failedSegments++;
                            failureSummaries.Add($"route#{routeEnt.Index} seg[{s}] dist={info.m_Distance:F1} state={info.m_State}");
                        }
                    }
                }

                if (routeHasFailure)
                {
                    failedRoutes++;
                    if (_verifyPass < 3)
                        RefreshRoutePathfinding(routeEnt, onlyBrokenSegments: true);
                }
            }

            if (failedRoutes > 0 && _verifyPass < 3)
            {
                _verifyPass++;
                ProgressText = ModLocalization.Format("AutoSubwayLines.Status.ResolvingPathfinding",
                    "Resolving metro pathfinding (pass {0}/3, {1} segments remaining)...", _verifyPass, pendingSegments + failedSegments);
                return;
            }

            if (pendingSegments > 0 && _verifyPendingWaitPasses < 10)
            {
                _verifyPendingWaitPasses++;
                ProgressText = ModLocalization.Format("AutoSubwayLines.Status.WaitingPathfinding",
                    "Waiting for metro pathfinding ({0} segments pending)...", pendingSegments);
                return;
            }

            int builtLines = _createdRouteEntities.Count;
            PlannedRoutes.Clear();
            _stage = GenerationStage.Idle;
            PlanStatus = "done";
            ProgressPercent = 1.0f;

            if (failedRoutes > 0)
            {
                ProgressText = $"Built {builtLines} metro line(s), {failedRoutes} line(s) reported unreachable segment(s) — check log.";
                for (int i = 0; i < failureSummaries.Count; i++)
                    log.Warn($"Subway pathfinding warning: {failureSummaries[i]}");
            }
            else
            {
                ProgressText = ModLocalization.Format("AutoSubwayLines.Status.BuiltLines",
                    "Successfully built {0} metro line(s)!", builtLines);
            }

            RefreshDiagnosticsInternal();
            PlanRevision++;
            log.Info($"Subway build pipeline finished: {builtLines} route(s) created ({failedRoutes} with warnings, {pendingSegments} pending).");
        }

        private void RefreshRoutePathfinding(Entity routeEntity, bool onlyBrokenSegments = false)
        {
            var segEntities = new List<Entity>();
            var waypointsToRefresh = new HashSet<int>();
            int wpCount = EntityManager.HasBuffer<RouteWaypoint>(routeEntity)
                ? EntityManager.GetBuffer<RouteWaypoint>(routeEntity).Length
                : 0;

            if (EntityManager.HasBuffer<RouteSegment>(routeEntity))
            {
                var segs = EntityManager.GetBuffer<RouteSegment>(routeEntity);
                for (int s = 0; s < segs.Length; s++)
                {
                    Entity seg = segs[s].m_Segment;
                    if (seg == Entity.Null || !EntityManager.Exists(seg))
                        continue;

                    bool refreshThis = !onlyBrokenSegments;
                    if (!refreshThis && EntityManager.HasComponent<PathInformation>(seg))
                    {
                        var info = EntityManager.GetComponentData<PathInformation>(seg);
                        refreshThis = IsSegmentPathFailed(in info);
                    }

                    if (!refreshThis)
                        continue;

                    segEntities.Add(seg);
                    if (wpCount > 0)
                    {
                        waypointsToRefresh.Add(s % wpCount);
                        waypointsToRefresh.Add((s + 1) % wpCount);
                    }
                }
            }

            for (int i = 0; i < segEntities.Count; i++)
            {
                Entity seg = segEntities[i];
                if (EntityManager.HasComponent<PathTargets>(seg))
                    EntityManager.SetComponentData(seg, default(PathTargets));

                if (!EntityManager.HasComponent<Updated>(seg))
                    EntityManager.AddComponentData(seg, default(Updated));
            }

            if (wpCount > 0)
            {
                var wps = EntityManager.GetBuffer<RouteWaypoint>(routeEntity);
                foreach (int wpIdx in waypointsToRefresh)
                {
                    Entity wp = wps[wpIdx].m_Waypoint;
                    if (wp != Entity.Null && EntityManager.Exists(wp) && !EntityManager.HasComponent<Updated>(wp))
                        EntityManager.AddComponentData(wp, default(Updated));
                }
            }

            if (!EntityManager.HasComponent<Updated>(routeEntity))
                EntityManager.AddComponentData(routeEntity, default(Updated));
        }

        private void ExecuteRepairBrokenLines()
        {
            _assigner.AnalyzeNow();
            int repairedRoutes = 0;

            using var routes = _existingSubwayRouteQuery.ToEntityArray(Allocator.Temp);
            for (int r = 0; r < routes.Length; r++)
            {
                Entity routeEnt = routes[r];
                if (!IsSubwayRouteEntity(routeEnt))
                    continue;

                bool hasFailedSeg = false;
                if (EntityManager.HasBuffer<RouteSegment>(routeEnt))
                {
                    var segs = EntityManager.GetBuffer<RouteSegment>(routeEnt);
                    for (int s = 0; s < segs.Length; s++)
                    {
                        Entity segEnt = segs[s].m_Segment;
                        if (segEnt == Entity.Null || !EntityManager.Exists(segEnt))
                            continue;
                        if (EntityManager.HasComponent<PathInformation>(segEnt))
                        {
                            var info = EntityManager.GetComponentData<PathInformation>(segEnt);
                            if (IsSegmentPathFailed(in info))
                            {
                                hasFailedSeg = true;
                                break;
                            }
                        }
                    }
                }

                if (hasFailedSeg)
                {
                    RefreshRoutePathfinding(routeEnt, onlyBrokenSegments: false);
                    repairedRoutes++;
                }
            }

            RefreshDiagnosticsInternal();
            ProgressText = ModLocalization.Format("AutoSubwayLines.Status.Repaired",
                "Re-evaluated pathfinding on {0} metro line(s).", repairedRoutes);
            CustomizationStatus = ProgressText;
            PlanRevision++;
            log.Info($"RepairBrokenLines: refreshed pathfinding on {repairedRoutes} metro line(s).");
        }

        private void ExecuteDeleteAllLines()
        {
            PlannedRoutes.Clear();
            PlanStatus = "idle";

            int deletedLines = 0;
            using var routes = _existingSubwayRouteQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < routes.Length; i++)
            {
                Entity routeEnt = routes[i];
                if (!IsSubwayRouteEntity(routeEnt))
                    continue;

                if (EntityManager.HasBuffer<RouteWaypoint>(routeEnt))
                {
                    var wps = EntityManager.GetBuffer<RouteWaypoint>(routeEnt);
                    for (int w = 0; w < wps.Length; w++)
                    {
                        Entity wp = wps[w].m_Waypoint;
                        if (wp != Entity.Null && EntityManager.Exists(wp) && !EntityManager.HasComponent<Deleted>(wp))
                            EntityManager.AddComponentData(wp, default(Deleted));
                    }
                }

                if (EntityManager.HasBuffer<RouteSegment>(routeEnt))
                {
                    var segs = EntityManager.GetBuffer<RouteSegment>(routeEnt);
                    for (int s = 0; s < segs.Length; s++)
                    {
                        Entity seg = segs[s].m_Segment;
                        if (seg != Entity.Null && EntityManager.Exists(seg) && !EntityManager.HasComponent<Deleted>(seg))
                            EntityManager.AddComponentData(seg, default(Deleted));
                    }
                }

                if (!EntityManager.HasComponent<Deleted>(routeEnt))
                    EntityManager.AddComponentData(routeEnt, default(Deleted));
                deletedLines++;
            }

            RefreshDiagnosticsInternal();
            ProgressPercent = 0f;
            ProgressText = ModLocalization.Format("AutoSubwayLines.Status.AllRemoved",
                "Removed {0} metro line(s). Subway stations and yards preserved.", deletedLines);
            CustomizationStatus = ProgressText;
            PlanRevision++;
            log.Info($"Deleted all subway lines: {deletedLines} line(s) removed (stations & depots preserved).");
        }
    }
}
