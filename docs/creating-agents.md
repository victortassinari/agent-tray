# Agents

An agent is a folder inside your agents folder (`%USERPROFILE%\agents`, or the one in Settings):

```text
agents\
  home\
    agent.json          name, group, CLI, model, permission, WhatsApp, browser
    AGENTS.md           its rules, read by every CLI
    CLAUDE.md           points Claude Code to AGENTS.md
    .claude\skills\     skills for Claude Code
    .agents\skills\     skills for the other CLIs
```

Create one with **Add, New agent**, or write the folder by hand: it shows up in up to 10 seconds, and so do later changes.

```json
{
  "name": "Home",
  "description": "Helps with the house",
  "group": "Personal",
  "cli": "claude",
  "model": "sonnet",
  "effort": null,
  "permission": "auto",
  "enabled": true,
  "mcpConfig": "mcp.json",
  "extraArgs": [],
  "timeoutMinutes": 60,
  "inbox": { "conversation": "home", "project": "home" },
  "browser": { "enabled": true, "port": 9341, "startPage": "" }
}
```

| Field | Meaning |
| --- | --- |
| `cli` | `claude`, `codex`, `opencode`, `grok`, `qwen` or `agy` (Antigravity) |
| `model`, `effort` | passed to the CLI; empty uses its default |
| `permission` | see below |
| `mcpConfig` | Claude Code only: loads just the servers in this file, which saves tokens |
| `extraArgs` | more options for the CLI |
| `inbox` | the WhatsApp conversation it answers: [whatsapp.md](whatsapp.md) |
| `browser.port` | lets a program control this browser, for example the Playwright MCP |

## How it runs

A request goes to a queue on disk. Agent Tray runs the CLI once, without a window, resuming the agent's conversation, and the program ends with the
answer. Requests that arrive together are answered together. If the computer goes off in the middle, the request runs again at the next start, with a
warning to check what was already done.

The rules of your CLI for the whole computer, like `~/.claude/CLAUDE.md`, also apply.

The terminal button on an agent opens a **copy** of its conversation where the CLI allows it, so you and the next request do not write in the same one.

## Permissions

There is nobody at the screen to approve anything, so each level says what happens to an action that would need approval.

| | Meaning |
| --- | --- |
| `safe` | refused, or read-only, depending on the CLI |
| `auto` | the CLI's own automatic mode decides |
| `full` | everything runs. Only for an agent that nobody else can talk to |

The exact behavior belongs to each CLI. In particular, for Qwen Code `safe` is its default mode.

## A browser of its own

With `browser.enabled`, the agent gets a separate Chrome or Edge profile: you sign in once, in its window, and the logins stay there. With a `port`,
the agent can drive it. In `mcp.json`:

```json
{ "mcpServers": { "browser": { "command": "npx", "args": ["-y", "@playwright/mcp@latest", "--cdp-endpoint", "http://127.0.0.1:9341"] } } }
```

and in its rules: "before using the browser, run `atray browser home`". While that browser is open, **any program on this computer can use the port**,
with everything the browser is signed in to. Leave the port out if the agent does not need it.
