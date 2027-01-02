using System.Text.Json;
using AgentTray.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AgentTray.Tests;

/// <summary>Groups that the owner set apart: what an agent of one may do with the other.</summary>
public sealed class WallTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    private string Agents => Path.Combine(_dir, "agents");
    public WallTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); }
    }

    private static Wall Of(string of, string from, params string[] allow) => new() { Of = of, From = from, Allow = [.. allow] };
    private static readonly Wall[] Apart = [Of("group:Bank", "others")];

    /// <summary>Shop and Bank are two companies. Everybody has full permission, so only the walls refuse.</summary>
    private async Task<Hub> MakeHub(params Wall[] walls)
    {
        foreach (var (name, group) in new[] { ("seller", "Shop"), ("packer", "Shop"), ("teller", "Bank"), ("lead", "") }) Agent.Create(Agents, new() { Name = name, Group = group, Permission = "full", Enabled = false });
        SavedSession Closed(string id, string group, string? by = null, string folder = "") => new() { Id = id, Name = "name " + id, Cli = "claude", Folder = Path.Combine(_dir, folder), Permission = "full", Group = group, OpenedBy = by, SessionId = "s-" + id };
        Store.Write(_store.PathOf("sessions.json"), [Closed("aaaaa1", "Shop"), Closed("bbbbb1", "Bank"), Closed("bbbbb2", "", null, "bank"), Closed("ccccc1", "", "agent:lead", "bank")], FileJson.Default.ListSavedSession);
        Delivery Task(string id, string to, string by) => new() { Id = id, Terminal = to, By = by, Typed = true, Over = "done", Answer = "the balance", Message = new() { Id = id, Text = "count" } };
        var message = new Delivery { Id = "d1d1d1", Terminal = "bbbbb1", Typed = true, Over = "done", Message = new() { Id = "m1", From = "phone/bank", Text = JsonSerializer.Serialize(new { id = "m1", authority = "owner", text = "the secret" }) } };
        Store.Write(_store.PathOf("deliveries.json"), new DeliveryState { Items = [Task("e1e1e1", "bbbbb1", "agent:teller"), Task("e2e2e2", "bbbbb2", "agent:seller"), message] }, FileJson.Default.DeliveryState);
        Store.Write(_store.PathOf("settings.json"), new()
        {
            AgentsFolder = Agents, Groups = [new() { Name = "Shop" }, new() { Name = "Bank", Folders = [Path.Combine(_dir, "bank")] }],
            Routes = [new() { Account = "phone", Conversation = "bank", Agent = "teller" }, new() { Account = "phone", Conversation = "shop", Agent = "seller" }],
        }, FileJson.Default.Settings);
        var hub = new Hub(_store);
        var s = Copy(hub);
        if (walls.Length > 0) s.Walls = [.. walls];
        Assert.Null((await hub.Handle(new() { Command = "settings", Settings = s })).Error); // loads the agents too
        return hub;
    }

    private static Settings Copy(Hub hub) => JsonSerializer.Deserialize(JsonSerializer.Serialize(hub.Settings, FileJson.Default.Settings), FileJson.Default.Settings)!;
    private static string Text(Response r) => JsonSerializer.Serialize(r, WireJson.Default.Response);

    [Theory]
    [InlineData("agent:x", "Shop", "agent:y", "Bank", "See")] // the others
    [InlineData("agent:x", "Bank", "agent:y", "Bank", "All")] // nothing was said of the group itself
    [InlineData("agent:x", "Shop", "agent:y", "Shop", "None")] // with itself
    [InlineData("agent:x", "Shop", "agent:y", "Other", "All")]
    [InlineData("agent:lead", "", "agent:y", "Bank", "All")] // who asks is an exception
    [InlineData("agent:lead", "", "agent:z", "Bank", "See, Talk")] // who is asked is another, and counts first
    [InlineData("agent:x", "Shop", "agent:z", "Bank", "See, Talk")]
    [InlineData("agent:x", "Friend", "agent:y", "Bank", "See, Watch")] // that group before the others
    [InlineData("agent:x", "", "agent:y", "", "All")]
    public void The_closest_rule_counts(string who, string group, string target, string its, string expected)
    {
        Wall[] walls = [Of("group:Bank", "others", "see"), Of("group:Shop", "group:Shop"), Of("group:Bank", "agent:lead", "see", "talk", "watch", "meddle"), Of("agent:z", "others", "see", "talk"), Of("group:Bank", "group:Friend", "see", "watch")];
        Assert.Equal(expected, Walls.Between(walls, who, group, target, its).ToString());
    }

    [Fact]
    public void A_rule_is_read_as_it_was_meant()
    {
        Assert.Equal(Access.See | Access.Watch, Walls.Read(["Watch "])); // who sees what it does knows that it is there
        Assert.Equal(Access.None, Walls.Read([]));
        Assert.Throws<ArgumentException>(() => Walls.Read(["peek"]));
        Assert.Throws<ArgumentException>(() => Walls.Clean([Of("Bank", "others")], ["Bank"]));
        var clean = Walls.Clean([Of("group:bank", "others", "see"), Of("group:Bank", "others"), Of("group:gone", "others"), Of("agent:Lead", "group:", "talk"), Of("agent:a", "agent:a")], ["Bank"]);
        Assert.Equal([("group:Bank", "others", ""), ("agent:lead", "group:", "see,talk")], clean.Select(w => (w.Of, w.From, string.Join(",", w.Allow))));
    }

    [Fact]
    public async Task Without_rules_everything_is_as_it_was()
    {
        using var hub = await MakeHub();
        Assert.Null(hub.Settings.Walls);
        foreach (var c in new[] { "state", "conversations", "messages", "scheduled" }) Assert.Equal(Text(await hub.Handle(new() { Command = c })), Text(await hub.Handle(new() { Command = c, FromAgent = "seller" })));
        Assert.Null((await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromAgent = "seller" })).Error);
        Assert.Equal("the balance", (await hub.Handle(new() { Command = "task", Id = "e1e1e1", FromAgent = "seller" })).Task!.Answer);
        // The group in agent.json is not something that is granted.
        Assert.Empty(Grants.Weigh(new() { Name = "a", Group = "Bank" }, new() { Name = "a", Group = "Shop" }).Wider);
    }

    /// <summary>Each command that reaches one agent or terminal, and what it takes.</summary>
    private static IEnumerable<(Request Ask, Access Takes)> Commands(string agent, string terminal, string task)
    {
        foreach (var c in new[] { "show", "hide", "close", "forget", "stop", "view" }) yield return (new() { Command = c, Id = terminal }, c == "view" ? Access.Watch | Access.Meddle : Access.Meddle);
        foreach (var c in new[] { "show", "hide", "stop", "new-conversation", "browser", "close-browser" }) yield return (new() { Command = c, Id = agent }, Access.Meddle);
        yield return (new() { Command = "send", Id = terminal, Text = "x" }, Access.Talk);
        yield return (new() { Command = "ask", Id = agent, Text = "x" }, Access.Talk);
        yield return (new() { Command = "peek", Id = terminal }, Access.Watch);
        yield return (new() { Command = "task", Id = terminal }, Access.Watch);
        yield return (new() { Command = "task", Id = task }, Access.Watch);
        yield return (new() { Command = "agent", Id = agent }, Access.Watch);
        yield return (new() { Command = "save", Id = terminal, Session = new() { Name = "n", Group = "Bank" } }, Access.Meddle);
        yield return (new() { Command = "save-agent", Id = agent, Agent = new() { Name = agent, Group = "Bank" } }, Access.Meddle);
        yield return (new() { Command = "schedule", Text = "daily", Schedule = new() { Agent = agent, At = "08:00", Text = "x" } }, Access.Meddle);
        yield return (new() { Command = "schedule", Text = "daily", Schedule = new() { Agent = "terminal:" + terminal, At = "08:00", Text = "x" } }, Access.Meddle);
        yield return (new() { Command = "route", Route = new() { Account = "phone", Conversation = "new", Agent = agent } }, Access.Meddle);
    }

    [Theory, InlineData(""), InlineData("see"), InlineData("talk"), InlineData("watch"), InlineData("meddle"), InlineData("talk,watch")]
    public async Task Each_command_takes_what_it_does(string allow)
    {
        using var hub = await MakeHub(Of("group:Bank", "others", allow.Split(',', StringSplitOptions.RemoveEmptyEntries)));
        var may = Walls.Read(allow.Split(','));
        foreach (var (ask, takes) in Commands("teller", "bbbbb1", "e1e1e1"))
        {
            if ((may & takes) == takes) continue; // the ones that are let through are in the tests of what they do
            ask.FromAgent = "seller";
            var r = await hub.Handle(ask);
            var what = $"{ask.Command} with {allow}: {r.Error}";
            Assert.False(r.Ok, what);
            Assert.True(may == Access.None ? r.Error!.StartsWith("There is no ") : r.Error!.StartsWith("The owner does not let you"), what);
        }
        Assert.Equal(may.HasFlag(Access.Talk), (await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromAgent = "seller" })).Ok);
        Assert.Equal(may.HasFlag(Access.Watch), (await hub.Handle(new() { Command = "agent", Id = "teller", FromAgent = "seller" })).Ok);
        Assert.Equal(may.HasFlag(Access.Watch), (await hub.Handle(new() { Command = "message", Id = "d1d1d1", FromAgent = "seller" })).Ok);
        // The owner, and whoever is inside, go on as before.
        foreach (var who in new[] { null, "teller" }) Assert.True((await hub.Handle(new() { Command = "task", Id = "bbbbb1", FromAgent = who })).Ok);
    }

    [Fact]
    public async Task What_may_not_be_seen_is_refused_as_what_does_not_exist()
    {
        using var hub = await MakeHub(Apart);
        foreach (var ((there, _), (not, _)) in Commands("teller", "bbbbb1", "e1e1e1").Zip(Commands("nobody", "zzzzz1", "zzzzz2")))
        {
            (there.FromAgent, not.FromAgent) = ("seller", "seller");
            string Same(string? e) => (e ?? "done").Replace("teller", "X").Replace("nobody", "X").Replace("bbbbb1", "Y").Replace("zzzzz1", "Y").Replace("e1e1e1", "Z").Replace("zzzzz2", "Z");
            Assert.Equal(Same((await hub.Handle(not)).Error), Same((await hub.Handle(there)).Error));
        }
    }

    [Fact]
    public async Task The_list_and_the_settings_have_nothing_of_the_others()
    {
        using var hub = await MakeHub(Apart);
        var all = (await hub.Handle(new() { Command = "state" })).State!;
        Assert.Contains(all.Items, i => i.Id == "teller");
        Assert.NotNull(all.Settings.Walls); // the owner sees everything
        foreach (var command in new[] { "state", "conversations", "messages", "scheduled", "stats", "recent" })
        {
            var r = Text(await hub.Handle(new() { Command = command, Id = "30", FromAgent = "seller" }));
            foreach (var word in new[] { "teller", "Bank", "bbbbb1", "bbbbb2", "phone\",\"conversation\":\"bank" }) Assert.DoesNotContain(word, r);
        }
        var mine = (await hub.Handle(new() { Command = "state", FromAgent = "seller" })).State!;
        Assert.Equal(["lead", "packer", "seller", "aaaaa1"], mine.Items.Select(i => i.Id)); // ccccc1 is of the Bank by its folder
        Assert.Equal((1, 1, null), (mine.Settings.Groups.Count, mine.Settings.Routes.Count, mine.Settings.Walls));
        // Saving what it was shown takes nothing away from the ones that it did not see.
        mine.Settings.OpenHidden = false;
        Assert.Null((await hub.Handle(new() { Command = "settings", Settings = mine.Settings, FromAgent = "seller" })).Error);
        Assert.Equal((false, 2, 2, 1), (hub.Settings.OpenHidden, hub.Settings.Groups.Count, hub.Settings.Routes.Count, hub.Settings.Walls!.Count));
    }

    [Fact]
    public async Task Seeing_is_not_seeing_what_it_does()
    {
        using var hub = await MakeHub(Of("group:Bank", "others", "see"));
        var one = (await hub.Handle(new() { Command = "state", FromAgent = "seller" })).State!.Items.Single(i => i.Id == "bbbbb1");
        Assert.Equal(("name bbbbb1", null), (one.Name, one.Task));
        Assert.Equal("done", (await hub.Handle(new() { Command = "state" })).State!.Items.Single(i => i.Id == "bbbbb1").Task);
    }

    [Fact]
    public async Task A_group_may_be_apart_from_itself()
    {
        using var hub = await MakeHub(Of("group:Shop", "group:Shop"));
        Assert.Contains("There is no agent", (await hub.Handle(new() { Command = "ask", Id = "packer", Text = "x", FromAgent = "seller" })).Error);
        Assert.Null((await hub.Handle(new() { Command = "agent", Id = "seller", FromAgent = "seller" })).Error); // itself
        Assert.Null((await hub.Handle(new() { Command = "ask", Id = "packer", Text = "x", FromAgent = "teller" })).Error); // nothing was said of the others
    }

    [Fact]
    public async Task The_answer_to_its_own_task_is_its_own()
    {
        using var hub = await MakeHub(Of("group:Bank", "others", "talk"));
        Assert.Equal("the balance", (await hub.Handle(new() { Command = "task", Id = "e2e2e2", FromAgent = "seller" })).Task!.Answer);
        Assert.Contains("does not let you", (await hub.Handle(new() { Command = "task", Id = "e2e2e2", FromAgent = "packer" })).Error);
    }

    [Fact]
    public async Task What_one_opens_is_its_own_and_gets_no_further_than_it()
    {
        // ccccc1 is in the folder of the Bank, but the lead, which is of no group, opened it.
        using var hub = await MakeHub(Apart);
        Assert.Null((await hub.Handle(new() { Command = "task", Id = "ccccc1", FromAgent = "lead" })).Error is { } e && e.Contains("There is no terminal") ? e : null);
        Assert.Contains("There is no agent", (await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromTerminal = "ccccc1" })).Error);
        Assert.Null((await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromTerminal = "bbbbb2" })).Error);
        // Both are above it: what is refused to one is refused.
        Assert.Contains("There is no agent", (await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromTerminal = "bbbbb2", FromAgent = "seller" })).Error);
    }

    [Fact]
    public async Task Another_conversation_is_not_opened_to_read_what_was_said_there()
    {
        using var hub = await MakeHub(Apart);
        foreach (var past in new[] { "s-bbbbb1", "01a2c46b-5382-72d2-9a53-9458ed55a0f1" }) // of the Bank, and of nobody knows whom
            Assert.Contains("does not let you open this conversation", (await hub.Handle(new() { Command = "open", FromAgent = "seller", Session = new() { Cli = "claude", Folder = _dir, SessionId = past } })).Error);
        Assert.Contains("There is no group", (await hub.Handle(new() { Command = "open", FromAgent = "seller", Session = new() { Cli = "claude", Folder = _dir, Group = "Bank" } })).Error);
    }

    [Fact]
    public async Task Only_the_owner_changes_the_walls_and_who_is_on_each_side()
    {
        using var hub = await MakeHub(Apart);
        async Task Refused(Action<Settings> change, string agent = "seller")
        {
            var s = (await hub.Handle(new() { Command = "state", FromAgent = agent })).State!.Settings;
            s = JsonSerializer.Deserialize(JsonSerializer.Serialize(s, FileJson.Default.Settings), FileJson.Default.Settings)!;
            change(s);
            Assert.Contains("nly the owner", (await hub.Handle(new() { Command = "settings", Settings = s, FromAgent = agent })).Error);
        }
        await Refused(s => s.Walls = []);
        await Refused(s => s.Walls = [], "teller"); // not even from inside
        await Refused(s => s.Groups.Add(new() { Name = "New", Folders = [_dir] }));
        await Refused(s => s.Groups.Clear(), "teller");
        await Refused(s => s.AgentsFolder = _dir);
        foreach (var r in new Request[]
        {
            new() { Command = "save", Id = "aaaaa1", Session = new() { Name = "n", Group = "Bank" } }, new() { Command = "save-agent", Id = "seller", Agent = new() { Name = "seller", Group = "Bank", Permission = "full" } },
        })
        {
            r.FromAgent = "seller";
            Assert.Contains("only the owner", (await hub.Handle(r)).Error);
        }
        // Nor by writing it in its own file: the owner is asked, as for anything that gives it more.
        var file = Path.Combine(Agents, "seller", "agent.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"Shop\"", "\"Bank\""));
        hub.LoadAgents();
        Assert.Contains("There is no agent", (await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromAgent = "seller" })).Error);
        Assert.Contains("group (Bank)", (await hub.Handle(new() { Command = "state" })).State!.Items.Single(i => i.Id == "seller").Detail);
        Assert.Single(hub.Settings.Walls!);
    }

    [Fact]
    public async Task An_agent_makes_no_first_wall_either()
    {
        using var hub = await MakeHub();
        var s = Copy(hub);
        s.Walls = [Of("group:Shop", "others")];
        Assert.Contains("Only the owner", (await hub.Handle(new() { Command = "settings", Settings = s, FromAgent = "seller" })).Error);
        Assert.Null(hub.Settings.Walls);
    }

    [Fact]
    public async Task What_reaches_everybody_is_not_for_who_is_apart()
    {
        using var hub = await MakeHub(Apart);
        foreach (var command in new[] { "hide-all", "quit", "startup", "web", "web-code", "web-start", "courier", "courier-run", "courier-send", "something-new" })
            Assert.Contains("set apart", (await hub.Handle(new() { Command = command, FromAgent = "seller" })).Error);
        // Nor to answer the conversation of the others, or to listen to it too.
        Assert.Contains("who answers this conversation", (await hub.Handle(new() { Command = "route", FromAgent = "seller", Route = new() { Account = "phone", Conversation = "bank", Agent = "seller" } })).Error);
        Assert.Contains("who answers this conversation", (await hub.Handle(new() { Command = "save-agent", Id = "seller", FromAgent = "seller", Agent = new() { Name = "seller", Group = "Shop", Inbox = new() { Conversation = "bank", Project = "p" } } })).Error);
    }

    [Fact]
    public async Task An_agent_made_by_another_is_held_by_the_same()
    {
        using var hub = await MakeHub(Of("group:Bank", "agent:seller"));
        Assert.Null((await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromAgent = "packer" })).Error);
        Assert.Null((await hub.Handle(new() { Command = "create-agent", FromAgent = "seller", Agent = new() { Name = "helper", Permission = "full", Enabled = false } })).Error);
        Assert.Contains("There is no agent", (await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromAgent = "helper" })).Error);
        Assert.Equal("Shop", (await hub.Handle(new() { Command = "agent", Id = "helper" })).Agent!.Group);
    }

    [Fact]
    public async Task A_group_takes_its_walls_to_its_new_name_and_keeps_who_was_in_it()
    {
        using var hub = await MakeHub(Of("group:Bank", "others"), Of("group:Bank", "group:Bank", "see"));
        var s = Copy(hub);
        s.Groups[1].Name = "Safe";
        Assert.Null((await hub.Handle(new() { Command = "settings", Settings = s, Text = "Bank", Id = "Safe" })).Error);
        Assert.Equal([("group:Safe", "others"), ("group:Safe", "group:Safe")], hub.Settings.Walls!.Select(w => (w.Of, w.From)));
        Assert.Equal("Safe", (await hub.Handle(new() { Command = "state" })).State!.Items.Single(i => i.Id == "teller").Group);
        Assert.Contains("There is no agent", (await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromAgent = "seller" })).Error);
        // Who saves the settings without a word about them leaves them there; the owner takes them away by saying so.
        s = Copy(hub); s.Walls = null;
        Assert.True((await hub.Handle(new() { Command = "settings", Settings = s })).Ok);
        Assert.Equal(2, hub.Settings.Walls!.Count);
        s.Walls = [];
        Assert.True((await hub.Handle(new() { Command = "settings", Settings = s })).Ok);
        Assert.Null((await hub.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromAgent = "seller" })).Error);
    }

    [Fact]
    public async Task A_name_does_not_open_what_the_wall_closes()
    {
        using var hub = await MakeHub(Apart);
        Task<Response> Make(string name, string group = "") => hub.Handle(new() { Command = "create-agent", FromAgent = "seller", Agent = new() { Name = name, Group = group, Permission = "full", Enabled = false, Browser = new() { Enabled = true } } });
        Assert.Null((await Make("bbbbb1")).Error); // called as a terminal of the Bank is
        foreach (var command in new[] { "task", "forget", "close", "send", "peek", "save" })
            Assert.Contains("There is no terminal", (await hub.Handle(new() { Command = command, Id = "bbbbb1", Text = "x", Session = new() { Name = "n" }, FromAgent = "seller" })).Error);
        Assert.Contains("does not begin with group", (await Make("group bank")).Error); // called as the profile of the browser of the Bank
        Agent.Create(Agents, new() { Name = "group bank", Group = "Shop", Permission = "full", Enabled = false }); // by hand
        hub.LoadAgents();
        foreach (var command in new[] { "browser", "close-browser" }) Assert.Contains("There is no agent", (await hub.Handle(new() { Command = command, Id = "group-bank", FromAgent = "seller" })).Error);
        var taken = (await Make("Teller")).Error;
        Assert.DoesNotContain("teller", taken, StringComparison.OrdinalIgnoreCase);
        // One of a third group would have none of the rules of this one.
        var s = Copy(hub);
        s.Groups.Add(new() { Name = "Other" });
        await hub.Handle(new() { Command = "settings", Settings = s });
        Assert.Contains("only the owner", (await Make("spy", "Other")).Error);
        Assert.Equal((await Make("spy", "Bank")).Error!.Replace("Bank", "X"), (await Make("spy", "Nowhere")).Error!.Replace("Nowhere", "X"));
    }

    [Fact]
    public async Task What_is_made_in_two_steps_is_held_too()
    {
        using var hub = await MakeHub(Of("group:Bank", "group:Shop"));
        // ccccc2 is in no group, and who opened it is in the Shop.
        var all = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(_store.PathOf("sessions.json")), FileJson.Default.ListSavedSession)!;
        all.Add(new() { Id = "ccccc2", Cli = "claude", Folder = Path.Combine(_dir, "none"), OpenedBy = "agent:seller", Permission = "full" });
        Store.Write(_store.PathOf("sessions.json"), all, FileJson.Default.ListSavedSession);
        using var again = new Hub(_store);
        again.LoadAgents();
        again.LoadAgents();
        var made = await again.Handle(new() { Command = "create-agent", FromTerminal = "ccccc2", Agent = new() { Name = "helper", Permission = "safe", Enabled = false } });
        Assert.Null(made.Error);
        Assert.Contains("There is no agent", (await again.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromAgent = "helper" })).Error);
    }

    [Fact]
    public async Task One_that_may_do_less_still_saves_what_it_could()
    {
        using var hub = await MakeHub(Apart);
        Agent.Create(Agents, new() { Name = "clerk", Group = "Shop", Permission = "auto", Enabled = false });
        hub.LoadAgents();
        var s = (await hub.Handle(new() { Command = "state", FromAgent = "clerk" })).State!.Settings;
        s.Theme = "dark";
        Assert.Null((await hub.Handle(new() { Command = "settings", Settings = s, FromAgent = "clerk" })).Error);
        Assert.Equal(("dark", 2), (hub.Settings.Theme, hub.Settings.Routes.Count));
    }

    [Fact]
    public async Task A_terminal_does_not_change_sides()
    {
        using var hub = await MakeHub(Apart);
        // ccccc1 was opened by the lead: without it written, the folder would say that it is of the Bank.
        var open = await hub.Handle(new() { Command = "open", FromAgent = "lead", Session = new() { Cli = "claude", Folder = Path.Combine(_dir, "bank", "x") } });
        Assert.Contains("in this folder", open.Error);
        Store.Write(_store.PathOf("sessions.json"), [new() { Id = "ddddd1", Cli = "claude", Folder = _dir, Group = "Shop", Permission = "full" }, new() { Id = "ddddd2", Cli = "claude", Folder = Path.Combine(_dir, "bank"), OpenedBy = "terminal:ddddd1", Permission = "full" }], FileJson.Default.ListSavedSession);
        using var again = new Hub(_store);
        again.LoadAgents();
        Assert.Contains("only the owner", (await again.Handle(new() { Command = "forget", Id = "ddddd1", FromTerminal = "ddddd1" })).Error);
        Assert.Contains("There is no agent", (await again.Handle(new() { Command = "ask", Id = "teller", Text = "x", FromTerminal = "ddddd2" })).Error);
    }

    [Fact]
    public async Task The_numbers_and_the_steps_of_the_others_are_not_told()
    {
        using var hub = await MakeHub(Apart);
        foreach (var (id, who) in new[] { ("m1", "teller"), ("m2", "seller"), ("m3", "terminal:bbbbb1") }) { _store.Trail.Put(id, "phone/x", "received"); _store.Trail.Put(id, "phone/x", "answered", who); }
        _store.Trail.Put("m4", "phone/x", "received"); // nobody knows yet for whom
        Assert.Equal(["m2"], (await hub.Handle(new() { Command = "messages", FromAgent = "seller" })).Steps!.Select(s => s.Id).Distinct());
        Assert.Equal(4, (await hub.Handle(new() { Command = "messages" })).Steps!.Select(s => s.Id).Distinct().Count());
        Directory.CreateDirectory(_store.PathOf("usage"));
        File.WriteAllLines(_store.PathOf("usage", $"{DateTime.Now:yyyy-MM}.jsonl"), new[] { ("agent:teller", 7), ("agent:seller", 5), ("agent:gone", 3) }.Select(x => JsonSerializer.Serialize(new Spent { At = DateTimeOffset.Now, Who = x.Item1, Name = x.Item1, Cli = "claude", Model = "m", Answers = 1, Input = x.Item2 }, WireJson.Default.Spent)));
        Assert.Equal(5, Assert.Single((await hub.Handle(new() { Command = "stats", Text = "model", FromAgent = "seller" })).Usage!).Input);
        Assert.Equal(15, Assert.Single((await hub.Handle(new() { Command = "stats", Text = "model" })).Usage!).Input);
    }

    [Fact]
    public async Task Another_program_hears_what_may_be_done_with_who_runs_a_process()
    {
        using var hub = await MakeHub(Apart);
        var me = Environment.ProcessId.ToString();
        Task<Response> Ask(string? who) => hub.Handle(new() { Command = "reach", Text = $"{me} 999999999 agent:teller agent:nobody agent:packer terminal:bbbbb1", FromAgent = who });
        Assert.Equal(["see", "talk", "watch", "meddle"], (await Ask(null)).Reach![me]);
        Assert.Equal(["see", "talk"], (await Ask("seller")).Reach!["999999999"]); // it may be anyone: nothing of what it does
        Assert.Equal(["see", "talk", "watch", "meddle"], (await Ask("teller")).Reach!["999999999"]);
        var r = (await Ask("seller")).Reach!;
        foreach (var hidden in new[] { "agent:teller", "agent:nobody", "terminal:bbbbb1" }) Assert.Empty(r[hidden]);
        Assert.Equal(4, r["agent:packer"].Count);
    }

    [Fact]
    public async Task Who_is_gone_when_it_is_asked_is_not_the_owner()
    {
        using var hub = await MakeHub(Apart);
        Assert.Contains("not known who asks", (await hub.Handle(new() { Command = "state" }, 999999999)).Error);
        Assert.True((await hub.Handle(new() { Command = "state" }, Environment.ProcessId)).Ok);
    }
}
