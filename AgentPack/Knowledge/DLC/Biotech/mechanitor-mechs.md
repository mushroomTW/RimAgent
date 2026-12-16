# Mechanitors, Mechs & Wastepacks

Use `lookup_def` for each mech's bandwidth cost, gestation cycle, and wastepack output.

## Core mechanics & formulas

- **Bandwidth & control groups**:
  - Every controlled mech consumes **bandwidth** (base 6 + band nodes at +1 each + mechanitor gear/implants). Losing power to a band node disconnects excess mechs—disconnected mechs stop obeying orders and can go feral if left uncontrolled.
  - Mechs must be assigned to **control groups** (Work, Recharge, Dormant Self-Charge, Escort). Dormant Self-Charge recharges slowly with zero wastepacks and zero charger power, ideal for combat mechs between raids.
- **Gestation, subcores & bosses**:
  - Higher-tier mechs require **Standard** or **High Subcores** (High Subcore uses a **Ripscanner**, which **kills** the scanned human prisoner/pawn).
  - Progression chips come from summoning and defeating three escalating mech bosses via comms/mechanitor gizmo: **Diabolus** (signal chip) → **Warqueen** (powerfocus chip) → **Apocriton** (nano structuring chip). Prepare full raid defenses before summoning.
- **Wastepack generation & disposal**:
  - Recharging mechs and gestating mechs generate **toxic wastepacks** that dissolve into map pollution if left above `0°C`—store them in a **dedicated freezer (`<= 0°C`)**.
  - **Wastepack atomizer** (unlocked after Apocriton) destroys wastepacks cleanly with zero retaliation.
  - **Dumping via transport pods** onto another faction's tile (or near it) provokes **faction goodwill loss and retaliatory wastepack drop-pods or raids** (tribal factions raid instead of returning wastepacks).

## Common traps

- **Letting a wastepack freezer lose power during a solar flare**: Keep backup cold margin (`-10°C`) and avoid storing wastepacks next to crops or bedrooms.
- **Leaving combat mechs on Work/Recharge**: They drain energy and produce wastepacks needlessly; park them on **Dormant Self-Charge** until a raid arrives.
- **Powering band nodes on an unstable grid**: Give band nodes dedicated battery backup or isolated power so a brownout does not unbind your combat mechs mid-raid.

## Related pages

- **Pollution, Toxic Buildup & Tox Hazards** (consequences of dissolved wastepacks and infestations)
