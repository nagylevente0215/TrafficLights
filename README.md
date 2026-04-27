# Traffic Tool Essentials

A comprehensive traffic management mod for Cities: Skylines II.

## Version 3.0.3 "Snowdrop" - Green Wave Hotfix

Critical Green Wave fixes for system ordering, phase deadlocks, and sync robustness.

### Critical Fixes
- Fixed system ordering race condition causing unpredictable sync behavior (Heisenbug)
- Fixed infinite pedestrian phase (deadlock in sequential mode)
- Fixed red blinking intersections with single active sync member
- Fixed stale ECS data reads (GetComponentLookup pattern)

### Robustness
- Fixed premature safety timeout after resync
- Fixed desync with different phase counts (direct copy safety)
- Fixed stale resyncs surviving savegame switches
- Timer cleanup on all resync paths

## Features

### Traffic Control Center
- City-wide traffic overview dashboard
- Vehicle statistics: cars, trucks, cargo, bicycles, service vehicles
- Trend graphs with sparkline visualizations
- Transit Operations with per-line statistics
- Depot Zones for custom transit line assignments

### Phase Editor
- Create custom traffic light phases for any intersection
- Sequential Mode - Traffic lights cycle through phases in order
- Copy and Paste - Transfer phases between intersections

### Green Wave
- Synchronize multiple intersections along a corridor
- Per-intersection offset configuration
- Real-time Dashboard with sync status

### Traffic Overview
- 24-hour traffic history graphs
- Real vehicle counting
- Data persists across saves

## Installation

Subscribe on [Paradox Mods](https://mods.paradoxplaza.com/mods/125342/Windows)

## Credits

**Current Maintainer:** ZessonsMOD with Claude (Anthropic AI)

**Original Authors:** C2VMTLE, slyh

## Links

- [Paradox Mods](https://mods.paradoxplaza.com/mods/125342/Windows)
- [Forum](https://forum.paradoxplaza.com/forum/threads/traffic-tool-essentials.1878676/)
- [Buy Me a Coffee](https://buymeacoffee.com/zessons)
