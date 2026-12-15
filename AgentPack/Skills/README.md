# Skills

Skills are short guides the agent can read when a situation calls for them, such as how to defend against a raid or prepare for winter. The agent always sees each skill's name and description; it reads the full guide only when it decides the skill applies.

Changes take effect when you reload a save or start a new game.

## Built-in Skills

- **Everyday play:** `raid-defense`, `defense-building`, `food-security`, `mood-management`, `work-assignment`, `medical-triage`, `seasonal-prep`, `colony-progression`.
- **Endings:** `endgame` (`SKILL.md` index with per-ending guides in `references/`: `ship.md`, `journey.md`, `archonexus.md`, `royal.md`, `void.md`, `mechhive.md`).
- **Mechanics & DLC reference wiki:** `rimworld-mechanics`, `dlc-royalty`, `dlc-ideology`, `dlc-biotech`, `dlc-anomaly`, `dlc-odyssey`. Each `SKILL.md` acts as a domain index; detailed topic pages live in `references/*.md` and are loaded on demand with `read_skill_resource`.

## Adding a Skill

Create a folder in `Skills/` and put a `SKILL.md` file inside it:

```markdown
---
name: my-skill
description: One sentence saying exactly when this skill applies.
metadata:
  expansion: Biotech # optional: hide this skill unless the named DLC is active
---

# My Skill

Instructions for the agent to follow when this skill is relevant.
```

- The folder name and `name` must be identical and use only lowercase letters, digits, and hyphens (`winter-prep`, not `Winter Prep`). A skill that breaks this rule, or has no `name`/`description` block at the top, is ignored.
- The `description` decides when the agent picks the skill, so make it specific.
- Keep the guide short and actionable; the whole text is added to the conversation when it is read.
- For larger reference topics, put `.md` pages under `references/` inside the skill folder and list them in `SKILL.md` so the agent reads only the page it needs via `read_skill_resource`. Only `.md` files are exposed; scripts are disabled.

For rules that should always apply (play style, things never to do), write them in the Instructions (AGENTS.md) box of the RimAgent settings window instead of a skill.
