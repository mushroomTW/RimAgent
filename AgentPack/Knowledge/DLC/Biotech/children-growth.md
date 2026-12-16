# Children, Growth Tiers & Growth Vats

Use `lookup_def` for cribs, school desks, blackboards, and growth vat power/nutrition stats.

## Core mechanics & formulas

- **Growth moments & tiers**:
  - Children experience three **Growth Moments** at biological ages **7, 10, and 13**.
  - Each moment grants new **passions and trait choices** scaled by **Growth Tier (`0–8`)**, which is determined by average **Learning need** filled between moments.
  - Reaching **Tier 7–8** yields dramatically stronger adult colonists (multiple passions and wide trait selection, letting you dodge bad traits).
- **Learning types**:
  - Children cycle through random desired learning activities: **Lesson** (needs a **School Desk** + up to 3 **Blackboards** and an adult with `Childcare` enabled), **Nature running** (safe outdoor area), **Skydreaming** (unroofed), **Floor drawing**, **Work watching**, and **Radio talking** (comms console).
  - Schedule children to **`Anything` or `Recreation`** (not forced Work) so they prioritize Learning whenever it drops below 90%.
- **Babies (age 0–3)**:
  - Cannot feed themselves; require colonists with `Childcare` enabled to breastfeed (lactating mother) or feed **Baby Food / Milk / Insect Jelly**.
  - Babies gain mood from being held/played with and sleeping in a crib in a warm room.
- **Growth vats**:
  - Age pawns at **20x speed** (`3` years in ~9 days) using nutrition and power, **but grant zero Learning** (children aged in vats from 3–13 hit Growth Tier 0 with poor traits/passions).
  - Optimal vat use: **ages 0–3** (skips helpless baby phase with no growth-tier loss) and **ages 13–18** (skips teen phase after the final age-13 growth moment).

## Common traps

- **Leaving children in growth vats between ages 3 and 13**: Ruins their growth tiers and produces weak adults with random unchosen traits.
- **Letting children nature-run into predators or mech clusters**: Restrict children to a safe **Allowed Area** inside or close to the base walls while keeping an unroofed courtyard accessible for skydreaming/nature running.
- **Forgetting `Childcare` priority 1** on at least two colonists when a baby is born: Babies starve quickly.

## Related pages

- **Genetics, Xenotypes & Sanguophages** (germline inheritance from parents)
