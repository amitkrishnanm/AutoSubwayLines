using Colossal.Mathematics;
using Game;
using Game.Net;
using Game.Rendering;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Color = UnityEngine.Color;

namespace AutoSubwayLines
{
    public partial class PlanSubwayOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem _overlayRenderSystem;
        private SubwayLineGenerator _generator;
        private SubwayTrackConnectorSystem _trackConnector;

        protected override void OnUpdate()
        {
            bool panelOpen = AutoSubwayLinesUISystem.Instance != null && AutoSubwayLinesUISystem.Instance.IsPanelVisible;
            int hoveredRouteId = AutoSubwayLinesUISystem.HoveredRouteId;
            int hoveredDiagIdx = AutoSubwayLinesUISystem.HoveredDiagnosticIndex;
            int hoveredTrackSegId = AutoSubwayLinesUISystem.HoveredTrackSegmentId;
            bool showDiags = panelOpen && (Mod.setting == null || Mod.setting.HighlightDiagnostics);

            _trackConnector ??= World.GetExistingSystemManaged<SubwayTrackConnectorSystem>();
            var proposedTracks = panelOpen ? _trackConnector?.LatestSummary?.Segments : null;
            bool hasTracksToDraw = proposedTracks != null && proposedTracks.Count > 0;

            if (hoveredRouteId <= 0 && !showDiags && !hasTracksToDraw)
                return;

            _overlayRenderSystem ??= World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            _generator ??= World.GetOrCreateSystemManaged<SubwayLineGenerator>();
            if (_overlayRenderSystem == null || _generator == null)
                return;

            PlannedRoute hoveredRoute = null;
            if (hoveredRouteId > 0)
            {
                for (int r = 0; r < _generator.PlannedRoutes.Count; r++)
                {
                    if (_generator.PlannedRoutes[r].RouteId == hoveredRouteId)
                    {
                        hoveredRoute = _generator.PlannedRoutes[r];
                        break;
                    }
                }
            }

            var diagnostics = showDiags ? _generator.LatestDiagnostics?.Diagnostics : null;
            bool hasRouteToDraw = hoveredRoute != null && hoveredRoute.PathPoints != null && hoveredRoute.PathPoints.Count >= 2;
            bool hasDiagToDraw = diagnostics != null && diagnostics.Count > 0;

            if (!hasRouteToDraw && !hasDiagToDraw && !hasTracksToDraw)
                return;

            var overlayBuffer = _overlayRenderSystem.GetBuffer(out JobHandle deps);
            deps.Complete();

            // 1. Surface-projected diagnostic rings for disconnected tracks, unreachable stations, and dead-end stubs
            if (hasDiagToDraw)
            {
                for (int d = 0; d < diagnostics.Count; d++)
                {
                    var item = diagnostics[d];
                    bool isHoveredDiag = (d == hoveredDiagIdx);
                    bool isIsland = item.Kind == "DisconnectedIsland";
                    bool isStation = item.Kind == "UnreachableStation";

                    Color outlineCol = isHoveredDiag
                        ? new Color(1f, 0.94f, 0.25f, 1f)
                        : (isIsland
                            ? new Color(0.92f, 0.22f, 0.22f, 0.95f)
                            : (isStation ? new Color(0.96f, 0.35f, 0.65f, 0.95f) : new Color(0.96f, 0.62f, 0.12f, 0.95f)));
                    Color fillCol = new Color(outlineCol.r, outlineCol.g, outlineCol.b, isHoveredDiag ? 0.34f : 0.20f);

                    float radius = isIsland ? (isHoveredDiag ? 32f : 25f) : (isHoveredDiag ? 24f : 18f);
                    overlayBuffer.DrawCircle(
                        outlineCol,
                        fillCol,
                        isHoveredDiag ? 2.6f : 1.6f,
                        OverlayRenderSystem.StyleFlags.Projected,
                        default,
                        new float3(item.X, item.Y, item.Z),
                        radius);
                }
            }

            // 1.5 Draw Proposed Track Connections (Surface-Projected Preview)
            if (hasTracksToDraw)
            {
                for (int t = 0; t < proposedTracks.Count; t++)
                {
                    var seg = proposedTracks[t];
                    if (!seg.Enabled || seg.PreviewPoints == null || seg.PreviewPoints.Count < 2)
                        continue;

                    bool isHoveredTrack = seg.SegmentId == hoveredTrackSegId;
                    Color segColor = isHoveredTrack
                        ? new Color(1f, 0.92f, 0.25f, 1f)
                        : (seg.IsDepotSpur || seg.ElevationMode == "Ramp"
                            ? new Color(0.98f, 0.65f, 0.16f, 0.95f)
                            : (seg.ElevationMode == "Elevated"
                                ? new Color(0.18f, 0.85f, 0.56f, 0.95f)
                                : new Color(0.16f, 0.78f, 0.98f, 0.95f)));
                    Color outlineCol = new Color(0.04f, 0.08f, 0.14f, 0.92f);
                    float width = isHoveredTrack ? 6.5f : 4.6f;

                    var pts = seg.PreviewPoints;
                    for (int p = 0; p + 1 < pts.Count; p++)
                    {
                        float3 p0 = new float3(pts[p].x, pts[p].y, pts[p].z);
                        float3 p1 = new float3(pts[p + 1].x, pts[p + 1].y, pts[p + 1].z);
                        if (math.distancesq(p0, p1) < 0.04f)
                            continue;

                        Bezier4x3 c = NetUtils.StraightCurve(p0, p1);
                        overlayBuffer.DrawCurve(outlineCol, segColor, 0.85f, OverlayRenderSystem.StyleFlags.Projected, c, width);
                    }

                    overlayBuffer.DrawCircle(Color.white, segColor, 1.4f, OverlayRenderSystem.StyleFlags.Projected, default, seg.StartPos, isHoveredTrack ? 14f : 10f);
                    overlayBuffer.DrawCircle(Color.white, segColor, 1.4f, OverlayRenderSystem.StyleFlags.Projected, default, seg.EndPos, isHoveredTrack ? 14f : 10f);
                }
            }

            // 2. Surface-projected Metro Route Path & Station Platform Markers (clearly visible above ground!)
            if (hasRouteToDraw)
            {
                Color routeColor = new Color(
                    hoveredRoute.ColorR / 255f,
                    hoveredRoute.ColorG / 255f,
                    hoveredRoute.ColorB / 255f,
                    1f);
                Color outlineColor = new Color(0.05f, 0.08f, 0.14f, 0.92f);

                var pts = hoveredRoute.PathPoints;
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    float3 p0 = new float3(pts[i].x, pts[i].y, pts[i].z);
                    float3 p1 = new float3(pts[i + 1].x, pts[i + 1].y, pts[i + 1].z);
                    if (math.distancesq(p0, p1) < 0.04f)
                        continue;

                    Bezier4x3 segCurve = NetUtils.StraightCurve(p0, p1);
                    overlayBuffer.DrawCurve(
                        outlineColor,
                        routeColor,
                        0.95f,
                        OverlayRenderSystem.StyleFlags.Projected,
                        segCurve,
                        5.2f);
                }

                int hoveredStopIdx = AutoSubwayLinesUISystem.HoveredStopIndex;
                var stops = hoveredRoute.Stops;
                for (int s = 0; s < stops.Count; s++)
                {
                    var st = stops[s];
                    if (!st.Enabled)
                        continue;

                    bool isHighlighted = (hoveredStopIdx >= 0 && s == hoveredStopIdx);
                    float diameter = isHighlighted ? 18.0f : (s == 0 ? 14.0f : 11.5f);
                    Color fill = isHighlighted ? new Color(1f, 0.92f, 0.23f, 1f) : routeColor;
                    Color ring = Color.white;

                    overlayBuffer.DrawCircle(
                        ring,
                        fill,
                        isHighlighted ? 2.4f : 1.6f,
                        OverlayRenderSystem.StyleFlags.Projected,
                        default,
                        st.Position,
                        diameter);
                }
            }

            _overlayRenderSystem.AddBufferWriter(default);
        }
    }
}
