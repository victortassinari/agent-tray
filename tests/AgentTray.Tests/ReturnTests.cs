using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>What was open comes back, and what could not is neither forgotten nor holds the others.</summary>
public sealed class ReturnTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public ReturnTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose()
    {
        // The state may still be on its way to the disk.
        for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 20) { Thread.Sleep(100); }
    }

    private static CancellationToken End => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- each step by itself

    [Theory]
    [InlineData("not json", "{\"conversations\":[]}")]
    [InlineData("{}", "{\"conversations\":[]}")]
    [InlineData("[]", "{\"conversations\":[]}")]
    [InlineData("{\"accounts\":[{\"id\":\"a\"}]}", "{}")]
    [InlineData("{\"accounts\":[1]}", "{\"conversations\":[]}")]
    [InlineData("", "")]
    public void An_odd_answer_of_the_courier_is_an_error_that_is_waited_for(string accounts, string conversations) =>
        Assert.Contains("not a list", Assert.Throws<InvalidOperationException>(() => Courier.Parse(accounts, conversations)).Message);

    [Fact]
    public async Task A_step_that_goes_wrong_does_not_stop_the_return()
    {
        var n = 0;
        Assert.True(await Hub.Until(() => ++n < 3 ? throw new KeyNotFoundException("odd") : Task.FromResult(true), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(1), End));
        await Hub.Stage("the courier", () => throw new JsonException("odd"), _store, End);
        await Hub.Stage("the browser", () => throw new TaskCanceledException("of something else"), _store, End);
        Assert.Contains("restore, the courier", File.ReadAllText(_store.PathOf("agent-tray.log")));
        using var over = new CancellationTokenSource();
        over.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Hub.Stage("the network", () => Task.Delay(1000, over.Token), _store, over.Token)); // the program ends
    }

    // ---------------------------------------------------------------- the ones that did not come back

    [Fact]
    public async Task A_terminal_that_did_not_come_back_stays_in_the_list_until_it_is_forgotten()
    {
        SavedSession Of(string id) => new() { Id = id, Name = id, Folder = Path.Combine(_dir, id), SessionId = "no-such-conversation-" + id };
        var file = _store.PathOf("open.json");
        Store.Write(_store.PathOf("settings.json"), new Settings { AgentsFolder = _dir }, FileJson.Default.Settings);
        Store.Write(file, new OpenSnapshot { Boot = 1, Sessions = [Of("aaaaa1"), Of("aaaaa2")], Working = ["aaaaa1"] }, FileJson.Default.OpenSnapshot);
        using var hub = new Hub(_store); // not started: for it, nothing is open
        hub.NotBack([Of("aaaaa1")]);
        var now = DateTime.UtcNow;
        hub.Remember(now);
        hub.Remember(now.AddMinutes(2));
        hub.Remember(now.AddMinutes(4));
        var open = Store.Read(file, FileJson.Default.OpenSnapshot);
        Assert.Equal("aaaaa1", Assert.Single(open.Sessions).Id); // the other one was closed by the person
        Assert.Equal(["aaaaa1"], open.Missing);
        Assert.Equal(["aaaaa1"], open.Working);
        Assert.Equal("aaaaa1", Assert.Single(Store.Read(_store.PathOf("sessions.json"), FileJson.Default.ListSavedSession)).Id);

        using (var again = new Hub(_store)) // only Agent Tray restarted
        {
            again.Remember(now.AddMinutes(5));
            again.Remember(now.AddMinutes(7));
            Assert.Single(Store.Read(file, FileJson.Default.OpenSnapshot).Sessions);
            Assert.True((await again.Handle(new() { Command = "forget", Id = "aaaaa1" })).Ok);
            again.Remember(now.AddMinutes(8));
            Assert.Empty(Store.Read(file, FileJson.Default.OpenSnapshot).Sessions);
        }
    }

    // ---------------------------------------------------------------- another computer

    [Fact]
    public async Task A_computer_that_is_off_does_not_hold_the_terminals_of_this_one()
    {
        SavedSession Of(string id, string? host = null) => new() { Id = id, Host = host };
        var (asked, here, far) = (new List<string>(), new List<string>(), new List<string>());
        var off = new TaskCompletionSource();
        await Hub.Bring([Of("r1", "server"), Of("a"), Of("r2", "server"), Of("b"), Of("open")], s => { asked.Add(s.Id); return s.Id != "open"; },
            s => { here.Add(s.Id); return Task.CompletedTask; }, async s => { lock (far) far.Add(s.Id); await off.Task; }).WaitAsync(TimeSpan.FromSeconds(10), End);
        Assert.Equal(["a", "b"], here);
        Assert.Equal(["a", "b", "open", "r1", "r2"], asked);
        for (var i = 0; i < 500; i++) { lock (far) if (far.Count == 2) break; await Task.Delay(10, End); }
        lock (far) Assert.Equal(["r1", "r2"], far.Order()); // the first one did not hold the second either
        off.SetResult();
    }

    [Fact]
    public async Task What_the_person_opened_by_hand_is_not_closed_to_try_again()
    {
        var (opened, cleared, stays, ours) = (0, 0, false, true);
        Task<bool> Try() => Hub.Insist(() => { opened++; return Task.CompletedTask; }, () => stays, () => ours, () => cleared++, 3, TimeSpan.FromMilliseconds(1), End);
        Assert.False(await Try());
        Assert.Equal((3, 3), (opened, cleared));
        ours = false;
        Assert.True(await Try());
        Assert.Equal((4, 3), (opened, cleared));
        (ours, stays) = (true, true);
        Assert.True(await Try());
        Assert.Equal((5, 3), (opened, cleared));
    }

    // ---------------------------------------------------------------- the folder of the agents

    [Fact]
    public async Task An_agent_whose_folder_is_missing_for_a_moment_keeps_its_queue()
    {
        var agents = Path.Combine(_dir, "agents");
        foreach (var name in new[] { "one", "two" }) Agent.Create(agents, new() { Name = name, Enabled = false });
        Store.Write(_store.PathOf("settings.json"), new Settings { AgentsFolder = agents }, FileJson.Default.Settings);
        using var hub = new Hub(_store); // not started: nothing else looks at the folder
        var now = DateTime.UtcNow;
        void Look(params int[] seconds) { foreach (var s in seconds) hub.LoadAgents(now.AddSeconds(s)); }
        int Queue(string id) => Store.Read(_store.PathOf("agents", id, "state.json"), FileJson.Default.AgentState).Queue.Count;
        async Task<string?> Asked(string id) => (await hub.Handle(new() { Command = "ask", Id = id, Text = "x" })).Error;
        Look(0);
        Assert.Null(await Asked("one"));
        Assert.Null(await Asked("two"));

        // The disk went away: however long it takes.
        Directory.Move(agents, agents + "-away");
        Look(1, 100, 200, 300, 400);
        Assert.Equal((1, 1), (Queue("one"), Queue("two")));
        Assert.Null(await Asked("one")); // still there to take more
        Directory.Move(agents + "-away", agents);
        Look(500);
        Assert.Equal((2, 1), (Queue("one"), Queue("two")));

        // One that is being replaced, and then one that was really deleted.
        var folder = Path.Combine(agents, "one");
        Directory.Move(folder, folder + "-away");
        File.Move(Path.Combine(folder + "-away", "agent.json"), Path.Combine(folder + "-away", "x"));
        Look(600, 610, 620);
        Assert.Equal(2, Queue("one"));
        Look(700);
        Assert.Equal((0, 1), (Queue("one"), Queue("two")));
        Assert.Contains("no agent", await Asked("one"));

        // The folder is there with nothing in it, as where a disk was connected.
        Directory.Move(agents, agents + "-away");
        Directory.CreateDirectory(agents);
        Look(800, 810, 820, 900);
        Assert.Contains("no agent", await Asked("two"));
        Assert.Equal(1, Queue("two"));
        Directory.Delete(agents);
        Directory.Move(agents + "-away", agents);
        Look(1000);
        Assert.Null(await Asked("two"));
        Assert.Equal(2, Queue("two"));
    }

    // ---------------------------------------------------------------- started from inside a session

    [Fact]
    public void What_identifies_the_session_that_started_it_is_not_given_to_the_terminals()
    {
        const string Swap = "/home/ana/.claude-swap-backup/sessions/2-ana_example.com";
        Dictionary<string, string?> Changes(Dictionary<string, string> now, Dictionary<string, string> lasting, bool windows) => Inherited.Changes(n => now.GetValueOrDefault(n), n => lasting.GetValueOrDefault(n), windows);
        Dictionary<string, string> inside = new() { ["CLAUDECODE"] = "1", ["AGENT_TRAY_ID"] = "a1b2c3", ["CLAUDE_CONFIG_DIR"] = Swap, ["PATH"] = "x" };

        var gone = Changes(inside, [], true);
        Assert.Equal(["AGENT_TRAY_ID", "CLAUDECODE", "CLAUDE_CONFIG_DIR"], gone.Keys.Order(StringComparer.Ordinal));
        Assert.All(gone.Values, v => Assert.Null(v));
        Assert.Equal(3, Changes(inside, [], false).Count);

        // What the person set for good comes back, or stays.
        Assert.Equal("D:/claude", Changes(inside, new() { ["CLAUDE_CONFIG_DIR"] = "D:/claude" }, true)["CLAUDE_CONFIG_DIR"]);
        inside["CLAUDE_CONFIG_DIR"] = "D:/claude";
        Assert.DoesNotContain("CLAUDE_CONFIG_DIR", Changes(inside, new() { ["CLAUDE_CONFIG_DIR"] = "D:/claude" }, true).Keys);
        Assert.DoesNotContain("CLAUDE_CONFIG_DIR", Changes(inside, [], false).Keys); // it may come from the shell of the person

        // Not from inside a session: nothing changes.
        Assert.Empty(Changes(new() { ["CLAUDE_CONFIG_DIR"] = "D:/claude" }, [], true));
        Assert.Equal(["CLAUDE_CONFIG_DIR"], Changes(new() { ["CLAUDE_CONFIG_DIR"] = Swap }, [], true).Keys);
    }

    // ---------------------------------------------------------------- the same number twice

    [Fact]
    public void The_file_of_an_earlier_process_with_the_same_number_is_not_read()
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "sessions")).FullName, "4242.json");
        File.WriteAllText(file, """{"sessionId":"of-the-other","name":"other","status":"idle"}""");
        var started = DateTime.UtcNow;
        LiveSession Read(DateTime written)
        {
            File.SetLastWriteTimeUtc(file, written);
            var s = new LiveSession { Pid = 4242, Cli = "claude", Folder = _dir, Args = [], ConfigFolder = _dir, Started = started, SessionId = "its-own" };
            new Terminals(_store).ReadClaude(s);
            return s;
        }
        var old = Read(started.AddHours(-3));
        Assert.Equal(("its-own", false), (old.SessionId, old.Ready)); // not free: nothing is typed there
        Assert.True(Read(started.AddSeconds(5)).Ready);
        Assert.Equal("of-the-other", Read(started.AddSeconds(-20)).SessionId);
    }

    // ---------------------------------------------------------------- several screens with one program

    [Fact]
    public void Several_screens_come_together_and_one_that_was_cut_does_not_count()
    {
        var all = ScreenState.Line(10, "one\ntwo │ ação\n") + ScreenState.Line(20, null) + ScreenState.Line(30, "a long one that was cut");
        var read = ScreenState.Several(all[..^5]);
        Assert.Equal([10, 20], read.Keys.Order());
        Assert.Equal("one\ntwo │ ação\n", read[10]);
        Assert.Equal("", read[20]); // looked at, and nothing could be read
        Assert.Equal(3, ScreenState.Several(all.Replace("\n", "\r\n")).Count);
        Assert.Empty(ScreenState.Several(""));
        Assert.Empty(new Terminals(_store).OnScreens([]));
    }

    [Fact]
    public void A_list_from_before_has_nobody_missing() => Assert.Empty(JsonSerializer.Deserialize("""{"boot":5,"sessions":[{"id":"a1b2c3"}]}""", FileJson.Default.OpenSnapshot)!.Missing);
}
