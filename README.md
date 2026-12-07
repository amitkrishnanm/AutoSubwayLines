# Auto Subway Lines

[![Paradox Mods](https://img.shields.io/badge/Paradox%20Mods-171024-blue.svg)](https://mods.paradoxplaza.com/mods/171024/Windows)
[![Cities: Skylines II](https://img.shields.io/badge/Cities:%20Skylines%20II-Mod-orange.svg)](https://www.paradoxinteractive.com/games/cities-skylines-ii)
[![Version](https://img.shields.io/badge/Version-1.0.1-green.svg)](https://mods.paradoxplaza.com/mods/171024/Windows)
[![License: All Rights Reserved](https://img.shields.io/badge/License-All%20Rights%20Reserved-red.svg)](LICENSE.md)
[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-kl09joker-yellow.svg)](https://buymeacoffee.com/kl09joker)

**[Available on Paradox Mods](https://mods.paradoxplaza.com/mods/171024/Windows)** · **[Paradox Forum Discussion](https://forum.paradoxplaza.com/forum/threads/auto-subway-lines.1954095/)** · **[Buy Me a Coffee](https://buymeacoffee.com/kl09joker)**

**Auto Subway Lines** scans your city's existing Subway Yards, Subway Stations, and underground/surface/elevated subway tracks — then automatically designs, previews above ground in 3D, and builds functional metro lines.

---

## How to Use

1. Place **Underground Subway Stations** and at least one **Subway Yard** (`TransportType.Subway` depot).
2. Open the **Universal Mod Menu** icon in-game and select **Auto Subway Lines**.
3. Use the **Tracks** tab to preview and build smooth **underground-only** tunnel connections between your underground stations (with automatic vertical grade separation where crossings occur). **Manually connect your Subway Yard** to the underground network.
4. Switch to the **Lines** tab, choose **All City** or a specific **District** scope, review **Subway Network Health** diagnostics, and click **Calculate Subway Plan**.
5. Hover proposed lines or stations to view the **surface-projected 3D preview**, toggle individual lines/stops or try **New Plan** variants, customize fleet models/ticket prices under **Settings**, and click **Build Selected**.

---

## Features

- **Automatic Underground Station Track Builder**:
  - Builds underground-only double-track tunnel corridors and closed rings between **Underground Subway Stations** using G1 Dubins curves (`R >= 110m`) and smooth acute mainline switches.
  - Minimizes crossings during routing and automatically grade-separates any remaining XZ tunnel intersections (~`12.5m` vertical dive-under separation).
  - Keeps **Subway Yard** and surface/elevated track connections manual for clean player control.
- **Station-to-Station Metro Routing**:
  - Automatically forms closed circular **Loop** lines, out-and-back **Corridor** lines, and optional **Hub Express** routes between multi-platform stations and intermodal hubs.
  - Builds a directed `TrackTypes.Subway` lane graph (`TrackLane` + `ConnectionLane`), handling underground tunnels, surface/elevated tracks, crossovers, switches, and `Twoway` terminal station reversals.
  - Avoids duplicate consecutive visits to different platforms of the same station complex.
- **Track & Platform Diagnostics**:
  - **Disconnected Metro Networks**: Flags track/station islands missing a connection to any Subway Yard.
  - **Unreachable Stations**: Highlights stations on a depot-connected network whose platforms cannot complete a round trip (e.g., missing crossovers, loops, or direction connections).
  - **Dead-End Double-Track Stubs**: Flags double-track stubs unable to reverse.
- **Above-Ground 3D Preview**:
  - Uses surface-projected `OverlayRenderSystem` curves and station rings so underground metro plans and warning rings remain clearly visible from normal overhead camera view.
- **District Scoping & Fleet Customization**:
  - Scope line planning and bulk fleet/fare updates to any city **District** or run citywide.
  - Select discovered `TrackTypes.Subway` train models, set default or bulk ticket prices, repair failed line pathfinding (**Repair Broken Subway Lines**), or remove all subway lines cleanly while keeping stations, platforms, tracks, and yards intact.

---

## Development

### UI Development
```bash
cd ui
npm install
npm run build   # compile once
npm run dev     # watch mode
```

### C# Build
```bash
dotnet build -c Release   # compiles, runs UI build, and deploys to local CS2 Mods folder
```

---

## Localization

UI, Mod Settings, and status strings are loaded from embedded JSON files under `locales/<locale>.json` (`locales/en-US.json` is the English source).

- Supported Cities: Skylines II locales: `en-US`, `de-DE`, `es-ES`, `fr-FR`, `it-IT`, `ja-JP`, `ko-KR`, `pl-PL`, `pt-BR`, `ru-RU`, `zh-HANS`, `zh-HANT`.
- Keep `{0}`, `{1}`… formatting placeholders intact when adding translations.

---

## License

This project is **All Rights Reserved** (free for players & monetized gameplay videos/livestreams and GitHub contributions; no reselling, paywalling, redistribution, or patent grant). See [LICENSE.md](LICENSE.md) for details.
