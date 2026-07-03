# Traffic Tool Essentials

A traffic management mod for Cities: Skylines II.

## Version 3.0.8 "Foxglove"

Performance, Traffic Control Center and save safety update.

### Performance
- Green Wave sync: O(E2) to O(E) optimization
- Debug logging off by default, 171 logging guards
- UI counters on simulation frames (FPS-independent)

### Traffic Control Center
- Fixed Overview and Individual Traffic tab updates
- Service vehicle fleet tiles (7 categories)
- Fleet capacity fix (building upgrade overcounting)
- Transit chart Y-axis = line capacity

### Save Safety
- Schema 5 with length-prefix (forward-compatible)
- SpeedEMA persists across save/load
- 6 float sanity checks, 14 serialization audit fixes

### Bug Fixes
- UISystem memory leak fix
- Non-destructive SyncGroup merge
- Dead code removal
