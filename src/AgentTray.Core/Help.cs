using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>What `atray help` says: everything in one page, or one command with its examples and what it costs.</summary>
internal static partial class Help
{
    public const string All = """
    atray: controls Agent Tray. Whatever the window does can be done here.

      atray help <command>                         all about one command, with examples; also: atray <command> --help

    The program
      atray start | quit                           starts it; ends it (hidden terminals are shown again)
      atray status                                 what is open, and the accounts, computers and CLIs that can be used
      atray settings                               shows them
      atray settings <name> <value>                agents-folder, courier-folder, restore, restore-hidden, continue, hibernate, open-hidden, trust-folders, terminal-permission, summary, theme, language, startup
                                               written-questions on | off: Claude Code asks where you last spoke: at the screen, or in the conversation
                                               received on | off | <seconds>: "I got it", said to who waits in a conversation
                                                   hibernate on | off | <minutes>: without use, a terminal is closed until someone needs it
      atray settings approvals <account> <conversation>
                                                   where you are asked to approve what stopped, and answer; off turns it off
                                                   also "always", with how far it goes, and the password of a program, only where nobody else reads
      atray settings model <cli> <model>           the model of whatever does not choose one
      atray models [cli]                           the ones each CLI says it has
      atray quotas [--fresh]                       what is left of each account of each CLI, and when it starts again; the one with more room comes first
      atray stats [--by who,model] [--days 7 | --since 2027-01-31]
                                                   the tokens of agents and terminals, and how fast each model wrote. By who, conversation, model, cli,
                                                   account, effort, day or month, one or several together
      atray codex-account <name> [--login | --current]
                                                   makes an account of Codex, with the same settings and a login of its own; --login signs in to it
                                                   --current gives this name to the one that Codex already uses

    Terminals
      atray list [--why]                           agents and terminals, with their status; --why: only what is open, and why
      atray open [folder] [--cli C, or the same as the agent that opens it | --cli shell, without an agent] [--name "My project"] [--group Work] [--model opus]
                 [--permission safe|auto|full] [--resume <conversation>] [--hidden | --visible] [--startup] [--keep-open]
                 [--account <of claude-swap, or of Codex>] [--host <SSH name; the folder is there>]
      atray send <id> [--name "Task of now"] <text>
                                                   types a task there when it is free, and prints the id of the task (- reads it from standard input)
                                                   --name: for another task in the same terminal, so that its name says what it does now
      atray wait <task or terminal> [--timeout 90] waits, in seconds, for it to end, and prints its last answer
      atray question <text>                        run inside a terminal: asks the owner by message, and the answer is typed there (- reads it from standard input)
      atray result <task or terminal>              the last answer, without waiting
      atray peek <id>                              what its screen shows now
      atray recent                                 past conversations, to use with --resume
      atray show | hide | close <id>               the id is in `list`
      atray stop <id>                              ends what it is doing now, as Esc does; it stays open
      atray attach <id>                            sees it in this terminal (Linux; Ctrl+] leaves it running)
      atray edit <id> [--name N] [--group G] [--model M] [--permission P] [--startup on|off] [--hibernate on|off]   (me: the terminal where you are)
      atray forget <id>                            takes it out of the list

    An agent, or a CLI in a terminal, can lead others with this: `open` in the same folder, `send`, and end its turn. It is woken when the task ends or
    stops at a question. What it opens stays in its group, and never has more permission than it has.

    Agents
      atray new-agent <name> [--new-group "Name of the WhatsApp group"] [the options of edit-agent]
                                                   with --new-group, creates the group too, and what is written there wakes the agent
      atray edit-agent <agent> [--name N] [--about text] [--group G] [--cli C] [--model M] [--effort E] [--permission P]
                       [--account A] [--timeout minutes] [--daily-tokens 500000|off] [--enabled on|off] [--browser on|off] [--browser-port N] [--browser-keep-open on|off]
                       [--conversation <courier conversation> --project <courier project>]
                       [--service on|off] [--messages-per-day 40] [--tokens-per-day 500000] [--limit-text text]
                                                   --service: for customers. It only talks: no files, commands or your settings
                       [--grant [code]]            shows what its agent.json asks for beyond what you gave it, and a code; with the code, grants that
      atray agent <agent>                          its settings and folder
      atray ask <agent> <text>                     queues a request (the text may come from standard input, with -)
      atray stop | new <agent>                     stops what it is doing; starts another conversation
      atray schedule                               what each agent and terminal does by itself, when, how the last one ended, and what it spent today
      atray schedule <agent or terminal> <08:00> <daily|weekdays|mon,wed,fri> <what to do> [options]
      atray schedule <agent or terminal> <30m> [09:00-18:00] [days] <what to do> [options]
                                                   repeats (every-2h for hours). `me` is the agent or terminal that runs this. A closed terminal is opened
                                                   --model M [--effort E] [--cli C]: only for this, as a small model for a simple look. See: atray models
                                                   --check <file>: a script that runs first; when it ends with 0, no model is woken
                                                   --daily-tokens N: after about that many it stops until tomorrow
                                                   --conversation <alias>: where it speaks, and only when it has something to say; without it, where you approve things
                                                   An agent or terminal may make up to 5 for itself, every 5 minutes at most, and only speaks in a conversation of its own
      atray schedule --on | --off | --remove <id>
      atray activity <agent>                       what it did lately
      atray browser <agent or group:Name> [--hide|--close]  its own browser; closed, it keeps the logins

    WhatsApp and Telegram (with whatsapp-agent-courier)
      atray routes                                 every conversation, and the agent that answers it
      atray route <account> <conversation> <agent> [--permission safe|auto|full]
                                                   what arrives there wakes the agent; the permission may only take freedom away
      atray route <account> <conversation> terminal:<id>
                                                   typed in that Claude Code terminal, open or not; what it answers goes back with:
      atray reply <message> <text>                 the message says its own id; the text may come from standard input, with -
      atray message <message>                      all of a message that was too long to be typed in the terminal; a long text comes as a list of pieces to be joined
      atray route <account> --others <agent>       whoever is in no other route; only an agent with --service on
      atray route <account> <conversation or --others> --remove
      atray messages [conversation or id] [--all]  what happened to the last messages: received, delivered, read, answered or dropped, and why

    The web panel: everything of here, and the terminals themselves, in a browser
      atray web [--no-open]                        starts it, and prints its address with a code that is good for one sign-in, for ten minutes
      atray web on | off                           on: it starts together with Agent Tray
      atray web devices                            the browsers that signed in
      atray web revoke <id | all>                  takes a browser away
      atray web port <number>                      it listens only on this computer, always
      atray web allow | refuse <name>              the name that a proxy of yours, as Tailscale, gives to this computer
      atray connect <SSH name>                     opens the panel of another computer, by SSH, until Ctrl+C
      atray connect <SSH name> --setup             leaves that computer ready: key, installation and the rest

    Accounts of Claude
      atray accounts                               the groups that trust each other, which accounts of this computer are in each one, and which are in none
      atray accounts <group> <e-mail or @domain>...
                                                   makes the group, or changes who is in it: say all of them. A conversation goes from one to another without asking you
      atray accounts <group> --off | --on | --remove
      atray accounts --log                         what was copied without asking: when, which terminal, from which account to which
                                                   only you change the groups. Also in the window and in the web panel

    Groups
      atray groups
      atray group <name> [--rename N] [--color #1A73E8] [--folder F]... [--browser on|off] [--browser-keep-open on|off] [--remove]
      atray walls                                  what agents and terminals may do with each other. Without any, whatever their permission lets them
      atray wall <of whom> [--from others] --allow see,talk,watch,meddle | all | none | default
                                                   of whom: a group, an agent, a terminal, or no-group. from: others (those of other groups), self (the group
                                                   with itself), or a group, an agent, a terminal. What is said of an agent or a terminal counts before its group
                                                   see: it is in the list. talk: send and ask. watch: peek, result, agent, messages and stats. meddle: open, stop,
                                                   close, edit and schedule for it. It only takes away, and only you change it
      atray reach <pid>...                         for other programs where agents meet: what who runs this may do with who runs those processes

    The skill, that teaches the CLIs of this computer to use all this without waste
      atray skill [install | remove]               where it is; puts it where Claude Code, Codex, opencode, Grok, Qwen Code and Antigravity look for one

    --json prints the answer as JSON. An empty value ("") clears an option. Exit codes: 0 done, 1 refused, 2 not running, 3 not finished (wait).
    """;

    /// <summary>What does not fit in the page: how to use it well. By the first word of the command.</summary>
    private static readonly Dictionary<string, string> More = new()
    {
        ["schedule"] = """
            Examples
              atray schedule shop 08:00 weekdays "Sum up the orders of yesterday"
              atray schedule shop 30m 09:00-18:00 weekdays "Say what broke" --check check-site.ps1 --model haiku --daily-tokens 200000
              atray schedule me every-2h "See if the build ended"

            What it costs
              Each run begins by reading the instructions, skills and MCP servers of the CLI: from 28,000 to 65,000 tokens were measured for one of Haiku, even
              with nothing to say. Every 30 minutes, day and night, that is 1.3 to 3 million a day. From what saves more to what saves less:
              1. --check: a script (.ps1, .py, .js; .sh on macOS and Linux) looks first. When it ends with 0, no model is woken and nothing is spent. With any other code, the model
                 wakes and reads what the script wrote. Only the owner, or an agent with full permission, gives one.
              2. Less often, and only in the hours and days that matter.
              3. --model with a small one, as haiku. See: atray models
              4. --daily-tokens: stops until tomorrow after about that many.
              See what each one spent: atray schedule, and atray stats --by routine,model

            When there is nothing to say, nothing is sent. A turn that passed with the computer off is not done later.
            """,
        ["open"] = """
            Examples
              atray open ~/code/shop --name "Tests" --model haiku
              atray open ~/code/shop --resume <conversation>         # see: atray recent
              atray open ~/code/shop --cli shell                     # without an agent, to run commands

            It prints the id. Give it work with `atray send <id> "..."`, and close it when it is over: atray close <id>. For a simple task choose a small model:
            without --model it is the default one of the CLI.
            """,
        ["send"] = """
            Example
              atray send a1b2c3 "Run the tests in tests/api. Do not change the code. Say only which failed and why."

            It prints the id of the task. An agent or a CLI in a terminal ends its turn after this, and is woken with the answer. To wait or to look again and
            again costs a turn each time; `atray wait <task>` is for what takes seconds. Ask for a short answer: who asked pays to read it.
            """,
        ["ask"] = """
            Example
              atray ask shop "Which orders are late? Only the numbers."

            For an agent, that has its own folder, memory and conversation. For a terminal it is: atray send
            """,
        ["wait"] = """
            Exit codes: 0 it ended, and the answer is printed; 1 it was closed; 3 it is still working, or stopped at a question.
            Inside an agent prefer to end the turn: it is woken when the task ends, without spending meanwhile.
            """,
        ["question"] = """
            Example
              atray question "Go with A (faster) or B (cheaper)?"

            Say in plain words what you need, what each option does, which one you advise, and the risk. If you do not know one of these, say so.
            One question, that can be answered in one line. It goes to the conversation of the approvals; end the turn, and the answer is typed in the terminal.
            Without an answer, do not do what depended on it.
            """,
        ["models"] = """
            Example
              atray models claude

            A small one is enough to look, sort or sum up. Use it in `open --model`, `schedule --model` and `settings model <cli> <model>`.
            """,
        ["stats"] = """
            Examples
              atray stats --by who,model --days 7                    # who spends
              atray stats --by routine,model                         # what repeats
              atray stats --by day --days 30

            "cached" is what was read again, and costs much less than "input". Antigravity and Grok terminals write no numbers.
            """,
        ["quotas"] = """
            It asks each CLI, and takes some seconds; what was read a moment ago is used again, unless with --fresh. See it before a long task, and use the account with
            more room: atray open <folder> --account <name>
            """,
        ["edit-agent"] = """
            Examples
              atray edit-agent shop --model haiku --daily-tokens 500000
              atray edit-agent shop --grant                          # what its agent.json asks for beyond what it has

            --daily-tokens: over it, the agent asks you before it goes on, and what repeats waits for the next day.
            """,
        ["new-agent"] = """
            Examples
              atray new-agent Shop --about "Answers about orders" --group Work --model sonnet
              atray new-agent Home --new-group "Home"                # with a WhatsApp group of its own; needs whatsapp-agent-courier

            The options are the ones of edit-agent. Its instructions are the AGENTS.md of its folder: keep it short, since it is read in every conversation.
            """,
        ["route"] = """
            Examples
              atray routes
              atray route phone team shop                            # the agent shop answers the conversation team
              atray route phone team terminal:a1b2c3

            Waiting costs nothing; each message that arrives wakes the agent once. An account may be of WhatsApp, Telegram or Teams. The photo and the invite link of a WhatsApp group are
            made in the folder of whatsapp-agent-courier: npm run group-picture, npm run group-invite
            """,
        ["reply"] = """
            Example
              atray reply 3EB0A1 "Done. The tests passed."

            The message says its own id. Everything in one answer: each one rings the phone of someone.
            """,
        ["wall"] = """
            Examples
              atray wall Work --allow see,talk                       # the other groups see that it is there and talk to it, and nothing else
              atray wall Work --from self --allow see                # inside the group too
              atray wall Work --from lead --allow all                # one agent is an exception
              atray wall Work --allow default                        # takes the rule away

            It is checked in all that goes through Agent Tray. It is not a wall of the system: an agent that may run any command runs as you, and reads your files.
            """,
        ["accounts"] = """
            Examples
              atray accounts Work me@example.com other@example.com   # these two
              atray accounts Company "@example.org" "@example.net"   # everybody of these domains, also the accounts to come. PowerShell needs the quotes
              atray accounts                                        # who ended up in each one
              atray accounts Company --off                          # asks again, without losing the group
              atray accounts --log

            When a conversation of one account is opened in another, Claude Code asks twice whether to copy it. Inside a group Agent Tray answers yes, that one time, and writes it in
            its log. Between groups, with an account that is in none, or in any doubt about which accounts they are, the question goes to you.
            """,
        ["settings"] = """
            Examples
              atray settings hibernate 30                            # closes terminals without use, which gives memory back
              atray settings model claude sonnet                     # for what does not choose a model
              atray settings approvals phone home                    # where you are asked what stopped
            """,
    };

    private static readonly Dictionary<string, string> Same = new() { ["new-agent"] = "edit-agent", ["walls"] = "wall", ["routes"] = "route", ["result"] = "wait", ["usage"] = "quotas" };

    /// <summary>All about one command: its lines of the page, and how to use it well. Null when there is no such command.</summary>
    public static string? Of(string command)
    {
        command = command.ToLowerInvariant();
        var said = new List<string>();
        foreach (var name in new[] { command, Same.GetValueOrDefault(command) }.OfType<string>())
        {
            var mine = false;
            foreach (var line in All.ReplaceLineEndings("\n").Split('\n'))
            {
                if (Begins().Match(line) is { Success: true } m) mine = m.Groups["name"].Captures.Any(c => c.Value == name);
                else if (!line.StartsWith("   ")) mine = false; // the next part of the page
                if (mine) said.Add(line[2..]);
            }
        }
        if (said.Count == 0) return null;
        var more = More.GetValueOrDefault(command) ?? (Same.TryGetValue(command, out var like) ? More.GetValueOrDefault(like) : null);
        return string.Join('\n', said) + (more is null ? "" : "\n\n" + more.ReplaceLineEndings("\n").TrimEnd());
    }

    /// <summary>Whether it is the help of a command that is wanted, and not a text with these words in it.</summary>
    public static bool Wanted(string[] args) => args.Length > 1 && (args[1] is "--help" or "-h"
        || args[^1] is "--help" or "-h" && (args.Length == 3 || args[0] is not ("ask" or "send" or "reply" or "question")));

    [GeneratedRegex(@"^ {2}atray (?<name>[a-z-]+)(?: \| (?<name>[a-z-]+))*(?= |$)")]
    private static partial Regex Begins();
}
