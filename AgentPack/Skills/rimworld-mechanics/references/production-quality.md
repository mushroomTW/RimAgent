# Production, Crafting Quality & Spoilage

Use `lookup_def` for specific recipe ingredients, skill requirements, and work amounts.

## Core mechanics & formulas

- **Crafting quality** (`QualityUtility.GenerateQualityCreatedByPawn`):
  - Rolls an asymmetric Gaussian centered on a skill-based mean (`0.7` at skill 0 up to `4.2` at skill 20), clamped to `[Awful (0), Masterwork (5)]`.
  - If the roll hits Masterwork (5), there is a **50% chance to re-roll**, making natural Masterworks rare even at skill 20.
  - **Legendary (6)** cannot roll naturally from skill alone; it requires **Inspired Creativity (+2 tiers)** or an Ideology **Production Specialist (+1 tier)**.
  - Mechs craft at a fixed skill level (normal quality ceiling).
- **Work speed multipliers**:
  - Combines pawn **Manipulation**, **Sight**, relevant **Skill**, plus bench factors: **Bad temperature** (`< 10°C` or `> 35°C`, `0.7x`), **Outdoors/Unroofed** (`0.8x`), **Darkness** (`0.8x`), and **Tool Cabinets** (`+6%` each, max **2** linked per bench).
- **Throughput optimization**:
  - Set bill output to **"Drop on floor"** so skilled crafters/cooks never walk to stockpiles (haulers move products instead).
  - Place **critical-priority 1–2 tile shelves** directly adjacent to the bench interaction cell and tighten the bill ingredient search radius so pawns grab inputs without walking.
- **Spoilage & deterioration**:
  - Perishables spoil at `> 0°C` (refrigerated `< 10°C` slows spoilage; frozen `<= 0°C` stops it completely).
  - Unroofed items deteriorate outdoors (accelerated by rain); roofed items on shelves never deteriorate and hold 3 stacks per cell.

## Common traps

- **Building > 2 tool cabinets** for one workbench wastes steel and space; only 2 link at once.
- **Letting low-skill pawns fulfill weapon/armor/furniture bills**: Set a minimum skill range on bills so trainees only make low-stakes items (stone blocks, smokeleaf, basic clothes) while top crafters make gear.
- **Wasting Inspired Creativity** on a small bill: Immediately queue high-value gear (cataphract armor, charge rifle, royal bed) before the crafter finishes any trivial item.

## Related pages

- `references/temperature-rooms.md` (preventing temperature/light/cleanliness bench penalties)
- `references/raid-points-wealth.md` (quality gear raises wealth—craft what improves survival)
