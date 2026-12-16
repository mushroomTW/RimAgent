# Gravships: Substructure, Fuel, Launch & Anchors

Use `lookup_def` for exact gravship part dimensions, thruster range stats, and fuel tank capacities. See the `endgame` skill (mechhive ending) for the launch UI flow (`use_gizmo` / `list_pending_choices`).

## Core mechanics & formulas

- **Grav Engine & Substructure** (`Building_GravEngine`):
  - Everything built on **connected Substructure tiles** within the engine's valid grav-field radius flies with the ship; anything off substructure is left behind.
  - Expand the buildable footprint with **Grav Field Extenders** (linked to the grav engine). Check `list_gizmos` on the engine/pilot console to see missing required components or exceeded substructure count.
- **Range & Chemfuel**:
  - `MaxLaunchDistance` is the engine's `GravshipRange` stat (increased by linked **Small/Large Thrusters**).
  - Fuel cost is **`10` chemfuel per world tile** (`BaseFuelPerTile = 10f`), drawn from linked **Chemfuel Tanks**.
- **Launch ritual & cooldown**:
  - Launching runs a **Pilot Console** ritual with a pilot (and optional copilot); launch quality drives the engine's **post-launch cooldown** (`GravshipUtility.LaunchCooldownFromQuality`).
  - Poor launch/landing outcomes can trigger mishaps such as **Overheated Grav Engine** (adds **2–4 extra days** of cooldown, `120,000–240,000` ticks) or component damage—assign your highest-skill pilot and keep the console maintained.
- **Grav Anchor vs abandoning the departure map**:
  - Launching **destroys/abandons the departure map permanently** unless you have built a **Grav Anchor** on that tile (which preserves the home base while the gravship travels).
  - Before launching without a Grav Anchor, board every colonist, animal, mech, and stockpile you want to keep onto substructure.

## Common traps

- **Launching without a Grav Anchor while leaving colonists/supplies off-substructure**: Everything outside substructure is permanently lost when the map is abandoned.
- **Running out of chemfuel in orbit or a barren landmark**: Always carry reserve chemfuel (or a biofuel refinery + organics/boomalopes) so you are never stranded off-world.
- **Ignoring thruster exhaust clearance / missing components**: Check pilot console gizmo status before planning a flight; missing tanks, thrusters, or unlinked extenders block launch.

## Related pages

- **Orbit, Vacuum Exposure & Airtight Rooms** (making your gravship airtight before flying to orbit)
- **Landmarks, New Biomes & Gravcore Progression** (gravcore quest chain and landmark targets)
