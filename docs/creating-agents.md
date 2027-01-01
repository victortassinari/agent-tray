# Agents

An agent is a folder inside your agents folder (`agents`, in your user folder, or the one in Settings):

```text
agents/
  home/
    agent.json          name, group, CLI, model, permission, WhatsApp, browser
    AGENTS.md           its rules, read by every CLI
    CLAUDE.md           points Claude Code to AGENTS.md
    .claude/skills/     skills for Claude Code
    .agents/skills/     skills for the other CLIs
```

Create one with **Add, New agent**, or write the folder by hand: it shows up in up to 10 seconds, stopped, and
[waits for your yes](#a-folder-made-by-hand). Later changes show up as fast. A change that gives the agent more power
[waits for you](#what-you-granted).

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
| `account` | Claude Code: a claude-swap account, `folder` for the one mapped to the folder, or empty for the active one. Codex: [one of its accounts](reference.md#accounts) |
| `inbox` | its own WhatsApp conversation: [whatsapp.md](whatsapp.md) |
| `service` | [customer service](#customer-service) |
| `browser.port` | lets a program control this browser, for example the Playwright MCP |

## How it runs

A request goes to a queue on disk. Agent Tray runs the CLI once, without a window, resuming the agent's conversation, and the program ends with the
answer. Requests that arrive together are answered together.

In Claude Code, what arrives while the agent works is handed to it there, as in a terminal, and each answer goes out as soon as it is written: a helper or a
command that goes on in the background holds neither. In the other CLIs, a message of the same conversation waits for the end of the turn. opencode
also answers before a command in the background ends, and a new message does not wait for that command. Up to three
conversations of an agent work at the same time, and each one knows when another is at work.

If the computer goes off in the middle, the request runs again at the next start, with a
warning to check what was already done. The same goes for what still ran in the background.

### When a conversation gets full

A conversation that no longer fits in the model fails at every message. Agent Tray leaves it behind by itself, starts another and does the request again **once**, with
a warning to check what was already done and not to repeat what has an effect outside, such as sending, buying or deleting. Whoever asked hears that in plain words, except
a customer, who only gets the answer. If it gets full again, the agent says that it could not finish, and the next message starts clean.

No error of a CLI goes to a conversation as it came: there it is said in plain words, and the original is in the agent's activity.

What fills a conversation, and what to do:

- **A small window.** Leave `--autocompact` out of `extraArgs`: Claude Code then chooses the window, near 400,000 tokens on most models with a million. Of any value, about
  33,000 are reserve, and instructions, skills, tools and the summary itself take a good part of the rest: with a small one, it summarizes at every step. So Agent Tray does not
  pass on a value under `200000`, and says so in the agent's activity.
- **Images and long files.** Tell the agent, in its `AGENTS.md`, to open few images at a time and long files in parts.
- **What comes with every request**: rules, skills, plugins and MCP servers that this agent does not use. `mcpConfig` loads only the servers it needs.

When what comes with every request, or what is left after a summary, takes 60% or more of the room of a Claude Code agent, you hear it in the conversation of the approvals, at
most once a week, and it is in the activity.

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

### What you granted

The agent works in the folder where its `agent.json` is, so it may write there. What it may do is kept apart, in the [data folder](reference.md#files): when the file asks for
more than that, the agent goes on with what it had, and you are told once, in its history; its card in the window says it until you decide.

- **More power** is a higher `permission`, any other `extraArgs`, another `cli`, `mcpConfig`, `account` or `inbox`, a browser or its port, `enabled` turned on, and, for customer
  service, turning it off or raising its limits. Another `name` waits too, because it is by the name that you know who asks for an approval, and so does a `model` or `effort`
  that begins with a hyphen, which some CLIs would take for an option. It goes for a change that you make in the file by hand too: Agent Tray cannot tell who wrote it.
- **To grant it**, open **Edit** on the agent, check it and save. There it is shown whole, with invisible characters as `<U+200B>` and a warning about the options that are
  known to give permission. Or run `atray edit-agent home --grant`, which shows the same and a code, and then the command with that code: it grants what you saw, and is
  refused if the file asks for something else by then. What you change in the window or with `atray edit-agent` is granted by that. An agent can only do it within its own
  permission, and without touching the other fields of the list; one with `full`, as you. Nor can it create an agent with `extraArgs`.
- **Asking for less** counts at once. To have it back later, it has to be granted again.
- For an agent that was already there the first time that Agent Tray ran after the update that brought this, what is in the file is what you granted.
- If what you granted cannot be read, and its copy neither, the agent goes on with `safe` and no `extraArgs`, and its card lists what else came from the file, for you to
  check. If it cannot be written, its card says so: until then it only counts while Agent Tray runs.

### A folder made by hand

Any program that can write in the agents folder could make an agent there. So one that nobody made through the window or `atray new-agent` does nothing until you say yes: it
does not run, listen, open nor get requests. About half a minute after its file stops changing, a question arrives in the conversation of the approvals, with the folder and all
that it gets.

- **Yes** gives it what was shown. What was written in the file after that waits, as above.
- **No** is kept, and it is not asked again. To change your mind, open **Edit** and save, or run `atray edit-agent home --grant`.
- Without an answer in a day it is asked again, up to five times while Agent Tray runs. Its card says it all the time. Without a conversation of the approvals, or if a part of
  it looks like a password, say yes on the computer. One with `"enabled": false` is not asked about until that changes.
- The agents that were in the folder when Agent Tray was updated go on as they were, and so do the ones in a folder that you choose in the settings. One whose folder you rename is
  a new one.

A new name cannot read the same as the name or the id of another agent, nor as "Agent Tray": case, accents, spaces and signs do not make it another one. Agents that already
have the same name go on working; their cards say it, and their requests for approval come with the id.

It covers the fields of `agent.json`, not what is inside the other files: the rules in `AGENTS.md`, the servers in the file of `mcpConfig` or the settings in `.claude`.

## Leading other terminals

An agent can open terminals, give them tasks and be woken when they end: [An agent that leads others](orchestrating.md). New agents already know how.

## Customer service

An agent for people you do not know. It uses the CLI you already have, without an API key:

```bash
atray new-agent "Front desk" --cli claude --model haiku --service on --messages-per-day 40 --tokens-per-day 500000
```

Write in its `AGENTS.md` what it knows and how it should talk. What it gets:

- **Only words.** The CLI runs without files, commands, browser, plugins or your personal settings, whatever `permission` says. If a tool that should
  not be there shows up, the run is stopped and nothing is answered.
- **Separate conversations.** Nobody sees what another person wrote.
- **Limits.** Messages a day for each person, and tokens a day for everyone. Over the limit, it says so once and stays quiet until the next day.
- **Only the tools you give it**, and only with Claude Code: the servers in the file of `mcpConfig`. Anyone who writes to it can make it use them, so
  they must be safe for a stranger, like a search of your catalog.

It works with Claude Code, Codex and opencode, which were tested by asking them, as a customer, to read a file. The others are refused. It is a simple
protection, by turning the tools of the CLI off, and not a separate machine: do not put secrets in `AGENTS.md`, since a clever customer may get it to
repeat them.

## Removing one

Delete its folder. About a minute later it is stopped, its queue is cleared, and whoever waited for it is told. (If it was the only agent, what waits is kept, in case the folder comes back.) If the whole agents folder is missing, as when its disk is not connected, the
agents do nothing and show the problem, and what is in their queues waits for the folder to come back.

## A browser of its own

With `browser.enabled`, the agent gets a separate Chrome or Edge profile: you sign in once, in its window, and the logins stay there. With a `port`,
the agent can drive it. In `mcp.json`:

```json
{ "mcpServers": { "browser": { "command": "npx", "args": ["-y", "@playwright/mcp@latest", "--cdp-endpoint", "http://127.0.0.1:9341"] } } }
```

and in its rules: "before using the browser, run `atray browser home`". While that browser is open, **any program on this computer can use the port**,
with everything the browser is signed in to. Leave the port out if the agent does not need it.

**Passwords.** The snapshot that the Playwright MCP takes of a page has the value of each field, also of a password that the browser filled in, and by default it
takes one after each click or navigation. So it ends in the history of the agent and in the output folder of the MCP. Sign in yourself, in the window, and tell the
agent not to read a sign in page (new agents get this in their `AGENTS.md`). `--snapshot-mode none` stops the automatic ones; `--secrets` hides only the values
that you write in its file.

`atray browser home --close` ends it, and the logins stay. It also closes by itself after 30 minutes when the agent rests, no program drives it, you do not have it
in front and no page changed (on Windows; the time is the one of `atray settings hibernate`). To keep it open: `atray edit-agent home --browser-keep-open on`.
