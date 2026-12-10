<div align="right">

**[English](README.md)** | [繁體中文](README.zh-TW.md)

</div>

<div align="center">

# RimAgent

<img src="About/Preview.png" alt="RimAgent Preview" width="640">

**Run your RimWorld colony in natural language.**

An in-game AI agent for RimWorld 1.7. Inspect your colony and issue orders in natural language through 86 tools, with control over when actions require approval.

**RimWorld 1.7** &nbsp;·&nbsp; **86 Tools** &nbsp;·&nbsp; **Proactive Care** &nbsp;·&nbsp; **MCP Extensible**

[![RimWorld 1.7](https://img.shields.io/badge/RimWorld-1.7-10b981.svg?style=flat)](#prerequisites)
[![RimLLM Framework](https://img.shields.io/badge/RimLLM_Framework-%E2%89%A5_2026.11.24.2-38bdf8.svg?style=flat)](https://github.com/mushroomTW/RimLLM-Framework)
[![.NET 10](https://img.shields.io/badge/.NET-10-512bd4.svg?style=flat)](#building)

</div>

---

**Jump to:** [Quick start](#getting-started) · [Modes & safety](#modes--safety) · [Decision models](#decision-models-optional) · [Autonomy](#autonomy-autonomous-mode) · [Tool categories](#what-it-can-do) · [Build and tests](#building)

---

## Getting Started

### Prerequisites

- **RimWorld 1.7**
- **[RimLLM Framework](https://github.com/mushroomTW/RimLLM-Framework)** (version **2026.11.24.2 or later**, required for native tool calling and decision models)
- **Mod load order:** `RimAgent` must be placed and loaded **after** `RimLLM Framework`.

> [!IMPORTANT]
> All LLM plumbing (provider selection, API key, model selection, fallback chains, and token budget) is configured in **RimLLM Framework**. RimAgent provides colony tools and per-category tool permissions.

### Quick Start

1. Install and enable **RimLLM Framework** and **RimAgent**, ensuring RimAgent loads after the framework.
2. In **Mod Settings > RimLLM Framework**, configure a supported model provider and its API credentials.
3. Load a save or start a new game, then click the compact **Agent** icon on the bottom navigation bar. Start with **Confirm** mode to preview every command before it takes effect.
4. Enter an instruction such as `How is the colony doing?`, `Set Alice's Doctor priority to 1`, or `Draft everyone and move to (25, 30)`, then press **Send** or Enter.

The agent uses tools to inspect the current map and execute authorized actions. In Confirm mode, review each command preview before granting approval.

---

## Window & Slash Commands

<p align="center"><img src="Documentation/images/window.png" alt="RimAgent window" width="560"></p>

In a game, open it from the **Agent** button on the bottom bar. On the main menu, click the avatar in the bottom-right corner: there it can list and load saves, search the web and use global memory. The dropdowns under the input box switch the mode, model and reasoning effort.

Type `/` to open the command menu:

| Command | What it does |
| --- | --- |
| `/goal <text>` | Queue a long-running goal; `/goal` alone shows the queue |
| `/compact` | Summarize older history to free up context |
| `/clear` | Clear the conversation |
| `/stop` | Stop the current instruction |

To add your own skills, subagents or MCP servers, see [Skills](AgentPack/Skills/README.md), [Subagents](AgentPack/SubAgents/README.md) and [MCP](AgentPack/MCP/README.md).

---

## Modes & Safety

A single execution mode configuration governs the autonomy and safety boundaries of the agent:

| Mode | Behavior |
| --- | --- |
| **Confirm** | Read-only queries run immediately. Any command altering game state generates a preview and awaits explicit player approval. |
| **Execute** | Routine commands execute immediately; high-impact commands (such as surgery, trade, or caravans) require confirmation. Proactive care major actions follow a dedicated setting. |
| **Auto** | Each command is evaluated beforehand by a secondary classifier model or decision model for risk and player intent. Low-risk, explicitly requested actions proceed automatically; high-risk, unrequested, or ambiguous actions are rejected with a clear explanation, **without generating confirmation prompts**. Classifier model and reasoning are customizable under Model Roles. |
| **Full access** | All enabled tools (including MCP) execute directly without execution-mode gates. Category permission toggles remain in effect. |

### Confirmation Details

- **Confirm / Discard:** Approving a preview executes the exact captured tool call and arguments without querying the model again, preventing unintended repeated executions. Discarding or submitting a new prompt clears pending calls.
- **Failure Gating:** If a confirmed command in a multi-step sequence fails, subsequent pending commands remain paused awaiting re-confirmation. The failed command is removed from the queue (as partial game-state mutations may have occurred), and the log indicates completed versus remaining operations.
- **Always Allow (Session Whitelist):** In Confirm mode, eligible tools can be whitelisted by name for the remainder of the game session. This whitelist resets upon `/clear` or restarting RimWorld and is never written to saves. It never applies to `mcp_call_tool` or generic UI interactors (`use_gizmo`, `use_right_click_option`, `choose_option`).
- **MCP Invocations:** In Confirm and Execute modes, MCP calls require explicit player approval. In Auto mode, they are evaluated by the safety classifier. In Full access mode, enabled MCP tools execute directly. Proactive care in Execute mode obeys the major-action confirmation setting.

> [!WARNING]
> Combat commands experience several seconds of latency due to LLM round-trip inference. They are designed for macro-level positioning, rally points, and tactical retreats rather than split-second micro-control.

> [!CAUTION]
> Local MCP servers run as background processes with your current operating system user privileges. Only install and enable MCP servers that you thoroughly trust.

---

## Decision Models (Optional)

Configure a dedicated decision model in **RimLLM Framework's Decision tab** to delegate high-frequency, low-latency categorical evaluations to specialized, lightweight models. Because outputs are constrained to known option sets without generating freeform text, these calls are significantly faster and cheaper:

- **Auto Mode Risk Evaluation:** Replaces secondary chat-model invocations by evaluating "how difficult is this action to reverse" and "did the player explicitly request this action". Evaluation criteria are built into the mod.
- **Goal Completion Audit:** When the agent reports a `/goal` as completed, the decision model independently verifies whether all tasks were truly fulfilled, whether remaining autonomous steps exist, or whether the agent is blocked by requirements only the player can provide. Unverified goals continue running and request evidence rather than prematurely closing.
- **Reasoning Routing:** Selecting **Auto routing** in the Agent window model dropdown lets the decision model pick a reasoning level (off, low, medium or high) for each player command from the command and the last few turns. Below the minimum confidence set in mod settings, the fallback reasoning level is used instead. Very short follow-ups such as "ok" reuse the previous level without asking again.

> [!NOTE]
> If no decision model is configured, these features remain disabled and the agent behaves identically to previous versions. If a configured decision call fails (due to timeout, missing credentials, or offline service), RimAgent gracefully falls back to a standard model invocation without blocking execution. To disable completely, set the provider to Disabled in the framework's Decision tab.

---

## Autonomy (Autonomous Mode)

Enable **proactive care** in mod settings to allow the agent to monitor events and maintain the colony in the background, strictly adhering to the selected execution mode. In Execute mode, major proactive actions execute without confirmation by default; enable the dedicated confirmation setting to review them. Full access always executes enabled tools directly. Confirm mode always requires approval for every action.

Major actions are determined by static risk metadata on each tool (including trade, surgery, generic gizmos, and MCP calls) rather than dynamic LLM estimation.

- **Emergency Event Responses:** Monitors and reacts to raid start and end events, impending mental breaks, food shortages, downed or bleeding colonists, and fires. Game choice letters and dialogs are inspected every 2 real-time seconds (even while dialogs pause the game); each choice prompts an action only once.
- **Game Alerts:** Enabled by default. The agent reacts to the alerts the game shows in the bottom-right corner, including those added by other mods. Critical (red) alerts wake the agent right away; other alerts are first checked by the decision model, which skips the ones that are harmless or already being handled.
- **Exponential Backoff Retries:** Persistent unresolved conditions trigger retries with exponential backoff (waiting 1 in-game hour, then 2), up to three attempts. If unresolved, the conversation logs an explicit surrender message and resets tracking only after the condition clears, eliminating repeated loops while ensuring persistent issues are not permanently ignored. Aborting a run via the window stop button or `/stop` also pauses retries until cleared; aborted scheduled patrols wait a full interval before re-running.
- **Scheduled Patrols:** Every 6 in-game hours, the agent conducts a holistic review of colony operations to prioritize upcoming tasks.
- **Call Budget and Cooldown:** Each proactive cycle is capped at 20 tool calls (except in Full access mode). A customizable cooldown of 0 to 60 minutes can be set in mod settings (disabled by default).
- **Persistent Goals (`/goal`):** Runs independently across any execution mode and respects the active approval policy. Supports detailed instructions up to 4,000 characters (exceeding lengths are rejected rather than silently truncated). Goal state, step-by-step progress, and completion logs persist with the save file. Completion requires an explicit verification query after the final modification. Goals automatically pause if the same blocker recurs for three turns, if three turns elapse without successful tool operations, after consecutive errors, or upon reaching 60 turns in a single run; resume execution anytime with `/goal resume`. Manual pause states are preserved when editing.

---

## Agent-to-Agent (A2A)

RimAgent can act as an [A2A](https://a2a-protocol.org/) server, so other AI agents can send it instructions and read its replies.

- **Enable it:** Turn on **A2A server** in mod settings. It starts after you close the settings window. It is off by default.
- **Endpoints:** The agent card is at `http://localhost:47120/.well-known/agent-card.json`. JSON-RPC is served at `http://localhost:47120/a2a`, and gRPC on the next port, `47121`. You can change the port in mod settings.
- **Local only:** The server listens on this computer only and rejects requests whose `Host` header is not local.
- **Same rules as the player:** Remote instructions follow your current permissions and execution mode. In Confirm mode, orders that change the game wait for you to confirm them in game.
- **Long instructions:** An instruction can take minutes of game time. Send it with `returnImmediately` and poll `GetTask`; `CancelTask` stops it.

---

## What It Can Do

All 16 tool categories except MCP are enabled by default (Recommended preset) and can be toggled individually in mod settings, or switched with permission presets. The selected execution mode governs how commands are evaluated and run.

| Category | Capabilities & Examples |
| --- | --- |
| **Observe** | Comprehensive colony overview, resources, threat assessment, research progress, maps, object lookups, a game encyclopedia for any item, building, floor, research or health condition (modded content included), allowed areas, a whole-map summary (terrain, rooms, zones, ore, water), off-screen top-down map renders with a coordinate grid, real-time screenshots, skill index/body retrieval, pending choices, and quest management (list, accept, dismiss) |
| **Work** | Individual and batch work priority adjustments, 24-hour daily schedules (fully reversible with the Undo button in the status strip) |
| **Build** | Designations (mine, cut, harvest, hunt, deconstruct, haul), blueprint placement (single cell, line, rectangle fill, outline; up to 400 cells), item forbidden toggles, gizmo command triggers (including targeted commands), and right-click context menu actions |
| **Combat** | Colonist drafting, tactical movement, attack targeting, casualty rescue, enemy capture, emergency medical tending, equipment stripping, weapon/gear equipping, and entering cryptosleep caskets |
| **Trade** | Orbital and visiting trader interactions, buying and selling transactions, caravan preparation (pack animal assignment, rations, cargo loading, cancellation during packing), and world map operations (inspecting world objects and tiles, dispatching caravans with arrival directives, pause/resume movement, settling new colonies) |
| **Medical** | Colonist health triage, care/medicine level policies, and surgical procedure scheduling |
| **Prisoner** | Prisoner physical and mental status, interaction modes (recruit, enslave, etc.), and unconditional release |
| **Animal** | Livestock and wild animal rosters, taming designations, training regimes, and assigned zones |
| **Zone** | Stockpile and dumping zones, growing zone crop selection, and storage filter criteria |
| **Production** | Crafting bench inspection, bill creation, recipe configuration, and workload prioritization |
| **Time** | Game pause, speed multiplier adjustment (1x, 2x, 3x, 4x), and precise waiting for in-game time intervals |
| **MCP** | Dynamic discovery and execution of external tools from connected local MCP servers (disabled by default) |
| **Web** | `web_search` and `web_fetch` query online documentation and read specific URLs via anonymous Parallel Search MCP by default; optional self-hosted SearXNG integration for search |
| **Memory** | `file_memory_*` suite reads, lists, searches, writes, edits, and deletes memory notes; files prefixed with `global_` are shared across all saves, while others belong strictly to the active save (up to 30 files per scope) |
| **Subagents** | `delegate_task` delegates self-contained sub-tasks to state-altering subagents defined in `AgentPack/SubAgents/`; read-only subagents run through the Agent Framework `background_agents_*` tools |
| **Save** | Automatic checkpoint creation and death-triggered save recovery using checkpoints or autosaves |

### Core Subsystems

#### Web Search

`web_search` and `web_fetch` connect out-of-the-box to [Parallel Search MCP](https://docs.parallel.ai/integrations/mcp/search-mcp) anonymously without requiring an API key or local setup. To use a local search provider, enable **Use local SearXNG** in RimAgent settings and specify its URL (`http://127.0.0.1:8888` by default, with JSON output enabled; see [free-web-search](https://github.com/vksco/free-web-search)). Local queries aggregate Google, DuckDuckGo, and Qwant while filtering out Bing results. Web requests exit the game environment and strictly adhere to the active execution mode policy.

#### Save Checkpoints & Automatic Recovery

When the Save category is enabled, RimAgent creates a safe daily checkpoint (`RimAgent-<colony>-<tick>`) once per in-game day provided no hostiles, bleeding/downed colonists, or active fires are on the map, retaining the newest 5 checkpoints. `list_saves` displays checkpoints and autosaves belonging to the current colony (correlated via an internal colony identifier). If proactive care is enabled, the death of a colonist initiates an autonomous evaluation where the agent decides whether to invoke `load_save` to revert to an earlier save, passing lessons learned into the reloaded timeline. Each save can be reloaded up to 3 times, after which older saves are locked to enforce permanent consequences. Loading an older save purges newer checkpoints. Reload counts persist until the game process exits. Note that Commitment mode prohibits save/reload interventions.

#### Dual-Scope Memory Architecture

Memory management utilizes Agent Framework's `FileMemoryProvider` across two scopes determined by filename prefixes:

- **Global Memory:** Files prefixed with `global_` are persisted in `Memory/global-memory.json` within the RimAgent data folder. These files are shared across all saves, making them ideal for standing player preferences, playstyles, and colony rules (`global_preferences.md` by convention).
- **Save Memory:** All other memory files are serialized directly into the RimWorld save file. New games start with clean save memory, and loading an older save restores memories from that point in time.
- **Index & Constraints:** Each turn automatically injects a unified index summarizing filenames and descriptions from both scopes; the agent retrieves full contents on demand. Each scope allows up to 30 files of 4,000 characters each; filenames are limited to 60 characters and descriptions are truncated to 200 characters single-line.

#### Subagent Collaboration

Subagents follow the hermes-agent `delegate_task` paradigm. Subagents are defined in `AgentPack/SubAgents/<name>/AGENT.md` using YAML frontmatter to declare permitted tool categories, `read_only` status, and optional `reasoning` levels.
The primary agent can delegate up to four distinct task briefs per invocation. Each brief executes in an isolated context with its own prompt, tool pack, and assigned model, returning only its final summary report to the primary agent's history. State-altering subagents run sequentially through `delegate_task`; read-only subagents run in the background through Agent Framework's `BackgroundAgentsProvider`, so the primary agent keeps working, and the instruction does not end while their tasks are still running (tasks left running when it ends are cancelled). Subagents inherit only tool categories enabled in global mod settings, and all actions remain bound by the current execution mode, confirmation gates, proactive budget limits, undo stacks, and run logs. The default `explore` subagent provides comprehensive read-only lookup across all queryable categories.

---

## How It Works

```text
Player request → ColonyAgentSession → RimLLM Framework model → colony tools → IGameWorld → RimWorld
```

Available tools are dynamically filtered based on current mode and category permissions. When the Subagents category is active, `delegate_task` is exposed to invoke subagents via separate model calls. Two core abstractions ensure extensive testability without booting RimWorld:

- **`IChatClient`:** Enables offline unit testing with pre-recorded or scripted model responses without network traffic.
- **`IGameWorld`:** Provides an in-memory mock game world for comprehensive tool validation; `RimWorldGameWorld` bridges calls to the actual RimWorld engine in-game.

All UI text and the Agent main-button label are fully localized in English, Traditional Chinese, and Simplified Chinese.

---

## Building

```bash
dotnet build "Source/RimAgent/RimAgent.csproj" -c Release
```

Release compilation outputs `Assemblies/RimAgent.dll`, alongside bundled SmashTools and required standalone assemblies not supplied by the base game or framework:

- **Bundled SmashTools Assemblies:** `SmashTools.dll`, `CoreLib.dll`.
- **Agent Framework & MCP SDK Assemblies:** `Microsoft.Agents.AI`, `Microsoft.Agents.AI.Abstractions`, `Microsoft.Extensions.AI.Evaluation`, `Microsoft.Extensions.Compliance.Abstractions`, `Microsoft.Extensions.VectorData.Abstractions`, `Microsoft.Extensions.FileSystemGlobbing`, `ModelContextProtocol.Core`.

RimWorld 1.7 natively supplies `System.Collections.Immutable`, `Microsoft.Bcl.Memory`, and `Microsoft.Extensions.ObjectPool`; `HashCode` is provided by the .NET 10 runtime. Because RimWorld inspects types via `Assembly.GetTypes()` and `GetFields()` during startup, all base and referenced types resolve cleanly. The project references RimLLM Framework assemblies from `../RimLLM Framework/Assemblies` (override with `/p:RimLLMDir=<path>` if installed elsewhere).

### P/Invoke & unsafe code

The project uses `LibraryImportAttribute` (compile-time P/Invoke marshaling) in `UI/ClipboardImage.cs` to call Win32 clipboard APIs (`user32.dll`, `kernel32.dll`) without `DllImport`. This requires `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` in `Source/RimAgent/RimAgent.csproj`, which is already set.

---

## Tests

### Unit Tests (Offline)

```bash
dotnet test "Source/RimAgent.Tests/RimAgent.Tests.csproj"
```

The NUnit test suite runs on .NET 10 without launching RimWorld. It covers tool execution, confirmation gate logic, save/load state persistence, risk classification, and documentation tool count validation.

### In-Game Integration Tests

In-game integration tests reside in `Source/RimAgent.InGameTests/` and use SmashPhil DevTools. They compile into a development-only companion mod at `Source/RimAgent.InGameTests/Mod/Assemblies/` and are not distributed to players.

1. Build all projects with `dotnet build Source/RimAgent.slnx -c Release`.
2. Load the companion test mod alongside RimAgent and its prerequisites.
3. Run tests via the DevTools Test Explorer UI, or launch RimWorld with `--pid GreenMushroom.RimAgent.InGameTests --test --where "namespace =~ RimAgent.InGameTests" --exit`.
4. Integration tests create a live colony and cycle game scenes; save your progress before running. Results are logged to `Test.log` and `test-report.md` in the game's persistent data directory (or a custom path defined in `Mod/Configs/UnitTestConfig.xml`). The suite validates startup sequences, colony mutations, SmashTools lifecycle, and multi-threaded dispatch. Marker-enabled live model experiments are isolated and require explicit API key configuration.

Third-party dependencies are pinned under `Source/Libs/`. Rebuild them using PowerShell 7 with `pwsh -File Source/Build-Dependencies.ps1`. The script caches sources in `.scratch/` and validates output binary SHA-256 hashes. Full license notices are available in `ThirdPartyNotices.txt`.

---

## License

This project is licensed under the [MIT License](LICENSE).
