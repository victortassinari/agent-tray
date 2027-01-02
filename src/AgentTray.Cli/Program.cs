using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentTray.Core;

const string help = """
    atray: controls Agent Tray. Whatever the window does can be done here.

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
      atray list                                   agents and terminals, with their status
      atray open [folder] [--cli C, or the same as the agent that opens it | --cli shell, without an agent] [--name "My project"] [--group Work] [--model opus]
                 [--permission safe|auto|full] [--resume <conversation>] [--hidden | --visible] [--startup] [--keep-open]
                 [--account <of claude-swap, or of Codex>] [--host <SSH name; the folder is there>]
      atray send <id> <text>                       types a task there when it is free, and prints the id of the task (- reads it from standard input)
      atray wait <task or terminal> [--timeout 90] waits, in seconds, for it to end, and prints its last answer
      atray question <text>                        run inside a terminal: asks the owner by message, and the answer is typed there (- reads it from standard input)
      atray result <task or terminal>              the last answer, without waiting
      atray peek <id>                              what its screen shows now
      atray recent                                 past conversations, to use with --resume
      atray show | hide | close <id>               the id is in `list`
      atray stop <id>                              ends what it is doing now, as Esc does; it stays open
      atray attach <id>                            sees it in this terminal (Linux; Ctrl+] leaves it running)
      atray edit <id> [--name N] [--group G] [--model M] [--permission P] [--startup on|off] [--hibernate on|off]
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

    --json prints the answer as JSON. An empty value ("") clears an option. Exit codes: 0 done, 1 refused, 2 not running, 3 not finished (wait).
    """;

Console.OutputEncoding = Encoding.UTF8;
var json = args.Contains("--json");
args = [.. args.Where(a => a != "--json")];
if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { Console.WriteLine(help); return 0; }

string? Option(string name) { var i = Array.IndexOf(args, name); return i < 0 ? null : i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"{name} needs a value."); }
bool? Switch(string name) => Option(name) is { } v ? OnOff(v) : null;
string Needs(int i) => args.Length > i && !args[i].StartsWith("--") ? args[i] : throw new ArgumentException("Something is missing. See: atray help");
// Not the code page of the console: whoever writes to a program writes UTF-8.
// The output is taken before the console is left.
static int Tell(nint window) { using var o = Console.OpenStandardOutput(); o.Write(Encoding.ASCII.GetBytes(window.ToString())); return 0; }
static int PrintText(string? text) { if (text is null) return 1; using var o = Console.OpenStandardOutput(); o.Write(Encoding.UTF8.GetBytes(text)); return 0; }
static string Input() { using var r = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)); return r.ReadToEnd(); }
string Words(int from) => args.Length > from && args[from] == "-" ? Input() : args.Length > from ? string.Join(' ', args.Skip(from)) : throw new ArgumentException("Something is missing. See: atray help");
static bool OnOff(string v) => v.ToLowerInvariant() switch { "on" or "true" or "yes" => true, "off" or "false" or "no" => false, _ => throw new ArgumentException($"Use on or off, not {v}.") };
static string? Clear(string? v) => string.IsNullOrWhiteSpace(v) ? null : v;
async Task<StateView> State() => (await Ask(new() { Command = "state" })).State!;

// An answer that is an error ends here, with its words.
async Task<Response> Ask(Request q)
{
    var r = await Channel.Send(q, 3000);
    return r.Ok ? r : throw new ArgumentException(r.Error);
}

int Print(Response r, Action? text = null)
{
    if (json) Console.WriteLine(JsonSerializer.Serialize(r, WireJson.Default.Response));
    else if (text is not null) text();
    else Console.WriteLine(r.Id ?? "ok");
    return 0;
}

// Only what is over is the answer; anything else is said apart, for whoever reads the output.
int Told(Response r)
{
    var t = r.Task!;
    Print(r, () =>
    {
        if (t.State == "done") Console.WriteLine(t.Answer);
        else Console.Error.WriteLine(t.State switch
        {
            "asking" => $"It is stopped at a question that only the owner answers, on the screen or, where approvals by message are on, from the phone:\n{t.Question}", "closed" => t.Answer ?? "The terminal was closed before it ended.",
            "queued" => "Not typed yet: the terminal is not free.", _ => "Still working.",
        });
    });
    return t.State switch { "done" => 0, "closed" => 1, _ => 3 };
}

void Known(int from, params string[] names)
{
    foreach (var a in args.Skip(from).Where(a => a.StartsWith("--") && !names.Contains(a))) throw new ArgumentException($"Unknown option: {a}. See: atray help");
}

void List(StateView s)
{
    foreach (var i in s.Items) Console.WriteLine($"{i.Id,-14} {i.Kind,-9} {i.Cli,-9} {i.Status,-8} {(i.Group.Length > 0 ? i.Group : "-"),-16} {i.Name}  ({(i.Host is null ? "" : i.Host + ":")}{i.Folder}){(i.Account is null ? "" : $"  [{i.Account}]")}{(i.OpenedBy is null ? "" : $"  by {i.OpenedBy}")}{(i.Task is null ? "" : $"  task: {i.Task}")}");
}

static void Spent(Response r, string[] by)
{
    if (r.Usage!.Count == 0) { Console.WriteLine("Nothing was spent in these days, by what is written."); return; }
    static string Short(long n) => FormattableString.Invariant(n switch { >= 999_950_000 => $"{n / 1e9:0.0}G", >= 999_950 => (FormattableString)$"{n / 1e6:0.0}M", >= 1000 => $"{n / 1e3:0.0}k", _ => $"{n}" });
    string[][] rows = [[.. by, "answers", "input", "cached", "output", "tokens/s"],
        .. r.Usage.Select(u => (string[])[.. u.Of.Select(o => o ?? "-"), $"{u.Answers}", Short(u.Input + u.CacheWrite), Short(u.CacheRead), Short(u.Output), u.Speed is { } s ? (u.AtLeast ? ">" : "") + s.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "-"])];
    var wide = Enumerable.Range(0, rows[0].Length).Select(i => rows.Max(x => x[i].Length)).ToList();
    foreach (var row in rows) Console.WriteLine(string.Join("  ", row.Select((c, i) => i < by.Length ? c.PadRight(wide[i]) : c.PadLeft(wide[i]))).TrimEnd());
    if (r.Usage.Any(u => u.AtLeast)) Console.WriteLine("> the time of the tools is together, so the model is faster than that.");
    if (r.Text is { } more) Console.WriteLine(more);
}

static void Left(List<QuotaView> all)
{
    var now = DateTimeOffset.Now;
    string At(DateTimeOffset t) => t <= now ? "now" : $"{t.LocalDateTime:yyyy-MM-dd HH:mm} (in {Quotas.Span(t - now)})";
    var told = all.Where(q => q.Status != QuotaView.Unsupported).ToList();
    var wide = told.Select(q => (q.Account ?? "").Length).DefaultIfEmpty(0).Max();
    foreach (var q in told)
    {
        var parts = new List<string>();
        DateTimeOffset? last = null;
        foreach (var l in q.Limits)
        {
            // Limits that start again together say it once.
            var again = l.ResetsAt is { } at && l.Used > 0 && at != last ? $", resets {At(at)}" : "";
            if (again.Length > 0) last = l.ResetsAt;
            parts.Add($"{(l.Scope is null ? "" : l.Scope + " ")}{l.Window} {Quotas.Percent(l.Used)}%{again}");
        }
        if (q.Detail is { } why) parts.Add(why);
        if (q.ReadAt is { } read && now - read > TimeSpan.FromMinutes(15)) parts.Add($"read {Quotas.Span(now - read)} ago");
        if (q.Status != QuotaView.Login && q.LoginEndsAt is { } ends && ends - now < TimeSpan.FromDays(3)) parts.Add($"sign in again by {At(ends)}");
        var state = q.Status switch { QuotaView.Full => "FULL", QuotaView.Login => "SIGN IN", QuotaView.Unavailable => "unknown", _ => $"{100 - Quotas.Percent(100 - q.Free!.Value)}% free" };
        Console.WriteLine($"{q.Cli,-9} {(q.Active ? "*" : " ")} {(q.Account ?? "-").PadRight(wide)}  {state,-9} {string.Join("  |  ", parts)}".TrimEnd());
    }
    if (told.Any(q => q.Active)) Console.WriteLine("* used by what does not choose an account. The percentages are of what was used.");
    if (all.Where(q => q.Status == QuotaView.Unsupported).ToList() is { Count: > 0 } none) Console.WriteLine($"No quota to read: {string.Join(", ", none.Select(q => q.Detail is null ? q.Cli : $"{q.Cli} ({q.Detail})"))}");
}

string[] agentOptions = ["--name", "--about", "--group", "--cli", "--model", "--effort", "--permission", "--account", "--timeout", "--enabled", "--browser", "--browser-port", "--browser-keep-open", "--conversation", "--project", "--service", "--messages-per-day", "--tokens-per-day", "--daily-tokens", "--limit-text", "--new-group", "--grant"];

void Change(AgentConfig c)
{
    Known(2, agentOptions);
    c.Name = Option("--name") ?? c.Name;
    c.Description = Option("--about") ?? c.Description;
    c.Group = Option("--group") ?? c.Group;
    if (Option("--cli") is { } cli && cli != c.Cli) (c.Cli, c.Account) = (cli, null); // the accounts of one are not the ones of the other
    if (Option("--model") is { } model) c.Model = Clear(model);
    if (Option("--effort") is { } effort) c.Effort = Clear(effort);
    if (Option("--account") is { } account) c.Account = Clear(account);
    c.Permission = Permission(Option("--permission")) ?? c.Permission;
    if (Option("--timeout") is { } t) c.TimeoutMinutes = int.TryParse(t, out var m) && m > 0 ? m : throw new ArgumentException("--timeout is in minutes.");
    c.Enabled = Switch("--enabled") ?? c.Enabled;
    if (Switch("--browser") is { } on) (c.Browser ??= new()).Enabled = on;
    if (Option("--browser-port") is { } port) (c.Browser ??= new()).Port = int.TryParse(port, out var p) ? p : throw new ArgumentException("--browser-port is a number.");
    if (Switch("--browser-keep-open") is { } keep) (c.Browser ??= new()).KeepOpen = keep;
    if (Option("--conversation") is { } talk) { if (Clear(talk) is null) c.Inbox = null; else (c.Inbox ??= new()).Conversation = talk; }
    if (Option("--project") is { } project && c.Inbox is not null) c.Inbox.Project = project;
    if (Switch("--service") is { } service) (c.Service ??= new()).Enabled = service;
    int Count(string v) => int.TryParse(v, out var n) && n > 0 ? n : throw new ArgumentException("The limits are numbers above zero.");
    if (Option("--messages-per-day") is { } messages) (c.Service ??= new()).MessagesPerDay = Count(messages);
    if (Option("--tokens-per-day") is { } tokens) (c.Service ??= new()).TokensPerDay = Count(tokens);
    if (Option("--daily-tokens") is { } daily) c.DailyTokens = daily is "off" or "" ? 0 : Count(daily);
    if (Option("--limit-text") is { } limit) (c.Service ??= new()).LimitText = limit;
}

static string? Permission(string? p) => p is null or Permissions.Safe or Permissions.Auto or Permissions.Full ? p : throw new ArgumentException($"Unknown permission: {p}. Use safe, auto or full.");

try
{
    switch (args[0])
    {
        case "start":
        {
            try { await Channel.Send(new() { Command = "state" }, 300); return Print(new()); } catch (TimeoutException) { }
            var exe = Path.Combine(AppContext.BaseDirectory, "AgentTray" + (OperatingSystem.IsWindows() ? ".exe" : ""));
            if (!File.Exists(exe)) throw new ArgumentException($"The program is not here: {exe}");
            // It must not keep the output of this command open: whoever reads it would wait for the end of Agent Tray.
            Process.Start(OperatingSystem.IsWindows() ? new ProcessStartInfo(exe, ["--quiet"]) { UseShellExecute = true }
                : new ProcessStartInfo("/bin/sh", ["-c", "\"$0\" --quiet </dev/null >/dev/null 2>&1 &", exe]) { UseShellExecute = false })?.WaitForExit(OperatingSystem.IsWindows() ? 0 : 5000);
            await Channel.Send(new() { Command = "state" }, 20_000);
            return Print(new());
        }
        case "list": { var s = await State(); return Print(new() { State = s }, () => List(s)); }
        case "status":
        {
            var s = await State();
            return Print(new() { State = s }, () =>
            {
                Console.WriteLine(TrayMenu.Summary(s).Tip.Replace("\n", " · "));
                Console.WriteLine($"CLIs: {string.Join(", ", s.Clis)}\nAccounts: {string.Join(", ", s.Accounts)}\nCodex accounts: {string.Join(", ", s.CodexAccounts)}\nComputers: {string.Join(", ", s.Hosts)}");
                if (s.InboxProblem.Length > 0) Console.WriteLine($"Inbox: {s.InboxProblem}");
                List(s);
            });
        }
        case "open":
            Known(1, "--cli", "--name", "--group", "--model", "--permission", "--resume", "--hidden", "--visible", "--startup", "--keep-open", "--account", "--host");
            return Print(await Ask(new()
            {
                Command = "open", Flag = args.Contains("--hidden") || (!args.Contains("--visible") && (await State()).Settings.OpenHidden),
                Session = new()
                {
                    Folder = Option("--host") is null ? Path.GetFullPath(args.Length > 1 && !args[1].StartsWith("--") ? args[1] : ".") : Needs(1), Host = Option("--host"), Account = Option("--account"), Cli = Option("--cli") ?? "", Name = Option("--name") ?? "",
                    Group = Option("--group") ?? "", Model = Option("--model"), Permission = Permission(Option("--permission")) ?? "", SessionId = Option("--resume"), OpenAtStartup = args.Contains("--startup"), Hibernates = !args.Contains("--keep-open"),
                },
            }));
        case "codex-account":
        {
            Known(2, "--login", "--current");
            var (name, current) = (Needs(1), args.Contains("--current"));
            if (current && args.Contains("--login")) throw new ArgumentException("--current is the account that Codex already uses: it is signed in to already.");
            var folder = CodexAccounts.Create(name, current);
            if (args.Contains("--login"))
            {
                var start = new ProcessStartInfo(Cli.Get("codex").Find() ?? throw new ArgumentException("Codex was not found in PATH."), ["login"]) { UseShellExecute = false };
                start.Environment["CODEX_HOME"] = folder;
                using var login = Process.Start(start)!;
                await login.WaitForExitAsync();
                if (login.ExitCode != 0) throw new ArgumentException("Codex did not sign in.");
            }
            return Print(new(), () => Console.WriteLine(current || args.Contains("--login") || File.Exists(Path.Combine(folder, "auth.json")) ? $"{name}: {folder}" : $"{name}: {folder}\nSign in to it with: atray codex-account {name} --login"));
        }
        case "send": return Print(await Ask(new() { Command = "send", Id = Needs(1), Text = Words(2) }));
        case "wait":
        {
            Known(2, "--timeout");
            var end = DateTime.UtcNow.AddSeconds(Option("--timeout") is { } t ? int.TryParse(t, out var n) && n > 0 ? n : throw new ArgumentException("--timeout is in seconds.") : 90);
            while (true)
            {
                var r = await Ask(new() { Command = "task", Id = Needs(1), Flag = true });
                if (r.Task!.State is "done" or "closed" or "asking" || DateTime.UtcNow >= end) return Told(r);
                await Task.Delay(2000);
            }
        }
        case "result": return Told(await Ask(new() { Command = "task", Id = Needs(1) }));
        case "peek": { var r = await Ask(new() { Command = "peek", Id = Needs(1) }); return Print(r, () => Console.WriteLine(r.Screen!.TrimEnd())); }
        case "recent":
        {
            var r = await Ask(new() { Command = "recent" });
            return Print(r, () => { foreach (var c in r.Recent!) Console.WriteLine($"{c.SessionId}  {c.At:yyyy-MM-dd HH:mm}  {c.Title}  ({c.Folder})"); });
        }
        case "hide" when args.Contains("--all"): return Print(await Ask(new() { Command = "hide-all" }));
        case "close": { var r = await Ask(new() { Command = "close", Id = Needs(1) }); return Print(r, r.Text is { } more ? () => Console.WriteLine(more) : null); }
        case "show" or "hide" or "forget": return Print(await Ask(new() { Command = args[0], Id = Needs(1) }));
        case "attach":
        {
            var (exe, how) = Desktop.Current.AttachCommand(Needs(1)) ?? throw new ArgumentException(OperatingSystem.IsLinux() ? "This terminal is not open." : "Only on Linux. Here, use: atray show " + args[1]);
            using var p = Process.Start(new ProcessStartInfo(exe, how) { UseShellExecute = false })!;
            Console.CancelKeyPress += (_, e) => e.Cancel = true; // Ctrl+C is for the program inside
            p.WaitForExit();
            return p.ExitCode;
        }
        case "edit":
        {
            Known(2, "--name", "--group", "--model", "--permission", "--startup", "--hibernate");
            var i = (await State()).Items.FirstOrDefault(x => x.Id == Needs(1) && x.Kind == "terminal") ?? throw new ArgumentException("There is no terminal with this id.");
            return Print(await Ask(new()
            {
                Command = "save", Id = i.Id,
                Session = new() { Name = Option("--name") ?? i.Name, Group = Option("--group") ?? i.Group, Model = Option("--model") is { } m ? Clear(m) : i.Model, Permission = Permission(Option("--permission")) ?? "", OpenAtStartup = Switch("--startup") ?? i.OpenAtStartup, Hibernates = Switch("--hibernate") ?? i.Hibernates },
            }));
        }
        case "new-agent": { var c = new AgentConfig { Name = Needs(1) }; Change(c); var r = await Ask(new() { Command = "create-agent", Agent = c, Text = Clear(Option("--new-group")) }); return Print(r, r.Text is { } less ? () => Console.WriteLine($"{r.Id}\n{less}") : null); }
        case "edit-agent":
        {
            var r = await Ask(new() { Command = "agent", Id = Needs(1) });
            Change(r.Agent!);
            // Saving gives the agent all that is there, also what somebody else wrote in the file. The code says that this is what was read.
            var at = Array.IndexOf(args, "--grant");
            var code = at >= 0 && at + 1 < args.Length && !args[at + 1].StartsWith("--") ? args[at + 1] : null;
            if (r.Text is { } wants && (code is null || !wants.EndsWith(" " + code))) throw new ArgumentException(code is null ? wants : "That code is not of what it asks for now, so nothing was granted.\n" + wants);
            if (at >= 0 && r.Text is null) throw new ArgumentException("It asks for nothing beyond what it has.");
            var given = await Ask(new() { Command = "save-agent", Id = args[1], Agent = r.Agent, Grant = code });
            return Print(given, given.Text is { } what ? () => Console.WriteLine($"ok\n{what}") : null);
        }
        case "agent":
        {
            var r = await Ask(new() { Command = "agent", Id = Needs(1) });
            return Print(r, () => Console.WriteLine($"{r.Id}\n{JsonSerializer.Serialize(r.Agent!, FileJson.Default.AgentConfig)}{(r.Text is { } wants ? "\n" + wants : "")}"));
        }
        case "activity":
        {
            var r = await Ask(new() { Command = "agent", Id = Needs(1) });
            return Print(r, () => { foreach (var e in r.Activity!.TakeLast(30)) Console.WriteLine($"{e.At:yyyy-MM-dd HH:mm:ss} {e.Kind,-5} {e.Text.ReplaceLineEndings(" ")}"); });
        }
        case "messages":
        {
            var r = await Ask(new() { Command = "messages", Text = args.Skip(1).FirstOrDefault(a => a != "--all"), Flag = args.Contains("--all") });
            return Print(r, () =>
            {
                foreach (var m in r.Steps!.GroupBy(s => s.Id))
                {
                    Console.WriteLine($"{m.Key}  {m.Select(s => s.From).FirstOrDefault(f => f.Length > 0)}");
                    foreach (var s in m) Console.WriteLine($"  {s.At:yyyy-MM-dd HH:mm:ss}  {s.What,-9}  {s.Who}{(s.Why is null ? "" : (s.Who is null ? "" : ": ") + s.Why)}");
                }
                if (r.Steps!.Count == 0) Console.WriteLine("No messages.");
            });
        }
        case "message": { var r = await Ask(new() { Command = "message", Id = Needs(1) }); return Print(r, () => Console.WriteLine(r.Text)); }
        case "reply": { var r = await Ask(new() { Command = "reply", Id = Needs(1), Text = Words(2) }); return Print(r, r.Text is null ? null : () => Console.WriteLine(r.Text)); }
        // These are used by Agent Tray itself. For anyone else they would be a way around what it checks.
        case "window" or "trust" or "retry" or "escape" or "type" or "slip" or "screen" or "screens" or "caret" or "console" or "answer" when !Ours(): throw new ArgumentException("Only Agent Tray uses this. See: atray help");
        case "window": return OperatingSystem.IsWindows() ? Tell(Native.WindowOfConsole(int.Parse(Needs(1)))) : 1;
        case "trust": return OperatingSystem.IsWindows() && Native.Trust(int.Parse(Needs(1))) ? 0 : 1;
        case "retry": return OperatingSystem.IsWindows() && Native.Retry(int.Parse(Needs(1))) ? 0 : 1;
        case "escape": return OperatingSystem.IsWindows() && Native.Escape(int.Parse(Needs(1)), Needs(2)) ? 0 : 1;
        case "type": return OperatingSystem.IsWindows() && Native.Type(int.Parse(Needs(1)), Input()) ? 0 : 1;
        case "slip": return OperatingSystem.IsWindows() ? Native.Slip(int.Parse(Needs(1)), Needs(2), Input()) switch { Slipped.Sent => 0, Slipped.NotNow => 3, _ => 4 } : 1;
        case "screen": return OperatingSystem.IsWindows() ? PrintText(Native.Screen(int.Parse(Needs(1)))) : 1;
        case "screens":
        {
            if (!OperatingSystem.IsWindows()) return 1;
            using var o = Console.OpenStandardOutput(); // before the first console: it goes from one to the next
            foreach (var pid in args.Skip(1).Select(int.Parse)) { o.Write(Encoding.UTF8.GetBytes(ScreenState.Line(pid, Native.Screen(pid)))); o.Flush(); }
            return 0;
        }
        case "caret": return OperatingSystem.IsWindows() ? PrintText(Native.Caret(int.Parse(Needs(1)))) : 1;
        case "console":
        {
            if (!OperatingSystem.IsWindows()) return 1;
            using var typed = Console.OpenStandardInput();
            using var shown = Console.OpenStandardOutput();
            Native.Mirror(int.Parse(Needs(1)), typed, shown);
            return 0;
        }
        case "answer": return OperatingSystem.IsWindows() && (int.TryParse(Needs(3), out var option) ? Native.Choose(int.Parse(Needs(1)), Needs(2), option, args.ElementAtOrDefault(4) ?? "claude") : Native.Answer(int.Parse(Needs(1)), Needs(2), Needs(3) == "yes")) ? 0 : 1;
        case "models":
        {
            var clis = args.Length > 1 ? [args[1]] : (await State()).Clis;
            var all = new List<string>();
            foreach (var c in clis)
            {
                var r = await Ask(new() { Command = "models", Id = c });
                all.AddRange(r.Models!.Select(m => clis.Count > 1 ? $"{c,-9} {m}" : m));
            }
            return Print(new() { Models = all }, () => { foreach (var m in all) Console.WriteLine(m); });
        }
        case "quotas" or "usage":
        {
            Known(1, "--fresh");
            Response r;
            try { r = await Ask(new() { Command = "quotas", Flag = args.Contains("--fresh") }); }
            catch (TimeoutException) { r = new() { Quotas = await Quotas.Read() }; } // it does not need Agent Tray to be open
            return Print(r, () => Left(r.Quotas!));
        }
        case "stats":
        {
            Known(1, "--by", "--days", "--since");
            var (by, since) = (Option("--by") ?? "who", Option("--since") ?? Option("--days"));
            Response r;
            try { r = await Ask(new() { Command = "stats", Text = by, Id = since }); }
            catch (TimeoutException) { r = new() { Usage = new Store().Usage.Of(Usage.By(by), Usage.Since(since)) }; }
            return Print(r, () => Spent(r, Usage.By(by)));
        }
        // Claude Code runs it before a box of questions. It says nothing to Agent Tray, and what it reads is only of who runs it.
        case "question-box": { using var given = new StreamReader(Console.OpenStandardInput()); Console.Write(LastSpoke.Hook(given.ReadToEnd())); return 0; }
        case "question": { var r = await Ask(new() { Command = "question", Text = Words(1) }); return Print(r, () => Console.WriteLine(r.Text)); }
        case "ask": return Print(await Ask(new() { Command = "ask", Id = Needs(1), Text = Words(2) }));
        case "stop": { var r = await Ask(new() { Command = "stop", Id = Needs(1) }); return Print(r, r.Text is { } how ? () => Console.WriteLine(how) : null); }
        case "schedule":
        {
            if (Option("--remove") is { } gone) return Print(await Ask(new() { Command = "unschedule", Id = gone }));
            if (Option("--on") is { } on) return Print(await Ask(new() { Command = "routine", Id = on, Flag = true }));
            if (Option("--off") is { } off) return Print(await Ask(new() { Command = "routine", Id = off }));
            // The words of the task, without the options and their values.
            string[] options = ["--conversation", "--model", "--effort", "--cli", "--check", "--daily-tokens"];
            var words = args.Skip(1).Where((a, i) => !options.Contains(a) && !options.Contains(args[i])).ToList();
            if (words.Count == 0) { var all = await Ask(new() { Command = "scheduled" }); return Print(all, () => Console.WriteLine(all.Text)); }
            const string use = "Use: atray schedule <agent or terminal> <08:00 or 30m> <daily, weekdays or mon,wed,fri> <what to do>. See: atray help";
            if (Agenda.Parse(words.Skip(1).ToList()) is not { Text.Length: > 0 } said || said.Days is null && Agenda.Minutes(said.At) is null) throw new ArgumentException(use);
            var hours = said.Hours is { } h ? Agenda.Hours(h) : null;
            return Print(await Ask(new()
            {
                Command = "schedule", Text = said.Days ?? "daily", Schedule = new()
                {
                    Agent = words[0], At = said.At, From = hours?.From, To = hours?.To, Text = said.Text == "-" ? Input() : said.Text, Conversation = Option("--conversation"), Model = Option("--model"), Effort = Option("--effort"),
                    Cli = Option("--cli"), Check = Option("--check") is { } file ? Path.GetFullPath(file) : null,
                    Limit = Option("--daily-tokens") is not { } n ? 0 : long.TryParse(n, out var most) ? most : throw new ArgumentException($"This is not a number of tokens: {n}"),
                },
            }));
        }
        case "new": return Print(await Ask(new() { Command = "new-conversation", Id = Needs(1) }));
        case "browser": return Print(await Ask(new() { Command = args.Contains("--close") ? "close-browser" : "browser", Id = Needs(1), Flag = args.Contains("--hide") }));
        case "routes":
        {
            var r = await Ask(new() { Command = "conversations" });
            return Print(r, () =>
            {
                foreach (var c in r.Conversations!) Console.WriteLine($"{c.Account,-14} {c.Channel,-9} {(c.Alias.Length > 0 ? c.Alias : "--others"),-22} {c.Kind,-7} {(c.Agent.Length > 0 ? "-> " + c.Agent : "-")}{(c.Permission is null ? "" : $" ({c.Permission} at most)")}  {c.Label}");
            });
        }
        case "route":
        {
            Known(2, "--others", "--remove", "--permission");
            var others = args.Contains("--others");
            var words = args.Skip(2).Where((a, i) => !a.StartsWith("--") && args[i + 1] != "--permission").ToList();
            var remove = args.Contains("--remove");
            if (words.Count != (others ? 0 : 1) + (remove ? 0 : 1)) throw new ArgumentException("Something is missing. See: atray help");
            var r = await Ask(new() { Command = "route", Route = new() { Account = Needs(1), Conversation = others ? "" : words[0], Agent = remove ? "" : words[^1], Permission = Permission(Option("--permission")) } });
            return Print(r, () => Console.WriteLine(r.Text is { } careful ? $"ok\n{careful}" : "ok"));
        }
        case "web" when args.Contains("--help"): Console.WriteLine(help[help.IndexOf("    The web panel", StringComparison.Ordinal)..help.IndexOf("    Groups", StringComparison.Ordinal)]); return 0;
        case "web":
        {
            Known(1, "--no-open", "--passing");
            async Task<int> Set(Action<Settings> change) { var s = (await State()).Settings; change(s); return Print(await Ask(new() { Command = "settings", Settings = s })); }
            switch (args.ElementAtOrDefault(1))
            {
                case "on" or "off": return await Set(s => s.WebPanel = args[1] == "on");
                case "port": return await Set(s => s.WebPort = int.TryParse(Needs(2), out var n) ? n : throw new ArgumentException("The port is a number."));
                case "allow": return await Set(s => s.WebHosts.Add(Needs(2)));
                case "refuse": return await Set(s => s.WebHosts.RemoveAll(h => h.Equals(Needs(2), StringComparison.OrdinalIgnoreCase)));
                case "revoke": { var r = await Ask(new() { Command = "web-revoke", Id = Needs(2) }); return Print(r, () => Console.WriteLine(r.Text == "0" ? "There is no browser with this id." : "ok")); }
                case "devices":
                {
                    var r = await Ask(new() { Command = "web" });
                    return Print(r, () =>
                    {
                        foreach (var d in r.Web!.Devices) Console.WriteLine($"{d.Id,-14} {d.Seen.LocalDateTime:yyyy-MM-dd HH:mm}  {d.Name}");
                        if (r.Web.Devices.Count == 0) Console.WriteLine("No browser signed in.");
                    });
                }
                case null or "--no-open" or "--passing":
                {
                    var r = await Ask(new() { Command = "web-start", Flag = args.Contains("--passing") });
                    var link = RemotePanel.Link(r.Web!.Port, r.Web.Code);
                    return Print(r, () =>
                    {
                        Console.WriteLine($"{link}\n\nThe code is good for one sign-in, for ten minutes. It listens only on this computer: from another one, use\n  atray connect <SSH name of this computer>\nor  ssh -L {r.Web.Port}:127.0.0.1:{r.Web.Port} <this computer>  and the address above.");
                        if (!args.Contains("--no-open") && Desktop.Current.HasScreen && !Console.IsOutputRedirected) Desktop.Browse(link);
                    });
                }
                default: throw new ArgumentException($"Unknown option: {args[1]}. See: atray help");
            }
        }
        case "connect":
        {
            Known(2, "--setup", "--no-open");
            var host = Needs(1);
            if (args.Contains("--setup"))
            {
                await RemotePanel.Prepare(host, q => { Console.Write($"{q} [Y/n] "); return Console.ReadLine() is { } said && said.Trim().ToLowerInvariant() is "" or "y" or "yes" or "s" or "sim"; }, Console.WriteLine);
                return 0;
            }
            using var panel = await RemotePanel.Open(host, asks: !Console.IsInputRedirected);
            Console.WriteLine(panel.Entrance);
            Console.Error.WriteLine($"{host} is open at this address until Ctrl+C.");
            if (!args.Contains("--no-open") && Desktop.Current.HasScreen) Desktop.Browse(panel.Entrance);
            var over = new TaskCompletionSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; over.TrySetResult(); };
            if (await Task.WhenAny(over.Task, panel.Ended) != over.Task) return Fail($"The connection with {host} ended.", 1);
            return 0;
        }
        case "quit": return Print(await Ask(new() { Command = "quit" }));
        case "groups":
        {
            var s = await State();
            return Print(new() { State = s }, () => { foreach (var g in s.Settings.Groups) Console.WriteLine($"{g.Name,-20} {g.Color}  {string.Join("  ", g.Folders)}"); });
        }
        case "walls":
        {
            Known(1);
            var s = await State();
            string Called(string who) => who == Walls.Others ? "others" : who == Walls.Group ? "no-group" : who.StartsWith(Walls.Group) ? who[Walls.Group.Length..] : s.Items.FirstOrDefault(i => i.Id == who[(who.IndexOf(':') + 1)..]) is { } i ? $"{i.Name} ({who})" : who;
            return Print(new() { State = s }, () =>
            {
                if (s.Settings.Walls is not { Count: > 0 } all) Console.WriteLine("No rules, or none that you may see. Without one, each may do whatever its permission lets it.");
                else foreach (var w in all) Console.WriteLine($"{Called(w.Of),-30} from {(w.From == w.Of ? "self" : Called(w.From)),-30} {(w.Allow.Count == 0 ? "none" : string.Join(",", w.Allow))}");
            });
        }
        case "wall":
        {
            Known(2, "--from", "--allow");
            var v = await State();
            var s = v.Settings;
            string Who(string who) => who == "no-group" ? Walls.Group : who.StartsWith(Walls.Group) || who.StartsWith(Walls.Agent) || who.StartsWith(Walls.Terminal) ? who
                : s.Groups.FirstOrDefault(g => g.Name.Equals(who, StringComparison.OrdinalIgnoreCase)) is { } g ? Walls.Group + g.Name
                : v.Items.FirstOrDefault(i => i.Id.Equals(who, StringComparison.OrdinalIgnoreCase)) is { } i ? (i.Kind == "agent" ? Walls.Agent : Walls.Terminal) + i.Id
                : throw new ArgumentException($"There is no group, agent or terminal called {who}.");
            var of = Who(Needs(1));
            var from = Option("--from") is not { } f || f == Walls.Others ? Walls.Others : f == "self" ? of.StartsWith(Walls.Group) ? of : throw new ArgumentException("self is for a group.") : Who(f);
            var allow = Option("--allow") ?? throw new ArgumentException("Say what is allowed, with --allow. See: atray help");
            s.Walls ??= [];
            s.Walls.RemoveAll(w => w.Of == of && w.From == from);
            if (allow != "default") s.Walls.Add(new() { Of = of, From = from, Allow = allow switch { "all" => [.. Walls.Words], "none" or "" => [], _ => Walls.Write(Walls.Read(allow.Split(','))) } });
            return Print(await Ask(new() { Command = "settings", Settings = s }));
        }
        case "reach":
        {
            var r = await Ask(new() { Command = "reach", Text = string.Join(' ', args.Skip(1)) });
            return Print(r, () => { foreach (var (pid, may) in r.Reach ?? []) Console.WriteLine($"{pid}: {(may.Count == 0 ? "none" : string.Join(",", may))}"); });
        }
        case "group":
        {
            Known(2, "--rename", "--color", "--folder", "--browser", "--browser-keep-open", "--remove");
            var name = Needs(1);
            var s = (await State()).Settings;
            var g = s.Groups.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (args.Contains("--remove")) { s.Groups.Remove(g ?? throw new ArgumentException($"There is no group called {name}.")); return Print(await Ask(new() { Command = "settings", Settings = s })); }
            if (g is null) s.Groups.Add(g = new() { Name = name });
            var old = g.Name;
            g.Name = Clear(Option("--rename")) ?? g.Name;
            g.Color = Option("--color") ?? g.Color;
            var folders = args.Select((a, i) => a == "--folder" && i + 1 < args.Length ? args[i + 1] : null).OfType<string>().ToList();
            if (folders.Count > 0) g.Folders = [.. folders.Where(f => f.Length > 0).Select(Path.GetFullPath)];
            if (Switch("--browser") is { } on) (g.Browser ??= new()).Enabled = on;
            if (Switch("--browser-keep-open") is { } keep) (g.Browser ??= new()).KeepOpen = keep;
            return Print(await Ask(new() { Command = "settings", Settings = s, Text = old, Id = g.Name }));
        }
        case "settings":
        {
            var view = await State();
            var s = view.Settings;
            if (args.Length == 1) return Print(new() { State = view }, () => Console.WriteLine($"startup: {(view.StartsWithWindows ? "on" : "off")}\n{JsonSerializer.Serialize(s, FileJson.Default.Settings)}"));
            var value = args.Length > 2 ? args[2] : throw new ArgumentException("Something is missing. See: atray help");
            string One(params string[] of) => of.Contains(value) ? value : throw new ArgumentException($"Use {string.Join(", ", of)}.");
            switch (args[1])
            {
                case "startup": return Print(await Ask(new() { Command = "startup", Flag = OnOff(value) }));
                case "agents-folder": s.AgentsFolder = Path.GetFullPath(value); break;
                case "courier-folder": s.CourierFolder = value.Length == 0 ? "" : Path.GetFullPath(value); break;
                case "restore": s.RestoreSessions = OnOff(value); break;
                case "restore-hidden": s.RestoreHidden = OnOff(value); break;
                case "continue": s.ContinueWork = OnOff(value); break;
                case "hibernate": s.HibernateAfter = value == "off" ? 0 : value == "on" ? new Settings().HibernateAfter : int.TryParse(value, out var minutes) ? minutes : throw new ArgumentException("Use on, off or a number of minutes."); break;
                case "open-hidden": s.OpenHidden = OnOff(value); break;
                case "trust-folders": s.TrustFolders = OnOff(value); break;
                case "terminal-permission": s.TerminalPermission = Permission(value)!; break;
                case "written-questions": s.WrittenQuestions = OnOff(value); break;
                case "approvals": s.Approvals = value == "off" ? null : new() { Account = value, Conversation = Needs(3) }; break;
                case "received": s.ReceivedAfter = value == "off" ? 0 : value == "on" ? new Settings().ReceivedAfter : int.TryParse(value, out var seconds) ? seconds : throw new ArgumentException("Use on, off or a number of seconds."); break;
                case "summary": s.SummaryAt = value == "off" ? "" : value; break;
                case "model":
                    if (args.Length < 4) throw new ArgumentException("Use: atray settings model <cli> <model>");
                    if (Clear(args[3]) is { } chosen) s.Models[Cli.Get(value).Id] = chosen; else s.Models.Remove(value);
                    break;
                case "theme": s.Theme = One("system", "light", "dark"); break;
                case "language": s.Language = One("system", "en", "pt"); break;
                default: throw new ArgumentException($"Unknown setting: {args[1]}. See: atray help");
            }
            return Print(await Ask(new() { Command = "settings", Settings = s }));
        }
        default: throw new ArgumentException($"Unknown command: {args[0]}. See: atray help");
    }
}
catch (TimeoutException) { return Fail("Agent Tray is not running. Start it with: atray start", 2); }
catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { return Fail(e.Message, 1); }

static bool Ours() => OperatingSystem.IsWindows() && Desktop.Current.Processes() is var all && all.TryGetValue(Environment.ProcessId, out var me) && all.TryGetValue(me.Parent, out var above)
    && above.Exe.StartsWith("AgentTray", StringComparison.OrdinalIgnoreCase);

int Fail(string message, int code)
{
    if (json) Console.WriteLine(JsonSerializer.Serialize(new Response { Ok = false, Error = message }, WireJson.Default.Response));
    else Console.Error.WriteLine(message);
    return code;
}
