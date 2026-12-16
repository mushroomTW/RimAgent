# Combat, Cover, Armor & Enemy AI

Use `lookup_def` for weapon range/DPS/AP and armor ratings; use `raid-defense` and `defense-building` skills for operational checklists.

## Core mechanics & formulas

- **Armor penetration** (`ArmorUtility.ApplyArmor`):
  - `effectiveArmor = max(ArmorRating - ArmorPenetration, 0)`.
  - Roll `r` in `[0, 1)`: if `r < effectiveArmor * 0.5`, damage is **negated (0)**; if `r < effectiveArmor`, damage is **halved** and Sharp converts to **Blunt**; otherwise full damage.
  - Armor apparel takes **25%** of pre-mitigation damage as durability loss, so tattered armor breaks mid-fight.
  - Layers roll outer-to-inner; damage mitigated on an outer layer still rolls against inner layers only if not negated.
- **Cover rules**:
  - Only adjacent tiles (within 1 cell) facing the shooter provide cover; standing behind a wall and peeking around a corner gives 75% base cover (higher than sandbags/barricades at 55%).
  - Friendly fire cannot hit allies standing within **5 cells** of the shooter (use tight firing lines or 3-wide melee blocks with shooters right behind them).
  - Darkness does **not** reduce shooting accuracy in vanilla (it only slows movement and affects mood). Weather (rain/fog) reduces shooting accuracy.
- **Enemy AI archetypes**:
  - **Standard raiders**: Path toward an open route to powered turrets, colonists, or reachable furniture/crops. One open door or unblocked corridor funnels them into a killbox.
  - **Sappers**: Avoid turret lines of sight and dig through walls to reach beds/colonists; unpowered turrets do not deter them, powered turrets covering weak walls redirect them.
  - **Breachers**: Ignore turret avoidance and smash straight through walls (termites/breach axes) along a direct line. Must be met in the field, distracted with psycasts/animals, or slowed with layered fallback walls.
  - **Sieges**: Build mortars and sandbags before shelling; counter-battery fire, sniper harassment, or assaulting before setup forces them into a standard charge.

## Common traps

- **Closed perimeter doors break standard killbox pathing**: If no open path exists to a valid target (e.g., an unblocked chair/turret inside the killbox), standard raiders switch to bashing random walls.
- **Trees and chunks in front of your firing line** give enemies free cover; clear the kill zone.
- **Pawns cannot shoot over friendly shields (low-shield packs / mechanoid shields)** from outside, and grenades/explosives can bypass cover.

## Related pages

- **Raid Points & Colony Wealth** (how raid size is calculated)
- **Medical, Disease Immunity & Surgery** (post-battle bleeding and triage)
