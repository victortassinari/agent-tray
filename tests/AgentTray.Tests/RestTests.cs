using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>Terminals that hibernate, what is left to do in each one, and files that a power cut broke.</summary>
public sealed class RestTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public RestTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose() => Directory.Delete(_dir, true);

    private static LiveSession Live(int pid = 1) => new() { Pid = pid, Cli = "claude", Folder = "/", Args = [], SessionId = "01a2c46b-5382-72d2-9a53-9458ed55a0f1", Ready = true };

    // ---------------------------------------------------------------- hibernation

    private sealed class Scene
    {
        public string? Why; public string Print = "a"; public bool Expects, Closes = true; public TimeSpan After = TimeSpan.FromMilliseconds(1); public LiveSession Now = Live();
        public Action? OnHold; public readonly List<string> Did = [];
        public Hibernation Make(Store store) => new(store)
        {
            Open = () => new() { ["a1b2c3"] = Now }, After = () => After, Look = (_, _) => (Why, Print), Expects = _ => Expects, Breath = TimeSpan.Zero,
            Hold = (_, on) => { Did.Add(on ? "hold" : "free"); if (on) OnHold?.Invoke(); }, Close = (_, _) => { Did.Add("close"); return Task.FromResult(Closes); },
        };
    }

    private static async Task Rounds(Hibernation h, int n = 2) { for (var i = 0; i < n; i++) { await h.Round(); await Task.Delay(20, TestContext.Current.CancellationToken); } }

    [Fact]
    public async Task Hibernates_only_after_the_time_without_use()
    {
        var s = new Scene { After = TimeSpan.FromMinutes(30) };
        await Rounds(s.Make(_store), 3);
        Assert.Empty(s.Did);
        s.After = TimeSpan.Zero; // turned off
        await Rounds(s.Make(_store), 3);
        Assert.Empty(s.Did);
        s.After = TimeSpan.FromMilliseconds(1);
        await Rounds(s.Make(_store));
        Assert.Equal(["hold", "close", "free"], s.Did);
    }

    [Fact]
    public async Task Whatever_goes_on_there_keeps_it_open_and_the_time_starts_again()
    {
        var s = new Scene { Why = "something runs in the background" };
        var h = s.Make(_store);
        await Rounds(h, 3);
        Assert.Empty(s.Did);
        Assert.Single(File.ReadAllLines(_store.PathOf("agent-tray.log"))); // said once
        (s.Why, s.Expects) = (null, true);
        await Rounds(h, 3);
        Assert.Empty(s.Did);
        s.Expects = false;
        for (var i = 0; i < 4; i++) { s.Print = "p" + i; await Rounds(h, 1); } // used between the looks
        Assert.Empty(s.Did);
        s.Now = Live(2); // opened again
        await Rounds(h, 1);
        Assert.Empty(s.Did);
        await Rounds(h, 1);
        Assert.Contains("close", s.Did);
    }

    [Fact]
    public async Task What_arrives_at_the_last_moment_stops_it()
    {
        var s = new Scene();
        s.OnHold = () => s.Expects = true;
        await Rounds(s.Make(_store));
        Assert.Equal(["hold", "free"], s.Did);
        s = new Scene();
        s.OnHold = () => s.Why = "there is something typed and not sent";
        await Rounds(s.Make(_store));
        Assert.Equal(["hold", "free"], s.Did);
        s = new Scene();
        s.OnHold = () => s.Print = "b";
        await Rounds(s.Make(_store));
        Assert.Equal(["hold", "free"], s.Did);
    }

    [Theory] // from the real programs
    [InlineData("claude", 2, "────", "❯ ", true)]
    [InlineData("claude", 2, "────", "❯ run the tests", true)] // a suggestion: the cursor stays at the start
    [InlineData("claude", 14, "────", "❯ rascunho meu", false)]
    [InlineData("claude", 5, "❯ first line", "  sec", false)]
    [InlineData("claude", 2, "────", "! ls", false)]
    [InlineData("codex", 2, "", "› Ask Codex to do anything", true)]
    [InlineData("codex", 14, "", "› rascunho meu", false)]
    [InlineData("opencode", 5, "  ┃", "  ┃", true)]
    [InlineData("opencode", 17, "  ┃", "  ┃  rascunho meu", false)]
    [InlineData("opencode", 5, "  ┃  rascunho meu", "  ┃", false)] // a second line
    [InlineData("qwen", 4, "────", "  >   Digite sua mensagem", true)]
    [InlineData("qwen", 4, "────", "  *   Digite sua mensagem", true)]
    [InlineData("qwen", 16, "────", "  * rascunho meu", false)]
    [InlineData("grok", 6, "  ╭──", "  │ ❯             │", true)]
    [InlineData("grok", 18, "  ╭──", "  │ ❯ rascunho meu│", false)]
    [InlineData("agy", 2, "", "> ", false)]
    public void Knows_whether_something_was_typed_and_not_sent(string cli, int column, string above, string line, bool empty) => Assert.Equal(empty, ScreenState.Empty(cli, column, above, line));

    [Theory] // from the real programs
    [InlineData("codex", "  1 background terminal running · /ps to view · /stop to close\n\n› Ask\n\n  GPT low", true)]
    [InlineData("codex", "› Ask\n\n  GPT low", false)]
    [InlineData("opencode", "  ┃\n  ╹▀▀▀\n  …/opencode:master  ↓  1 shell · 33.5K (3%) · $0.01", true)]
    [InlineData("opencode", "  I left 1 shell there\n  ┃\n  ┃\n  ╹▀▀▀\n  ~/code  33.5K (3%)", false)]
    [InlineData("qwen", "  * \n  ───\n  ➜ qwen ·  auto\n   · 1 shell ·  4 MCPs offline\n   16.3% usado", true)]
    [InlineData("qwen", "  * \n  ───\n  ➜ qwen ·  auto\n   · 4 MCPs offline", false)]
    [InlineData("grok", "    ▾ Tasks 1\n    ⁙ Run   Ping localhost    41s\n  ╭──╮\n  │ ❯  │\n  ╰──╯", true)]
    [InlineData("grok", "  ╭──╮\n  │ ❯  │\n  ╰──╯", false)]
    public void Knows_whether_a_command_was_left_running(string cli, string screen, bool expected) => Assert.Equal(expected, ScreenState.Background(cli, screen));

    [Fact]
    public void Codex_with_the_conversation_held_by_another_app_is_not_free() => Assert.Equal("waiting", ScreenState.Read("codex", "› faça\n\n  !  This conversation is open in another app     r to retry\n     Close it there and press R to continue here.\n\n   r retry   f fork   ←/esc command center   ctrl+c/q exit\n  ctrl+t transcript"));

    [Fact]
    public void Qwen_with_full_permission_is_free_too() => Assert.Equal("idle", ScreenState.Read("qwen", "  ──────────────\n  *   Digite sua mensagem\n  ────────────── Modo YOLO ──\n  ➜ qwen"));

    [Fact]
    public void A_program_started_later_counts_and_its_own_helpers_do_not()
    {
        var t = new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc);
        var all = new[] { new ProcInfo(1, 0, "grok.exe"), new(2, 1, "node.exe"), new(3, 2, "server.exe"), new(4, 2, "old.exe"), new(9, 1, "conhost.exe") }.ToDictionary(p => p.Pid);
        var started = new Dictionary<int, DateTime> { [2] = t.AddSeconds(28), [3] = t.AddSeconds(30), [4] = t.AddHours(-1), [9] = t.AddHours(1) }; // 4 had another parent with this number
        string? Later() => Desktop.StartedLater(1, t, all, p => started.TryGetValue(p, out var s) ? new([], "", null, s) : null);
        Assert.Null(Later());
        all[5] = new(5, 3, "ping.exe");
        started[5] = t.AddMinutes(10);
        Assert.Equal("ping.exe", Later());
        started.Remove(5); // cannot be read
        Assert.Equal("ping.exe", Later());
    }

    [Fact]
    public void Helpers_that_waited_for_the_answer_of_its_first_question_are_its_own()
    {
        var t = new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Utc);
        var ready = t.AddMinutes(54);
        var all = new[] { new ProcInfo(1, 0, "claude.exe"), new(2, 1, "cmd.exe"), new(3, 2, "node.exe"), new(9, 1, "conhost.exe") }.ToDictionary(p => p.Pid);
        var started = new Dictionary<int, DateTime> { [2] = ready.AddSeconds(-1), [3] = ready.AddSeconds(9), [9] = t };
        string? Later(DateTime? at) => Desktop.StartedLater(1, t, all, p => started.TryGetValue(p, out var s) ? new([], "", null, s) : null, at);
        Assert.Null(Later(ready));
        Assert.Equal("cmd.exe", Later(null));
        all[5] = new(5, 1, "server.exe");
        foreach (var at in new[] { ready.AddMinutes(2), ready.AddMinutes(-2) }) { started[5] = at; Assert.Equal("server.exe", Later(ready)); }
        started[5] = t.AddSeconds(3); // it began as always, so the others came with the work
        Assert.Equal("cmd.exe", Later(ready));
    }

    [Fact]
    public void A_record_that_is_only_touched_or_named_again_was_not_used()
    {
        var file = Path.Combine(_dir, "talk.jsonl");
        void Add(string line) => File.AppendAllText(file, line + "\n");
        Add("""{"type":"assistant","timestamp":"2027-01-02T17:10:19.034Z"}""");
        var then = Pledges.Newest(file);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(1));
        Add("""{"type":"custom-title","title":"x"}""");
        Assert.Equal(then, Pledges.Newest(file));
        Add("""{"type":"user","timestamp":"2027-01-02T18:00:00.000Z"}""");
        var now = Pledges.Newest(file);
        Assert.NotEqual(then, now);
        var helper = Path.Combine(_dir, "talk", "subagents", "agent-1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(helper)!);
        File.WriteAllText(helper, "{}");
        Assert.NotEqual(now, now = Pledges.Newest(file));
        File.AppendAllText(helper, "{}");
        Assert.NotEqual(now, Pledges.Newest(file));
        File.WriteAllText(file, "{\"type\":\"mode\"}\n");
        Assert.NotEqual("", Pledges.Newest(file));
    }

    // ---------------------------------------------------------------- what is left to do

    private static string Use(string id, string name, string input, DateTime at) => $$"""{"type":"assistant","timestamp":"{{at.ToUniversalTime():o}}","message":{"content":[{"type":"tool_use","id":"{{id}}","name":"{{name}}","input":{{input}} } ] } }""";
    private static string Result(string id, string text, bool error = false) => $$"""{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"{{id}}","is_error":{{(error ? "true" : "false")}},"content":"{{text}}" } ] } }""";

    [Fact]
    public void Reads_schedules_and_goals_as_they_come_and_go()
    {
        var file = Path.Combine(_dir, "talk.jsonl");
        void Add(params string[] lines) => File.AppendAllText(file, string.Join("\n", lines) + "\n");
        var p = new Pledges(_ => File.Exists(file) ? file : null);
        string? Of() { var r = p.Of(Live(), out var readable); Assert.True(readable); return r; }
        Assert.Null(p.Of(Live(), out var there));
        Assert.False(there);

        var now = DateTime.Now;
        Add("""{"type":"user","message":{"content":"use CronCreate and \"goal_status\""}}""", "\0\0\0not json \"CronCreate\"");
        Assert.Null(Of());
        var soon = now.AddDays(2);
        Add(Use("t1", "CronCreate", $$"""{"cron":"47 8 {{soon.Day}} {{soon.Month}} *","recurring":false,"prompt":"x"}""", now), Result("t1", "Scheduled one-shot task 0c8fbba8 (47 8 5 1 *)."));
        Assert.Equal("a schedule", Of());
        File.AppendAllText(file, Use("t2", "CronDelete", """{"id":"0c8fbba8"}""", now)); // still being written
        Assert.Equal("a schedule", Of());
        Add("");
        Assert.Null(Of());
        Add(Use("t1", "CronCreate", $$"""{"cron":"47 8 {{soon.Day}} {{soon.Month}} *","recurring":false}""", now)); // the copy that a summary leaves
        Assert.Null(Of());
        var past = now.AddDays(-3);
        Add(Use("t3", "CronCreate", $$"""{"cron":"0 9 {{past.Day}} {{past.Month}} *","recurring":false}""", now.AddDays(-5)), Use("t4", "CronCreate", """{"cron":"*/5 * * * *"}""", now.AddDays(-31)), Use("t5", "CronCreate", """{"cron":"bad"}""", now), Result("t5", "no", true));
        Assert.Null(Of()); // already fired, ended by age, refused
        Add(Use("t6", "ScheduleWakeup", """{"delaySeconds":600}""", now));
        Assert.Equal("a schedule", Of());
        Add(Use("t7", "ScheduleWakeup", """{"stop":true}""", now));
        Assert.Null(Of());
        Add("""{"type":"attachment","attachment":{"type":"goal_status","met":false,"sentinel":true,"condition":"x"}}""");
        Assert.Equal("a goal", Of());
        Add("""{"type":"attachment","attachment":{"type":"goal_status","met":true,"condition":"x"}}""");
        Assert.Null(Of());
        Add(Use("t8", "CronCreate", """{"cron":"*/5 * * * *"}""", now).Replace("\"type\":\"assistant\"", "\"isSidechain\":true"));
        Assert.Null(Of());
    }

    [Theory]
    [InlineData("47 8 5 1 *", "2027-01-05 08:47")]
    [InlineData("*/20 * * * *", "2026-12-30 20:40")]
    [InlineData("0 9 * * 1-5", "2026-12-31 09:00")]
    [InlineData("0 9 1 * 0", "2027-01-01 09:00")]
    [InlineData("5,10 0 * * 7", "2027-01-03 00:05")]
    [InlineData("nonsense", "2027-01-29 20:21")]
    [InlineData("99 * * * *", "2027-01-29 20:21")]
    public void Knows_when_a_schedule_comes(string cron, string expected) => Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Pledges.Next(cron, new(2026, 12, 30, 20, 21, 0)));

    // ---------------------------------------------------------------- after a power cut

    [Fact]
    public void A_file_full_of_zeros_gives_way_to_the_version_before_it()
    {
        var file = _store.PathOf("sessions.json");
        List<SavedSession> Read() => Store.Read(file, FileJson.Default.ListSavedSession);
        Store.Write(file, [new() { Id = "a1b2c3" }], FileJson.Default.ListSavedSession);
        Store.Write(file, [new() { Id = "a1b2c3" }, new() { Id = "ffffff" }], FileJson.Default.ListSavedSession);
        File.WriteAllBytes(file, new byte[300]);
        Assert.Equal("a1b2c3", Assert.Single(Read()).Id);
        Assert.True(File.Exists(file + ".broken"));
        Store.Write(file, Read(), FileJson.Default.ListSavedSession); // the broken one does not take the place of the good copy
        File.WriteAllText(file, "");
        Assert.Single(Read());
        File.WriteAllText(file + ".bak", "[{");
        Assert.Empty(Read());
        var agent = Path.Combine(_dir, "agent.json");
        for (var i = 0; i < 2; i++) Store.Write(agent, new AgentConfig(), FileJson.Default.AgentConfig);
        Assert.False(File.Exists(agent + ".bak"));
    }

    [Fact]
    public void The_record_of_messages_is_read_around_the_zeros()
    {
        _store.Trail.Put("1", "phone/team", "received");
        File.AppendAllText(_store.PathOf("messages.jsonl"), new string('\0', 200));
        _store.Trail.Put("2", "phone/team", "received");
        Assert.Equal(["1", "2"], _store.Trail.Last(null, 10).Select(s => s.Id));
    }

    // ---------------------------------------------------------------- after a restart

    [Fact]
    public async Task Waits_for_what_is_not_there_yet_but_not_forever()
    {
        var n = 0;
        var end = TestContext.Current.CancellationToken;
        Assert.True(await Hub.Until(() => ++n < 3 ? throw new InvalidOperationException("off") : Task.FromResult(true), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(1), end));
        Assert.Equal(3, n);
        Assert.False(await Hub.Until(() => Task.FromResult(false), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(1), end));
    }

    [Fact]
    public async Task A_report_that_the_courier_refuses_goes_once_more_with_only_the_numbers()
    {
        var tried = new List<string>();
        Task<bool> Report(Func<string, bool> send) => Hub.Inform(t => { tried.Add(t); return Task.FromResult(send(t)); }, "with names", Hub.Brief(5, 3), _store, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(1), TestContext.Current.CancellationToken);
        Assert.True(await Report(t => t != "with names"));
        Assert.Equal(["with names", Hub.Brief(5, 3)], tried);
        Assert.Contains("refused the text", File.ReadAllText(_store.PathOf("agent-tray.log")));
        Assert.Matches("3.*2", Hub.Brief(5, 3));
        tried.Clear();
        Assert.False(await Report(_ => false)); // it does not insist
        Assert.Equal(2, tried.Count);
        tried.Clear();
        Assert.True(await Report(_ => tried.Count < 3 ? throw new InvalidOperationException("off") : true)); // a courier that is off is another thing
        Assert.Equal(["with names", "with names", "with names"], tried);
    }

    [Fact]
    public void The_owner_hears_what_came_back_what_did_not_and_why()
    {
        SavedSession S(string id, string? account = null) => new() { Id = id, Name = "Name " + id, Folder = "/x", Account = account };
        List<SavedSession> all = [S("a"), S("b", "work"), S("c", "me@example.com"), S("d")];
        var text = Hub.Summary(all, [all[0], all[1], all[2]], new() { ["d"] = "The folder does not exist." }, ["a", "b"], ["b"], ["work", "me@example.com", "other"]).Split('\n');
        Assert.Equal(7, text.Length);
        Assert.Contains("3", text[0]);
        Assert.EndsWith("Name a, Name b, Name c", text[1]);
        Assert.EndsWith(": Name a", text[2]);
        Assert.EndsWith(": Name b", text[3]);
        Assert.Contains("Name d. The folder does not exist.", text[4]);
        Assert.Contains("work", text[5]);
        Assert.DoesNotContain("@", string.Join("", text));
        Assert.Equal(2, Hub.Summary([all[0]], [all[0]], [], [], [], ["work"]).Split('\n').Length);
    }

    [Fact]
    public void Knows_which_accounts_need_a_new_sign_in()
    {
        Assert.Equal(["work", "b@x.com"], Accounts.Expired("""{"accounts":[{"alias":"work","usageStatus":"relogin_required"},{"alias":"ok","usageStatus":"ok"},{"email":"b@x.com","usageStatus":"relogin_required"},{"usageStatus":"relogin_required"}]}"""));
        Assert.Empty(Accounts.Expired("{}"));
    }

    [Fact]
    public void The_ones_from_before_stay_open_always() => Assert.False(System.Text.Json.JsonSerializer.Deserialize("""{"id":"a1b2c3"}""", FileJson.Default.SavedSession)!.Hibernates);
}
