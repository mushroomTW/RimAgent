# Orbit, Vacuum Exposure & Airtight Rooms

Use `lookup_def` for vacsuit/helmet `VacuumResistance` stats, hull walls, vac barriers, and oxygen pumps.

## Core mechanics & formulas

- **Airtight room requirements** (`VacuumUtility.IsRoomAirtight`):
  - A room on an orbital map is airtight **ONLY if ALL three conditions hold**:
    1. **Zero unroofed tiles** (`OpenRoofCount == 0`) and does not touch the map edge.
    2. **Every single floor tile inside the room has a `Substructure` foundation** (`terrainDef.IsSubstructure`)—missing even one tile vents the entire room to vacuum!
    3. **Every border wall/door** separating the room from vacuum is **`IsAirtight`** (ship hull walls, vac barriers, airtight doors) and does not exchange vacuum (standard vents and unsealed walls/doors leak vacuum).
  - Place **Oxygen Pumps** inside airtight rooms to maintain breathable atmosphere; rooms depressurize rapidly if a hull wall is breached in combat.
- **Vacuum exposure** (`HediffComp_VacuumExposure` & `VacuumUtility`):
  - Triggers whenever a pawn stands in **`vacuum >= 0.5`** with **`VacuumResistance < 1.0` (100%)**.
  - Exposure severity rises at **`0.02 * vacuum * (1 - VacuumResistance)`** per interval, quickly causing suffocation, vacuum burns, and death.
  - Full protection requires **`100%` `VacuumResistance`** (e.g., Vacsuit + Vacsuit Helmet, Recon/Marine/Cataphract/Prestige power armor with sealed helmet, or vacuum-immune mechs).
- **Orbital environment rules**:
  - Space is brutally cold (`-75°C` to `-100°C` outdoors) and airless; non-airtight heaters cannot warm vacuum, and outdoor solar/wind rules differ (wind turbines do not work in vacuum; solar/chemfuel/gravcore power cells do).
  - Orbital combat raids can breach hull walls—keep repair materials, spare vac barriers, and sealed airlocks between ship compartments.

## Common traps

- **Flying to Orbit with standard stone/wood walls or a single unsealed vent**: The room fails `IsRoomAirtight`, immediately exposing unsuited colonists to vacuum and extreme cold.
- **Putting a single room for the whole ship**: One breach depressurizes the entire gravship; compartmentalize living quarters, bridge, and power with **airtight interior doors / vac barriers**.
- **Forgetting helmets on power-armored fighters**: Armor without a sealed helmet leaves `VacuumResistance < 100%`, causing vacuum exposure during orbital EVA.

## Related pages

- **Gravships: Substructure, Fuel, Launch & Anchors** (building substructure and preparing the gravship)
- **Landmarks, New Biomes & Gravcore Progression** (orbital sites and mechhive progression)
