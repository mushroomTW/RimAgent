# Subagents

Subagents are helpers the agent can send a self-contained task to, such as "check every colonist's health and report". Each one starts fresh with only the task it is given, its own instructions, and the tools you allow it.

To use them, turn on **Send helpers** in mod settings. The model they use is set under **Helpers sent out**.

Changes take effect when you reload a save or start a new game.

## Built-in Subagent

- `explore`: read-only web research and lookup. Searches the web, fetches source pages, and cross-checks colony state; never changes the game.

## Adding a Subagent

Create a folder in `SubAgents/` and put an `AGENT.md` file inside it:

```markdown
---
name: builder
description: Builds one requested structure and reports what was placed.
categories: Observe, Build, Zone
read_only: false
reasoning: Low
---

You are a builder. Place exactly what the brief asks for, then report what you placed and anything that blocked you.
```

| Field | Description |
| --- | --- |
| `name` | The subagent's name. Defaults to the folder name. If two subagents share a name, only the first is used. |
| `description` | Tells the main agent when to choose this subagent. |
| `categories` | Comma-separated tool groups it may use: `Observe`, `Work`, `Build`, `Combat`, `Trade`, `Medical`, `Prisoner`, `Animal`, `Zone`, `Production`, `Time`, `Mcp`, `Web`, `Memory`. Defaults to `Observe`. |
| `read_only` | `true` gives it only tools that look, never change. Read-only subagents run in the background, several at once, while the main agent keeps working. |
| `reasoning` | Optional: `Auto`, `Off`, `Low`, `Medium`, or `High`. Overrides the reasoning chosen in settings. |

The text after the `---` block is the subagent's instructions, up to 4000 characters.

## Limits

- A subagent only gets tool groups that are also enabled in mod settings.
- Actions it takes follow your current mode, the same as the main agent's.
- Subagents that change the game run one at a time.
- Subagents cannot send helpers of their own, and cannot save or load the game.
