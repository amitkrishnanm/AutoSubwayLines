using System;
using System.Collections.Generic;
using Colossal.Entities;
using Game.Areas;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Policies;
using Game.Prefabs;
using Game.Routes;
using Game.SceneFlow;
using Game.UI;
using Game.UI.InGame;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace AutoSubwayLines
{
    public partial class SubwayLineGenerator
    {
        private readonly struct PendingCustomName
        {
            public readonly Entity Target;
            public readonly string Name;

            public PendingCustomName(Entity target, string name)
            {
                Target = target;
                Name = name;
            }
        }

        private readonly struct PendingPolicyChange
        {
            public readonly Entity Target;
            public readonly Entity Policy;
            public readonly bool Active;
            public readonly float Adjustment;

            public PendingPolicyChange(Entity target, Entity policy, bool active, float adjustment)
            {
                Target = target;
                Policy = policy;
                Active = active;
                Adjustment = adjustment;
            }
        }

        private EntityQuery _transportConfigQuery;
        private PoliciesUISystem _policiesUISystem;
        private readonly List<Entity> _pendingVehicleModelRoutes = new List<Entity>();
        private readonly List<PendingCustomName> _pendingCustomNames = new List<PendingCustomName>();
        private readonly List<PendingPolicyChange> _pendingPolicyChanges = new List<PendingPolicyChange>();

        public int TicketPriceMin { get; private set; } = 0;
        public int TicketPriceMax { get; private set; } = 50;
        public int TicketPriceGameDefault { get; private set; } = 10;

        public void UpdateDiscoveredPrefabs()
        {
            UpdateDiscoveredSubwayVehicles();
            RefreshTicketPriceConfig();
        }

        public bool RefreshTicketPriceConfig()
        {
            if (TryGetTicketPricePolicy(out _, out _, out int maxPrice, out int defaultPrice))
            {
                TicketPriceMin = 0;
                TicketPriceMax = maxPrice;
                TicketPriceGameDefault = defaultPrice;
                return true;
            }
            return false;
        }

        private bool TryGetTicketPricePolicy(out Entity policyEntity, out int minPrice, out int maxPrice, out int defaultPrice)
        {
            policyEntity = Entity.Null;
            minPrice = 0;
            maxPrice = 50;
            defaultPrice = 10;

            if (_prefabSystem == null)
                return false;

            if (_transportConfigQuery == default)
                _transportConfigQuery = GetEntityQuery(ComponentType.ReadOnly<UITransportConfigurationData>());

            if (_transportConfigQuery.IsEmptyIgnoreFilter)
                return false;

            try
            {
                var configPrefab = _prefabSystem.GetSingletonPrefab<UITransportConfigurationPrefab>(_transportConfigQuery);
                if (configPrefab == null || configPrefab.m_TicketPricePolicy == null)
                    return false;

                policyEntity = _prefabSystem.GetEntity(configPrefab.m_TicketPricePolicy);
                if (policyEntity == Entity.Null || !EntityManager.Exists(policyEntity))
                    return false;

                if (EntityManager.HasComponent<PolicySliderData>(policyEntity))
                {
                    var sliderData = EntityManager.GetComponentData<PolicySliderData>(policyEntity);
                    minPrice = Mathf.RoundToInt(sliderData.m_Range.min);
                    maxPrice = math.max(1, Mathf.RoundToInt(sliderData.m_Range.max));
                    defaultPrice = math.clamp(Mathf.RoundToInt(sliderData.m_Default), minPrice, maxPrice);
                }

                return true;
            }
            catch (Exception ex)
            {
                log.Warn($"TryGetTicketPricePolicy failed: {ex.Message}");
                return false;
            }
        }

        public void UpdateDiscoveredSubwayVehicles()
        {
            FindSubwayVehiclePrefabs(out _);
        }

        private bool FindSubwayVehiclePrefabs(out Dictionary<string, Entity> nameToEntity)
        {
            nameToEntity = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase);
            if (_subwayVehiclePrefabQuery.IsEmptyIgnoreFilter)
                return false;

            var discovered = new List<SubwayVehicleInfo>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeDict = GameManager.instance?.localizationManager?.activeDictionary;

            using (var entities = _subwayVehiclePrefabQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity e = entities[i];
                    var trainData = EntityManager.GetComponentData<TrainData>(e);
                    if ((trainData.m_TrackType & TrackTypes.Subway) == 0)
                        continue;

                    var ptData = EntityManager.GetComponentData<PublicTransportVehicleData>(e);
                    if ((ptData.m_PurposeMask & PublicTransportPurpose.TransportLine) == 0)
                        continue;

                    bool hasEngine = EntityManager.HasComponent<TrainEngineData>(e);
                    bool hasCarriage = EntityManager.HasComponent<TrainCarriageData>(e);
                    bool hasMultipleUnit = EntityManager.HasComponent<MultipleUnitTrainData>(e);
                    if (!((hasEngine && hasMultipleUnit) || (hasCarriage && !hasMultipleUnit)))
                        continue;

                    string pName = GetPrefabName(e);
                    if (string.IsNullOrEmpty(pName))
                        continue;

                    if (!nameToEntity.ContainsKey(pName))
                        nameToEntity[pName] = e;

                    if (!seenNames.Add(pName))
                        continue;

                    int capacity = math.max(0, ptData.m_PassengerCapacity);
                    if (EntityManager.TryGetBuffer<VehicleCarriageElement>(e, true, out var carriages))
                    {
                        for (int c = 0; c < carriages.Length; c++)
                        {
                            var carriage = carriages[c];
                            if (carriage.m_Prefab != Entity.Null &&
                                EntityManager.TryGetComponent<PublicTransportVehicleData>(carriage.m_Prefab, out var carriagePt))
                            {
                                capacity += math.max(0, carriagePt.m_PassengerCapacity) * math.max(1, carriage.m_Count.x);
                            }
                        }
                    }

                    string title = pName;
                    if (activeDict != null && activeDict.TryGetValue($"Assets.NAME[{pName}]", out string locTitle) && !string.IsNullOrWhiteSpace(locTitle))
                        title = locTitle.Trim();

                    string icon = "Media/Game/Icons/Subway.svg";
                    if (_prefabSystem != null && _prefabSystem.TryGetPrefab<PrefabBase>(e, out var prefabBase) && prefabBase != null)
                        icon = ImageSystem.GetThumbnail(prefabBase) ?? "Media/Game/Icons/Subway.svg";

                    string energy = (trainData.m_EnergyType & EnergyTypes.Electricity) != 0 ? "Electricity" :
                                    (trainData.m_EnergyType & EnergyTypes.Fuel) != 0 ? "Fuel" : "Electricity";

                    discovered.Add(new SubwayVehicleInfo
                    {
                        PrefabName = pName,
                        Title = title,
                        Thumbnail = icon,
                        Capacity = capacity,
                        EnergyType = energy,
                        IsMultipleUnit = hasMultipleUnit
                    });
                }
            }

            discovered.Sort((a, b) =>
            {
                int capCmp = a.Capacity.CompareTo(b.Capacity);
                return capCmp != 0 ? capCmp : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });

            if (HasVehicleListChanged(Mod.setting.DiscoveredSubwayVehicles, discovered))
            {
                Mod.setting.DiscoveredSubwayVehicles.Clear();
                Mod.setting.DiscoveredSubwayVehicles.AddRange(discovered);
                Mod.setting.DiscoveredVehiclesVersion++;
                log.Info($"Discovered {discovered.Count} subway vehicle model(s).");
            }

            return discovered.Count > 0;
        }

        private static bool HasVehicleListChanged(List<SubwayVehicleInfo> existing, List<SubwayVehicleInfo> updated)
        {
            if (existing.Count != updated.Count)
                return true;

            for (int i = 0; i < existing.Count; i++)
            {
                if (existing[i].PrefabName != updated[i].PrefabName ||
                    existing[i].Title != updated[i].Title ||
                    existing[i].Thumbnail != updated[i].Thumbnail ||
                    existing[i].Capacity != updated[i].Capacity ||
                    existing[i].EnergyType != updated[i].EnergyType ||
                    existing[i].IsMultipleUnit != updated[i].IsMultipleUnit)
                {
                    return true;
                }
            }
            return false;
        }

        private List<Entity> ResolveSelectedVehicleEntities(string selection, Dictionary<string, Entity> nameToEntity)
        {
            var resolved = new List<Entity>();
            if (string.IsNullOrWhiteSpace(selection) || selection.Equals("Default", StringComparison.OrdinalIgnoreCase))
                return resolved;

            string[] parts = selection.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim();
                if (nameToEntity.TryGetValue(trimmed, out Entity prefabEnt) &&
                    prefabEnt != Entity.Null &&
                    !resolved.Contains(prefabEnt))
                {
                    resolved.Add(prefabEnt);
                }
            }
            return resolved;
        }

        private void SetRouteVehicleModels(Entity routeEntity, List<Entity> selectedVehicles)
        {
            if (!EntityManager.HasBuffer<VehicleModel>(routeEntity))
                return;

            var buffer = EntityManager.GetBuffer<VehicleModel>(routeEntity);
            buffer.Clear();

            for (int i = 0; i < selectedVehicles.Count; i++)
            {
                buffer.Add(new VehicleModel
                {
                    m_PrimaryPrefab = selectedVehicles[i],
                    m_SecondaryPrefab = Entity.Null
                });
            }
        }

        private void QueueCustomName(Entity target, string name)
        {
            if (target == Entity.Null || string.IsNullOrWhiteSpace(name))
                return;

            _pendingCustomNames.Add(new PendingCustomName(target, name));
        }

        private void QueuePolicyChange(Entity target, Entity policy, bool active, float adjustment)
        {
            if (target == Entity.Null || policy == Entity.Null)
                return;

            _pendingPolicyChanges.Add(new PendingPolicyChange(target, policy, active, adjustment));
        }

        private void ClearDeferredEndFrameActions()
        {
            _pendingCustomNames.Clear();
            _pendingPolicyChanges.Clear();
            _pendingVehicleModelRoutes.Clear();
        }

        internal void FlushDeferredEndFrameActions()
        {
            if (_pendingCustomNames.Count > 0)
            {
                var pendingNames = new List<PendingCustomName>(_pendingCustomNames);
                _pendingCustomNames.Clear();

                _nameSystem ??= World.GetOrCreateSystemManaged<NameSystem>();
                for (int i = 0; i < pendingNames.Count; i++)
                {
                    var item = pendingNames[i];
                    if (item.Target != Entity.Null &&
                        EntityManager.Exists(item.Target) &&
                        !EntityManager.HasComponent<Deleted>(item.Target))
                    {
                        _nameSystem?.SetCustomName(item.Target, item.Name);
                    }
                }
            }

            if (_pendingPolicyChanges.Count > 0)
            {
                var pendingPolicies = new List<PendingPolicyChange>(_pendingPolicyChanges);
                _pendingPolicyChanges.Clear();

                _policiesUISystem ??= World.GetOrCreateSystemManaged<PoliciesUISystem>();
                for (int i = 0; i < pendingPolicies.Count; i++)
                {
                    var item = pendingPolicies[i];
                    if (item.Target != Entity.Null &&
                        EntityManager.Exists(item.Target) &&
                        !EntityManager.HasComponent<Deleted>(item.Target) &&
                        item.Policy != Entity.Null &&
                        EntityManager.Exists(item.Policy) &&
                        EntityManager.HasBuffer<Policy>(item.Target))
                    {
                        _policiesUISystem?.SetPolicy(item.Target, item.Policy, item.Active, item.Adjustment);
                    }
                }
            }
        }

        private void ApplyTicketPricePolicyToRoute(Entity routeEntity, Entity policyEntity, int price, int minPrice, int maxPrice)
        {
            if (policyEntity == Entity.Null || !EntityManager.HasBuffer<Policy>(routeEntity))
                return;

            bool active = price > 0;
            float adjustment = math.clamp(price, minPrice, maxPrice);
            QueuePolicyChange(routeEntity, policyEntity, active, adjustment);
        }

        private void ApplyConfiguredDefaultsToNewRoute(Entity routeEntity)
        {
            if (Mod.setting == null || routeEntity == Entity.Null || !EntityManager.Exists(routeEntity))
                return;

            string vehicleSel = Mod.setting.SelectedSubwayVehicles;
            if (!string.IsNullOrWhiteSpace(vehicleSel) &&
                !vehicleSel.Equals("Default", StringComparison.OrdinalIgnoreCase))
            {
                _pendingVehicleModelRoutes.Add(routeEntity);
            }

            int configuredPrice = math.max(0, Mod.setting.DefaultTicketPrice);
            if (TryGetTicketPricePolicy(out Entity policyEntity, out int policyMin, out int maxPrice, out _))
            {
                ApplyTicketPricePolicyToRoute(routeEntity, policyEntity, configuredPrice, policyMin, maxPrice);
            }
        }

        private void ProcessDeferredLineCustomization()
        {
            if (_pendingVehicleModelRoutes.Count == 0 || Mod.setting == null)
                return;

            string vehicleSel = Mod.setting.SelectedSubwayVehicles;
            if (string.IsNullOrWhiteSpace(vehicleSel) ||
                vehicleSel.Equals("Default", StringComparison.OrdinalIgnoreCase))
            {
                _pendingVehicleModelRoutes.Clear();
                return;
            }

            if (!FindSubwayVehiclePrefabs(out var nameToEntity))
                return;

            var selectedEntities = ResolveSelectedVehicleEntities(vehicleSel, nameToEntity);
            if (selectedEntities.Count == 0)
            {
                _pendingVehicleModelRoutes.Clear();
                return;
            }

            for (int i = _pendingVehicleModelRoutes.Count - 1; i >= 0; i--)
            {
                Entity routeEntity = _pendingVehicleModelRoutes[i];
                if (routeEntity == Entity.Null ||
                    !EntityManager.Exists(routeEntity) ||
                    EntityManager.HasComponent<Deleted>(routeEntity))
                {
                    _pendingVehicleModelRoutes.RemoveAt(i);
                    continue;
                }

                if (EntityManager.HasComponent<Created>(routeEntity))
                    continue;

                SetRouteVehicleModels(routeEntity, selectedEntities);
                _pendingVehicleModelRoutes.RemoveAt(i);
            }
        }

        private void ExecuteApplySubwayTypeToExistingLines(Entity districtFilter)
        {
            if (Mod.setting == null)
                return;

            string selection = Mod.setting.SelectedSubwayVehicles ?? "Default";
            string districtName = GetDistrictDisplayName(districtFilter);

            var selectedVehicles = new List<Entity>();
            if (!selection.Equals("Default", StringComparison.OrdinalIgnoreCase))
            {
                FindSubwayVehiclePrefabs(out var nameToEntity);
                selectedVehicles = ResolveSelectedVehicleEntities(selection, nameToEntity);
                if (selectedVehicles.Count == 0)
                {
                    log.Warn($"ApplySubwayType: Selection '{selection}' matched no unlocked subway vehicle prefabs.");
                    return;
                }
            }

            int updated = ForEachMatchingExistingSubwayLine(districtFilter, lineEntity =>
            {
                SetRouteVehicleModels(lineEntity, selectedVehicles);
            });

            ProgressText = ModLocalization.Format("AutoSubwayLines.Status.AppliedSubwayType",
                "Updated subway train type on {0} line(s) in {1}.", updated, districtName);
            CustomizationStatus = ProgressText;
            PlanRevision++;
        }

        private void ExecuteApplyTicketPriceToExistingLines(Entity districtFilter)
        {
            if (Mod.setting == null)
                return;

            string districtName = GetDistrictDisplayName(districtFilter);
            if (!TryGetTicketPricePolicy(out Entity policyEntity, out int minPrice, out int maxPrice, out int gameDefault))
            {
                log.Warn("ApplyTicketPrice: Ticket price policy entity not available.");
                return;
            }

            int targetPrice = math.clamp(Mod.setting.DefaultTicketPrice < 0 ? gameDefault : Mod.setting.DefaultTicketPrice, 0, maxPrice);
            int updated = ForEachMatchingExistingSubwayLine(districtFilter, lineEntity =>
            {
                ApplyTicketPricePolicyToRoute(lineEntity, policyEntity, targetPrice, minPrice, maxPrice);
            });

            string priceLabel = targetPrice == 0
                ? ModLocalization.Translate("AutoSubwayLines.UI.Fleet.Price.Free", "Free ($0)")
                : $"${targetPrice}";
            ProgressText = ModLocalization.Format("AutoSubwayLines.Status.AppliedTicketPrice",
                "Updated ticket price to {0} on {1} line(s) in {2}.", priceLabel, updated, districtName);
            CustomizationStatus = ProgressText;
            PlanRevision++;
        }

        private int ForEachMatchingExistingSubwayLine(Entity districtFilter, Action<Entity> action)
        {
            int updated = 0;
            using var lines = _existingSubwayRouteQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < lines.Length; i++)
            {
                Entity lineEntity = lines[i];
                if (!IsSubwayRouteEntity(lineEntity))
                    continue;

                if (districtFilter != Entity.Null && !IsSubwayLineInDistrict(lineEntity, districtFilter))
                    continue;

                action(lineEntity);
                updated++;
            }
            return updated;
        }

        private bool IsSubwayLineInDistrict(Entity lineEntity, Entity districtFilter)
        {
            if (districtFilter == Entity.Null)
                return true;

            if (!EntityManager.HasBuffer<RouteWaypoint>(lineEntity))
                return false;

            var waypoints = EntityManager.GetBuffer<RouteWaypoint>(lineEntity);
            for (int i = 0; i < waypoints.Length; i++)
            {
                Entity wp = waypoints[i].m_Waypoint;
                if (wp == Entity.Null || !EntityManager.Exists(wp))
                    continue;

                if (EntityManager.HasComponent<Connected>(wp))
                {
                    Entity stopEntity = EntityManager.GetComponentData<Connected>(wp).m_Connected;
                    if (stopEntity != Entity.Null && EntityManager.Exists(stopEntity))
                    {
                        if (EntityManager.HasComponent<CurrentDistrict>(stopEntity) &&
                            EntityManager.GetComponentData<CurrentDistrict>(stopEntity).m_District == districtFilter)
                            return true;

                        if (EntityManager.HasComponent<Game.Objects.Transform>(stopEntity) &&
                            IsPointInDistrict(districtFilter, EntityManager.GetComponentData<Game.Objects.Transform>(stopEntity).m_Position))
                            return true;
                    }
                }
            }

            return false;
        }
    }
}
