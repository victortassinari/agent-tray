using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>Between which accounts a conversation is copied without asking the owner.</summary>
public sealed class AccountGroupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("accounts-").FullName;
    private readonly Store _store;
    private readonly List<int> _chosen = [];
    public AccountGroupTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    private static readonly List<AccountGroup> Groups = AccountGroup.Clean(AccountGroup.Read("Work: ann@work.example, bob@work.example\nBank: @bank.example, @credit.example"));

    private static string First(string from, string to, string more = "", string start = "Started as   ", string third = "Copy to {0} and continue") => $"""
        ────────────────────────────────────────────────────────────
          This session belongs to another account

          {start} {from}
          Logged in as  {to}{more}

          ❯ 1. Exit Claude Code
            2. Change login
            3. {string.Format(third, to)}
            4. Continue, and don't ask again for {from}

          Enter to confirm · Esc to exit
        """;
    private static string Second(string to, string about = "history, including the files that Claude read, with that") => $"""
        ────────────────────────────────────────────────────────────
          Copy this session to {to}?

          Continuing this conversation in a new account shares its
          {about}
          account.

            1. Continue
          ❯ 2. Go Back

          Enter to confirm · Esc to cancel
        """;

    private static LiveSession Stopped(SavedSession? remote = null) => new() { Pid = 7, Cli = "claude", Folder = "/code", Args = [], Status = "waiting", SessionId = "s1", Started = new(2027, 1, 2), Remote = remote };
    private Copies Make(Func<string> screen, AccountFacts facts, List<AccountGroup>? groups = null, bool none = false) => new(_store)
    { Groups = () => none ? null : groups ?? Groups, Screen = _ => screen(), Facts = _ => facts, Choose = (_, _, o) => { _chosen.Add(o); return true; } };
    private string Log => string.Concat(Directory.EnumerateFiles(_dir, "*.log", SearchOption.AllDirectories).Select(File.ReadAllText));

    [Theory]
    [InlineData("ann@work.example", "bob@work.example", "Work")]
    [InlineData("x@bank.example", "new.one@credit.example", "Bank")]
    [InlineData("X@Bank.Example", "y@bank.example", "Bank")]
    public void Inside_a_group_both_steps_are_answered_that_one_time_and_logged(string from, string to, string group)
    {
        var screen = First(from, to);
        var c = Make(() => screen, new([from.ToLowerInvariant()], to));
        Assert.Equal([7], c.Answer([Stopped()]));
        screen = Second(to);
        Assert.Equal([7], c.Answer([Stopped()]));
        Assert.Equal([3, 1], _chosen); // and not the 4, that is for always
        Assert.Contains($"from {from.ToLowerInvariant()} to {to}, both in the group {group}", Log);
        Assert.Contains("step 2 of 2", Log);
    }

    [Theory]
    [InlineData("ann@work.example", "x@bank.example", "different groups: Work and Bank")]
    [InlineData("x@bank.example", "ann@work.example", "different groups: Bank and Work")]
    [InlineData("me@home.example", "ann@work.example", "me@home.example is in none")]
    [InlineData("ann@work.example", "me@home.example", "me@home.example is in none")]
    [InlineData("ann@work.example", "carl@work.example", "carl@work.example is in none")] // the same company, and not one of the names
    [InlineData("x@bank.example", "y@bank.example.evil.example", "is in none")]
    [InlineData("x@bank.example", "y@sub.bank.example", "is in none")]
    [InlineData("x@bank.example", "y@notbank.example", "is in none")]
    public void Anywhere_else_the_owner_is_asked_and_told_from_which_to_which(string from, string to, string why)
    {
        foreach (var screen in new[] { First(from, to), Second(to) })
        {
            var c = Make(() => screen, new([from], to));
            Assert.Empty(c.Answer([Stopped()]));
            var said = c.About(Stopped(), ScreenChoice.Read(screen)!)!;
            Assert.Contains($"From the account {from} to the account {to}.", said);
            Assert.Contains(why, said);
        }
        Assert.Empty(_chosen);
    }

    [Fact]
    public void What_the_disk_does_not_confirm_is_asked()
    {
        const string A = "ann@work.example", B = "bob@work.example";
        foreach (var facts in new AccountFacts[] { new(null, B), new([A], null), new([B], B), new([A], A), new([A], "x@bank.example"), new(["x@bank.example"], B), new(["x@bank.example", A], B), new(["me@home.example", A], B), new([], B) })
            foreach (var screen in new[] { First(A, B), Second(B) })
                Assert.Empty(Make(() => screen, facts).Answer([Stopped()]));
        Assert.Empty(_chosen);
    }

    [Fact]
    public void Without_groups_it_is_as_before()
    {
        var screen = First("ann@work.example", "bob@work.example");
        foreach (var c in new[] { Make(() => screen, new(["ann@work.example"], "bob@work.example"), none: true), Make(() => screen, new(["ann@work.example"], "bob@work.example"), []) })
        {
            Assert.Empty(c.Answer([Stopped()]));
            Assert.Equal("From the account ann@work.example to the account bob@work.example.", c.About(Stopped(), ScreenChoice.Read(screen)!));
        }
        Assert.Empty(_chosen);
    }

    [Fact]
    public void Another_screen_another_computer_or_a_loop_is_for_the_owner()
    {
        const string A = "ann@work.example", B = "bob@work.example";
        var facts = new AccountFacts([A], B);
        foreach (var screen in new[]
        {
            First(A, B, "\n  Its organization's admins may be able to read it."), First(A, B, start: "Using API key"), First(A, B, start: "Expired login"), First(A, B, third: "Copy to other@work.example and continue"),
            First(A, B, third: "Copy to {0} and continue, and don't ask again"), First("work", B), Second(B, "history, and something new, with that"), Second("the desktop"),
            First(A, B).Replace("Enter to confirm · Esc to exit", "Enter to select · ↑/↓ to navigate · Esc to cancel"), // a question of the agent
        })
            Assert.Empty(Make(() => screen, facts).Answer([Stopped()]));
        Assert.Empty(Make(() => First(A, B), facts).Answer([Stopped(new() { Host = "server" })]));
        Assert.Empty(_chosen);
        var round = Make(() => First(A, B), facts);
        for (var i = 0; i < 9; i++) round.Answer([Stopped()]);
        Assert.Equal(4, _chosen.Count);
    }

    [Fact]
    public void One_that_fails_does_not_stop_the_others_and_the_record_is_not_read_all_the_time()
    {
        const string A = "ann@work.example", B = "bob@work.example";
        var read = 0;
        LiveSession Of(int pid) => new() { Pid = pid, Cli = "claude", Folder = "/code", Args = [], Status = "waiting", Started = new(2027, 1, 2) };
        var c = new Copies(_store)
        {
            Groups = () => Groups, Screen = l => l.Pid == 1 ? throw new InvalidOperationException("gone") : l.Pid == 2 ? First(A, "x@bank.example") : First(A, B), Choose = (l, _, _) => { _chosen.Add(l.Pid); return true; },
            Facts = l => { if (l.Pid == 2) read++; return new([A], l.Pid == 2 ? "x@bank.example" : B); },
        };
        for (var i = 0; i < 3; i++) Assert.Equal([3], c.Answer([Of(1), Of(2), Of(3)]));
        Assert.Equal(1, read);
    }

    [Fact]
    public void The_accounts_come_from_the_ids_that_Claude_Code_keeps()
    {
        void Put(string file, string text) { var f = Path.Combine(_dir, file); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
        static string Signed(string id, string email, string org = "o1") => JsonSerializer.Serialize(new { oauthAccount = new { accountUuid = id, organizationUuid = org, emailAddress = email } });
        static string Owner(string? id, string org = "o1") => JsonSerializer.Serialize(new { type = "session-owner", accountUuid = id, organizationUuid = org, sessionId = "s" }) + "\n";
        Put(".claude.json", Signed("u1", "Ann@work.example"));
        Put(".claude-swap-backup/sequence.json", """{"accounts":{"1":{"uuid":"u2","email":"bob@work.example","alias":"the-bank","organizationUuid":"o1"}}}""");
        Put("own/.claude.json", Signed("u2", "bob@work.example"));
        var file = Path.Combine(_dir, "c.jsonl");
        AccountFacts Of(string text, string? folder = null) { File.WriteAllText(file, text); return AccountFacts.Read([file], folder, _dir); }

        var f = Of("{\"type\":\"user\"}\n" + Owner("u1") + Owner("u1"), Path.Combine(_dir, "own"));
        Assert.Equal(["ann@work.example"], f.Owners);
        Assert.Equal("bob@work.example", f.Now);
        Assert.Equal(["bob@work.example", "ann@work.example"], Of(Owner("u1") + Owner("u2") + Owner("u1")).Owners);
        foreach (var odd in new[] { "", Owner("u9"), Owner("u1") + Owner("u9"), Owner(null), Owner("u1", "o2"), "{\"type\":\"session-owner\"", "{\"type\":\"user\",\"text\":\"session-owner\"}\n" }) Assert.Null(Of(odd).Owners);
        Assert.Equal("ann@work.example", AccountFacts.Read([], null, _dir).Now);
        Assert.Null(AccountFacts.Read([file], Path.Combine(_dir, "nothing"), _dir).Now);
        Put("other.jsonl", Owner("u2"));
        Of(Owner("u1"));
        Assert.Equal(["bob@work.example", "ann@work.example"], AccountFacts.Read([file, Path.Combine(_dir, "other.jsonl")], null, _dir).Owners); // in two projects, both count
        Put("other.jsonl", "");
        Assert.Null(AccountFacts.Read([file, Path.Combine(_dir, "other.jsonl")], null, _dir).Owners);
        Put(".claude.json", Signed("u2", "old@work.example")); // two names for the same one
        Assert.Null(Of(Owner("u2")).Owners);
    }

    [Theory]
    [InlineData("Work: ann")]
    [InlineData("Work: @work")]
    [InlineData("Work: @gmail.com")]
    [InlineData("Work: *@work.example")]
    [InlineData("Work: a@work.example\nBank: A@work.example")]
    [InlineData("Work: a@work.example\nwork: b@work.example")]
    [InlineData("a@work.example")]
    public void What_is_not_clear_is_not_kept(string text) => Assert.Throws<ArgumentException>(() => AccountGroup.Clean(AccountGroup.Read(text)));

    [Fact]
    public void A_group_that_is_off_asks_and_is_kept()
    {
        var off = AccountGroup.Clean([new() { Name = "WORK", Accounts = Groups[0].Accounts, Off = true }, Groups[1]]);
        Assert.True(off[0].Off);
        var c = Make(() => First("ann@work.example", "bob@work.example"), new(["ann@work.example"], "bob@work.example"), off);
        Assert.Empty(c.Answer([Stopped()]));
        Assert.Contains("The group WORK is turned off.", c.About(Stopped(), ScreenChoice.Read(First("ann@work.example", "bob@work.example"))!));
    }

    [Fact]
    public void What_was_copied_is_written_down_once_and_read_back()
    {
        var screen = First("ann@work.example", "bob@work.example");
        var c = Make(() => screen, new(["ann@work.example"], "bob@work.example"));
        c.Answer([Stopped()]);
        Assert.Empty(c.Made()); // the first step copies nothing
        screen = Second("bob@work.example");
        c.Answer([Stopped()]);
        var made = Assert.Single(c.Made());
        Assert.Equal(("ann@work.example", "bob@work.example", "Work", "s1", "/code"), (made.From, made.To, made.Group, made.Session, made.Name));
        File.AppendAllText(_store.PathOf("copies.jsonl"), "{\"at\":");
        Assert.Single(c.Made());

        var v = AccountsView.Of(Groups, ["ann@work.example", "me@home.example", "z@bank.example"], c.Made(), true);
        Assert.Equal(["Work", "", "Bank"], v.Known.Values);
    }

    [Fact]
    public async Task In_the_web_panel_only_a_browser_of_the_owner_changes_it()
    {
        var agents = Path.Combine(_dir, "agents");
        Agent.Create(agents, new() { Name = "helper", Permission = "full", Enabled = false });
        Store.Write(_store.PathOf("settings.json"), new() { AgentsFolder = agents, CopyBetween = Groups }, FileJson.Default.Settings);
        using var hub = new Hub(_store) { AsPanel = 4242 };
        Assert.Null((await hub.Handle(new() { Command = "settings", Settings = new() { AgentsFolder = agents, CopyBetween = Groups } })).Error); // loads the agents too
        async Task<string> Enter(Request code, int pid = 0) => (await hub.Handle(new() { Command = "web-login", Text = (await hub.Handle(code, pid)).Web!.Code, Id = "b" }, 4242)).Text!;
        var mine = await Enter(new() { Command = "web-code" });
        var its = await Enter(new() { Command = "web-code", FromAgent = "helper" });
        // A browser gives to another what it has, and no more.
        var mineToo = await Enter(new() { Command = "web-code", Device = mine }, 4242);
        var itsToo = await Enter(new() { Command = "web-code", Device = its }, 4242);

        Request Off(string? device) => new() { Command = "accounts", Id = "Work", Device = device, Text = "off" };
        // While the panel is ending, or beginning, its process is not known to be the one of the panel.
        foreach (var pid in new[] { 4242, Environment.ProcessId })
            foreach (var device in new[] { its, itsToo, "nonsense", "" })
            {
                Assert.Contains("Only the owner", (await hub.Handle(Off(device), pid)).Error);
                Assert.False((await hub.Handle(new() { Command = "accounts", Device = device }, pid)).Accounts!.May);
            }
        Assert.Contains("Only the owner", (await hub.Handle(Off(null), 4242)).Error);
        Assert.DoesNotContain(hub.Settings.CopyBetween!, g => g.Off);
        foreach (var device in new[] { mine, mineToo })
        {
            Assert.True((await hub.Handle(Off(device), 4242)).Accounts!.Groups[0].Off);
            Assert.Null((await hub.Handle(new() { Command = "accounts", Id = "Work", Device = device, Text = "on" }, 4242)).Error);
        }
        // A program that ended before it was looked at may have been of an agent.
        Assert.Contains("not known", (await hub.Handle(new() { Command = "web-code" }, int.MaxValue - 3)).Error);
        // Who says by the wire that it is the owner is not believed, nor one that says a browser without being the panel.
        Assert.DoesNotContain("owner", JsonSerializer.Serialize(new Request { Command = "x", Owner = true }, WireJson.Default.Request), StringComparison.OrdinalIgnoreCase);
var stolen = Off(mine);
        stolen.FromAgent = "helper";
        Assert.Contains("Only the owner", (await hub.Handle(stolen)).Error);
    }

    [Fact]
    public async Task Only_the_owner_changes_it_whatever_the_permission_of_the_agent()
    {
        var agents = Path.Combine(_dir, "agents");
        Agent.Create(agents, new() { Name = "helper", Permission = "full", Enabled = false });
        Store.Write(_store.PathOf("settings.json"), new() { AgentsFolder = agents }, FileJson.Default.Settings);
        using var hub = new Hub(_store) { AsPanel = 4242 };
        Assert.Null((await hub.Handle(new() { Command = "settings", Settings = new() { AgentsFolder = agents, CopyBetween = Groups } })).Error); // loads the agents too
        Assert.Null(hub.Settings.CopyBetween); // not by the settings, whoever asks: an old copy of them would bring back what was turned off
        async Task<string?> Put(AccountGroup? made, string? old = null, string? by = null, int pid = 0) => (await hub.Handle(new() { Command = "accounts", Trust = made, Id = old, Flag = made is null, FromAgent = by }, pid)).Error;

        Assert.Contains("Only the owner", await Put(Groups[0], null, "helper"));
        Assert.Null(hub.Settings.CopyBetween);
        foreach (var g in Groups) Assert.Null(await Put(g));
        Assert.Contains("Only the owner", await Put(null, "Work", "helper"));
        Assert.Contains("Only the owner", await Put(Groups[0], null, null, 4242)); // the panel, without a browser that is known
        Assert.Contains("Only the owner", await Put(Groups[0], null, null, -1)); // the system did not say who asks
        Assert.Contains("not known who asks", await Put(Groups[0], null, null, 999999999)); // it already ended
        Assert.Equal(["Work", "Bank"], hub.Settings.CopyBetween!.Select(g => g.Name));

        Assert.NotNull(await Put(new() { Name = "work", Accounts = ["me@home.example"] })); // there is one with this name
        Assert.NotNull(await Put(new() { Name = "Bank", Accounts = ["me@home.example"] }, "Work"));
        Assert.NotNull(await Put(new() { Name = "New" }));
        Assert.NotNull(await Put(null));
        Assert.NotNull(await Put(null, "Other"));
        Assert.Null((await hub.Handle(new() { Command = "accounts", Id = "work", Text = "off" })).Error);
        Assert.Equal(Groups[0].Accounts, hub.Settings.CopyBetween![0].Accounts);
        Assert.Null(await Put(new() { Name = "Shop", Accounts = ["me@home.example"] }, "WORK")); // still off: a screen from before does not turn it on
        Assert.Equal(["Shop", "Bank"], hub.Settings.CopyBetween!.Select(g => g.Name)); // in its place
        Assert.Null((await hub.Handle(new() { Command = "settings", Settings = new() { AgentsFolder = agents, CopyBetween = [] } })).Error);
        Assert.True(hub.Settings.CopyBetween![0].Off);
        Assert.Null(await Put(null, "shop"));
        Assert.Null(await Put(null, "Bank"));
        Assert.Empty(hub.Settings.CopyBetween!);
    }
}
