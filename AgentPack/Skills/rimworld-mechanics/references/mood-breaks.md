# Mood, Expectations & Mental Breaks

Use `mood-management` skill for step-by-step diagnosis of an unhappy colonist.

## Core mechanics & formulas

- **Break thresholds** (modified by traits like Iron-willed / Volatile):
  - Default thresholds: **Minor < 35%**, **Major < 20%**, **Extreme < 5%**.
  - Breaks do not trigger instantly; each tier has a Mean Time Between (MTB) that shrinks as mood sits further below the threshold.
- **Expectations scale with colony wealth**:
  - Low early wealth gives huge free mood buffers ("Extremely low expectations" +30 down to "Sky-high" +0). As wealth climbs, that buffer disappears and colonists expect impressive dining/rec/bedrooms, fine/lavish meals, and more recreation types.
- **Recreation variety & boredom**:
  - Recreation types (Solitary, Social, Dexterity, Cerebral, Television, Music, Chemical, Food) build **tolerance** when repeated.
  - Higher expectation tiers require **more distinct recreation types** available; if every available type hits boredom, pawns cannot refill recreation even with free time.
  - **Schedule trick**: Assigning 2–3 hours of `Recreation` before sleep (or `Anything` with short commute) lets pawns top up mood before work.
- **Beauty, Comfort & Outdoors**:
  - Beauty is averaged over the pawn's recent cells (a single ugly corpse/filth pile tanks it; a small statue near workbenches/beds gives steady positive beauty).
  - Comfort builds while sitting in high-comfort chairs at workbenches/dining tables or sleeping in high-quality beds.
- **Catharsis**: After a mental break ends, the pawn gains **+40 mood for 2.5 days**, preventing immediate break chains.

## Common traps

- **Wealth spikes before mood infrastructure**: Hoarding loot removes early expectation buffs before you have fine meals, recreation variety, and a decent dining/rec room.
- **Only building horseshoes + chess**: Once expectations reach Moderate+, two recreation types quickly hit boredom; add a telescope, TV, musical instrument, or tea/beer schedule.
- **Arresting a colonist in a minor break**: Arresting gives an imprisonment mood debuff and cancels Catharsis; only arrest extreme breaks (murderous rage, tantrum near antigrain/chemfuel, slaughterer).

## Related pages

- `references/raid-points-wealth.md` (wealth drives both raids and expectations)
- `references/temperature-rooms.md` (impressiveness and combined dining/rec rooms)
