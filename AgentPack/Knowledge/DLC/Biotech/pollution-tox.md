# Pollution, Toxic Buildup & Tox Hazards

Use `lookup_def` for toxifier generators, pollution pumps, gas masks, and detoxifier implants.

## Core mechanics & formulas

- **Three distinct tox mechanics**:
  - **Polluted terrain**: Created by dissolved wastepacks, toxifier generators, or polluted world tiles. Causes steady **Toxic Buildup** on non-immune pawns walking/living on it, kills normal crops (only **Toxipotato** and **Psychoid** grow on polluted soil), and attracts **Wastepack Infestations**.
  - **Tox gas**: Released by tox grenades, tox IEDs, tox packs, or dissolving wastepacks. Causes rapid **Toxic Buildup**, **eye/lung irritation** (major sight/breathing penalties), and **rot stink** risk if corpses decay.
  - **Toxic fallout** (weather event): Affects any pawn outdoors/unroofed; roofed walkways completely prevent it.
- **Protection & immunity**:
  - **Gas mask / Face mask + Detoxifier Lungs** stack `ToxicEnvironmentResistance` (against polluted terrain and tox gas), while **Detoxifier Kidneys** or **Total Antitoxic Lungs / Tox Immunity gene** grant full immunity to toxic buildup.
  - **Mechs and Wasters** are completely immune to pollution and tox gas (Wasters actually gain a **Pollution Stimulus** mood/speed buff on polluted tiles).
- **Cleanup & infestations**:
  - **Pollution Pumps** slowly absorb nearby polluted tiles back into **toxic wastepacks** (which must still be frozen or atomized).
  - **Wastepack Infestation**: Triggered when wastepacks dissolve on the map (or when pollution spreads near uncleaned packs), spawning hostile **Cocoon** insects—do not let large stacks dissolve inside your base.

## Common traps

- **Using Toxifier Generators without a Pollution Pump or freezer plan**: Each generator pollutes surrounding tiles continuously; place them far from farmland/living quarters or pair with pumps.
- **Assuming Toxic Environment Resistance stops Toxic Fallout**: Fallout checks `ToxicResistance` (from genes/kidneys), whereas polluted terrain and tox gas check `ToxicEnvironmentResistance` (gas masks/detoxifier lungs).
- **Planting rice/corn on partially polluted soil**: Plants die as soon as their tile becomes polluted; clear pollution first or switch to toxipotatoes.

## Related pages

- **Mechanitors, Mechs & Wastepacks** (freezing and atomizing wastepacks)
- **Genetics, Xenotypes & Sanguophages** (Waster and antitoxic genes)
