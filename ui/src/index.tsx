import { ModRegistrar } from "cs2/modding";
import { AutoSubwayLinesMenuButton, AutoSubwayLinesPanel } from "mods/AutoSubwayLinesMenu";

const register: ModRegistrar = (moduleRegistry) => {
    moduleRegistry.append("UniversalModMenu", AutoSubwayLinesMenuButton);
    moduleRegistry.append("Game", AutoSubwayLinesPanel);
};

export default register;
