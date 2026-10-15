# Traffic Tool Essentials

A comprehensive traffic management mod for Cities: Skylines II.

Customize traffic light phases, synchronize green waves, control service vehicle dispatch, visualize real-time traffic flow, adjust pathfinding costs, manage transit depot zones, and monitor city-wide traffic statistics.

**Compatibility:** Version 1.6.*

## Latest Update: 3.4.0 "Ivy"

A reliability release built on repeated audits of the backend: more than 420 individual changes, a rebuilt lane signal assignment, a depot zone overhaul and cleaner savegame handling. Savegames from 3.3.0 and older load fine.

### Bug Fixes

- **Custom Phase:** Intersections without phases (for example just added to a Green Wave) no longer lose their lights or stay red. Saves heal on load
- **Custom Phase:** Deleting the running phase no longer leaves the intersection signal-free or snaps it to red. It clears through yellow and restarts at phase 1
- **Custom Phase:** Editing a running phase no longer flips lanes from green straight to red. Leaving lanes pass yellow first, so cars close to the stop line no longer run a sudden red light
- Sequential and locked Dynamic Phase phases ran a few seconds longer than their configured minimum time. They now keep it
- Priority options of one phase no longer leak into the other phases of the same lane
- A corrupted pedestrian time multiplier could hold a phase on green forever. Now sanitized on load
- Road condition and traffic flow now work in cities without cars, trucks or taxis
- **Flow Rivers:** Seams on RoadBuilder roads use the real lane widths on both sides

### Green Wave

- Switching an intersection away from Custom Phase now removes it from its Green Wave group. Old leftover members heal on load
- Intersections with fewer than 2 phases can no longer become the group reference and block the whole wave
- Bulldozed intersections no longer leave phantom members

### Traffic Rules

- Maintenance vehicles no longer stay stuck on the road after a recall. The other services were not affected

### Depot Zones

- **Blocking now really spawns vehicles.** Before, the redirect never dispatched a vehicle
- **"Open for unassigned lines"** now works as described
- **Re-tasking guard:** vehicles in service can no longer bypass depot zones through vanilla re-assignment
- The zone vehicle card shows where vehicles are: on zone lines, returning, other
- Taxi depots no longer run into endless request create/delete loops

### Lane Signal Matching

- Phase assignments no longer disappear when roads are built nearby. A new optimal matcher (Hungarian algorithm) reassigns them within a 15 m rescue radius and keeps unmatched ones instead of deleting them
- No fixed size limits: large RoadBuilder intersections (8+ arms, 12+ lanes per road) are fully supported
- Unlink keeps the lane behavior, paste maps by edge identity, stale phase bits no longer reactivate

### Performance

- Faster priority and queue analysis, road condition via Burst job, depot zone dispatch no longer runs twice per frame, Green Wave data is written only when it changes

### Savegames and Data Safety

- Compatible with TTE 3.3.0 and older. **3.4.0 saves do NOT load in 3.3.x**, so make a backup before rolling back
- Switching between savegames no longer carries over Green Wave groups, service time windows, transit history or vehicle statistics from the previous save
- Corrupt values (NaN/Inf) are repaired on load, save components are length-prefixed for safer future updates

### Localization

- 152 text fixes in 15 languages: Russian options are Cyrillic again, 107 lost accents restored, Traffic Rules texts rewritten

The full technical changelog is in the [GitHub release notes](https://github.com/ZessonsDE/TrafficToolEssentials/releases).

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
