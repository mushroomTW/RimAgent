# Medical, Disease Immunity & Surgery

Use `lookup_def` for specific disease lethality/progression and medicine potency; use `medical-triage` skill for emergency order of operations.

## Core mechanics & formulas

- **Base tend quality** (`TendUtility.CalculateBaseTendQuality`):
  - `base = doctor.MedicalTendQuality * medicinePotency + bed.MedicalTendQualityOffset`, multiplied by **0.7x** if self-tending, clamped to `[0, medicineQualityMax]`.
  - No medicine uses `potency = 0.30` and `max = 0.70` (70%).
  - Final tend quality adds random variance around base; higher tend quality slows disease severity gain per day.
- **Disease vs immunity race** (`ImmunityRecord.ImmunityChangePerTick`):
  - Every disease instance gets a **fixed hidden multiplier between `0.8x` and `1.2x`** on immunity gain speed—two identical colonists can win or lose the same plague.
  - Immunity gain speed scales with: **bed rest** (hospital bed + vitals monitor), **blood filtration** (damaged kidneys/liver slow immunity sharply), **hunger** (starving slows immunity), and **age** (older pawns gain immunity slower).
  - Immunity must reach **100%** before disease severity reaches **100%**.
- **Surgery success chance**:
  - Multiplies surgeon `MedicalSurgerySuccessChance`, bed offset, room cleanliness factor, lighting (darkness penalizes), and medicine potency.
  - **Hard cap at 98%** (there is always at least a **2% failure chance** on any surgery—never perform non-essential surgeries on critical pawns without a backup plan or glitterworld/high-skill doctor).
- **Bleeding**:
  - Check hours-to-death on health summary; tending any wound immediately stops its bleeding regardless of tend quality. Prioritize stopping lethal bleeding without medicine over waiting to haul medicine if death is under ~3 hours.

## Common traps

- **Using herbal medicine on high-risk plague/infection in elderly or kidney-damaged pawns**: The `0.8x` hidden immunity roll can kill them even with bed rest; escalate to industrial/glitterworld medicine early.
- **Operating in the dark or a bloody room**: Clean the hospital and ensure a lamp is powered before starting bionic or organ surgeries.
- **Forgetting self-tend's 0.7x penalty**: Only enable self-tend for isolated pawns or solo starts; disable once a real doctor is available.

## Related pages

- **Temperature, Insulation & Rooms** (hospital cleanliness and sterile tiles)
- **Combat, Cover, Armor & Enemy AI** (preventing lethal injuries)
