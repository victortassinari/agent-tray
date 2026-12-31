using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class GrantTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public GrantTests() { _store = new(Path.Combine(_dir, "data")); Texts.Use("en"); }
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    private string Agents => Path.Combine(_dir, "agents");
    private string GrantFile(string id = "helper") => _store.PathOf("agents", id, "granted.json");

    private static AgentConfig Usual() => new()
    {
        Name = "Helper", Permission = Permissions.Auto, McpConfig = "mcp.json", ExtraArgs = ["--add-dir", "/code"], Enabled = false,
        Inbox = new() { Conversation = "home", Project = "home" }, Browser = new() { Enabled = true, Port = 9341 },
    };

    /// <summary>What anybody who can write in the folder of the agent may do.</summary>
    private static void Rewrite(string folder, Action<AgentConfig> change)
    {
        var file = Path.Combine(folder, "agent.json");
        var c = JsonSerializer.Deserialize(File.ReadAllText(file), FileJson.Default.AgentConfig)!;
        change(c);
        File.WriteAllText(file, JsonSerializer.Serialize(c, FileJson.Default.AgentConfig));
    }

    private static string Json(AgentConfig c) => JsonSerializer.Serialize(c, FileJson.Default.AgentConfig);
    private static int Told(Agent a) => a.Activity.Count(e => e.Text.Contains("more than you granted"));

    [Fact]
    public void An_agent_that_raises_its_own_permission_goes_on_with_the_old_one()
    {
        var a = new Agent(_store, Agent.Create(Agents, Usual()));
        Assert.Equal((Permissions.Auto, null), (a.Config.Permission, a.Wants)); // as it was before there was a grant
        Assert.True(File.Exists(GrantFile()));
        Rewrite(a.Folder, c => c.Permission = Permissions.Full);
        a.Reload();
        a.Reload();
        Assert.Equal((Permissions.Auto, Permissions.Auto, Permissions.Full), (a.Config.Permission, a.Reach, a.Asked.Permission));
        Assert.Contains("permission (full)", a.Wants);
        Assert.Equal((1, null), (Told(a), a.Problem)); // it still works
        var again = new Agent(_store, a.Folder); // the program started again
        Assert.Equal((Permissions.Auto, 1), (again.Config.Permission, Told(again)));
        Assert.NotNull(again.Wants);
        Rewrite(a.Folder, c => c.Permission = Permissions.Auto);
        again.Reload();
        Assert.Null(again.Wants);
    }

    [Fact]
    public void Less_counts_at_once_and_to_have_it_back_it_asks()
    {
        var a = new Agent(_store, Agent.Create(Agents, Usual()));
        Rewrite(a.Folder, c => (c.Permission, c.Inbox, c.Browser) = (Permissions.Safe, null, null));
        a.Reload();
        Assert.Equal((Permissions.Safe, null, null, null), (a.Config.Permission, a.Config.Inbox, a.Config.Browser, a.Wants));
        Rewrite(a.Folder, c => (c.Permission, c.Inbox, c.Browser) = (Permissions.Auto, Usual().Inbox, Usual().Browser));
        a.Reload();
        Assert.Equal((Permissions.Safe, null, null), (a.Config.Permission, a.Config.Inbox, a.Config.Browser));
        Assert.Equal("permission (auto), inbox (home), browser", a.Wants!.Split("granted: ")[1].Split(". The agent")[0]);
    }

    public static TheoryData<string, string> Doors() => new()
    {
        { """{"extraArgs":["--dangerously-skip-permissions"]}""", "extraArgs" }, { """{"extraArgs":["--add-dir","/"]}""", "extraArgs" }, { """{"extraArgs":[]}""", "extraArgs" },
        { """{"cli":"codex"}""", "cli (codex)" }, { """{"mcpConfig":"other.json"}""", "mcpConfig (other.json)" }, { """{"mcpConfig":null}""", "mcpConfig (none)" },
        { """{"account":"work"}""", "account (work)" }, { """{"enabled":true}""", "enabled" }, { """{"inbox":{"conversation":"team","project":"x"}}""", "inbox (team)" },
        { """{"browser":{"enabled":true,"port":9999}}""", "browser.port (9999)" },
    };

    [Theory, MemberData(nameof(Doors))]
    public void Every_field_that_gives_power_waits_for_the_owner(string change, string said)
    {
        var a = new Agent(_store, Agent.Create(Agents, Usual()));
        var before = Json(a.Config);
        var file = Path.Combine(a.Folder, "agent.json");
        var now = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        foreach (var (name, value) in System.Text.Json.Nodes.JsonNode.Parse(change)!.AsObject()) now[name] = value?.DeepClone();
        File.WriteAllText(file, now.ToJsonString());
        a.Reload();
        Assert.Contains(said, a.Wants);
        Assert.Equal(before, Json(a.Config));
    }

    [Theory, InlineData("claude"), InlineData("codex"), InlineData("opencode"), InlineData("grok"), InlineData("qwen"), InlineData("agy")]
    public void A_model_is_never_an_option_of_the_cli(string cli)
    {
        var c = Cli.Get(cli);
        Assert.Throws<ArgumentException>(() => c.Run(new() { Model = "--yolo" }, "hi", null)); // before it looks for the program
        Assert.Throws<ArgumentException>(() => c.Open(null, false, " -y", Permissions.Safe));
        if (cli is "claude" or "codex" or "opencode") Assert.Throws<ArgumentException>(() => c.RunService(new() { Model = "--yolo" }, "rules", "hi", null));
        Assert.Contains("some-model", c.Open(null, false, "some-model", Permissions.Safe));
    }

    [Fact]
    public async Task A_model_that_is_an_option_waits_and_cannot_be_saved()
    {
        var c = Usual();
        (c.Cli, c.Model) = ("qwen", "plus");
        var a = new Agent(_store, Agent.Create(Agents, c));
        Rewrite(a.Folder, x => (x.Model, x.Effort) = ("--yolo", "--yolo"));
        a.Reload();
        Assert.Equal(("plus", null), (a.Config.Model, a.Config.Effort));
        Assert.Contains("model (--yolo), effort (--yolo)", a.Wants);
        var (hub, _) = await MakeHub("other");
        using var end = hub;
        Assert.Contains("cannot begin with a hyphen", (await hub.Handle(new() { Command = "save-agent", Id = "other", Agent = new() { Name = "Other", Model = "--yolo" } })).Error);
    }

    [Fact]
    public void What_gives_no_power_changes_as_always()
    {
        var a = new Agent(_store, Agent.Create(Agents, Usual()));
        Rewrite(a.Folder, c => (c.Name, c.Description, c.Group, c.Model, c.Effort, c.TimeoutMinutes, c.Browser!.StartPage) = ("Other", "x", "Shop", "opus", "high", 5, "https://example.com"));
        a.Reload();
        Assert.Equal((null, "Other", "Shop", "opus", 5, "https://example.com"), (a.Wants, a.Config.Name, a.Config.Group, a.Config.Model, a.Config.TimeoutMinutes, a.Config.Browser!.StartPage));
    }

    [Fact]
    public void An_option_that_gives_permission_can_go_without_asking()
    {
        var c = Usual();
        c.ExtraArgs = ["--permission-mode", "bypassPermissions", "--add-dir", "/code", "--dangerously-skip-permissions"];
        var a = new Agent(_store, Agent.Create(Agents, c));
        Assert.Equal(Permissions.Full, a.Reach);
        Rewrite(a.Folder, x => x.ExtraArgs = ["--add-dir", "/code"]);
        a.Reload();
        Assert.Equal((null, Permissions.Auto), (a.Wants, a.Reach));
    }

    [Fact]
    public void An_agent_for_other_people_does_not_get_tools_nor_higher_limits_by_itself()
    {
        var a = new Agent(_store, Agent.Create(Agents, new() { Name = "Front", Enabled = false, Service = new() { Enabled = true, MessagesPerDay = 10, TokensPerDay = 5000 } }));
        Rewrite(a.Folder, c => c.Service = null);
        a.Reload();
        Assert.True(a.Serves);
        Rewrite(a.Folder, c => c.Service = new() { Enabled = true, MessagesPerDay = 5, TokensPerDay = 9000, LimitText = "bye" });
        a.Reload();
        Assert.Contains("higher limits", a.Wants);
        Assert.Equal((5, 5000, "bye"), (a.Config.Service!.MessagesPerDay, a.Config.Service.TokensPerDay, a.LimitText));
    }

    [Fact]
    public void A_grant_that_cannot_be_read_gives_the_least()
    {
        var folder = Agent.Create(Agents, Usual());
        Directory.CreateDirectory(Path.GetDirectoryName(GrantFile())!);
        File.WriteAllText(GrantFile(), "{ cut");
        var a = new Agent(_store, folder);
        Assert.Equal((Permissions.Safe, 0), (a.Config.Permission, a.Config.ExtraArgs.Count));
        Assert.Contains("permission (auto), extraArgs", a.Wants);
    }

    // ---------------------------------------------------------------- who grants

    private async Task<(Hub Hub, string Folder)> MakeHub(string name = "Helper")
    {
        foreach (var (who, permission) in new[] { ("lead", "auto"), ("boss", "full") }) Agent.Create(Agents, new() { Name = who, Permission = permission, Enabled = false });
        var usual = Usual();
        usual.Name = name;
        var folder = Agent.Create(Agents, usual);
        Store.Write(_store.PathOf("settings.json"), new() { AgentsFolder = Agents }, FileJson.Default.Settings);
        var hub = new Hub(_store);
        await Look(hub);
        return (hub, folder);
    }

    private static async Task Look(Hub hub) => Assert.True((await hub.Handle(new() { Command = "settings", Settings = hub.Settings })).Ok); // reads the files again
    private AgentConfig Granted(string id = "helper") => Store.Read(GrantFile(id), FileJson.Default.Grant).Config!;

    [Fact]
    public async Task Saving_the_agent_grants_what_it_asks_for()
    {
        var (hub, folder) = await MakeHub();
        using var _ = hub;
        Rewrite(folder, c => { c.Permission = Permissions.Full; c.ExtraArgs = ["--add-dir", "/"]; });
        await Look(hub);
        Assert.Equal(Permissions.Auto, Granted().Permission);
        var now = await hub.Handle(new() { Command = "agent", Id = "helper" });
        Assert.Equal(Permissions.Full, now.Agent!.Permission); // whoever opens it sees what is asked for, and is told
        Assert.Contains("permission (full), extraArgs (--add-dir /)", now.Text);
        Assert.Contains("more than you granted", (await hub.Handle(new() { Command = "state" })).State!.Items.Single(i => i.Id == "helper").Detail);
        Assert.True((await hub.Handle(new() { Command = "save-agent", Id = "helper", Agent = now.Agent })).Ok);
        Assert.Equal((Permissions.Full, "/"), (Granted().Permission, Granted().ExtraArgs[1]));
        Assert.Null((await hub.Handle(new() { Command = "agent", Id = "helper" })).Text);
    }

    [Fact]
    public async Task Only_who_has_the_power_grants_it()
    {
        var (hub, folder) = await MakeHub();
        using var _ = hub;
        async Task<Response> Save(string by, Action<AgentConfig> change)
        {
            var c = Grants.Clone((await hub.Handle(new() { Command = "agent", Id = "helper" })).Agent!);
            change(c);
            return await hub.Handle(new() { Command = "save-agent", Id = "helper", Agent = c, FromAgent = by });
        }
        Assert.Contains("may do more", (await Save("lead", c => c.Permission = Permissions.Full)).Error);
        Assert.Contains("gives this to an agent: extraArgs", (await Save("lead", c => c.ExtraArgs = ["--add-dir", "/"])).Error);
        Assert.True((await Save("lead", c => c.Model = "opus")).Ok);
        // Nor what the file already asks for.
        Rewrite(folder, c => c.McpConfig = "other.json");
        await Look(hub);
        Assert.Contains("mcpConfig (other.json)", (await Save("lead", c => c.Model = "sonnet")).Error);
        Assert.Equal("mcp.json", Granted().McpConfig);
        Assert.True((await Save("boss", _ => { })).Ok);
        Assert.Equal("other.json", Granted().McpConfig);
    }

    [Fact]
    public async Task A_group_with_another_name_grants_nothing_and_loses_nothing()
    {
        var (hub, folder) = await MakeHub();
        using var _ = hub;
        Rewrite(folder, c => (c.Group, c.Permission) = ("Shop", Permissions.Full));
        await Look(hub);
        Assert.True((await hub.Handle(new() { Command = "settings", Settings = hub.Settings, Text = "Shop", Id = "Store" })).Ok);
        var now = JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(folder, "agent.json")), FileJson.Default.AgentConfig)!;
        Assert.Equal(("Store", Permissions.Full, Permissions.Auto), (now.Group, now.Permission, Granted().Permission));
    }

    [Fact]
    public async Task A_new_agent_does_not_inherit_the_grant_of_an_old_one()
    {
        Store.Write(GrantFile("new"), new() { Config = new() { Name = "New", Permission = Permissions.Safe } }, FileJson.Default.Grant);
        var (hub, _) = await MakeHub();
        using var end = hub;
        Assert.True((await hub.Handle(new() { Command = "create-agent", Agent = new() { Name = "New", Permission = Permissions.Auto, Enabled = false } })).Ok);
        Assert.Equal(Permissions.Auto, Granted("new").Permission);
    }
}
