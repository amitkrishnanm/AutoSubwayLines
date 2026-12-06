using System;
using System.Collections.Generic;
using Colossal.IO.AssetDatabase;
using Game.Modding;
using Game.Settings;
using Game.UI;
using Newtonsoft.Json;
using Unity.Entities;

namespace AutoSubwayLines
{
    [FileLocation(nameof(AutoSubwayLines))]
    [SettingsUIGroupOrder(kHowToUseGroup, kVersionGroup)]
    [SettingsUIShowGroupName(kHowToUseGroup, kVersionGroup)]
    public class Setting : ModSetting
    {
        public const string kSection = "Main";
        public const string kHowToUseGroup = "HowToUse";
        public const string kVersionGroup = "Version";

        public enum LineColorMode
        {
            PerStation = 0,
            RandomRainbow = 1
        }

        public enum TrackTopologyMode
        {
            RingAndSpokes = 0,
            CrossTrunks = 1,
            SingleLoop = 2
        }

        public static string ModVersionString =>
            typeof(Setting).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

        public Setting(IMod mod) : base(mod)
        {
        }

        [SettingsUISection(kSection, kHowToUseGroup)]
        [SettingsUIMultilineText]
        public string HowToUseInfo => string.Empty;

        [SettingsUISection(kSection, kVersionGroup)]
        public string ModVersionDisplay => ModVersionString;

        [SettingsUIHidden]
        public bool AutoGenerateOnLoad { get; set; } = false;

        /// <summary>
        /// "Default" lets subway yards auto-select trains; otherwise comma-separated vehicle prefab names.
        /// </summary>
        [SettingsUIHidden]
        public string SelectedSubwayVehicles { get; set; } = "Default";

        private int _defaultTicketPrice = 10;

        /// <summary>
        /// Default ticket price applied to subway lines (0 = Free, default 10).
        /// </summary>
        [SettingsUIHidden]
        public int DefaultTicketPrice
        {
            get => _defaultTicketPrice;
            set => _defaultTicketPrice = value < 0 ? 10 : Math.Max(0, value);
        }

        private int _minStationsPerLine = 2;

        [SettingsUIHidden]
        public int MinStationsPerLine
        {
            get => _minStationsPerLine;
            set => _minStationsPerLine = Math.Max(2, Math.Min(20, value));
        }

        private int _maxStationsPerLine = 14;

        [SettingsUIHidden]
        public int MaxStationsPerLine
        {
            get => _maxStationsPerLine;
            set => _maxStationsPerLine = Math.Max(Math.Max(2, _minStationsPerLine), Math.Min(40, value));
        }

        [SettingsUIHidden]
        public int MaxRouteLength { get; set; } = 25000;

        private LineColorMode _lineColoring = LineColorMode.PerStation;

        [SettingsUIHidden]
        public LineColorMode LineColoring
        {
            get => _lineColoring;
            set
            {
                _lineColoring = value;
                var world = World.DefaultGameObjectInjectionWorld;
                if (world != null)
                {
                    var generator = world.GetExistingSystemManaged<SubwayLineGenerator>();
                    generator?.UpdatePlanColors(value);
                    AutoSubwayLinesUISystem.Instance?.SetColorMode(value == LineColorMode.PerStation ? "perStation" : "random");
                }
            }
        }

        [SettingsUIHidden]
        public bool PreferLoopRoutes { get; set; } = true;

        [SettingsUIHidden]
        public bool AllowTerminusReversals { get; set; } = true;

        [SettingsUIHidden]
        public bool ConnectInterchangeHubs { get; set; } = false;

        [SettingsUIHidden]
        public bool SkipServedStations { get; set; } = true;

        [SettingsUIHidden]
        public bool HighlightDiagnostics { get; set; } = true;

        [SettingsUIHidden]
        public bool CloseTrackLoop { get; set; } = true;

        [SettingsUIHidden]
        public TrackTopologyMode TrackTopology { get; set; } = TrackTopologyMode.RingAndSpokes;

        [SettingsUIHidden]
        public bool GroupTracksByDistrict { get; set; } = true;

        [SettingsUIHidden]
        public bool PerDistrictLines { get; set; } = true;

        [SettingsUIHidden]
        public bool BidirectionalRingLoops { get; set; } = false;

        [JsonIgnore]
        public List<SubwayVehicleInfo> DiscoveredSubwayVehicles { get; set; } = new List<SubwayVehicleInfo>();

        [JsonIgnore]
        public int DiscoveredVehiclesVersion { get; set; } = 0;

        public override void SetDefaults()
        {
            AutoGenerateOnLoad = false;
            SelectedSubwayVehicles = "Default";
            _defaultTicketPrice = 10;
            _minStationsPerLine = 2;
            _maxStationsPerLine = 14;
            MaxRouteLength = 25000;
            _lineColoring = LineColorMode.PerStation;
            PreferLoopRoutes = true;
            AllowTerminusReversals = true;
            ConnectInterchangeHubs = false;
            SkipServedStations = true;
            HighlightDiagnostics = true;
            CloseTrackLoop = true;
            TrackTopology = TrackTopologyMode.RingAndSpokes;
            GroupTracksByDistrict = true;
            PerDistrictLines = true;
            BidirectionalRingLoops = false;
        }
    }
}
