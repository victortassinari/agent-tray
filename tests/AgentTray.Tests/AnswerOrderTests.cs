using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class AnswerOrderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly Store _store;
    private readonly List<(string Project, string Text, bool Now)> _said = [];
    private readonly List<(int Pid, int Option)> _chosen = [];
    private readonly List<(string Agent, string Project)> _spoke = [];
    private TimeSpan _ago = TimeSpan.FromMinutes(1);
    public AnswerOrderTests() => _store = new(_dir);
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    private const string Account = """
        ────────────────────────────────────────────────────────────
          This session belongs to another account

          Started as    a@example.com
          Logged in as  b@example.com

          ❯ 1. Exit Claude Code
            2. Change login
            3. Copy to b@example.com and continue

          Enter to confirm · Esc to exit
        """;
    private const string Copy = """
        ────────────────────────────────────────────────────────────
          Copy this session to b@example.com?

          Continuing this conversation in a new account shares its
          history with that account.

            1. Continue
          ❯ 2. Go Back

          Enter to confirm · Esc to cancel
        """;

    private static LiveSession Stopped(int pid, long at = 5, bool guessed = false) =>
        new() { Pid = pid, Cli = "claude", Folder = "/code", Name = $"T{pid}", Args = [], Status = "waiting", StatusAt = at, Guessed = guessed, Started = new(2027, 1, 2, 0, 0, 0, DateTimeKind.Utc) };

    private Approvals Make(Func<int, string> screen, bool quiet = false, Func<string, Incoming, bool>? written = null) => new(_store)
    {
        Where = () => new() { Account = "phone", Conversation = "home" }, Grace = TimeSpan.Zero, Screen = l => screen(l.Pid), Look = l => l, Quiet = () => quiet,
        Spoke = (_, _) => { lock (_spoke) return [.. _spoke.Select((s, i) => (s.Agent, s.Project, DateTimeOffset.Now - _ago * (i + 1)))]; }, Written = written ?? ((_, _) => false),
        Send = (project, _, text, now) => { lock (_said) _said.Add((project, text, now)); return Task.FromResult(Handover.Sent); },
        Choose = (l, _, option) => { lock (_chosen) _chosen.Add((l.Pid, option)); return true; },
    };

    private int _n;
    private Incoming Said(string text, string authority = "owner", string conversation = "home", bool quotes = false) => Incoming.Read(JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = $"m{++_n}", ["authority"] = authority, ["conversation"] = conversation, ["account"] = "phone", ["text"] = text, ["for"] = null, ["quoted"] = quotes ? new { id = "x" } : null,
    }))!.Value;
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken); Assert.True(done()); }
    private string IdOf(int i) { lock (_said) return _said[i].Project.Split(' ')[^1]; }
    private int Count { get { lock (_said) return _said.Count; } }

    [Fact]
    public async Task The_question_of_another_account_says_from_which_to_which()
    {
        var copies = new Copies(_store) { Facts = _ => new(["a@example.com"], "b@example.com") };
        var a = new Approvals(_store)
        {
            Where = () => new() { Account = "phone", Conversation = "home" }, Grace = TimeSpan.Zero, Screen = l => l.Pid == 1 ? Account : Copy, Look = l => l, Copying = (l, c) => copies.About(l, c),
            Send = (project, _, text, now) => { lock (_said) _said.Add((project, text, now)); return Task.FromResult(Handover.Sent); },
        };
        await a.Watch([Stopped(1), Stopped(2)]);
        Assert.Equal(2, Count);
        Assert.Contains("From the account a@example.com to the account b@example.com.", _said[0].Text);
        // The second step does not show where it comes from.
        Assert.Contains("From the account a@example.com to the account b@example.com.", _said[1].Text);
    }

    [Fact]
    public async Task A_number_right_after_a_question_is_for_it_and_not_for_the_agent()
    {
        var a = Make(_ => Account);
        await a.Watch([Stopped(1)]);
        _spoke.AddRange([("Agent Tray", "pedido " + IdOf(0)), ("Helper", "home")]);
        Assert.True(a.Take(Said("3")));
        await Until(() => Count == 2);
        Assert.Equal([(1, 3)], _chosen);
    }

    [Fact]
    public async Task What_Agent_Tray_says_of_an_answer_is_not_in_the_way()
    {
        var a = Make(_ => Account);
        await a.Watch([Stopped(1)]);
        _spoke.AddRange([("Agent Tray", "aprovacoes"), ("Agent Tray", "request " + IdOf(0))]);
        Assert.True(a.Take(Said("3")));
        await Until(() => Count == 2);
        Assert.Equal([(1, 3)], _chosen);
    }

    [Fact]
    public async Task With_two_questions_that_it_fits_nothing_is_chosen_and_the_owner_is_asked_which()
    {
        var a = Make(_ => Account);
        await a.Watch([Stopped(1), Stopped(2)]);
        _spoke.AddRange([("Agent Tray", "pedido " + IdOf(1)), ("Agent Tray", "pedido " + IdOf(0))]);
        Assert.True(a.Take(Said("3")));
        await Until(() => Count == 3);
        Assert.Empty(_chosen);
        Assert.Contains($"*{IdOf(0)} 3*: T1", _said[2].Text);
        Assert.Contains($"*{IdOf(1)} 3*: T2", _said[2].Text);
        Assert.Equal(2, a.Open.Count);
    }

    [Fact]
    public async Task The_one_that_has_that_option_and_came_last_is_the_one()
    {
        var a = Make(pid => pid == 1 ? Copy : Account);
        await a.Watch([Stopped(1), Stopped(2)]);
        _spoke.AddRange([("Agent Tray", "pedido " + IdOf(1)), ("Agent Tray", "pedido " + IdOf(0))]);
        Assert.True(a.Take(Said("3")));
        await Until(() => Count == 3);
        Assert.Equal([(2, 3)], _chosen);
    }

    [Fact]
    public async Task One_that_did_not_reach_the_phone_yet_is_not_counted()
    {
        var a = Make(_ => Account);
        await a.Watch([Stopped(1), Stopped(2)]);
        _spoke.Add(("Agent Tray", "pedido " + IdOf(0))); // the other one is in the queue
        Assert.True(a.Take(Said("3")));
        await Until(() => Count == 3);
        Assert.Equal([(1, 3)], _chosen);
    }

    [Fact]
    public async Task What_is_not_for_a_question_still_goes_to_the_agent()
    {
        var a = Make(_ => Account);
        await a.Watch([Stopped(1)]);
        Assert.False(a.Take(Said("3"))); // nobody knows who spoke
        _spoke.AddRange([("Helper", "home"), ("Agent Tray", "pedido " + IdOf(0))]);
        Assert.False(a.Take(Said("3"))); // the agent spoke last
        _spoke.RemoveAt(0);
        Assert.False(a.Take(Said("3", authority: "execute")));
        Assert.False(a.Take(Said("3", quotes: true)));
        Assert.False(a.Take(Said("3", conversation: "other")));
        Assert.False(a.Take(Said("3 apples")));
        Assert.False(a.Take(Said("sim")));
        Assert.Empty(_chosen);
        Assert.Equal(1, Count);
    }

    [Fact]
    public async Task A_number_that_is_not_an_option_is_said_to_be_so()
    {
        var a = Make(_ => Copy);
        await a.Watch([Stopped(1)]);
        _spoke.Add(("Agent Tray", "pedido " + IdOf(0)));
        Assert.True(a.Take(Said("3")));
        await Until(() => Count == 2);
        Assert.Empty(_chosen);
        Assert.Contains(IdOf(0), _said[1].Text);
    }

    [Fact]
    public async Task A_number_after_what_a_terminal_asked_in_writing_goes_to_it()
    {
        var given = new List<string>();
        var a = Make(_ => Account, written: (id, _) => { given.Add(id); return id == "bcd2"; });
        _spoke.Add(("Agent Tray", "pedido bcd2"));
        Assert.True(a.Take(Said("1")));
        Assert.Equal(["bcd2"], given);
        _spoke[0] = ("Agent Tray", "pedido bcd3");
        Assert.False(a.Take(Said("1")));
        await Task.CompletedTask;
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_question_goes_ahead_but_not_in_the_quiet_hours(bool quiet)
    {
        await Make(_ => Account, quiet).Watch([Stopped(1)]);
        Assert.Equal(!quiet, _said[0].Now);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_same_question_is_not_sent_again_after_a_restart(bool guessed)
    {
        await Make(_ => Account).Watch([Stopped(1, 5, guessed)]);
        var id = IdOf(0);
        var after = Make(_ => Account);
        await after.Watch([Stopped(1, guessed ? 9 : 5, guessed)]);
        await after.Watch([Stopped(1, guessed ? 9 : 5, guessed)]);
        Assert.Equal(1, Count);
        Assert.True(after.Take(Said($"{id} 3")));
        await Until(() => _chosen.Count == 1);
        Assert.Equal([(1, 3)], _chosen);
    }

    [Fact]
    public async Task Another_question_after_a_restart_is_sent_and_the_old_name_answers_nothing()
    {
        await Make(_ => Account).Watch([Stopped(1)]);
        var after = Make(_ => Copy);
        await after.Watch([Stopped(1)]);
        Assert.Equal(2, Count);
        Assert.NotEqual(IdOf(0), IdOf(1));
        Assert.True(after.Take(Said($"{IdOf(0)} 1")));
        await Until(() => Count == 3);
        Assert.Empty(_chosen);
    }

    [Fact]
    public async Task The_same_command_that_stopped_at_another_time_is_asked_again()
    {
        const string command = " Bash command\n\n   rm -r build\n   Remove it\n\n Do you want to proceed?\n ❯ 1. Yes\n   2. No\n\n Esc to cancel · Tab to amend";
        await Make(_ => command).Watch([Stopped(1)]);
        Assert.Equal(1, Count);
        await Make(_ => command).Watch([Stopped(1, 6)]);
        Assert.Equal(2, Count);
        await Make(_ => command).Watch([Stopped(1, 7, true)]);
        Assert.Equal(3, Count);
        await Make(_ => command).Watch([Stopped(1, 7)]);
        Assert.Equal(3, Count);
    }

    [Fact]
    public async Task The_two_steps_of_going_to_another_account_are_explained()
    {
        var screen = Account;
        var a = Make(_ => screen);
        await a.Watch([Stopped(1)]);
        Assert.Contains("one more question comes", _said[0].Text);
        Assert.Contains("*3*, if both accounts are yours", _said[0].Text);
        screen = Copy;
        await a.Watch([Stopped(1, 6)]);
        Assert.Contains("second and last step", _said[1].Text);
        Assert.Contains("*2*. Goes back", _said[1].Text);
    }

    [Fact]
    public void Who_spoke_last_is_known_from_when_each_message_left()
    {
        var receipts = Directory.CreateDirectory(Path.Combine(_dir, "receipts")).FullName;
        void Put(long asked, long left, string agent, string project, string? to = "home", string state = "sent") =>
            File.WriteAllText(Path.Combine(receipts, $"{asked}-0123abcd.json"), JsonSerializer.Serialize(new { agent, project, to, state, triedAt = left }));
        const long t = 1_798_906_000_000;
        Put(t, t + 90_000, "Agent Tray", "pedido bcd2"); // it waited in the queue
        Put(t + 1000, t + 20_000, "Helper", "home");
        Put(t + 2000, t + 200_000, "Agent Tray", "pedido bcd3"); // after the answer
        Put(t + 3000, t + 30_000, "Other", "x", "elsewhere");
        Put(t + 4000, t + 95_000, "Helper", "home", state: "failed"); // it may be there
        Put(t + 4200, t + 97_000, "Helper", "home", state: "queued");
        File.WriteAllText(Path.Combine(receipts, $"{t + 5000}-0123abcd.json"), "{");
        Put(t + 4500, t + 96_000, "Agent Tray", "pedido bcd4", state: "failed"); // nobody saw it
        Assert.Equal([("Helper", "home", 95), ("Agent Tray", "pedido bcd2", 90), ("Helper", "home", 20)],
            CourierSaid.Before(_dir, "home", DateTimeOffset.FromUnixTimeMilliseconds(t + 100_000)).Select(s => (s.Agent, s.Project, (int)((s.At.ToUnixTimeMilliseconds() - t) / 1000))));
        Assert.Empty(CourierSaid.Before(Path.Combine(_dir, "none"), "home", DateTimeOffset.Now));
    }

    [Theory]
    [InlineData("{}", 23, true), InlineData("{}", 12, false), InlineData("{\"quietHours\": null}", 23, false)]
    [InlineData("{\"quietHours\": {\"start\": \"12:00\", \"end\": \"13:00\"}}", 12, true), InlineData("{\"quietHours\": {\"start\": \"12:00\", \"end\": \"13:00\"}}", 23, false), InlineData("[", 12, true)]
    public void The_quiet_hours_are_those_of_the_courier(string config, int hour, bool quiet)
    {
        File.WriteAllText(Path.Combine(_dir, "config.json"), config);
        Assert.Equal(quiet, CourierSaid.Quiet(_dir, TimeSpan.FromHours(hour)));
    }

    [Fact]
    public async Task The_same_answer_by_another_listener_does_not_go_to_the_agent()
    {
        var a = Make(_ => Account);
        await a.Watch([Stopped(1)]);
        _spoke.Add(("Agent Tray", "pedido " + IdOf(0)));
        var m = Said("3");
        Assert.True(a.Take(m));
        await Until(() => Count == 2);
        Assert.True(a.Take(m));
        Assert.Equal([(1, 3)], _chosen);
    }

    [Fact]
    public async Task A_question_that_crossed_with_the_answer_of_another_is_not_answered_by_it()
    {
        var a = Make(_ => Account);
        await a.Watch([Stopped(1)]);
        _ago = TimeSpan.FromSeconds(1);
        _spoke.AddRange([("Agent Tray", "pedido " + IdOf(0)), ("Agent Tray", "pedido bcd2")]); // the second one is closed
        Assert.True(a.Take(Said("3")));
        await Until(() => Count == 2);
        Assert.Empty(_chosen);
        Assert.Contains($"*{IdOf(0)} 3*", _said[1].Text);
    }

    [Fact]
    public async Task A_notice_that_is_not_about_an_approval_counts_as_said()
    {
        var a = Make(_ => Account);
        await a.Watch([Stopped(1)]);
        _spoke.AddRange([("Agent Tray", "terminal"), ("Agent Tray", "pedido " + IdOf(0))]);
        Assert.False(a.Take(Said("3")));
    }

    [Theory, InlineData("{0} 3", false), InlineData("3", false), InlineData("3", true)]
    public async Task An_answer_that_comes_before_the_terminal_is_looked_at_waits_for_it(string text, bool quotes)
    {
        await Make(_ => Account).Watch([Stopped(1)]);
        _spoke.Add(("Agent Tray", "pedido " + IdOf(0)));
        var after = Make(_ => Account);
        after.Load();
        var m = Said(string.Format(text, IdOf(0)), quotes: quotes);
        Assert.True(after.Take(quotes ? m with { For = "Agent Tray", Project = "pedido " + IdOf(0) } : m));
        Assert.Empty(_chosen);
        await after.Watch([Stopped(1)]);
        await Until(() => Count == 2);
        Assert.Equal([(1, 3)], _chosen);
    }

    [Fact]
    public async Task One_that_moved_to_another_conversation_is_told_there()
    {
        var place = "home";
        Approvals In() => new(_store) { Where = () => new() { Account = "phone", Conversation = place }, Grace = TimeSpan.Zero, Screen = _ => Account, Look = l => l,
            Send = (project, _, text, now) => { lock (_said) _said.Add((project, text, now)); return Task.FromResult(Handover.Sent); } };
        var a = In();
        await a.Watch([Stopped(1)]);
        place = "other";
        await a.Watch([Stopped(1)]);
        await In().Watch([Stopped(1)]);
        Assert.Equal(2, Count);
    }

    [Theory, InlineData("[null]"), InlineData("[{\"id\": null}]"), InlineData("[{\"id\": \"bcd2\", \"options\": null}]"), InlineData("nothing")]
    public async Task A_record_that_is_not_right_stops_nothing(string text)
    {
        File.WriteAllText(Path.Combine(_dir, "asked.json"), text);
        await Make(_ => Account).Watch([Stopped(1)]);
        Assert.Equal(1, Count);
    }

    [Fact]
    public async Task What_was_asked_in_writing_takes_one_number_alone()
    {
        var typed = new List<string>();
        var w = new InWriting(_store) { Where = () => new() { Account = "phone", Conversation = "home" }, Name = () => "bcd2", Send = (_, _) => Task.FromResult(Handover.Sent), Deliver = (_, m) => typed.Add(m.Text) };
        await w.Ask("abc123", "Shop", "1 or 2?");
        Assert.True(w.Waits("bcd2"));
        Assert.True(w.Take(Said("1") with { For = "Agent Tray", Project = "question bcd2" }));
        Assert.False(w.Waits("bcd2"));
        Assert.Single(typed);
        Assert.True(w.Take(Said("bcd2 and also this")));
        Assert.Equal(2, typed.Count);
    }
}
