# Connecting MCP Servers

RimAgent can use tools from MCP servers running on your computer. No servers are bundled; you add them yourself in `servers.json` in this folder.

> [!CAUTION]
> MCP servers run with your Windows user account's permissions. They can run any code, read your files, and access the network. **Only add servers you completely trust.**

## Setup

1. In mod settings, turn on **Outside programs (MCP)**. It is off by default.
2. Add your servers to `servers.json`. The format is the same `mcpServers` format used by Claude Desktop and Claude Code, so you can copy local server entries over as-is:

```json
{
  "mcpServers": {
    "fetch": {
      "command": "npx",
      "args": ["-y", "@modelcontextprotocol/server-fetch"]
    }
  }
}
```

3. Restart RimWorld or reload your save. `servers.json` is read once per game session.

## Fields

| Field | Required | Description |
| --- | --- | --- |
| *(key)* | yes | The server's name, e.g. `fetch` above. Must be unique. |
| `command` | yes | The program to run (`npx`, `python`, `node`, or a full path). |
| `args` | no | Command-line arguments for the program. |
| `env` | no | Extra environment variables, such as API keys: `{ "API_KEY": "..." }`. |
| `disabled` | no | `true` keeps the entry but turns the server off. Every listed server is on otherwise. |
| `timeoutSeconds` | no | How long one tool call may take before the server is stopped. Default `30`, maximum `300`. |

Only local servers that RimAgent starts with `command` are supported. Remote servers (`"type": "http"` or `"sse"` with a `url`) are skipped.

## What to Expect

- Calling an MCP tool counts as an action that changes things, so it follows your current mode: in **Confirm** mode you are asked first.
- A server that stops responding within `timeoutSeconds` is shut down and the agent is told the call failed; the game does not freeze.
- Servers start in the background when a save loads, close after 10 minutes without use, and start again on the next call.
