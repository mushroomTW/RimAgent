# Landmarks, New Biomes & Gravcore Progression

Use `lookup_def` for specific Odyssey terrain/building/quest defs, `list_quests` for active gravcore leads, and `list_world_objects` for orbital/landmark tiles.

## Core mechanics & formulas

- **Gravcore quest progression**:
  - Inspecting the initial **Grav Engine** unlocks Basic Gravtech and starts the gravcore quest chain.
  - Completing **Gravcore quests** (raiding ancient sites, orbital platforms, or guarded landmarks) yields **Gravcores** needed to build **Grav Field Extenders**, **Gravcore Power Cells**, and **Signal Jammers** (`AdvancedGravtech`).
  - After completing several gravcore quests, the **Orbital Mechhive** (`Orbit:N` tile) unlocks—note that approaching it may require a **Signal Jammer** mounted on the gravship (the tile picker reports this if missing), and mechhive raids escalate until the hive is destroyed (see the `endgame` skill, mechhive ending).
- **Landmarks & orbital sites**:
  - World map landmarks (abandoned complexes, orbital platforms, asteroid sites, ancient bunkers) offer concentrated rare loot (plasteel, components, gravcores, vac-tech) with localized hazards and defenders.
  - **Orbital tiles** appear on the Orbit layer (`Orbit:<id>` in `list_world_objects`) and require a gravship with sufficient range, fuel, and vacuum protection (**Orbit, Vacuum Exposure & Airtight Rooms**).
- **Mobile colony logistics**:
  - A nomadic gravship colony trades fixed base size for resource mobility: mine/scavenge a landmark tile completely, keep food/chemfuel/medicine stocked on substructure, then jump to a fresh tile before local raids outscale your ship's compact defenses.
  - If you want both a permanent base and a raiding/scouting gravship, prioritize building a **Grav Anchor** at home before launching.

## Common traps

- **Flying to an orbital landmark before checking `VacuumResistance` and oxygen**: Even a short loot run kills unsuited pawns.
- **Over-expanding substructure before securing Gravcores**: Keep ship layouts compact early (shared dining/rec/barracks, shelves for dense storage) until you earn Grav Field Extenders.
- **Delaying the Mechhive indefinitely once unlocked**: Periodic mechhive pressure continues until you assault and neutralize the Cerebrex core.

## Related pages

- **Gravships: Substructure, Fuel, Launch & Anchors** (fuel, range, launch cooldowns, and grav anchors)
- **Orbit, Vacuum Exposure & Airtight Rooms** (airtight rooms and vacsuits for orbital sites)
