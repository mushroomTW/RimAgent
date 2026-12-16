# Temperature, Insulation & Rooms

Use `lookup_def` for cooler/heater power draw and floor cleanliness stats.

## Core mechanics & formulas

- **Thermal insulation** (`GenTemperature`):
  - A **2-tile thick wall** sharply reduces heat conduction between rooms or outdoors; **3+ tiles gives zero additional insulation** over 2 tiles.
  - **Airlocks** (two doors separated by a 1–2 tile vestibule) cut temperature loss when pawns enter freezers. Autodoors minimize open time.
  - **Roofing**: Missing even 1 roof tile lets a room equalize slowly with outdoors; if **>= 25%** of tiles are unroofed, the room is treated as Outdoors (cannot be cooled/heated).
  - **Cooler exhaust**: Must vent outdoors or into an **unroofed 1-tile chimney** (note: an unroofed 1-tile room still vents heat safely and blocks raiders). Venting into a roofed room superheats it and stalls the cooler.
- **Room impressiveness** (`RoomStatWorker_Impressiveness.GetScore`):
  - Combines 4 factors: **Wealth** (`/1500`), **Beauty** (`/3`), **Space** (`/125`), and **Cleanliness** (`1 + min(Cleanliness, 0) / 2.5`).
  - Score is `65% average + 35% minimum` of the 4 factors, then hard-capped by Space (`spaceFactor * 5`, lerped 75% down).
  - **Positive cleanliness does NOT boost impressiveness** above neutral; only dirt/blood/filth drags it down.
  - One weak factor (e.g., tiny room or dirty floor) drags down the entire room score even with expensive statues.
- **Room-type multipliers**:
  - **Kitchen**: Cleanliness below `-2.0` triggers rising food poisoning chance; keep butcher tables out of the kitchen (butcher tables have innate `-15` cleanliness and create blood).
  - **Hospital & Research**: Positive cleanliness directly boosts tend/surgery outcomes and research speed (sterile tiles pay off here, not in bedrooms).
- **Workbench environmental penalties**:
  - Bad temperature (`< 10°C` or `> 35°C`), outdoors/unroofed, or darkness (`< 30%` light) each apply multiplicative work-speed penalties (`0.7x–0.8x`).

## Common traps

- **Setting all coolers to the same temperature** wastes full power; stagger freezer coolers (e.g., `-5°C`, `-7°C`, `-9°C`) so extras stay in low-power standby until heatwaves or heavy foot traffic.
- **Combining dining + rec room** is efficient (one high-impressiveness room grants both mood buffs), whereas **bedrooms** must not share beds with non-lovers (otherwise they become barracks with lower mood bonuses).
- **Open vents equalize temperature** between rooms without needing extra heaters/coolers, but avoid venting a freezer to hallways.

## Related pages

- **Production, Crafting Quality & Spoilage** (how room temperature/light affect work speed)
- **Medical, Disease Immunity & Surgery** (hospital cleanliness and surgery/immunity)
- **Mood, Expectations & Mental Breaks** (room impressiveness mood buffs)
