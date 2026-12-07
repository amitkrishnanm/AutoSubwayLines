import React, { useState, useMemo, useRef, useEffect } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { Icon, Scrollable, Tooltip, ConfirmationDialog, Portal } from "cs2/ui";
import { Checkbox } from "./components/Checkbox";
import { useTranslation } from "./useTranslation";
import styles from "./PlanPanel.module.scss";

interface PlannedStopData {
    StopId: string;
    Name: string;
    Position: { x: number; y: number; z: number };
    TrackEdgeEntityIndex: number;
    HubEntityIndex: number;
    Enabled: boolean;
    IsExisting: boolean;
    PlacementKind: string;
}

interface PlannedRoute {
    RouteId: number;
    Name: string;
    RouteNumber: number;
    ColorHex: string;
    HubName: string;
    LineType: string;
    TotalLengthMeters: number;
    Enabled: boolean;
    Stops: PlannedStopData[];
}

interface DiagnosticItem {
    Kind: string;
    EdgeEntityIndex: number;
    X: number;
    Y: number;
    Z: number;
    Title: string;
    Detail: string;
    LengthMeters: number;
}

interface NetworkHealthSummary {
    TrackEdgeCount: number;
    TunnelEdgeCount: number;
    SurfaceElevatedEdgeCount: number;
    IslandCount: number;
    ReachableIslandCount: number;
    DisconnectedIslandCount: number;
    SubwayDepotCount: number;
    SubwayStationCount: number;
    PlatformCount: number;
    UnservedPlatformCount: number;
    UnreachableStationCount: number;
    DeadEndStubCount: number;
    TwowayTerminusCount: number;
    TurningLoopCount: number;
    ExistingLineCount: number;
    CanPlan: boolean;
    PrimaryWarning: string;
    Diagnostics: DiagnosticItem[];
}

interface DistrictItem {
    id: number;
    name: string;
}

interface SubwayVehicleInfo {
    PrefabName: string;
    Title: string;
    Thumbnail: string;
    Capacity: number;
    EnergyType: string;
    IsMultipleUnit: boolean;
}

interface ProposedTrackSegment {
    SegmentId: number;
    FromLabel: string;
    ToLabel: string;
    LengthMeters: number;
    StartElevation: number;
    EndElevation: number;
    SpanCount: number;
    ElevationMode: string;
    GradeSeparationCount?: number;
    MaxSeparationMeters?: number;
    IsDepotSpur: boolean;
    Enabled: boolean;
    FocusPoint?: { x: number; y: number; z: number };
}

interface TrackConnectorSummary {
    OpenPortalCount: number;
    StationPortalCount: number;
    DepotPortalCount: number;
    DisconnectedStationCount: number;
    UndergroundStationCount: number;
    ElevatedStationCount: number;
    GroundStationCount: number;
    HasMixedElevationWarning: boolean;
    ElevationTier: string;
    TopologyUsed?: string;
    TrackPrefabName: string;
    TotalPlannedMeters: number;
    EstimatedSpanCount: number;
    GradeSeparatedCrossingCount?: number;
    PrimaryWarning: string;
    Segments: ProposedTrackSegment[];
}

const planStatusBinding = bindValue<string>("autoSubwayLines", "planStatus", "idle");
const planJsonBinding = bindValue<string>("autoSubwayLines", "planJson", "[]");
const diagnosticsJsonBinding = bindValue<string>("autoSubwayLines", "diagnosticsJson", "{}");
const statusMessageBinding = bindValue<string>("autoSubwayLines", "statusMessage", "");
const customizationStatusBinding = bindValue<string>("autoSubwayLines", "customizationStatus", "");
const buildProgressBinding = bindValue<number>("autoSubwayLines", "buildProgress", 0);
const planSeedBinding = bindValue<number>("autoSubwayLines", "planSeed", 1);
const districtsListBinding = bindValue<string>("autoSubwayLines", "districtsList", "[]");
const selectedDistrictBinding = bindValue<number>("autoSubwayLines", "selectedDistrict", 0);
const subwayVehiclesJsonBinding = bindValue<string>("autoSubwayLines", "subwayVehiclesJson", "[]");
const selectedSubwayVehiclesBinding = bindValue<string>("autoSubwayLines", "selectedSubwayVehicles", "Default");
const ticketPriceBinding = bindValue<number>("autoSubwayLines", "defaultTicketPrice", 10);
const ticketPriceMaxBinding = bindValue<number>("autoSubwayLines", "ticketPriceMax", 50);
const colorModeBinding = bindValue<string>("autoSubwayLines", "colorMode", "perStation");
const minStationsBinding = bindValue<number>("autoSubwayLines", "minStationsPerLine", 2);
const maxStationsBinding = bindValue<number>("autoSubwayLines", "maxStationsPerLine", 14);
const maxLengthBinding = bindValue<number>("autoSubwayLines", "maxRouteLength", 25000);
const preferLoopsBinding = bindValue<boolean>("autoSubwayLines", "preferLoopRoutes", true);
const allowReversalsBinding = bindValue<boolean>("autoSubwayLines", "allowTerminusReversals", true);
const connectHubsBinding = bindValue<boolean>("autoSubwayLines", "connectInterchangeHubs", false);
const skipServedBinding = bindValue<boolean>("autoSubwayLines", "skipServedStations", true);
const highlightDiagBinding = bindValue<boolean>("autoSubwayLines", "highlightDiagnostics", true);
const autoGenLoadBinding = bindValue<boolean>("autoSubwayLines", "autoGenerateOnLoad", false);
const modVersionBinding = bindValue<string>("autoSubwayLines", "modVersion", "1.0.1");
const trackStatusBinding = bindValue<string>("autoSubwayLines", "trackStatus", "idle");
const trackPlanJsonBinding = bindValue<string>("autoSubwayLines", "trackPlanJson", "{}");
const trackStatusMessageBinding = bindValue<string>("autoSubwayLines", "trackStatusMessage", "");
const closeTrackLoopBinding = bindValue<boolean>("autoSubwayLines", "closeTrackLoop", true);
const trackTopologyBinding = bindValue<string>("autoSubwayLines", "trackTopology", "ringSpokes");
const groupTracksByDistrictBinding = bindValue<boolean>("autoSubwayLines", "groupTracksByDistrict", true);
const perDistrictLinesBinding = bindValue<boolean>("autoSubwayLines", "perDistrictLines", true);
const bidirectionalRingLoopsBinding = bindValue<boolean>("autoSubwayLines", "bidirectionalRingLoops", false);

const ToggleSwitch: React.FC<{ checked: boolean; onChange: (val: boolean) => void }> = ({ checked, onChange }) => (
    <button
        type="button"
        className={`${styles.toggleBtn} ${checked ? styles.toggleBtnOn : ""}`}
        onClick={() => onChange(!checked)}
    >
        {checked ? "ON" : "OFF"}
    </button>
);

const SliderInput: React.FC<{
    value: number;
    min: number;
    max: number;
    step: number;
    unit: string;
    multiplier?: number;
    onChange: (val: number) => void;
}> = ({ value, min, max, step, unit, multiplier = 1, onChange }) => {
    const displayValue = multiplier !== 1 ? (value * multiplier).toFixed(1) : String(value);
    const [textValue, setTextValue] = useState<string>(displayValue);
    const [isFocused, setIsFocused] = useState(false);

    useEffect(() => {
        if (!isFocused) {
            setTextValue(multiplier !== 1 ? (value * multiplier).toFixed(1) : String(value));
        }
    }, [value, isFocused, multiplier]);

    const span = Math.max(1, max - min);
    const percentage = Math.max(0, Math.min(100, ((value - min) / span) * 100));

    const handleTrackMouseDown = (e: React.MouseEvent<HTMLDivElement>) => {
        const track = e.currentTarget.getBoundingClientRect();
        const updateFromPos = (clientX: number) => {
            const ratio = Math.max(0, Math.min(1, (clientX - track.left) / Math.max(1, track.width)));
            const raw = min + ratio * (max - min);
            const stepped = Math.round(raw / step) * step;
            onChange(Math.max(min, Math.min(max, stepped)));
        };

        updateFromPos(e.clientX);
        const onMouseMove = (ev: MouseEvent) => updateFromPos(ev.clientX);
        const onMouseUp = () => {
            window.removeEventListener("mousemove", onMouseMove);
            window.removeEventListener("mouseup", onMouseUp);
        };
        window.addEventListener("mousemove", onMouseMove);
        window.addEventListener("mouseup", onMouseUp);
    };

    const handleInputCommit = () => {
        setIsFocused(false);
        const num = parseFloat(textValue);
        if (!isNaN(num)) {
            const actualVal = multiplier !== 1 ? num / multiplier : num;
            const stepped = Math.round(actualVal / step) * step;
            const clamped = Math.max(min, Math.min(max, stepped));
            onChange(clamped);
            setTextValue(multiplier !== 1 ? (clamped * multiplier).toFixed(1) : String(clamped));
        } else {
            setTextValue(displayValue);
        }
    };

    return (
        <div className={styles.sliderControlContainer}>
            <button type="button" className={styles.stepBtn} onClick={() => onChange(Math.max(min, value - step))}>-</button>
            <div className={styles.sliderTrack} onMouseDown={handleTrackMouseDown}>
                <div className={styles.sliderFill} style={{ width: `${percentage}%` }} />
                <div className={styles.sliderThumb} style={{ left: `${percentage}%` }} />
            </div>
            <button type="button" className={styles.stepBtn} onClick={() => onChange(Math.min(max, value + step))}>+</button>
            <div className={styles.sliderInputBox}>
                <input
                    type="text"
                    className={styles.numericTextInput}
                    value={textValue}
                    onFocus={() => setIsFocused(true)}
                    onChange={(e) => setTextValue(e.target.value)}
                    onBlur={handleInputCommit}
                    onKeyDown={(e) => {
                        if (e.key === "Enter") handleInputCommit();
                    }}
                />
                <span className={styles.unitLabel}>{unit}</span>
            </div>
        </div>
    );
};

const DistrictDropdown: React.FC<{
    districts: DistrictItem[];
    selectedId: number;
    onSelect: (id: number) => void;
    t: (key: string, fallback: string, ...args: Array<string | number>) => string;
}> = ({ districts, selectedId, onSelect, t }) => {
    const [isOpen, setIsOpen] = useState(false);
    const toggleRef = useRef<HTMLButtonElement | null>(null);
    const [menuPos, setMenuPos] = useState<{
        top?: number;
        bottom?: number;
        left: number;
        width: number;
        maxHeight: number;
    } | null>(null);

    const validList = Array.isArray(districts) && districts.length > 0
        ? districts
        : [{ id: 0, name: t("District.AllCity", "All City") }];
    const current = validList.find(d => d && d.id === selectedId) || validList[0];

    const handleToggle = (e: React.MouseEvent) => {
        e.stopPropagation();
        if (isOpen) {
            setIsOpen(false);
            return;
        }
        trigger("autoSubwayLines", "refreshDistricts");

        const rect = toggleRef.current?.getBoundingClientRect();
        if (rect) {
            const spaceBelow = window.innerHeight - rect.bottom - 12;
            const spaceAbove = rect.top - 12;
            const openDown = spaceBelow >= 160 || spaceBelow >= spaceAbove;
            const maxHeight = Math.min(260, Math.max(100, openDown ? spaceBelow : spaceAbove));

            setMenuPos({
                left: rect.left,
                width: Math.max(rect.width, 190),
                maxHeight,
                ...(openDown
                    ? { top: rect.bottom + 4 }
                    : { bottom: window.innerHeight - rect.top + 4 })
            });
        }
        setIsOpen(true);
    };

    return (
        <div className={styles.dropdownContainer}>
            <button ref={toggleRef} type="button" className={styles.dropdownToggle} onClick={handleToggle}>
                <span className={styles.dropdownValue}>{current ? current.name : t("District.AllCity", "All City")}</span>
                <Icon
                    src="Media/Glyphs/FilledArrowRight.svg"
                    className={`${styles.dropdownArrow} ${isOpen ? styles.dropdownArrowOpen : ""}`}
                    tinted={true}
                />
            </button>
            {isOpen && (
                <Portal>
                    <div
                        className={styles.dropdownBackdrop}
                        onClick={(e) => {
                            e.stopPropagation();
                            setIsOpen(false);
                        }}
                    />
                    <div
                        className={styles.dropdownMenu}
                        style={menuPos ? {
                            left: `${menuPos.left}px`,
                            width: `${menuPos.width}px`,
                            maxHeight: `${menuPos.maxHeight}px`,
                            ...(menuPos.top !== undefined ? { top: `${menuPos.top}px` } : { bottom: `${menuPos.bottom}px` })
                        } : undefined}
                        onClick={(e) => e.stopPropagation()}
                    >
                        <Scrollable
                            vertical
                            trackVisibility="scrollable"
                            className={styles.dropdownScrollable}
                            style={menuPos ? { maxHeight: `${Math.max(80, menuPos.maxHeight - 8)}px` } : undefined}
                        >
                            <div className={styles.dropdownList}>
                                {validList.map(d => (
                                    <button
                                        key={d.id}
                                        type="button"
                                        className={`${styles.dropdownItem} ${d.id === selectedId ? styles.dropdownItemActive : ""}`}
                                        onClick={(e) => {
                                            e.stopPropagation();
                                            onSelect(d.id);
                                            setIsOpen(false);
                                        }}
                                    >
                                        <span className={styles.dropdownItemLabel}>{d.name}</span>
                                        {d.id === selectedId && (
                                            <Icon src="Media/Glyphs/Checkmark.svg" className={styles.dropdownCheckIcon} tinted={true} />
                                        )}
                                    </button>
                                ))}
                            </div>
                        </Scrollable>
                    </div>
                </Portal>
            )}
        </div>
    );
};

class ErrorBoundary extends React.Component<{ children: React.ReactNode; t: any }, { hasError: boolean; errorMsg: string }> {
    constructor(props: any) {
        super(props);
        this.state = { hasError: false, errorMsg: "" };
    }
    static getDerivedStateFromError(error: any) {
        return { hasError: true, errorMsg: error?.message || "Unexpected UI error" };
    }
    render() {
        if (this.state.hasError) {
            return (
                <div style={{ padding: "16rem", color: "#fecaca" }}>
                    <div style={{ fontWeight: 700, marginBottom: "8rem" }}>{this.props.t("Error.Title", "UI Render Error")}</div>
                    <div style={{ fontSize: "12rem", marginBottom: "10rem" }}>{this.state.errorMsg}</div>
                    <button
                        type="button"
                        className={styles.secondaryBtn}
                        onClick={() => this.setState({ hasError: false, errorMsg: "" })}
                    >
                        {this.props.t("Error.Retry", "Retry")}
                    </button>
                </div>
            );
        }
        return this.props.children;
    }
}

export const PlanPanel: React.FC<{ onClose: () => void }> = ({ onClose }) => {
    const t = useTranslation();

    const planStatus = useValue(planStatusBinding);
    const planJson = useValue(planJsonBinding);
    const diagnosticsJson = useValue(diagnosticsJsonBinding);
    const statusMessage = useValue(statusMessageBinding);
    const customizationStatus = useValue(customizationStatusBinding);
    const buildProgress = useValue(buildProgressBinding);
    const planSeed = useValue(planSeedBinding);
    const districtsJson = useValue(districtsListBinding);
    const selectedDistrict = useValue(selectedDistrictBinding);
    const subwayVehiclesJson = useValue(subwayVehiclesJsonBinding);
    const selectedSubwayVehicles = useValue(selectedSubwayVehiclesBinding);
    const ticketPrice = useValue(ticketPriceBinding);
    const ticketPriceMax = useValue(ticketPriceMaxBinding);
    const colorMode = useValue(colorModeBinding);
    const minStations = useValue(minStationsBinding);
    const maxStations = useValue(maxStationsBinding);
    const maxLength = useValue(maxLengthBinding);
    const preferLoops = useValue(preferLoopsBinding);
    const allowReversals = useValue(allowReversalsBinding);
    const connectHubs = useValue(connectHubsBinding);
    const skipServed = useValue(skipServedBinding);
    const highlightDiag = useValue(highlightDiagBinding);
    const autoGenLoad = useValue(autoGenLoadBinding);
    const modVersion = useValue(modVersionBinding);
    const trackStatus = useValue(trackStatusBinding);
    const trackPlanJson = useValue(trackPlanJsonBinding);
    const trackStatusMessage = useValue(trackStatusMessageBinding);
    const closeTrackLoop = useValue(closeTrackLoopBinding);
    const trackTopology = useValue(trackTopologyBinding);
    const groupTracksByDistrict = useValue(groupTracksByDistrictBinding);
    const perDistrictLines = useValue(perDistrictLinesBinding);
    const bidirectionalRingLoops = useValue(bidirectionalRingLoopsBinding);

    const [activeTab, setActiveTab] = useState<"tracks" | "lines" | "settings">("lines");
    const [expandedRoutes, setExpandedRoutes] = useState<Record<number, boolean>>({});
    const [diagExpanded, setDiagExpanded] = useState(true);
    const [confirmModal, setConfirmModal] = useState<{ title: string; msg: string; action: () => void } | null>(null);

    const [pos, setPos] = useState<{ x: number; y: number }>(() => ({
        x: Math.max(40, window.innerWidth - 600),
        y: 88
    }));
    const draggingRef = useRef<{ startX: number; startY: number; origX: number; origY: number } | null>(null);

    useEffect(() => {
        const onMouseMove = (e: MouseEvent) => {
            if (!draggingRef.current) return;
            const dx = e.clientX - draggingRef.current.startX;
            const dy = e.clientY - draggingRef.current.startY;
            setPos({
                x: Math.max(10, Math.min(window.innerWidth - 220, draggingRef.current.origX + dx)),
                y: Math.max(10, Math.min(window.innerHeight - 100, draggingRef.current.origY + dy))
            });
        };
        const onMouseUp = () => { draggingRef.current = null; };
        window.addEventListener("mousemove", onMouseMove);
        window.addEventListener("mouseup", onMouseUp);
        return () => {
            window.removeEventListener("mousemove", onMouseMove);
            window.removeEventListener("mouseup", onMouseUp);
        };
    }, []);

    useEffect(() => {
        const kick = () => window.dispatchEvent(new Event("resize"));
        const raf = requestAnimationFrame(kick);
        const timer = setTimeout(kick, 60);
        return () => {
            cancelAnimationFrame(raf);
            clearTimeout(timer);
        };
    }, [activeTab, planJson, trackPlanJson, subwayVehiclesJson, diagExpanded]);

    const trackSummary = useMemo<TrackConnectorSummary | null>(() => {
        try {
            const parsed = JSON.parse(trackPlanJson || "{}");
            return parsed && typeof parsed.OpenPortalCount === "number" ? parsed : null;
        } catch {
            return null;
        }
    }, [trackPlanJson]);

    const trackSegments = trackSummary?.Segments || [];
    const enabledTrackCount = trackSegments.filter(s => s.Enabled).length;

    const routes = useMemo<PlannedRoute[]>(() => {
        try {
            const parsed = JSON.parse(planJson || "[]");
            return Array.isArray(parsed) ? parsed : [];
        } catch {
            return [];
        }
    }, [planJson]);

    const diagnostics = useMemo<NetworkHealthSummary | null>(() => {
        try {
            const parsed = JSON.parse(diagnosticsJson || "{}");
            return parsed && typeof parsed.TrackEdgeCount === "number" ? parsed : null;
        } catch {
            return null;
        }
    }, [diagnosticsJson]);

    const districts = useMemo<DistrictItem[]>(() => {
        try {
            const parsed = JSON.parse(districtsJson || "[]");
            return Array.isArray(parsed) ? parsed : [];
        } catch {
            return [];
        }
    }, [districtsJson]);

    const subwayVehicles = useMemo<SubwayVehicleInfo[]>(() => {
        try {
            const parsed = JSON.parse(subwayVehiclesJson || "[]");
            return Array.isArray(parsed) ? parsed : [];
        } catch {
            return [];
        }
    }, [subwayVehiclesJson]);

    const selectedDistrictName = useMemo(() => {
        const match = districts.find(d => d.id === selectedDistrict);
        return match ? match.name : t("District.AllCity", "All City");
    }, [districts, selectedDistrict, t]);

    const stats = useMemo(() => {
        let enabledRoutes = 0;
        let enabledStops = 0;
        let totalMeters = 0;
        for (const r of routes) {
            if (r.Enabled) {
                enabledRoutes++;
                totalMeters += r.TotalLengthMeters || 0;
                for (const s of r.Stops || []) {
                    if (s.Enabled) enabledStops++;
                }
            }
        }
        return {
            lines: enabledRoutes,
            stops: enabledStops,
            km: (totalMeters / 1000).toFixed(1)
        };
    }, [routes]);

    const totalIssues = diagnostics
        ? (diagnostics.DisconnectedIslandCount || 0) + (diagnostics.UnreachableStationCount || 0) + (diagnostics.DeadEndStubCount || 0)
        : 0;

    const isBusy = planStatus === "planning" || planStatus === "building";

    const selectedVehicleNames = useMemo(() => {
        if (!selectedSubwayVehicles || selectedSubwayVehicles === "Default") return [] as string[];
        return selectedSubwayVehicles.split(",").map(s => s.trim()).filter(Boolean);
    }, [selectedSubwayVehicles]);

    const fleetSummaryLabel = useMemo(() => {
        if (selectedVehicleNames.length === 0) return t("Fleet.SubwayType.Auto", "Auto (Yard Default)");
        if (selectedVehicleNames.length === 1) {
            const v = subwayVehicles.find(x => x.PrefabName === selectedVehicleNames[0]);
            return v ? v.Title : selectedVehicleNames[0];
        }
        return t("Fleet.SubwayType.CountSelected", "{0} Models Selected", selectedVehicleNames.length);
    }, [selectedVehicleNames, subwayVehicles, t]);

    const toggleSubwayVehicleOption = (prefabName: string) => {
        const next = new Set(selectedVehicleNames);
        if (next.has(prefabName)) next.delete(prefabName);
        else next.add(prefabName);

        if (next.size === 0) trigger("autoSubwayLines", "setSelectedSubwayVehicles", "Default");
        else trigger("autoSubwayLines", "setSelectedSubwayVehicles", Array.from(next).join(","));
    };

    const ticketPriceSummary = ticketPrice === 0 ? t("Fleet.Price.Free", "Free ($0)") : `$${ticketPrice}`;
    const routeLengthPresets = [10000, 18000, 25000, 40000, 60000];
    const ticketPricePresets = useMemo(() => {
        const maxP = Math.max(1, ticketPriceMax);
        return [0, 5, 8, 10, 15, 20].filter(p => p <= maxP);
    }, [ticketPriceMax]);

    const lineTypeLabel = (lineType: string) => {
        if (lineType === "Corridor") return t("Route.Type.Corridor", "Corridor");
        if (lineType === "HubExpress") return t("Route.Type.HubExpress", "Hub Express");
        return t("Route.Type.Loop", "Loop");
    };

    const diagBadgeText = (kind: string) => {
        if (kind === "DisconnectedIsland") return t("Diagnostics.IslandBadge", "Disconnected Network");
        if (kind === "UnreachableStation") return t("Diagnostics.StationBadge", "Unreachable Station");
        return t("Diagnostics.DeadEndBadge", "Dead-End Stub");
    };

    return (
        <>
        <div className={styles.panel} style={{ left: `${pos.x}px`, top: `${pos.y}px` }}>
            <div
                className={styles.header}
                onMouseDown={(e) => {
                    if (e.button !== 0 || (e.target as HTMLElement).closest("button")) return;
                    draggingRef.current = { startX: e.clientX, startY: e.clientY, origX: pos.x, origY: pos.y };
                }}
            >
                <div className={styles.headerTitleGroup}>
                    <Icon src="Media/Game/Icons/Subway.svg" className={styles.headerIcon} />
                    <span className={styles.headerText}>{t("Header.Title", "Auto Subway Lines")}</span>
                    <span className={styles.versionTag}>v{modVersion}</span>
                    {planStatus === "ready" && (
                        <span className={styles.badge}>{t("Header.Variant", "Variant #{0}", planSeed)}</span>
                    )}
                </div>
                <button type="button" className={styles.closeBtn} onClick={onClose}>×</button>
            </div>

            <ErrorBoundary t={t}>
            <div className={styles.tabBar}>
                <button
                    type="button"
                    className={`${styles.tabBtn} ${activeTab === "tracks" ? styles.tabBtnActive : ""}`}
                    onClick={() => setActiveTab("tracks")}
                >
                    {t("Tab.Tracks", "Tracks")}
                </button>
                <button
                    type="button"
                    className={`${styles.tabBtn} ${activeTab === "lines" ? styles.tabBtnActive : ""}`}
                    onClick={() => setActiveTab("lines")}
                >
                    {t("Tab.Lines", "Lines")}
                </button>
                <button
                    type="button"
                    className={`${styles.tabBtn} ${activeTab === "settings" ? styles.tabBtnActive : ""}`}
                    onClick={() => setActiveTab("settings")}
                >
                    {t("Tab.Settings", "Settings")}
                </button>
            </div>

            <div className={styles.content}>
                {activeTab === "tracks" && (
                    <Scrollable vertical trackVisibility="always" key="tracks-scroll" className={styles.scrollArea}>
                        <div className={styles.scrollInner}>
                            <div className={styles.infoBanner}>
                                <Icon src="Media/Game/Icons/Subway.svg" className={styles.headerIcon} />
                                <span>
                                    {t("Tracks.Banner", "Underground tracks only: place Underground Subway Stations and preview/build tunnels automatically. Connect your Subway Yard manually into the underground network.")}
                                </span>
                            </div>

                            <div className={styles.statsRow}>
                                <div className={styles.statCard}>
                                    <span className={`${styles.statValue} ${styles.statInfo}`}>
                                        {diagnostics?.SubwayStationCount ?? 0}
                                    </span>
                                    <span className={styles.statLabel}>{t("Stats.Stations", "Stations")}</span>
                                </div>
                                <div className={styles.statCard}>
                                    <span className={styles.statValue}>
                                        {trackSummary ? trackSummary.OpenPortalCount : 0}
                                    </span>
                                    <span className={styles.statLabel}>{t("Tracks.OpenPortals", "Open Portals")}</span>
                                </div>
                                <div className={styles.statCard}>
                                    <span className={`${styles.statValue} ${trackSummary?.HasMixedElevationWarning ? styles.statWarn : styles.statGood}`}>
                                        {trackSummary ? trackSummary.ElevationTier : "—"}
                                    </span>
                                    <span className={styles.statLabel}>{t("Tracks.Tier", "Elevation Tier")}</span>
                                </div>
                                <div className={styles.statCard}>
                                    <span className={`${styles.statValue} ${enabledTrackCount > 0 ? styles.statGood : ""}`}>
                                        {enabledTrackCount > 0
                                            ? t("Stats.DistanceKm", "{0} km", ((trackSummary?.TotalPlannedMeters || 0) / 1000).toFixed(1))
                                            : 0}
                                    </span>
                                    <span className={styles.statLabel}>
                                        {enabledTrackCount > 0 ? t("Tracks.TotalKm", "Planned Tracks") : t("Tracks.PlannedLinks", "Planned Links")}
                                    </span>
                                </div>
                            </div>

                            <div className={styles.section}>
                                <div className={styles.fieldRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.fieldLabel}>{t("District.Label", "District Scope")}</span>
                                        <span className={styles.hint}>{t("District.Hint.Plan", "Plan metro lines starting from stations in a district or citywide")}</span>
                                    </div>
                                    <DistrictDropdown
                                        districts={districts}
                                        selectedId={selectedDistrict}
                                        onSelect={(id) => trigger("autoSubwayLines", "setSelectedDistrict", id)}
                                        t={t}
                                    />
                                </div>

                                <div className={styles.actionsRow}>
                                    {trackSegments.length === 0 ? (
                                        <button
                                            type="button"
                                            className={`${styles.primaryBtn} ${styles.btnFlex}`}
                                            disabled={trackStatus === "building"}
                                            onClick={() => trigger("autoSubwayLines", "previewTrackPlan")}
                                        >
                                            {t("Tracks.PreviewBtn", "Preview Track Links")}
                                        </button>
                                    ) : (
                                        <>
                                            <button
                                                type="button"
                                                className={`${styles.secondaryBtn} ${styles.btnFlex}`}
                                                disabled={trackStatus === "building"}
                                                onClick={() => trigger("autoSubwayLines", "discardTrackPlan")}
                                            >
                                                {t("Action.Discard", "Discard")}
                                            </button>
                                            <button
                                                type="button"
                                                className={`${styles.secondaryBtn} ${styles.btnFlex}`}
                                                disabled={trackStatus === "building" || enabledTrackCount === 0}
                                                onClick={() => trigger("autoSubwayLines", "buildTracks")}
                                            >
                                                {t("Tracks.BuildBtn", "Build Tracks ({0})", enabledTrackCount)}
                                            </button>
                                            <button
                                                type="button"
                                                className={`${styles.successBtn} ${styles.btnBuildFlex}`}
                                                disabled={trackStatus === "building" || enabledTrackCount === 0}
                                                onClick={() => {
                                                    trigger("autoSubwayLines", "buildTracksAndPlanLines");
                                                    setActiveTab("lines");
                                                }}
                                            >
                                                {t("Tracks.BuildAndPlanBtn", "Build Tracks & Plan Lines")}
                                            </button>
                                        </>
                                    )}
                                </div>
                            </div>

                            {trackStatusMessage && (
                                <div className={`${styles.statusBanner} ${trackSummary?.HasMixedElevationWarning ? styles.warnBanner : ""}`}>
                                    {trackStatusMessage}
                                </div>
                            )}

                            <div className={styles.card}>
                                <div className={styles.cardTitle}>{t("Settings.Rules", "Metro Topology & Rules")}</div>
                                <div className={styles.settingRow} style={{ flexDirection: "column", alignItems: "stretch", gap: "8rem" }}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Tracks.Topology", "Track Topology")}</span>
                                        <span className={styles.labelHint}>{t("Tracks.Topology.Desc", "Choose between an inner downtown ring with radial branches, perpendicular cross-city trunk lines, or a single perimeter loop.")}</span>
                                    </div>
                                    <div className={styles.segmentedControl}>
                                        <button
                                            type="button"
                                            className={`${styles.segBtn} ${trackTopology === "ringSpokes" ? styles.segBtnActive : ""}`}
                                            onClick={() => trigger("autoSubwayLines", "setTrackTopology", "ringSpokes")}
                                        >
                                            {t("Tracks.Topology.RingSpokes", "Ring + Spokes")}
                                        </button>
                                        <button
                                            type="button"
                                            className={`${styles.segBtn} ${trackTopology === "crossTrunks" ? styles.segBtnActive : ""}`}
                                            onClick={() => trigger("autoSubwayLines", "setTrackTopology", "crossTrunks")}
                                        >
                                            {t("Tracks.Topology.CrossTrunks", "Cross Trunks")}
                                        </button>
                                        <button
                                            type="button"
                                            className={`${styles.segBtn} ${trackTopology === "singleLoop" ? styles.segBtnActive : ""}`}
                                            onClick={() => trigger("autoSubwayLines", "setTrackTopology", "singleLoop")}
                                        >
                                            {t("Tracks.Topology.SingleLoop", "Metro Ring")}
                                        </button>
                                    </div>
                                </div>
                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Tracks.GroupDistrict", "Group Tracks by District")}</span>
                                        <span className={styles.labelHint}>{t("Tracks.GroupDistrict.Desc", "Connect stations cleanly inside each painted district first, then link districts together.")}</span>
                                    </div>
                                    <ToggleSwitch checked={groupTracksByDistrict} onChange={(v) => trigger("autoSubwayLines", "setGroupTracksByDistrict", v)} />
                                </div>
                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Tracks.CloseLoop", "Close Metro Ring Loop")}</span>
                                        <span className={styles.labelHint}>{t("Tracks.CloseLoop.Desc", "Connect the first and last underground station into a continuous closed ring.")}</span>
                                    </div>
                                    <ToggleSwitch checked={closeTrackLoop} onChange={(v) => trigger("autoSubwayLines", "setCloseTrackLoop", v)} />
                                </div>
                            </div>

                            {trackSegments.length > 0 && trackSegments.map(seg => (
                                <div
                                    key={seg.SegmentId}
                                    className={styles.routeCard}
                                    onMouseEnter={() => trigger("autoSubwayLines", "hoverTrackSegment", seg.SegmentId)}
                                    onMouseLeave={() => trigger("autoSubwayLines", "hoverTrackSegment", 0)}
                                    onClick={() => seg.FocusPoint && trigger("autoSubwayLines", "focusPoint", seg.FocusPoint.x, seg.FocusPoint.y, seg.FocusPoint.z)}
                                >
                                    <div className={styles.routeHeader}>
                                        <Checkbox
                                            isChecked={seg.Enabled}
                                            onValueToggle={(val) => trigger("autoSubwayLines", "toggleTrackSegment", seg.SegmentId, val)}
                                        />
                                        <div
                                            className={styles.colorDot}
                                            style={{
                                                backgroundColor: seg.IsDepotSpur || seg.ElevationMode === "Ramp"
                                                    ? "#f59e0b"
                                                    : (seg.ElevationMode === "Elevated" ? "#10b981" : "#38bdf8")
                                            }}
                                        />
                                        <div style={{ flex: 1 }}>
                                            <div className={styles.routeName}>{seg.FromLabel} → {seg.ToLabel}</div>
                                            <div className={styles.routeSub}>
                                                {(seg.LengthMeters / 1000).toFixed(2)} km · {seg.SpanCount} spans · {Math.round(seg.StartElevation)}m → {Math.round(seg.EndElevation)}m
                                                {(seg.GradeSeparationCount ?? 0) > 0 && (
                                                    <span> · {seg.ElevationMode === "Elevated" ? "Flyover" : "Dive-Under"} ({Math.round(seg.MaxSeparationMeters ?? 12)}m)</span>
                                                )}
                                            </div>
                                        </div>
                                        <span className={styles.typeChip}>{seg.IsDepotSpur ? "Yard Spur" : seg.ElevationMode}</span>
                                    </div>
                                </div>
                            ))}
                        </div>
                    </Scrollable>
                )}
                {activeTab === "lines" && (
                    <>
                        <div className={styles.statsRow}>
                            <div className={styles.statCard}>
                                <span className={`${styles.statValue} ${styles.statInfo}`}>
                                    {routes.length > 0 ? stats.lines : (diagnostics?.ExistingLineCount ?? 0)}
                                </span>
                                <span className={styles.statLabel}>
                                    {routes.length > 0 ? t("Stats.SelectedLines", "Selected Lines") : t("Stats.ExistingLines", "Active Lines")}
                                </span>
                            </div>
                            <div className={styles.statCard}>
                                <span className={`${styles.statValue} ${routes.length > 0 ? styles.statGood : ""}`}>
                                    {routes.length > 0 ? stats.stops : (diagnostics?.SubwayStationCount ?? 0)}
                                </span>
                                <span className={styles.statLabel}>
                                    {routes.length > 0 ? t("Stats.ActiveStops", "Planned Stops") : t("Stats.Stations", "Stations")}
                                </span>
                            </div>
                            <div className={styles.statCard}>
                                <span className={`${styles.statValue} ${routes.length === 0 && (diagnostics?.SubwayDepotCount ?? 0) > 0 ? styles.statGood : routes.length === 0 ? styles.statWarn : ""}`}>
                                    {routes.length > 0 ? t("Stats.DistanceKm", "{0} km", stats.km) : (diagnostics?.SubwayDepotCount ?? 0)}
                                </span>
                                <span className={styles.statLabel}>
                                    {routes.length > 0 ? t("Stats.Coverage", "Planned Distance") : t("Stats.Depots", "Subway Yards")}
                                </span>
                            </div>
                            <div className={styles.statCard}>
                                <span className={`${styles.statValue} ${totalIssues === 0 ? styles.statGood : styles.statWarn}`}>
                                    {totalIssues}
                                </span>
                                <span className={styles.statLabel}>{t("Stats.Issues", "Issues")}</span>
                            </div>
                        </div>

                        <div className={styles.section}>
                            <div className={styles.fieldRow}>
                                <div className={styles.settingTextCol}>
                                    <span className={styles.fieldLabel}>{t("District.Label", "District Scope")}</span>
                                    <span className={styles.hint}>{t("District.Hint.Plan", "Plan metro lines starting from stations in a district or citywide")}</span>
                                </div>
                                <DistrictDropdown
                                    districts={districts}
                                    selectedId={selectedDistrict}
                                    onSelect={(id) => trigger("autoSubwayLines", "setSelectedDistrict", id)}
                                    t={t}
                                />
                            </div>

                            <div className={styles.actionsRow}>
                                {routes.length === 0 ? (
                                    <Tooltip tooltip={t("Plan.Calculate", "Calculate Subway Plan")}>
                                        <button
                                            type="button"
                                            className={`${styles.primaryBtn} ${styles.btnFlex}`}
                                            disabled={isBusy}
                                            onClick={() => trigger("autoSubwayLines", "calculatePlan")}
                                        >
                                            {planStatus === "planning"
                                                ? t("Action.Planning", "Planning...")
                                                : t("Plan.Calculate", "Calculate Subway Plan")}
                                        </button>
                                    </Tooltip>
                                ) : (
                                    <>
                                        <Tooltip tooltip={t("Action.NewPlan.Tooltip", "Calculate an alternative metro layout with different loop and corridor pairings")}>
                                            <button
                                                type="button"
                                                className={`${styles.secondaryBtn} ${styles.btnFlex}`}
                                                disabled={isBusy}
                                                onClick={() => trigger("autoSubwayLines", "newAlternativePlan")}
                                            >
                                                {t("Action.NewPlan", "New Plan")}
                                            </button>
                                        </Tooltip>
                                        <Tooltip tooltip={t("Action.Discard.Tooltip", "Discard current plan without creating lines")}>
                                            <button
                                                type="button"
                                                className={`${styles.secondaryBtn} ${styles.btnFlex}`}
                                                disabled={isBusy}
                                                onClick={() => trigger("autoSubwayLines", "discardPlan")}
                                            >
                                                {t("Action.Discard", "Discard")}
                                            </button>
                                        </Tooltip>
                                        <Tooltip tooltip={t("Action.Build.Tooltip", "Construct only the checked metro lines and station stops")}>
                                            <button
                                                type="button"
                                                className={`${styles.successBtn} ${styles.btnBuildFlex}`}
                                                disabled={isBusy || stats.lines === 0}
                                                onClick={() => trigger("autoSubwayLines", "buildPlan")}
                                            >
                                                {planStatus === "building"
                                                    ? t("Action.Building", "Building...")
                                                    : t("Action.BuildSelected", "Build Selected ({0})", stats.lines)}
                                            </button>
                                        </Tooltip>
                                    </>
                                )}
                            </div>
                        </div>

                        <div className={styles.settingsHintBanner}>
                            <div className={styles.settingsHintLeft}>
                                <div className={styles.settingsHintBadge}>
                                    <Icon src="Media/Game/Icons/Subway.svg" className={styles.settingsHintIcon} />
                                </div>
                                <div className={styles.settingsHintTexts}>
                                    <span className={styles.settingsHintTitle}>{t("Fleet.SummaryTitle", "Subway Train & Ticket Price")}</span>
                                    <span className={styles.settingsHintDesc}>
                                        {t("Fleet.SummaryDesc", "Train: {0} · Ticket: {1}", fleetSummaryLabel, ticketPriceSummary)}
                                    </span>
                                </div>
                            </div>
                            <button type="button" className={styles.secondaryBtn} onClick={() => setActiveTab("settings")}>
                                <Icon src="Media/Glyphs/Gear.svg" className={styles.maintBtnIcon} tinted={true} />
                                <span>{t("Fleet.ConfigureBtn", "Configure")}</span>
                            </button>
                        </div>

                        {isBusy && (
                            <div className={styles.progressTrack}>
                                <div className={styles.progressFill} style={{ width: `${Math.round(buildProgress * 100)}%` }} />
                            </div>
                        )}

                        {statusMessage && (
                            <div className={`${styles.statusBanner} ${diagnostics && !diagnostics.CanPlan ? styles.warnBanner : ""}`}>
                                {statusMessage}
                            </div>
                        )}

                        <Scrollable vertical trackVisibility="always" key="lines-scroll" className={styles.scrollArea}>
                            <div className={styles.scrollInner}>
                                {diagnostics && (
                                    <div className={styles.healthCard}>
                                        <div className={styles.healthHeader} onClick={() => setDiagExpanded(!diagExpanded)}>
                                            <span className={styles.healthMeta}>
                                                {t("Diagnostics.HeaderStatus", "Subway Network Health ({0} · {1} {2})",
                                                    diagnostics.TrackEdgeCount === 0
                                                        ? t("Diagnostics.NoTracks", "No subway tracks")
                                                        : (diagnostics.IslandCount <= 1 && diagnostics.DisconnectedIslandCount === 0)
                                                        ? t("Diagnostics.Connected", "Connected")
                                                        : t("Diagnostics.SeparateNetworks", "{0} separate networks", diagnostics.IslandCount),
                                                    diagnostics.SubwayDepotCount,
                                                    diagnostics.SubwayDepotCount === 1 ? t("Diagnostics.DepotSingular", "yard") : t("Diagnostics.DepotPlural", "yards"))}
                                            </span>
                                            <div className={styles.rowStart}>
                                                {totalIssues === 0 && diagnostics.CanPlan && (
                                                    <span className={styles.diagPillGood}>OK</span>
                                                )}
                                                {diagnostics.DisconnectedIslandCount > 0 && (
                                                    <span className={styles.diagPillErr}>{diagnostics.DisconnectedIslandCount} {t("Diagnostics.IslandBadge", "Disconnected Network")}</span>
                                                )}
                                                {diagnostics.UnreachableStationCount > 0 && (
                                                    <span className={styles.diagPillWarn}>{diagnostics.UnreachableStationCount} {t("Diagnostics.StationBadge", "Unreachable Station")}</span>
                                                )}
                                                {diagnostics.DeadEndStubCount > 0 && (
                                                    <span className={styles.diagPillWarn}>{diagnostics.DeadEndStubCount} {t("Diagnostics.DeadEndBadge", "Dead-End Stub")}</span>
                                                )}
                                            </div>
                                        </div>

                                        {diagExpanded && diagnostics.Diagnostics && diagnostics.Diagnostics.length > 0 && (
                                            <div className={styles.diagList}>
                                                {diagnostics.Diagnostics.map((item, idx) => (
                                                    <Tooltip key={`${item.Kind}_${idx}`} tooltip={t("Diagnostics.Focus", "Focus camera on issue")}>
                                                        <div
                                                            className={styles.diagItem}
                                                            onMouseEnter={() => trigger("autoSubwayLines", "hoverDiagnostic", idx)}
                                                            onMouseLeave={() => trigger("autoSubwayLines", "hoverDiagnostic", -1)}
                                                            onClick={() => trigger("autoSubwayLines", "focusPoint", item.X, item.Y, item.Z)}
                                                        >
                                                            <div>
                                                                <div className={styles.diagItemTitle}>{item.Title}</div>
                                                                <div className={styles.diagItemDetail}>{item.Detail}</div>
                                                            </div>
                                                            <span className={item.Kind === "DisconnectedIsland" ? styles.diagPillErr : styles.diagPillWarn}>
                                                                {diagBadgeText(item.Kind)}
                                                            </span>
                                                        </div>
                                                    </Tooltip>
                                                ))}
                                            </div>
                                        )}

                                        {diagExpanded && diagnostics.CanPlan && (!diagnostics.Diagnostics || diagnostics.Diagnostics.length === 0) && (
                                            <div className={styles.hint}>
                                                {t("Diagnostics.NoIssues", "All subway stations and tracks connect to an operational Subway Yard with valid return paths.")}
                                            </div>
                                        )}
                                    </div>
                                )}

                                {routes.length > 0 ? (
                                    routes.map(route => {
                                        const isExpanded = !!expandedRoutes[route.RouteId];
                                        const lenKm = ((route.TotalLengthMeters || 0) / 1000).toFixed(1);
                                        return (
                                            <div
                                                key={route.RouteId}
                                                className={styles.routeCard}
                                                onMouseEnter={() => trigger("autoSubwayLines", "hoverRoute", route.RouteId)}
                                                onMouseLeave={() => {
                                                    trigger("autoSubwayLines", "hoverRoute", 0);
                                                    trigger("autoSubwayLines", "hoverStop", 0, -1);
                                                }}
                                            >
                                                <div
                                                    className={styles.routeHeader}
                                                    onClick={() => setExpandedRoutes(prev => ({ ...prev, [route.RouteId]: !prev[route.RouteId] }))}
                                                >
                                                    <Checkbox
                                                        isChecked={route.Enabled}
                                                        onValueToggle={(val) => trigger("autoSubwayLines", "toggleRoute", route.RouteId, val)}
                                                    />
                                                    <div className={styles.colorDot} style={{ backgroundColor: route.ColorHex }} />
                                                    <div style={{ flex: 1 }}>
                                                        <div className={styles.routeName}>{route.Name}</div>
                                                        <div className={styles.routeSub}>
                                                            {t("Route.Summary", "{0} stops · {1} km · {2}", route.Stops.length, lenKm, lineTypeLabel(route.LineType))}
                                                        </div>
                                                    </div>
                                                    <span className={styles.typeChip}>{lineTypeLabel(route.LineType)}</span>
                                                    <Icon
                                                        src="Media/Glyphs/FilledArrowRight.svg"
                                                        className={`${styles.dropdownArrow} ${isExpanded ? styles.dropdownArrowOpen : ""}`}
                                                        tinted={true}
                                                    />
                                                </div>

                                                {isExpanded && (
                                                    <div className={styles.stopList}>
                                                        {route.Stops.map((st, idx) => (
                                                            <Tooltip key={st.StopId} tooltip={t("Stop.Focus", "Center camera on station")}>
                                                                <div
                                                                    className={styles.stopRow}
                                                                    onMouseEnter={() => trigger("autoSubwayLines", "hoverStop", route.RouteId, idx)}
                                                                    onMouseLeave={() => trigger("autoSubwayLines", "hoverStop", route.RouteId, -1)}
                                                                    onClick={() => trigger("autoSubwayLines", "focusPoint", st.Position.x, st.Position.y, st.Position.z)}
                                                                >
                                                                    <Checkbox
                                                                        isChecked={st.Enabled}
                                                                        onValueToggle={(val) => trigger("autoSubwayLines", "toggleStop", route.RouteId, st.StopId, val)}
                                                                    />
                                                                    <span className={styles.stopName}>{idx + 1}. {st.Name}</span>
                                                                    <span className={`${styles.stopTag} ${styles.stopTagStation}`}>
                                                                        {st.PlacementKind === "Station"
                                                                            ? t("Stop.Terminal", "Station")
                                                                            : t("Stop.Platform", "Platform")}
                                                                    </span>
                                                                </div>
                                                            </Tooltip>
                                                        ))}
                                                    </div>
                                                )}
                                            </div>
                                        );
                                    })
                                ) : (
                                    <>
                                    <div className={styles.card}>
                                        <div className={styles.cardTitle}>{t("Plan.None.Title", "No Active Subway Plan")}</div>
                                        <div className={styles.hint}>
                                            {t("Plan.None.Desc", "Select a district scope and click below to scan your existing subway stations and tracks, then preview metro lines above ground before building.")}
                                        </div>
                                    </div>
                                    <div className={styles.settingsHintBanner}>
                                        <div className={styles.settingsHintLeft}>
                                            <div className={styles.settingsHintBadge}>
                                                <Icon src="Media/Game/Icons/SubwayLine.svg" className={styles.settingsHintIcon} />
                                            </div>
                                            <div className={styles.settingsHintTexts}>
                                                <span className={styles.settingsHintTitle}>{t("Tracks.ShortcutTitle", "Need to Connect Stations First?")}</span>
                                                <span className={styles.settingsHintDesc}>{t("Tracks.ShortcutDesc", "Use the Tracks tab to automatically build underground tunnels between placed underground stations (connect Subway Yards manually).")}</span>
                                            </div>
                                        </div>
                                        <button type="button" className={styles.secondaryBtn} onClick={() => setActiveTab("tracks")}>
                                            <span>{t("Tracks.ShortcutBtn", "Tracks Tab")}</span>
                                        </button>
                                    </div>
                                    </>
                                )}
                            </div>
                        </Scrollable>
                    </>
                )}

                {activeTab === "settings" && (
                    <Scrollable vertical trackVisibility="always" key="settings-scroll" className={styles.scrollArea}>
                        <div className={styles.scrollInner}>
                            <div className={styles.card}>
                                <div className={styles.cardTitle}>{t("Fleet.GroupTitle", "Subway Train Fleet & Ticket Price")}</div>

                                <div className={styles.prefabSectionHeader}>
                                    <div className={styles.settingTextCol}>
                                        <div className={styles.rowStart} style={{ flexWrap: "wrap", gap: "6rem" }}>
                                            <span className={styles.settingLabel}>{t("Fleet.SubwayType.Title", "Subway Train Model")}</span>
                                            <span className={styles.prefabCounterBadge}>{fleetSummaryLabel}</span>
                                        </div>
                                        <span className={styles.hint}>{t("Fleet.SubwayType.Desc", "Select subway train models for new lines, or apply to existing lines.")}</span>
                                    </div>
                                    <div className={styles.prefabQuickActions}>
                                        <button
                                            type="button"
                                            className={styles.prefabQuickBtn}
                                            onClick={() => trigger("autoSubwayLines", "setSelectedSubwayVehicles", "Default")}
                                            disabled={selectedVehicleNames.length === 0}
                                        >
                                            {t("Fleet.SubwayType.ResetAuto", "Auto")}
                                        </button>
                                    </div>
                                </div>

                                <div className={styles.prefabGrid}>
                                    <div
                                        key="Default"
                                        className={`${styles.prefabCard} ${selectedVehicleNames.length === 0 ? styles.prefabActive : ""}`}
                                        onClick={() => trigger("autoSubwayLines", "setSelectedSubwayVehicles", "Default")}
                                    >
                                        <div className={styles.prefabThumbnail}>
                                            <div className={styles.prefabLogoWrapper}>
                                                <Icon src="Media/Game/Icons/Subway.svg" className={styles.prefabLogoIcon} />
                                            </div>
                                            <div className={`${styles.prefabCheckBadge} ${selectedVehicleNames.length === 0 ? styles.prefabCheckBadgeChecked : ""}`}>
                                                {selectedVehicleNames.length === 0 && <Icon src="Media/Glyphs/Checkmark.svg" className={styles.prefabCheckIcon} tinted={true} />}
                                            </div>
                                        </div>
                                        <div className={styles.prefabInfo}>
                                            <span className={styles.prefabName}>{t("Fleet.SubwayType.Auto", "Auto (Yard Default)")}</span>
                                            <span className={styles.prefabSubtitle}>{t("Fleet.SubwayType.AutoDesc", "Yards choose")}</span>
                                        </div>
                                        <span className={`${styles.prefabTag} ${selectedVehicleNames.length === 0 ? styles.prefabTagActive : ""}`}>
                                            {selectedVehicleNames.length === 0 ? t("Prefab.Active", "Active") : "Default"}
                                        </span>
                                    </div>
                                    {subwayVehicles.map(v => {
                                        const active = selectedVehicleNames.includes(v.PrefabName);
                                        const useImg = v.Thumbnail && (v.Thumbnail.startsWith("thumbnail://") || v.Thumbnail.startsWith("data:") || v.Thumbnail.endsWith(".png"));
                                        const energyText = v.EnergyType === "Fuel"
                                            ? t("Fleet.SubwayType.Fuel", "Fuel")
                                            : t("Fleet.SubwayType.Electric", "Electric");
                                        return (
                                            <div
                                                key={v.PrefabName}
                                                className={`${styles.prefabCard} ${active ? styles.prefabActive : ""}`}
                                                onClick={() => toggleSubwayVehicleOption(v.PrefabName)}
                                            >
                                                <div className={styles.prefabThumbnail}>
                                                    {useImg ? (
                                                        <img src={v.Thumbnail} className={styles.prefabModelImg} alt={v.Title} />
                                                    ) : (
                                                        <div className={styles.prefabLogoWrapper}>
                                                            <Icon src={v.Thumbnail || "Media/Game/Icons/Subway.svg"} className={styles.prefabLogoIcon} />
                                                        </div>
                                                    )}
                                                    <div className={`${styles.prefabCheckBadge} ${active ? styles.prefabCheckBadgeChecked : ""}`}>
                                                        {active && <Icon src="Media/Glyphs/Checkmark.svg" className={styles.prefabCheckIcon} tinted={true} />}
                                                    </div>
                                                </div>
                                                <div className={styles.prefabInfo}>
                                                    <span className={styles.prefabName}>{v.Title}</span>
                                                    <span className={styles.prefabSubtitle}>{t("Fleet.SubwayType.CapacityEnergy", "{0} pax · {1}", v.Capacity, energyText)}</span>
                                                </div>
                                                <span className={`${styles.prefabTag} ${active ? styles.prefabTagActive : ""}`}>
                                                    {active ? t("Prefab.Active", "Active") : v.PrefabName}
                                                </span>
                                            </div>
                                        );
                                    })}
                                </div>

                                <div className={styles.sliderRow}>
                                    <div className={styles.settingTextCol}>
                                        <div className={styles.rowStart} style={{ flexWrap: "wrap", gap: "6rem" }}>
                                            <span className={styles.settingLabel}>{t("Fleet.Price.Title", "Ticket Price")}</span>
                                            <span className={styles.prefabCounterBadge}>{ticketPriceSummary}</span>
                                        </div>
                                        <span className={styles.hint}>{t("Fleet.Price.Desc", "Default fare for new lines, or apply to existing lines.")}</span>
                                    </div>
                                    <SliderInput
                                        value={Math.max(0, ticketPrice)}
                                        min={0}
                                        max={Math.max(1, ticketPriceMax)}
                                        step={1}
                                        unit="$"
                                        onChange={(val) => trigger("autoSubwayLines", "setTicketPrice", val)}
                                    />
                                    <div className={styles.presetGroup}>
                                        {ticketPricePresets.map(price => (
                                            <button
                                                key={price}
                                                type="button"
                                                className={`${styles.presetChipBtn} ${ticketPrice === price ? styles.presetChipActive : ""}`}
                                                onClick={() => trigger("autoSubwayLines", "setTicketPrice", price)}
                                            >
                                                {price === 0 ? t("Fleet.Price.Free", "Free ($0)") : `$${price}`}
                                            </button>
                                        ))}
                                    </div>
                                </div>

                                <div className={styles.fieldRow} style={{ marginTop: "4rem" }}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.fieldLabel}>{t("District.Label", "District Scope")}</span>
                                        <span className={styles.hint}>{t("Fleet.DistrictHint", "Target district for bulk updates")}</span>
                                    </div>
                                    <DistrictDropdown
                                        districts={districts}
                                        selectedId={selectedDistrict}
                                        onSelect={(id) => trigger("autoSubwayLines", "setSelectedDistrict", id)}
                                        t={t}
                                    />
                                </div>

                                <div className={styles.actionGrid}>
                                    <div className={styles.actionCard}>
                                        <div className={styles.actionCardLeft}>
                                            <div className={`${styles.actionBadge} ${styles.actionBadgeScan}`}>
                                                <Icon src="Media/Game/Icons/Subway.svg" className={styles.actionBadgeIcon} />
                                            </div>
                                            <div className={styles.actionCardTexts}>
                                                <span className={styles.actionCardTitle}>{t("Fleet.ApplySubway.Title", "Apply Train Model to Existing Lines")}</span>
                                                <span className={styles.actionCardDesc}>{t("Fleet.ApplySubway.Desc", "Update active subway lines in {0} to {1}.", selectedDistrictName, fleetSummaryLabel)}</span>
                                            </div>
                                        </div>
                                        <button
                                            type="button"
                                            className={`${styles.maintBtn} ${styles.scanBtn}`}
                                            onClick={() => setConfirmModal({
                                                title: t("Fleet.ApplySubway.ConfirmTitle", "Apply Train Model to Existing Lines"),
                                                msg: t("Fleet.ApplySubway.ConfirmMsg", "Switch active subway lines in \"{0}\" to \"{1}\"?", selectedDistrictName, fleetSummaryLabel),
                                                action: () => trigger("autoSubwayLines", "applySubwayTypeToExisting")
                                            })}
                                        >
                                            <Icon src="Media/Game/Icons/Subway.svg" className={styles.maintBtnIcon} />
                                            <span>{t("Fleet.Apply.Button", "Apply")}</span>
                                        </button>
                                    </div>

                                    <div className={styles.actionCard}>
                                        <div className={styles.actionCardLeft}>
                                            <div className={`${styles.actionBadge} ${styles.actionBadgeRepair}`}>
                                                <Icon src="Media/Glyphs/Checkmark.svg" className={styles.actionBadgeIcon} tinted={true} />
                                            </div>
                                            <div className={styles.actionCardTexts}>
                                                <span className={styles.actionCardTitle}>{t("Fleet.ApplyPrice.Title", "Apply Ticket Price to Existing Lines")}</span>
                                                <span className={styles.actionCardDesc}>{t("Fleet.ApplyPrice.Desc", "Set fare to {0} on active subway lines in {1}.", ticketPriceSummary, selectedDistrictName)}</span>
                                            </div>
                                        </div>
                                        <button
                                            type="button"
                                            className={`${styles.maintBtn} ${styles.repairBtn}`}
                                            onClick={() => trigger("autoSubwayLines", "applyTicketPriceToExisting")}
                                        >
                                            <Icon src="Media/Glyphs/Checkmark.svg" className={styles.maintBtnIcon} tinted={true} />
                                            <span>{t("Fleet.Apply.Button", "Apply")}</span>
                                        </button>
                                    </div>
                                </div>

                                {customizationStatus && <div className={styles.successBanner}>{customizationStatus}</div>}
                            </div>

                            <div className={styles.card}>
                                <div className={styles.cardTitle}>{t("Settings.Appearance", "Line Appearance & Color")}</div>
                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.settingLabel}>{t("Settings.ColorScheme", "Line Color Scheme")}</span>
                                        <span className={styles.hint}>{t("Settings.ColorScheme.Desc", "Per Station groups lines by hub station. Random assigns vivid distinct metro colors.")}</span>
                                    </div>
                                    <div className={styles.presetRow}>
                                        <button
                                            type="button"
                                            className={`${styles.presetBtn} ${colorMode === "perStation" ? styles.presetBtnActive : ""}`}
                                            onClick={() => trigger("autoSubwayLines", "setColorMode", "perStation")}
                                        >
                                            {t("Settings.Color.PerStation", "Per Station")}
                                        </button>
                                        <button
                                            type="button"
                                            className={`${styles.presetBtn} ${colorMode === "random" ? styles.presetBtnActive : ""}`}
                                            onClick={() => trigger("autoSubwayLines", "setColorMode", "random")}
                                        >
                                            {t("Settings.Color.Random", "Random Rainbow")}
                                        </button>
                                    </div>
                                </div>
                            </div>

                            <div className={styles.card}>
                                <div className={styles.cardTitle}>{t("Settings.Sizing", "Metro Sizing & Routing")}</div>

                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.PreferLoops", "Prefer Closed Metro Loops")}</span>
                                        <span className={styles.labelHint}>{t("Settings.PreferLoops.Desc", "Attempt circular metro ring lines first before forming out-and-back trunk corridors.")}</span>
                                    </div>
                                    <ToggleSwitch checked={preferLoops} onChange={(v) => trigger("autoSubwayLines", "setPreferLoopRoutes", v)} />
                                </div>

                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.PerDistrictLines", "Route Lines by District")}</span>
                                        <span className={styles.labelHint}>{t("Settings.PerDistrictLines.Desc", "Build dedicated local lines within each painted district plus cross-district transfer connections.")}</span>
                                    </div>
                                    <ToggleSwitch checked={perDistrictLines} onChange={(v) => trigger("autoSubwayLines", "setPerDistrictLines", v)} />
                                </div>

                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.BidirectionalLoops", "Bidirectional Ring Pairs")}</span>
                                        <span className={styles.labelHint}>{t("Settings.BidirectionalLoops.Desc", "Add counter-clockwise reverse ring lines alongside circular metro loops for two-way travel.")}</span>
                                    </div>
                                    <ToggleSwitch checked={bidirectionalRingLoops} onChange={(v) => trigger("autoSubwayLines", "setBidirectionalRingLoops", v)} />
                                </div>

                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.AllowReversals", "Allow Terminal Reversals")}</span>
                                        <span className={styles.labelHint}>{t("Settings.AllowReversals.Desc", "Allow trains to reverse direction at two-way terminal station platforms and track ends.")}</span>
                                    </div>
                                    <ToggleSwitch checked={allowReversals} onChange={(v) => trigger("autoSubwayLines", "setAllowTerminusReversals", v)} />
                                </div>

                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.ConnectHubs", "Connect Interchange Hubs")}</span>
                                        <span className={styles.labelHint}>{t("Settings.ConnectHubs.Desc", "Generate dedicated express metro routes linking multi-platform stations and intermodal hubs.")}</span>
                                    </div>
                                    <ToggleSwitch checked={connectHubs} onChange={(v) => trigger("autoSubwayLines", "setConnectInterchangeHubs", v)} />
                                </div>

                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.SkipServed", "Prioritize Unserved Stations")}</span>
                                        <span className={styles.labelHint}>{t("Settings.SkipServed.Desc", "Focus new plans on stations without active subway lines first (falls back to all stations if all are served).")}</span>
                                    </div>
                                    <ToggleSwitch checked={skipServed} onChange={(v) => trigger("autoSubwayLines", "setSkipServedStations", v)} />
                                </div>

                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.MinStations", "Minimum Stations Per Line")}</span>
                                        <span className={styles.labelHint}>{t("Settings.MinStations.Desc", "Minimum distinct stations on a proposed metro route (2–20).")}</span>
                                    </div>
                                    <div className={styles.stepperControl}>
                                        <button
                                            type="button"
                                            className={styles.stepBtn}
                                            onClick={() => trigger("autoSubwayLines", "setMinStationsPerLine", Math.max(2, minStations - 1))}
                                        >-</button>
                                        <div className={styles.stepperValue}>{minStations}</div>
                                        <button
                                            type="button"
                                            className={styles.stepBtn}
                                            onClick={() => trigger("autoSubwayLines", "setMinStationsPerLine", Math.min(20, minStations + 1))}
                                        >+</button>
                                    </div>
                                </div>

                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.MaxStations", "Maximum Stops Per Line")}</span>
                                        <span className={styles.labelHint}>{t("Settings.MaxStations.Desc", "Maximum platform stops per route before closing loop or returning (2–40).")}</span>
                                    </div>
                                    <div className={styles.stepperControl}>
                                        <button
                                            type="button"
                                            className={styles.stepBtn}
                                            onClick={() => trigger("autoSubwayLines", "setMaxStationsPerLine", Math.max(Math.max(2, minStations), maxStations - 1))}
                                        >-</button>
                                        <div className={styles.stepperValue}>{maxStations}</div>
                                        <button
                                            type="button"
                                            className={styles.stepBtn}
                                            onClick={() => trigger("autoSubwayLines", "setMaxStationsPerLine", Math.min(40, maxStations + 1))}
                                        >+</button>
                                    </div>
                                </div>

                                <div className={styles.sliderRow}>
                                    <div className={styles.settingTextCol}>
                                        <div className={styles.rowStart} style={{ flexWrap: "wrap", gap: "6rem" }}>
                                            <span className={styles.settingLabel}>{t("Settings.MaxLength", "Maximum Route Length")}</span>
                                            <span className={styles.prefabCounterBadge}>{(maxLength / 1000).toFixed(1)} km</span>
                                        </div>
                                        <span className={styles.hint}>{t("Settings.MaxLength.Desc", "Maximum total metro loop/corridor distance.")}</span>
                                    </div>
                                    <SliderInput
                                        value={maxLength || 25000}
                                        min={1000}
                                        max={60000}
                                        step={1000}
                                        unit="km"
                                        multiplier={0.001}
                                        onChange={(val) => trigger("autoSubwayLines", "setMaxRouteLength", val)}
                                    />
                                    <div className={styles.presetGroup}>
                                        {routeLengthPresets.map(dist => (
                                            <button
                                                key={dist}
                                                type="button"
                                                className={`${styles.presetChipBtn} ${maxLength === dist ? styles.presetChipActive : ""}`}
                                                onClick={() => trigger("autoSubwayLines", "setMaxRouteLength", dist)}
                                            >
                                                {dist / 1000} km
                                            </button>
                                        ))}
                                    </div>
                                </div>
                            </div>

                            <div className={styles.card}>
                                <div className={styles.cardTitle}>{t("Settings.Automation", "Diagnostics & Automation")}</div>
                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.HighlightDiag", "Highlight Track Diagnostics in 3D")}</span>
                                        <span className={styles.labelHint}>{t("Settings.HighlightDiag.Desc", "Draw surface-projected warning rings for disconnected networks, unreachable stations, and dead-end stubs.")}</span>
                                    </div>
                                    <ToggleSwitch checked={highlightDiag} onChange={(v) => trigger("autoSubwayLines", "setHighlightDiagnostics", v)} />
                                </div>
                                <div className={styles.settingRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.labelStrong}>{t("Settings.AutoGenerate", "Auto-Generate on City Load")}</span>
                                        <span className={styles.labelHint}>{t("Settings.AutoGenerate.Desc", "Automatically calculate a metro plan preview after loading a city.")}</span>
                                    </div>
                                    <ToggleSwitch checked={autoGenLoad} onChange={(v) => trigger("autoSubwayLines", "setAutoGenerateOnLoad", v)} />
                                </div>
                            </div>

                            <div className={styles.card}>
                                <div className={styles.cardTitle}>{t("Settings.Maintenance", "Network Maintenance & Tools")}</div>
                                <div className={styles.actionGrid}>
                                    <div className={styles.actionCard}>
                                        <div className={styles.actionCardLeft}>
                                            <div className={`${styles.actionBadge} ${styles.actionBadgeRepair}`}>
                                                <Icon src="Media/Glyphs/Gear.svg" className={styles.actionBadgeIcon} tinted={true} />
                                            </div>
                                            <div className={styles.actionCardTexts}>
                                                <span className={styles.actionCardTitle}>{t("Settings.Repair.Title", "Repair Broken Subway Lines")}</span>
                                                <span className={styles.actionCardDesc}>{t("Settings.Repair.Desc", "Re-trigger pathfinding on existing subway lines with failed or obsolete segments.")}</span>
                                            </div>
                                        </div>
                                        <button
                                            type="button"
                                            className={`${styles.maintBtn} ${styles.repairBtn}`}
                                            onClick={() => setConfirmModal({
                                                title: t("Settings.Repair.Title", "Repair Broken Subway Lines"),
                                                msg: t("Settings.Repair.ConfirmMsg", "Scan all existing subway lines and re-evaluate failed pathfinding segments?"),
                                                action: () => trigger("autoSubwayLines", "repairBrokenLines")
                                            })}
                                        >
                                            <Icon src="Media/Glyphs/Gear.svg" className={styles.maintBtnIcon} tinted={true} />
                                            <span>{t("Settings.Repair.Button", "Repair")}</span>
                                        </button>
                                    </div>

                                    <div className={styles.actionCard}>
                                        <div className={styles.actionCardLeft}>
                                            <div className={`${styles.actionBadge} ${styles.actionBadgeNeutral}`}>
                                                <Icon src="Media/Glyphs/Gear.svg" className={styles.actionBadgeIcon} tinted={true} />
                                            </div>
                                            <div className={styles.actionCardTexts}>
                                                <span className={styles.actionCardTitle}>{t("Settings.ResetBtn", "Restore Defaults")}</span>
                                                <span className={styles.actionCardDesc}>{t("Settings.ResetConfirmMsg", "Reset all Auto Subway Lines sizing, topology, vehicle, and fare preferences to default values?")}</span>
                                            </div>
                                        </div>
                                        <button
                                            type="button"
                                            className={`${styles.maintBtn} ${styles.secondaryMaintBtn}`}
                                            onClick={() => setConfirmModal({
                                                title: t("Settings.ResetConfirmTitle", "Restore Default Settings"),
                                                msg: t("Settings.ResetConfirmMsg", "Reset all Auto Subway Lines sizing, topology, vehicle, and fare preferences to default values?"),
                                                action: () => trigger("autoSubwayLines", "resetSettings")
                                            })}
                                        >
                                            <Icon src="Media/Glyphs/Gear.svg" className={styles.maintBtnIcon} tinted={true} />
                                            <span>{t("Settings.ResetBtn", "Restore Defaults")}</span>
                                        </button>
                                    </div>

                                    <div className={styles.actionCard}>
                                        <div className={styles.actionCardLeft}>
                                            <div className={`${styles.actionBadge} ${styles.actionBadgeDelete}`}>
                                                <Icon src="Media/Glyphs/Trash.svg" className={styles.actionBadgeIcon} tinted={true} />
                                            </div>
                                            <div className={styles.actionCardTexts}>
                                                <span className={styles.actionCardTitle}>{t("Settings.DeleteAll.Title", "Delete All Subway Lines")}</span>
                                                <span className={styles.actionCardDesc}>{t("Settings.DeleteAll.Desc", "Remove all subway lines citywide, including manual lines. Stations, platforms, tracks, and yards are preserved.")}</span>
                                            </div>
                                        </div>
                                        <button
                                            type="button"
                                            className={`${styles.maintBtn} ${styles.deleteBtn}`}
                                            onClick={() => setConfirmModal({
                                                title: t("Settings.DeleteAll.Title", "Delete All Subway Lines"),
                                                msg: t("Settings.DeleteAll.ConfirmMsg", "Warning: This deletes ALL subway lines in your city, including manually created lines. Subway stations, platforms, tracks, and yards will be preserved. Continue?"),
                                                action: () => trigger("autoSubwayLines", "deleteAllLines")
                                            })}
                                        >
                                            <Icon src="Media/Glyphs/Trash.svg" className={styles.maintBtnIcon} tinted={true} />
                                            <span>{t("Settings.DeleteAll.Button", "Delete All")}</span>
                                        </button>
                                    </div>
                                </div>

                                {customizationStatus && <div className={styles.successBanner}>{customizationStatus}</div>}
                            </div>

                            <div className={styles.footerText}>
                                {t("Settings.Footer", "Auto Subway Lines v{0} · Cities: Skylines II", modVersion)}
                            </div>
                        </div>
                    </Scrollable>
                )}
            </div>
            </ErrorBoundary>
        </div>

        {confirmModal && (
            <Portal>
                <div style={{ position: "fixed", top: 0, left: 0, width: "100vw", height: "100vh", zIndex: 100000, pointerEvents: "auto" }}>
                    <ConfirmationDialog
                        title={confirmModal.title}
                        message={confirmModal.msg}
                        confirm={t("Dialog.Confirm", "Confirm")}
                        cancel={t("Dialog.Cancel", "Cancel")}
                        cancellable={true}
                        dismissible={true}
                        zIndex={100000}
                        onConfirm={() => {
                            const act = confirmModal.action;
                            setConfirmModal(null);
                            act();
                        }}
                        onCancel={() => setConfirmModal(null)}
                    />
                </div>
            </Portal>
        )}
        </>
    );
};
