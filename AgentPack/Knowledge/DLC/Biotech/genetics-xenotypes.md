# Genetics, Xenotypes & Sanguophages

Use `lookup_def` for individual gene complexity, metabolism values, and archite costs.

## Core mechanics & formulas

- **Metabolic efficiency & food consumption** (`GeneTuning`):
  - Allowed xenogerm metabolism range is **`-5` to `+5`** (cannot assemble below `-5`).
  - Food consumption multiplier scales from **`2.25x` at `-5`** → **`1.0x` at `0`** → **`0.5x` at `+5`**.
  - Pair strong positive genes with cheap negative genes (e.g., `Awful` skills the pawn never uses, or mild dependencies you can supply) to keep metabolism near `0` to `+5`.
- **Complexity & archites**:
  - A gene assembler has **BaseMaxComplexity = `6`**; link **Gene Processors** to raise max complexity.
  - **Archite genes** (e.g., Deathless, Ageless, Scarless) require **Archite Capsules** (bought from traders/quests, not craftable) and have zero metabolism cost.
- **Germline vs xenogenes**:
  - **Germline (endogenes)** are inherited by children; **xenogenes** are implanted via xenogerm and are **not inherited**.
  - Implanting a new xenogerm **overwrites all existing xenogenes** on the pawn (it does not merge) and causes a ~2-day **xenogerm implantation coma**.
- **Gene extraction & chemical dependencies** (`GeneTuning`):
  - Extracting genes puts the donor in **`Genes regrowing` for 12–20 days**; extracting again before regrowth finishes **kills the pawn**.
  - Chemical dependency genes (e.g., Psychite, Go-juice) cause **Deficiency at 5 days**, **Coma at 30 days**, and **Death at 60 days** without the drug—keep a steady drug bill running.
- **Sanguophages**:
  - Require **Hemogen** (bloodfeed from prisoners/bloodbags) and periodic **Deathrest** (casket + deathrest buildings grant permanent capacity buffs).
  - **Fire vulnerability (`Pyrophobia` + extra fire damage)** is their biggest combat weakness—keep Firefoam packs/poppers nearby.

## Common traps

- **Implanting a small custom xenogerm onto a Sanguophage or Hussar**: Overwrites their entire existing xenogene set!
- **Double-extracting a colonist before `Genes regrowing` expires**: Instant lethal error.
- **Ignoring a chemical dependency**: Especially on Hussars (Go-juice) or Wasters (Psychite)—always verify drug supply before recruiting.

## Related pages

- **Children, Growth Tiers & Growth Vats** (germline gene inheritance in children)
- **Pollution, Toxic Buildup & Tox Hazards** (tox-immunity genes for polluted biomes)
