# Traffic Tool Essentials

A comprehensive traffic management mod for Cities: Skylines II.

Customize traffic light phases, synchronize green waves, control service vehicle dispatch, visualize real-time traffic flow, adjust pathfinding costs, manage transit depot zones, and monitor city-wide traffic statistics.

**Compatibility:** Version 1.6.*

## Latest Update: 3.3.0 "Vervain"

### New Features

- **Traffic Rules (Beta):** Control when service vehicles are dispatched. Four service types with Off, Adaptive and Manual modes. Vehicles are recalled during blocked hours. Per-savegame settings. Emergency services are never affected
- **Fleet Recommendation:** Demand bar showing how many vehicles the city needs compared to your fleet. Color coded, click tiles to open the corresponding build menu
- **Universal Mod Menu:** Option to move the mod button into the Universal Mod Menu
- **Redesigned Top Buttons compatibility:** Toolbar button inherits vanilla styling, so visual mods apply automatically
- **Hover tooltips:** Info banner and hover descriptions across all Traffic Operations Center tabs and the Traffic Rules panel
- **Mod conflict detection:** Detects mods with a shared codebase (TLE and its forks) and shows a warning

### Improvements

- Self-Adjusting Phase Durations graduated from Beta

### Bug Fixes

- **Green Wave:** Empty custom phase list caused signals to loop between off and reset. Saves heal automatically
- **Service vehicles:** Helicopter units no longer inflate ground vehicle counters
- **Depot Zones:** Dispatch timing edge case and zone cache reset after loading fixed

## Features

### Phase Editor

- Create custom phases for any intersection
- Sequential or Priority mode
- Predefined templates (Split Phasing, Protected Centre Turn)
- Copy and Paste phases between intersections
- Priority options: track, public transport, pedestrians

### Self-Adjusting Phase Durations

- Automatic optimization based on measured traffic demand
- Three modes: Coarse (steady), Standard (balanced), Precise (reactive)
- Lock individual phases to exclude them from automation
- Live status with calibration progress and adjustment history
- Slider values saved and restored on deactivation

### Green Wave Synchronization

- Group intersections for synchronized green waves
- Deterministic sync with +1 slot (67ms) precision and custom offsets
- Live dashboard with color-coded indicators and phase overlay map
- Standalone wave corridor visualization in Flow Rivers panel

### Traffic Rules (Beta)

- Control when service vehicles are dispatched
- Four service types: garbage, post, maintenance, police patrol
- Three modes each: Off, Adaptive (detects rush hours), Manual (custom time window)
- Vehicles are recalled to depots during blocked hours
- Rush progress bar, live countdown, configurable lead time
- Per-service 24-hour activity charts
- Settings stored per savegame, emergency services never affected

### Depot Zones

- Assign transit lines to custom depot areas
- Control which depot dispatches vehicles for each line
- Draw polygon zones on the map

### Traffic Flow Visualization

- Real-time traffic bands on every road
- Four color modes: Flow, Volume, Noise and Emissions, Through-Traffic
- Green Wave corridors with synchronized pulse waves
- Destination hotspot clusters
- Time-of-day slider for historical playback

### Traffic Control Center

- City-wide traffic overview dashboard
- Public transport and individual traffic statistics
- Fleet recommendation with service demand analysis
- Per-intersection 24-hour traffic history
- Vehicle breakdown: cars, trucks, cargo, bicycles, service vehicles
- Transit operations with per-line statistics
- Hover tooltips on all elements

### Simulation Settings

- **Extra Clear Time:** Extended yellow phase (0-5 extra seconds) for safer intersections
- Four pathfinding sliders (0-500%): crossings, U-turns, turning, lane changes
- Affects new routes city-wide
- Auto-detects Realistic PathFinding and Custom Vehicle Pathfind
- Available in mod options and in-game

### 15 Languages

DE, EN, FR, ES, IT, NL, PL, PT-BR, RU, JA, KO, ZH-Hans, ZH-Hant, ZH-HK, ZH-TW

## Planned Features

- Self-Adjusting Phases for Green Waves
- Multiple editing of junctions while in Green Wave
- Timetable function for public transport lines

## Acknowledgements

**Current Development:** ZessonsMOD in collaboration with Claude (Anthropic AI)

**Legacy code:** slyh (C2VMTLE)

**Translation Heroes (legacy code):** SuperYYT, RilkeXS, angel84326, Jord38, PsykotropyK, TheL0ki, Simanova86, Stefano, macoto-hino, karmel68, djotabr, Mellaway, Fabio Rodriguez

## Warning

This mod stores extra data in your saves. Uninstalling while using affected saves MAY prevent them from loading. User reports mostly confirm a safe uninstall.

## FAQ

### Why could it happen that I can't load my save after uninstalling?

The mod stores data directly on game entities using Unity ECS. When you uninstall, the game may not find the component type definitions anymore, causing the save to fail loading. This is standard behavior for any mod that stores gameplay data.

### Are save crashes related to TTE?

No. The serialization NRE (NullReferenceException in BinaryWriter.Write) is a confirmed ENGINE bug. The visual update in CS2 1.6.0 serializes large textures into saves, putting additional pressure on the allocator.

## Links

- **Paradox Mods:** [Traffic Tool Essentials](https://mods.paradoxplaza.com/mods/125342/Windows)
- **Forum:** [Paradox Forum Thread](https://forum.paradoxplaza.com/forum/threads/traffic-tool-essentials.1878676/)
- **Support:** [Buy Me a Coffee](https://buymeacoffee.com/zessons)
