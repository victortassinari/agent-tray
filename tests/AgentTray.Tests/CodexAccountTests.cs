using System.Diagnostics;
using AgentTray.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AgentTray.Tests;

/// <summary>Several accounts of Codex, each one in its folder.</summary>
public sealed class CodexAccountTests : IDisposable
{
    private const string A = "0198aaaa-0000-7000-8000-00000000000a", B = "0198aaaa-0000-7000-8000-00000000000b";
    private readonly string _home = Path.TrimEndingDirectorySeparator(new DirectoryInfo(Directory.CreateTempSubdirectory("agent-tray-").FullName).FullName);
    private readonly string _codex;

    public CodexAccountTests()
    {
        _codex = Directory.CreateDirectory(Path.Combine(_home, ".codex")).FullName;
        Directory.CreateDirectory(Path.Combine(_codex, "skills", "shop"));
        File.WriteAllText(Path.Combine(_codex, "config.toml"), "model = \"x\"");
        File.WriteAllText(Path.Combine(_codex, "AGENTS.md"), "Be brief.");
        File.WriteAllText(Path.Combine(_codex, "auth.json"), "made up");
    }

    public void Dispose()
    {
        // The links first: nothing may be deleted through them.
        foreach (var d in new DirectoryInfo(_home).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Where(d => d.LinkTarget is not null).ToList()) d.Delete();
        for (var i = 0; ; i++) try { Directory.Delete(_home, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); }
    }

    [Fact]
    public void An_account_shares_the_settings_and_never_the_login()
    {
        Assert.Equal(_codex, CodexAccounts.Create("work", true, _home));
        var own = CodexAccounts.Create("home", false, _home);
        Assert.Equal(["home", "work"], CodexAccounts.Names(_home));
        Assert.Equal("Be brief.", File.ReadAllText(Path.Combine(own, "AGENTS.md")));
        Assert.True(Directory.Exists(Path.Combine(own, "skills", "shop")));
        Assert.False(File.Exists(Path.Combine(own, "auth.json")));
        File.WriteAllText(Path.Combine(_codex, "config.toml"), "model = \"y\"");
        Assert.Contains("y", File.ReadAllText(Path.Combine(own, "config.toml")));

        // Again, it only completes what is missing.
        File.WriteAllText(Path.Combine(own, "auth.json"), "its own");
        File.WriteAllText(Path.Combine(_codex, "hooks.json"), "{}");
        CodexAccounts.Create("home", false, _home);
        Assert.True(File.Exists(Path.Combine(own, "hooks.json")));
        Assert.Equal(("its own", "made up"), (File.ReadAllText(Path.Combine(own, "auth.json")), File.ReadAllText(Path.Combine(_codex, "auth.json"))));
    }

    [Fact]
    public void Each_folder_is_one_account_and_a_missing_one_is_an_error()
    {
        Assert.Null(CodexAccounts.Of(null, _home));
        CodexAccounts.Create("work", true, _home);
        var own = CodexAccounts.Create("home", false, _home);
        Assert.Equal(("work", "work", "home", null), (CodexAccounts.Of(null, _home), CodexAccounts.Of(_codex, _home), CodexAccounts.Of(own + Path.DirectorySeparatorChar, _home), CodexAccounts.Of(_home, _home)));
        Assert.Equal((_codex, own), (CodexAccounts.HomeOf("work", _home), CodexAccounts.HomeOf("home", _home)));
        Assert.Empty(CodexAccounts.Variables(null, _home));
        Assert.Equal(own, CodexAccounts.Variables("home", _home)["CODEX_HOME"]);
        Assert.Contains("atray codex-account gone", Assert.Throws<InvalidOperationException>(() => CodexAccounts.Variables("gone", _home)).Message);
        // Giving a name to the one in use does not lose the conversation of an agent; going to another account does.
        Assert.Equal(CodexAccounts.Key(null, _home), CodexAccounts.Key("work", _home));
        Assert.NotEqual(CodexAccounts.Key("work", _home), CodexAccounts.Key("home", _home));

        Assert.Throws<ArgumentException>(() => CodexAccounts.Create("other", true, _home));
        Assert.Throws<ArgumentException>(() => CodexAccounts.Create("home", true, _home));
        Assert.Throws<ArgumentException>(() => CodexAccounts.Create("work", false, _home));
        foreach (var bad in new[] { "..", ".", "a/b", "-x", "" }) Assert.Throws<ArgumentException>(() => CodexAccounts.Create(bad, false, _home));
        Assert.False(Accounts.Fits("grok", "home", null));
        Assert.False(Accounts.Fits("codex", "not-there", null));
    }

    private void Record(string home, string id, int pid, string words)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var said = Path.Combine(home, "rollout.jsonl");
        File.WriteAllText(said, $$$"""{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"{{{words}}}"}]}}""");
        Sql(Path.Combine(home, "state_5.sqlite"), "create table threads (id text, cwd text, source text, created_at integer, updated_at integer, title text, name text, rollout_path text)",
            $"insert into threads values ('{id}', '/code/shop', 'cli', {now}, {now}, '', null, '{said}')");
        Sql(Path.Combine(home, "logs_2.sqlite"), "create table logs (id integer, ts integer, thread_id text, process_uuid text)", $"insert into logs values (1, {now}, '{id}', 'pid:{pid}:x')");
    }

    private static void Sql(string file, params string[] lines)
    {
        using var c = new SqliteConnection($"Data Source={file};Pooling=False");
        c.Open();
        foreach (var sql in lines) { using var x = c.CreateCommand(); x.CommandText = sql; x.ExecuteNonQuery(); }
    }

    [Fact]
    public void Two_terminals_of_one_folder_in_two_accounts_keep_each_one_its_conversation()
    {
        var own = CodexAccounts.Create("home", false, _home);
        Record(_codex, A, 10, "from work");
        Record(own, B, 11, "from home");
        LiveSession Terminal(int pid, string? home) => new() { Pid = pid, Cli = "codex", Folder = "/code/shop", Args = [], Started = DateTime.UtcNow.AddSeconds(-2), ConfigFolder = home };
        List<LiveSession> live = [Terminal(10, null), Terminal(11, own)];
        new Conversations(_home).Fill(live, live.ToDictionary(s => s.Pid, s => new ProcInfo(s.Pid, 1, "codex")));
        Assert.Equal([A, B], live.Select(s => s.SessionId));
        var answers = new Answers(_home);
        Assert.Equal(("from work", "from home"), (answers.Last("codex", A, null, null), answers.Last("codex", B, null, own)));
        Assert.Null(answers.Last("codex", A, null, own));
    }

    [Fact]
    public void The_account_goes_in_the_line_of_the_terminal_and_is_read_from_the_process()
    {
        var own = CodexAccounts.Create("home", false, _home);
        Assert.Contains($"set CODEX_HOME={own}&& \"codex.exe\"", WindowsDesktop.CommandLine("a1b2c3", "codex.exe", ["resume", A], CodexAccounts.Variables("home", _home)));
        Assert.Contains($"export CODEX_HOME='{own}'\n", Desktop.ShellScript("a1b2c3", "/code", "codex", [], environment: CodexAccounts.Variables("home", _home)));
        byte[] block = [.. BitConverter.GetBytes(1), .. System.Text.Encoding.UTF8.GetBytes("/bin/codex\0\0codex\0CODEX_HOME=/x/home\0")];
        Assert.Equal("/x/home", MacDesktop.ParseArguments(block)!.Value.CodexHome);

        // A real process, as the system tells it.
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe", ["/d", "/c", "pause"]) : new ProcessStartInfo("/bin/sleep", ["30"]);
        (start.UseShellExecute, start.CreateNoWindow, start.RedirectStandardInput, start.RedirectStandardOutput) = (false, true, true, true);
        start.Environment["CODEX_HOME"] = own;
        using var p = Process.Start(start)!;
        try
        {
            ProcDetails? d = null;
            for (var i = 0; i < 50 && d?.CodexHome is null; i++) { d = Desktop.Current.Details(p.Id); if (d?.CodexHome is null) Thread.Sleep(50); }
            if (!OperatingSystem.IsMacOS()) Assert.Equal("home", CodexAccounts.Of(d!.CodexHome, _home)); // a program of the system hides its environment there
        }
        finally { p.Kill(true); }
    }

    [Fact]
    public void Started_from_a_terminal_of_one_account_the_others_do_not_get_it()
    {
        var made = "/home/ana/.codex-accounts/home";
        Dictionary<string, string?> Changes(string home, string? lasting, bool windows) => Inherited.Changes(n => n == "CODEX_HOME" ? home : n == "AGENT_TRAY_ID" ? "a1b2c3" : null, n => n == "CODEX_HOME" ? lasting : null, windows);
        Assert.Null(Changes(made, null, false)["CODEX_HOME"]);
        Assert.Null(Changes(made, null, true)["CODEX_HOME"]);
        Assert.Equal("/other", Changes(made, "/other", true)["CODEX_HOME"]);
        Assert.DoesNotContain("CODEX_HOME", Changes("/other", null, false).Keys); // it may come from the shell of the person
    }

    [Fact]
    public async Task Two_agents_work_at_the_same_time_each_one_in_its_account_and_come_back_to_it()
    {
        CodexAccounts.Create("work", true, _home);
        CodexAccounts.Create("home", false, _home);
        var before = CodexAccounts.Mine;
        CodexAccounts.Mine = _home;
        try
        {
            var store = new Store(Path.Combine(_home, "data"));
            Agent Make(string folder)
            {
                Agent a = null!;
                return a = new(store, folder)
                {
                    Reply = (_, _, _) => Task.FromResult(true),
                    Fake = (prompt, session) => a.InAccount(new("pwsh", ["-NoProfile", "-File", Path.Combine(AppContext.BaseDirectory, "fixtures", "fake-codex.ps1"), .. session is null ? Array.Empty<string>() : [session]], prompt)),
                };
            }
            async Task<string> Ask(Agent a)
            {
                // The answer is written a moment after the queue is empty, and the ones from before a restart are there already.
                int Answers() => a.Activity.Count(x => x.Kind is "out" or "error");
                var had = Answers();
                a.Ask(new() { Id = $"m{had}", Text = "who are you?", Reply = true, At = DateTimeOffset.Now });
                for (var i = 0; i < 1500 && Answers() == had; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
                Assert.Equal(had + 1, Answers());
                return a.Activity.Last(x => x.Kind is "out" or "error").Text;
            }
            var folders = new[] { "work", "home" }.Select(x => Agent.Create(_home, new() { Name = "Agent " + x, Cli = "codex", Permission = Permissions.Full, Account = x })).ToList();
            var first = await Task.WhenAll(folders.Select(f => Ask(Make(f))));
            Assert.StartsWith(".codex ", first[0]);
            Assert.StartsWith("home ", first[1]);
            // Started again, as after a restart: the same account, and the same conversation.
            Assert.Equal(first, await Task.WhenAll(folders.Select(f => Ask(Make(f)))));
        }
        finally { CodexAccounts.Mine = before; }
    }
}
