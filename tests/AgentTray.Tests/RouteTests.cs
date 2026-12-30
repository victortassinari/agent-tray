using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class RouteTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public RouteTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose() => Directory.Delete(_dir, true);

    private static string Line(string conversation, string? authority, string id = "1", string text = "hi", bool forAnother = false) =>
        $$"""{"id":"{{id}}","authority":{{(authority is null ? "null" : $"\"{authority}\"")}},"conversation":"{{conversation}}","text":"{{text}}","for":{{(forAnother ? """{"agent":"Codex","project":"shop"}""" : "null")}}}""";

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
        a.Reply = (_, text, _) => { said.Add(text); return Task.CompletedTask; };
        for (var i = 0; i < 6; i++)
        {
            var m = Incoming.Read(Line("guest-1", "guest", $"m{i}"))!.Value;
            m.Message.From = "phone/guest-1";
            await Listener.Give(a, m);
        }
        Assert.Equal(2, a.Queued);
        Assert.Single(said);
        Assert.True(a.WithinLimit("phone/guest-2", out _)); // the others are not punished
    }

    [Fact]
    public void An_agent_for_other_people_has_nothing_in_its_hands()
    {
        Assert.Contains("cannot serve", Assert.Throws<InvalidOperationException>(() => Make("Grok", new() { Enabled = true }, cli: "grok").Command("x", null, null)).Message);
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
        var r = Courier.Parse("""[{"id":"phone","channel":"whatsapp","label":"Phone","state":"connected"},{"id":"bot","channel":"telegram","label":"Bot","state":"off"}]""",
            """[{"alias":"work","label":"Work","kind":"group","account":"phone","projects":["*"],"people":[]}]""");
        Assert.Equal(["phone:work:group", "phone::others", "bot::others"], r.Select(c => $"{c.Account}:{c.Alias}:{c.Kind}"));
    }
}
