# Reference

## Files

Everything is in one folder: `%LOCALAPPDATA%\AgentTray` on Windows, `~/Library/Application Support/AgentTray` on macOS, `~/.local/share/AgentTray` on
Linux, or the one in `AGENT_TRAY_HOME`.

| | |
| --- | --- |
| `settings.json` | settings, groups and routes |
| `sessions.json` | the terminals you kept |
| `deliveries.json` | messages and tasks for terminals, including their text and the last answers |
| `messages/` | the whole text of the messages that were too long to be typed in a terminal, as `atray message <id>` prints it. They are deleted with their messages: the last hundred that are over stay |
| `open.json` | what is open now, to bring back after a restart |
| `agents/<id>/` | queue, conversations and history of each agent, including the text of the messages, and in `granted.json` [what you granted to it](creating-agents.md#what-you-granted) |
| `web.json` | the browsers that signed in to the [web panel](web-panel.md): names, dates and the digests of their keys |
| `known-agents.json` | the agents that did not have to [wait for your yes](creating-agents.md#a-folder-made-by-hand) |
| `*.json.bak` | the version before, used by itself when a power cut breaks a file |
| `browsers/` | browser profiles, with their logins |
| `agent-tray.log` | errors |

## Groups

A session goes to the group you chose. Without one, it goes to the group whose folder contains it; the longest match wins. A `*` at the end also takes
siblings: `~/code/shop*` covers `~/code/shop-fix`.

### Groups that do not reach each other

Without rules, each agent and terminal may do whatever its [permission](orchestrating.md#permission) lets it, in any group. To keep projects or companies apart,
say what the others may do with a group: in the window, **Between groups**; in the web panel, in Settings; or

```
atray wall Work --allow see,talk                   # the other groups see that it is there and talk to it, and nothing else
atray wall Work --from self --allow see            # inside the group too
atray wall Work --from lead --allow all            # one agent is an exception
atray wall front-desk --allow none                 # and one agent is closed to the other groups, whatever its group says
atray walls
```

| | |
| --- | --- |
| `see` | it is in the list. Without it, every command answers as if it did not exist |
| `talk` | `send` and `ask` |
| `watch` | what it does and did: `peek`, `result`, `agent`, `messages`, `stats`, what is scheduled, its past conversations |
| `meddle` | open, show, close, stop, edit, schedule for it, and choose who answers its conversations |

- What is said of an agent or a terminal counts before what is said of its group; and for each, the rule for who asks, then for their group, then for the others.
- A rule only takes away: it never gives more than the permission. You, in the window, the panel or your own shell, always see everything.
- What an agent opens or creates gets no further than the agent. The answer to what it asked for is always its own.
- While there are rules, only you change them, the groups, and the group of each one. An agent that writes another group in its `agent.json` waits for you.
- Another program where agents meet can ask with `atray reach <pid>`, and refuse by the same rules. It tells "nothing" of a hidden one from "not known".

**What this does not do.** It is checked by Agent Tray, in everything that goes through it. It is not a wall of the system. An agent that may run any command runs as you: it can
read and change your files, the settings of Agent Tray and the records of the other CLIs among them, and start a program that does not look like its own. It can also ask
another agent, one that you let reach both sides. Agents that must not trust each other need separate users of the system, or separate computers.

## Restart

Agent Tray writes down which terminals are open and which conversation each one is in, reading what each CLI records on your disk. After the computer
restarts, it opens them again, hidden unless you change that in Settings, with the same conversation, account, model and permission. A session that is
already open is not opened twice.

Several terminals of one CLI may be in the same folder. How each one is told from the others:

| CLI | Where the conversation of a terminal is read |
| --- | --- |
| Claude Code, Grok, Qwen Code | the file where the CLI writes the process and its conversation |
| Antigravity | its log, that says the same. When two opened in the same second they share one log, and the one left without is told by the times and the screen |
| Codex | its log. When several share the Codex service, the screen |
| opencode | the screen: the last message, the last answer and the title, compared with its database |

By the screen it takes up to half a minute after the conversation starts, and two terminals that show the same words may trade places; both come back. A terminal of
Codex, opencode, Antigravity or Qwen Code where nothing was said yet opens again empty.

It waits first for the network (5 minutes at most) and for the courier (3), and opens the browsers of agents and groups that were open. A terminal that opens
and ends by itself is tried three more times. One that still did not come back stays in the list, closed: open it by hand, or it is tried again at the next restart. To
give up on it: `atray forget <id>`.

A terminal that had work going on is also told to go on, once, as soon as it is free: to see first what is already done, to start again what ran in the
background, and to ask again for what it was waiting for. That is one in the middle of a turn or stopped at a question, and one that was free but had a
command, a monitor, a schedule or a goal of its own (the last two, only in Claude Code). What arrived while the computer was off comes after that. Who had nothing
going on is left alone. Antigravity and terminals on another computer are not told. If the computer restarts for the third time in an hour, nobody is told, because the work itself may
be what brings it down. To turn it off: `atray settings continue off`, or in Settings.

In the end, the conversation where you approve things (`atray settings approvals`) hears which terminals came back, which were told to go on, which did not
come back and why, and which accounts of claude-swap need you to sign in again. The same goes to `agent-tray.log`. If the
courier refuses that text, for example because a name in it looks like a password, only the numbers go.

Agent Tray starts when you sign in. For the computer to come back by itself after a power cut, the system also has to sign in by itself.

If another program also reopens terminals at startup, turn one of the two off.

### The options it was opened with

A terminal also comes back with the other options of its command line (`--add-dir`, `--effort`, `-c key=value`, `--permission-mode plan`...), as they were written, whoever
opened it: Agent Tray, you in a tab of Windows Terminal, or another program. The same happens when it wakes from hibernation. `atray --json list` shows them in `flags`.

These are not repeated, and their names are in `omitted`, in the log and in the message after a restart:

- an option with a password, a key or a token, or settings with `env` or `headers` written in the command line itself. Put them in a file and give its path;
- an option that this version does not know, when something comes after it: it could be your first message, which is never kept;
- in Codex, opencode and Qwen Code on Windows, a value with quotes, `&`, `%`, `;` or the like, because they start from a script that would change it.

What belongs only to that first time (`--worktree`, `--fork-session`, `--image`, the first message) is not repeated either. An environment variable that you set by hand before
opening is not seen, and so does not come back.

Tabs that were in one window of Windows Terminal come back as separate windows, one for each. On Windows, what runs inside WSL is not seen: it is neither in the list nor
brought back.

## Hibernation

A new terminal that nobody uses for 30 minutes is closed, to give its memory back, and shows as asleep. Its conversation stays, and a message, a task or opening
it brings it back there. Agents do not need this: their process already ends with each turn.

It never happens while the terminal works, waits for an answer or an approval, has a message on its way, has its window open or something typed and not sent, or
while anything of its own goes on: a command or a monitor in the background, a helper, a program it started, a schedule, a goal. What cannot be read counts as a reason to stay
open, and `agent-tray.log` says the reason. One limit: a text typed and not sent, with the cursor moved back to its start, looks like a suggestion of the CLI.

It works in Claude Code, Codex, opencode, Qwen Code and Grok, on Windows and Linux. Antigravity, terminals on another computer and macOS stay open. Codex and opencode keep
a service of their own running, shared by all their terminals: Agent Tray does not end it.

**A terminal that an agent opened** does not stay open for having its window on the screen: when the work is over, the last message came from the agent and you do not have
it in front, the time counts. If you wrote at its screen, it is yours and its window keeps it open. In the other CLIs Agent Tray cannot tell who wrote, so a window on the screen always keeps
them open. A question of Claude Code does not keep it open either when nobody waits
for the answer: its turn is over, and no helper of it works. Then the terminal closes, **no option is chosen**, the name of the question
answers nothing anymore, and a message says that it expired. A question in the middle of a task stays until you answer.

**Browsers.** Besides [the one of an agent](creating-agents.md#a-browser-of-its-own), two kinds are closed: what Playwright or Puppeteer left open after their program ended,
known by the temporary profile and by the parent that is gone, once nobody uses it for 10 minutes, and, on Windows, a Chrome of the skill real-browser without use for the same time. Your own browser is never
looked at. That is why a tab that an agent opened in your Chrome can only be closed by the agent: the skill tells it to.

**What is open, and why**: `atray list --why`, or the line "Open: ..." of each terminal in the window and in the web panel.

To keep one always open: `atray open --keep-open`, `atray edit <id> --hibernate off`, or the option in its window. Terminals from before this version stay open until
you turn it on. For all of them: `atray settings hibernate off`, or a number of minutes.

## Hidden windows

New terminals start hidden; `--visible`, or the option in New terminal, shows that one, and `atray settings open-hidden off` changes it for all. A
terminal opened elsewhere shares its window with its other tabs, so they are hidden together. When Agent Tray quits, everything hidden is shown again.

A new terminal that does not say its permission gets the one of `atray settings terminal-permission safe|auto|full`, also in Settings. It begins as `safe`; `full` does
everything without asking, so choose it only if you accept that for every project. See [what still asks](orchestrating.md#permission).

In a folder they do not know, Claude Code, Antigravity and Grok ask whether you trust it. With `atray settings trust-folders on`, Agent Tray answers yes in the terminals that you
open with it, after reading the question and its answers on the screen. In a terminal that an agent opened, the question waits for you, except in the folder of
that same agent when it has full permission, since it already works there without limits (its [own rules](orchestrating.md) are another matter). Trusting a folder also covers what is inside it, so avoid opening one at the root
of a disk. Any other question waits for you, in the window or [on the phone](whatsapp.md#approving-from-the-phone), and what Claude Code itself wants to know comes
[where you last spoke](whatsapp.md#where-a-question-arrives).

## Accounts

Optional: without this, everything runs with the account each CLI is signed in to, and nothing here appears.

With [claude-swap](https://github.com/realiti4/claude-swap) installed, New terminal and New agent offer its accounts. A terminal you opened yourself
with `cswap run` is recognized, and comes back in the same account.

Codex needs no other program. Each account has a folder of its own, and all of them may work at the same time:

```
atray codex-account work --current     a name for the account that Codex already uses; optional
atray codex-account home --login       another one: makes its folder, and signs in to it in the browser
atray open . --cli codex --account home
```

The folders are in `~/.codex-accounts`. The settings, rules, skills, prompts and plugins are links to the ones in `~/.codex`, so what you change in one
account is changed in all. The login and the conversations belong to each account, and so do the logins of MCP servers: `codex mcp login` has to be done
in each one that uses them, with `CODEX_HOME` set to its folder. Run `atray codex-account <name>` again to link what you created later. On Windows, links
need Developer Mode. Do not copy `auth.json` from one folder to another: when one copy is renewed, the other may stop working.

A terminal you opened yourself with `CODEX_HOME` set to one of these folders is recognized. An account that is not there any more is an error, and never
another account. On another computer, by SSH, Codex uses the account that is there.

### Conversations in another account

When a conversation that began in one account of Claude is opened in another, Claude Code asks twice whether to copy it there. You may say between which accounts Agent Tray answers yes by
itself: in the window, **Accounts of Claude**; in the web panel, in Settings; or with:

```bash
atray accounts Work me@example.com other@example.com    # these two
atray accounts Company "@example.org" "@example.net"    # everybody of these domains, also the accounts to come
atray accounts                                          # the groups, which accounts of this computer are in each one, and which are in none
atray accounts Company --off                            # asks again, and keeps the group; --on turns it on
atray accounts Company --remove
atray accounts --log                                    # what was copied without asking
```

- It is of this computer, and begins empty: you are always asked.
- **Only inside a group.** Between two groups, or with an account that is in none, the question goes to you, and says from which account to which.
- An account is its real e-mail, never its alias in cswap. A domain is the whole of it: `@example.org` is not `@sub.example.org`. Domains where anybody has an e-mail, as `@gmail.com`, are refused: write
  the whole e-mail.
- What the screen says has to be what Claude Code keeps on disk: whose the conversation is, in its record, and which account is signed in. If it was of more than one account, all of them have to be in the
  group. With anything else on the screen, as an API key, an expired login or a warning of the organization, or in any doubt, you are asked.
- It answers that one time, and never takes "don't ask again". The record says when, which terminal, and from which account to which.
- Only you change it: an agent or a terminal of Agent Tray is refused, whatever its permission, and so is, on Linux, a plain shell opened by it, where an agent may type. In the web panel, it takes a browser that came in with a code given to you, and not to an agent: open the panel from the
  window of Agent Tray, or with `atray web` in a terminal of yours, outside Agent Tray. A browser that came in before version 0.17 only sees the groups, until it comes in again. As the rules between groups, it is not a wall
  of the system: a program that runs as you, away from the terminal that started it, can ask as you do, or write your files.

### What is left of each one

`atray quotas`, **Quotas** in the window, or the menu of the icon, show how much of each account was used, when each limit starts again, which one is in use
and which one needs you to sign in. In each CLI, the account with more room comes first.

```
claude      personal  92% free  5h 0%  |  7d 8%, resets 2027-01-02 06:00 (in 16h 38m)  |  Fable 7d 0%
claude    * work      FULL      7d 100%, resets 2027-01-02 11:00 (in 21h 38m)  |  Fable 7d 15%
claude      old       SIGN IN
```

`--json` gives the same to a program: `status` is `ok`, `full`, `login`, `unavailable` or `unsupported`, `free` is what the tightest limit leaves, and `backAt`
is when one that is full can be used again. A limit of one model does not make the account full. What was read in the last minute is given again; `--fresh` asks
anew.

The numbers come from who keeps them, and nothing is spent to read them: claude-swap for Claude Code (without it, there is no quota to show), Codex itself
for each of its accounts, `agy usage` and `grok usage`. opencode and Qwen Code have no way to say it.

### What was spent, and how fast

`atray stats` adds up the tokens of agents and terminals. `--by` takes one or several of `who`, `conversation`, `model`, `cli`, `account`, `effort`, `routine`, `day` and
`month`; `--days 30` or `--since 2027-01-31` says from when (the last 7 days, if nothing is said), and `--json` gives the exact numbers.

```
> atray stats --by cli,model
cli       model         answers  input  cached  output  tokens/s
claude    claude-opus      1823  16.4M  206.1M    1.2M     141.9
opencode  provider/name     184  263k    40.6M   69.4k      53.2
grok      composer           12  41.0k  310.2k    2.1k     >18.3
```

- `input` is what was sent without the cache (what was written to it is here), `cached` what came from it, and `output` all that the model wrote, its reasoning too.
- `tokens/s` is the output divided by the time from each request to the end of its answer, so the wait for the first word is in it, and short answers look slower.
- It is counted every minute, and for an agent when a run ends, from the record that the CLI keeps of the conversation, with its subagents. The first time, all the
  record of the conversations that are open or saved here is read, so the history begins before this existed.
- It is kept in `usage/<year>-<month>.jsonl`, in the data folder, one line of JSON for each hour, conversation, model and account. Only numbers and names, never what was said. Nothing erases it.

| CLI | Agents | Terminals | Time |
| --- | --- | --- | --- |
| Claude Code, Codex, Qwen Code | yes | yes | between the lines of the record |
| opencode | yes | yes | said by it for each answer |
| Antigravity | yes, since this exists | no: its record has no numbers that can be read | said by it for each answer |
| Grok | yes, since this exists | no: its record has no numbers | only of the whole turn, tools too: `>` |

What is not known is a `-`, and never a guess:

- The account of a Claude Code that did not choose one is the one that claude-swap had in use at that moment, by its log. The other CLIs have one login, or the provider in the name of the model.
- The conversation of an agent is the one where the message was written; `another agent`, `schedule` and `this computer` are for what came from none. What is from before this existed goes to the
  conversation of the agent. A terminal counts all to the conversation that it answers, also what was typed in it.
- `routine` is the id of the [scheduled task](routines.md), as `atray schedule` shows it. One that is typed in a terminal counts as that terminal.
- A terminal on another computer is not counted, nor what a CLI spends without writing it in the conversation.

## Models

Each agent and each new terminal may choose a model. The others use the default you set for that CLI, in Settings or with
`atray settings model <cli> <model>`, or, without one, the default of the CLI. `atray models` lists what each CLI says it has: Codex, opencode, Grok and
Antigravity are asked, Qwen Code is read from its settings file, and Claude Code has names that always mean the newest of each. Any other name can be
typed.

## Another computer

To see and control the whole Agent Tray of another computer, see [the web panel](web-panel.md). This is about one terminal.

In New terminal, choose or type a computer: a name from your `~/.ssh/config`, or `user@address`. The folder and the CLI are the ones on that computer.
It needs a key: Agent Tray never asks for, nor keeps, a password. After a restart it tries for a few minutes, in case the network or a VPN is still
starting, and the terminals of this computer do not wait for that. An SSH terminal opened outside Agent Tray is not recognized.

## Each system

- **Windows.** Each terminal is a window of Windows Terminal.
- **macOS.** Each terminal is a window of Terminal, driven by AppleScript. If you said no to the permission, turn it on in System Settings, Privacy &
  Security, Automation.
- **Linux.** Each terminal lives in a private tmux, and the window is only a view of it. Without a screen, `atray attach <id>` shows it where you are,
  and Ctrl+] leaves it running; the [web panel](web-panel.md) shows them all. GNOME needs the AppIndicator extension to show the icon. At login it starts from `~/.config/autostart`; on a server, from
  a systemd user service.

## How it is built

| | |
| --- | --- |
| `src/AgentTray.Core` | sessions, agents, conversations, restart, and what differs in each system; no UI |
| `src/AgentTray` | what stays running on Windows: icon and menu, on plain Win32 |
| `src/AgentTray.Unix` | the same for macOS and Linux |
| `src/AgentTray.Window` | the window, with [Avalonia](https://avaloniaui.net) |
| `src/AgentTray.Web` | the [web panel](web-panel.md), with ASP.NET Core |
| `src/AgentTray.Cli` | `atray` |

The programs talk through a local pipe that only your user can open. Agent Tray itself makes no connection to the network. The web panel, when it is on, listens only on the computer itself.
