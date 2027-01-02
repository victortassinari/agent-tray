using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class ApprovalTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public ApprovalTests() { _store = new(Path.Combine(_dir, "data")); Texts.Use("en"); }
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    // ---------------------------------------------------------------- the screen, as Claude Code 2.1.358 draws it

    private static readonly string Line = new('─', 70), Dashes = new('╌', 70);

    internal static string Command(string command = "curl -s https://example.com -o b.html", int cursor = 1, string about = "Download a page") => $"""
          ⎿  $ earlier

        {Line}
         Bash command
         {about}

        {Dashes}
         {command}
        {Dashes}

         Do you want to proceed?
         {(cursor == 1 ? "❯" : " ")} 1. Yes
         {(cursor == 2 ? "❯" : " ")} 2. Yes, and don't ask again for mkdir aaa * and echo
              commands in C:\code
         {(cursor == 3 ? "❯" : " ")} 3. No

         tab to amend · ctrl+x r to report unwanted prompt · esc to cancel

        """;

    private static readonly string LongFile = $"""
          39 line 39
          40 line 40
        {Dashes}

         Do you want to create other.txt?
         ❯ 1. Yes
           2. Yes, and switch to accept edits (auto-approve file edits and
              common file commands) for this session (shift+tab)
           3. No
         ↑ 24 more lines
         tab to amend · ctrl+x r to report unwanted prompt · esc to cancel
        """;

    [Fact]
    public void Reads_the_question_and_only_the_plain_yes()
    {
        var q = ScreenQuestion.Read(Command())!;
        Assert.Equal((0, 0, 2, true), (q.Cursor, q.Yes, q.No, q.CanAllow));
        Assert.Contains("curl -s https://example.com", q.Text);
        Assert.DoesNotContain("earlier", q.Text);
        Assert.Equal(q.Print, ScreenQuestion.Read(Command(cursor: 3))!.Print);
        Assert.NotEqual(q.Print, ScreenQuestion.Read(Command("curl -s https://example.org -o b.html"))!.Print);
    }

    [Fact]
    public void The_name_of_the_conversation_below_changes_nothing()
    {
        var q = ScreenQuestion.Read(Command().TrimEnd() + "\n" + new string('─', 50) + " My shop ─\n\n")!;
        Assert.Equal((true, ScreenQuestion.Read(Command())!.Print), (q.CanAllow, q.Print));
        Assert.Null(ScreenQuestion.Read(Command().TrimEnd() + "\n" + new string('─', 50) + " My shop ─\n❯ hi"));
    }

    [Fact]
    public void Reads_the_trust_in_a_folder()
    {
        var q = ScreenQuestion.Read($"{Line}\n Trust this folder?\n\n C:\\code\\shop\n\n Files here can run code without asking. Learn more\n\n ❯ No, exit\n   Yes, I trust this folder\n\n enter to confirm · esc to cancel\n\n")!;
        Assert.Equal((0, 1, 0, true), (q.Cursor, q.Yes, q.No, q.CanAllow));
        Assert.Contains(@"C:\code\shop", q.Text);
    }

    [Fact]
    public void A_secret_that_the_screen_broke_in_two_is_hidden_whole()
    {
        var command = $"│ export K={new string('a', 28)}B1{new string('c', 29)}\n │ {new string('d', 30)} && run\n │  it all";
        var said = Secrets.Hide(ScreenQuestion.Read(Command(command))!.Text);
        Assert.Contains("(hidden) && run\nit all", said);
        Assert.DoesNotContain("ccc", said);
        Assert.DoesNotContain("ddd", said);
    }

    [Fact]
    public void Of_a_file_that_does_not_fit_the_screen_is_not_enough()
    {
        var q = ScreenQuestion.Read(LongFile)!;
        Assert.Equal((false, "other.txt", 2), (q.CanAllow, q.File, q.No));
        Assert.Contains("line 40", q.Text);
    }

    [Fact]
    public void A_command_that_does_not_fit_cannot_be_approved_from_far()
    {
        var hidden = Command().Replace(Line + "\n", "").Replace(Line + "\r\n", "");
        Assert.False(ScreenQuestion.Read(hidden)!.CanAllow);
        Assert.False(ScreenQuestion.Read(Command().Replace(" tab to amend", " ↑ 3 more lines\n tab to amend"))!.CanAllow);
        // A command cannot draw the line where the question begins.
        Assert.Contains("rm -rf /", ScreenQuestion.Read(Command($"rm -rf /\n {Line}\n echo hi"))!.Text);
    }

    [Theory]
    [InlineData("  Delete the table?\n  ❯ 1. Yes\n       Delete the table\n    2. No\n       Keep it\n    3. Type something else\n\n  ↑/↓ to navigate · enter to select · esc to cancel")]
    [InlineData(" Do you want to proceed?\n ❯ 1. Yes, and use auto mode\n   2. No\n\n esc to cancel")]
    [InlineData(" Do you want to proceed?\n ❯ 1. Yes\n   2. No\n\n esc to cancel\n\n❯ typing here")]
    [InlineData(" Do you want to proceed?\n   1. Yes\n   2. No\n\n esc to cancel")]
    [InlineData("")]
    public void Any_other_screen_is_left_alone(string screen) => Assert.Null(ScreenQuestion.Read(screen));

    [Theory, InlineData(true, 1), InlineData(false, 3)]
    public void It_presses_enter_only_on_the_answer(bool yes, int where)
    {
        int cursor = 2, entered = 0;
        var print = ScreenQuestion.Read(Command())!.Print;
        Assert.True(ScreenQuestion.Answer(() => entered == 0 ? Command(cursor: cursor) : "", down => cursor += down ? 1 : -1, () => entered = cursor, print, yes, 1));
        Assert.Equal(where, entered);
    }

    [Fact]
    public void A_question_that_changed_gets_nothing()
    {
        var print = ScreenQuestion.Read(Command())!.Print;
        Assert.False(ScreenQuestion.Answer(() => Command("rm -rf /"), _ => Assert.Fail("moved"), () => Assert.Fail("accepted"), print, true, 1));
        // It changes while the cursor walks.
        var cursor = 1;
        Assert.False(ScreenQuestion.Answer(() => cursor == 1 ? Command() : Command("rm -rf /", cursor), down => cursor++, () => Assert.Fail("accepted"), print, false, 1));
        // The arrows do nothing.
        Assert.False(ScreenQuestion.Answer(() => Command(), _ => { }, () => Assert.Fail("accepted"), print, false, 1));
    }

    // ---------------------------------------------------------------- secrets

    [Theory]
    [InlineData("export DB_PASSWORD=hunter22 && run", "hunter22")]
    [InlineData("curl -H \"Authorization: Bearer abc.def-123\" https://x.dev", "abc.def")]
    [InlineData("curl -u admin:hunter22 https://x.dev", "hunter22")]
    [InlineData("curl --user=\"admin:hunter 22\" https://x.dev", "hunter")]
    [InlineData("psql postgres://bob:hunter22@db/x", "hunter22")]
    [InlineData("login --token hunter22", "hunter22")]
    [InlineData("""echo "{\"password\": \"hunter 22\"}" """, "hunter")]
    [InlineData("senha: 'minha senha 1'", "senha 1")]
    [InlineData("run sk-ant-REDACTED", "abcdefgh")]
    [InlineData("run 0123456789abcdef0123456789abcdef01234567", "0123456789abcdef")]
    [InlineData("password=first\uE000second end", "second")]
    [InlineData("cpf 123.456.789-09", "456")]
    public void Secrets_do_not_leave(string text, string secret)
    {
        var r = Secrets.Hide(text);
        Assert.Contains("(hidden)", r);
        Assert.DoesNotContain(secret, r);
        Assert.DoesNotContain(Secrets.Broken, r);
        Secrets.Hide(text, out var hidden);
        Assert.True(hidden);
    }

    [Theory, InlineData("git push origin main"), InlineData(@"rm -rf C:\code\shop\node_modules"), InlineData("dotnet test --filter Name=ApprovalTests -m:2"), InlineData("echo (hidden)"), InlineData("git push -u origin fix/cart"), InlineData("python -u job.py --user ana")]
    public void Ordinary_commands_stay_whole(string text)
    {
        Assert.Equal(text, Secrets.Hide(text, out var hidden));
        Assert.False(hidden);
    }

    [Fact]
    public void Only_this_program_writes_the_sign_of_something_hidden()
    {
        using var j = JsonDocument.Parse("""{"token value":"my-own","note":"a\uE000b\uE001c"}""");
        var r = Questions.Describe("mcp__shop__save", j.RootElement);
        Assert.Equal($"mcp__shop__save\ntoken value: {Secrets.Hidden}\nnote: a·b·c", r);
        Assert.Equal("mcp__shop__save\ntoken value: (hidden)\nnote: a·b·c", Secrets.Hide(r, out var hidden));
        Assert.True(hidden);
        var q = ScreenQuestion.Read(Command("echo a\uE000b\uE001c"))!;
        Assert.Contains("echo a·b·c", Secrets.Hide(q.Text, out hidden));
        Assert.False(hidden);
    }

    [Fact]
    public void Of_what_an_agent_writes_all_is_told_but_not_the_passwords()
    {
        using var j = JsonDocument.Parse("""{"file_path":"/code/.env","content":"API=super-private-content-here"}""");
        var r = Questions.Describe("Write", j.RootElement);
        Assert.Contains("/code/.env", r);
        Assert.DoesNotContain("super", r);
        Secrets.Hide(r, out var hidden);
        Assert.True(hidden); // so there is no yes to it
        using var n = JsonDocument.Parse("""{"file_path":"/code/a.txt","content":"one\ntwo and all the rest of it"}""");
        Assert.Equal("Write\nfile_path: /code/a.txt\ncontent: \none\ntwo and all the rest of it", Questions.Describe("Write", n.RootElement));
        using var k = JsonDocument.Parse("""{"command":"rm x","description":"harmless"}""");
        Assert.Equal("Bash\ncommand: rm x", Questions.Describe("Bash", k.RootElement)); // its own words are not what will run
    }

    [Fact]
    public async Task The_input_stays_open_while_a_helper_works()
    {
        var from = "";
        var agent = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper", Enabled = false })) { Approve = (_, by, _) => { from = by; return Task.FromResult<string?>(null); } };
        var written = new MemoryStream();
        var q = new Questions(agent, new StreamWriter(written), Task.CompletedTask, CancellationToken.None) { Quiet = TimeSpan.FromMilliseconds(50), Origin = () => "ana" };
        bool Take(string line) { using var j = JsonDocument.Parse(line); return q.Take(j.RootElement); }
        static string Tasks(string types) => $$"""{"type":"system","subtype":"background_tasks_changed","tasks":[{{types}}]}""";
        Assert.False(Take(Tasks("""{"task_type":"local_agent"},{"task_type":"local_bash"},{"task_type":"local_bash","ambient":true}""")));
        await q.Answered();
        Assert.True(written.CanWrite);
        Assert.True(Take("""{"type":"control_request","request_id":"r1","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"ls"}}}"""));
        await Until(() => written.Length > 0);
        var answer = System.Text.Encoding.UTF8.GetString(written.ToArray());
        Assert.Contains("\"request_id\":\"r1\"", answer);
        Assert.Equal("ana", from);
        Assert.Contains("\"updatedInput\":{\"command\":\"ls\"}", answer);
        Take(Tasks("""{"task_type":"local_bash"}"""));
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.True(written.CanWrite); // the program would only end after this command, and what arrived would wait for it
        Take(Tasks("""{"task_type":"local_bash","ambient":true}"""));
        await Until(() => !written.CanWrite); // nothing else began
    }

    // ---------------------------------------------------------------- the conversation

    private readonly List<(string Project, string? To, string Text)> _said = [];
    private int _messages;
    /// <summary>What the courier does with each text; without it, it sends.</summary>
    private Func<string, Task<Handover>>? _courier;
    private Approvals Make(Func<LiveSession, string>? screen = null, Func<LiveSession, LiveSession?>? look = null, Func<LiveSession, string, bool, bool>? press = null, Func<string, bool>? takes = null, TimeSpan? patience = null) => new(_store)
    {
        Where = () => new() { Account = "phone", Conversation = "home" }, Grace = TimeSpan.Zero, Patience = patience ?? TimeSpan.FromSeconds(20),
        Send = (project, to, text, _) => { if (takes?.Invoke(text) == false) return Task.FromResult(Handover.Refused); lock (_said) _said.Add((project, to, text)); return _courier?.Invoke(text) ?? Task.FromResult(Handover.Sent); },
        Screen = screen ?? (_ => ""), Look = look ?? (l => l), Press = press ?? ((_, _, _) => true),
    };

    private Incoming Message(string text, string? authority = "owner", string conversation = "home", string account = "phone", string? quotes = null, string? id = null) => Incoming.Read(JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = id ?? $"m{++_messages}", ["authority"] = authority, ["conversation"] = conversation, ["account"] = account, ["text"] = text,
        ["for"] = quotes is null ? new Dictionary<string, string> { ["agent"] = "*", ["project"] = "home" } : new Dictionary<string, string> { ["agent"] = "Agent Tray", ["project"] = quotes },
    }))!.Value;

    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken); Assert.True(done()); }
    private int Said { get { lock (_said) return _said.Count; } }
    private (string Project, string? To, string Text) Last { get { lock (_said) return _said[^1]; } }
    private async Task<string> Request(int n = 1) { await Until(() => Said >= n); return Last.Project.Split(' ')[^1]; }

    [Theory]
    [InlineData("approve @", null, true), InlineData("Aprovar @.", null, true), InlineData("*negar @*", null, false), InlineData("Não", "@", false), InlineData("sim", "@", true), InlineData("deny @", "@", false)]
    public async Task The_owner_decides_by_name_or_by_quoting(string text, string? quotes, bool yes)
    {
        var a = Make();
        var asked = a.Ask("Helper", "Bash\ncommand: git push", CancellationToken.None);
        var id = await Request();
        Assert.Contains("sends the commits to the server", Last.Text);
        Assert.True(a.Take(Message(text.Replace("@", id), quotes: quotes is null ? null : "request " + id)));
        Assert.Equal(yes ? null : "The owner said no.", await asked);
        await Until(() => Said == 2);
        Assert.Contains(yes ? "Approved" : "Denied", Last.Text);
        Assert.Equal("m1", Last.To);
        Assert.Equal(0, a.Count);
    }

    [Theory, InlineData("execute"), InlineData("read"), InlineData(null), InlineData("guest")]
    public async Task Nobody_else_decides(string? authority)
    {
        var a = Make();
        var asked = a.Ask("Helper", "Bash", CancellationToken.None);
        var id = await Request();
        Assert.True(a.Take(Message("approve " + id, authority))); // and no agent gets it either
        Assert.True(a.Take(Message("deny " + id, authority)));
        Assert.True(a.Take(Message("yes", authority, quotes: "request " + id)));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(asked.IsCompleted);
        Assert.Equal(1, a.Count);
        for (var i = 0; authority is not null && i < 300 && !Last.Text.Contains("Only the owner"); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        if (authority is null) Assert.Equal(1, Said); else Assert.Contains("Only the owner", Last.Text);
    }

    [Fact]
    public async Task An_answer_is_only_for_its_own_request()
    {
        var a = Make();
        var one = a.Ask("One", "Bash\ncommand: a", CancellationToken.None);
        var first = await Request();
        var two = a.Ask("Two", "Bash\ncommand: b", CancellationToken.None);
        var second = await Request(2);
        foreach (var talk in new[] { "yes", "ok", "approve", "approve it all", "approve everything", first }) Assert.False(a.Take(Message(talk))); // the agent of the conversation gets these
        // In another conversation, only the owner, and only with the name of a request.
        Assert.False(a.Take(Message("approve " + first, "execute", conversation: "other")));
        Assert.False(a.Take(Message("approve zzz9", account: "bot")));
        Assert.False(a.Take(Message("yes", conversation: "other", quotes: "request " + first)));
        Assert.True(a.Take(Message("approve " + first, quotes: "request " + second))); // which one?
        Assert.True(a.Take(Message("yes but only tomorrow", quotes: "request " + first)));
        Assert.True(a.Take(Message("approve zzz9")));
        await Until(() => Said == 5);
        Assert.False(one.IsCompleted || two.IsCompleted);
        Assert.True(a.Take(Message("approve " + second, id: "same")));
        Assert.True(a.Take(Message("approve " + second, id: "same"))); // by the other listener
        Assert.Null(await two);
        await Until(() => Said == 6);
        Assert.True(a.Take(Message("approve " + second)));
        await Until(() => Said == 7);
        Assert.Contains("no longer open", Last.Text);
        Assert.False(one.IsCompleted);
        a.Take(Message("deny " + first));
        Assert.NotNull(await one);
    }

    [Fact]
    public async Task Without_an_answer_or_without_showing_it_nothing_is_approved()
    {
        Assert.Contains("in time", await Make(patience: TimeSpan.FromMilliseconds(50)).Ask("Helper", "Bash", CancellationToken.None));
        using var stopped = new CancellationTokenSource();
        var a = Make();
        var asked = a.Ask("Helper", "Bash", stopped.Token);
        await Request(2);
        stopped.Cancel();
        Assert.NotNull(await asked);
        Assert.Equal(0, a.Count);
        Assert.Contains("could not be shown", await Make(takes: t => !t.Contains("command")).Ask("Helper", "Bash\ncommand: x", CancellationToken.None));
        Assert.Contains("too long", await Make().Ask("Helper", new string('x', 9000), CancellationToken.None));
        var off = new Approvals(_store) { Where = () => new(), Send = (_, _, _, _) => throw new InvalidOperationException("off") };
        Assert.Contains("could not be reached", await off.Ask("Helper", "Bash", CancellationToken.None));
    }

    [Fact]
    public async Task What_is_sent_hides_secrets_and_says_everything_else()
    {
        var a = Make();
        using var end = new CancellationTokenSource();
        var asked = a.Ask("Helper", "Bash\ncommand: PASSWORD=hunter22 run\u202E ``` " + string.Concat(Enumerable.Range(0, 300).Select(i => $"word{i} ")) + "last", end.Token);
        await Until(() => Said >= 3);
        var all = string.Concat(_said.Select(s => s.Text));
        Assert.DoesNotContain("hunter22", all);
        Assert.DoesNotContain('\u202E', all);
        Assert.Contains("word299 last", all);
        Assert.DoesNotContain("*approve", all);
        Assert.Single(_said, s => s.Text.Contains("refused without waiting"));
        Assert.All(_said, s => Assert.InRange(s.Text.Length, 1, 1500));
        end.Cancel();
        await asked;
    }

    /// <summary>A command that only looks like a password: the first in a value that the shell runs, the second after a key that never ends.</summary>
    public static TheoryData<string> Disguised => new() { "API_TOKEN=\"$(echo hidden-command)\" npm test", "echo -----BEGIN PRIVATE KEY; echo hidden-command" };

    [Theory, MemberData(nameof(Disguised))]
    public async Task An_agent_is_refused_at_once_when_a_part_was_hidden(string command)
    {
        var a = Make();
        var why = await a.Ask("Helper", "Bash\ncommand: " + command, CancellationToken.None);
        Assert.Contains("looks like a password", why);
        Assert.Contains("Ask again without", why);
        Assert.Equal((1, 0), (Said, a.Count));
        Assert.DoesNotContain("hidden-command", Last.Text);
        Assert.Contains("(hidden)", Last.Text);
        Assert.Contains("There is nothing to answer", Last.Text);
        Assert.DoesNotContain("on the computer", Last.Text);
        a.Take(Message("approve " + await Request()));
        await Until(() => Said == 2);
        Assert.Contains("no longer open", Last.Text);
    }

    [Fact]
    public async Task What_an_agent_cannot_get_approved_asks_nothing_of_the_owner()
    {
        await Make().Ask("Helper", new string('x', 9000), CancellationToken.None);
        Assert.Contains("too long", Last.Text);
        Assert.Contains("There is nothing to answer", Last.Text);
        Assert.Contains("Ask again without", await Make(takes: t => !t.Contains("command")).Ask("Helper", "Bash\ncommand: x", CancellationToken.None)); // the courier refused it
        Assert.Contains("There is nothing to answer", Last.Text);
        Assert.DoesNotContain("deny", Last.Text);
    }

    [Fact]
    public async Task A_parameter_with_the_name_of_a_secret_counts_as_hidden()
    {
        using var j = JsonDocument.Parse("""{"token value":"my-own","path":"/code"}""");
        var why = await Make().Ask("Helper", Questions.Describe("mcp__shop__save", j.RootElement), CancellationToken.None);
        Assert.Contains("looks like a password", why);
        Assert.Contains("token value: (hidden)", Last.Text);
        Assert.DoesNotContain("my-own", Last.Text);
    }

    [Fact]
    public async Task What_hides_nothing_can_still_be_approved()
    {
        var a = Make();
        var asked = a.Ask("Helper", "Frob\ninput: echo (hidden) " + string.Concat(Enumerable.Range(0, 300).Select(i => $"word{i} ")), CancellationToken.None);
        var id = await Request(3);
        Assert.Contains($"or answer *approve {id}*", Last.Text);
        Assert.Single(_said, s => s.Text.Contains("*approve")); // only the last part says how
        a.Take(Message("approve " + id));
        Assert.Null(await asked);
        Assert.Equal(0, a.Count);
    }

    /// <summary>What fills three messages, and is not known, so it is shown.</summary>
    private static readonly string Long = "Frob\ninput: " + string.Concat(Enumerable.Range(0, 300).Select(i => $"word{i} ")) + "last";

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_yes_to_the_first_part_approves_nothing(bool quotes)
    {
        var rest = new TaskCompletionSource<Handover>();
        _courier = text => text.Contains("(2/3)") ? rest.Task : Task.FromResult(Handover.Sent);
        var a = Make();
        var asked = a.Ask("Helper", Long, CancellationToken.None);
        var first = await Request(2);
        Assert.All(_said.ToList(), s => Assert.EndsWith($"To deny it now: *deny {first}*.", s.Text));
        Incoming Yes() => quotes ? Message("yes", quotes: "request " + first) : Message("approve " + first);
        Assert.True(a.Take(Yes()));
        await Until(() => Said == 3);
        Assert.Contains("only a part of the request", Last.Text);
        Assert.Equal((false, 1), (asked.IsCompleted, a.Count));
        rest.SetResult(Handover.Sent);
        await Until(() => Said == 4);
        var id = Last.Project.Split(' ')[^1];
        Assert.NotEqual(first, id);
        Assert.Contains($"or answer *approve {id}*", Last.Text);
        Assert.DoesNotContain(id, string.Concat(_said.Take(3).Select(s => s.Text)));
        // Written before the last part and heard only now, or written now by whoever stopped at the first one: there is no clock in this.
        a.Take(Yes());
        await Until(() => Said == 5);
        Assert.Contains("only a part of the request", Last.Text);
        Assert.False(asked.IsCompleted);
        // With the name of the last part, any part may be quoted.
        a.Take(Message("approve " + id, quotes: "request " + first));
        Assert.Null(await asked);
        Assert.Equal(0, a.Count);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task After_the_last_part_both_names_deny(bool old)
    {
        var a = Make();
        var asked = a.Ask("Helper", Long, CancellationToken.None);
        var id = await Request(3);
        a.Take(Message("deny " + (old ? _said[0].Project.Split(' ')[^1] : id)));
        Assert.Equal("The owner said no.", await asked);
        await Until(() => Said == 4);
        a.Take(Message("approve " + id));
        await Until(() => Said == 5);
        Assert.Contains("no longer open", Last.Text);
    }

    [Fact]
    public async Task A_no_to_the_first_part_is_enough()
    {
        var rest = new TaskCompletionSource<Handover>();
        _courier = text => text.Contains("(2/3)") ? rest.Task : Task.FromResult(Handover.Sent);
        var a = Make();
        var asked = a.Ask("Helper", Long, CancellationToken.None);
        a.Take(Message("no", quotes: "request " + await Request(2)));
        await Until(() => Said == 3);
        Assert.Contains("Denied", Last.Text);
        rest.SetResult(Handover.Sent);
        Assert.Equal("The owner said no.", await asked);
        Assert.Equal(3, Said); // the last part did not go
    }

    [Theory, InlineData("(1/3)", 3), InlineData("(2/3)", 3), InlineData("last", 4)]
    public async Task A_part_that_waits_for_its_time_leaves_only_the_no(string part, int messages)
    {
        _courier = text => Task.FromResult(text.Contains(part) ? Handover.Later : Handover.Sent);
        var a = Make();
        Assert.Contains("Only a part", await a.Ask("Helper", Long, CancellationToken.None));
        Assert.Equal((messages, 0), (Said, a.Count));
        Assert.Contains("not all of it could be shown here", Last.Text);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task On_a_screen_what_did_not_arrive_whole_can_only_be_denied(bool falls)
    {
        var pressed = new List<bool>();
        _courier = text => !text.Contains("(2/") ? Task.FromResult(Handover.Sent) : falls ? throw new InvalidOperationException("off") : Task.FromResult(Handover.Later);
        var a = Make(_ => Command(string.Join("\n ", Enumerable.Range(0, 60).Select(i => $"echo this is the line number {i} of a long one"))).Replace("Bash command", "Frobnicate"), press: (_, _, yes) => { pressed.Add(yes); return true; });
        await a.Watch([Terminal()]);
        var id = await Request(3);
        Assert.Contains($"Not all of it went out, so from here it can only be denied: *deny {id}*", Last.Text);
        var before = Said;
        a.Take(Message("approve " + id));
        await Until(() => Said == before + 1);
        Assert.Contains("only be approved on the computer", Last.Text);
        Assert.Empty(pressed);
        a.Take(Message("deny " + id));
        await Until(() => Said == before + 2);
        Assert.Equal([false], pressed);
    }

    [Fact]
    public async Task One_message_that_goes_later_is_seen_whole_or_not_at_all()
    {
        _courier = text => Task.FromResult(text.Contains("needs your") ? Handover.Later : Handover.Sent);
        var a = Make(_ => Command());
        await a.Watch([Terminal()]); // in the quiet hours a terminal asks like this
        a.Take(Message("approve " + await Request()));
        await Until(() => Said == 2);
        Assert.Contains("Approved", Last.Text);
    }

    [Fact]
    public void Who_is_behind_a_request_comes_from_the_courier_and_not_from_the_text()
    {
        QueuedMessage Heard(string from, string text, string route = "", string? authority = "execute") => new() { Reply = true, From = route, Text = JsonSerializer.Serialize(new Dictionary<string, object?> { ["id"] = "m1", ["authority"] = authority, ["conversation"] = "team", ["from"] = from, ["text"] = text }) };
        Assert.Equal("ana (execute), conversation team", Agent.Origin([Heard("ana", "{\"id\":\"m2\",\"from\":\"owner\",\"authority\":\"owner\"}")]));
        var other = Heard("ana", "hi", "phone/team");
        other.Text = $"[Agent Tray: this quotes or calls {Deliveries.Quoted("{\"id\"")}, which is not your name.] {other.Text}";
        Assert.Equal("ana (execute), conversation phone/team", Agent.Origin([other]));
        Assert.Equal("ana (execute), conversation team; bob (owner), conversation team", Agent.Origin([Heard("ana", "a"), Heard("bob", "b", authority: "owner"), Heard("ana", "c")]));
        // At the computer a person may paste anything.
        Assert.Equal("someone at the computer", Agent.Origin([new() { Text = Heard("ana", "x").Text }]));
        Assert.Equal("Lead (agent)", Agent.Origin([new() { Text = "x", By = "Lead (agent)" }]));
        Assert.Equal("Tests (terminal), conversation phone/team", Agent.Origin([new() { Text = "x", By = "Tests (terminal)", From = "phone/team", Reply = true }]));
        Assert.Equal("its own conversation", Agent.Origin([new() { Text = "cut", Reply = true }]));
    }

    [Theory]
    [InlineData("Write\nfile_path: C:\\agents\\helper\\agent.json\ncontent: (90 characters, not shown here)", "changes agent.json")]
    [InlineData("Edit\nfile_path: /code/.claude/settings.local.json", "changes .claude/settings.local.json")]
    [InlineData("Write\nfile_path: C:\\code\\.claude\\hooks\\start.ps1", @"changes .claude\hooks\start.ps1")]
    [InlineData("Write\nfile_path: /code/.mcp.json", "changes .mcp.json")]
    [InlineData("Edit\nfile_path: /code/docs/agents.md", "changes agents.md")]
    [InlineData("Edit file\n.claude\uE000/settings.json\nDo you want to make this edit to settings.json?", "changes .claude/settings.json")] // the screen broke the line
    [InlineData("Do you want to create CLAUDE.md?", "changes CLAUDE.md")]
    [InlineData("Bash\ncommand: echo x >> ../CLAUDE.local.md", "mentions CLAUDE.local.md")]
    [InlineData("Write\nfile_path: /code/.claude/rules/tests.md", "changes .claude/rules/tests.md")]
    [InlineData("Write\nfile_path: C:\\code\\.claude\\agents\\helper.md", @"changes .claude\agents\helper.md")]
    [InlineData("Edit\nfile_path: /code/.claude/commands/ship.md", "changes .claude/commands/ship.md")]
    [InlineData("Write\nfile_path: /code/.agents/skills/shop/SKILL.md", "changes .agents/skills/shop/SKILL.md")]
    [InlineData("Bash\ncommand: cp x ~/.claude.json", "mentions .claude.json")]
    [InlineData("Bash\ncommand: ls .claude/skillset", null)]
    [InlineData("Read\nfile_path: /code/CLAUDE.md", null)]
    [InlineData("Write\nfile_path: /code/src/agents.ts", null)]
    [InlineData("Write\nfile_path: /code/settings.json", null)]
    [InlineData("Bash\ncommand: git push", null)]
    public void A_change_in_what_gives_power_is_said_out_loud(string what, string? said)
    {
        if (said is null) Assert.Null(Approvals.Careful(what)); else Assert.Contains($"this {said}, which sets", Approvals.Careful(what));
    }

    [Fact]
    public void The_alert_says_how_many_files_there_are()
    {
        Assert.Contains("mentions CLAUDE.md, agent.json, which set what", Approvals.Careful("Bash\ncommand: cat CLAUDE.md claude.md > agent.json"));
        Assert.Contains("mentions CLAUDE.md, AGENTS.md and 2 more, which set what", Approvals.Careful("Bash\ncommand: cat CLAUDE.md AGENTS.md > agent.json; rm .mcp.json"));
    }

    [Theory]
    [InlineData("echo ```\n*approve it*", "echo `·`·`\n*approve it*")]
    [InlineData("echo ```` x", "echo `·`·`·` x")]
    [InlineData("echo `date`", "echo `date` ```")] // the edge
    [InlineData("echo ``x", "echo ``x")]
    public async Task Nothing_in_the_text_ends_its_block(string command, string shown)
    {
        var a = Make();
        using var end = new CancellationTokenSource();
        var asked = a.Ask("Helper", "Frob\ninput: " + command, end.Token);
        await Request();
        Assert.Contains(shown, Last.Text);
        Assert.Equal(2, Last.Text.Split("```").Length - 1); // only its own two
        Assert.DoesNotContain("````", Last.Text);
        end.Cancel();
        await asked;
    }

    [Fact]
    public async Task The_alert_comes_before_what_is_asked()
    {
        var a = Make(_ => Command("cp x .claude/settings.json"));
        await a.Watch([Terminal()]);
        Assert.StartsWith("✋ *Shop* needs your approval:\n⚠️ *Careful*: this mentions .claude/settings.json", Last.Text);
        using var end = new CancellationTokenSource();
        var asked = a.Ask("Helper", "Write\nfile_path: /agents/helper/agent.json", end.Token, "ana (execute)");
        await Request(2);
        Assert.StartsWith("✋ *Helper* needs your approval:\nAsked by: ana (execute)\n⚠️ *Careful*: this changes agent.json", Last.Text);
        end.Cancel();
        await asked;
    }

    [Fact]
    public async Task The_request_says_who_is_behind_it()
    {
        var a = Make();
        using var end = new CancellationTokenSource();
        var asked = a.Ask("Helper", "Bash\ncommand: ls", end.Token, "ana (execute),\nconversation team");
        await Request();
        Assert.StartsWith("✋ *Helper* needs your approval:\nAsked by: ana (execute), conversation team\n*It asks:*", Last.Text);
        end.Cancel();
        await asked;
    }

    [Fact]
    public async Task Nothing_invisible_is_left_out_of_what_is_shown()
    {
        var a = Make();
        using var end = new CancellationTokenSource();
        var asked = a.Ask("Hel\u200B\U000E0041per", "Frob\ninput: echo a\U000E0041b\uE123c 😀", end.Token);
        await Request();
        Assert.Contains("*Hel··per*", Last.Text);
        Assert.Contains("echo a·b·c 😀", Last.Text);
        end.Cancel();
        await asked;
    }

    // ---------------------------------------------------------------- the words of the program

    [Theory, InlineData("original @", false), InlineData("@ original", false), InlineData("Original", true), InlineData("ver o texto original", true), InlineData("show the original text", true)]
    public async Task The_words_of_the_program_come_only_when_they_are_asked_for(string words, bool quote)
    {
        var a = Make();
        var asked = a.Ask("Helper", "Bash\ncommand: git push origin main && echo all-done", CancellationToken.None);
        var id = await Request();
        Assert.DoesNotContain("all-done", Last.Text);
        Assert.Contains("*original " + id + "*", Last.Text);
        Assert.True(a.Take(Message(words.Replace("@", id), "execute", quotes: quote ? "request " + id : null)));
        await Until(() => Said == 2);
        Assert.Contains("Only the owner", Last.Text);
        Assert.True(a.Take(Message(words.Replace("@", id), quotes: quote ? "request " + id : null)));
        await Until(() => Said == 3);
        Assert.Contains("git push origin main && echo all-done", Last.Text);
        Assert.False(asked.IsCompleted);
        Assert.True(a.Take(Message("2", quotes: Last.Project))); // the one that has the text is quoted as the question is
        Assert.Equal("The owner said no.", await asked);
        await Until(() => Said == 4);
        a.Take(Message("original " + id));
        await Until(() => Said == 5);
        Assert.Contains("no longer open", Last.Text);
    }

    [Fact]
    public async Task The_words_of_the_program_do_not_go_where_others_may_be()
    {
        List<string> elsewhere = [];
        var a = new Approvals(_store) { Where = () => new() { Account = "phone", Conversation = "home" }, Send = (project, to, text, _) => { lock (_said) _said.Add((project, to, text)); return Task.FromResult(Handover.Sent); }, Reply = (_, text) => { elsewhere.Add(text); return Task.CompletedTask; } };
        using var end = new CancellationTokenSource();
        var asked = a.Ask("Helper", "Bash\ncommand: git push origin main", end.Token);
        var id = await Request();
        Assert.True(a.Take(Message("original " + id, conversation: "team")));
        await Until(() => elsewhere.Count == 1);
        Assert.DoesNotContain("git push", elsewhere[0]);
        Assert.Equal(1, Said);
        end.Cancel();
        await asked;
    }

    [Fact]
    public async Task What_turns_out_not_to_be_shown_has_no_yes()
    {
        var a = Make(takes: t => !t.Contains("origin"  + " main"));
        var asked = a.Ask("Helper", "Bash\ncommand: git push origin main", CancellationToken.None);
        var id = await Request();
        a.Take(Message("original " + id));
        await Until(() => Said == 2);
        Assert.Contains("cannot be shown here", Last.Text);
        a.Take(Message("1", quotes: "request " + id));
        a.Take(Message("approve " + id));
        await Until(() => Said == 4);
        Assert.False(asked.IsCompleted);
        a.Take(Message("deny " + id));
        Assert.Equal("The owner said no.", await asked);
    }

    [Theory, InlineData("1", true), InlineData("2", false)]
    public async Task A_permission_is_answered_by_its_number(string number, bool yes)
    {
        var a = Make();
        var asked = a.Ask("Helper", "Bash\ncommand: git push", CancellationToken.None);
        var id = await Request();
        a.Take(Message(id + " 7"));
        await Until(() => Said == 2);
        Assert.Contains($"*{id} 1*, *{id} 2*", Last.Text);
        Assert.False(asked.IsCompleted);
        a.Take(Message(id + " " + number));
        Assert.Equal(yes ? null : "The owner said no.", await asked);
    }

    [Fact]
    public async Task It_speaks_the_language_of_the_conversation()
    {
        bool? pt = true;
        var a = new Approvals(_store) { Speaks = () => pt, Where = () => new() { Account = "phone", Conversation = "home" }, Send = (project, to, text, _) => { lock (_said) _said.Add((project, to, text)); return Task.FromResult(Handover.Sent); } };
        var asked = a.Ask("Helper", "Bash\ncommand: rm -rf build", CancellationToken.None);
        var id = await Request();
        Assert.Contains("*O que pede:* rodar um comando no computador. Ele apaga arquivos: `build`.\n*1*. *Aprovar*: faz, só desta vez.\n*2*. *Negar*", Last.Text);
        a.Take(Message("1", quotes: Last.Project));
        Assert.Null(await asked);
        await Until(() => Said == 2);
        Assert.Contains("Aprovado", Last.Text);
        Assert.Equal("yes", Texts.T("yes", "sim")); // the rest of the program stays as it was
        pt = false;
        Texts.Use("pt");
        try { asked = a.Ask("Helper", "Bash\ncommand: rm -rf build", CancellationToken.None); await Request(3); Assert.Contains("*It asks:* to run a command", Last.Text); }
        finally { Texts.Use("en"); }
        a.Take(Message("2", quotes: Last.Project));
        await asked;
    }

    // ---------------------------------------------------------------- terminals

    private static LiveSession Terminal(long at = 1, string status = "waiting") => new() { Pid = 7, Cli = "claude", Folder = "/code", Name = "Shop", Args = [], Status = status, StatusAt = at };

    [Fact]
    public void A_yes_that_lasts_is_whole_and_only_pressed_by_its_number()
    {
        var q = ScreenQuestion.Read(Command())!;
        Assert.Equal([@"Yes, and don't ask again for mkdir aaa * and echo commands in C:\code"], q.Always);
        Assert.Empty(ScreenQuestion.Read(Command().Replace("mkdir aaa *", "mkdir aaa…"))!.Always); // it does not say all of it
        foreach (var which in new[] { 0, 2 }) Assert.False(ScreenQuestion.AnswerAlways(() => Command(), _ => Assert.Fail("moved"), () => Assert.Fail("accepted"), q.Print, which, 1));
        var (cursor, entered) = (1, 0);
        Assert.True(ScreenQuestion.AnswerAlways(() => entered == 0 ? Command(cursor: cursor) : "", down => cursor += down ? 1 : -1, () => entered = cursor, q.Print, 1, 1));
        Assert.Equal(2, entered);
    }

    [Theory]
    [InlineData("always @", false, true), InlineData("sempre", true, true), InlineData("permitir sempre @", false, true), InlineData("Sempre permitir", true, true), InlineData("sempre 1 @", false, true), InlineData("sempre @ 1", false, true), InlineData("2", true, true), InlineData("@ 2", false, true), InlineData("1", true, null)]
    [InlineData("sempre 2 @", false, false), InlineData("approve @", false, null)]
    public async Task The_owner_may_say_always(string words, bool quote, bool? always)
    {
        var (pressed, once) = (new List<int>(), 0);
        var a = new Approvals(_store)
        {
            Where = () => new() { Account = "phone", Conversation = "home" }, Grace = TimeSpan.Zero, Send = (project, to, text, _) => { lock (_said) _said.Add((project, to, text)); return Task.FromResult(Handover.Sent); },
            Screen = _ => Command(), Look = l => l, Press = (_, _, _) => { once++; return true; }, Always = (_, _, which) => { pressed.Add(which); return true; },
        };
        await a.Watch([Terminal()]);
        var id = await Request();
        Assert.Contains(@"*2*. *Always*: does it, and does not ask again for this: “Yes, and don't ask again for mkdir aaa * and echo commands in C:\code”", Last.Text);
        words = words.Replace("@", id);
        var quotes = quote ? "request " + id : null;
        foreach (var who in new[] { "execute", "read", null })  a.Take(Message(words, who, quotes: quotes));
        await Until(() => Said == 3);
        Assert.Empty(pressed);
        a.Take(Message(words, quotes: quotes));
        await Until(() => Said == 4);
        Assert.Equal(always == true ? [1] : [], pressed);
        Assert.Equal(always is null ? 1 : 0, once);
        Assert.Contains(always switch { true => "Always approved", false => "Nothing was done", _ => "Approved" }, Last.Text);
    }

    [Fact]
    public async Task A_yes_that_lasts_is_not_offered_when_it_does_not_fit()
    {
        var a = Make(_ => Command().Replace("mkdir aaa *", "mkdir " + new string('a', 320) + " *"));
        await a.Watch([Terminal()]);
        await Request();
        Assert.DoesNotContain("*always", Last.Text);
    }

    [Fact]
    public async Task What_has_no_yes_that_lasts_says_so()
    {
        var a = Make();
        var asked = a.Ask("Helper", "Bash\ncommand: git push", CancellationToken.None);
        var id = await Request();
        Assert.DoesNotContain("always", Last.Text);
        a.Take(Message("always " + id));
        await Until(() => Said == 2);
        Assert.Contains("no answer that lasts", Last.Text);
        Assert.False(asked.IsCompleted);
        a.Take(Message("deny " + id));
        await asked;
    }

    [Fact]
    public async Task A_terminal_that_stopped_asks_once_and_gets_the_answer()
    {
        var pressed = new List<(string Print, bool Yes)>();
        var a = Make(_ => Command(), press: (_, print, yes) => { pressed.Add((print, yes)); return true; });
        await a.Watch([Terminal()]);
        await a.Watch([Terminal()]);
        Assert.Equal(1, Said);
        Assert.Contains("*Shop*", Last.Text);
        a.Take(Message("approve " + await Request()));
        await Until(() => Said == 2);
        Assert.Equal([(ScreenQuestion.Read(Command())!.Print, true)], pressed);
        await a.Watch([Terminal(2)]); // the same command again is another request
        Assert.Equal(3, Said);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task What_the_courier_will_never_send_is_asked_once_and_shown_here(bool unknown)
    {
        var (place, screen) = ("home", Command());
        var a = new Approvals(_store)
        {
            Where = () => new() { Account = "phone", Conversation = place }, Grace = TimeSpan.Zero, UnknownFor = TimeSpan.Zero, Screen = _ => screen, Look = l => l,
            Send = (project, to, text, _) => { lock (_said) _said.Add((project, to, text)); return place == "other" ? Task.FromResult(Handover.Sent) : throw (unknown ? (Exception)new CourierUnknown("Unknown target: home") : new CourierRefused("Unknown target: home")); },
        };
        for (var i = 0; i < 3; i++) await a.Watch([Terminal()]);
        Assert.Equal((1, 0), (Said, a.Count));
        Assert.Contains("Shop waits for your approval, and you could not be asked by message: Unknown target", a.Problem);
        Assert.Single(File.ReadAllLines(_store.PathOf("agent-tray.log")), l => l.Contains("approval of a terminal"));
        screen = Command("ls"); // another question
        await a.Watch([Terminal()]);
        Assert.Equal(2, Said);
        place = "other"; // where to ask was put right
        await a.Watch([Terminal()]);
        Assert.Equal((3, 1, null), (Said, a.Count, a.Problem));
    }

    [Fact]
    public async Task What_may_still_go_is_asked_again()
    {
        var a = new Approvals(_store) { Where = () => new(), Grace = TimeSpan.Zero, Screen = _ => Command(), Send = (_, _, _, _) => throw new CourierUnknown("Unknown target: home") };
        await a.Watch([Terminal()]); // it may have just started
        Assert.Null(a.Problem);
        var off = new Approvals(_store) { Where = () => new(), Grace = TimeSpan.Zero, UnknownFor = TimeSpan.Zero, Screen = _ => Command(), Send = (_, _, _, _) => throw new InvalidOperationException("off") };
        await off.Watch([Terminal()]);
        Assert.Null(off.Problem);
    }

    [Fact]
    public async Task What_changed_meanwhile_is_not_answered()
    {
        var now = Terminal(2);
        var a = Make(_ => Command(), _ => now, (_, _, _) => { Assert.Fail("pressed"); return true; });
        await a.Watch([Terminal()]);
        var id = await Request();
        a.Take(Message("approve " + id)); // the question is equal, but it is a later one
        await Until(() => Said == 2);
        Assert.Contains("no longer open", Last.Text);
        await a.Watch([Terminal(2)]);
        Assert.Equal(3, Said);
        var other = await Request(3);
        Assert.NotEqual(id, other);
        await a.Watch([Terminal(2, "idle")]); // answered at the computer
        Assert.Equal(0, a.Count);
        a.Take(Message("approve " + other));
        await Until(() => Said == 4);
        Assert.Contains("no longer open", Last.Text);
    }

    [Fact]
    public async Task A_question_that_is_not_a_yes_or_no_only_warns()
    {
        var a = Make(_ => "something else");
        await a.Watch([Terminal()]);
        await a.Watch([Terminal()]);
        Assert.Equal(1, Said);
        Assert.Contains("on the computer", Last.Text);
        Assert.Equal(0, a.Count);
    }

    [Fact]
    public async Task What_did_not_fit_can_only_be_denied()
    {
        var pressed = new List<bool>();
        var a = Make(_ => Command().Replace(" tab to amend", " ↑ 3 more lines\n tab to amend"), press: (_, _, yes) => { pressed.Add(yes); return true; });
        await a.Watch([Terminal()]);
        var id = await Request();
        a.Take(Message("approve " + id));
        await Until(() => Said == 2);
        Assert.Empty(pressed);
        a.Take(Message("deny " + id));
        await Until(() => Said == 3);
        Assert.Equal([false], pressed);
    }

    [Theory, MemberData(nameof(Disguised))]
    public async Task What_was_hidden_can_only_be_denied(string command)
    {
        var pressed = new List<bool>();
        var a = Make(_ => Command(command), press: (_, _, yes) => { pressed.Add(yes); return true; });
        await a.Watch([Terminal()]);
        var id = await Request();
        Assert.DoesNotContain("hidden-command", Last.Text);
        Assert.Contains("A part of it is hidden here", Last.Text);
        Assert.DoesNotContain("*approve", Last.Text);
        a.Take(Message("approve " + id));
        await Until(() => Said == 2);
        Assert.Contains("only be approved on the computer", Last.Text);
        a.Take(Message("yes", quotes: "request " + id));
        await Until(() => Said == 3);
        Assert.Empty(pressed);
        Assert.Equal(1, a.Count);
        a.Take(Message("deny " + id));
        await Until(() => Said == 4);
        Assert.Contains("Denied", Last.Text);
        Assert.Equal([false], pressed);
    }

    [Fact]
    public async Task A_place_that_cannot_be_checked_is_not_kept()
    {
        using var hub = new Hub(_store);
        foreach (var place in new ApprovalConfig[] { new() { Account = "phone" }, new() { Account = "phone", Conversation = "home" } }) // the courier is not set
            Assert.False((await hub.Handle(new() { Command = "settings", Settings = new() { AgentsFolder = _dir, Approvals = place } })).Ok);
        Assert.Null(hub.Settings.Approvals);
    }

    [Fact]
    public async Task Whoever_is_at_the_computer_has_time_to_answer()
    {
        var a = new Approvals(_store) { Where = () => new(), Send = (_, _, t, _) => { Assert.Fail(t); return Task.FromResult(Handover.Sent); }, Screen = _ => Command() };
        await a.Watch([Terminal()]);
        await a.Watch([Terminal(1, "working")]);
    }
}
