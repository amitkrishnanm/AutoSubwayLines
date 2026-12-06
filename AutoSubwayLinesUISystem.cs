using System;
using System.Collections.Generic;
using Colossal.Logging;
using Colossal.UI.Binding;
using Game.Areas;
using Game.Common;
using Game.Rendering;
using Game.Tools;
using Game.UI;
using Newtonsoft.Json;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoSubwayLines
{
    public class DistrictOptionItem
    {
        public int id;
        public string name;
    }

    public partial class AutoSubwayLinesUISystem : UISystemBase
    {
        private static new readonly ILog log = LogManager.GetLogger($"{nameof(AutoSubwayLines)}.{nameof(AutoSubwayLinesUISystem)}");
        private const string kGroup = "autoSubwayLines";

        public static AutoSubwayLinesUISystem Instance { get; private set; }
        public static int HoveredRouteId { get; set; } = 0;
        public static int HoveredStopIndex { get; set; } = -1;
        public static int HoveredDiagnosticIndex { get; set; } = -1;
        public static int HoveredTrackSegmentId { get; set; } = 0;

        public bool IsPanelVisible => m_PanelVisible != null && m_PanelVisible.value;

        private ValueBinding<bool> m_PanelVisible;
        private ValueBinding<string> m_PlanStatus;
        private ValueBinding<string> m_PlanJson;
        private ValueBinding<string> m_DiagnosticsJson;
        private ValueBinding<string> m_StatusMessage;
        private ValueBinding<string> m_CustomizationStatus;
        private ValueBinding<float> m_BuildProgress;
        private ValueBinding<int> m_PlanSeed;
        private ValueBinding<string> m_DistrictsList;
        private ValueBinding<int> m_SelectedDistrict;
        private ValueBinding<string> m_SubwayVehiclesJson;
        private ValueBinding<string> m_SelectedSubwayVehicles;
        private ValueBinding<int> m_DefaultTicketPrice;
        private ValueBinding<int> m_TicketPriceMin;
        private ValueBinding<int> m_TicketPriceMax;
        private ValueBinding<int> m_TicketPriceGameDefault;
        private ValueBinding<string> m_ColorMode;
        private ValueBinding<int> m_MinStationsPerLine;
        private ValueBinding<int> m_MaxStationsPerLine;
        private ValueBinding<int> m_MaxRouteLength;
        private ValueBinding<bool> m_PreferLoopRoutes;
        private ValueBinding<bool> m_AllowTerminusReversals;
        private ValueBinding<bool> m_ConnectInterchangeHubs;
        private ValueBinding<bool> m_SkipServedStations;
        private ValueBinding<bool> m_HighlightDiagnostics;
        private ValueBinding<bool> m_AutoGenerateOnLoad;
        private ValueBinding<string> m_ModVersion;
        private ValueBinding<string> m_TrackStatus;
        private ValueBinding<string> m_TrackPlanJson;
        private ValueBinding<string> m_TrackStatusMessage;
        private ValueBinding<bool> m_CloseTrackLoop;
        private ValueBinding<string> m_TrackTopology;
        private ValueBinding<bool> m_GroupTracksByDistrict;
        private ValueBinding<bool> m_PerDistrictLines;
        private ValueBinding<bool> m_BidirectionalRingLoops;

        private EntityQuery _districtQuery;
        private SubwayLineGenerator _generator;
        private SubwayTrackConnectorSystem _trackConnector;
        private int _lastSyncedPlanRevision = -1;
        private int _lastSyncedTrackRevision = -1;
        private int _lastSyncedVehicleVersion = -1;

        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;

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

            AddBinding(m_PanelVisible = new ValueBinding<bool>(kGroup, "panelVisible", false));
            AddBinding(m_PlanStatus = new ValueBinding<string>(kGroup, "planStatus", "idle"));
            AddBinding(m_PlanJson = new ValueBinding<string>(kGroup, "planJson", "[]"));
            AddBinding(m_DiagnosticsJson = new ValueBinding<string>(kGroup, "diagnosticsJson", "{}"));
            AddBinding(m_StatusMessage = new ValueBinding<string>(kGroup, "statusMessage", ""));
            AddBinding(m_CustomizationStatus = new ValueBinding<string>(kGroup, "customizationStatus", ""));
            AddBinding(m_BuildProgress = new ValueBinding<float>(kGroup, "buildProgress", 0f));
            AddBinding(m_PlanSeed = new ValueBinding<int>(kGroup, "planSeed", 1));
            AddBinding(m_DistrictsList = new ValueBinding<string>(kGroup, "districtsList", "[]"));
            AddBinding(m_SelectedDistrict = new ValueBinding<int>(kGroup, "selectedDistrict", 0));
            AddBinding(m_SubwayVehiclesJson = new ValueBinding<string>(kGroup, "subwayVehiclesJson", "[]"));
            AddBinding(m_SelectedSubwayVehicles = new ValueBinding<string>(kGroup, "selectedSubwayVehicles", "Default"));
            AddBinding(m_DefaultTicketPrice = new ValueBinding<int>(kGroup, "defaultTicketPrice", 10));
            AddBinding(m_TicketPriceMin = new ValueBinding<int>(kGroup, "ticketPriceMin", 0));
            AddBinding(m_TicketPriceMax = new ValueBinding<int>(kGroup, "ticketPriceMax", 50));
            AddBinding(m_TicketPriceGameDefault = new ValueBinding<int>(kGroup, "ticketPriceGameDefault", 10));
            AddBinding(m_ColorMode = new ValueBinding<string>(kGroup, "colorMode", "perStation"));
            AddBinding(m_MinStationsPerLine = new ValueBinding<int>(kGroup, "minStationsPerLine", 2));
            AddBinding(m_MaxStationsPerLine = new ValueBinding<int>(kGroup, "maxStationsPerLine", 14));
            AddBinding(m_MaxRouteLength = new ValueBinding<int>(kGroup, "maxRouteLength", 25000));
            AddBinding(m_PreferLoopRoutes = new ValueBinding<bool>(kGroup, "preferLoopRoutes", true));
            AddBinding(m_AllowTerminusReversals = new ValueBinding<bool>(kGroup, "allowTerminusReversals", true));
            AddBinding(m_ConnectInterchangeHubs = new ValueBinding<bool>(kGroup, "connectInterchangeHubs", false));
            AddBinding(m_SkipServedStations = new ValueBinding<bool>(kGroup, "skipServedStations", true));
            AddBinding(m_HighlightDiagnostics = new ValueBinding<bool>(kGroup, "highlightDiagnostics", true));
            AddBinding(m_AutoGenerateOnLoad = new ValueBinding<bool>(kGroup, "autoGenerateOnLoad", false));
            AddBinding(m_ModVersion = new ValueBinding<string>(kGroup, "modVersion", Setting.ModVersionString));
            AddBinding(m_TrackStatus = new ValueBinding<string>(kGroup, "trackStatus", "idle"));
            AddBinding(m_TrackPlanJson = new ValueBinding<string>(kGroup, "trackPlanJson", "{}"));
            AddBinding(m_TrackStatusMessage = new ValueBinding<string>(kGroup, "trackStatusMessage", ""));
            AddBinding(m_CloseTrackLoop = new ValueBinding<bool>(kGroup, "closeTrackLoop", true));
            AddBinding(m_TrackTopology = new ValueBinding<string>(kGroup, "trackTopology", "ringSpokes"));
            AddBinding(m_GroupTracksByDistrict = new ValueBinding<bool>(kGroup, "groupTracksByDistrict", true));
            AddBinding(m_PerDistrictLines = new ValueBinding<bool>(kGroup, "perDistrictLines", true));
            AddBinding(m_BidirectionalRingLoops = new ValueBinding<bool>(kGroup, "bidirectionalRingLoops", false));

            AddBinding(new TriggerBinding(kGroup, "previewTrackPlan", () => GetTrackConnector()?.RequestPreviewTrackPlan(ResolveDistrictEntity(m_SelectedDistrict.value))));
            AddBinding(new TriggerBinding(kGroup, "discardTrackPlan", () => GetTrackConnector()?.RequestDiscardTrackPlan()));
            AddBinding(new TriggerBinding(kGroup, "buildTracks", () => GetTrackConnector()?.RequestBuildTracks(alsoPlanLines: false)));
            AddBinding(new TriggerBinding(kGroup, "buildTracksAndPlanLines", () => GetTrackConnector()?.RequestBuildTracks(alsoPlanLines: true)));
            AddBinding(new TriggerBinding<int, bool>(kGroup, "toggleTrackSegment", (segId, en) => GetTrackConnector()?.ToggleTrackSegment(segId, en)));
            AddBinding(new TriggerBinding<int>(kGroup, "hoverTrackSegment", id => HoveredTrackSegmentId = id));
            AddBinding(new TriggerBinding<bool>(kGroup, "setCloseTrackLoop", v => UpdateSettingBool(s => s.CloseTrackLoop = v, m_CloseTrackLoop, v)));
            AddBinding(new TriggerBinding<string>(kGroup, "setTrackTopology", OnSetTrackTopology));
            AddBinding(new TriggerBinding<bool>(kGroup, "setGroupTracksByDistrict", v => UpdateSettingBool(s => s.GroupTracksByDistrict = v, m_GroupTracksByDistrict, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setPerDistrictLines", v => UpdateSettingBool(s => s.PerDistrictLines = v, m_PerDistrictLines, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setBidirectionalRingLoops", v => UpdateSettingBool(s => s.BidirectionalRingLoops = v, m_BidirectionalRingLoops, v)));

            AddBinding(new TriggerBinding(kGroup, "togglePanel", OnTogglePanel));
            AddBinding(new TriggerBinding(kGroup, "openPanel", OpenPanel));
            AddBinding(new TriggerBinding(kGroup, "closePanel", ClosePanel));
            AddBinding(new TriggerBinding(kGroup, "calculatePlan", () => OnTriggerCalculatePlan(false)));
            AddBinding(new TriggerBinding(kGroup, "newAlternativePlan", () => OnTriggerCalculatePlan(true)));
            AddBinding(new TriggerBinding(kGroup, "buildPlan", () => GetGenerator()?.RequestBuildPlan()));
            AddBinding(new TriggerBinding(kGroup, "discardPlan", () => GetGenerator()?.RequestDiscardPlan()));
            AddBinding(new TriggerBinding(kGroup, "refreshDiagnostics", () => GetGenerator()?.RequestRefreshDiagnostics()));

            AddBinding(new TriggerBinding<int, bool>(kGroup, "toggleRoute", (routeId, enabled) => GetGenerator()?.ToggleRoute(routeId, enabled)));
            AddBinding(new TriggerBinding<int, string, bool>(kGroup, "toggleStop", (routeId, stopId, enabled) => GetGenerator()?.ToggleStop(routeId, stopId, enabled)));
            AddBinding(new TriggerBinding<int>(kGroup, "hoverRoute", id => HoveredRouteId = id));
            AddBinding(new TriggerBinding<int, int>(kGroup, "hoverStop", (routeId, idx) => { HoveredRouteId = routeId; HoveredStopIndex = idx; }));
            AddBinding(new TriggerBinding<int>(kGroup, "hoverDiagnostic", idx => HoveredDiagnosticIndex = idx));
            AddBinding(new TriggerBinding<float, float, float>(kGroup, "focusPoint", OnFocusPoint));

            AddBinding(new TriggerBinding(kGroup, "refreshDistricts", UpdateDistrictsList));
            AddBinding(new TriggerBinding<int>(kGroup, "setSelectedDistrict", id => m_SelectedDistrict?.Update(id)));
            AddBinding(new TriggerBinding(kGroup, "deleteAllLines", () => GetGenerator()?.RequestDeleteAllLines()));
            AddBinding(new TriggerBinding(kGroup, "repairBrokenLines", () => GetGenerator()?.RequestRepairBrokenLines()));

            AddBinding(new TriggerBinding<string>(kGroup, "setColorMode", OnSetColorMode));
            AddBinding(new TriggerBinding<int>(kGroup, "setMinStationsPerLine", OnSetMinStationsPerLine));
            AddBinding(new TriggerBinding<int>(kGroup, "setMaxStationsPerLine", OnSetMaxStationsPerLine));
            AddBinding(new TriggerBinding<int>(kGroup, "setMaxRouteLength", OnSetMaxRouteLength));
            AddBinding(new TriggerBinding<bool>(kGroup, "setPreferLoopRoutes", v => UpdateSettingBool(s => s.PreferLoopRoutes = v, m_PreferLoopRoutes, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setAllowTerminusReversals", v => UpdateSettingBool(s => s.AllowTerminusReversals = v, m_AllowTerminusReversals, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setConnectInterchangeHubs", v => UpdateSettingBool(s => s.ConnectInterchangeHubs = v, m_ConnectInterchangeHubs, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setSkipServedStations", v => UpdateSettingBool(s => s.SkipServedStations = v, m_SkipServedStations, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setHighlightDiagnostics", v => UpdateSettingBool(s => s.HighlightDiagnostics = v, m_HighlightDiagnostics, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setAutoGenerateOnLoad", v => UpdateSettingBool(s => s.AutoGenerateOnLoad = v, m_AutoGenerateOnLoad, v)));
            AddBinding(new TriggerBinding<string>(kGroup, "setSelectedSubwayVehicles", OnSetSelectedSubwayVehicles));
            AddBinding(new TriggerBinding<int>(kGroup, "setTicketPrice", OnSetTicketPrice));
            AddBinding(new TriggerBinding(kGroup, "applySubwayTypeToExisting", OnApplySubwayTypeToExisting));
            AddBinding(new TriggerBinding(kGroup, "applyTicketPriceToExisting", OnApplyTicketPriceToExisting));
            AddBinding(new TriggerBinding(kGroup, "resetSettings", OnResetSettings));

            SyncAllSettingsToUI();
        }

        protected override void OnGameLoaded(Colossal.Serialization.Entities.Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);
            HoveredRouteId = 0;
            HoveredStopIndex = -1;
            HoveredDiagnosticIndex = -1;
            HoveredTrackSegmentId = 0;
            _lastSyncedPlanRevision = -1;
            _lastSyncedTrackRevision = -1;
            _lastSyncedVehicleVersion = -1;

            m_PanelVisible.Update(false);
            m_PlanStatus.Update("idle");
            m_PlanJson.Update("[]");
            m_DiagnosticsJson.Update("{}");
            m_StatusMessage.Update("");
            m_CustomizationStatus.Update("");
            m_BuildProgress.Update(0f);
            m_SelectedDistrict.Update(0);
            m_TrackStatus.Update("idle");
            m_TrackPlanJson.Update("{}");
            m_TrackStatusMessage.Update("");

            UpdateDistrictsList();
            SyncAllSettingsToUI();
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();

            var gen = GetGenerator();
            if (gen == null)
                return;

            gen.FlushDeferredEndFrameActions();

            m_PlanStatus.Update(gen.PlanStatus ?? "idle");
            m_StatusMessage.Update(gen.ProgressText ?? "");
            m_CustomizationStatus.Update(gen.CustomizationStatus ?? "");
            m_BuildProgress.Update(gen.ProgressPercent);
            m_PlanSeed.Update(math.max(1, gen.PlanVariantCounter));

            if (_lastSyncedPlanRevision != gen.PlanRevision)
            {
                _lastSyncedPlanRevision = gen.PlanRevision;
                m_PlanJson.Update(JsonConvert.SerializeObject(gen.PlannedRoutes, Formatting.None));
                m_DiagnosticsJson.Update(JsonConvert.SerializeObject(gen.LatestDiagnostics ?? new NetworkHealthSummary(), Formatting.None));
            }

            if (Mod.setting != null && _lastSyncedVehicleVersion != Mod.setting.DiscoveredVehiclesVersion)
            {
                _lastSyncedVehicleVersion = Mod.setting.DiscoveredVehiclesVersion;
                m_SubwayVehiclesJson.Update(JsonConvert.SerializeObject(Mod.setting.DiscoveredSubwayVehicles, Formatting.None));
            }

            var tc = GetTrackConnector();
            if (tc != null)
            {
                m_TrackStatus.Update(tc.TrackStatus ?? "idle");
                m_TrackStatusMessage.Update(tc.StatusMessage ?? "");
                if (_lastSyncedTrackRevision != tc.PlanRevision)
                {
                    _lastSyncedTrackRevision = tc.PlanRevision;
                    m_TrackPlanJson.Update(JsonConvert.SerializeObject(tc.LatestSummary ?? new TrackConnectorSummary(), Formatting.None));
                }
            }
        }

        private SubwayLineGenerator GetGenerator() => _generator ??= World.GetExistingSystemManaged<SubwayLineGenerator>();
        private SubwayTrackConnectorSystem GetTrackConnector() => _trackConnector ??= World.GetExistingSystemManaged<SubwayTrackConnectorSystem>();

        public void SetColorMode(string mode) => m_ColorMode?.Update(mode);

        public void OpenPanel()
        {
            SyncAllSettingsToUI();
            UpdateDistrictsList();
            var gen = GetGenerator();
            if (gen != null)
            {
                gen.UpdateDiscoveredPrefabs();
                gen.RequestRefreshDiagnostics();
                m_TicketPriceMin.Update(gen.TicketPriceMin);
                m_TicketPriceMax.Update(gen.TicketPriceMax);
                m_TicketPriceGameDefault.Update(gen.TicketPriceGameDefault);
            }
            SyncAllSettingsToUI();
            m_PanelVisible.Update(true);
        }

        public void ClosePanel()
        {
            m_PanelVisible.Update(false);
            HoveredRouteId = 0;
            HoveredStopIndex = -1;
            HoveredDiagnosticIndex = -1;
            HoveredTrackSegmentId = 0;
        }

        private void OnTogglePanel()
        {
            if (IsPanelVisible) ClosePanel();
            else OpenPanel();
        }

        private void OnTriggerCalculatePlan(bool incrementVariant)
        {
            var gen = GetGenerator();
            if (gen == null) return;
            gen.RequestCalculatePlan(ResolveDistrictEntity(m_SelectedDistrict.value), incrementVariant);
        }

        private void OnApplySubwayTypeToExisting()
        {
            GetGenerator()?.RequestApplySubwayTypeToExisting(ResolveDistrictEntity(m_SelectedDistrict.value));
        }

        private void OnApplyTicketPriceToExisting()
        {
            GetGenerator()?.RequestApplyTicketPriceToExisting(ResolveDistrictEntity(m_SelectedDistrict.value));
        }

        private void OnFocusPoint(float x, float y, float z)
        {
            try
            {
                var cameraSystem = World.GetExistingSystemManaged<CameraUpdateSystem>();
                if (cameraSystem != null && cameraSystem.activeCameraController != null)
                {
                    cameraSystem.activeCameraController.pivot = new float3(x, y, z);
                }
            }
            catch (Exception ex)
            {
                log.Warn($"FocusPoint failed: {ex.Message}");
            }
        }

        public void UpdateDistrictsList()
        {
            var list = new List<DistrictOptionItem>
            {
                new DistrictOptionItem
                {
                    id = 0,
                    name = ModLocalization.Translate("AutoSubwayLines.UI.District.AllCity", "All City")
                }
            };

            var nameSystem = World.GetExistingSystemManaged<NameSystem>();
            var customDistricts = new List<DistrictOptionItem>();

            using (var entities = _districtQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity d = entities[i];
                    string dName = nameSystem?.GetRenderedLabelName(d);
                    if (string.IsNullOrWhiteSpace(dName))
                        dName = ModLocalization.Format("AutoSubwayLines.Status.DistrictFallback", "District {0}", d.Index);

                    customDistricts.Add(new DistrictOptionItem { id = d.Index, name = dName.Trim() });
                }
            }

            customDistricts.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            list.AddRange(customDistricts);

            if (m_SelectedDistrict.value != 0 && !list.Exists(d => d.id == m_SelectedDistrict.value))
                m_SelectedDistrict.Update(0);

            m_DistrictsList?.Update(JsonConvert.SerializeObject(list, Formatting.None));
        }

        private Entity ResolveDistrictEntity(int districtId)
        {
            if (districtId <= 0)
                return Entity.Null;

            using var entities = _districtQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                if (entities[i].Index == districtId)
                    return entities[i];
            }
            return Entity.Null;
        }

        private static string TopologyToWire(Setting.TrackTopologyMode mode) => mode switch
        {
            Setting.TrackTopologyMode.CrossTrunks => "crossTrunks",
            Setting.TrackTopologyMode.SingleLoop => "singleLoop",
            _ => "ringSpokes"
        };

        private void OnSetTrackTopology(string mode)
        {
            var mapped = mode switch
            {
                "crossTrunks" => Setting.TrackTopologyMode.CrossTrunks,
                "singleLoop" => Setting.TrackTopologyMode.SingleLoop,
                _ => Setting.TrackTopologyMode.RingAndSpokes
            };
            if (Mod.setting != null)
            {
                Mod.setting.TrackTopology = mapped;
                Mod.setting.ApplyAndSave();
            }
            m_TrackTopology?.Update(TopologyToWire(mapped));
        }

        private void OnSetColorMode(string mode)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.LineColoring = string.Equals(mode, "random", StringComparison.OrdinalIgnoreCase)
                ? Setting.LineColorMode.RandomRainbow
                : Setting.LineColorMode.PerStation;
            s.Apply();
            m_ColorMode?.Update(s.LineColoring == Setting.LineColorMode.RandomRainbow ? "random" : "perStation");
        }

        private void OnSetMinStationsPerLine(int value)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.MinStationsPerLine = math.clamp(value, 2, 20);
            if (s.MaxStationsPerLine < s.MinStationsPerLine)
                s.MaxStationsPerLine = s.MinStationsPerLine;
            s.Apply();
            m_MinStationsPerLine?.Update(s.MinStationsPerLine);
            m_MaxStationsPerLine?.Update(s.MaxStationsPerLine);
        }

        private void OnSetMaxStationsPerLine(int value)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.MaxStationsPerLine = math.clamp(value, math.max(2, s.MinStationsPerLine), 40);
            s.Apply();
            m_MaxStationsPerLine?.Update(s.MaxStationsPerLine);
        }

        private void OnSetMaxRouteLength(int meters)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.MaxRouteLength = math.clamp(meters, 1000, 60000);
            s.Apply();
            m_MaxRouteLength?.Update(s.MaxRouteLength);
        }

        private void OnSetSelectedSubwayVehicles(string val)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.SelectedSubwayVehicles = string.IsNullOrWhiteSpace(val) ? "Default" : val;
            s.Apply();
            m_SelectedSubwayVehicles?.Update(s.SelectedSubwayVehicles);
        }

        private void OnSetTicketPrice(int price)
        {
            var s = Mod.setting;
            if (s == null) return;
            int maxP = m_TicketPriceMax != null ? m_TicketPriceMax.value : 50;
            s.DefaultTicketPrice = math.clamp(price, 0, math.max(1, maxP));
            s.Apply();
            m_DefaultTicketPrice?.Update(s.DefaultTicketPrice);
        }

        private void OnResetSettings()
        {
            var s = Mod.setting;
            if (s == null) return;
            s.SetDefaults();
            s.Apply();
            SyncAllSettingsToUI();
            m_CustomizationStatus?.Update(ModLocalization.Translate("AutoSubwayLines.Status.SettingsReset", "Settings restored to default values."));
        }

        private void UpdateSettingBool(Action<Setting> setter, ValueBinding<bool> binding, bool val)
        {
            var s = Mod.setting;
            if (s == null) return;
            setter(s);
            s.Apply();
            binding?.Update(val);
        }

        private void SyncAllSettingsToUI()
        {
            var s = Mod.setting;
            if (s == null) return;

            m_ModVersion?.Update(Setting.ModVersionString);
            m_ColorMode?.Update(s.LineColoring == Setting.LineColorMode.RandomRainbow ? "random" : "perStation");
            m_MinStationsPerLine?.Update(s.MinStationsPerLine);
            m_MaxStationsPerLine?.Update(s.MaxStationsPerLine);
            m_MaxRouteLength?.Update(s.MaxRouteLength);
            m_PreferLoopRoutes?.Update(s.PreferLoopRoutes);
            m_AllowTerminusReversals?.Update(s.AllowTerminusReversals);
            m_ConnectInterchangeHubs?.Update(s.ConnectInterchangeHubs);
            m_SkipServedStations?.Update(s.SkipServedStations);
            m_HighlightDiagnostics?.Update(s.HighlightDiagnostics);
            m_AutoGenerateOnLoad?.Update(s.AutoGenerateOnLoad);
            m_CloseTrackLoop?.Update(s.CloseTrackLoop);
            m_TrackTopology?.Update(TopologyToWire(s.TrackTopology));
            m_GroupTracksByDistrict?.Update(s.GroupTracksByDistrict);
            m_PerDistrictLines?.Update(s.PerDistrictLines);
            m_BidirectionalRingLoops?.Update(s.BidirectionalRingLoops);
            m_SelectedSubwayVehicles?.Update(string.IsNullOrWhiteSpace(s.SelectedSubwayVehicles) ? "Default" : s.SelectedSubwayVehicles);
            m_DefaultTicketPrice?.Update(s.DefaultTicketPrice);

            var gen = GetGenerator();
            if (gen != null)
            {
                m_TicketPriceMin?.Update(gen.TicketPriceMin);
                m_TicketPriceMax?.Update(gen.TicketPriceMax);
                m_TicketPriceGameDefault?.Update(gen.TicketPriceGameDefault);
            }

            if (s.DiscoveredSubwayVehicles.Count > 0)
                m_SubwayVehiclesJson?.Update(JsonConvert.SerializeObject(s.DiscoveredSubwayVehicles, Formatting.None));
        }

        protected override void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
            base.OnDestroy();
        }
    }
}
