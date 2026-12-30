# Reference

## Files

Everything is in `%LOCALAPPDATA%\AgentTray` (or in the folder of `AGENT_TRAY_HOME`):

| | |
| --- | --- |
| `settings.json` | settings and groups |
| `sessions.json` | the terminals you kept |
| `open.json` | what is open now, to bring back after a restart |
| `agents\<id>\` | queue, conversation and history of each agent, including the text of the messages |
| `browsers\` | browser profiles, with their logins |
| `agent-tray.log` | errors |

## Groups

A session goes to the group you chose. Without one, it goes to the group whose folder contains it; the longest match wins. A `*` at the end also takes
siblings: `C:\code\shop*` covers `C:\code\shop-fix`.

## Restart

Agent Tray notes which terminals are open. After Windows restarts, it opens them again, hidden unless you change that in Settings, with the same
permission and model they had. A session that is already open is not opened twice. Codex, opencode, Grok, Qwen Code and Antigravity do not say which
conversation a terminal is in, so for them it resumes the last one of that folder, once per folder.

If another program also reopens terminals at startup, turn one of the two off.

## Command line

Run `atray help`.

## How it is built

| | |
| --- | --- |
| `src/AgentTray.Core` | sessions, agents, WhatsApp, restart; no UI |
| `src/AgentTray` | the program that stays running: icon and menu, on plain Win32 |
| `src/AgentTray.Window` | the window (WPF, [Material Design in XAML](https://github.com/MaterialDesignInXAML/MaterialDesignInXamlToolkit)) |
| `src/AgentTray.Cli` | `atray` |

The three programs talk through a named pipe that only your Windows user can open. Agent Tray itself makes no network connection.
