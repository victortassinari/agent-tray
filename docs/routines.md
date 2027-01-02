# Routines

An agent or a terminal can do something by itself, at a time of the day or every so many minutes, and say something only when it matters:

```bash
atray schedule shop 30m 09:00-18:00 weekdays "See if the site answers and the queue moves" --model haiku
atray schedule a1b2c3 08:00 weekdays "Sum up what changed since yesterday"             # a terminal, by its id
atray schedule shop 10m "Say what is wrong and how to solve it" --check ~/checks/site.py
atray schedule                                                                          # all, how the last run ended, tokens of today
atray schedule --off <id>        # also --on and --remove
```

In the window and in the [web panel](web-panel.md): the menu of the agent or terminal, **What it does by itself**. From the phone, in the conversation of the approvals:
`/schedule shop every 30m 09:00-18:00 weekdays ...`, `/schedule off <id>`.

## When

- `08:00` is a time, and [works as before](whatsapp.md#tasks-with-a-time). `30m` repeats; hours are `every-2h`, since `8h` alone is a time for many people.
- The hours, as `09:00-18:00`, may go past midnight: the days are the ones when they begin. The turns count from the first hour: 09:00, 09:30, 10:00.
- A turn that passed while the computer was off is not done later, and there is no new one while the one before goes on.

## With what

- `--model`, `--effort` and `--cli` are only for this routine. For a simple look, a small model is enough: `haiku` in Claude Code, a `luna` in Codex. `atray models <cli>` says what you have.
- `--check <file>` runs a script first (`.ps1`, `.py`, `.js`; also `.cmd` and `.exe` on Windows, `.sh` and programs on macOS and Linux). **When it ends with 0, no model is woken**, and nothing is spent.
  With any other code, or after two minutes, the model wakes and reads what the script wrote. If the file changes, the routine is turned off and you are told:
  `--on` says that the new one is right. Only that file is looked at, and not what it calls.
- In an agent, each run of what repeats begins a new conversation, which costs less. It knows what it said the last time, so as not to say it again.
- In a terminal, the task is typed in its conversation, and the terminal is opened if it is closed, also by you. With a model, effort or CLI of its own, it runs apart, in the folder of the terminal and
  with its permission, and the terminal is not touched. Apart, nobody is asked: what would need your approval is refused.

## What it says

- It goes to `--conversation`, or to the one of the approvals. When there is nothing to say, nothing comes.
- The same thing twice in a row is said once. So is a failure: you hear it the first time, and again only if it worked in between.

## Limits

- `--daily-tokens` stops a routine until tomorrow after about that many, and says so once. A run that is going on is not cut. What an agent spends also counts for
  [its own limit](whatsapp.md#summary-and-limit-of-the-day); over it, what repeats waits for the next day instead of asking you.
- For a task typed in a terminal, the count is of all that the terminal spent meanwhile. Antigravity and Grok terminals give no numbers, so there this limit does not work.
- A new conversation reads again all that the CLI loads by itself: instructions, skills, MCP servers. In a Claude Code with many of them that is from 28,000 to 65,000 tokens for each run of Haiku, even with
  nothing to say: every 30 minutes, day and night, 1.3 to 3 million a day. See the first ones in `atray schedule` before you choose how often, and prefer a `--check` for what a script can see.
- `atray stats --by routine,model` shows what each one spent.

## Made by an agent or a terminal

An agent, or the CLI in a terminal, makes its own with `atray schedule me 30m "..."`, sees them with `atray schedule`, and turns off or removes them. By itself it may have up to 5, every 5 minutes at most, with
500,000 tokens a day each, or up to 2,000,000 if it asks.

- **It never gets more than who made it had then, or has now.** One made while the agent worked for somebody with less permission stays with that.
- It only speaks in a conversation that the agent or terminal answers, or to you. If that conversation is taken from it, the routine stops.
- Only you, or one with `full` permission, schedules for others, gives a `--check` or another `--cli`, turns on one that has a check, or changes what others made. What you turned off, no agent turns on nor takes away.
- It reads that the routine was made by itself, and not by you.
