using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class RouteTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public RouteTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose()
    {
        // The state may still be on its way to the disk.
        for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); }
    }

    private static string Line(string conversation, string? authority, string id = "1", string text = "hi", bool forAnother = false) =>
        $$"""{"id":"{{id}}","authority":{{(authority is null ? "null" : $"\"{authority}\"")}},"conversation":"{{conversation}}","text":"{{text}}","for":{{(forAnother ? """{"agent":"Codex","project":"shop"}""" : """{"agent":"*","project":"shop"}""")}}}""";

    /// <summary>Turned off, so that nothing really runs: what matters is what stays in the queue.</summary>
    private Agent Make(string name, ServiceConfig? service = null, string permission = Permissions.Full, string cli = "claude", string? mcp = null) =>
        new(_store, Agent.Create(_dir, new() { Name = name, Cli = cli, Enabled = false, Service = service, Permission = permission, McpConfig = mcp }));

    private static readonly List<RouteConfig> Routes =
    [
        new() { Account = "phone", Conversation = "work", Agent = "helper" }, new() { Account = "phone", Conversation = "ana", Agent = "ana", Permission = "safe" },
        new() { Account = "phone", Agent = "front" }, new() { Account = "bot", Conversation = "work-bot", Agent = "other" },
    ];

    [Theory]
    [InlineData("work", "owner", false, "helper")]
    [InlineData("ana", "read", false, "ana")]
    [InlineData("work", null, false, null)] // nobody knows who
    [InlineData("work-bot", "owner", false, null)] // another account
    [InlineData("guest-1", "guest", false, "front")]
    [InlineData("work", "guest", false, "front")] // a stranger never enters by the door of someone else
    [InlineData("joao", "read", false, "front")]
    [InlineData("work", "owner", true, "helper")] // who answers a conversation gets all of it, even what quotes another name
    [InlineData("joao", "read", true, null)] // another program answers this one
    [InlineData("home", "owner", false, null)] // the owner is not a customer
    public void Each_message_goes_to_the_agent_of_its_route(string conversation, string? authority, bool forAnother, string? agent) =>
        Assert.Equal(agent, Router.Choose("phone", Routes, Incoming.Read(Line(conversation, authority, forAnother: forAnother))!.Value)?.Agent);

    [Fact]
    public void Who_may_only_read_never_gives_the_agent_more_than_talk()
    {
        Assert.Equal(Permissions.Safe, Incoming.Read(Line("work", "read"))!.Value.Message.Permission);
        Assert.Null(Incoming.Read(Line("work", "owner"))!.Value.Message.Permission);
        var a = Make("Helper", permission: Permissions.Auto);
        if (Programs.Find("claude") is null) return;
        Assert.DoesNotContain("auto", a.Command("x", null, Permissions.Safe).Args);
        Assert.DoesNotContain("--dangerously-skip-permissions", a.Command("x", null, Permissions.Full).Args); // a route does not give what the agent does not have
    }

    [Fact]
    public async Task Over_the_limit_it_says_so_once_and_stops()
    {
        var a = Make("Front", new() { Enabled = true, MessagesPerDay = 2 });
        var said = new List<string>();
        a.Reply = (_, text, _) => { lock (said) said.Add(text); return Task.FromResult(true); };
        for (var i = 0; i < 6; i++)
        {
            var m = Incoming.Read(Line("guest-1", "guest", $"m{i}"))!.Value;
            m.Message.From = "phone/guest-1";
            Listener.Give(a, m);
        }
        await Until(() => said.Count > 0);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(2, a.Queued);
        Assert.Single(said);
        Assert.True(a.WithinLimit("phone/guest-2", out _)); // the others are not punished
    }

    [Fact]
    public void An_agent_for_other_people_has_nothing_in_its_hands()
    {
        Assert.Contains("only talk", Assert.Throws<InvalidOperationException>(() => Make("Grok", new() { Enabled = true }, cli: "grok").Command("x", null, null)).Message);
        if (Programs.Find("claude") is not null)
        {
            File.WriteAllText(Path.Combine(_dir, "mcp.json"), """{"mcpServers":{"orders":{"command":"x"}}}""");
            var args = Make("Shop", new() { Enabled = true }, mcp: Path.Combine(_dir, "mcp.json")).Command("hello", null, Permissions.Full).Args;
            Assert.Equal("", args[args.IndexOf("--tools") + 1]);
            Assert.Equal("", args[args.IndexOf("--setting-sources") + 1]);
            Assert.Contains("--strict-mcp-config", args);
            Assert.Contains("--allowedTools=mcp__orders", args);
            Assert.DoesNotContain("--dangerously-skip-permissions", args);
        }
        static bool Escaped(string cli, string line) { using var j = JsonDocument.Parse(line); return Cli.Get(cli).Escaped(j.RootElement); }
        Assert.True(Escaped("claude", """{"type":"system","subtype":"init","tools":["mcp__orders__find","Read"]}"""));
        Assert.False(Escaped("claude", """{"type":"system","subtype":"init","tools":["mcp__orders__find"]}"""));
        Assert.True(Escaped("codex", """{"type":"item.started","item":{"type":"command_execution","command":"ls"}}"""));
        Assert.True(Escaped("opencode", """{"type":"tool_use","part":{"tool":"read","state":{"status":"completed"}}}"""));
        Assert.False(Escaped("opencode", """{"type":"tool_use","part":{"tool":"read","state":{"status":"error"}}}"""));
    }

    [Fact]
    public void Lists_the_conversations_of_each_account_and_whoever_is_in_none()
    {
        var r = Courier.Parse("""{"accounts":[{"id":"phone","channel":"whatsapp","label":"Phone","state":"connected"},{"id":"bot","channel":"telegram","label":"Bot","state":"off"}]}""",
            """{"conversations":[{"alias":"work","label":"Work","kind":"group","account":"phone","projects":["*"],"people":[]}]}""");
        Assert.Equal(["phone:work:group", "phone::others", "bot::others"], r.Select(c => $"{c.Account}:{c.Alias}:{c.Kind}"));
    }

    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(20, TestContext.Current.CancellationToken); Assert.True(done()); }

    [Fact]
    public async Task An_answer_waits_for_the_courier_and_what_already_went_is_not_repeated()
    {
        var a = Make("Helper");
        a.RetryAfter = TimeSpan.FromMilliseconds(20);
        var (sent, calls) = (new List<string>(), 0);
        a.Reply = (_, text, voice) =>
        {
            calls++;
            if (voice) return Task.FromResult(false); // refused by voice: the same goes in writing
            if (calls is 3 or 4) throw new InvalidOperationException("off");
            sent.Add(text);
            return Task.FromResult(true);
        };
        a.Say(new() { Id = "1" }, new string('a', 900) + "\n\n" + new string('b', 90), true);
        a.Say(new() { Id = "2" }, new string('c', 1000) + "\n\n" + new string('d', 1000));
        await Until(() => sent.Count == 3);
        Assert.Equal([992, 1000, 1000], sent.Select(s => s.Length));
        await Until(() => !File.ReadAllText(_store.PathOf("agents", "helper", "state.json")).Contains("dddd"));
    }

    [Fact]
    public void An_answer_that_did_not_go_out_is_there_after_a_restart()
    {
        var folder = Agent.Create(_dir, new() { Name = "Helper", Enabled = false });
        new Agent(_store, folder).Say(new() { Id = "1" }, "done");
        var said = new List<string>();
        var again = new Agent(_store, folder) { Reply = (_, text, _) => { said.Add(text); return Task.FromResult(true); } };
        again.Wake();
        Assert.True(SpinWait.SpinUntil(() => said.Count == 1, 5000));
    }

    [Fact]
    public void Who_may_only_read_gets_an_agent_that_only_talks()
    {
        Assert.Contains("only talk", Assert.Throws<InvalidOperationException>(() => Make("Grok", cli: "grok").Command("x", null, Permissions.Safe)).Message);
        if (Programs.Find("claude") is null) return;
        var args = Make("Mine", mcp: "mcp.json").Command("x", null, Permissions.Safe).Args;
        Assert.Equal("", args[args.IndexOf("--tools") + 1]);
        Assert.DoesNotContain(args, x => x.StartsWith("--mcp-config")); // the tools of its owner stay out
    }

    [Fact]
    public void Stop_only_takes_what_came_from_that_conversation()
    {
        var a = Make("Helper");
        foreach (var from in new[] { "phone/ana", "phone/work", "phone/ana" }) a.Ask(new() { Id = Guid.NewGuid().ToString(), Text = "x", From = from });
        Assert.True(a.Stop("phone/ana"));
        Assert.Equal(1, a.Queued);
        Assert.False(a.Stop("phone/ana"));
        Assert.True(a.Stop());
    }

    [Fact]
    public async Task A_terminal_gets_a_message_only_when_it_is_free_and_only_once()
    {
        LiveSession? live = null;
        var (opened, typed, told) = (0, new List<string>(), new List<string>());
        LiveSession Now(string status, bool ready = true) => new() { Cli = "claude", Folder = "/", Args = [], Status = status, Ready = ready };
        var d = new Deliveries(_store)
        {
            Look = _ => live, Open = _ => { opened++; return Task.CompletedTask; }, Type = (_, line) => { typed.Add(line); live = Now("working"); },
            Send = (_, text, _) => { told.Add(text); return Task.FromResult(true); }, Step = TimeSpan.FromMilliseconds(10), Patience = TimeSpan.FromMilliseconds(400),
        };
        Assert.True(d.Add("a1b2c3", new() { Id = "m1", Text = "{\"text\":\"hi \u001b[31m\u0003\"}" }));
        Assert.False(d.Add("a1b2c3", new() { Id = "m1" }));
        await Until(() => opened > 0);
        live = Now("idle", false); // open, and still loading
        await Task.Delay(60, TestContext.Current.CancellationToken);
        live = Now("waiting");
        await Until(() => told.Count == 1); // stopped at a question: the person hears about it once
        Assert.Empty(typed);
        live = Now("idle");
        await Until(() => typed.Count == 1);
        Assert.DoesNotContain(typed[0], char.IsControl);
        var id = typed[0].Split(" reply ")[1][..6];
        d.Add("a1b2c3", new() { Id = "m2", Text = "second" });
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Single(typed); // it is working
        live = Now("idle");
        await Until(() => typed.Count == 2);
        await d.Reply(id, "the answer");
        Assert.Equal("the answer", told[^1]);
        await Assert.ThrowsAsync<ArgumentException>(() => d.Reply("ffffff", "x"));
    }

    [Fact]
    public async Task A_message_that_quotes_a_notice_of_Agent_Tray_reaches_the_agent_whose_own_conversation_it_is()
    {
        var agent = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper", Inbox = new() { Conversation = "home", Project = "house" } })) { Pretend = _ => new TaskCompletionSource<string>().Task };
        var off = Make("Sleeper");
        var said = new Said(_store);
        said.Add("home", "approvals", "Shop is stopped at a question");
        said.Add("other", "approvals", "not from here");
        var (typed, told) = (new List<QueuedMessage>(), new List<string>());
        var router = new Router("phone", new Courier("", _store), _store, () => [new() { Account = "phone", Conversation = "shop", Agent = "terminal:a1b2c3" }], _ => null,
            id => id == "terminal:a1b2c3" ? new() { Id = "a1b2c3", Name = "My shop", Folder = "/work/shop" } : null, (_, m) => typed.Add(m))
        {
            Warn = (_, text, _) => told.Add(text), Own = talk => talk == "home" ? agent : talk == "off" ? off : null, Before = new Said(_store).Before, // read again from the disk
            Approval = m => m.Words == "yes",
        };
        string Quoting(string id, string conversation, string? name, string text = "close it", string authority = "owner") =>
            $$"""{"id":"{{id}}","account":"phone","authority":"{{authority}}","conversation":"{{conversation}}","text":"{{text}}","for":{{(name is null ? "null" : $$"""{"agent":"{{name}}","project":"approvals"}""")}}}""";

        await router.Keep(Quoting("m1", "home", "Agent Tray"));
        Assert.Equal(1, agent.Queued);
        var queued = JsonSerializer.Deserialize(File.ReadAllText(_store.PathOf("agents", "helper", "state.json")), FileJson.Default.AgentState)!.Queue[0];
        Assert.Contains("Shop is stopped at a question", queued.Text);
        Assert.DoesNotContain("not from here", queued.Text);
        Assert.Contains("close it", queued.Text);
        Assert.Equal("", queued.From); // the same conversation as everything else that comes there
        await router.Keep(Quoting("m1", "home", "Agent Tray"));
        await router.Keep(Quoting("m2", "home", "Agent Tray", "yes")); // the approvals come first
        Assert.Equal(1, agent.Queued);
        Assert.Empty(told);

        // Its own listener gets these, or another program does.
        await router.Keep(Quoting("m3", "home", null));
        await router.Keep(Quoting("m4", "home", "Helper"));
        await router.Keep(Quoting("m5", "home", "Claude Code"));
        await router.Keep(Quoting("m6", "off", "Agent Tray"));
        await router.Keep(Quoting("m7", "home", "Agent Tray", authority: "guest"));
        Assert.Equal(1, agent.Queued);
        Assert.Equal([Notices.Nobody, Notices.Nobody, Notices.Nobody, Notices.Off("Sleeper")], told);

        // What it sent by itself, signed with the name of its CLI: only its project tells that it was it. What has its name comes by its own listener.
        string Signed(string id, string name, string project, string authority = "owner") => Quoting(id, "home", name, authority: authority).Replace("\"approvals\"", $"\"{project}\"");
        await router.Keep(Signed("m9", "opencode", "house"));
        await router.Keep(Signed("m10", "opencode", "Helper")); // its folder
        Assert.Equal(3, agent.Queued);
        await router.Keep(Signed("m11", "opencode", "house", "guest"));
        await router.Keep(Signed("m12", "Helper", "house"));
        await router.Keep(Signed("m13", "opencode", "elsewhere"));
        Assert.Equal(3, agent.Queued);

        await router.Keep(Quoting("m8", "shop", "Agent Tray")); // the same where a route answers
        Assert.Contains("this quotes a notice that Agent Tray itself sent", typed.Single().Text);
        Assert.Contains("no longer known", typed[0].Text);
    }

    private sealed class Box(string account, Store store, List<RouteConfig> routes, Func<string, Agent?> find, Func<string, SavedSession?> terminal, List<QueuedMessage> typed, List<(string Text, bool UnlessRead)> told)
    {
        public readonly Router Router = new(account, new Courier("", store), store, () => routes, find, terminal, (_, m) => typed.Add(m)) { Warn = (_, text, why) => told.Add((text, why is not null)) };
    }

    [Fact]
    public async Task A_message_that_quotes_a_name_that_is_not_exactly_the_one_of_the_agent_reaches_it_and_nothing_is_left_out_in_silence()
    {
        var agent = new Agent(_store, Agent.Create(_dir, new() { Name = "Radar de IA" })) { Pretend = _ => new TaskCompletionSource<string>().Task };
        var off = Make("Sleeper");
        var (typed, told) = (new List<QueuedMessage>(), new List<(string Text, bool UnlessRead)>());
        List<RouteConfig> routes = [new() { Account = "phone", Conversation = "radar", Agent = "radar-de-ia" }, new() { Account = "phone", Conversation = "shop", Agent = "terminal:a1b2c3" },
            new() { Account = "phone", Conversation = "off", Agent = "sleeper" }, new() { Account = "phone", Conversation = "gone", Agent = "deleted" }];
        var box = new Box("phone", _store, routes, id => id == "radar-de-ia" ? agent : id == "sleeper" ? off : null, id => id == "terminal:a1b2c3" ? new() { Id = "a1b2c3", Name = "My shop", Folder = "/work/shop" } : null, typed, told).Router;
        string Quoting(string id, string conversation, string? name, string project = "x", string? authority = "owner", string more = "") => $$"""{"id":"{{id}}","account":"phone","authority":{{(authority is null ? "null" : $"\"{authority}\"")}},"role":"participant","conversation":"{{conversation}}","text":"when?","for":{{(name is null ? "null" : $$"""{"agent":"{{name}}","project":"{{project}}"}""")}}{{more}}}""";

        Assert.True(await box.Keep(Quoting("m1", "radar", "Radar")));
        Assert.Equal(1, agent.Queued);
        Assert.Contains("not your name", File.ReadAllText(_store.PathOf("agents", "radar-de-ia", "state.json")));
        await box.Keep(Quoting("m2", "shop", "Claude Code", "shop"));
        await box.Keep(Quoting("m3", "shop", "Other", "other"));
        Assert.StartsWith("{", typed[0].Text); // the session in that terminal wrote what is quoted
        Assert.StartsWith("[Agent Tray: this quotes", typed[1].Text);
        Assert.Empty(told);

        // What reaches nobody is told, each for its reason, and all of it is in the log.
        await box.Keep(Quoting("m4", "shop", null, authority: "read"));
        await box.Keep(Quoting("m5", "off", null));
        await box.Keep(Quoting("m6", "gone", null));
        await box.Keep(Quoting("m7", "home", null));
        await box.Keep(Quoting("m8", "radar", null, authority: null, more: ",\"forwarded\":true"));
        await box.Keep(Quoting("m9", "radar", null, authority: null, more: ",\"courier_note\":true"));
        Assert.Equal([(Notices.OnlyOrders, false), (Notices.Off("Sleeper"), false), (Notices.Gone, false), (Notices.Nobody, true), (Notices.Uncertain, false), (Notices.Unreadable, false)], told);
        await box.Keep(Quoting("m10", "home", null, authority: "guest")); // a stranger is not told, but it is in the log
        Assert.True(await box.Keep("{"));
        Assert.Equal(6, told.Count);
        Assert.Equal(10, _store.Trail.Last(null, 100).Count(s => s.What == "received"));
        Assert.Equal(["m4", "m5", "m6", "m8", "m9", "m10"], _store.Trail.Last(null, 100).Where(s => s.What == "dropped" && s.Why is { Length: > 0 }).Select(s => s.Id));
        Assert.Contains("not a message", File.ReadAllText(_store.PathOf("agent-tray.log")));
        foreach (var file in new[] { "agent-tray.log", "messages.jsonl" }) Assert.DoesNotContain("when?", File.ReadAllText(_store.PathOf(file)));
    }

    [Fact]
    public async Task What_could_not_be_kept_comes_again_and_in_the_end_is_told()
    {
        var told = new List<(string Text, bool UnlessRead)>();
        var box = new Box("phone", _store, [new() { Account = "phone", Conversation = "team", Agent = "x" }], _ => throw new IOException("disk full"), _ => null, [], told).Router;
        Assert.False(await box.Keep(Line("team", "owner")));
        Assert.False(await box.Keep(Line("team", "owner")));
        Assert.True(await box.Keep(Line("team", "owner")));
        Assert.Equal([(Notices.NotDelivered, false)], told);
    }

    [Fact]
    public async Task A_notice_waits_for_the_courier_and_survives_a_restart()
    {
        var (sent, off, readers) = (new List<string>(), true, 0);
        Notices New() => new(_store)
        {
            Send = (id, _) => { if (off) throw new InvalidOperationException("off"); lock (sent) sent.Add(id); return Task.FromResult(true); },
            Readers = _ => Task.FromResult<int?>(readers), Grace = TimeSpan.FromMilliseconds(100), Retry = TimeSpan.FromMilliseconds(20),
        };
        New().Add("m1", "phone/team", "nobody");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Contains("m1", Store.ReadShared(_store.PathOf("notices.json")));
        var again = New();
        again.Wake();
        off = false;
        await Until(() => sent.Contains("m1"));
        await Task.Delay(200, TestContext.Current.CancellationToken);
        sent.Clear();
        again.Add("m2", "phone/team", "nobody"); // told a moment ago
        again.Add("m3", "phone/ana", "nobody", "no route");
        await Until(() => sent.Count == 1);
        Assert.Equal(["m3"], sent);
        await Until(() => Steps("m3") == "dropped told");
        readers = 1; // another program took it
        again.Add("m4", "phone/bia", "nobody", "no route");
        await Until(() => Steps("m4") == "read");
        // The own conversation of an agent: heard twice, and never dropped.
        foreach (var who in new[] { null, "radar" }) _store.Trail.Put("m5", "phone/radar", "received", who);
        _store.Trail.Put("m5", "phone/radar", "answered", "radar");
        again.Add("m5", "phone/radar", "nobody", "no route");
        await Until(() => !File.ReadAllText(_store.PathOf("notices.json")).Contains("m5"));
        Assert.Equal("received answered", Steps("m5"));
        Assert.Equal(["m3"], sent);
    }

    [Fact]
    public async Task Marks_go_in_order_and_only_on_messages_of_the_courier()
    {
        var put = new List<string>();
        var m = new Marks(async (state, ids) => { if (state == "read") await Task.Delay(50); lock (put) put.Add($"{state} {string.Join(",", ids)}"); }, _store);
        m.Put(Marks.Read, ["1781103691000-0123456789abcdef", "m1"]);
        m.Put(Marks.Done, ["m1"]);
        m.Put(Marks.Done, ["1781103691000-0123456789abcdef"]);
        await Until(() => put.Count == 2);
        Assert.Equal(["read 1781103691000-0123456789abcdef", "done 1781103691000-0123456789abcdef"], put);
    }

    // ---------------------------------------------------------------- until there is an answer

    private string Steps(string id) => string.Join(" ", _store.Trail.Last(id, 1).Select(s => s.What));

    private LiveSession? _live = Idle;
    private bool? _took = true;
    private readonly List<string> _typed = [], _marks = [], _warned = [], _sent = [];
    private static LiveSession Idle => new() { Cli = "claude", Folder = "/", Args = [], Status = "idle", Ready = true };
    private static LiveSession Busy => new() { Cli = "claude", Folder = "/", Args = [], Status = "working", Ready = true };

    private Deliveries Terminal(Func<string, Task>? open = null) => new(_store)
    {
        Look = _ => _live, Open = open ?? (_ => Task.CompletedTask), Type = (_, line) => { _typed.Add(line); _live = Busy; }, Took = (_, _) => _took,
        Send = (_, text, _) => { _sent.Add(text); return Task.FromResult(true); }, Mark = (state, ids) => { lock (_marks) _marks.Add($"{state} {string.Join(",", ids)}"); }, Warn = (d, text) => { lock (_warned) _warned.Add($"{d.Message.Id} {text}"); },
        Step = TimeSpan.FromMilliseconds(10), Silence = TimeSpan.FromMilliseconds(80), Patience = TimeSpan.FromMilliseconds(150),
    };
    private static QueuedMessage From(string id) => new() { Id = id, Text = $"<{id}>", From = "phone/team", At = DateTimeOffset.Now };
    private static string IdIn(string line) => line.Split(" reply ")[1][..6];

    [Fact]
    public async Task A_terminal_shows_that_it_read_and_that_it_finished()
    {
        _live = Busy;
        var d = Terminal();
        d.Add("a1b2c3", From("m1"));
        d.Add("a1b2c3", From("m2"));
        await Task.Delay(60, TestContext.Current.CancellationToken);
        Assert.Empty(_marks); // only waiting in the queue is not read
        _live = Idle;
        await Until(() => _marks.Count == 1);
        Assert.Equal("read m1,m2", _marks[0]);
        await d.Reply(IdIn(_typed[0]), "both done");
        Assert.Equal(["read m1,m2", "done m1,m2"], _marks);
        _live = Idle;
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Single(_typed); // answered: no reminder
        Assert.Equal("queued delivered read answered", Steps("m1"));
        Assert.Equal("m1 m2", string.Join(" ", _store.Trail.Last("team", 5).Select(s => s.Id).Distinct()));
        Assert.Empty(_store.Trail.Last("nothing", 5));
        d.Add("a1b2c3", From("m2"));
        Assert.EndsWith("repeated", Steps("m2"));
        Assert.Empty(_warned);
    }

    [Fact]
    public async Task What_a_terminal_did_not_take_is_typed_again_and_in_the_end_the_conversation_is_told()
    {
        _took = false;
        var d = Terminal();
        d.Add("a1b2c3", From("m1"));
        await Until(() => _typed.Count == 1);
        _live = Idle;
        await Until(() => _typed.Count == 2);
        Assert.Contains("<m1>", _typed[1]);
        Assert.Empty(_warned);
        _live = Idle;
        await Until(() => _warned.Count == 1);
        Assert.Equal("m1 " + Notices.NotDelivered, _warned[0]);
        Assert.Empty(_marks); // nobody read it, so nothing says so
        Assert.Equal("queued delivered retried delivered failed", Steps("m1"));
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(2, _typed.Count);
    }

    [Fact]
    public async Task A_terminal_that_read_and_did_not_answer_is_reminded_once_and_then_the_conversation_is_told()
    {
        var d = Terminal();
        d.Add("a1b2c3", From("m1"));
        await Until(() => _typed.Count == 1);
        _live = Idle;
        await Until(() => _typed.Count == 2);
        Assert.Contains("still has no answer", _typed[1]);
        Assert.Equal(IdIn(_typed[0]), IdIn(_typed[1]));
        _live = Idle;
        await Until(() => _warned.Count == 1);
        Assert.Equal("m1 " + Notices.NoAnswer, _warned[0]);
        // Another one, that it closes in silence after the reminder.
        _live = Idle;
        d.Add("a1b2c3", From("m2"));
        await Until(() => _typed.Count == 3);
        _live = Idle;
        await Until(() => _typed.Count == 4);
        await d.Reply(IdIn(_typed[3]), "[silent]");
        _live = Idle;
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Empty(_sent);
        Assert.Equal("done m2", _marks[^1]);
        Assert.Equal((4, 1), (_typed.Count, _warned.Count));
        Assert.Equal(("queued delivered read reminded failed", "queued delivered read reminded closed"), (Steps("m1"), Steps("m2")));
    }

    [Fact]
    public async Task A_terminal_that_closes_before_the_answer_is_opened_again_and_reminded()
    {
        var opened = 0;
        var d = Terminal(_ => { opened++; _live = Idle; return Task.CompletedTask; });
        d.Add("a1b2c3", From("m1"));
        await Until(() => _marks.Count == 1);
        _live = null;
        await Until(() => _typed.Count == 2);
        Assert.Equal(1, opened);
        Assert.Contains("still has no answer", _typed[1]);
        d.Forget("a1b2c3");
        Assert.Equal("m1 " + Notices.Gone, _warned[0]);
    }

    [Fact]
    public async Task An_answer_that_did_not_go_out_is_still_owed()
    {
        var off = true;
        var d = new Deliveries(_store) { Look = _ => _live, Open = _ => Task.CompletedTask, Type = (_, line) => { _typed.Add(line); _live = Busy; }, Took = (_, _) => true, Step = TimeSpan.FromMilliseconds(10), Silence = TimeSpan.FromMilliseconds(80),
            Mark = (state, _) => _marks.Add(state), Send = (_, _, _) => off ? throw new InvalidOperationException("off") : Task.FromResult(true) };
        d.Add("a1b2c3", From("m1"));
        await Until(() => _marks.Count == 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.Reply(IdIn(_typed[0]), "x"));
        Assert.Equal(["read"], _marks);
        _live = Idle;
        await Until(() => _typed.Count == 2); // the reminder
        off = false;
        await d.Reply(IdIn(_typed[1]), "x");
        Assert.Equal(["read", "done"], _marks);
    }

    [Fact]
    public async Task An_agent_shows_that_it_read_and_that_it_finished_and_never_ends_in_silence_by_mistake()
    {
        var (said, answers) = (new List<string>(), new Queue<string>(["the answer", "[silent]", "", "I gave it to another", "all ready"]));
        var busy = false;
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper" }))
        {
            Reply = (_, text, _) => { lock (said) said.Add(text); return Task.FromResult(!text.StartsWith("refused")); }, Pretend = _ => Task.FromResult(answers.Dequeue()),
            Mark = (state, ids) => { if (ids.Any()) lock (_marks) _marks.Add($"{state} {string.Join(",", ids)}"); }, Warn = (m, text) => { lock (_warned) _warned.Add($"{m.Id} {text}"); }, Pending = _ => busy,
        };
        async Task Ask(string id, string? about = null) { a.Ask(new() { Id = id, Text = "x", From = "phone/team", Reply = true, Answers = about, At = DateTimeOffset.Now }); await Until(() => a.Queued == 0); await Task.Delay(60, TestContext.Current.CancellationToken); }
        await Ask("m1");
        await Until(() => _marks.Count == 2); // the mark comes right after the answer
        await Ask("m2");
        await Until(() => _marks.Count == 4);
        Assert.Equal(["read m1", "done m1", "read m2", "done m2"], _marks);
        Assert.Equal(["the answer"], said);
        await Ask("m3");
        Assert.StartsWith("⚠️", said[1]);
        Assert.Equal("read m3", _marks[^1]);
        busy = true; // it gave a task to a terminal: the message is finished when that ends
        await Ask("m4");
        Assert.Equal("read m4", _marks[^1]);
        busy = false;
        await Ask("n1", "m4");
        await Until(() => _marks[^1] == "done m4");
        answers.Enqueue("refused text");
        await Ask("m5");
        await Until(() => _warned.Count == 1);
        Assert.Equal("m5 " + Notices.Refused, _warned[0]);
        Assert.Equal("read m5", _marks[^1]);
        await Until(() => Steps("m5").EndsWith("failed"));
        Assert.Equal(["queued delivered read answered", "queued delivered read closed", "queued delivered read failed", "queued delivered read answered answered", "queued delivered read failed"], new[] { "m1", "m2", "m3", "m4", "m5" }.Select(Steps));
    }

    [Fact]
    public async Task Who_waits_for_an_agent_that_was_stopped_or_cannot_work_is_told()
    {
        var a = Make("Helper");
        a.Warn = (m, text) => _warned.Add($"{m.Id} {text}");
        foreach (var (id, from) in new[] { ("1", "phone/ana"), ("2", "phone/work"), ("3", "phone/work") }) a.Ask(new() { Id = id, Text = "x", From = from, Reply = true, At = DateTimeOffset.Now });
        a.Neglected(TimeSpan.FromMinutes(2));
        Assert.Empty(_warned);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        a.Neglected(TimeSpan.FromMilliseconds(10));
        a.Neglected(TimeSpan.FromMilliseconds(10));
        Assert.Equal(["1 " + Notices.Off("Helper"), "3 " + Notices.Off("Helper")], _warned);
        _warned.Clear();
        a.Stop(null, "phone/ana");
        Assert.Equal(["3 " + Notices.Stopped], _warned); // who asked for it knows
    }

    [Fact]
    public async Task What_waited_together_is_typed_together_and_who_wrote_hears_once_that_it_arrived()
    {
        LiveSession Now(string status) => new() { Cli = "claude", Folder = "/", Args = [], Status = status, Ready = true };
        var (live, typed, told, after) = (Now("working"), new List<string>(), new List<string>(), TimeSpan.FromMinutes(1));
        var d = new Deliveries(_store)
        {
            Look = _ => live, Open = _ => Task.CompletedTask, Type = (_, line) => { typed.Add(line); live = Now("working"); }, ReceivedAfter = () => after,
            Send = (x, text, _) => { lock (told) told.Add(x.Message.From + " " + text); return Task.FromResult(true); }, Step = TimeSpan.FromMilliseconds(10),
        };
        void Write(string id, string from = "phone/team") => d.Add("a1b2c3", new() { Id = id, Text = $"<{id}>", From = from, At = DateTimeOffset.Now });
        foreach (var id in new[] { "m1", "m2", "m3" }) Write(id);
        Write("n1", "phone/ana");
        await Until(() => told.Count == 2);
        Assert.Equal(["phone/ana " + Received.Busy, "phone/team " + Received.Busy], told.Order());
        Assert.Empty(typed);
        live = Now("idle");
        await Until(() => typed.Count == 1);
        Assert.True(typed[0].IndexOf("<m1>") < typed[0].IndexOf("<m2>") && typed[0].IndexOf("<m2>") < typed[0].IndexOf("<m3>"));
        Assert.DoesNotContain("<n1>", typed[0]); // another conversation: its answer goes elsewhere
        Assert.DoesNotContain(typed[0], char.IsControl);
        Write("m4"); // still the same wait
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Equal(2, told.Count);
        await d.Reply(typed[0].Split(" reply ")[1][..6], "done");
        Assert.Equal("phone/team done", told[^1]);
        live = Now("idle");
        await Until(() => typed.Count == 2);
        live = Now("idle");
        await Until(() => typed.Count == 3);
        // With the answers that wait is over, and the next message starts another one.
        foreach (var line in typed.Skip(1).ToList()) await d.Reply(line.Split(" reply ")[1][..6], "[silent]");
        live = Now("idle");
        after = TimeSpan.FromMilliseconds(150);
        Write("m5");
        await Until(() => typed.Count == 4);
        await Until(() => told[^1] == "phone/team " + Received.Slow);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(4, told.Count);
    }

    [Fact]
    public async Task Too_much_for_one_time_goes_in_two_and_nobody_is_told_when_it_is_off()
    {
        LiveSession Now(string status) => new() { Cli = "claude", Folder = "/", Args = [], Status = status, Ready = true };
        var (live, typed, told) = (Now("working"), new List<string>(), 0);
        var d = new Deliveries(_store) { Look = _ => live, Open = _ => Task.CompletedTask, Type = (_, line) => { typed.Add(line); live = Now("working"); }, Send = (_, _, _) => { told++; return Task.FromResult(true); }, Step = TimeSpan.FromMilliseconds(10) };
        // Letters that no id, in hexadecimal, can have by chance.
        foreach (var c in "xyz") d.Add("a1b2c3", new() { Id = $"{c}", Text = new string(c, 2900), From = "phone/team", At = DateTimeOffset.Now });
        live = Now("idle");
        await Until(() => typed.Count == 1);
        live = Now("idle");
        await Until(() => typed.Count == 2);
        Assert.Contains("yyy", typed[0]);
        Assert.DoesNotContain("zzz", typed[0]);
        Assert.Contains("zzz", typed[1]);
        Assert.Equal(0, told);
    }

    [Fact]
    public async Task An_agent_that_takes_long_says_once_that_the_message_arrived()
    {
        var (said, gate) = (new List<string>(), new TaskCompletionSource<string>());
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper" }))
        {
            Reply = (_, text, _) => { lock (said) said.Add(text); return Task.FromResult(true); }, ReceivedAfter = () => TimeSpan.FromMilliseconds(100), Pretend = _ => gate.Task,
        };
        a.Ask(new() { Id = "1", Text = "x", From = "phone/team", Reply = true, At = DateTimeOffset.Now });
        await Until(() => { a.Overdue(DateTimeOffset.Now); return said.Count == 1; });
        Assert.Equal(Received.Slow, said[0]);
        a.Ask(new() { Id = "2", Text = "y", From = "phone/team", Reply = true, At = DateTimeOffset.Now }); // the same wait
        a.Ask(new() { Id = "3", Text = "z", From = "phone/ana", Reply = true, At = DateTimeOffset.Now });
        a.Ask(new() { Id = "4", Text = "news of a task", From = "phone/bia", Reply = true, Answers = "0", At = DateTimeOffset.Now });
        a.Ask(new() { Id = "5", Text = "asked at the computer", At = DateTimeOffset.Now });
        await Until(() => { a.Overdue(DateTimeOffset.Now); return said.Count == 2; });
        await Task.Delay(200, TestContext.Current.CancellationToken);
        a.Overdue(DateTimeOffset.Now);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal([Received.Slow, Received.Slow], said);
        gate.SetResult("the answer");
        await Until(() => a.Queued == 0 && said.Count == 6);
        Assert.Equal(4, said.Count(x => x == "the answer")); // one for each time it worked, and nobody hears again that it arrived
    }

    private Agent Streaming(List<string> said) => new(_store, Agent.Create(_dir, new() { Name = "Helper" }))
    {
        Reply = (m, text, _) => { lock (said) said.Add($"{m.Id} {text}"); return Task.FromResult(true); },
        Fake = (prompt, session) => new("pwsh", ["-NoProfile", "-File", Path.Combine(AppContext.BaseDirectory, "fixtures", "fake-claude.ps1")], Cli.Line(prompt)) { Streams = true },
    };

    private static QueuedMessage From(string who, string id, string text) => new() { Id = id, Text = text, From = who, Reply = true, At = DateTimeOffset.Now };
    private static async Task Slowly(Func<bool> done) { for (var i = 0; i < 1500 && !done(); i++) await Task.Delay(20, TestContext.Current.CancellationToken); Assert.True(done()); }

    [Fact]
    public async Task A_helper_in_the_background_holds_neither_the_answer_nor_the_next_messages()
    {
        var said = new List<string>();
        var a = Streaming(said);
        a.Ask(From("phone/team", "1", "start helper"));
        await Slowly(() => said.Count == 1);
        Assert.Equal("1 started", said[0]);
        Assert.True(a.Working); // the helper goes on
        // If the computer stopped now, that work would not be forgotten.
        var asked = new List<string>();
        var after = new Agent(_store, a.Folder) { Reply = (_, _, _) => Task.FromResult(true), Pretend = p => { lock (asked) asked.Add(p); return Task.FromResult("[silent]"); } };
        Assert.Equal(1, after.Queued);
        after.Wake();
        await Slowly(() => after.Queued == 0);
        Assert.Contains(Agent.Cut, Assert.Single(asked));
        Assert.Equal(0, new Agent(_store, a.Folder).Queued); // once
        var run = Assert.Single(a.Runs).Pid;
        a.Ask(From("phone/team", "2", "hello"));
        await Slowly(() => said.Count == 2);
        Assert.Equal("2 answer to hello", said[1]);
        Assert.Equal(run, Assert.Single(a.Runs).Pid); // in the same run
        a.Ask(From("phone/team", "3", "end helper"));
        await Slowly(() => said.Count == 4);
        Assert.Equal(["3 helper ended", "3 its news"], said[2..]);
        await Slowly(() => !a.Working);
        Assert.Equal(0, a.Queued);
        await Slowly(() => Steps("2") == "queued delivered read answered"); // written right after the answer goes out
        a.Ask(From("phone/team", "4", "again"));
        await Slowly(() => said.Count == 5 && !a.Working);
        Assert.Equal("4 answer to again", said[4]);
    }

    [Fact]
    public async Task A_command_that_opencode_left_in_the_background_holds_neither_the_answer_nor_the_next_messages()
    {
        var said = new List<string>();
        var sessions = new List<string?>();
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper", Cli = "opencode" }))
        {
            Reply = (m, text, _) => { lock (said) said.Add($"{m.Id} {text}"); return Task.FromResult(true); },
            Fake = (prompt, session) => { lock (sessions) sessions.Add(session); return new("pwsh", ["-NoProfile", "-File", Path.Combine(AppContext.BaseDirectory, "fixtures", "fake-opencode.ps1")], prompt); },
        };
        a.Ask(From("phone/team", "1", "never ends"));
        await Slowly(() => said.Count == 1);
        Assert.Equal("1 answer to never ends", said[0]);
        Assert.True(a.Working); // the command goes on
        a.Ask(From("phone/team", "2", "hello"));
        await Slowly(() => said.Count == 2 && !a.Working);
        Assert.Equal("2 answer to hello", said[1]);
        Assert.Equal([null, "fake"], sessions); // the same conversation
        a.Ask(From("phone/team", "3", "ends soon"));
        await Slowly(() => said.Count == 4 && !a.Working);
        Assert.Equal(["3 answer to ends soon", "3 its news"], said[2..]);
        // Stopped by hand, it says nothing more.
        a.Ask(From("phone/team", "4", "never ends"));
        await Slowly(() => said.Count == 5);
        a.Stop();
        await Slowly(() => !a.Working);
        Assert.Equal(5, said.Count);
        Assert.Equal(0, a.Queued);
    }

    [Fact]
    public async Task What_arrives_in_the_middle_of_a_turn_is_read_there_and_another_conversation_does_not_wait()
    {
        var said = new List<string>();
        var a = Streaming(said);
        a.Ask(From("phone/team", "1", "a long step"));
        await Slowly(() => a.Doing == "Bash");
        a.Ask(From("phone/ana", "2", "hello"));
        await Slowly(() => said.Count == 1);
        Assert.StartsWith("2 answer to [Agent Tray: ", said[0]); // it knows that it also works elsewhere
        Assert.EndsWith("hello", said[0]);
        a.Ask(From("phone/team", "3", "and this"));
        await Slowly(() => said.Count == 2);
        Assert.Equal("1 both: and this", said[1]);
        await Slowly(() => Steps("3") == "queued delivered read answered"); // written right after the answer goes out
        await Slowly(() => !a.Working);
        Assert.Equal(0, a.Queued);
    }

    [Fact]
    public async Task What_could_not_be_written_down_is_not_handed_and_goes_in_the_next_look()
    {
        var said = new List<string>();
        var a = Streaming(said);
        a.Ask(From("phone/team", "1", "a long step"));
        await Slowly(() => a.Doing == "Bash");
        var (own, file) = (a.Config.Permission, _store.PathOf("agents", "helper", "state.json"));
        a.Config.Permission = Permissions.Full; // one with another permission waits
        a.Ask(From("phone/team", "2", "and this"));
        SilenceTests.Block(file);
        a.Config.Permission = own;
        a.Wake();
        Assert.Equal("queued", Steps("2"));
        SilenceTests.Free(file);
        a.Wake();
        await Slowly(() => said.Count == 1);
        Assert.Equal("1 both: and this", said[0]);
        await Slowly(() => !a.Working);
        Assert.Equal(0, a.Queued);
    }

    [Fact]
    public async Task When_agent_tray_ends_the_work_ends_and_waits_for_the_next_start()
    {
        var said = new List<string>();
        var a = Streaming(said);
        a.Ask(From("phone/team", "1", "freeze"));
        await Slowly(() => a.Doing == "Bash");
        a.Quit();
        await Slowly(() => !a.Working);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Empty(said);
        var asked = new List<string>();
        var after = new Agent(_store, a.Folder) { Pretend = p => { lock (asked) asked.Add(p); return Task.FromResult("done"); } };
        after.Wake();
        await Slowly(() => after.Queued == 0);
        Assert.Contains("Check what was already done", Assert.Single(asked));
    }

    [Fact]
    public async Task One_that_gives_no_sign_says_so_and_can_be_stopped()
    {
        var said = new List<string>();
        var a = Streaming(said);
        a.ReceivedAfter = () => TimeSpan.FromMinutes(1);
        a.Ask(From("phone/team", "1", "freeze"));
        await Slowly(() => a.Doing == "Bash");
        a.Ask(From("phone/team", "2", "are you there?"));
        var now = DateTimeOffset.Now;
        a.Overdue(now);
        Assert.Empty(said);
        a.Overdue(now.AddMinutes(2));
        a.Overdue(now.AddMinutes(2.5));
        await Slowly(() => said.Count == 1);
        Assert.Equal("2 " + Received.Step(2), said[0]);
        a.Ask(From("phone/team", "3", "?????")); // the one before was told, and this one is too
        a.Overdue(now.AddMinutes(4));
        await Slowly(() => said.Count == 2);
        Assert.Equal("3 " + Received.Step(4), said[1]);
        a.Overdue(now.AddMinutes(13));
        Assert.Equal(2, said.Count);
        a.Overdue(now.AddMinutes(14.5));
        await Slowly(() => said.Count == 3);
        Assert.Contains("/stop", said[2]);
        Assert.True(a.Stop("phone/team"));
        await Slowly(() => !a.Working);
        Assert.Equal(0, a.Queued);
        a.Ask(From("phone/team", "4", "hello"));
        await Slowly(() => said.Count == 4);
        Assert.Equal("4 answer to hello", said[3]);
    }

    [Fact]
    public async Task An_answer_in_time_needs_no_notice_and_one_that_did_not_go_out_is_dropped()
    {
        var (said, off) = (new List<string>(), true);
        var gate = new TaskCompletionSource<string>();
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper" }))
        {
            Reply = (_, text, _) => { if (off) throw new InvalidOperationException("off"); lock (said) said.Add(text); return Task.FromResult(true); },
            RetryAfter = TimeSpan.FromMilliseconds(20), ReceivedAfter = () => TimeSpan.FromMilliseconds(50), Pretend = _ => gate.Task,
        };
        a.Ask(new() { Id = "1", Text = "x", From = "phone/team", Reply = true, At = DateTimeOffset.Now });
        await Task.Delay(200, TestContext.Current.CancellationToken);
        a.Overdue(DateTimeOffset.Now);
        gate.SetResult("late");
        await Until(() => a.Queued == 0);
        off = false;
        await Until(() => said.Count == 1);
        a.ReceivedAfter = () => TimeSpan.FromSeconds(30);
        a.Ask(new() { Id = "2", Text = "y", From = "phone/team", Reply = true, At = DateTimeOffset.Now });
        await Until(() => said.Count == 2);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(["late", "late"], said);
    }

    [Fact]
    public void The_log_keeps_every_line_when_many_write_at_once()
    {
        Parallel.For(0, 200, new() { MaxDegreeOfParallelism = 8 }, i => _store.Log($"line {i}."));
        var log = File.ReadAllText(_store.PathOf("agent-tray.log"));
        Assert.All(Enumerable.Range(0, 200), i => Assert.Contains($"line {i}.", log));
    }

    [Fact]
    public async Task After_a_restart_what_was_cut_goes_on_before_its_task_is_followed()
    {
        var (took, live, typed, told) = ((bool?)false, (LiveSession?)Idle, new List<string>(), new List<Delivery>());
        Deliveries New(Func<LiveSession?> look) => new(_store)
        {
            Look = _ => look(), Open = _ => Task.CompletedTask, Type = (_, line) => typed.Add(line), Took = (_, _) => took, Said = (_, _, _) => "halfway", Tell = told.Add,
            Send = (_, _, _) => Task.FromResult(true), Step = TimeSpan.FromMilliseconds(10), Silence = TimeSpan.FromMilliseconds(80),
        };
        var before = (LiveSession?)Idle;
        New(() => before).Give("a1b2c3", "build it", "terminal:ffffff", "Boss", null);
        await Until(() => typed.Count == 1);
        before = live = null; // the computer stops here
        await Task.Delay(100, TestContext.Current.CancellationToken);
        typed.Clear();
        told.Clear();

        var d = New(() => live);
        d.Resume(["a1b2c3"]);
        await Task.Delay(60, TestContext.Current.CancellationToken);
        Assert.Empty(typed); // it did not open yet
        live = Idle;
        await Until(() => typed.Count == 2); // the first time it was not taken
        Assert.All(typed, t => Assert.Contains("[Agent Tray]", t));
        Assert.Empty(told); // what was halfway is not the answer
        took = true;
        await Until(() => told.Count == 1);
        Assert.Equal(2, typed.Count);

        // One that is at work when it comes back hears it when it is free: what ran in the background is still off.
        (live, took) = (Busy, false);
        d.Resume(["a1b2c3"]);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(2, typed.Count);
        Assert.Equal(["a1b2c3"], d.StillCut(["a1b2c3", "ffffff"]));
        live = Idle;
        await Until(() => typed.Count == 3);
        took = true;
        await Until(() => d.StillCut(["a1b2c3"]).Count == 0);
        // The third restart in an hour.
        live = Idle;
        d.Resume(["a1b2c3"]);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(3, typed.Count);
        Assert.Contains("restarted 3 times", File.ReadAllText(_store.PathOf("agent-tray.log")));
    }

    [Theory]
    [InlineData("claude", "working", false, false, null, true)]
    [InlineData("claude", "waiting", false, false, null, true)]
    [InlineData("claude", "idle", false, false, null, false)]
    [InlineData("claude", "idle", true, false, null, true)] // a command or a monitor in the background
    [InlineData("claude", "idle", false, false, "a schedule", true)]
    [InlineData("codex", "idle", false, true, null, true)] // seen on its screen
    [InlineData("codex", "idle", false, false, null, false)]
    public void Only_who_had_work_going_on_goes_on(string cli, string status, bool background, bool seen, string? pledge, bool expected)
        => Assert.Equal(expected, Hub.InWork(new() { Cli = cli, Folder = "/", Args = [], Status = status, SessionId = "x", Background = background }, seen, pledge));

    [Fact]
    public void Each_cli_says_its_models()
    {
        Assert.Equal(["gpt-a"], Cli.CodexModels("""{"models":[{"slug":"gpt-a","visibility":"list"},{"slug":"gpt-b","visibility":"hide"}]}"""));
        Assert.Equal(["grok-4", "composer"], Cli.GrokModels("You are logged in.\n\nAvailable models:\n  - grok-4\n  * composer (default)\n"));
        Assert.Equal(["gemini-high"], Cli.AntigravityModels("Fetching available models...\ngemini-high\tGemini (High)\n"));
        Assert.Equal(["qwen-max", "kimi"], Cli.QwenModels("""{"modelProviders":{"openai":[{"id":"qwen-max"},{"id":"kimi"},{"id":"kimi"}]}}"""));
        Assert.Empty(Cli.QwenModels("{}"));
    }

    [Fact]
    public void The_default_model_is_for_who_does_not_choose()
    {
        if (Programs.Find("claude") is null) return;
        var a = Make("Helper");
        a.DefaultModel = cli => cli == "claude" ? "haiku" : null;
        var args = a.Command("x", null, null).Args;
        Assert.Equal("haiku", args[args.IndexOf("--model") + 1]);
        a.Config.Model = "opus";
        args = a.Command("x", null, null).Args;
        Assert.Equal("opus", args[args.IndexOf("--model") + 1]);
    }

    [Fact]
    public void The_personal_instructions_of_a_cli_are_not_shown_to_others()
    {
        if (Programs.Find("codex") is null) return;
        var before = Environment.GetEnvironmentVariable("CODEX_HOME");
        Environment.SetEnvironmentVariable("CODEX_HOME", _dir);
        try
        {
            var a = Make("Front", new() { Enabled = true }, cli: "codex");
            Assert.Contains("read-only", a.Command("x", null, null).Args);
            File.WriteAllText(Path.Combine(_dir, "AGENTS.md"), "My address is private.");
            Assert.Contains("AGENTS.md", Assert.Throws<InvalidOperationException>(() => a.Command("x", null, null)).Message);
        }
        finally { Environment.SetEnvironmentVariable("CODEX_HOME", before); }
    }
}
