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
    [InlineData("work", null, false, null)] // forwarded, or nobody knows who
    [InlineData("work-bot", "owner", false, null)] // another account
    [InlineData("guest-1", "guest", false, "front")]
    [InlineData("work", "guest", false, "front")] // a stranger never enters by the door of someone else
    [InlineData("joao", "read", false, "front")]
    [InlineData("work", "owner", true, null)] // an answer to what another program asked
    [InlineData("joao", "read", true, null)] // another program answers this one
    [InlineData("home", "owner", false, null)] // the owner is not a customer
    public void Each_message_goes_to_the_agent_of_its_route(string conversation, string? authority, bool forAnother, string? agent) =>
        Assert.Equal(agent, Router.Choose("phone", Routes, Incoming.Read(Line(conversation, authority, forAnother: forAnother))!.Value, id => id)?.Agent);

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
        await Until(() => opened == 1);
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
    public void Who_quotes_what_the_session_of_a_terminal_wrote_is_talking_to_that_terminal()
    {
        List<RouteConfig> routes = [new() { Account = "phone", Conversation = "team", Agent = "terminal:a1b2c3" }];
        Incoming Quoting(string agent, string project) => Incoming.Read(JsonSerializer.Serialize(new Dictionary<string, object> { ["id"] = "1", ["account"] = "phone", ["conversation"] = "team", ["authority"] = "owner", ["text"] = "x", ["for"] = new Dictionary<string, string> { ["agent"] = agent, ["project"] = project } }))!.Value;
        RouteConfig? To(Incoming m) => Router.Choose("phone", routes, m, _ => "My shop", _ => "shop");
        Assert.NotNull(To(Quoting("Claude Code", "shop")));
        Assert.NotNull(To(Quoting("My shop", "terminal")));
        Assert.Null(To(Quoting("Claude Code", "other"))); // another program, which has its own way to hear it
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
        // Free for a while without an answer: that wait is over, and the next message starts another one.
        live = Now("idle");
        await Task.Delay(200, TestContext.Current.CancellationToken);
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
        foreach (var c in "abc") d.Add("a1b2c3", new() { Id = $"{c}", Text = new string(c, 2900), From = "phone/team", At = DateTimeOffset.Now });
        live = Now("idle");
        await Until(() => typed.Count == 1);
        live = Now("idle");
        await Until(() => typed.Count == 2);
        Assert.Contains("bbb", typed[0]);
        Assert.DoesNotContain("ccc", typed[0]);
        Assert.Contains("ccc", typed[1]);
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
        await Until(() => said.Count == 1);
        Assert.Equal(Received.Slow, said[0]);
        a.Ask(new() { Id = "2", Text = "y", From = "phone/team", Reply = true, At = DateTimeOffset.Now }); // the same wait
        a.Ask(new() { Id = "3", Text = "z", From = "phone/ana", Reply = true, At = DateTimeOffset.Now });
        a.Ask(new() { Id = "4", Text = "news of a task", From = "phone/bia", Reply = true, Answers = "0", At = DateTimeOffset.Now });
        a.Ask(new() { Id = "5", Text = "asked at the computer", At = DateTimeOffset.Now });
        await Until(() => said.Count == 2);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal([Received.Slow, Received.Busy], said);
        gate.SetResult("the answer");
        await Until(() => a.Queued == 0 && said.Count == 6);
        Assert.Equal(4, said.Count(x => x == "the answer")); // one for each time it worked, and nobody hears again that it arrived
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
