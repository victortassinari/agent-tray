using System.Text.Json;
using AgentTray.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AgentTray.Tests;

/// <summary>What agents and terminals spent. The records have the shape of real ones, with invented data.</summary>
public sealed class UsageTests : IDisposable
{
    private const string Id = "11111111-2222-3333-4444-555555555555";
    private static readonly DateTimeOffset Noon = new(new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Local));
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public UsageTests() => (_store = new Store(Path.Combine(_dir, "data"))).Usage.Home = _dir;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { /* a program still closing */ } }

    private static UsageSource From(string cli, string? account = null, string? talk = "team", string? folder = null) => new("terminal:t1", "Work", talk, cli, Id, account, folder);
    private static JsonElement Json(string s) { using var j = JsonDocument.Parse(s); return j.RootElement.Clone(); }
    private static string At(double seconds) => $"\"timestamp\":\"{Noon.AddSeconds(seconds).UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffZ}\"";
    private string Record(string path, params string[] lines)
    {
        var file = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.AppendAllText(file, string.Concat(lines.Select(l => l + "\n")));
        return file;
    }
    /// <summary>Also while they are written: the last one may be half there.</summary>
    private List<Spent> Lines() => [.. Directory.Exists(_store.PathOf("usage")) ? Directory.EnumerateFiles(_store.PathOf("usage"), "*.jsonl").Order().SelectMany(f => Store.ReadShared(f).Split('\n')[..^1]).Select(l => JsonSerializer.Deserialize(l, WireJson.Default.Spent)!) : []];

    private static string Claude(string id, double at, int output, string more = "") =>
        $$$$$"""{"type":"assistant",{{{{{At(at)}}}}},"effort":"high",{{{{{more}}}}}"message":{"id":"{{{{{id}}}}}","model":"big-model","content":[{"type":"text","text":"a secret"}],"usage":{"input_tokens":10,"cache_creation_input_tokens":20,"cache_read_input_tokens":300,"output_tokens":{{{{{output}}}}},"output_tokens_details":{"thinking_tokens":5}}}}""";
    private static string User(double at, string more = "") => $$$$$"""{"type":"user",{{{{{At(at)}}}}},{{{{{more}}}}}"message":{"role":"user","content":"a secret"}}""";

    [Fact]
    public void Claude_Code_is_counted_once_for_each_answer_with_its_helpers_and_without_what_came_from_another_conversation()
    {
        var file = Record($".claude/projects/p/{Id}.jsonl", Claude("old", -50, 999, "\"forkedFrom\":{\"sessionId\":\"x\"},"), User(0), Claude("a", 3, 100), User(4), Claude("a", 5, 100), User(10), Claude("b", 20, 200));
        Record($".claude/projects/p/{Id}/subagents/agent-1.jsonl", User(11), Claude("c", 13, 40));
        _store.Usage.Sweep([From("claude")]);
        var one = Assert.Single(Lines());
        Assert.Equal((3, 30, 60, 900, 340, 15L), (one.Answers, one.Input, one.CacheWrite, one.CacheRead, one.Output, one.Reasoning!.Value));
        Assert.Equal((5 + 10 + 2, 340L), (one.Seconds!.Value, one.TimedOutput!.Value)); // an answer in several lines ends in the last
        Assert.Equal(("terminal:t1", "Work", "team", "claude", "big-model", "high", null), (one.Who, one.Name, one.Conversation, one.Cli, one.Model, one.Effort, one.Account));

        _store.Usage.Sweep([From("claude")]);
        Assert.Single(Lines());
        File.AppendAllText(file, User(30) + "\n" + Claude("d", 31, 7)); // the last line is still being written
        _store.Usage.Sweep([From("claude")]);
        Assert.Single(Lines());
        File.AppendAllText(file, "\n");
        var later = new Store(_store.Folder).Usage; // where it stopped is on disk
        later.Home = _dir;
        later.Sweep([]); // and one that is no longer in the list is read to its end
        Assert.Equal([3, 1], Lines().Select(l => l.Answers));
        Assert.DoesNotContain("secret", string.Concat(Directory.EnumerateFiles(_store.PathOf("usage")).Select(File.ReadAllText)));
    }

    [Fact]
    public void The_last_answer_waits_for_its_other_lines()
    {
        var now = (DateTimeOffset.Now - Noon).TotalSeconds;
        Record($".claude/projects/p/{Id}.jsonl", User(now - 9), Claude("a", now - 5, 100));
        _store.Usage.Take(From("claude"));
        Assert.Empty(Lines());
        Record($".claude/projects/p/{Id}.jsonl", Claude("a", now - 1, 100));
        _store.Usage.Take(From("claude"), settle: true);
        Assert.Equal(8, Assert.Single(Lines()).Seconds!.Value, 1);
    }

    [Fact]
    public void A_run_says_who_asked_and_meanwhile_nobody_else_reads()
    {
        Record($".claude/projects/p/{Id}.jsonl", User(0), Claude("a", 3, 1), User(100), Claude("b", 105, 2));
        _store.Usage.Hold(Id);
        _store.Usage.Sweep([From("claude")]);
        Assert.Empty(Lines());
        _store.Usage.Take(From("claude"), Usage.Another, Noon.AddSeconds(90), settle: true);
        Assert.Equal([("team", 1L), (Usage.Another, 2L)], Lines().Select(l => (l.Conversation!, l.Output)));
    }

    [Fact]
    public void The_account_is_the_one_in_use_at_that_moment()
    {
        Record(".claude-swap-backup/sequence.json", """{"accounts":{"1":{"email":"a@example.com","alias":"home"},"2":{"email":"b@example.com","alias":"work"}}}""");
        Record(".claude-swap-backup/claude-swap.log", $"{Noon.AddSeconds(-60).DateTime:yyyy-MM-dd HH:mm:ss},001 - INFO - Switched from account 2 to 1", "another line", $"{Noon.AddSeconds(60).DateTime:yyyy-MM-dd HH:mm:ss},001 - INFO - Switched from account 1 to 2");
        Record($".claude/projects/p/{Id}.jsonl", User(-100), Claude("a", -90, 1), Claude("b", 10, 2), Claude("c", 90, 3));
        _store.Usage.Sweep([From("claude")]);
        Assert.Equal([(null, 1L), ("home", 2L), ("work", 3L)], Lines().OrderBy(l => l.Output).Select(l => (l.Account, l.Output)));
        Assert.Equal(["home", "work", "other", null], new[] { "1", "b@example.com", "other", Accounts.OfFolder }.Select(a => Accounts.NameOf(a, _dir)));
    }

    [Fact]
    public void Codex_and_Qwen_have_the_cache_inside_the_input()
    {
        string Spends(string thread, string id, double at) => $$$$$"""{{{{{{At(at)}}}}},"type":"token_usage_record","payload":{"thread_id":"{{{{{thread}}}}}","response_id":"{{{{{id}}}}}","model":"gpt-x","usage":{"input_tokens":1000,"cached_input_tokens":700,"cache_write_input_tokens":100,"output_tokens":50,"reasoning_output_tokens":9}}}""";
        var codex = Record("rollout.jsonl", $$$$$"""{{{{{{At(0)}}}}},"type":"turn_context","payload":{"effort":"low"}}""", $$$$$"""{{{{{{At(1)}}}}},"type":"response_item","payload":{"type":"message","role":"user"}}""",
            Spends("another", "r0", 2), Spends(Id, "r1", 6), $$$$$"""{{{{{{At(10)}}}}},"type":"response_item","payload":{"type":"function_call_output"}}""", Spends(Id, "r2", 15));
        var got = new List<ModelAnswer>();
        Assert.True(Usage.Read("codex", codex, Id, new(), false, got));
        Assert.Equal([5d, 5d], got.Select(a => a.Seconds!.Value));
        Assert.Equal(("gpt-x", "low", 200L, 700L, 100L, 50L, 9L), (got[0].Model, got[0].Effort, got[0].Input, got[0].CacheRead, got[0].CacheWrite, got[0].Output, got[0].Reasoning!.Value));

        Record($".qwen/projects/p/chats/{Id}.jsonl", User(0), $$$$$"""{"uuid":"q1",{{{{{At(4)}}}}},"type":"assistant","model":"qwen-x","usageMetadata":{"promptTokenCount":500,"cachedContentTokenCount":400,"candidatesTokenCount":80,"thoughtsTokenCount":30,"totalTokenCount":580}}""");
        _store.Usage.Sweep([From("qwen")]);
        var q = Assert.Single(Lines());
        Assert.Equal((100, 400, 80, 30L, 4d), (q.Input, q.CacheRead, q.Output, q.Reasoning!.Value, q.Seconds!.Value));
    }

    [Fact]
    public void Opencode_keeps_the_time_of_each_answer_and_one_that_is_being_written_waits()
    {
        var file = Path.Combine(_dir, ".local", "share", "opencode", "opencode.db");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        void Sql(params string[] lines)
        {
            using var c = new SqliteConnection($"Data Source={file};Pooling=False");
            c.Open();
            foreach (var sql in lines) { using var x = c.CreateCommand(); x.CommandText = sql; x.ExecuteNonQuery(); }
        }
        var start = Noon.ToUnixTimeMilliseconds();
        string Row(string session, int seq, long from, string end) => $$$$$"""insert into session_message values ('{{{{{session}}}}}', {{{{{seq}}}}}, 'assistant', '{"time":{"created":{{{{{from}}}}}{{{{{end}}}}}},"model":{"id":"m","providerID":"p","variant":"default"},"tokens":{"input":10,"output":20,"reasoning":5,"cache":{"read":30,"write":1}}}')""";
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        Sql("create table session_v2 (id text, parent_id text)", "create table session_message (session_id text, seq integer, type text, data text)", $"insert into session_v2 values ('{Id}', null), ('ses_child123456', '{Id}')",
            Row(Id, 1, start, ""), Row(Id, 2, start, $",\"completed\":{start + 5000}"), Row("ses_child123456", 1, start, $",\"completed\":{start + 5000}"), Row(Id, 3, now, ""));
        _store.Usage.Sweep([From("opencode")]);
        var one = Assert.Single(Lines());
        Assert.Equal((2, 20L, 60L, 2L, 50L, 10L, 10d, "p/m", null), (one.Answers, one.Input, one.CacheRead, one.CacheWrite, one.Output, one.Reasoning!.Value, one.Seconds!.Value, one.Model, one.Effort));
        Sql("delete from session_message where seq = 3", Row(Id, 3, now, $",\"completed\":{now + 1000}"));
        _store.Usage.Sweep([From("opencode")]);
        _store.Usage.Sweep([From("opencode")]);
        Assert.Equal([2, 1], Lines().Select(l => l.Answers));
    }

    [Fact]
    public void Grok_and_Antigravity_say_it_only_while_they_work()
    {
        var grok = Cli.Get("grok").Read(Json("""{"type":"result","subtype":"success","duration_ms":9000,"duration_api_ms":8000,"is_error":false,"result":"ok","session_id":"s","usage":{"inputTokens":364,"outputTokens":46,"cacheReadTokens":44032,"cacheWriteTokens":1,"reasoningTokens":29}}"""));
        Assert.Equal((411L, 364L, 44032L, 46L, 8d, true), (grok.Tokens, grok.Answer!.Input, grok.Answer.CacheRead, grok.Answer.Output, grok.Answer.Seconds!.Value, grok.Answer.Whole));
        Assert.Equal("composer", Cli.Get("grok").Read(Json("""{"type":"system","subtype":"init","session_id":"s","model":"composer"}""")).Model);
        var agy = Cli.Get("agy").Read(Json("""{"event":"step_update","step_update":{"step_index":4,"state":"DONE","step_type":"agent_response","duration_seconds":2.5,"usage":{"input_tokens":2385,"output_tokens":22,"thinking_tokens":19,"cache_read_tokens":19670,"total_tokens":2407}}}"""));
        Assert.Equal((2407L, 2385L, 19670L, 22L, 19L, 2.5), (agy.Tokens, agy.Answer!.Input, agy.Answer.CacheRead, agy.Answer.Output, agy.Answer.Reasoning!.Value, agy.Answer.Seconds!.Value));
        var end = Cli.Get("agy").Read(Json("""{"event":"result","result":{"conversation_id":"s","status":"SUCCESS","response":"ok","usage":{"input_tokens":24110,"output_tokens":141}}}"""));
        Assert.Equal((0L, null), (end.Tokens, end.Answer)); // of all the conversation, and not of this run
        Assert.Equal(130, Cli.Get("qwen").Read(Json("""{"type":"result","is_error":false,"result":"ok","session_id":"s","usage":{"input_tokens":500,"output_tokens":30,"cache_read_input_tokens":400}}""")).Tokens);
    }

    [Fact]
    public async Task An_agent_writes_down_what_was_spent_for_each_conversation()
    {
        var says = Record("says.jsonl", """{"event":"init","conversation_id":"s1"}""", """{"event":"step_update","step_update":{"state":"DONE","step_type":"agent_response","duration_seconds":2,"usage":{"input_tokens":100,"output_tokens":20,"thinking_tokens":1,"cache_read_tokens":5}}}""",
            """{"event":"result","result":{"conversation_id":"s1","status":"SUCCESS","response":"ok"}}""");
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper", Cli = "agy", Model = "gem" })) { Fake = (_, _) => new("pwsh", ["-NoProfile", "-Command", $"Get-Content '{says}'"], null), Reply = (_, _, _) => Task.FromResult(true) };
        a.Ask(new() { Id = "1", Text = "x", From = "phone/team", Reply = true, At = DateTimeOffset.Now });
        a.Ask(new() { Id = "2", Text = "x", By = "other (agent)", At = DateTimeOffset.Now });
        a.Ask(new() { Id = "3", Text = "x", From = "schedule/9", Reply = true, At = DateTimeOffset.Now });
        for (var i = 0; i < 1500 && Lines().Count < 3; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal([Usage.Another, Usage.Scheduled, "team"], Lines().Select(l => l.Conversation).Order());
        Assert.All(Lines(), l => Assert.Equal(("agent:" + a.Id, "agy", "gem", 100L, 20L, 2d), (l.Who, l.Cli, l.Model, l.Input, l.Output, l.Seconds!.Value)));
        Assert.Equal(3 * 120, a.Tokens);
    }

    [Fact]
    public async Task Agent_Tray_knows_whose_each_conversation_is()
    {
        Agent.Create(Path.Combine(_dir, "agents"), new() { Name = "Helper", Inbox = new() { Conversation = "helpers", Project = "x" } });
        Directory.CreateDirectory(_store.PathOf("agents", "helper"));
        File.WriteAllText(_store.PathOf("agents", "helper", "state.json"), $$$"""{"sessionId":"{{{Id}}}","sessionCli":"claude","sessions":{"phone/team|talk":"ses_other123"}}""");
        File.WriteAllText(_store.PathOf("sessions.json"), """[{"id":"t1","name":"Work","cli":"qwen","sessionId":"ses_work1234"},{"id":"t2","name":"Far","host":"pc","sessionId":"ses_far12345"},{"id":"t3","name":"New"}]""");
        File.WriteAllText(_store.PathOf("settings.json"), JsonSerializer.Serialize(new Settings { AgentsFolder = Path.Combine(_dir, "agents"), Routes = [new() { Account = "phone", Conversation = "work", Agent = "terminal:t1" }] }, FileJson.Default.Settings));
        var hub = new Hub(_store);
        hub.LoadAgents();
        Assert.Equal(["agent:helper helpers claude", "agent:helper team claude", "terminal:t1 work qwen"], hub.Spending().Where(s => s.Session is Id or "ses_other123" or "ses_work1234").Select(s => $"{s.Who} {s.Conversation} {s.Cli}").Order());
        Assert.DoesNotContain(hub.Spending(), s => s.Who is "terminal:t2" or "terminal:t3");
        _store.Usage.Add(From("grok"), new(Noon, "m", null, 1, 2, 3, 4, null, null));
        var r = await hub.Handle(new() { Command = "stats", Id = "2026-12-30", Text = "cli,conversation" });
        Assert.Equal(["grok", "team"], Assert.Single(r.Usage!).Of);
    }

    [Fact]
    public void It_is_asked_by_one_thing_or_several_and_says_what_is_not_known()
    {
        void Add(string who, string name, string cli, int day, long output, double? seconds, bool whole = false) =>
            _store.Usage.Add(new(who, name, null, cli, "s", null, null), new(Noon.AddDays(day), "m-" + cli, null, 10, 0, 0, output, null, seconds, whole));
        Add("agent:a", "Before", "agy", 0, 100, 2);
        Add("agent:a", "After", "agy", 3, 300, 2); // another month: 2027-01-02
        Add("terminal:t", "After", "grok", 3, 50, 10, true);
        Add("terminal:t", "After", "opencode", 3, 5, null);
        var all = _store.Usage.Of([], Noon.Date);
        Assert.Equal(["After", "After (t)"], all.Select(u => u.Of[0]));
        Assert.Equal((2, 400L, 100d, false, null), (all[0].Answers, all[0].Output, all[0].Speed!.Value, all[0].AtLeast, all[0].Reasoning));
        Assert.Equal((5d, true), (all[1].Speed!.Value, all[1].AtLeast)); // what has no time stays out of the speed
        Assert.Null(_store.Usage.Of(["cli"], Noon.Date).Single(u => u.Of[0] == "opencode").Speed);
        Assert.Equal(["2026-12-30 agy", "2027-01-02 agy", "2027-01-02 grok", "2027-01-02 opencode"], _store.Usage.Of(["day", "cli"], Noon.Date).Select(u => string.Join(' ', u.Of)));
        Assert.Equal(3, _store.Usage.Of(["cli"], Noon.Date.AddDays(1)).Count);
        Assert.Null(Assert.Single(_store.Usage.Of(["account"], Noon.Date)).Of[0]);
        Assert.Throws<ArgumentException>(() => _store.Usage.Of(["text"], Noon.Date));
        Assert.Equal((DateTime.Today, DateTime.Today.AddDays(-6), new DateTime(2027, 1, 31)), (Usage.Since("1"), Usage.Since(null), Usage.Since("2027-01-31")));
        Assert.Throws<ArgumentException>(() => Usage.Since("0"));
    }
}
