using System.Collections.Generic;
using Newtonsoft.Json;
using Unity.Mathematics;

namespace AutoSubwayLines
{
    /// <summary>
    /// Serializable representation of an existing subway station platform stop in a planned metro line.
    /// </summary>
    public class PlannedStopData
    {
        public string StopId;
        public string Name;
        [JsonIgnore]
        public float3 Position;
        [JsonIgnore]
        public float3 Forward;
        [JsonProperty("Position")]
        public PlannedPathPoint PositionDto => new PlannedPathPoint { x = Position.x, y = Position.y, z = Position.z };
        public int TrackEdgeEntityIndex;
        public int HubEntityIndex;
        public float AngleFromHub;
        public float DistFromHub;
        public bool IsOutbound;
        public bool Enabled = true;
        public bool IsExisting = true;
        public int ExistingStopEntityIndex;

        /// <summary>
        /// "Station" (station building bay) or "Platform" (standalone trackside subway stop)
        /// </summary>
        public string PlacementKind = "Station";

        [JsonIgnore]
        public bool TargetEdgeForward = true;

        [JsonIgnore]
        public bool HasTargetDirection;
    }

    public class PlannedPathPoint
    {
        public float x;
        public float y;
        public float z;
    }

    public class PlannedRoute
    {
        public int RouteId;
        public string Name;
        public int RouteNumber;
        public string ColorHex;
        public byte ColorR;
        public byte ColorG;
        public byte ColorB;
        public int HubEntityIndex;
        public string HubName;

        /// <summary>
        /// "Loop", "Corridor", or "HubExpress"
        /// </summary>
        public string LineType = "Corridor";

        public float TotalLengthMeters;
        public bool Enabled = true;
        public List<PlannedStopData> Stops = new List<PlannedStopData>();
        [JsonIgnore]
        public List<PlannedPathPoint> PathPoints = new List<PlannedPathPoint>();
    }

    public class NetworkDiagnosticItem
    {
        /// <summary>
        /// "DisconnectedIsland", "UnreachableStation", or "DeadEndStub"
        /// </summary>
        public string Kind;

        public int EdgeEntityIndex;
        public float X;
        public float Y;
        public float Z;
        public string Title;
        public string Detail;
        public float LengthMeters;
    }

    public class NetworkHealthSummary
    {
        public int TrackEdgeCount;
        public int TunnelEdgeCount;
        public int SurfaceElevatedEdgeCount;
        public int IslandCount;
        public int ReachableIslandCount;
        public int DisconnectedIslandCount;
        public int SubwayDepotCount;
        public int SubwayStationCount;
        public int PlatformCount;
        public int UnservedPlatformCount;
        public int UnreachableStationCount;
        public int DeadEndStubCount;
        public int TwowayTerminusCount;
        public int TurningLoopCount;
        public int ExistingLineCount;
        public bool CanPlan;
        public string PrimaryWarning = "";
        public List<NetworkDiagnosticItem> Diagnostics = new List<NetworkDiagnosticItem>();
    }

    public class SubwayVehicleInfo
    {
        public string PrefabName;
        public string Title;
        public string Thumbnail = "";
        public int Capacity;
        public string EnergyType = "Electricity";
        public bool IsMultipleUnit;
    }

    public struct TrackCrossingBump
    {
        public float CenterArcMeters;
        public float HalfWidthLeft;
        public float HalfWidthRight;
        public float DeltaElevation;
    }

    public class ProposedTrackSegment
    {
        public int SegmentId;
        public string FromLabel;
        public string ToLabel;
        public float LengthMeters;
        public float StartElevation;
        public float EndElevation;
        public int SpanCount;
        public int GradeSeparationCount;
        public float MaxSeparationMeters;

        /// <summary>
        /// "Underground", "Elevated", "Ground", or "Ramp"
        /// </summary>
        public string ElevationMode = "Underground";

        public bool IsDepotSpur;
        public bool Enabled = true;
        public PlannedPathPoint FocusPoint;

        [JsonIgnore]
        public Unity.Entities.Entity StartNodeEntity;
        [JsonIgnore]
        public Unity.Entities.Entity EndNodeEntity;
        [JsonIgnore]
        public float3 StartPos;
        [JsonIgnore]
        public float3 EndPos;
        [JsonIgnore]
        public float3 StartOutDir;
        [JsonIgnore]
        public float3 EndOutDir;

        [JsonIgnore]
        public List<TrackCrossingBump> CrossingBumps = new List<TrackCrossingBump>();

        [JsonIgnore]
        public List<(float3 Pos, float3 Fwd, float Elev)> JointNodes = new List<(float3, float3, float)>();

        [JsonIgnore]
        public List<PlannedPathPoint> PreviewPoints = new List<PlannedPathPoint>();
    }

    public class TrackConnectorSummary
    {
        public int OpenPortalCount;
        public int StationPortalCount;
        public int DepotPortalCount;
        public int DisconnectedStationCount;
        public int UndergroundStationCount;
        public int ElevatedStationCount;
        public int GroundStationCount;
        public bool HasMixedElevationWarning;
        public string ElevationTier = "None"; // "Underground", "Skipped", "None"
        public string TopologyUsed = "RingAndSpokes";
        public string TrackPrefabName = "";
        public float TotalPlannedMeters;
        public int EstimatedSpanCount;
        public int GradeSeparatedCrossingCount;
        public string PrimaryWarning = "";
        public List<ProposedTrackSegment> Segments = new List<ProposedTrackSegment>();
    }
}
