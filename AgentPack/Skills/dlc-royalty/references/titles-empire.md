# Empire Titles, Throne Rooms & Permits

Use `lookup_def` for exact honor costs, throne room size/impressiveness thresholds, and permit definitions. See the `endgame` skill (royal ending) for the Royal Ascent ending sequence.

## Core mechanics & formulas

- **Conceited vs normal nobles**:
  - Normal colonists **never refuse work** regardless of title—they only take a mild mood penalty if throne room, bedroom, or apparel requirements are unmet.
  - Only **conceited** pawns (Greedy, Jealous, Abrasive traits, or certain royal backstories) refuse work types and demand specific food/apparel strictly.
- **Throne room rules**:
  - Must be fully enclosed, floored with qualifying fine/stone flooring, lit by required braziers/columns, and contain **no workbenches, beds, or disallowed buildings** (even a single stove or sleeping spot invalidates the entire throne room).
  - Multiple titled pawns can share one throne room if it holds enough thrones and meets the highest title's requirements.
- **Permits & cooldowns**:
  - Each title grants permit points; permits (trooper/janissary/cataphract squad, orbital strikes, shuttle, labor, resource drops) have a free cooldown (typically 40–60 days) and can be called early by spending **Honor**.
  - **Call transport shuttle** is one of the highest-utility permits for fast trade and emergency evac.
- **Royal Tribute Collector**:
  - Visits roughly twice per year; accepts **gold** (3 per honor) and **prisoners** (3 honor each) to grant Honor directly to the negotiating pawn.

## Common traps

- **Giving a title to a Greedy/Jealous/Abrasive pawn**: They become conceited and stop hauling, cleaning, and basic labor; give titles to normal pawns instead.
- **Accepting the Deserter quest blindly**: It turns the Shattered Empire permanently hostile (`-100`), locking out Imperial trade, permits, and Royal Ascent until you rebuild goodwill via gifts.
- **Forgetting to click the Bestowing Ceremony shuttle/bestower** or leaving the throne room dirty/invalid right before the ceremony causes the bestower to refuse.

## Related pages

- `references/psycasts-meditation.md` (psylinks gained from titles)
- `references/mech-clusters.md` (using Empire permits against hard clusters)
