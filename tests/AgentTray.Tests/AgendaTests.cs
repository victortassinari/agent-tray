using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>What agents do by themselves at a time of the day, the summary, and the limit of tokens of a day.</summary>
public sealed class AgendaTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public AgendaTests() { _store = new(Path.Combine(_dir, "data")); Texts.Use("en"); }
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    private static readonly DateTime Monday = new(2027, 1, 4, 7, 0, 0);
    private readonly List<(string Agent, QueuedMessage Message)> _given = [];
    private readonly List<string> _sent = [];
    private string? _cannot, _place = "home";
    private string _summary = "";
    private bool _off;
    private Agenda New() => new(_store)
    {
        Ask = (a, m) => { if (_cannot is null) _given.Add((a, m)); return _cannot; }, Place = () => _place, SummaryAt = () => _summary, NameOf = id => id.ToUpperInvariant(),
        Send = text => { if (_off) throw new InvalidOperationException("off"); _sent.Add(text); return Task.CompletedTask; },
    };

    [Theory, InlineData("8:05", "08:05"), InlineData("08h05", "08:05"), InlineData("24:00", null), InlineData("8", null), InlineData("tomorrow", null)]
    public void A_time(string text, string? time) => Assert.Equal(time, Agenda.Time(text));

    [Theory, InlineData("daily", "0123456"), InlineData("todos", "0123456"), InlineData("weekdays", "12345"), InlineData("úteis", "12345"), InlineData("mon,wed,fri", "135"), InlineData("sáb,dom", "06"),
     InlineData("review", null), InlineData("", null)]
    public void The_days(string text, string? days) => Assert.Equal(days, Agenda.DaysOf(text) is { } d ? string.Concat(d) : null);

    [Fact]
    public async Task It_runs_once_at_its_time_on_its_days()
    {
        var a = New();
        var t = a.Add("shop", "8:00", "weekdays", "Sum up the open requests", null, Monday);
        await a.Tick(Monday.AddMinutes(59));
        Assert.Empty(_given);
        await a.Tick(Monday.AddMinutes(60));
        await a.Tick(Monday.AddMinutes(61));
        await New().Tick(Monday.AddMinutes(62)); // and after a restart
        var (agent, m) = Assert.Single(_given);
        Assert.Equal(("shop", "home", true, "schedule/" + t.Id), (agent, m.To, m.Reply, m.From));
        Assert.Contains("Sum up the open requests", m.Text);
        Assert.DoesNotContain("late", m.Text);
        await New().Tick(Monday.AddDays(1).AddHours(2));
        Assert.Contains("It is late", _given[1].Message.Text);
        Assert.NotEqual(m.Id, _given[1].Message.Id);
        _given.Clear();
        for (var day = 5; day < 7; day++) await New().Tick(Monday.AddDays(day).AddHours(1)); // Saturday and Sunday
        Assert.Empty(_given);
    }

    [Fact]
    public async Task What_the_computer_missed_is_left_out_and_told()
    {
        var a = New();
        a.Add("shop", "08:00", "daily", "work", null, Monday);
        await a.Tick(Monday.AddHours(9));
        Assert.Empty(_given);
        _summary = "19:00";
        await a.Tick(Monday.AddHours(9.1)); // chosen now, for today at 19:00
        Assert.Empty(_sent);
        _off = true;
        await a.Tick(Monday.AddHours(12));
        _off = false;
        await a.Tick(Monday.AddHours(12).AddMinutes(1)); // it waits before trying again
        Assert.Empty(_sent);
        await a.Tick(Monday.AddHours(12).AddMinutes(6));
        await a.Tick(Monday.AddHours(12).AddMinutes(12));
        Assert.Contains("SHOP, 04/01 08:00: the computer was off", Assert.Single(_sent));
        _cannot = "the agent is turned off";
        await a.Tick(Monday.AddDays(1).AddHours(1));
        await a.Tick(Monday.AddDays(1).AddHours(12));
        Assert.Contains("turned off", _sent[1]);
        Assert.DoesNotContain("04/01", _sent[1]);
    }

    [Fact]
    public async Task An_agent_that_is_not_there_for_a_moment_is_tried_again()
    {
        var ready = false;
        Agenda Make() => new(_store) { Ask = (a, m) => { _given.Add((a, m)); return null; }, Place = () => "home", NameOf = id => id, Ready = _ => ready };
        var a = Make();
        a.Add("shop", "08:00", "daily", "work", null, Monday);
        await a.Tick(Monday.AddMinutes(60));
        Assert.Empty(_given);
        ready = true;
        await a.Tick(Monday.AddMinutes(75));
        Assert.Contains("It is late: it was for 08:00.", Assert.Single(_given).Message.Text);
        ready = false;
        await a.Tick(Monday.AddDays(1).AddHours(5));
        Assert.Contains("was not found", Store.Read(_store.PathOf("agenda.json"), FileJson.Default.AgendaState).Missed.Single());
    }

    [Fact]
    public async Task Each_day_that_the_computer_was_off_is_told()
    {
        var a = New();
        a.Add("shop", "08:00", "weekdays", "work", null, Monday.AddDays(-3)); // Friday
        for (var i = 0; i < 12; i++) await a.Tick(Monday.AddSeconds(i)); // Monday, 7:00
        Assert.Contains("SHOP, 01/01 08:00", Assert.Single(Store.Read(_store.PathOf("agenda.json"), FileJson.Default.AgendaState).Missed));
        await a.Tick(Monday.AddHours(1));
        Assert.Single(_given);
    }

    [Fact]
    public void Near_midnight_the_day_before_still_counts()
    {
        var made = Monday.AddDays(-3);
        Assert.Equal(new DateTime(2027, 1, 3, 23, 50, 0), Agenda.Due("23:50", [0], made, null, new(2027, 1, 4, 0, 10, 0)));
        Assert.Null(Agenda.Due("23:50", [0], made, new DateOnly(2027, 1, 3), new(2027, 1, 4, 0, 10, 0)));
        Assert.Equal(Monday.AddHours(1), Agenda.Due("08:00", [1], made, new DateOnly(2027, 3, 1), Monday.AddHours(2))); // the clock was ahead when it ran
        Assert.Null(Agenda.Due("06:00", [1], Monday, null, Monday)); // made after that time
    }

    [Fact]
    public void What_cannot_work_is_refused()
    {
        var a = New();
        Assert.Throws<ArgumentException>(() => a.Add("shop", "soon", "daily", "x", null, Monday));
        Assert.Throws<ArgumentException>(() => a.Add("shop", "08:00", "some", "x", null, Monday));
        Assert.Throws<ArgumentException>(() => a.Add("shop", "08:00", "daily", " ", null, Monday));
        _place = null;
        Assert.Throws<ArgumentException>(() => a.Add("shop", "08:00", "daily", "x", null, Monday));
        var t = a.Add("shop", "08:00", "daily", "x", "team", Monday);
        Assert.Contains("→ team", New().Listed());
        a.Remove(t.Id);
        Assert.Empty(New().Items);
        Assert.Throws<ArgumentException>(() => a.Remove(t.Id));
    }

    [Fact]
    public void The_summary_counts_how_each_request_ended_and_is_silent_on_an_empty_day()
    {
        foreach (var (id, what) in new[] { ("1", "received"), ("1", "failed"), ("1", "answered"), ("2", "answered"), ("3", "failed"), ("4", "queued") }) _store.Trail.Put(id, "phone/team", what, "shop");
        var steps = _store.Trail.Since(DateTimeOffset.Now.AddHours(-1));
        Assert.Empty(_store.Trail.Since(DateTimeOffset.Now.AddHours(1)));
        var text = New().Summary(steps, [], 2, [("Shop", 1_234_567), ("Site", 0)])!;
        Assert.StartsWith("📊 *Summary*: 2 requests done, 1 failed, 2 wait for you.", text);
        Assert.Contains("SHOP: 1 failed", text);
        Assert.Contains("Shop 1.2 M", text);
        Assert.DoesNotContain("Site", text);
        Assert.Null(New().Summary([], [], 0, [("Shop", 500)]));
    }

    // ---------------------------------------------------------------- the agent

    private Agent Make(Func<string, Task<string>> run, int limit = 0) => new(_store, Agent.Create(_dir, new() { Name = "Shop", DailyTokens = limit })) { Pretend = run };
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10); Assert.True(done()); }
    private void Spend(long tokens)
    {
        Directory.CreateDirectory(_store.PathOf("agents", "shop"));
        File.WriteAllText(_store.PathOf("agents", "shop", "state.json"), JsonSerializer.Serialize(new AgentState { Day = DateOnly.FromDateTime(DateTime.Now), Tokens = tokens }, FileJson.Default.AgentState));
    }

    [Fact]
    public async Task The_answer_of_a_scheduled_task_goes_out_by_itself_and_marks_no_message()
    {
        var (marked, sent) = (new List<string>(), new List<(string? To, string Text)>());
        var a = Make(_ => Task.FromResult("all is well"));
        a.Mark = (_, ids) => { lock (marked) marked.AddRange(ids); };
        a.Reply = (m, text, _) => { lock (sent) sent.Add((m.To, text)); return Task.FromResult(true); };
        a.ReceivedAfter = () => TimeSpan.FromMilliseconds(1);
        a.Ask(new() { Id = "schedule-1", From = "schedule/1", To = "home", Reply = true, At = DateTimeOffset.Now.AddHours(-1), Text = "work" });
        a.Overdue(DateTimeOffset.Now);
        await Until(() => sent.Count > 0);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal([("home", "all is well")], sent);
        Assert.Empty(marked);
        Assert.False(a.Ask(new() { Id = "schedule-1", Text = "again" }));
    }

    [Theory, InlineData(null, "done"), InlineData("no", "⚠️ I reached my limit of today, about 1 k tokens, and did not do this.")]
    public async Task Over_the_limit_the_owner_decides(string? no, string answer)
    {
        Spend(1200);
        var (asked, sent) = (new List<string>(), new List<string>());
        var a = Make(_ => Task.FromResult("done"), 1000);
        a.Reply = (_, text, _) => { lock (sent) sent.Add(text); return Task.FromResult(true); };
        a.Approve = (what, _, _) => { asked.Add(what); return Task.FromResult(no); };
        Assert.Equal(120, a.Used);
        a.Ask(new() { Id = "1", From = "phone/team", Reply = true, At = DateTimeOffset.Now, Text = "one" });
        await Until(() => sent.Count == 1);
        a.Ask(new() { Id = "2", From = "phone/team", Reply = true, At = DateTimeOffset.Now, Text = "two" });
        await Until(() => sent.Count == 2);
        Assert.Contains("limit of today", Assert.Single(asked)); // and not again for each message
        Assert.All(sent, s => Assert.Equal(answer, s));
    }

    [Fact]
    public async Task Stopped_while_it_waits_for_the_owner_it_asks_no_more()
    {
        Spend(1200);
        var a = Make(_ => { Assert.Fail("it ran"); return Task.FromResult(""); }, 1000);
        var (asked, cancelled) = (false, false);
        a.Approve = async (_, _, end) => { asked = true; try { await Task.Delay(Timeout.Infinite, end); } catch (OperationCanceledException) { cancelled = true; } return "no"; };
        a.Ask(new() { Id = "1", Text = "one", At = DateTimeOffset.Now });
        await Until(() => asked);
        Assert.True(a.Stop());
        await Until(() => cancelled);
    }

    [Fact]
    public async Task A_run_that_is_open_ends_when_another_conversation_reached_the_limit_and_one_yes_is_enough()
    {
        var (asked, said) = (new List<string>(), new List<string>());
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Shop", DailyTokens = 1000 }))
        {
            Fake = (prompt, _) => new("pwsh", ["-NoProfile", "-File", Path.Combine(AppContext.BaseDirectory, "fixtures", "fake-claude.ps1")], Cli.Line(prompt)) { Streams = true },
            Reply = (m, text, _) => { lock (said) said.Add($"{m.Id} {text}"); return Task.FromResult(true); },
            Approve = (what, _, _) => { asked.Add(what); return Task.FromResult<string?>(null); },
        };
        QueuedMessage From(string who, string id, string text) => new() { Id = id, Text = text, From = who, Reply = true, At = DateTimeOffset.Now };
        async Task Slowly(Func<bool> done) { for (var i = 0; i < 1500 && !done(); i++) await Task.Delay(20, TestContext.Current.CancellationToken); Assert.True(done()); }
        a.Ask(From("phone/team", "1", "three seconds"));
        await Slowly(() => a.Doing == "Bash");
        a.Ask(From("phone/ana", "2", "spend"));
        await Slowly(() => a.Tokens >= 5000);
        // Its program takes a moment to end, and until then a new run is told that the agent also works on something else.
        await Slowly(() => { lock (said) return said.Contains("2 spent") && a.Runs.All(r => r.For.From != "phone/ana"); });
        a.Ask(From("phone/team", "3", "hello"));
        await Slowly(() => said.Count == 3 && !a.Working);
        Assert.Contains("1 rested", said);
        Assert.Equal("3 answer to hello", said[2]);
        a.Ask(From("phone/team", "4", "bye"));
        await Slowly(() => said.Count == 4 && !a.Working);
        Assert.Single(asked); // five times over the limit, and one yes gives room from there
    }

    [Fact]
    public async Task What_was_stopped_behind_another_request_does_not_run_after_the_yes()
    {
        Spend(1200);
        var ran = new List<string>();
        var yes = new TaskCompletionSource<string?>();
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Shop", DailyTokens = 1000 }))
        {
            Pretend = p => { lock (ran) ran.Add(p); return Task.FromResult("done"); }, Reply = (_, _, _) => Task.FromResult(true), Approve = (_, _, _) => yes.Task,
        };
        a.Ask(new() { Id = "1", From = "phone/team", Reply = true, At = DateTimeOffset.Now, Text = "one" });
        await Task.Delay(50, TestContext.Current.CancellationToken);
        a.Ask(new() { Id = "2", From = "phone/ana", Reply = true, At = DateTimeOffset.Now, Text = "two" });
        await Task.Delay(50, TestContext.Current.CancellationToken);
        a.Stop("phone/ana", "phone/ana");
        yes.SetResult(null);
        await Until(() => ran.Count > 0 && a.Queued == 0);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Contains("one", Assert.Single(ran));
        // And the conversation that was stopped goes on as before.
        a.Ask(new() { Id = "3", From = "phone/ana", Reply = true, At = DateTimeOffset.Now, Text = "three" });
        await Until(() => ran.Count == 2 && a.Queued == 0);
        Assert.Contains("three", ran[1]);
    }

    [Fact]
    public async Task Without_a_limit_or_without_anyone_to_ask()
    {
        Spend(5_000_000);
        var sent = new List<string>();
        var free = Make(_ => Task.FromResult("done"));
        free.Reply = (_, text, _) => { sent.Add(text); return Task.FromResult(true); };
        Assert.Null(free.Used);
        free.Ask(new() { Id = "1", From = "phone/team", Reply = true, At = DateTimeOffset.Now, Text = "one" });
        await Until(() => sent.Count == 1);
        Assert.Equal("done", sent[0]);
    }

    [Fact]
    public void An_agent_does_not_raise_its_own_limit()
    {
        AgentConfig With(int limit) => new() { Name = "Shop", DailyTokens = limit };
        foreach (var more in new[] { 0, 2000 })
        {
            var (c, wider) = Grants.Weigh(With(more), With(1000));
            Assert.Equal(1000, c.DailyTokens);
            Assert.Contains("dailyTokens", Assert.Single(wider));
        }
        Assert.Empty(Grants.Weigh(With(500), With(1000)).Wider);
        Assert.Empty(Grants.Weigh(With(500), With(0)).Wider);
    }

    [Fact]
    public async Task The_owner_schedules_from_the_phone_and_from_the_computer()
    {
        Agent.Create(_dir, new() { Name = "Daily reports" });
        Agent.Create(_dir, new() { Name = "Desk", Cli = "claude", Service = new() { Enabled = true } });
        using var hub = new Hub(_store);
        async Task<Response> Do(Request r) => await hub.Handle(r);
        Assert.True((await Do(new() { Command = "settings", Settings = new() { AgentsFolder = _dir } })).Ok);
        Assert.Throws<ArgumentException>(() => hub.OrderSchedule("reports 08:00 weekdays Sum up")); // nowhere to answer
        hub.Settings.Approvals = new() { Account = "phone", Conversation = "home" };
        Assert.Contains("on weekdays at 08:00. Sum up the open requests", hub.OrderSchedule("reports 8:00 uteis Sum up the open requests"));
        Assert.Contains("every day at 09:30. see the site now", hub.OrderSchedule("daily-reports 09:30 see the site now"));
        Assert.Throws<ArgumentException>(() => hub.OrderSchedule("nobody 08:00 daily x"));
        Assert.Throws<ArgumentException>(() => hub.OrderSchedule("desk 08:00 daily x"));
        Assert.Throws<ArgumentException>(() => hub.OrderSchedule("reports tomorrow x"));
        Assert.Contains("only answers", (await Do(new() { Command = "schedule", Text = "daily", Schedule = new() { Agent = "desk", At = "08:00", Text = "x" } })).Error);
        Assert.Matches("Only the owner|only talks", (await Do(new() { Command = "schedule", Text = "daily", FromAgent = "desk-helper", Schedule = new() { Agent = "daily-reports", At = "08:00", Text = "x" } })).Error);
        var all = (await Do(new() { Command = "scheduled" })).Scheduled!;
        Assert.Equal(2, all.Count);
        Assert.False((await Do(new() { Command = "unschedule", Id = all[0].Id, FromAgent = "daily-reports" })).Ok);
        Assert.Contains("Taken away", hub.OrderSchedule("remove " + all[0].Id));
        Assert.True((await Do(new() { Command = "unschedule", Id = all[1].Id })).Ok);
        Assert.StartsWith("Nothing is scheduled", hub.OrderSchedule(""));
        Assert.Contains("19:00", hub.OrderSummary("19h00"));
        Assert.Equal("19:00", Store.Read(_store.PathOf("settings.json"), FileJson.Default.Settings).SummaryAt);
        Assert.Contains("Nothing happened", hub.OrderSummary(""));
        hub.OrderSummary("off");
        Assert.Equal("", hub.Settings.SummaryAt);
        Assert.Throws<ArgumentException>(() => hub.OrderSummary("late"));
    }
}
