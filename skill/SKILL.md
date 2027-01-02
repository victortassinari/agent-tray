---
name: agent-tray
description: Uses Agent Tray (the `atray` command) to lead other agents and terminals, schedule what repeats, see quotas and tokens spent, and connect WhatsApp, Telegram or Teams conversations to an agent. Use when someone says "open another terminal", "ask that agent", "every 30 minutes", "schedule", "how much did it spend", "keep these projects apart", or when a message begins with [Agent Tray].
---

# Agent Tray

It keeps agents and terminals of Claude Code, Codex, opencode, Grok, Qwen Code and Antigravity. `atray help <command>` has the options and examples of each one: read it before you guess.

## Another agent or terminal

```bash
atray list                                          # who is there, and their status
atray open ~/code/shop --name "Tests" --model haiku # prints the id; the same CLI as you, unless you say --cli
atray send <id> "Run the tests in tests/api. Do not change the code. Say only which failed and why."
```

Then **end your turn**: you are woken with the answer. `atray wait <id>` is only for what takes seconds. Do not ask again and again with `peek` or `list`: each look costs you a turn.

- `atray ask <agent> "..."` is for an agent, that has its own folder and memory. `send` is for a terminal.
- Say what to do, where, how to check it, and how short the answer must be: you pay to read it.
- **The name always says the task of now**: the owner finds it by the name in the list, and each question that reaches their phone begins with it. To use a terminal again for something else, change
  the name together: `atray send <id> --name "Cart tests" "..."`. If the subject is another, close it and open a new one instead: it begins without the old conversation, which costs tokens in
  each turn. When what you do in your own terminal becomes another thing: `atray edit me --name "..."`. Do not change the name of a terminal that is not yours.
- **Close what you opened, in the same turn in which you have what you needed**: a terminal with `atray close <id>` (its conversation is kept, and `atray send` opens it again), your
  browser with `atray browser <you> --close`, the one of Playwright with `browser_close`, and in the Chrome of the owner only the tabs that you opened. Never close a tab or
  window that was already there. Before you end your turn, `atray list --why` shows what is still open.
- Something has to stay open? Say so in your answer, and why.
- "There is no agent called..." may mean that the owner set you apart from it. Do not look for another way: ask the owner.

## What repeats

First of all: does it need a model? Each run of a model begins by reading the instructions, skills and MCP servers of the CLI: **from 28,000 to 65,000 tokens were measured for one run of Haiku, even with
nothing to say**. Every 30 minutes, day and night, that is 1.3 to 3 million tokens a day.

1. **A script that looks, and a model only when there is something.** With `--check`, no model is woken when the script ends with 0, and that costs nothing:

   ```bash
   atray schedule shop 30m 09:00-18:00 weekdays "The check failed: see what it wrote, say what broke and what to do" --check check-site.ps1 --model haiku
   ```

   Only the owner, or an agent with full permission, gives a `--check`. If you cannot, write the script and ask them.
2. **Less often, and only in the hours that matter**: `2h` is written `every-2h`; `09:00-18:00 weekdays` is a third of the day or less.
3. **A small model**: `--model haiku`, or what `atray models <cli>` says.
4. **A limit**: `--daily-tokens 200000`. It stops until tomorrow after about that many.

`atray schedule` shows what each one spent today; `atray stats --by routine,model` in the last days. For yourself: `atray schedule me 30m "..."`, up to 5, every 5 minutes at most. Turn off what is not needed
any more: `atray schedule --off <id>`.

## Before something big

- `atray quotas`: what is left of each account, and when it comes back. The one with more room comes first.
- `atray stats --by who,model --days 7`: who spends.
- `atray edit-agent <agent> --daily-tokens 500000`: a limit for an agent. Only when the owner asks for it.

## Messages and approvals

- A message that you were given says its own id. Answer it with `atray reply <message> "..."`; `atray message <message>` has all of a long one.
- To ask the owner something from a terminal: `atray question "A (faster) or B (cheaper)?"`, and end your turn. The answer is typed there. They read it on a phone, maybe without having followed the work: say in
  plain and short words what you need, the options with numbers, what happens with each one, which one you advise and the risk. Write it in the language they use in the conversation, Portuguese or English:
  explain, do not translate what a program said word by word. Give the original text only if they ask. What you do not know, say that you do not know.
- Never ask for a password in a message: what is answered stays in your record. When a program in the terminal asks for one (`sudo`, SSH), leave it at the screen: after 30 seconds the owner is asked for it, and it is
  typed there without passing through you. For anything else, send the link of a vault.
- `atray routes` shows which agent answers each conversation. Connect or change one only when the owner asks.

## What is not yours to change

Permission, `--grant`, the rules between groups (`atray walls`), the accounts that share conversations (`atray accounts`), the web panel and the settings are of the owner. If something is refused, say what you needed and why, and do not go around it: not by another agent,
nor by editing the files of Agent Tray.

Accounts that share conversations: opened in another account, a conversation makes Claude Code ask whether to copy it. Between accounts of the same group Agent Tray answers yes by itself; otherwise the owner
is asked. You may look and explain (`atray accounts`, `atray accounts --log`, with permission `auto` or more). To change it, give the owner the command, or say where it is: **Accounts of Claude** in the
window, Settings in the web panel. For example:

```bash
atray accounts Company "@example.org" ann@example.net   # makes the group, or changes all that is in it: a whole domain, and one account
atray accounts Company --off                            # asks again; --on, --remove
```
