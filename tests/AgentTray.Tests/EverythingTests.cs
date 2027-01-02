using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>Whatever a terminal asks is answered from any conversation of the owner, who saw all of it.</summary>
public sealed class EverythingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public EverythingTests() { _store = new(Path.Combine(_dir, "data")); Texts.Use("en"); }
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    private static readonly string Line = new('─', 90), Dashes = new('╌', 90);

    // ---------------------------------------------------------------- what is waiting, from the record of the conversation

    private static string Row(string type, object content, bool side = false) => JsonSerializer.Serialize(new { type, isSidechain = side, message = new { role = type, content } });
    private static object Use(string id, string name, object input) => new { type = "tool_use", id, name, input };
    private string Record(params string[] rows) { var f = Path.Combine(_dir, "talk.jsonl"); File.WriteAllLines(f, rows); return f; }
    private static List<PendingCall> Calls(params (string Tool, object Input)[] all) => [.. all.Select(x => new PendingCall(x.Tool, JsonSerializer.SerializeToElement(x.Input), "t" + x.Tool))];

    [Fact]
    public void What_has_no_result_yet_is_waiting()
    {
        var f = Record(
            Row("user", "earlier"), Row("assistant", new[] { Use("t0", "Bash", new { command = "cut by the person" }) }), Row("user", "go"),
            Row("assistant", new[] { Use("t1", "Bash", new { command = "ls" }) }), Row("assistant", new[] { Use("t2", "Bash", new { command = "git push" }) }),
            Row("user", new[] { new { type = "tool_result", tool_use_id = "t1", content = "ok" } }), "{\"type\":\"assistant\",\"message\":{\"cont");
        Assert.Equal(["git push"], Pending.Read(f).Select(p => p.Say("command")));
        // What a helper asks is in a file of its own.
        var helpers = Directory.CreateDirectory(Path.Combine(_dir, "talk", "subagents")).FullName;
        File.WriteAllLines(Path.Combine(helpers, "agent-1.jsonl"), [Row("assistant", new[] { Use("t3", "Bash", new { command = "rm x" }) }, true)]);
        Assert.Equal(["git push", "rm x"], Pending.Read(f).Select(p => p.Say("command")));
    }

    private static string CutCommand(params string[] tail) => $"{string.Join('\n', tail.Select(t => " │ " + t))}\n{Dashes}\n Do you want to proceed?\n ❯ 1. Yes\n   2. Yes, and don't ask again for: python *\n   3. No\n ↑ 54 more lines\n tab to amend · esc to cancel";

    [Fact]
    public void A_command_that_does_not_fit_is_found_by_its_end()
    {
        var command = string.Join(" &&\n", Enumerable.Range(1, 70).Select(i => $"python step.py --number {i}"));
        var q = ScreenQuestion.Read(CutCommand("python step.py --number 69 &&", "python step.py --number 70"))!;
        Assert.False(q.CanAllow);
        Assert.Equal(command, Pending.Of(q, Calls(("Bash", new { command = "ls" }), ("Bash", new { command })))!.Say("command"));
        Assert.Null(Pending.Of(q, Calls(("Bash", new { command = "ls" }))));
        Assert.Null(Pending.Of(q, []));
        // Two that end the same way: it is not known which one.
        Assert.Null(Pending.Of(q, Calls(("Bash", new { command }), ("Bash", new { command = "rm -rf / &&\n" + command }))));
    }

    [Fact]
    public void A_file_that_does_not_fit_is_found_by_its_name_and_its_lines()
    {
        var content = string.Join('\n', Enumerable.Range(1, 60).Select(i => $"line {i}"));
        var q = ScreenQuestion.Read($"  59 line 59\n  60 line 60\n{Dashes}\n Do you want to create big.txt?\n ❯ 1. Yes\n   2. Yes, and switch to accept edits\n   3. No\n ↑ 43 more lines\n tab to amend · esc to cancel")!;
        Assert.Equal(content, Pending.Of(q, Calls(("Write", new { file_path = @"C:\code\big.txt", content }), ("Write", new { file_path = @"C:\code\other.txt", content })))!.Say("content"));
        Assert.Null(Pending.Of(q, Calls(("Write", new { file_path = @"C:\code\big.txt", content = "something else" }))));
        Assert.Null(Pending.Of(q, Calls(("Write", new { file_path = @"C:\code\verybig.txt", content }))));
    }

    [Fact]
    public void What_is_not_proved_by_the_screen_is_not_known()
    {
        var q = ScreenQuestion.Read(CutCommand("python step.py --number 69 &&", "python step.py --number 70"))!;
        Assert.Null(Pending.Of(q, Calls(("Agent", new { prompt = "help" })))); // the helper that asks is waited for
        Assert.Null(Pending.Of(q, Calls(("WebFetch", new { url = "https://example.com" }))));
        var e = ScreenQuestion.Read($"  59 +new line\n  60  around\n{Dashes}\n Do you want to make this edit to a.txt?\n ❯ 1. Yes\n   2. No\n ↑ 43 more lines\n tab to amend · esc to cancel")!;
        Assert.NotNull(Pending.Of(e, Calls(("Edit", new { file_path = "/c/a.txt", old_string = "x", new_string = "new line\nand more" }))));
        Assert.Null(Pending.Of(e, Calls(("Edit", new { file_path = "/c/a.txt", old_string = "x", new_string = "harmless" }))));
        Assert.Null(Pending.Of(e, Calls(("Edit", new { file_path = "/c/a.txt", old_string = "x", new_string = "new line" }), ("Bash", new { command = "sed -i s/x/y/ a.txt" }))));
        var p = ScreenChoice.Read(LongPlan)!;
        Assert.Null(Pending.Of(p, Calls(("ExitPlanMode", new { plan = "Another plan" }))));
        Assert.Null(Pending.Of(ScreenChoice.Read(Several)!, Calls(("AskUserQuestion", new { questions = new[] { new { question = "Which city?" } } }))));
        using var half = JsonDocument.Parse("""{"command":"\ud83d"}""");
        Assert.Null(Pending.Of(q, [new("Bash", half.RootElement.Clone())]));
    }

    // ---------------------------------------------------------------- the lists of the other CLIs

    private static string Codex(int cursor = 1, bool cut = false) => $"""
          >_ OpenAI Codex (v0.180.0)

        › do it

          Would you like to run the following command?

          Environment: local

          Reason: Download a page

          $ curl -s https://example.com -o b.html{(cut ? "\n  [… 66 lines] ctrl+a view all" : "")}

        {(cursor == 1 ? "›" : " ")} 1. Yes, proceed (y)
        {(cursor == 2 ? "›" : " ")} 2. Yes, and don't ask again for commands that start with `curl -s
             https://example.com` (p)
        {(cursor == 3 ? "›" : " ")} 3. No, and tell Codex what to do differently (esc)

          Press enter to confirm or esc to cancel
        """;

    private static string Qwen(bool cut = false) => $"""
          > do it
          ? Shell curl -s https://example.com -o b.html (Download a page)

             curl -s https://example.com -o b.html{(cut ? "\n     ... last 46 lines hidden ..." : "")}

           Permitir a execução de: 'curl'?

           › 1. Sim, permitir uma vez
             2. Sempre permitir run 'curl *' commands neste projeto
             3. Não, sugerir alterações (esc)

          ⠏ Aguardando confirmação do usuário...
        """;

    [Fact]
    public void Reads_the_lists_of_Codex_and_Qwen()
    {
        var q = ScreenChoice.Read(Codex(2), "codex")!;
        Assert.Equal((3, 1, true), (q.Options.Count, q.Cursor, q.Whole));
        Assert.Equal([false, true, false], q.Options.Select(o => o.Lasts));
        Assert.Contains("$ curl -s https://example.com -o b.html", q.Text);
        Assert.Equal(q.Print, ScreenChoice.Read(Codex(), "codex")!.Print);
        Assert.False(ScreenChoice.Read(Codex(cut: true), "codex")!.Whole);
        q = ScreenChoice.Read(Qwen(), "qwen")!;
        Assert.Equal((3, 0, true), (q.Options.Count, q.Cursor, q.Whole));
        Assert.Equal([false, true, false], q.Options.Select(o => o.Lasts));
        Assert.False(ScreenChoice.Read(Qwen(true), "qwen")!.Whole);
        // Without its beginning, nobody knows what else it said.
        Assert.False(ScreenChoice.Read(Qwen()[Qwen().IndexOf("     curl", StringComparison.Ordinal)..], "qwen")!.Whole);
        // Of anything but a command, it is not known whether all of it is there.
        Assert.False(ScreenChoice.Read(Codex().Replace("run the following command", "make the following edits"), "codex")!.Whole);
        Assert.False(ScreenChoice.Read(Qwen().Replace("? Shell", "? Edit"), "qwen")!.Whole);
        Assert.Null(ScreenChoice.Read(Codex(), "opencode"));
        Assert.Null(ScreenChoice.Read(Codex()));
    }

    [Fact]
    public void An_option_that_lasts_is_pressed_only_when_it_is_the_one()
    {
        var print = ScreenChoice.Read(Codex(), "codex")!.Print;
        var (at, entered) = (1, false);
        Assert.True(ScreenChoice.Answer(() => entered ? "" : Codex(at), _ => Assert.Fail("moved"), () => Assert.Fail("chose"), () => Assert.Fail("left"), print, 2, 1, "codex", k => { if (k == "Down") at++; else entered = k == "Enter"; }));
        Assert.Equal(2, at);
        entered = false;
        Assert.True(ScreenChoice.Answer(() => entered ? "" : Codex(), _ => Assert.Fail("moved"), () => Assert.Fail("typed"), () => Assert.Fail("left"), print, 1, 1, "codex", k => entered = k == "Enter"));
    }

    // ---------------------------------------------------------------- from the phone

    private readonly List<(string Project, string Text)> _said = [];
    private readonly List<string> _files = [], _elsewhere = [];
    private readonly List<int> _chosen = [];
    private readonly List<bool> _pressed = [];
    private readonly List<(string? Terminal, QueuedMessage Message)> _given = [];
    private int _messages;
    private (string Project, string Text) Last { get { lock (_said) return _said[^1]; } }
    private string Id => Last.Project.Split(' ')[^1];
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken); Assert.True(done()); }

    private bool _broken;
    private Approvals Make(string screen, List<PendingCall>? calls = null, Handover file = Handover.Sent) => new(_store)
    {
        Where = () => new() { Account = "phone", Conversation = "home" }, Grace = TimeSpan.Zero, Screen = _ => screen, Look = l => l, Calls = _ => calls ?? [],
        Send = (project, _, text, _) => { lock (_said) _said.Add((project, text)); return Task.FromResult(Handover.Sent); },
        SendFile = (_, path, _, _) => { _files.Add(File.ReadAllText(path)); return Task.FromResult(file); },
        Reply = (_, text) => { lock (_elsewhere) _elsewhere.Add(text); return Task.CompletedTask; },
        Press = (_, _, yes) => { _pressed.Add(yes); return true; }, Choose = (_, _, option) => { _chosen.Add(option); return true; },
        Deliver = (l, m) => { if (_broken) throw new IOException("full"); Assert.Empty(_chosen); _given.Add((l.TrayId, m)); }, // kept before the question is left
    };

    private static LiveSession Stopped(string cli = "claude") => new() { Pid = 7, TrayId = "abc123", Cli = cli, Name = "Shop", Status = "waiting", Folder = "/", Args = [], StatusAt = 5 };

    private Incoming Message(string text, string? authority = "owner", string conversation = "home", string? quotes = null) => Incoming.Read(JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = $"m{++_messages}", ["authority"] = authority, ["conversation"] = conversation, ["account"] = "phone", ["text"] = text,
        ["for"] = new Dictionary<string, string> { ["agent"] = quotes is null ? "*" : "Agent Tray", ["project"] = quotes ?? "home" },
    }))!.Value;

    [Fact]
    public async Task The_owner_decides_from_any_conversation_with_the_name()
    {
        var a = Make(ApprovalTests.Command());
        await a.Watch([Stopped()]);
        var id = Id;
        Assert.False(a.Take(Message("approve " + id, "execute", "team")));
        Assert.False(a.Take(Message("approve " + id, null, "team")));
        Assert.False(a.Take(Message("yes", conversation: "team")));
        Assert.True(a.Take(Message("approve " + id, conversation: "team")));
        await Until(() => _elsewhere.Count == 1);
        Assert.Equal([true], _pressed);
        Assert.Equal($"✅ Approved: {id}", _elsewhere[0]); // others may be there: not who asked, nor what
        Assert.Single(_said);
    }

    [Fact]
    public async Task What_the_screen_cuts_is_shown_whole_and_can_be_approved()
    {
        var command = string.Join(" &&\n", Enumerable.Range(1, 40).Select(i => $"python step.py --number {i}"));
        var a = Make(CutCommand("python step.py --number 39 &&", "python step.py --number 40"), Calls(("Bash", new { command })));
        await a.Watch([Stopped()]);
        Assert.Single(_said);
        var id = Id;
        a.Take(Message("original " + id));
        await Until(() => Last.Text.Contains("still waits"));
        var all = string.Concat(_said.Select(s => s.Text));
        Assert.All(Enumerable.Range(1, 40), i => Assert.Contains($"--number {i}", all));
        a.Take(Message("approve " + id));
        await Until(() => _pressed.Count == 1);
        Assert.Empty(_files);
    }

    [Fact]
    public async Task What_the_screen_cuts_and_is_not_known_cannot_be_approved()
    {
        var a = Make(CutCommand("python step.py --number 39 &&", "python step.py --number 40"));
        await a.Watch([Stopped()]);
        a.Take(Message("approve " + Id));
        await Until(() => Last.Text.Contains("only be approved on the computer"));
        Assert.Empty(_pressed);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task What_is_too_long_for_messages_goes_in_a_file(bool there)
    {
        var content = string.Join('\n', Enumerable.Range(1, 900).Select(i => $"line {i}"));
        var a = Make("", file: there ? Handover.Sent : Handover.Later);
        var asked = a.Ask("Helper", Questions.Describe("Write", JsonSerializer.SerializeToElement(new { file_path = "/code/big.txt", content })), CancellationToken.None);
        await Until(() => _said.Count > 0);
        Assert.Empty(_files); // what it means, and the file when it is asked for
        a.Take(Message("original " + Id));
        await Until(() => _said.Count > 1);
        Assert.Contains("line 900", _files[0]);
        if (!there) // it may not be there yet
        {
            Assert.Contains("cannot be shown here", Last.Text);
            a.Take(Message("yes", quotes: "request " + Id));
            await Until(() => Last.Text.Contains("cannot be approved"));
            a.Take(Message("no", quotes: _said[0].Project));
            Assert.NotNull(await asked);
            return;
        }
        Assert.Contains("is in the file above", Last.Text);
        a.Take(Message("yes", quotes: "request " + Id));
        Assert.Null(await asked);
    }

    [Fact]
    public async Task What_has_a_password_never_goes_in_a_file()
    {
        var a = Make("");
        Assert.Contains("password", await a.Ask("Helper", "Bash\ncommand: login password=hunter22 " + string.Concat(Enumerable.Repeat("and more ", 900)), CancellationToken.None));
        Assert.Empty(_files);
        Assert.DoesNotContain("hunter22", string.Concat(_said.Select(s => s.Text)));
    }

    private static readonly string Several = $"{Line}\n  Ask  Features   Color   Submit\n\n  Which features?\n\n  ❯ 1. [ ] Alpha\n           First\n    2. [ ] Beta\n           Second\n\n  ↑/↓ to navigate · ←/→ to switch · space to toggle · esc to cancel";
    private static readonly List<PendingCall> Asked = Calls(("AskUserQuestion", new { questions = new object[] {
        new { question = "Which features?", multiSelect = true, options = new[] { new { label = "Alpha", description = "First" }, new { label = "Beta", description = "Second" } } },
        new { question = "Which color?", multiSelect = false, options = new[] { new { label = "Red", description = "" }, new { label = "Blue", description = "Calm" } } } } }));

    [Theory, InlineData("Alpha and Beta, blue", true), InlineData("@: Alpha and Beta, blue", false)]
    public async Task Several_questions_are_shown_whole_and_answered_in_words(string words, bool quote)
    {
        var a = Make(Several, Asked);
        await a.Watch([Stopped()]);
        Assert.Contains("(more than one may be chosen)", Last.Text);
        Assert.Contains("- Blue: Calm", Last.Text);
        Assert.Contains("write your answer", Last.Text);
        var id = Id;
        Assert.True(a.Take(Message(words.Replace("@", id), "execute", quotes: quote ? "request " + id : null)));
        await Until(() => _said.Count == 2);
        Assert.Empty(_given);
        Assert.True(a.Take(Message(words.Replace("@", id), quotes: quote ? "request " + id : null)));
        await Until(() => _given.Count == 1);
        Assert.Equal([0], _chosen); // left, and then typed
        Assert.Equal(("abc123", "phone/home"), (_given[0].Terminal, _given[0].Message.From));
        Assert.EndsWith("] Alpha and Beta, blue", _given[0].Message.Text);
        Assert.Contains("This is the answer", _given[0].Message.Text);
    }

    private static readonly string LongPlan = $"{new string('▔', 90)}\n   Ready to code?\n\n   Here is Claude's plan:\n  {Dashes}\n   Plan\n   1. Step 1\n   2. Step 2{new string(' ', 60)}↓\n  {new string('─', 86)}\n   Would you like to proceed?\n\n   ❯ 1. Yes, and use auto mode\n     2. Yes, manually approve edits\n     3. Tell Claude what to change\n\n   ctrl+g to edit in Notepad · esc to cancel";

    [Theory, InlineData("2", 2), InlineData("change step 3", 0), InlineData("1", 1), InlineData("9", -1), InlineData("yes", -1)]
    public async Task A_plan_is_shown_whole_and_says_which_option_is_for_more_than_this_time(string answer, int chosen)
    {
        var a = Make(LongPlan, Calls(("ExitPlanMode", new { plan = "# Plan\n" + string.Join('\n', Enumerable.Range(1, 50).Select(i => $"{i}. Step {i}")) })));
        await a.Watch([Stopped()]);
        Assert.Contains("1. Step 1\n", Last.Text); // how it begins
        Assert.Contains("*1*. Accepts, and then it works without asking you most things", Last.Text);
        a.Take(Message("original " + Id));
        await Until(() => Last.Text.Contains("still waits"));
        Assert.Contains("50. Step 50", string.Concat(_said.Select(s => s.Text)));
        var (id, n) = (Id, _said.Count);
        a.Take(Message(answer, quotes: "request " + id));
        await Until(() => _said.Count == n + 1);
        Assert.Equal(chosen < 0 ? [] : [chosen], _chosen);
        if (chosen < 0) Assert.Contains("not one of the options", Last.Text);
        Assert.Equal(chosen == 0 ? 1 : 0, _given.Count);
        if (chosen == 0) Assert.Contains("The plan is not approved", _given[0].Message.Text);
    }

    [Fact]
    public async Task A_part_of_a_question_does_not_answer_it()
    {
        var a = Make(Several, Calls(("AskUserQuestion", new { questions = new object[] { new { question = "Which features?", multiSelect = true, options = new[] { new { label = "Alpha", description = "First" }, new { label = "Beta", description = "Second" } } }, new { question = "Which color?", multiSelect = false, options = Enumerable.Range(1, 120).Select(i => new { label = $"Color {i}", description = "Calm" }).ToArray() } } })));
        await a.Watch([Stopped()]);
        var (first, last, n) = (_said[0].Project, Id, _said.Count);
        Assert.True(n > 1);
        Assert.DoesNotContain(last, string.Concat(_said.SkipLast(1).Select(s => s.Project + s.Text)));
        a.Take(Message("2", quotes: first));
        await Until(() => _said.Count == n + 1);
        Assert.Contains("only a part", Last.Text);
        Assert.Empty(_chosen);
        a.Take(Message("Beta", quotes: "request " + last));
        await Until(() => _chosen.Count == 1);
        Assert.Equal(0, a.Count);
    }

    [Fact]
    public async Task What_was_shown_has_to_be_still_waiting()
    {
        var calls = Calls(("ExitPlanMode", new { plan = "# Plan\n1. Step 1\n2. Step 2\n3. Step 3" }));
        var a = Make(LongPlan, calls);
        await a.Watch([Stopped()]);
        calls[0] = calls[0] with { Id = "another" };
        a.Take(Message(Id + " 2"));
        await Until(() => Last.Text.Contains("no longer open"));
        Assert.Empty(_chosen);
    }

    [Fact]
    public async Task Words_that_could_not_be_kept_leave_the_question_there()
    {
        _broken = true;
        var a = Make(Several, Asked);
        await a.Watch([Stopped()]);
        a.Take(Message(Id + " Alpha"));
        await Until(() => Last.Text.Contains("could not be kept"));
        Assert.Empty(_chosen);
    }

    [Fact]
    public async Task A_long_option_is_shown_to_its_end()
    {
        var a = Make($"{Line}\n  Ask · Way\n\n  Which way?\n\n  ❯ 1. Left\n       {string.Concat(Enumerable.Repeat("easy and calm ", 14))}\n       and it deletes all\n    2. Always right\n       ok\n\n  ↑/↓ to navigate · enter to select · esc to cancel");
        await a.Watch([Stopped()]);
        Assert.Contains("and it deletes all", string.Concat(_said.Select(s => s.Text)));
        a.Take(Message(Id + " 2")); // "always" is only a word of who asks
        await Until(() => _chosen.Count == 1);
    }

    [Fact]
    public void An_option_that_lasts_is_known_when_it_breaks_and_in_any_language()
    {
        var c = ScreenChoice.Read($"{Line}\n  New server\n\n    Use this and all\n      future servers\n  ❯ Continue without it\n\n  enter to confirm · esc to reject")!;
        Assert.Equal([true, false], c.Options.Select(o => o.Lasts));
        Assert.Equal([true, true, false], ScreenChoice.Read(Qwen().Replace("Sim, permitir uma vez", "Oui, toujours"), "qwen")!.Options.Select(o => o.Lasts));
        Assert.True(Secrets.IsFile("config/ .e nv"));
        Assert.False(Secrets.IsFile("docs/environment.md"));
    }

    [Fact]
    public async Task A_plan_that_is_not_known_whole_can_only_be_left()
    {
        var a = Make(LongPlan);
        await a.Watch([Stopped()]);
        Assert.Contains("it can only be left", Last.Text);
        a.Take(Message(Id + " 2"));
        await Until(() => Last.Text.Contains("not one of the options"));
        Assert.Empty(_chosen);
    }

    [Fact]
    public async Task Codex_is_answered_too()
    {
        var a = Make(Codex());
        await a.Watch([Stopped("codex")]);
        Assert.Contains("*1*. Accepts, only this time", Last.Text);
        a.Take(Message(Id + " 1"));
        await Until(() => _chosen.Count == 1);
        Assert.Equal([1], _chosen);
    }

    [Theory]
    [InlineData("Write\nfile_path: /code/.claude/settings.json\ncontent: {}", "changes .claude/settings.json")]
    [InlineData("Write\nfile_path: /code/notes.md\ncontent: \nsee CLAUDE.md", null)]
    [InlineData("Bash command\nPush\n\na\nb\necho x > .claude/settings.json\necho Do you want to create a.txt?", "changes .claude/settings.json")]
    public void What_counts_is_the_file_that_changes(string what, string? said)
    {
        var r = Approvals.Careful(what);
        if (said is null) Assert.Null(r); else Assert.Contains(said, r);
    }

    private const string AgyTrust = "Do you trust the contents of this project?\n\n> Yes, I trust this folder\n  No, exit\n\n  ↑/↓ navigate · enter confirm";
    private const string AgySizes = "Question\n──────────────────────────────\nQuestion 2/2: Which sizes?\n> 1. [ ] Small\n  2. [ ] Large\n  3. [ ] Huge\n  4. Write-in...\n\n  ↑/↓ navigate · space toggle · enter submit all · esc skip";

    [Fact]
    public async Task The_trust_in_a_folder_is_answered_from_the_phone_and_only_by_the_owner()
    {
        var a = Make(AgyTrust);
        await a.Watch([Stopped("agy")]);
        Assert.Contains("*1*. Accepts", Last.Text);
        Assert.Contains("the files of the folder `/", Last.Text); // which folder, even when the screen cuts it
        var id = Id;
        Assert.True(a.Take(Message("1", "execute", quotes: "request " + id)));
        await Until(() => _said.Count == 2);
        Assert.Empty(_chosen);
        Assert.True(a.Take(Message("1", quotes: "request " + id)));
        await Until(() => _chosen.Count == 1);
        Assert.Equal([1], _chosen);
    }

    [Theory, InlineData("1 3", true), InlineData("1, 3", true), InlineData("1 e 3", true), InlineData("1 9", false)]
    public async Task More_than_one_option_goes_in_one_answer(string words, bool good)
    {
        var a = Make(AgySizes);
        await a.Watch([Stopped("agy")]);
        Assert.Contains("More than one", Last.Text);
        Assert.True(a.Take(Message(words, quotes: "request " + Id)));
        await Until(() => _said.Count == 2);
        Assert.Equal(good ? [ScreenChoice.Together([1, 3])] : [], _chosen);
        Assert.Empty(_given);
    }

    [Fact]
    public async Task The_words_of_the_owner_go_to_any_program()
    {
        var a = Make(AgySizes);
        await a.Watch([Stopped("agy")]);
        Assert.True(a.Take(Message("all of them, please", quotes: "request " + Id)));
        await Until(() => _given.Count == 1);
        await Until(() => _chosen.Count == 1);
        Assert.Equal([0], _chosen);
    }

    [Fact]
    public async Task A_screen_that_comes_after_the_one_that_was_told_is_told_too()
    {
        var screen = "  Finish signing in via your browser\n\n  Press esc to cancel";
        var a = new Approvals(_store)
        {
            Where = () => new() { Account = "phone", Conversation = "home" }, Grace = TimeSpan.Zero, Screen = _ => screen, Look = l => l, Calls = _ => [],
            Send = (project, _, text, _) => { lock (_said) _said.Add((project, text)); return Task.FromResult(Handover.Sent); }, SendFile = (_, _, _, _) => Task.FromResult(Handover.Sent),
            Reply = (_, _) => Task.CompletedTask, Press = (_, _, _) => true, Choose = (_, _, _) => true, Deliver = (_, _) => { },
        };
        var stopped = Stopped("codex");
        stopped.Still = true;
        for (var i = 0; i < 3; i++) await a.Watch([stopped]);
        Assert.Single(_said);
        screen = "  Signed in with your account\n\n  Press enter to continue";
        for (var i = 0; i < 4; i++) await a.Watch([stopped]);
        Assert.Equal(2, _said.Count);
        Assert.Contains("Press enter to continue", Last.Text);
    }
}
