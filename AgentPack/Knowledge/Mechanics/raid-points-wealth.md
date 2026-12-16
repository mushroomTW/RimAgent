# Raid Points & Colony Wealth

Use `get_colony_overview` for current wealth and `lookup_def` for specific pawn combat power.

## Core mechanics & formulas

- **Threat points** (`StorytellerUtility.DefaultThreatPointsNow`): `((PointsPerWealth + PawnPoints) * RandomFactor) * Adaptation * ThreatScale * DaysPassedFactor`, clamped to `[GlobalMin, 10,000]`.
- **Wealth weighting** (`PlayerWealthForStoryteller`):
  - Items on the map (including unhauled loot, corpses' gear, and silver): **100%** market value.
  - Player buildings and constructed floors: **50%** of `MarketValueIgnoreHp` (damaged walls still count at full value).
  - Colonists and animals: **100%** market value; slaves count at **75%**; quest lodgers count at **0%**.
  - Pocket maps (e.g., Pit Gates, bunkers) roll their wealth into their source map.
- **Pawn points**:
  - Free colonists add points scaled by colony wealth; slaves count at **0.75x**; colonists in cryptosleep caskets count at **0.3x**.
  - Injured pawns scale down via `Lerp(1, SummaryHealthPercent, 0.65)`.
  - Release-trainable non-downed colony animals add `0.08 * combatPower` (`* 0.7` on caravans).
  - Colony mechs (Biotech) and subhumans/ghouls (Anomaly) add `combatPower` scaled by wealth curves; Biotech children scale down by age.
- **Adaptation factor**: Rises slowly over days without colonists downed or killed, increasing raid points; drops sharply when a colonist is downed or dies.

## Common traps

- **Unhauled raid loot spikes the next raid**: Even items outside stockpiles count toward map item wealth. Burn, smelt, gift, or sell excess weapons/apparel you do not use.
- **Smooth stone floors and luxury tiles inflate building wealth** faster than raw concrete or dirt; prioritize defenses before decorating early.
- **Buying wealth that does not fight** (art, gold, excess food) raises raid points without raising combat power. Convert surplus wealth into armor, weapons, bionics, or ally goodwill gifts.
- **Quest lodgers** do not add wealth or pawn points, so hosting them is raid-point neutral.

## Related pages

- **Combat, Cover, Armor & Enemy AI** (turning combat power into efficient defense)
- **Mood, Expectations & Mental Breaks** (how wealth raises expectation tiers)
- **Caravans, World Travel & Trade** (gifting surplus wealth for ally goodwill)
