# Traffic Tool Essentials

A comprehensive traffic management mod for Cities: Skylines II.

Customize traffic light phases, synchronize green waves, visualize real-time traffic flow, adjust pathfinding costs, manage transit depot zones, and monitor city-wide traffic statistics.

**Compatibility:** Version 1.6.*

## Latest Update: 3.2.1 "Thistle"

### New Features

- **Keyboard Shortcuts:** 8 configurable hotkeys for quick access to all major features. Freely assignable in mod options
- **Phase Lock:** Lock individual phases from self-adjusting optimization. Locked phases keep their manually set durations
- **Traffic Flow Badge:** Average traffic flow indicator in the Overview tab with green/amber/red color scale
- **Panel Transparency:** Independent TTE panel transparency slider in mod options

### Improvements

- **Self-Adjusting Phases:** Load-dependent phase budget and chain-traced vehicle counting (up to 200m, 4 segments)
- **Phase Editor:** Visual redesign with phase number badges, radio tile priority selection, chip statistics, new mode icons, smooth toggle animation, and hover effects throughout
- **Traffic Control Center:** Complete TTE icon family (Bus, Tram, Metro, Train, Ship, Car, Bicycle, Pedestrian and more), warm color palette, square progress bars
- **Settings Migration:** Automatic migration to a new file location. Existing values preserved, downgrade to 3.2.0 safe
- **Localization:** 384 missing translations added across 13 languages, including complete Simplified Chinese

### Bug Fixes

- **Green Wave:** Deadlock after editing phases (swap/delete). Existing corrupted saves are automatically healed on load
- **Crosswalks:** Pedestrian icons at mid-block crosswalks, tram crossings visible and configurable in phase editor
- **Phase Editor:** Sequential mode lost on Green Wave actions, self-adjusting ghost state after pattern change, priority tooltips corrected
- **Traffic Control Center:** Road condition formula fixed (showed 0% incorrectly), status tiles frozen in cities without transit, stale data on pause
- **Keyboard Shortcuts:** Hotkeys firing in main menu/dialogs/text fields, missing registration crash
- **Performance:** Two CSS class leak sources eliminated (progress bars and sliders)

## Features

### Phase Editor

- Create custom phases for any intersection
- Sequential or Priority mode
- Predefined templates (Split Phasing, Protected Centre Turn)
- Copy and Paste phases between intersections
- Priority options: track, public transport, pedestrians

### Self-Adjusting Phase Durations (Beta)

- Automatic optimization based on measured traffic demand
- Three modes: Coarse (steady), Standard (balanced), Precise (reactive)
- Lock individual phases to exclude them from automation
- Live status with calibration progress and adjustment history
- Slider values saved and restored on deactivation

### Green Wave Synchronization

- Group intersections for synchronized green waves
- Deterministic sync with custom offsets
- Live dashboard with color-coded indicators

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

### Simulation Settings

- Four pathfinding sliders (0-500%): crossings, U-turns, turning, lane changes
- Affects new routes city-wide
- Auto-detects Realistic PathFinding and Custom Vehicle Pathfind
- Available in mod options and in-game

### Traffic Control Center

- City-wide traffic overview dashboard
- Public transport and individual traffic statistics
- Per-intersection 24-hour traffic history
- Vehicle breakdown: cars, trucks, cargo, bicycles, service vehicles
- Transit operations with per-line statistics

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
