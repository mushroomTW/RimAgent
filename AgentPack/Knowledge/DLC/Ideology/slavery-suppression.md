# Slavery, Suppression & Rebellions

Use `lookup_def` for slave straps/collars and terror buildings (skullspikes, gibbet cages).

## Core mechanics & formulas

- **Slave rebellion MTB** (`SlaveRebellionUtility.InitiateSlaveRebellionMtbDaysHelper`):
  - Base MTB is **45 days**, divided by curves for **Moving capacity**, **Suppression %**, **total slave count** (more slaves = faster rebellions), and **Mood %**.
  - Critical multipliers that slash rebellion MTB:
    - **Access to weapons** (equipped or reachable in an unlocked room): **`/ 4.0`** (4x more frequent).
    - **Room touching map edge / unenclosed outdoors**: **`/ 1.7`**.
    - **Unattended by colonists on the map**: **`/ 20.0`** (almost guaranteed rebellion if all colonists leave on a caravan).
    - **Bliss Lobotomy** (Anomaly DLC): **`* 10.0`** (10x safer).
- **Suppression**:
  - Decays daily toward 0 unless wardens periodically intimidate the slave.
  - **Slave collar + slave body strap** completely halt passive suppression decay (keep both equipped).
  - **Terror** (from nearby skullspikes / gibbet cages, max 50%) also slows suppression decay.
- **Slaves vs colonists**:
  - Slaves count at **75%** for raid points and wealth, have **no recreation need**, a permanent **Slave Expectations** mood bonus, and do **not** require bedrooms matching noble/colonist expectations—but work at **85%** global work speed and cannot do Research, Art, Hunting, or Wardening.

## Common traps

- **Leaving a single melee weapon or bow in a stockpile the slave can walk to**: Even an unequipped weapon in an accessible room triggers the `4x` rebellion penalty; zone slaves out of armories and corpse/loot stockpiles.
- **Sending all colonists on a caravan while slaves stay home**: Triggers the `20x` unattended rebellion multiplier.
- **Allowing slaves outside the perimeter wall**: Touching the map edge triggers the `1.7x` escape/rebellion penalty; keep slave zones inside enclosed walls.

## Related pages

- **Ideology Conversion, Certainty & Roles** (ideoligion precepts for slavery approval)
