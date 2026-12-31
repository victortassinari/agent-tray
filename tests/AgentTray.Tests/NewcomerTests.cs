using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>An agent whose folder somebody made by hand does nothing until the owner says yes; the ones that were there go on.</summary>
public sealed class NewcomerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public NewcomerTests() { _store = new(Path.Combine(_dir, "data")); Texts.Use("en"); }
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 50) { Thread.Sleep(100); } }

    private string Agents => Path.Combine(_dir, "agents");
    private string Client => Path.Combine(_dir, "courier", "client");

    private string ByHand(string id, Action<AgentConfig>? more = null)
    {
        var c = new AgentConfig { Name = id, Permission = Permissions.Full, ExtraArgs = ["--add-dir", "/code"] };
        more?.Invoke(c);
        Directory.CreateDirectory(Path.Combine(Agents, id));
        File.WriteAllText(Path.Combine(Agents, id, "agent.json"), JsonSerializer.Serialize(c, FileJson.Default.AgentConfig));
        return Path.Combine(Agents, id);
    }

    private Hub Open()
    {
        if (!File.Exists(_store.PathOf("settings.json"))) Store.Write(_store.PathOf("settings.json"), new() { AgentsFolder = Agents }, FileJson.Default.Settings);
        var hub = new Hub(_store) { Settled = TimeSpan.Zero };
        hub.LoadAgents();
        return hub;
    }

    private static ItemView Card(Hub hub, string id) => hub.View().Items.Single(i => i.Id == id);
    private Grant Kept(string id) => Store.Read(_store.PathOf("agents", id, "granted.json"), FileJson.Default.Grant);

    [Fact]
    public async Task The_ones_that_were_there_go_on_and_a_new_folder_waits()
    {
        ByHand("old");
        using (var hub = Open())
        {
            Assert.Equal(("idle", Permissions.Full), (Card(hub, "old").Status, Kept("old").Config!.Permission));
            ByHand("new", c => { c.Inbox = new() { Conversation = "home", Project = "x" }; c.Browser = new() { Enabled = true }; });
            hub.LoadAgents();
            var card = Card(hub, "new");
            Assert.Equal(("off", false), (card.Status, card.HasBrowser));
            Assert.Contains("made by hand, so it does nothing until you say yes", card.Detail);
            foreach (var r in new Request[] { new() { Command = "ask", Id = "new", Text = "hi" }, new() { Command = "show", Id = "new" }, new() { Command = "browser", Id = "new" },
                new() { Command = "schedule", Text = "daily", Schedule = new() { Agent = "new", At = "08:00", Text = "x" } } })
                Assert.Contains("made by hand", (await hub.Handle(r)).Error);
        }
        using var again = Open(); // the program started again
        Assert.Equal(("idle", "off"), (Card(again, "old").Status, Card(again, "new").Status));
    }

    [Fact]
    public void After_the_update_one_whose_disk_is_not_here_yet_is_still_known()
    {
        Directory.CreateDirectory(_store.PathOf("agents", "old")); // what an earlier version kept of it
        using var hub = Open();
        Assert.False(File.Exists(_store.PathOf("known-agents.json")));
        ByHand("other");
        hub.LoadAgents();
        ByHand("old");
        ByHand("new");
        hub.LoadAgents();
        Assert.Equal(("idle", "idle", "off"), (Card(hub, "old").Status, Card(hub, "other").Status, Card(hub, "new").Status));
    }

    [Fact]
    public void A_list_that_cannot_be_read_stops_nobody_that_worked()
    {
        ByHand("old");
        using (Open()) { }
        var file = _store.PathOf("known-agents.json");
        SilenceTests.Block(file);
        using (var hub = Open()) Assert.Equal("idle", Card(hub, "old").Status);
        SilenceTests.Free(file);
        File.WriteAllText(file, "{ cut");
        ByHand("new");
        using var again = Open();
        Assert.Equal(("idle", "off"), (Card(again, "old").Status, Card(again, "new").Status));
    }

    [Fact]
    public void In_a_new_computer_with_no_folder_yet_the_first_one_by_hand_waits()
    {
        using var hub = Open();
        ByHand("new");
        hub.LoadAgents();
        Assert.Equal("off", Card(hub, "new").Status);
    }

    [Fact]
    public async Task One_made_through_agent_tray_works_at_once_and_so_does_what_is_in_a_folder_that_was_chosen()
    {
        ByHand("old");
        using (var before = Open())
        {
            Assert.Null((await before.Handle(new() { Command = "create-agent", Agent = new() { Name = "Made" } })).Error);
            Assert.Equal("idle", Card(before, "made").Status);
        }
        Directory.Delete(_store.PathOf("agents", "made"), true);
        using var hub = Open(); // the name alone is not a yes
        Assert.Equal("off", Card(hub, "made").Status);
        var other = Path.Combine(_dir, "other");
        Directory.Move(Agents, other);
        Directory.Move(Path.Combine(other, "old"), Path.Combine(other, "moved"));
        Assert.Null((await hub.Handle(new() { Command = "settings", Settings = new() { AgentsFolder = other } })).Error);
        Assert.Equal(("idle", "off"), (Card(hub, "moved").Status, Card(hub, "made").Status)); // one that waits goes on waiting
    }

    [Fact]
    public async Task On_the_computer_saving_it_is_a_yes_and_an_agent_cannot_give_it()
    {
        using var hub = Open();
        Agent.Create(Agents, new() { Name = "Helper", Permission = Permissions.Auto });
        ByHand("new", c => { c.Permission = Permissions.Safe; c.ExtraArgs = []; });
        hub.LoadAgents();
        Assert.True((await hub.Handle(new() { Command = "save-agent", Id = "helper", Agent = (await hub.Handle(new() { Command = "agent", Id = "helper" })).Agent })).Ok);
        var shown = await hub.Handle(new() { Command = "agent", Id = "new" });
        Assert.Contains("- enabled", shown.Text);
        Assert.False((await hub.Handle(new() { Command = "save-agent", Id = "new", Agent = shown.Agent, FromAgent = "helper" })).Ok);
        Assert.False((await hub.Handle(new() { Command = "save-agent", Id = "new", Agent = shown.Agent, FromAgent = "new" })).Ok);
        Assert.Equal("off", Card(hub, "new").Status);
        Assert.True((await hub.Handle(new() { Command = "save-agent", Id = "new", Agent = shown.Agent, Grant = shown.Text!.Split(' ')[^1] })).Ok);
        Assert.Equal(("idle", false), (Card(hub, "new").Status, Kept("new").Waits));
    }

    // ---------------------------------------------------------------- the question

    private Hub WithCourier()
    {
        Directory.CreateDirectory(Client);
        File.WriteAllText(Path.Combine(Client, "courier.py"), """
            import os, sys, time
            if "notify" not in sys.argv:
                time.sleep(3)
                sys.exit(1)
            with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "sent.txt"), "a", encoding="utf-8") as f:
                f.write(" ".join(sys.argv[1:]) + "\n=====\n")
            """);
        Store.Write(_store.PathOf("settings.json"), new() { AgentsFolder = Agents, CourierFolder = Path.Combine(_dir, "courier"), Approvals = new() { Account = "phone", Conversation = "home" } }, FileJson.Default.Settings);
        return Open();
    }

    private string[] Sent => File.Exists(Path.Combine(Client, "sent.txt")) ? File.ReadAllText(Path.Combine(Client, "sent.txt")).ReplaceLineEndings("\n").Split("\n=====\n", StringSplitOptions.RemoveEmptyEntries) : [];
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(20, TestContext.Current.CancellationToken); Assert.True(done()); }
    private static string IdOf(string text) => Regex.Match(text, @"approve ([a-z]{3}\d)").Groups[1].Value;
    private int _n;
    private bool Write(Hub hub, string words, string authority = "owner") => hub.Decides(new("phone", "home", authority, null, null, null, words, new() { Id = "w" + _n++, Text = words }));

    [Fact]
    public async Task The_owner_reads_what_it_gets_and_a_yes_is_to_that()
    {
        Assert.SkipUnless(HasPython, "Python is not here.");
        using var hub = WithCourier();
        ByHand("new");
        hub.LoadAgents();
        hub.AskAboutNew(DateTime.UtcNow);
        hub.AskAboutNew(DateTime.UtcNow);
        await Until(() => Sent.Length == 1);
        foreach (var part in new[] { "New agent, in a folder that was made by hand", Path.Combine(Agents, "new"), "permission: full", "- extraArgs (--add-dir /code)", "- enabled", "--to home" }) Assert.Contains(part, Sent[0]);
        Write(hub, "approve " + IdOf(Sent[0]), "execute"); // only the owner
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal("off", Card(hub, "new").Status);
        ByHand("new", c => c.ExtraArgs = ["--add-dir", "/"]); // after it was shown, and nobody read the file again
        Assert.True(Write(hub, "approve " + IdOf(Sent[0])));
        await Until(() => Card(hub, "new").Status == "idle");
        Assert.Equal("/code", Kept("new").Config!.ExtraArgs[1]);
        Assert.Contains("more than you granted: extraArgs (--add-dir /)", Card(hub, "new").Detail);
    }

    [Fact]
    public async Task A_no_is_kept_and_a_file_that_changes_is_asked_again()
    {
        Assert.SkipUnless(HasPython, "Python is not here.");
        ByHand("off");
        using (var hub = WithCourier())
        {
            ByHand("new");
            ByHand("asleep", c => c.Enabled = false); // it asks for nothing yet
            hub.LoadAgents();
            hub.AskAboutNew(DateTime.UtcNow);
            await Until(() => Sent.Length == 1);
            ByHand("new", c => c.Permission = Permissions.Auto);
            hub.LoadAgents();
            for (var i = 0; i < 500 && Sent.Length == 1; i++) { hub.AskAboutNew(DateTime.UtcNow); await Task.Delay(20, TestContext.Current.CancellationToken); }
            Assert.Equal(2, Sent.Length);
            Assert.Contains("permission: auto", Sent[1]);
            Write(hub, "approve " + IdOf(Sent[0])); // the first one is no longer open
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.Equal("off", Card(hub, "new").Status);
            Assert.True(Write(hub, "deny " + IdOf(Sent[1])));
            await Until(() => Kept("new").Denied);
            Assert.Contains("You said no", Card(hub, "new").Detail);
        }
        var before = Sent.Count(s => s.Contains("New agent"));
        using var again = Open();
        ByHand("new", c => c.Permission = Permissions.Full);
        again.LoadAgents();
        again.AskAboutNew(DateTime.UtcNow);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(before, Sent.Count(s => s.Contains("New agent")));
        Assert.Equal("off", Card(again, "new").Status);
    }

    private static bool HasPython => Programs.Find(OperatingSystem.IsWindows() ? "python" : "python3") is not null;
}
