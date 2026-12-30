using System.Diagnostics;
using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class CliTests
{
    [Theory, InlineData("claude"), InlineData("codex"), InlineData("opencode"), InlineData("grok"), InlineData("qwen"), InlineData("agy")]
    public void Reads_what_the_real_program_prints(string id)
    {
        string? session = null, text = null, final = null;
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "fixtures", id + ".jsonl")))
        {
            using var j = JsonDocument.Parse(line);
            var e = Cli.Get(id).Read(j.RootElement);
            Assert.Null(e.Error);
            session = e.SessionId ?? session;
            text = e.Text ?? text;
            final = e.Final ?? final;
        }
        Assert.Equal("SESSION-1", session);
        Assert.NotNull(final);
        Assert.Equal("ok", (final!.Trim().Length > 0 ? final : text)!.Trim());
    }

    [Theory]
    [InlineData("claude", "claude.exe --dangerously-skip-permissions --continue", true)]
    [InlineData("claude", "claude.exe -p hello", false)]
    [InlineData("claude", "claude.exe mcp serve", false)]
    [InlineData("codex", "codex.exe resume --last", true)]
    [InlineData("codex", "codex.exe exec --json -", false)]
    [InlineData("grok", "grok.exe --single=hi", false)]
    [InlineData("opencode", "opencode.exe serve", false)]
    public void Tells_a_terminal_from_a_headless_run(string id, string line, bool expected) => Assert.Equal(expected, Cli.Get(id).IsTerminal(line.Split(' ')));

    [Theory]
    [InlineData("claude --dangerously-skip-permissions", Permissions.Full)]
    [InlineData("claude --permission-mode auto", Permissions.Auto)]
    [InlineData("claude --permission-mode plan", Permissions.Safe)]
    [InlineData("claude", Permissions.Safe)]
    public void A_reopened_terminal_keeps_its_permission(string line, string expected) => Assert.Equal(expected, Hub.PermissionOf([.. line.Split(' ')]));

    [Theory, InlineData("a & calc"), InlineData("a;b"), InlineData("%PATH%"), InlineData("x\"y")]
    public void A_terminal_never_receives_text_that_cmd_would_run(string bad) =>
        Assert.Throws<InvalidOperationException>(() => WindowsDesktop.CommandLine("abc123", @"C:\x\claude.exe", ["--model", bad]));

    [Fact]
    public void A_script_never_receives_text_that_cmd_would_run() =>
        Assert.Throws<InvalidOperationException>(() => Agent.StartInfo(new(@"C:\x\codex.cmd", ["--model", "a&calc"], null), "."));
}

public sealed class InboxTests
{
    private static string Line(string authority, string text = "hi", string conversation = "home", string reply = "text") =>
        $$"""{"id":"1","authority":{{authority}},"conversation":"{{conversation}}","text":"{{text}}","reply_with":"{{reply}}"}""";

    [Theory, InlineData("\"owner\"", true), InlineData("\"execute\"", true), InlineData("\"read\"", true), InlineData("null", false), InlineData("\"root\"", false)]
    public void Only_who_has_authority_wakes_the_agent(string authority, bool wakes) => Assert.Equal(wakes, Inbox.Parse(Line(authority), "home") is not null);

    [Fact]
    public void Another_conversation_does_not_wake_it() => Assert.Null(Inbox.Parse(Line("\"owner\"", conversation: "other"), "home"));

    [Fact]
    public void Who_can_only_read_does_not_command()
    {
        Assert.Equal("/stop", Inbox.Parse(Line("\"owner\"", "/stop"), "home")!.Value.Command);
        Assert.Null(Inbox.Parse(Line("\"read\"", "/stop"), "home")!.Value.Command);
        Assert.Null(Inbox.Parse(Line("\"read\"", "/new"), "home")!.Value.Command);
    }

    [Fact]
    public void A_long_answer_is_cut_without_losing_anything()
    {
        var text = string.Join("\n\n", Enumerable.Range(1, 60).Select(i => $"Paragraph {i} " + new string('x', 70)));
        var parts = Inbox.Split(text);
        Assert.All(parts, p => Assert.InRange(p.Length, 1, 1400));
        Assert.Equal(text.Replace("\n", ""), string.Concat(parts).Replace("\n", ""));
        Assert.Equal(3500, string.Concat(Inbox.Split(string.Concat(Enumerable.Repeat("😀", 1750)))).Length);
    }
}

public sealed class StoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Theory, InlineData("Assistente Pessoal", "assistente-pessoal"), InlineData("São João!", "sao-joao"), InlineData("../..", "item")]
    public void Slug(string name, string expected) => Assert.Equal(expected, Store.Slug(name));

    [Fact]
    public void A_broken_file_is_set_aside()
    {
        var f = Path.Combine(_dir, "settings.json");
        File.WriteAllText(f, "{ broken");
        Assert.NotNull(Store.Read(f, FileJson.Default.Settings));
        Assert.Equal("{ broken", File.ReadAllText(f + ".broken"));
    }

    [Fact]
    public void Only_resumes_what_exists()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "C--my-shop"));
        Assert.False(Recent.Exists(@"C:\my shop", null, _dir));
        File.WriteAllText(Path.Combine(_dir, "C--my-shop", "abc.jsonl"), "{\"type\":\"user\",\"cwd\":\"C:\\\\my shop\",\"message\":{\"content\":\"Fix the cart\"}}\n{cut");
        Assert.True(Recent.Exists(@"C:\my shop", null, _dir));
        Assert.True(Recent.Exists(@"C:\my shop", "abc", _dir));
        Assert.False(Recent.Exists(@"C:\my shop", "other", _dir));
        var r = Assert.Single(Recent.Claude(5, _dir));
        Assert.Equal(("abc", "Fix the cart"), (r.SessionId, r.Title));
    }

    [Fact]
    public void A_new_agent_gets_its_rules_and_is_never_overwritten()
    {
        var folder = Agent.Create(_dir, new() { Name = "My Agent", Description = "Helps." });
        Assert.Contains("Helps.", File.ReadAllText(Path.Combine(folder, "AGENTS.md")));
        Assert.True(Directory.Exists(Path.Combine(folder, ".claude", "skills")));
        Assert.Throws<InvalidOperationException>(() => Agent.Create(_dir, new() { Name = "my agent" }));
    }

    [Fact]
    public void The_queue_survives_a_crash_and_does_not_repeat()
    {
        var store = new Store(Path.Combine(_dir, "data"));
        var folder = Agent.Create(_dir, new() { Name = "Off", Enabled = false });
        var a = new Agent(store, folder);
        Assert.True(a.Ask(new() { Id = "1", Text = "x" }));
        Assert.False(a.Ask(new() { Id = "1", Text = "x" }));
        var again = new Agent(store, folder);
        Assert.Equal(1, again.Queued);
        // Closed in the middle of a run, the request is still there.
        Assert.False(again.Ask(new() { Id = "1", Text = "x" }));
        Assert.True(again.Stop());
        Assert.Equal(0, new Agent(store, folder).Queued);
    }

    [Fact]
    public void The_deepest_folder_chooses_the_group()
    {
        var store = new Store(Path.Combine(_dir, "data"));
        static string Here(string path) => OperatingSystem.IsWindows() ? path : path[2..].Replace('\\', '/');
        Store.Write(store.PathOf("settings.json"), new Settings { AgentsFolder = _dir, Groups = [new() { Name = "All", Folders = [Here(@"C:\code")] }, new() { Name = "Shop", Folders = [Here(@"C:\code\shop\")] }, new() { Name = "Star", Folders = [Here(@"C:\code\api*")] }] }, FileJson.Default.Settings);
        using var hub = new Hub(store);
        Assert.Equal("Shop", hub.GroupOf(Here(@"c:\code\shop\web")));
        Assert.Equal("All", hub.GroupOf(Here(@"C:\code\shopping")));
        Assert.Equal("Star", hub.GroupOf(Here(@"C:\code\api-fix\src")));
        Assert.Equal("", hub.GroupOf(Here(@"C:\other")));
    }
}

public sealed class NativeTests
{
    [Fact]
    public void Reads_the_folder_the_arguments_and_the_mark_of_a_process()
    {
        var (exe, args) = OperatingSystem.IsWindows() ? ("cmd.exe", new[] { "/d", "/c", "pause" }) : ("/bin/sleep", ["30"]);
        var folder = Path.GetTempPath().TrimEnd('\\', '/');
        var s = new ProcessStartInfo(exe, args) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        s.Environment["AGENT_TRAY_ID"] = "abc123";
        using var p = Process.Start(s)!;
        try
        {
            var d = Desktop.Current.Details(p.Id);
            for (var i = 0; d is null && i < 20; i++) { Thread.Sleep(50); d = Desktop.Current.Details(p.Id); }
            Assert.Equal("abc123", d!.TrayId);
            Assert.Contains(args[^1], d.Args);
            Assert.EndsWith(folder, d.Folder, StringComparison.OrdinalIgnoreCase); // on macOS it is a link inside /private
            Assert.True(Desktop.Current.Processes()[p.Id].Parent == Environment.ProcessId);
        }
        finally { p.Kill(true); }
    }
}
