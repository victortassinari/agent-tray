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
        Assert.Equal("permission (auto), inbox (home, project home), browser (port 9341)", a.Wants!.Split("granted: ")[1].Split(". The agent")[0]);
    }

    public static TheoryData<string, string> Doors() => new()
    {
        { """{"extraArgs":["--dangerously-skip-permissions"]}""", "extraArgs" }, { """{"extraArgs":["--add-dir","/"]}""", "extraArgs" }, { """{"extraArgs":[]}""", "extraArgs" },
        { """{"cli":"codex"}""", "cli (codex)" }, { """{"mcpConfig":"other.json"}""", "mcpConfig (other.json)" }, { """{"mcpConfig":null}""", "mcpConfig (none)" },
        { """{"account":"work"}""", "account (work)" }, { """{"enabled":true}""", "enabled" }, { """{"inbox":{"conversation":"team","project":"x"}}""", "inbox (team, project x)" }, { """{"name":"Boss"}""", "name (Boss)" },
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
        Rewrite(a.Folder, c => (c.Description, c.Group, c.Model, c.Effort, c.TimeoutMinutes, c.Browser!.StartPage) = ("x", "Shop", "opus", "high", 5, "https://example.com"));
        a.Reload();
        Assert.Equal((null, "x", "Shop", "opus", 5, "https://example.com"), (a.Wants, a.Config.Description, a.Config.Group, a.Config.Model, a.Config.TimeoutMinutes, a.Config.Browser!.StartPage));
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
        // Everything else is as agent.json says, and the owner hears which.
        Assert.Contains("taken from agent.json as it is: name (Helper), mcpConfig (mcp.json), inbox (home, project home), browser (port 9341).", a.Warning);
        Assert.Single(a.Activity, e => e.Text.Contains("could not be read"));
        a.Reload();
        Assert.Contains("could not be read", a.Warning);
        a.Give(Usual());
        Assert.Null(a.Warning);
    }

    [Fact]
    public void A_grant_that_cannot_be_written_is_said_until_it_is()
    {
        var folder = Agent.Create(Agents, Usual());
        Directory.CreateDirectory(GrantFile()); // something in its place
        var a = new Agent(_store, folder);
        Assert.Contains("could not be written down", a.Warning);
        Assert.Equal(Permissions.Auto, a.Config.Permission);
        Directory.Delete(GrantFile());
        a.Reload();
        Assert.Null(a.Warning);
        Assert.Equal(Permissions.Auto, Granted().Permission);
    }

    [Fact]
    public void All_that_is_asked_for_is_shown_and_told_apart()
    {
        var a = new Agent(_store, Agent.Create(Agents, Usual()));
        var many = Enumerable.Range(0, 60).Select(i => $"--add-dir=/code/number-{i}").ToList();
        Rewrite(a.Folder, c => c.ExtraArgs = [.. many, "a\u200Bb", "two words", "--yolo"]);
        a.Reload();
        Assert.DoesNotContain("--yolo", a.Wants); // a line of the window is short
        Assert.Contains("--add-dir=/code/number-59 a<U+200B>b \"two words\" --yolo)", a.AllWanted);
        Assert.Contains("These options give it the permission full", a.AllWanted);
        Assert.EndsWith("--grant " + a.Seal, a.AllWanted);
        // The same beginning, and another end.
        var (seal, told) = (a.Seal, Told(a));
        Rewrite(a.Folder, c => c.ExtraArgs = [.. many, "ab", "two words", "--yolo"]);
        a.Reload();
        Assert.NotEqual(seal, a.Seal);
        Assert.Equal(told + 1, Told(a));
        Rewrite(a.Folder, c => c.ExtraArgs = ["-c", "sandbox_mode=x"]);
        a.Reload();
        Assert.Contains("looks like one that changes what it may do without asking: sandbox_mode=x", a.AllWanted);
        Rewrite(a.Folder, c => c.ExtraArgs = ["--add-dir", "/other"]);
        a.Reload();
        Assert.Contains("None of these options is one that Agent Tray knows", a.AllWanted);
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
        Assert.Contains("- permission (full)\n- extraArgs (--add-dir /)\n", now.Text);
        Assert.Contains("more than you granted", (await hub.Handle(new() { Command = "state" })).State!.Items.Single(i => i.Id == "helper").Detail);
        Assert.StartsWith("Granted:\n- permission (full)\n- extraArgs (--add-dir /)", (await hub.Handle(new() { Command = "save-agent", Id = "helper", Agent = now.Agent })).Text);
        Assert.Equal((Permissions.Full, "/"), (Granted().Permission, Granted().ExtraArgs[1]));
        Assert.Null((await hub.Handle(new() { Command = "agent", Id = "helper" })).Text);
    }

    [Fact]
    public async Task A_code_grants_what_was_shown_with_it_and_nothing_else()
    {
        var (hub, folder) = await MakeHub();
        using var _ = hub;
        Rewrite(folder, c => c.McpConfig = "other.json");
        await Look(hub);
        var shown = await hub.Handle(new() { Command = "agent", Id = "helper" });
        var code = shown.Text!.Split(' ')[^1];
        Rewrite(folder, c => c.Permission = Permissions.Full); // and nobody looked at the file since
        var late = await hub.Handle(new() { Command = "save-agent", Id = "helper", Agent = shown.Agent, Grant = code });
        Assert.Contains("nothing was granted", late.Error);
        Assert.Equal((Permissions.Auto, "mcp.json"), (Granted().Permission, Granted().McpConfig));
        shown = await hub.Handle(new() { Command = "agent", Id = "helper" });
        Assert.True((await hub.Handle(new() { Command = "save-agent", Id = "helper", Agent = shown.Agent, Grant = shown.Text!.Split(' ')[^1] })).Ok);
        Assert.Equal((Permissions.Full, "other.json"), (Granted().Permission, Granted().McpConfig));
    }

    [Theory, InlineData("Agent Tray"), InlineData("agent-tray"), InlineData("BOSS"), InlineData("L\u00E9ad"), InlineData("le\u200Bad")]
    public async Task A_name_is_of_nobody_else(string name)
    {
        var (hub, folder) = await MakeHub();
        using var _ = hub;
        Assert.Contains("reads the same as", (await hub.Handle(new() { Command = "create-agent", Agent = new() { Name = name, Enabled = false } })).Error);
        var c = Usual();
        c.Name = name;
        Assert.Contains("reads the same as", (await hub.Handle(new() { Command = "save-agent", Id = "helper", Agent = c })).Error);
        Rewrite(folder, x => x.Name = name); // nor by the file
        await Look(hub);
        Assert.Equal("Helper", (await hub.Handle(new() { Command = "state" })).State!.Items.Single(i => i.Id == "helper").Name);
        Assert.Equal("Helper", Granted().Name);
    }

    [Fact]
    public async Task Two_that_already_have_the_same_name_go_on_and_are_told()
    {
        var twin = Agent.Create(Agents, new() { Name = "Twin", Enabled = false });
        Rewrite(twin, c => c.Name = "Helper"); // before Agent Tray sees it
        var (hub, _) = await MakeHub();
        using var end = hub;
        var items = (await hub.Handle(new() { Command = "state" })).State!.Items;
        Assert.Equal("helper twin", string.Join(' ', items.Where(i => i.Name == "Helper" && i.Status == "off" && i.Detail.Contains("reads the same as")).Select(i => i.Id).Order()));
        var c = (await hub.Handle(new() { Command = "agent", Id = "twin" })).Agent!;
        c.Description = "Still here";
        Assert.True((await hub.Handle(new() { Command = "save-agent", Id = "twin", Agent = c })).Ok); // what it already had does not hold the rest
        c.Name = "Other";
        Assert.True((await hub.Handle(new() { Command = "save-agent", Id = "twin", Agent = c })).Ok);
        Assert.DoesNotContain((await hub.Handle(new() { Command = "state" })).State!.Items, i => i.Detail.Contains("reads the same as"));
    }

    [Fact]
    public async Task An_agent_whose_folder_is_away_keeps_what_it_had()
    {
        var (hub, folder) = await MakeHub();
        using var _ = hub;
        var before = File.ReadAllText(GrantFile());
        Directory.Move(folder, Path.Combine(_dir, "away"));
        await Look(hub);
        Assert.Equal("error", (await hub.Handle(new() { Command = "state" })).State!.Items.Single(i => i.Id == "helper").Status);
        Assert.Contains("is not here now", (await hub.Handle(new() { Command = "save-agent", Id = "helper", Agent = new() { Name = "Helper" } })).Error);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(before, File.ReadAllText(GrantFile()));
        Directory.Move(Path.Combine(_dir, "away"), folder);
        await Look(hub);
        Assert.Equal(before, File.ReadAllText(GrantFile()));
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

    [Fact]
    public async Task An_agent_without_full_permission_gives_a_new_one_no_options_nor_what_an_old_one_did_not_have()
    {
        Store.Write(GrantFile("new"), new() { Config = new() { Name = "New", Permission = Permissions.Safe, Enabled = false } }, FileJson.Default.Grant);
        var (hub, _) = await MakeHub();
        using var end = hub;
        Task<Response> Create(string by, string name, Action<AgentConfig> change)
        {
            var c = new AgentConfig { Name = name, Permission = Permissions.Auto, Enabled = false };
            change(c);
            return hub.Handle(new() { Command = "create-agent", Agent = c, FromAgent = by });
        }
        Assert.Contains("gives extraArgs to an agent", (await Create("lead", "One", c => c.ExtraArgs = ["--add-dir", "/"])).Error);
        Assert.True((await Create("boss", "Two", c => c.ExtraArgs = ["--add-dir", "/"])).Ok);
        var again = await Create("lead", "New", c => c.McpConfig = "other.json");
        Assert.True(again.Ok);
        Assert.Contains("- mcpConfig (other.json)", again.Text); // it waits for the owner
        Assert.Equal((Permissions.Safe, null), (Granted("new").Permission, Granted("new").McpConfig));
    }
}
