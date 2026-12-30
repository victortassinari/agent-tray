# Agent Tray

[Português](README.pt-BR.md)

One icon next to the clock for all your coding agents. Agent Tray keeps the terminals of Claude Code, Codex, opencode, Grok, Antigravity and Qwen Code
at hand, hides them without stopping them, brings them back after a restart, and gives you a folder of personal agents that only spend tokens when
someone talks to them.

![Agent Tray showing two agents and four terminals, in groups](docs/images/window-dark.png)

Works on **Windows 10 and 11**. A macOS version is [planned](#roadmap).

## What it does

- **Finds your sessions.** Every agent terminal that is open shows up by name, with its state: working, ready or waiting for you.
- **Hides terminals.** The window disappears and the session keeps running. One click brings it back.
- **Survives a restart.** After the computer restarts, the terminals that were open come back, each resuming its own conversation.
- **Groups.** Put sessions in groups like Personal or Work, by hand or by folder. Each group is a submenu of the icon.
- **Agents.** Each agent is a folder with its own rules, skills, model and permissions. It has no process while it waits: a request wakes it up, it
  resumes the same conversation, answers and goes back to sleep.
- **WhatsApp.** With [whatsapp-agent-courier](https://github.com/victortassinari/whatsapp-agent-courier), an agent answers a WhatsApp conversation.
  Waiting costs no tokens.
- **Browsers of their own.** An agent or a group can have a separate Chrome or Edge profile, opened from the icon.
- **Light.** What stays running is a small program without a UI framework: around 15 MB of private memory and about 0.3% of one CPU core on the
  computer where it was measured. The window is another program, which only exists while it is open.

## Install

You need Windows 10 or 11, [Windows Terminal](https://aka.ms/terminal), the
[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) and at least one of the agents.

1. Download the zip from [Releases](https://github.com/victortassinari/agent-tray/releases) and extract it.
2. In the extracted folder, run:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

It installs for your user only, without administrator rights, and starts with Windows (`-NoStartup` turns that off). The programs are not signed, so
Windows may show a warning. To build it yourself, clone the repository and run the same script: with the .NET 10 SDK, it compiles first.

To remove it: `scripts\install.ps1 -Uninstall`. Your agents and settings stay.

## Use

| You want to | Do this |
| --- | --- |
| see everything | left click on the icon |
| go straight to a session | right click on the icon, pick the group and the session |
| add a terminal | Add, New terminal |
| keep a session you opened elsewhere | the pin on its card |
| bring back an old Claude Code conversation | Add, Resume a past conversation |
| create an agent | Add, New agent |

Sessions opened outside Agent Tray can be shown but not hidden: Windows Terminal may have other tabs in the same window. Keep them with the pin and they
will be reopened from here next time.

From a terminal, or from inside an agent, `atray` does the same:

```powershell
atray list
atray open C:\code\shop --name "Shop" --group Work --hidden
atray ask home "What is on my calendar today?"
```

More in [docs/creating-agents.md](docs/creating-agents.md), [docs/whatsapp.md](docs/whatsapp.md) and [docs/reference.md](docs/reference.md).

## Which agents work

| | Terminals | Agents without a terminal | Name and live state |
| --- | --- | --- | --- |
| Claude Code | yes | yes | yes |
| Codex, opencode, Grok, Qwen Code, Antigravity | yes | yes | only that it is open |

## Roadmap

- macOS, with the same window on both systems.
- Live state for the other agents.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Found a security problem? See [SECURITY.md](SECURITY.md).

[MIT](LICENSE). Agent Tray is not affiliated with the makers of the agents it opens.
