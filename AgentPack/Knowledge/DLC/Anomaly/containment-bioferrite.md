# Containment Strength & Bioferrite Farming

Use `lookup_def` for exact wall HP, security door HP, and harvester/inhibitor stats.

## Core mechanics & formulas

- **Containment strength formula** (`StatWorker_ContainmentStrength`):
  - `Total = (Lighting + WallHP + DoorHP + Floor + OtherPlatformsOffset + GlobalOffset + RoofPenalty) * HolderFactor`.
  - **Average Wall HP**: Steepest curve from `0 -> 0` up to **`1,000 HP -> +100`** (then tapers to `10,000 HP -> +150`). Upgrade **every** wall tile—a single weak wooden wall drags down the room's average HP. Plasteel, uranium, bioferrite, or granite walls pay off strongly.
  - **Door HP**: `AverageDoorHP / 5`. Use a single **Security Door** (plasteel/uranium); **holding any door open (`doorBreach`) nullifies the door bonus**.
  - **Lighting**: `AverageGroundGlow * 10` (up to **+10** in a well-lit room).
  - **Roofing**: Missing even **1 roof tile** applies a flat **`-30`** penalty; rooms touching the map edge get **0** containment.
  - **Multiple holding platforms**: Each extra holding platform in the same room applies a **`0.9x` compounding penalty**—put high-threat entities in **individual 1-platform cells**.
  - **Cold containment bonus**: Freezing cells (`< 0°C`) add extra containment strength for cold-sensitive entities.
- **Attachments & trade-offs**:
  - **Electric Inhibitor** and **Shard Inhibitor** boost containment strength (requiring power/shards).
  - **Bioferrite Harvester** extracts bioferrite continuously (great passive income) with a small containment penalty.
  - **Electroharvester** generates 400W power per entity **but reduces containment strength and periodically hurts the entity**—never attach to volatile/hard-to-contain entities.
- **Escape MTB**: Scales from `ContainmentStrength - EntityMinimumContainmentStrength`. Keep strength well above the entity's minimum; downed/crippled entities (e.g., missing legs on Toughspikes/Fingerspikes) are dramatically easier to hold.

## Common traps

- **Packing 4+ holding platforms into one big room**: The `0.9x` per-platform multiplier tanks containment and causes chain breakouts when one entity escapes.
- **Leaving a vent or wooden door on a containment cell**: Vents and weak doors ruin average wall/door HP.
- **Ignoring power outages**: Electric inhibitors and lights drop offline during solar flares—build enough passive wall/door/floor strength to survive a flare without instant breakouts.

## Related pages

- **Void Monolith & Dark Research** (why you contain entities for dark research)
- **Anomaly Entity Counters & Hidden Rules** (which entities are safe vs dangerous to contain)
