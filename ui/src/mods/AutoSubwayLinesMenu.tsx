import React from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { Button, Tooltip, Portal } from "cs2/ui";
import { PlanPanel } from "./PlanPanel";
import { useTranslation } from "./useTranslation";
import styles from "./AutoSubwayLinesMenu.module.scss";

const panelVisibleBinding = bindValue<boolean>("autoSubwayLines", "panelVisible", false);
const planStatusBinding = bindValue<string>("autoSubwayLines", "planStatus", "idle");
const planJsonBinding = bindValue<string>("autoSubwayLines", "planJson", "[]");

export const AutoSubwayLinesMenuButton: React.FC = () => {
    const t = useTranslation();
    const panelVisible = useValue(panelVisibleBinding);
    const planStatus = useValue(planStatusBinding);
    const planJson = useValue(planJsonBinding);

    let routeCount = 0;
    if (planStatus === "ready" && planJson) {
        try {
            const routes = JSON.parse(planJson);
            if (Array.isArray(routes)) {
                routeCount = routes.filter((r: any) => Boolean(r.Enabled ?? r.enabled)).length;
            }
        } catch {
            // Ignore JSON parse error
        }
    }

    const handleToggle = () => {
        trigger("autoSubwayLines", "togglePanel");
    };

    return (
        <Tooltip tooltip={t("Menu.Tooltip", "Auto Subway Lines — Plan Mode")}>
            <Button
                variant="floating"
                src="Media/Game/Icons/Subway.svg"
                selected={panelVisible}
                onSelect={handleToggle}
                className={styles.toolbarButton}
            >
                {routeCount > 0 && <span className={styles.badge}>{routeCount}</span>}
            </Button>
        </Tooltip>
    );
};

export const AutoSubwayLinesPanel: React.FC = () => {
    const panelVisible = useValue(panelVisibleBinding);

    const handleClose = () => {
        trigger("autoSubwayLines", "closePanel");
    };

    if (!panelVisible) return null;

    return (
        <Portal>
            <PlanPanel onClose={handleClose} />
        </Portal>
    );
};

export const AutoSubwayLinesMenu = AutoSubwayLinesMenuButton;
