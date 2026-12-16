# Psycasts, Neural Heat & Meditation

Use `lookup_def` for individual psycast costs, ranges, and psylink level requirements.

## Core mechanics & formulas

- **Two separate resources**:
  - **Neural heat**: Short-term combat cap (`Pawn_PsychicEntropyTracker`); dissipates rapidly over seconds. Crossing the limit without turning on neural heat limiter causes psychic breakdown; heat can be dumped via **Neural Heat Dump** onto a willing ally/prisoner.
  - **Psyfocus**: Long-term fuel (`0–100%`) refilled by **Meditation** (schedule `Meditate` hours and set desired psyfocus target). Higher psyfocus bands (`<25%`, `25–50%`, `>50%`) have steeper daily passive decay rates (`PsyfocusFallPerDay`), so do not park desired psyfocus at 100% unless preparing for a fight.
- **Psychic sensitivity**:
  - Scales **neural heat limit**, **heat recovery**, and **duration/effectiveness** of many psycasts (e.g., Skip range is fixed, while Berserk/Invisibility/Stun durations scale with target and caster sensitivity).
  - Eltex gear and psychic harmonizers/sensitizers raise sensitivity; **Psychically Deaf** pawns cannot cast psycasts and are immune to enemy psychic drones and casts.
- **Meditation focus types**:
  - **Natural** (tribal backstory only): Meditating at an **Anima Tree** grows Anima Grass (`20` grass = 1 free psylink level via linking ritual—no Empire title needed). Keep artificial buildings outside the Anima tree's radius or meditation speed and grass growth drop sharply.
  - **Dignified** (titled pawns): Throne room; scales with room impressiveness.
  - **Artistic / Morbid / Minimal / Flame**: Sculptures, graves/sarcophagi, blank walls, or torches/braziers depending on pawn backstory/traits.

## Common traps

- **Building walls or power conduits near the Anima Tree**: Artificial structures inside its exclusion radius create a heavy meditation penalty (`Anima Scream` also debuffs mood if the tree is cut).
- **Leaving desired psyfocus at 50%+ on a pawn with no `Meditate` schedule**: They spend excessive work time meditating to fight high-band psyfocus decay.
- **Ignoring Skip and Berserk Pulse**: Skip (level 4) and Berserk Pulse (level 6) bypass enemy armor and break sieges/centipedes more reliably than raw firepower.

## Related pages

- **Empire Titles, Throne Rooms & Permits** (gaining psylinks through Empire titles)
- **Mechanoid Clusters** (using Skip, Smokepop, and Berserk against clusters)
