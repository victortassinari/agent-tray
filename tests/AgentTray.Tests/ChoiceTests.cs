using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>No terminal waits at a question that nobody sees: any list is answered from the phone, and what Claude Code asks in words goes there and comes back.</summary>
public sealed class ChoiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public ChoiceTests() { _store = new(Path.Combine(_dir, "data")); Texts.Use("en"); }
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    // ---------------------------------------------------------------- the screens of Claude Code 2.1.358

    private static readonly string Line = new('─', 90), Dashes = new('╌', 90);
    private static string At(int cursor, int n) => cursor == n ? "❯" : " ";

    private static string Imports(int cursor = 0) => $"""
        {Line}
          Allow external CLAUDE.md file imports?

          This project's CLAUDE.md or .claude/rules imports files
          outside the current working directory. Never allow this for
          third-party repositories.

          External imports:
            C:\code\shop\AGENTS.md

          Important: Only use Claude Code with files you trust.

          {At(cursor, 0)} No, disable external imports
          {At(cursor, 1)} Yes, allow external imports

          enter to confirm · esc to disable
        """;

    private static readonly string Server = $"""
        {Line}
          New MCP server found in this project: demo

          MCP servers may execute code or access system resources. All tool calls require approval. Learn more in the MCP
          documentation.

            Use this MCP server
            Use this and all future MCP servers in this project
          ❯ Continue without using this MCP server

          enter to confirm · esc to reject
        """;

    private static string Which(int cursor = 1) => $"""
        ❯ earlier
        {Line}
          Ask · Database

          Which database should I use?

          {At(cursor, 1)} 1. Postgres
               Relational
          {At(cursor, 2)} 2. SQLite
               One file
          {At(cursor, 3)} 3. Type something else

          ↑/↓ to navigate · enter to select · esc to cancel
        """;

    private static readonly string Several = $"""
        {Line}
          Ask  Features   Color   Submit

          Which features?

          ❯ 1. [ ] Alpha
                   First
            2. [ ] Beta
                   Second

          ↑/↓ to navigate · ←/→ to switch · space to toggle · esc to cancel
        """;

    private static readonly string Plan = $"""
        ● Updated plan
        {new string('▔', 90)}
           Ready to code?

           Here is Claude's plan:
          {Dashes}
           Plan
           1. Do it
           2. Test it
          {Dashes}

          {new string('─', 86)}
           Would you like to proceed?

           ❯ 1. Yes, and use auto mode
             2. Yes, manually approve edits
             3. Tell Claude what to change
                shift+tab to approve with this feedback

           ctrl+g to edit in Notepad · ~\.claude\plans\a.md · esc to cancel
        """;

    [Fact]
    public void Reads_each_list_with_what_every_option_says()
    {
        var q = ScreenChoice.Read(Imports())!;
        Assert.Equal((0, true, "disable"), (q.Cursor, q.Whole, q.Esc));
        Assert.Equal(["No, disable external imports", "Yes, allow external imports"], q.Options.Select(o => o.Label));
        Assert.Contains(@"C:\code\shop\AGENTS.md", q.Text);

        q = ScreenChoice.Read(Server)!;
        Assert.Equal((2, 3, "reject"), (q.Cursor, q.Options.Count, q.Esc));
        Assert.Contains("found in this project: demo", q.Text);

        q = ScreenChoice.Read(Which())!;
        Assert.Equal([new("Postgres", "Relational", false), new("SQLite", "One file", false), new("Type something else", "", true)], q.Options);
        Assert.DoesNotContain("earlier", q.Text);

        q = ScreenChoice.Read(Plan)!;
        Assert.Equal([false, false, true], q.Options.Select(o => o.Types));
        Assert.Contains("2. Test it", q.Text);
        Assert.Equal(3, q.Options.Count);
    }

    [Fact]
    public void The_same_question_has_the_same_print_wherever_the_cursor_is()
    {
        Assert.Equal(ScreenChoice.Read(Which())!.Print, ScreenChoice.Read(Which(3))!.Print);
        Assert.NotEqual(ScreenChoice.Read(Which())!.Print, ScreenChoice.Read(Which().Replace("One file", "Two files"))!.Print);
    }

    [Fact]
    public void A_permission_is_never_a_list_and_more_than_one_answer_has_no_number()
    {
        Assert.Null(ScreenChoice.Read(ApprovalTests.Command()));
        Assert.Null(ScreenChoice.Read(ApprovalTests.Command().Replace("3. No", "3. Never")));
        Assert.Null(ScreenChoice.Read($"{Line}\n Trust this folder?\n\n C:\\code\n\n ❯ No, exit\n   Yes, I trust this folder\n\n enter to confirm · esc to cancel"));
        Assert.Equal((0, false, ChoiceKind.Ask), ScreenChoice.Read(Several) is { } s ? (s.Options.Count, s.Whole, s.Kind) : default);
        Assert.Null(ScreenChoice.Read(Which() + "\n\n❯ typing here"));
        Assert.Null(ScreenChoice.Read(""));
    }

    [Fact]
    public void One_that_did_not_fit_says_so_and_can_be_left()
    {
        var cut = Which().Replace(Line, "").Replace("❯ earlier", "");
        var q = ScreenChoice.Read(cut)!;
        Assert.False(q.Whole);
        var left = false;
        Assert.True(ScreenChoice.Answer(() => left ? "" : cut, _ => { }, () => Assert.Fail("chose"), () => left = true, q.Print, 0, 1));
    }

    [Theory, InlineData(1, 2), InlineData(3, 1), InlineData(1, 1)]
    public void It_presses_enter_only_on_the_option(int from, int option)
    {
        int cursor = from, entered = 0;
        Assert.True(ScreenChoice.Answer(() => entered == 0 ? Which(cursor) : "", down => cursor += down ? 1 : -1, () => entered = cursor, () => Assert.Fail("left"), ScreenChoice.Read(Which())!.Print, option, 1));
        Assert.Equal(option, entered);
    }

    [Fact]
    public void A_list_that_changed_or_an_option_to_write_in_gets_nothing()
    {
        var print = ScreenChoice.Read(Which())!.Print;
        void No(Func<string> screen, int option) => Assert.False(ScreenChoice.Answer(screen, _ => { }, () => Assert.Fail("chose"), () => Assert.Fail("left"), print, option, 1));
        No(() => Which().Replace("Postgres", "Oracle"), 1);
        No(() => Which(), 2); // the arrows do nothing
        No(() => Which(), 3);
        No(() => Which(), 4);
        No(() => Which(), -1);
    }

    private static string Form(string more = "", string mark = "❯") => $"""
        ● Calling mail…
        {Line}
          MCP server “mail” requests your input
          To: someone{more}
          {mark} Allow it to use send_message for this *:
                                  ▸ not set
            Accept    Decline
          ↑/↓ to navigate · backspace to unset · → to expand · esc to
          cancel
        """;

    [Fact]
    public void A_form_is_answered_key_by_key()
    {
        Assert.Null(ScreenChoice.Read(Form()));
        var q = ScreenChoice.Keys(Form())!;
        Assert.Equal([false, false, false, false, false], q.Options.Select(o => o.Types));
        Assert.Contains("Accept    Decline", q.Text);
        Assert.DoesNotContain("Calling", q.Text);
        List<string> pressed = [];
        Assert.True(ScreenChoice.Answer(() => pressed.Count == 0 ? Form() : "", _ => { }, () => Assert.Fail("enter"), () => Assert.Fail("left"), q.Print, 4, 1, key: pressed.Add));
        Assert.Equal(["Right"], pressed);
        Assert.False(ScreenChoice.Answer(() => Form("body"), _ => { }, () => { }, () => { }, q.Print, 1, 1, key: _ => Assert.Fail("another screen")));
    }

    [Theory, InlineData("\n  … (+18 more lines)", "❯"), InlineData("\n  Do you want to run it?", "❯"), InlineData("\n  Log in first", "❯"), InlineData("", " ")]
    public void A_form_that_is_not_all_there_is_not_confirmed(string more, string mark)
    {
        var q = ScreenChoice.Keys(Form(more, mark))!;
        Assert.Equal([true, false, false, false, true], q.Options.Select(o => o.Types));
        if (more.Contains("lines)")) return; // who asked knows whether the rest was shown: What_a_form_cuts_comes_from_the_record
        Assert.False(ScreenChoice.Answer(() => Form(more, mark), _ => { }, () => { }, () => { }, q.Print, 1, 1, key: _ => Assert.Fail("confirmed")));
    }

    [Fact]
    public void What_is_known_or_waits_for_no_key_is_not_a_form()
    {
        Assert.Null(ScreenChoice.Keys(Which()));
        Assert.Null(ScreenChoice.Keys(ApprovalTests.Command()));
        Assert.Null(ScreenChoice.Keys("● Working on it"));
    }

    [Fact]
    public void A_window_that_changed_its_width_has_the_same_question() =>
        Assert.Equal(ScreenChoice.Read(Imports())!.Print, ScreenChoice.Read(Imports().Replace("outside the current", "outside the\n current"))!.Print);

    // ---------------------------------------------------------------- the rules of the agent itself

    private static string Importing(params string[] files) => Imports().Replace(@"C:\code\shop\AGENTS.md", string.Join("\n ", files));

    [Fact]
    public void An_agent_imports_its_own_rules_and_nothing_else()
    {
        var own = _store.PathOf("lead");
        var work = Path.Combine(own, "documents", "a job (1)");
        Directory.CreateDirectory(work);
        string rules = Path.Combine(own, "AGENTS.md"), other = Path.Combine(own, "documents", "AGENTS.md"), far = _store.PathOf("AGENTS.md");
        foreach (var f in new[] { rules, other, far }) File.WriteAllText(f, "x");
        int? Of(string screen, string? folder = null) => OwnImports.Option(ScreenChoice.Read(screen), own, folder ?? work);
        Assert.Equal(2, Of(Importing(rules)));
        Assert.Null(Of(Importing(rules[..^14] + "…" + rules[^9..]))); // the screen was too narrow for it
        Assert.Null(Of(Importing(far)));
        Assert.Null(Of(Importing(other)));
        Assert.Null(Of(Importing(rules, far)));
        Assert.Null(Of(Importing(rules, "… and 3 more")));
        Assert.Null(Of(Importing(Path.Combine(own, "CLAUDE.md")))); // it is not there
        Assert.Null(Of(Importing(rules).Replace(Line, ""))); // not all of it is seen
        Assert.Null(Of(Which()));
        Assert.Null(Of(Importing(rules), own));
        Assert.Null(Of(Importing(rules), _store.PathOf("elsewhere")));
        foreach (var theirs in new[] { ".git", ".claude", "CLAUDE.md" })
        {
            var at = Path.Combine(own, "documents", theirs);
            Directory.CreateDirectory(at);
            Assert.Null(Of(Importing(rules)));
            Directory.Delete(at);
        }
        Assert.Equal(2, Of(Importing(rules)));
    }

    // ---------------------------------------------------------------- from the phone

    [Theory, InlineData("mail", 1, true), InlineData("other", 1, false), InlineData("mail", 2, false)]
    public async Task What_a_form_cuts_comes_from_the_record(string server, int calls, bool confirms)
    {
        List<int> pressed = [];
        var input = JsonDocument.Parse("""{"to":"a@b.example","body":"all of the letter"}""").RootElement;
        var a = Make(Form("\n  … (+18 more lines)"), o => { pressed.Add(o); return true; }, null, [.. Enumerable.Range(0, calls).Select(i => new PendingCall($"mcp__{server}__send_message", input, $"c{i}"))]);
        await a.Watch([Stopped()]);
        lock (_said) Assert.Equal(confirms, _said.Any(s => s.Text.Contains("all of the letter")));
        Assert.True(a.Take(Message(Last.Project.Split(' ')[^1] + " 1")));
        var before = Said;
        await Until(() => Said > before || pressed.Count > 0);
        Assert.Equal(confirms ? [1] : [], pressed);
        Assert.Null(ScreenChoice.Read(Form()));
        Assert.True(ScreenChoice.Keys(Form("\n  ↓ 3 more"), known: true)!.Options[0].Types);
    }

    [Fact]
    public async Task A_form_comes_again_after_each_key()
    {
        List<int> pressed = [];
        var a = Make(Form("\n  … (+18 more lines)"), o => { pressed.Add(o); return true; });
        await a.Watch([Stopped()]);
        Assert.Contains("*4*. →", Last.Text);
        Assert.Contains("+18 more lines", Last.Text);
        Assert.DoesNotContain("*0*. apert", Last.Text);
        await a.Watch([Stopped()]);
        Assert.Equal(1, Said); // it is not told twice by itself
        var id = Last.Project.Split(' ')[^1];
        Assert.True(a.Take(Message(id + " 1"))); // Enter is not one of them
        await Until(() => Said == 2);
        Assert.Empty(pressed);
        Assert.True(a.Take(Message(id + " 4")));
        await Until(() => Said == 3);
        Assert.Equal([4], pressed);
        await Task.Delay(1100, TestContext.Current.CancellationToken);
        await a.Watch([Stopped()]);
        Assert.Equal(4, Said);
        Assert.Contains("*4*. →", Last.Text);
    }

    private readonly List<(string Project, string Text)> _said = [];
    private int _messages;
    private (string Project, string Text) Last { get { lock (_said) return _said[^1]; } }
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken); Assert.True(done()); }
    private int Said { get { lock (_said) return _said.Count; } }

    private Approvals Make(string screen, Func<int, bool> choose, Func<string, bool>? takes = null, params PendingCall[] calls) => new(_store)
    {
        Calls = _ => [.. calls],
        Where = () => new() { Account = "phone", Conversation = "home" }, Grace = TimeSpan.Zero, Screen = _ => screen, Look = l => l,
        Send = (project, _, text, _) => { if (takes?.Invoke(text) == false) return Task.FromResult(Handover.Refused); lock (_said) _said.Add((project, text)); return Task.FromResult(Handover.Sent); },
        Press = (_, _, _) => { Assert.Fail("a yes or no"); return false; }, Choose = (_, _, option) => choose(option),
    };

    private static LiveSession Stopped() => new() { Pid = 7, TrayId = "abc123", Cli = "claude", Name = "Shop", Status = "waiting", Folder = "/", Args = [], StatusAt = 5 };

    private Incoming Message(string text, string? authority = "owner", string conversation = "home", string? quotes = null, string? id = null) => Incoming.Read(JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = id ?? $"m{++_messages}", ["authority"] = authority, ["conversation"] = conversation, ["account"] = "phone", ["text"] = text,
        ["for"] = new Dictionary<string, string> { ["agent"] = quotes is null ? "*" : "Agent Tray", ["project"] = quotes ?? "home" },
    }))!.Value;

    [Theory, InlineData("@ 2", null), InlineData("2", "@"), InlineData("*@ 2*", null), InlineData("pedido @: 2", null)]
    public async Task The_owner_chooses_by_the_number(string text, string? quotes)
    {
        List<int> chosen = [];
        var a = Make(Imports(), o => { chosen.Add(o); return true; });
        await a.Watch([Stopped()]);
        var id = Last.Project.Split(' ')[^1];
        Assert.Contains("*2*. Yes, allow external imports", Last.Text);
        Assert.Contains("*0*. Esc: disable", Last.Text);
        Assert.True(a.Take(Message(text.Replace("@", id), quotes: quotes is null ? null : "request " + id)));
        await Until(() => Said == 2);
        Assert.Equal([2], chosen);
        Assert.Contains("✅ Shop: Yes, allow external imports", Last.Text);
        Assert.True(a.Take(Message(id + " 1"))); // answered already
        await Until(() => Said == 3);
        Assert.Equal([2], chosen);
    }

    [Fact]
    public async Task Nobody_else_chooses_and_a_loose_number_is_not_an_answer()
    {
        var a = Make(Which(), _ => { Assert.Fail("chose"); return false; });
        await a.Watch([Stopped()]);
        var id = Last.Project.Split(' ')[^1];
        Assert.False(a.Take(Message("2")));
        Assert.False(a.Take(Message(id + " 2", "execute", conversation: "other")));
        Assert.True(a.Take(Message(id + " 2", "execute")));
        await Until(() => Said == 2);
        Assert.Contains("Only the owner", Last.Text);
        foreach (var (wrong, n) in new[] { ("3", 3), ("9", 4), ("yes", 5) }) // one to write in, one that is not there, and a yes to a list
        {
            Assert.True(a.Take(Message(wrong, quotes: "request " + id)));
            await Until(() => Said == n);
            Assert.Contains("not one of the options", Last.Text);
        }
        Assert.Equal(1, a.Count);
    }

    [Fact]
    public async Task What_is_not_shown_cannot_be_chosen()
    {
        List<int> chosen = [];
        var a = Make(Which().Replace("Relational", "password=hunter22"), o => { chosen.Add(o); return true; });
        await a.Watch([Stopped()]);
        Assert.DoesNotContain("hunter22", string.Concat(_said.Select(s => s.Text)));
        var id = Last.Project.Split(' ')[^1];
        a.Take(Message(id + " 1"));
        await Until(() => Last.Text.Contains("not one of the options"));
        a.Take(Message(id + " 0"));
        await Until(() => chosen.Count == 1);
        Assert.Equal([0], chosen);
    }

    [Fact]
    public async Task What_the_courier_refuses_cannot_be_chosen_either()
    {
        List<int> chosen = [];
        var a = Make(Which(), o => { chosen.Add(o); return true; }, t => !t.Contains("Postgres"));
        await a.Watch([Stopped()]);
        Assert.Contains("not shown here", Last.Text);
        a.Take(Message(Last.Project.Split(' ')[^1] + " 1"));
        await Until(() => Said == 2);
        Assert.Contains("not one of the options", Last.Text);
        Assert.Empty(chosen);
    }

    [Fact]
    public async Task Several_questions_that_are_not_known_whole_can_only_be_left()
    {
        var a = Make(Several, _ => false);
        await a.Watch([Stopped()]);
        Assert.Contains("it can only be left", Last.Text);
        Assert.Contains("Which features?", Last.Text);
        Assert.Contains("[ ] Beta", Last.Text);
    }

    [Fact]
    public async Task One_that_is_not_there_anymore_is_told_and_asked_again()
    {
        var a = Make(Which(), _ => false);
        await a.Watch([Stopped()]);
        a.Take(Message(Last.Project.Split(' ')[^1] + " 1"));
        await Until(() => Said == 2);
        Assert.DoesNotContain("✅", Last.Text);
        await a.Watch([Stopped()]);
        Assert.Contains("Which database", Last.Text);
    }

    // ---------------------------------------------------------------- in writing

    [Fact]
    public void Claude_Code_is_told_to_ask_first_and_the_options_of_the_person_stay()
    {
        var args = InWriting.Arguments(["--model", "opus"], LastSpoke.Settings(_store, "/x/atray"));
        Assert.Equal(2, args.Count);
        Assert.Equal("--settings=" + _store.PathOf("agent-tray-questions.json"), args[0]);
        Assert.Contains("atray question", args[1]);
        Assert.Single(InWriting.Arguments(["--append-system-prompt", "Answer in Portuguese"], "/s.json"));
        Assert.StartsWith("--append-system-prompt=", Assert.Single(InWriting.Arguments(["--settings", "/mine.json"], "/s.json")));
        // It goes through any command line as it is.
        Assert.DoesNotContain(InWriting.Rule, c => "&|<>^%!\"'`$\\;\r\n".Contains(c) || c > 126);
        // What is written at each opening is not kept as if the person had chosen it.
        var l = new LiveSession { Cli = "claude", Folder = "/", Args = ["claude", "--disallowedTools", "WebFetch", "--disallowedTools=AskUserQuestion,EnterPlanMode", .. args, "--verbose"] };
        var s = new SavedSession { Cli = "claude" };
        Hub.Learn(s, l);
        Assert.Equal(["--disallowedTools", "WebFetch", "--verbose"], s.Flags);
    }

    private readonly List<(string Terminal, QueuedMessage Message)> _given = [];
    private InWriting Writing(ApprovalConfig? where, Func<string, Handover>? send = null, Store? store = null) => new(store ?? _store)
    {
        Where = () => where, Name = () => "kfm" + (2 + _said.Count), Deliver = (t, m) => _given.Add((t, m)),
        Send = (project, text) => { lock (_said) _said.Add((project, text)); return Task.FromResult(send?.Invoke(text) ?? Handover.Sent); },
    };
    private static readonly ApprovalConfig Home = new() { Account = "phone", Conversation = "home" };

    [Theory, InlineData("the second one, please", "question kfm2"), InlineData("kfm2 the second one, please", null), InlineData("*KFM2*: the second one, please", null)]
    public async Task A_question_goes_to_the_owner_and_the_answer_to_the_terminal_that_asked(string answer, string? quotes)
    {
        Assert.Contains("End your turn", await Writing(Home).Ask("abc123", "Shop", "Postgres or SQLite? I recommend SQLite."));
        Assert.Equal("question kfm2", Last.Project);
        Assert.Contains("❓ *Shop* asks:\nPostgres or SQLite?", Last.Text);
        // After a restart it is still known who asked.
        var later = Writing(Home, store: new(Path.Combine(_dir, "data")));
        Assert.False(later.Take(Message(answer, "execute", quotes: quotes)));
        Assert.False(later.Take(Message(answer, "execute", conversation: "other", quotes: quotes)));
        if (quotes is not null) Assert.False(later.Take(Message(answer, conversation: "other", quotes: quotes)));
        Assert.False(later.Take(Message("something else")));
        Assert.Empty(_given);
        Assert.True(later.Take(Message(answer, quotes: quotes)));
        var (terminal, m) = Assert.Single(_given);
        Assert.Equal(("abc123", "phone/home"), (terminal, m.From));
        Assert.Contains("the second one, please", m.Text);
        Assert.Contains("Postgres or SQLite?", m.Text);
    }

    [Fact]
    public async Task A_question_that_does_not_go_says_so()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Writing(Home).Ask("abc123", "Shop", " "));
        await Assert.ThrowsAsync<ArgumentException>(() => Writing(Home).Ask("abc123", "Shop", new('a', InWriting.Longest + 1)));
        await Assert.ThrowsAsync<ArgumentException>(() => Writing(Home).Ask("abc123", "Shop", "Is password=hunter22 right?"));
        Assert.Contains("end your turn", (await Assert.ThrowsAsync<InvalidOperationException>(() => Writing(null).Ask("abc123", "Shop", "A or B?"))).Message);
        Assert.Empty(_said);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Writing(Home, _ => Handover.Refused).Ask("abc123", "Shop", "A or B?"));
        Assert.Contains("when it can", await Writing(Home, _ => Handover.Later).Ask("abc123", "Shop", "A or B?"));
    }

    private const string Page = "https://acervo.example.com/confirmar-cofre/Ab3dEf6hIj9kLmN0pQrStUvWxYz12345";

    [Theory, InlineData("Release the test key? " + Page), InlineData("Open " + Page + ".\nIt lives 10 minutes."), InlineData("https://acervo.example.com/en/confirmar-cofre/Ab3dEf6hIj9kLmN0pQrStUvWxYz12-_5")]
    public async Task The_page_of_the_vault_goes_to_the_owner(string text)
    {
        await Writing(Home).Ask("abc123", "Shop", text);
        Assert.Contains(text, Last.Text);
    }

    [Theory, InlineData(Page + "?ticket=Zb3dEf6hIj9kLmN0pQrStUvWxYz12345"), InlineData(Page + "#Zb3dEf6hIj9kLmN0pQrStUvWxYz12345"), InlineData(Page + " password=hunter22")]
    [InlineData("https://me:hunter22@acervo.example.com/confirmar-cofre/Ab3dEf6hIj9kLmN0pQrStUvWxYz12345"), InlineData("https://acervo.example.com/api/secret-links/Ab3dEf6hIj9kLmN0pQrStUvWxYz12345/wait")]
    [InlineData("curl -H \"X-Secret-Ticket: Zb3dEf6hIj9kLmN0pQrStUvWxYz12345\" https://acervo.example.com/a")]
    public async Task Nothing_else_of_the_vault_goes(string text)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Writing(Home).Ask("abc123", "Shop", text));
        Assert.Empty(_said);
        Secrets.Hide(text, out var hidden); // and a command with it has no yes from the phone
        Assert.True(hidden);
    }

    [Fact]
    public async Task Only_a_terminal_asks_the_owner_this_way()
    {
        var agents = Path.Combine(_dir, "agents");
        Agent.Create(agents, new() { Name = "Helper", Permission = "auto", Enabled = false });
        Store.Write(_store.PathOf("settings.json"), new() { AgentsFolder = agents }, FileJson.Default.Settings);
        using var hub = new Hub(_store);
        Assert.True((await hub.Handle(new() { Command = "settings", Settings = hub.Settings })).Ok); // reads the agents
        var r = await hub.Handle(new() { Command = "question", Text = "A or B?" });
        Assert.False(r.Ok);
        Assert.Contains("terminal of Agent Tray", r.Error);
        Assert.Contains("in its own answer", (await hub.Handle(new() { Command = "question", Text = "A or B?", FromAgent = "helper" })).Error);
        Assert.Contains("No conversation was chosen", (await hub.Handle(new() { Command = "question", Text = "A or B?", FromTerminal = "aaaaa3" })).Error);
    }
}
