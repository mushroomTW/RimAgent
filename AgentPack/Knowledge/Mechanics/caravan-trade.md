# Caravans, World Travel & Trade

Use `lookup_def` for animal carry capacity and item base market value.

## Core mechanics & formulas

- **Caravan speed & rest**:
  - Movement speed is bottlenecked by the **slowest pawn/animal** (injured or elderly pawns drag the whole caravan down).
  - Caravans rest automatically at night (22:00–06:00) and scale speed by **terrain movement difficulty**, **roads** (major multiplier), and **winter snow**.
  - **Ridable animals** (horses, donkeys, dromedaries, thrumbos) boost caravan travel speed when enough mounts exist for colonists.
- **Foraging**:
  - Determined by each pawn's `ForagedFoodAmountPerDay` (Plants skill + biome forageability). High-Plants pawns can feed themselves in summer temperate/tropical biomes with zero packed food, but foraging drops to **0 in winter** or barren biomes.
- **Visibility & ambushes**:
  - Caravan visibility scales with pawn/animal count (clamped to `[0, 1]`). Larger caravans trigger ambushes more often, though ambush strength scales with the caravan's own wealth and combat power.
- **Trade prices**:
  - Buy/sell prices scale from `MarketValue` using the negotiator's **TradePriceImprovement** (Social skill + talking/hearing capacity + traits/implants), settlement vs caravan/orbital trade type multipliers, and **item sell-price multipliers** (weapons sell for only **20%** of market value; art/apparel/drugs/packable goods sell much higher).
- **Faction goodwill**:
  - Neutral: `-74` to `+74`; **Ally**: `>= +75` (stays ally until dropping below `0`, lets you call military aid or trade caravans via comms console); **Hostile**: `<= -75`.
  - Gifting items via caravan or **transport pods** directly raises goodwill based on silver value and simultaneously reduces your colony wealth.

## Common traps

- **Selling looted raider weapons for profit**: Weapons have a 0.2x sell multiplier; smelt metal weapons or gift them instead, and craft apparel/drugs/statues if trading for silver.
- **Sending an overloaded caravan**: Crossing 100% carry capacity makes the caravan immobile (`Alert_ImmobileCaravan`), even if a single pawn gets downed or a pack animal dies mid-trip. Leave ~15–20% weight margin.
- **Forgetting bedrolls**: Pawns without bedrolls suffer sleep/mood penalties on multi-day trips, risking mental breaks on the world map.

## Related pages

- **Raid Points & Colony Wealth** (transport-pod gifting to shed wealth and gain allies)
- **Production, Crafting Quality & Spoilage** (high-value trade goods vs low-value weapon loot)
