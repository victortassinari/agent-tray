# Agent Tray

[Português](README.pt-BR.md)

One icon next to the clock for all your coding agents, on Windows, macOS and Linux. Agent Tray keeps the terminals of Claude Code, Codex, opencode,
Grok, Antigravity and Qwen Code at hand, hides them without stopping them, brings each one back to its own conversation after a restart, and gives you a
folder of personal agents that only spend tokens when someone talks to them.

![Agent Tray showing two agents and four terminals, in groups](docs/images/window.png)

## What it does

- **Finds your sessions.** Every agent terminal that is open shows up by name, with its state: working, ready or waiting for you.
- **Hides terminals.** New ones start hidden, and any window can be hidden or shown with one click, or all of them at once. The session keeps running.
- **Survives a restart.** The terminals that were open come back, each in its own conversation, even with several in the same folder. The ones that had
  work going on are told to go on, and you hear how it went.
- **Saves memory.** A terminal without use hibernates, and a message or a click brings it back where it was. Never with something running in it.
- **Several accounts, if you want.** With [claude-swap](https://github.com/realiti4/claude-swap), each terminal or agent has its account and returns to it. Codex has [accounts](docs/reference.md#accounts) too.
- **In the browser.** The [web panel](docs/web-panel.md) has everything, terminals included, also on a phone. It listens only on the computer itself.
- **Servers without a screen.** Install it on a VPS and control it from the window of your computer, by SSH: nothing is opened to the internet.
- **Other computers.** A terminal can also run on a server through SSH, with the agent that is installed there.
- **Agents.** Each agent is a folder with its own rules, skills, model and permissions. It has no process while it waits: a request wakes it up, it
  resumes its conversation, answers and goes back to sleep.
- **WhatsApp and Telegram.** With [whatsapp-agent-courier](https://github.com/victortassinari/whatsapp-agent-courier), you choose which agent, or which
  open Claude Code terminal, answers each group or person. Waiting costs no tokens. What stops for an approval can ask you there, and you approve or deny by message.
- **Customer service.** An agent can talk to strangers without touching your computer: no files, no commands, a separate conversation for each person
  and daily limits.
- **Routines.** An agent or a terminal can [do something by itself](docs/routines.md) at a time or every so many minutes, with a small model or a script that looks first, and only
  speaks when there is something to say.
- **Groups and browsers.** Put sessions in groups like Personal or Work. An agent or a group can have a separate Chrome or Edge profile. You choose what the agents of a group
  [may see and do in another](docs/reference.md#groups-that-do-not-reach-each-other).
- **Models.** Choose a default model for each CLI, from the list the CLI itself gives, and another one for any agent.
- **Fits a phone.** The window adapts to a small screen, for when you reach your computer by remote access.
- **All of it from the command line.** What the window does, `atray` does too.

## Install

**Windows 10 and 11.** You need [Windows Terminal](https://aka.ms/terminal) and the
[.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Download the zip from
[Releases](https://github.com/victortassinari/agent-tray/releases), extract it and, in that folder, run:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

The same command updates it: run it in a terminal that you opened yourself, since Agent Tray does not end when an agent asks. If it fails on the way, the version you
had stays.

**macOS 12 or later, and Linux.** Nothing else is needed on macOS; on Linux, `tmux` and ICU are installed with it if they are missing.

```bash
curl -fsSL https://raw.githubusercontent.com/victortassinari/agent-tray/main/scripts/install.sh | bash
```

It installs for your user only and starts with the computer. The programs are not signed by a registered developer. On macOS, the first time, allow
Agent Tray to control Terminal: that is how it opens, hides and shows the windows.

To remove it: on Windows, `scripts\install.ps1 -Uninstall`; on the others, `atray settings startup off`, `atray quit`, and delete the program. Your
agents and settings stay.

## Use

| You want to | In the window | In a terminal |
| --- | --- | --- |
| see everything | click on the icon | `atray list` |
| open a terminal | Add, New terminal | `atray open ~/code/shop --name Shop --group Work` |
| hide it, bring it back | the button on its card | `atray hide <id>`, `atray show <id>`, `atray hide --all` |
| resume an old conversation | Add, Resume a past conversation | `atray recent` |
| create an agent | Add, New agent | `atray new-agent Home` |
| create an agent and its WhatsApp group | the same, with the group name | `atray new-agent Home --new-group "Home"` |
| choose who answers a conversation | Conversations | `atray route <account> <conversation> <agent>` |
| see what is left of each account | Quotas | `atray quotas` |
| see what each agent, terminal, model and account spent, and how fast each model is | | `atray stats --by cli,model` |
| see it in a browser | In the browser | `atray web` |
| control a server without a screen | Computers | `atray connect <SSH name>` |
| choose the default model of a CLI | Settings | `atray settings model <cli> <model>` |

`atray help <command>` says all about one of them, with examples and how not to waste tokens. `atray skill install` teaches the same to the CLIs of your computer: it puts a [skill](skill/SKILL.md) where
Claude Code, Codex, opencode, Grok, Qwen Code and Antigravity look for one, and each new version keeps it up to date, unless you changed it.

`atray help` lists the rest, and `--json` makes the answers easy to read for a program or an agent.

More: [web panel and servers](docs/web-panel.md), [agents](docs/creating-agents.md), [an agent that leads others](docs/orchestrating.md), [WhatsApp and Telegram](docs/whatsapp.md), [how it works on each system](docs/reference.md).

## Which agents work

| | Terminals, back to the same conversation | Agents | Customer service | Live state |
| --- | --- | --- | --- | --- |
| Claude Code | yes | yes | yes | yes |
| Codex, opencode | yes | yes | yes | only that it is open |
| Grok, Qwen Code, Antigravity | yes | yes | no | only that it is open |

## What each system allows

| | Windows | macOS | Linux |
| --- | --- | --- | --- |
| Terminal used | Windows Terminal | Terminal | the one you have, over tmux |
| Hide a terminal opened somewhere else | yes, with its other tabs | yes, with its other tabs | no |
| Trust new folders without asking (off by default) | yes | no | yes |
| Approve what a terminal asks by message (off by default) | yes | only warns | yes |
| Hide a browser | yes | yes | no |
| Without a screen, on a server | no | no | yes, with the [web panel](docs/web-panel.md) or `atray attach` |
| Plain shell in the panel | no | no | yes |

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Found a security problem? See [SECURITY.md](SECURITY.md).

[MIT](LICENSE). Agent Tray is not affiliated with the makers of the agents it opens.
