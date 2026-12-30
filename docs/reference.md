# Reference

## Files

Everything is in one folder: `%LOCALAPPDATA%\AgentTray` on Windows, `~/Library/Application Support/AgentTray` on macOS, `~/.local/share/AgentTray` on
Linux, or the one in `AGENT_TRAY_HOME`.

| | |
| --- | --- |
| `settings.json` | settings, groups and routes |
| `sessions.json` | the terminals you kept |
| `deliveries.json` | messages and tasks for terminals, including their text and the last answers |
| `open.json` | what is open now, to bring back after a restart |
| `agents/<id>/` | queue, conversations and history of each agent, including the text of the messages |
| `browsers/` | browser profiles, with their logins |
| `agent-tray.log` | errors |

## Groups

A session goes to the group you chose. Without one, it goes to the group whose folder contains it; the longest match wins. A `*` at the end also takes
siblings: `~/code/shop*` covers `~/code/shop-fix`.

## Restart

Agent Tray writes down which terminals are open and which conversation each one is in, reading what each CLI records on your disk. After the computer
restarts, it opens them again, hidden unless you change that in Settings, with the same conversation, account, model and permission. A session that is
already open is not opened twice.

Two terminals of the same CLI opened in the same folder at the same moment may trade places. Both conversations come back.

A Claude Code that was in the middle of a work, or stopped at a question, is also told to go on as soon as it is ready: to see first what is already done, and to
ask again for what it was waiting for. Who was free stays free. If the computer restarts for the third time in an hour, nobody is told, because the work itself may
be what brings it down. `agent-tray.log` says what happened to each one. To turn it off: `atray settings continue off`, or in Settings.

Agent Tray starts when you sign in. For the computer to come back by itself after a power cut, the system also has to sign in by itself.

If another program also reopens terminals at startup, turn one of the two off.

## Hidden windows

New terminals start hidden; `--visible`, or the option in New terminal, shows that one, and `atray settings open-hidden off` changes it for all. A
terminal opened elsewhere shares its window with its other tabs, so they are hidden together. When Agent Tray quits, everything hidden is shown again.

In a folder it does not know, Claude Code asks whether you trust it. With `atray settings trust-folders on`, Agent Tray answers yes in the terminals it
opens, after reading on the screen that the cursor is on that option. Trusting a folder also covers what is inside it, so avoid opening one at the root
of a disk. Any other question waits for you.

## Accounts

Optional: without claude-swap, everything runs with the account each CLI is signed in to, and nothing here appears.

With [claude-swap](https://github.com/realiti4/claude-swap) installed, New terminal and New agent offer its accounts. A terminal you opened yourself
with `cswap run` is recognized, and comes back in the same account.

## Models

Each agent and each new terminal may choose a model. The others use the default you set for that CLI, in Settings or with
`atray settings model <cli> <model>`, or, without one, the default of the CLI. `atray models` lists what each CLI says it has: Codex, opencode, Grok and
Antigravity are asked, Qwen Code is read from its settings file, and Claude Code has names that always mean the newest of each. Any other name can be
typed.

## Another computer

In New terminal, choose or type a computer: a name from your `~/.ssh/config`, or `user@address`. The folder and the CLI are the ones on that computer.
It needs a key: Agent Tray never asks for, nor keeps, a password. After a restart it tries for a few minutes, in case the network or a VPN is still
starting. An SSH terminal opened outside Agent Tray is not recognized.

## Each system

- **Windows.** Each terminal is a window of Windows Terminal.
- **macOS.** Each terminal is a window of Terminal, driven by AppleScript. If you said no to the permission, turn it on in System Settings, Privacy &
  Security, Automation.
- **Linux.** Each terminal lives in a private tmux, and the window is only a view of it. Without a screen, `atray attach <id>` shows it where you are,
  and Ctrl+] leaves it running. GNOME needs the AppIndicator extension to show the icon. At login it starts from `~/.config/autostart`; on a server, from
  a systemd user service.

## How it is built

| | |
| --- | --- |
| `src/AgentTray.Core` | sessions, agents, conversations, restart, and what differs in each system; no UI |
| `src/AgentTray` | what stays running on Windows: icon and menu, on plain Win32 |
| `src/AgentTray.Unix` | the same for macOS and Linux |
| `src/AgentTray.Window` | the window, with [Avalonia](https://avaloniaui.net) |
| `src/AgentTray.Cli` | `atray` |

The programs talk through a local pipe that only your user can open. Agent Tray itself makes no network connection.
