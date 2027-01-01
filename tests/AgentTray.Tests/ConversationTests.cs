using System.Text;
using AgentTray.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AgentTray.Tests;

/// <summary>After a restart, each terminal has to come back with its own conversation, and not with another one of the same folder.</summary>
public sealed class ConversationTests : IDisposable
{
    private const string A = "01a2c46b-5382-72d2-9a53-9458ed55a0f1", B = "01a2c43a-e99e-7701-b124-0b30067bb110", C = "5caaeb0c-5641-4f8b-9f21-41c585bde073";
    private static readonly DateTime Noon = new(2026, 5, 4, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _home = Directory.CreateTempSubdirectory("agent-tray-").FullName;

    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(_home, true); }

    private static LiveSession Terminal(string cli, int pid, int minute, string folder = @"C:\code\shop", params string[] args) =>
        new() { Cli = cli, Pid = pid, Folder = folder, Args = [cli, .. args], Started = Noon.AddMinutes(minute) };

    private static Conversation Talk(string id, int created, int updated) => new(id, Noon.AddMinutes(created), Noon.AddMinutes(updated));

    private void Fill(params LiveSession[] live) => new Conversations(_home).Fill([.. live], live.ToDictionary(s => s.Pid, s => new ProcInfo(s.Pid, 1, s.Cli)));

    private static long Seconds(int minute) => new DateTimeOffset(Noon.AddMinutes(minute)).ToUnixTimeSeconds();

    private void Database(string path, params string[] commands)
    {
        var file = Path.Combine(_home, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var c = new SqliteConnection($"Data Source={file}");
        c.Open();
        foreach (var sql in commands) { using var x = c.CreateCommand(); x.CommandText = sql; x.ExecuteNonQuery(); }
    }

    [Fact]
    public void The_screen_tells_which_conversation_is_in_each_terminal_of_a_folder()
    {
        LiveSession With(string? id, string screen) { var t = Terminal("codex", 10, 0); (t.SessionId, t.Seen) = (id, screen); return t; }
        // The one that was opened first was the last one to be written to: the guess swapped them.
        var (a, b, c) = (With(B, "> fix the\n  cart\n* The cart now adds\n  up. Anything else?"), With(A, "* Prices are read from\n the new table\n  shop · Prices"), With(C, "nothing known"));
        Dictionary<string, string[]> words = new() { [A] = ["fix the cart", "The cart now adds up. Anything else?"], [B] = ["Prices", "Prices are read from the new table"], [C] = ["", "ok"] };
        Conversations.Match([a, b, c], words);
        Assert.Equal((A, B, C), (a.SessionId, b.SessionId, c.SessionId));
        Conversations.Match([a, b, c], words);
        Assert.Equal((A, B, C), (a.SessionId, b.SessionId, c.SessionId));
        // The same words in both tell nothing: what was there stays.
        var (d, e) = (With(A, "all done here"), With(B, "all done here"));
        Conversations.Match([d, e], new() { [A] = ["All done here"], [B] = ["All done here"] });
        Assert.Equal((A, B), (d.SessionId, e.SessionId));
        // Unless one of them is from before the terminals opened.
        var (g, h) = (With(B, "all done here"), With(A, "read the prices"));
        Conversations.Match([g, h], new() { [A] = ["All done here"], [B] = ["Read the prices"], [C] = ["All done here"] }, [A, B]);
        Assert.Equal((A, B), (g.SessionId, h.SessionId));
        // One that moved to a conversation nobody had.
        var f = With(A, "a brand new subject");
        Conversations.Match([f, With(B, "")], new() { [A] = ["old"], [C] = ["A brand new subject"] });
        Assert.Equal(C, f.SessionId);
    }

    [Fact]
    public void Two_swapped_terminals_of_Codex_change_places_with_what_it_records()
    {
        Database(".codex/state_5.sqlite", "create table threads (id text, cwd text, created_at integer, updated_at integer, title text, name text, source text)",
            $"insert into threads values ('{A}', 'C:\\code\\shop', {Seconds(3)}, {Seconds(9)}, 'fix the cart', null, 'cli'), ('{B}', 'C:\\code\\shop', {Seconds(2)}, {Seconds(8)}, 'read the prices', 'Prices of the shop', 'cli')");
        var (first, second) = (Terminal("codex", 10, 0), Terminal("codex", 11, 1));
        var talks = new Conversations(_home);
        talks.Fill([first, second], []);
        Assert.Equal((B, A), (first.SessionId, second.SessionId));
        (first.Seen, second.Seen) = ("› fix the cart", "gpt · Prices of the shop");
        talks.Settle([first, second], (_, _, _) => null);
        Assert.Equal((A, B), (first.SessionId, second.SessionId));
        talks.Fill([first, second], []);
        Assert.Equal((A, B), (first.SessionId, second.SessionId));
    }

    private void Codex(params string[] more) => Database(".codex/state_5.sqlite", ["create table threads (id text, cwd text, created_at integer, updated_at integer, title text, name text, source text)", .. more]);
    private string Thread(string id, int created, int updated, string source = "cli") => $"insert into threads values ('{id}', 'C:\\code\\shop', {Seconds(created)}, {Seconds(updated)}, '', null, '{source}')";

    [Fact]
    public void The_log_of_Codex_says_which_conversation_is_in_each_process()
    {
        // The times alone would swap them. The process is a child of the one that was opened, and a helper has a conversation of its own.
        Codex(Thread(A, 3, 9), Thread(B, 2, 8), Thread(C, 4, 9, "{\"subagent\":1}"));
        string Line(int id, int minute, string thread, int pid) => $"insert into logs values ({id}, {Seconds(minute)}, '{thread}', 'pid:{pid}:x')";
        Database(".codex/logs_2.sqlite", "create table logs (id integer, ts integer, thread_id text, process_uuid text)",
            Line(1, -60, B, 100), Line(2, 3, A, 100), Line(3, 4, B, 110), Line(4, 5, C, 100), Line(5, 5, B, 1000));
        var (first, second, blank) = (Terminal("codex", 10, 0), Terminal("codex", 11, 1), Terminal("codex", 12, 1));
        List<LiveSession> live = [first, second, blank];
        blank.SessionId = A; // a guess of a moment before
        var all = new[] { new ProcInfo(10, 1, "node"), new ProcInfo(11, 1, "node"), new ProcInfo(12, 1, "node"), new ProcInfo(100, 10, "codex"), new ProcInfo(110, 11, "codex"), new ProcInfo(120, 12, "codex") }.ToDictionary(p => p.Pid);
        var talks = new Conversations(_home);
        talks.Fill(live, all);
        Assert.Equal((A, B, null), (first.SessionId, second.SessionId, blank.SessionId));
        Assert.Equal((false, false, true), (first.Blank, second.Blank, blank.Blank)); // nothing was said in it: it comes back empty
        (first.Seen, second.Seen) = ("the same", "the same");
        talks.Settle(live, (_, id, _) => id == B ? "the same" : null);
        Assert.Equal((A, B), (first.SessionId, second.SessionId)); // what is known for sure does not change by the screen
    }

    [Fact]
    public void The_log_of_Antigravity_says_it_too_and_follows_the_person_to_another_one()
    {
        Database(".gemini/antigravity-cli/conversation_summaries.db", ["create table conversation_summaries (conversation_id text, workspace_uris text, last_modified_time text, title text, nesting_depth integer)",
            .. new[] { A, B, C }.Select(id => $"insert into conversation_summaries values ('{id}', '[\"file:///C:/code/shop\"]', '2026-05-04 12:09:00+00:00', '', {(id == C ? 1 : 0)})")]);
        var log = Directory.CreateDirectory(Path.Combine(_home, ".gemini", "antigravity-cli", "log")).FullName;
        File.WriteAllText(Path.Combine(log, "cli-1.log"), $"I Starting language server process with pid 10\nI Created conversation {A} (x)\nI Resuming conversation {B}\nI Created conversation {C} (a helper)\n");
        File.WriteAllText(Path.Combine(log, "cli-2.log"), $"I Starting language server process with pid 101\nI Created conversation {A} (x)\n");
        var (first, second) = (Terminal("agy", 10, 0), Terminal("agy", 101, 1));
        Fill(first, second);
        Assert.Equal((B, A), (first.SessionId, second.SessionId));
    }

    [Fact]
    public void Two_of_Antigravity_that_share_a_log_do_not_give_the_conversation_to_the_one_where_nothing_was_said()
    {
        Database(".gemini/antigravity-cli/conversation_summaries.db", ["create table conversation_summaries (conversation_id text, workspace_uris text, last_modified_time text, title text, nesting_depth integer)",
            .. new[] { A, B }.Select(id => $"insert into conversation_summaries values ('{id}', '[\"file:///C:/code/shop\"]', '2026-05-04 12:09:00+00:00', '', 0)")]);
        var log = Directory.CreateDirectory(Path.Combine(_home, ".gemini", "antigravity-cli", "log")).FullName;
        File.WriteAllText(Path.Combine(log, "cli-1.log"), $"I Starting language server process with pid 11\nI Created conversation {A} (x)\n"); // the one of 10 was written over
        File.WriteAllText(Path.Combine(log, "cli-2.log"), "I Starting language server process with pid 12\n");
        var (lost, told, blank) = (Terminal("agy", 10, 0), Terminal("agy", 11, 0), Terminal("agy", 12, 1));
        Fill(lost, told, blank);
        Assert.Equal((B, A, null), (lost.SessionId, told.SessionId, blank.SessionId));
        Assert.Equal((false, false, true), (lost.Blank, told.Blank, blank.Blank));
    }

    [Fact]
    public void What_was_written_about_a_process_that_ended_is_not_about_the_one_with_the_same_number()
    {
        Directory.CreateDirectory(Path.Combine(_home, ".grok"));
        File.WriteAllText(Path.Combine(_home, ".grok", "active_sessions.json"), $$"""[{"session_id":"{{A}}","pid":10,"opened_at":"2026-05-04T11:00:00.5Z"},{"session_id":"{{B}}","pid":11,"opened_at":"2026-05-04T12:00:03.123456789Z"}]""");
        Directory.CreateDirectory(Path.Combine(_home, ".qwen", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".qwen", "sessions", "20.json"), $$"""{"pid":20,"sessionId":"{{A}}","startedAt":{{Seconds(-60)}}000}""");
        File.WriteAllText(Path.Combine(_home, ".qwen", "sessions", "21.json"), $$"""{"pid":21,"sessionId":"{{B}}","startedAt":{{Seconds(1)}}000}""");
        LiveSession[] live = [Terminal("grok", 10, 0), Terminal("grok", 11, 0), Terminal("qwen", 20, 0), Terminal("qwen", 21, 0)];
        Fill(live);
        Assert.Equal([null, B, null, B], live.Select(l => l.SessionId));
    }

    [Fact]
    public void A_conversation_of_Qwen_where_nothing_was_said_is_not_one_to_come_back_to()
    {
        var chats = Path.Combine(_home, ".qwen", "projects", "c--code-shop", "chats");
        Directory.CreateDirectory(Path.Combine(_home, ".qwen", "sessions"));
        Directory.CreateDirectory(chats);
        foreach (var (pid, id) in new[] { (20, A), (21, B), (22, C) }) File.WriteAllText(Path.Combine(_home, ".qwen", "sessions", $"{pid}.json"), $$"""{"pid":{{pid}},"sessionId":"{{id}}"}""");
        File.WriteAllText(Path.Combine(chats, A + ".runtime.json"), "{}");
        File.WriteAllText(Path.Combine(chats, B + ".runtime.json"), "{}");
        File.WriteAllText(Path.Combine(chats, B + ".jsonl"), "{}");
        LiveSession[] live = [Terminal("qwen", 20, 0), Terminal("qwen", 21, 0), Terminal("qwen", 22, 0)]; // of the last one nothing is known
        Fill(live);
        Assert.Equal([null, B, C], live.Select(l => l.SessionId));
        Assert.Equal([true, false, false], live.Select(l => l.Blank));
        File.WriteAllText(Path.Combine(chats, A + ".jsonl"), "{}");
        Fill(live);
        Assert.Equal((A, false), (live[0].SessionId, live[0].Blank));
    }

    [Fact]
    public void The_first_screen_of_opencode_shows_the_titles_of_others_and_has_no_conversation()
    {
        if (Environment.GetEnvironmentVariable("XDG_DATA_HOME") is not null) return;
        const string One = "ses_aaaaaaaaaaaa", Two = "ses_bbbbbbbbbbbb";
        Database(".local/share/opencode/opencode.db", "create table session_v2 (id text, directory text, parent_id text, time_created integer, time_updated integer, title text)",
            "create table session_message (session_id text, type text, seq integer, data text)",
            $"insert into session_v2 values ('{One}', 'C:/code/shop', null, {Seconds(3)}000, {Seconds(8)}000, 'Cart of the shop'), ('{Two}', 'C:/code/shop', null, {Seconds(4)}000, {Seconds(9)}000, 'Prices of the shop')",
            $$"""insert into session_message values ('{{One}}', 'user', 1, '{"text":"fix the cart please"}'), ('{{Two}}', 'user', 1, '{"text":"read the prices please"}')""");
        const string Tabs = " 6  • Cart of the shop • Prices of the shop  + New session\n";
        var (one, two, blank) = (Terminal("opencode", 10, 0), Terminal("opencode", 11, 0), Terminal("opencode", 12, 0));
        (one.Seen, two.Seen, blank.Seen) = (Tabs + "  ┃  fix the cart please\n  ┃\n  ok", Tabs + "  ┃  read the prices\n  ┃  please\n  ok", Tabs + "  ┃\n  ┃  Ask anything… \"Fix broken tests\"\n  ┃  Build");
        List<LiveSession> live = [one, two, blank];
        var talks = new Conversations(_home);
        for (var i = 0; i < 2; i++)
        {
            talks.Fill(live, []);
            talks.Settle(live, (_, _, _) => "ok");
        }
        Assert.Equal((One, Two, null), (one.SessionId, two.SessionId, blank.SessionId));
        Assert.Equal((false, false, true), (one.Blank, two.Blank, blank.Blank));
        // It started to talk: it is like the others from here on.
        blank.Seen = Tabs + "  ┃  something else";
        talks.Settle(live, (_, _, _) => "ok");
        Assert.False(blank.Sure);
    }

    [Fact]
    public async Task Several_looks_at_the_terminals_at_the_same_time_do_not_break_each_other()
    {
        var terminals = new Terminals(new Store(Path.Combine(_home, "tray")));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => { for (var i = 0; i < 10; i++) terminals.Settle(terminals.Scan()); })));
    }

    [Fact]
    public void One_that_asked_for_the_last_conversation_and_said_nothing_yet_is_in_it()
    {
        Codex(Thread(A, -90, -30), Thread(B, -80, -60));
        var (last, fresh) = (Terminal("codex", 10, 0, @"C:\code\shop", "resume", "--last"), Terminal("codex", 11, 0));
        Fill(last);
        Fill(fresh);
        Assert.Equal((A, null), (last.SessionId, fresh.SessionId));
        Assert.True(fresh.Blank);
    }

    [Fact]
    public void One_terminal_gets_the_conversation_it_is_in_even_an_old_one()
    {
        var t = Terminal("codex", 10, 0);
        Conversations.Assign([t], [Talk(A, -500, 5), Talk(B, -20, -10)]);
        Assert.Equal(A, t.SessionId);
    }

    [Fact]
    public void A_terminal_where_nothing_was_said_gets_nothing()
    {
        var t = Terminal("codex", 10, 0);
        Conversations.Assign([t], [Talk(B, -20, -10)]);
        Assert.Null(t.SessionId);
    }

    [Fact]
    public void Two_terminals_in_one_folder_get_different_conversations_and_keep_them()
    {
        var (first, second) = (Terminal("codex", 10, 0), Terminal("codex", 11, 30));
        Conversations.Assign([first, second], [Talk(A, 1, 40), Talk(B, 31, 35)]);
        Assert.Equal((A, B), (first.SessionId, second.SessionId));
        Conversations.Assign([first, second], [Talk(A, 1, 50), Talk(B, 31, 60)]);
        Assert.Equal((A, B), (first.SessionId, second.SessionId));
    }

    [Fact]
    public void Two_restored_terminals_keep_what_was_asked_in_the_command()
    {
        var (first, second) = (Terminal("codex", 10, 0, args: ["resume", A]), Terminal("codex", 11, 0, args: ["resume", B]));
        Conversations.Assign([first, second], [Talk(B, -90, 9), Talk(A, -80, -70)]);
        Assert.Equal((A, B), (first.SessionId, second.SessionId));
    }

    [Theory, InlineData(A, "resume", A), InlineData(A, "--resume", A), InlineData(A, "--resume=" + A), InlineData(A, "--yolo", "-r", A), InlineData(A, "--conversation", A)]
    [InlineData("ses_d3b962852ffelTo8i6sSjXJX7G", "--session", "ses_d3b962852ffelTo8i6sSjXJX7G"), InlineData(null, "fork", A), InlineData(null, "--resume", A, "--fork-session"), InlineData(null, "resume", "--last")]
    public void Reads_the_conversation_from_the_command(string? expected, params string[] args) => Assert.Equal(expected, Conversations.IdIn([.. args]));

    [Fact]
    public void A_terminal_still_starting_does_not_pass_for_its_neighbor()
    {
        SavedSession saved = new() { Id = "p123", Cli = "claude", Folder = @"C:\code\shop", SessionId = A };
        LiveSession Live(string? tray, string? id) => new() { Cli = "claude", Folder = @"C:\code\shop", Args = [], TrayId = tray, SessionId = id };
        Assert.False(Hub.IsOpen(saved, Live("abc123", null)));
        Assert.False(Hub.IsOpen(saved, Live(null, B)));
        Assert.True(Hub.IsOpen(saved, Live(null, A)));
        Assert.True(Hub.IsOpen(saved, Live(null, null))); // another program brought it back
        Assert.True(Hub.IsOpen(new() { Id = "abc123" }, Live("abc123", null)));
        Assert.False(Store.IsId("p32112"));
        Assert.True(Store.IsId(Store.NewId()));
    }

    [Fact]
    public void Learning_the_conversation_of_a_terminal_changes_what_is_written()
    {
        SavedSession s = new() { Id = "abc123", Cli = "claude", Folder = @"C:\code\shop" };
        var before = Hub.Print([s]);
        s.SessionId = A;
        Assert.NotEqual(before, Hub.Print([s]));
    }

    [Fact]
    public void Knows_the_account_of_claude_swap()
    {
        Directory.CreateDirectory(Path.Combine(_home, ".claude-swap-backup"));
        File.WriteAllText(Path.Combine(_home, ".claude-swap-backup", "sequence.json"), """{"accounts":{"1":{"email":"ana@home.test","alias":"home"},"2":{"email":"ana@work.test"}}}""");
        List<string> Run(params string[] a) => ["python.exe", @"C:\bin\cswap.exe", .. a];
        Assert.Equal("home", Accounts.Of(null, [["cmd.exe"], Run("run", "1", "--", "--continue")], _home)); // a number changes, a name does not
        Assert.Equal("home", Accounts.Of(null, [Run("run", "home")], _home));
        Assert.Equal(Accounts.OfFolder, Accounts.Of(null, [Run("run", "--", "--resume")], _home));
        Assert.Null(Accounts.Of(null, [Run("list")], _home));
        Assert.Equal("ana@work.test", Accounts.Of("/Users/ana/.claude-swap-backup/sessions/2-ana_work.test", [], _home));
        Assert.Null(Accounts.Of("/Users/ana/.claude", [], _home));
        Assert.Equal(["run", "home", "--"], Accounts.Before("home"));
        Assert.False(Accounts.Valid("-x"));
        Assert.False(Accounts.Valid("a & b"));
    }

    [Fact]
    public void A_remote_terminal_starts_its_conversation_once_and_then_resumes_it()
    {
        SavedSession s = new() { Cli = "claude", Host = "vps", Folder = "~/it's 100%", SessionId = A };
        var command = Remote.Command(s, ["--model", "opus"]);
        Assert.StartsWith("exec \"${SHELL:-/bin/sh}\" -lc '", command);
        Assert.Contains($"--resume {A}", command);
        Assert.Contains($"--session-id {A}", command);
        Assert.Contains("100%%", Remote.Config(command));
        Assert.Contains("codex", Remote.Command(new() { Cli = "codex", Folder = "" }, ["resume", "--last"]));
        Assert.Throws<InvalidOperationException>(() => Remote.Command(new() { Cli = "claude", SessionId = "x; rm", Folder = "~" }, []));
        Assert.Throws<InvalidOperationException>(() => Remote.Command(new() { Cli = "codex", Folder = "a\nb" }, []));
        Assert.True(Remote.Valid("root@10.0.0.1"));
        Assert.False(Remote.Valid("-oProxyCommand=x"));
        Assert.False(Remote.Valid("a b"));
    }

    [Theory, InlineData(@"\\?\C:\Code\Shop"), InlineData("C:/code/shop/"), InlineData("file:///C:/code/shop"), InlineData(@"c:\code\shop")]
    public void The_same_folder_written_in_other_ways(string folder) => Assert.Equal("c:/code/shop", Conversations.Plain(folder));

    [Fact]
    public void Reads_what_grok_and_qwen_record_by_process()
    {
        Directory.CreateDirectory(Path.Combine(_home, ".grok"));
        Directory.CreateDirectory(Path.Combine(_home, ".qwen", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".grok", "active_sessions.json"), $$"""[{"session_id":"{{A}}","pid":10},{"session_id":"{{B}}","pid":11}]""");
        File.WriteAllText(Path.Combine(_home, ".qwen", "sessions", "12.json"), $$"""{"pid":12,"sessionId":"{{C}}"}""");
        LiveSession[] t = [Terminal("grok", 10, 0), Terminal("grok", 11, 0), Terminal("qwen", 12, 0)];
        Fill(t);
        Assert.Equal([A, B, C], t.Select(s => s.SessionId));
    }

    [Fact]
    public void Reads_the_database_of_codex_without_the_runs_of_agents()
    {
        Database(".codex/state_5.sqlite", "create table threads (id text, cwd text, source text, created_at integer, updated_at integer)",
            $@"insert into threads values ('{A}', '\\?\C:\code\shop', 'cli', {Seconds(1)}, {Seconds(2)}), ('{B}', '\\?\C:\code\shop', 'exec', {Seconds(3)}, {Seconds(4)}), ('{C}', '\\?\C:\code\blog', 'cli', {Seconds(3)}, {Seconds(5)})");
        LiveSession[] t = [Terminal("codex", 10, 0), Terminal("codex", 11, 0, @"C:\code\blog"), Terminal("codex", 12, 0, @"C:\code\empty")];
        Fill(t);
        Assert.Equal([A, C, null], t.Select(s => s.SessionId));
    }

    [Fact]
    public void Reads_the_databases_of_opencode_and_antigravity()
    {
        if (Environment.GetEnvironmentVariable("XDG_DATA_HOME") is null)
        {
            Database(".local/share/opencode/opencode.db", "create table session_v2 (id text, directory text, parent_id text, time_created integer, time_updated integer)",
                $"insert into session_v2 values ('ses_aaaaaaaaaaaa', 'C:/code/shop', null, {Seconds(1)}000, {Seconds(2)}000), ('ses_bbbbbbbbbbbb', 'C:/code/shop', 'ses_aaaaaaaaaaaa', {Seconds(3)}000, {Seconds(4)}000)");
            var o = Terminal("opencode", 10, 0);
            Fill(o);
            Assert.Equal("ses_aaaaaaaaaaaa", o.SessionId);
        }
        Database(".gemini/antigravity-cli/conversation_summaries.db", "create table conversation_summaries (conversation_id text, workspace_uris text, last_modified_time text, nesting_depth integer)",
            $"insert into conversation_summaries values ('{C}', '[\"file:///C:/code/shop\"]', '2026-05-04 12:05:22.343235+00:00', 0)");
        var a = Terminal("agy", 11, 0);
        Fill(a);
        Assert.Equal(C, a.SessionId);
    }

    [Fact]
    public void A_broken_file_counts_as_unknown()
    {
        Directory.CreateDirectory(Path.Combine(_home, ".codex"));
        Directory.CreateDirectory(Path.Combine(_home, ".grok"));
        File.WriteAllText(Path.Combine(_home, ".codex", "state_1.sqlite"), "not a database");
        File.WriteAllText(Path.Combine(_home, ".grok", "active_sessions.json"), "[{");
        LiveSession[] t = [Terminal("codex", 10, 0), Terminal("grok", 11, 0)];
        Fill(t);
        Assert.All(t, s => Assert.Null(s.SessionId));
    }
}

public sealed class MacTests
{
    [Fact]
    public void Reads_the_arguments_block_of_macOS()
    {
        byte[] block = [.. BitConverter.GetBytes(3), .. Encoding.UTF8.GetBytes("/usr/local/bin/claude\0\0\0\0claude\0--model\0ação\0HOME=/Users/ana\0AGENT_TRAY_ID=abc123\0")];
        var r = MacDesktop.ParseArguments(block)!.Value;
        Assert.Equal(["claude", "--model", "ação"], r.Args);
        Assert.Equal("abc123", r.TrayId);
    }

    [Fact]
    public void The_script_of_a_terminal_quotes_everything()
    {
        var s = MacDesktop.ShellScript("abc123", "/Users/ana/it's here", "/usr/local/bin/claude", ["--name", "$(whoami) `id`"]);
        Assert.Contains("cd '/Users/ana/it'\\''s here' ||", s);
        Assert.Contains("'/usr/local/bin/claude' '--name' '$(whoami) `id`'\n", s);
        Assert.Equal("abc123", MacDesktop.IdOfScript(["/bin/sh", "/x/abc123.agent-tray.sh"]));
    }
}

public sealed class LinuxTests
{
    [Fact]
    public void Reads_a_process_whose_name_has_parentheses_and_spaces()
    {
        var s = LinuxDesktop.ParseStat("4349 (my (odd) app) S 4348 4348 4348 34825 4348 4194304 59118 1322 0 0 10 5 0 0 20 0 12 0 1459636 1000 2000")!.Value;
        Assert.Equal(("my (odd) app", 4348, 1459636L), s);
        Assert.Null(LinuxDesktop.ParseStat("4349"));
    }

    [Fact]
    public void Knows_its_terminals_and_who_is_seeing_them()
    {
        var s = LinuxDesktop.ParseSessions("5f52f7 1\n06a6ab 0\nmine 1\n");
        Assert.Equal([("06a6ab", false), ("5f52f7", true)], s.Select(x => (x.Key, x.Value)).OrderBy(x => x.Key));
        foreach (var id in new[] { "000000", "06a6ab", "ffffff" }) { Assert.True(LinuxDesktop.WindowOf(id) > 0); Assert.Equal(id, LinuxDesktop.IdOf(LinuxDesktop.WindowOf(id))); }
    }
}
